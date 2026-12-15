namespace CraftHome.Web.Services;

public sealed class InstanceOperations
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
}

public sealed class ServerService(ConnectionStore connections, McsManagerClient engine, ILogger<ServerService> logger, InstanceOperations operations)
{
    private int demoStatus;

    public async Task<InstanceSnapshot> GetSnapshotAsync(ConnectionSettings connection, CancellationToken ct = default)
    {
        return connection.DemoMode ? new(Volatile.Read(ref demoStatus), null, false)
            : await engine.GetSnapshotAsync(connection, ct);
    }

    public Task<string> GetLogsAsync(ConnectionSettings connection, CancellationToken ct = default)
    {
        return connection.DemoMode
            ? Task.FromResult("[演示模式] 当前未连接真实服务器。\n[演示模式] 启停只改变演示状态，不启动 Minecraft。")
            : engine.GetLogsAsync(connection, ct);
    }

    public async Task ControlAsync(ConnectionSettings expected, string action, CancellationToken ct = default)
    {
        if (action is not ("start" or "stop" or "restart"))
            throw new ArgumentException("不支持的操作。", nameof(action));
        if (!await operations.Gate.WaitAsync(0, ct))
            throw new EngineException("另一个服务器操作正在进行，请稍后重试。");
        try
        {
            connections.RequireCurrent(expected);
            if (expected.DemoMode)
                Volatile.Write(ref demoStatus, action == "stop" ? 0 : 3);
            else
            {
                if (action != "stop" && (await engine.GetSnapshotAsync(expected, ct)).FileTasks > 0)
                    throw new EngineException("服务器还有文件任务正在运行，请等待完成再启动或重启。");
                await engine.ControlAsync(expected, action, ct);
            }
            logger.LogInformation("Server control submitted: {Action}; demo={Demo}", action, expected.DemoMode);
        }
        finally { operations.Gate.Release(); }
    }
}
