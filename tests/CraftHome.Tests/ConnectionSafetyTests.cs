using System.Net;
using System.Text.Json;
using CraftHome.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CraftHome.Tests;

public sealed class ConnectionSafetyTests : IDisposable
{
    private static readonly ConnectionSettings A = new(false, "http://127.0.0.1:23333", "test-key", "node", "a", "A", "a.example.com:25565");
    private static readonly ConnectionSettings B = A with { InstanceId = "b", Name = "B", Address = "b.example.com:25566" };
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("crafthome-connections-");
    private readonly WebApplicationFactory<Program> factory;
    private readonly ConnectionStore store;
    private readonly InstanceOperations operations;

    public ConnectionSafetyTests()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("CraftHome:DataDirectory", directory.FullName).UseEnvironment("Testing"));
        store = factory.Services.GetRequiredService<ConnectionStore>();
        operations = factory.Services.GetRequiredService<InstanceOperations>();
    }

    [Fact]
    public async Task ChangingServersRejectsOldCommandsAndFormsWithoutContactingTheEngine()
    {
        using var engine = new McsManagerClient(new HttpClient(new Handler(_ => throw new InvalidOperationException("Unexpected engine request"))));
        var service = new ServerService(store, engine, NullLogger<ServerService>.Instance, operations);
        var demo = store.Read();
        var original = await store.SaveIfCurrentAsync(demo, A);
        var switched = await store.SaveIfCurrentAsync(original, B);
        await Assert.ThrowsAsync<EngineException>(() => service.ControlAsync(demo, "start"));
        foreach (var action in new[] { "start", "stop", "restart" })
            await Assert.ThrowsAsync<EngineException>(() => service.ControlAsync(original, action));
        await Assert.ThrowsAsync<EngineException>(() => store.SaveIfCurrentAsync(original, A));
        Assert.Same(switched, store.Read());
        await store.SaveIfCurrentAsync(switched, A);
        await Assert.ThrowsAsync<EngineException>(() => service.ControlAsync(original, "stop"));
    }

    [Fact]
    public async Task ReadsRemainBoundToOneTargetAndControlCannotRaceASwitch()
    {
        await store.SaveAsync(A);
        var original = store.Read();
        var stops = 0;
        using var engine = new McsManagerClient(new HttpClient(new Handler(async uri =>
        {
            var id = QueryHelpers.ParseQuery(uri.Query)["uuid"].ToString();
            if (uri.AbsolutePath == "/api/instance") { Assert.Equal("a", id); return new { status = 3 }; }
            if (uri.AbsolutePath == "/api/protected_instance/outputlog") return id;
            Assert.Equal("/api/protected_instance/stop", uri.AbsolutePath);
            Assert.Equal("b", id);
            await Assert.ThrowsAsync<EngineException>(() => store.SaveIfCurrentAsync(store.Read(), A));
            stops++;
            return true;
        })));
        var service = new ServerService(store, engine, NullLogger<ServerService>.Instance, operations);
        Assert.Equal(3, (await service.GetSnapshotAsync(original)).Status);
        var current = await store.SaveIfCurrentAsync(original, B);
        Assert.Equal("a", await service.GetLogsAsync(original));
        await service.ControlAsync(current, "stop");
        Assert.Equal(1, stops);
        Assert.Same(current, store.Read());
        await store.SaveIfCurrentAsync(current, A);
    }

    [Fact]
    public async Task AddressesSurviveReloadAndAreScopedToTheEngineNodeAndInstance()
    {
        await store.SaveAsync(A);
        var original = store.Read();
        await store.SaveAsync(B);
        var reloaded = new ConnectionStore(factory.Services.GetRequiredService<RuntimePaths>(),
            factory.Services.GetRequiredService<IDataProtectionProvider>());
        Assert.Equal(A.Address, reloaded.GetSavedAddress(B, "a"));
        Assert.Equal(B.Address, reloaded.GetSavedAddress(B, "b"));
        Assert.Null(reloaded.GetSavedAddress(A with { DaemonId = "different" }, "a"));
        var otherEngine = A with { BaseUrl = "http://127.0.0.1:23334" };
        Assert.Null(reloaded.GetSavedAddress(otherEngine, "a"));
        await store.SaveAsync(otherEngine);
        using var engine = new McsManagerClient(new HttpClient(new Handler(_ => throw new InvalidOperationException("Unexpected engine request"))));
        var worlds = new WorldService(store, engine, operations);
        var players = new PlayerAccessService(store, engine, operations);
        await Assert.ThrowsAsync<EngineException>(() => worlds.SelectAsync(original.GetSelection(), "world"));
        await Assert.ThrowsAsync<EngineException>(() => players.AddAsync(original.GetSelection(), "Flynn"));
    }

    private sealed class Handler(Func<Uri, Task<object>> response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var data = await response(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { status = 200, data })) };
        }
    }

    public void Dispose()
    {
        factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        directory.Delete(recursive: true);
    }
}
