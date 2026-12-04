namespace PdxLauncher.Core.Mcp;

using System.IO.Pipes;

/// <summary>MCP 写命令的管道客户端：一行请求、一行响应，只连同一程序目录下的启动器。</summary>
public sealed class McpCommandPipe
{
    /// <summary>默认等待 App 执行的时间。写加载文件、备份存档都可能慢一些，给足 30 秒。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly string _pipeName;
    private readonly TimeSpan _timeout;

    public McpCommandPipe(string dataRoot, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _pipeName = PdxInstanceScope.CommandPipeNameForDataRoot(dataRoot);
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>连接等待上限。App 一定已经建好管道才会被连上，慢说明根本没在跑。</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    /// <summary>发给运行中的 App；未运行 / 超时 / 协议损坏都返回可区分的错误响应。</summary>
    public async Task<McpCommandResponse> SendAsync(
        McpCommandRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var client = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        // 连接阶段单独限时：没建管道时 ConnectAsync 会一直等到总超时，AI 白白卡 30 秒。
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectCts.CancelAfter(ConnectTimeout);
            try
            {
                await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return AppNotRunning(request);
            }
            catch (TimeoutException)
            {
                return AppNotRunning(request);
            }
            catch (IOException)
            {
                return AppNotRunning(request);
            }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        // 注意：不要 using 这两个包装器 —— 它们 Dispose 时会连同管道一起关掉，
        // 导致「刚写完请求，对方还没回」时读到已关闭的管道。
        var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        var reader = new StreamReader(client, Encoding.UTF8);
        await writer.WriteLineAsync(McpCommandProtocol.SerializeRequest(request)).ConfigureAwait(false);
        await writer.FlushAsync(cts.Token).ConfigureAwait(false);

        string? line;
        try
        {
            line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.Failed,
                "等待启动器执行写操作超时；请查看启动器日志确认是否已落盘。");
        }

        return McpCommandProtocol.TryParseResponse(line)
            ?? McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.Failed,
                "启动器写命令通道返回了无法解析的响应，请查看日志。");
    }

    private static McpCommandResponse AppNotRunning(McpCommandRequest request) =>
        McpCommandResponse.Error(
            request.Id,
            McpCommandResponse.AppNotRunning,
            "PdxNext 启动器未运行，或没有在使用同一数据根；请先打开启动器再让 AI 修改数据。");
}
