namespace PdxLauncher.Core.Mcp;

using System.IO.Pipes;

/// <summary>MCP 写命令的管道客户端：一行请求、一行响应，只连同一程序目录下的启动器。</summary>
public sealed class McpCommandPipe
{
    /// <summary>默认等待 App 执行的时间。写加载文件、备份存档都可能慢一些，给足 30 秒。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly string _pipeName;
    private readonly TimeSpan _timeout;

    public McpCommandPipe(string baseDirectory, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        _pipeName = PdxInstanceScope.CommandPipeNameFor(baseDirectory);
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>发给运行中的 App；未运行 / 超时 / 协议损坏都返回可区分的错误响应。</summary>
    public async Task<McpCommandResponse> SendAsync(
        McpCommandRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        await using var client = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            await client.ConnectAsync(cts.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.AppNotRunning,
                "PdxNext 启动器未运行或在另一安装目录；请先打开启动器再让 AI 修改数据。");
        }
        catch (IOException)
        {
            return McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.AppNotRunning,
                "连不上 PdxNext 启动器的写命令通道；请先打开启动器。");
        }

        using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        using var reader = new StreamReader(client, Encoding.UTF8);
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
}
