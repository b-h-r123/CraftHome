using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CraftHome.Web.Services;

public sealed record ConnectionSettings(
    bool DemoMode = true,
    string BaseUrl = "http://127.0.0.1:23333",
    string ApiKey = "",
    string DaemonId = "",
    string InstanceId = "",
    string Name = "我的生存服务器",
    string Address = "localhost:25565")
{
    public ImmutableDictionary<string, string> SavedAddresses { get; init; } = ImmutableDictionary<string, string>.Empty;

    public string GetSelection(string? instanceId = null) =>
        $"{BaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(DaemonId)}/{Uri.EscapeDataString(instanceId ?? InstanceId)}";
}

public sealed class ConnectionStore
{
    private readonly string path;
    private readonly IDataProtector protector;
    private readonly SemaphoreSlim gate;
    private ConnectionSettings current;

    public ConnectionStore(RuntimePaths paths, IDataProtectionProvider protection, InstanceOperations? operations = null)
    {
        gate = (operations ?? new InstanceOperations()).Gate;
        path = Path.Combine(paths.DataDirectory, "connection.json");
        protector = protection.CreateProtector("CraftHome.Connection.v1");
        if (!File.Exists(path))
        {
            current = new();
            return;
        }
        var saved = JsonSerializer.Deserialize<ConnectionSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("连接配置为空。请恢复 connection.json 和 keys 目录。");
        current = saved with
        {
            ApiKey = saved.ApiKey.Length == 0 ? "" : protector.Unprotect(saved.ApiKey),
            SavedAddresses = RememberAddress(saved.SavedAddresses, saved)
        };
    }

    public ConnectionSettings Read() => Volatile.Read(ref current);

    public string? GetSavedAddress(ConnectionSettings engine, string instanceId)
        => Read().SavedAddresses.GetValueOrDefault(engine.GetSelection(instanceId));

    private static ImmutableDictionary<string, string> RememberAddress(ImmutableDictionary<string, string> addresses, ConnectionSettings settings)
    {
        if (settings.DemoMode) return addresses;
        var key = settings.GetSelection();
        return string.IsNullOrWhiteSpace(settings.Address) ? addresses.Remove(key) : addresses.SetItem(key, settings.Address);
    }

    internal void RequireCurrent(ConnectionSettings expected)
    {
        if (!ReferenceEquals(Read(), expected))
            throw new EngineException("服务器或连接设置已改变，本次操作未执行。请刷新页面并核对服务器。");
    }

    public Task SaveAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        => SaveIfCurrentAsync(Read(), settings, cancellationToken);

    public async Task<ConnectionSettings> SaveIfCurrentAsync(ConnectionSettings expected, ConnectionSettings settings, CancellationToken ct = default)
    {
        if (!await gate.WaitAsync(0, ct)) throw new EngineException("服务器操作正在进行，请完成后再切换或保存连接。");
        try
        {
            RequireCurrent(expected);
            return await SaveUnderLockAsync(settings, ct);
        }
        finally { gate.Release(); }
    }

    internal static void Validate(ConnectionSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name) || settings.Name.Length > 80)
            throw new ArgumentException("请填写不超过 80 字的服务器名称。");
        if (!settings.DemoMode)
        {
            if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var url)
                || (url.Scheme != "http" && url.Scheme != "https")
                || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                throw new ArgumentException("面板地址必须是 http/https 地址，不包含密码、查询参数或 #。");
            if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.DaemonId)
                || string.IsNullOrWhiteSpace(settings.InstanceId))
                throw new ArgumentException("真实连接需要 API Key、节点 ID 和实例 ID。");
        }
    }

    // First startup already owns the shared instance operation lock.
    internal async Task<ConnectionSettings> SaveUnderLockAsync(ConnectionSettings settings, CancellationToken ct)
    {
        Validate(settings);
        settings = settings with { SavedAddresses = RememberAddress(Read().SavedAddresses, settings) };
        var saved = settings with { ApiKey = settings.ApiKey.Length == 0 ? "" : protector.Protect(settings.ApiKey) };
        var temporaryPath = path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }), ct);
        File.Move(temporaryPath, path, overwrite: true);
        Volatile.Write(ref current, settings);
        return settings;
    }
}
