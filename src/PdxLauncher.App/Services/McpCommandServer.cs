namespace PdxLauncher.App.Services;

using System.IO.Pipes;
using System.Text;

using Microsoft.UI.Dispatching;

using PdxLauncher.Core;
using PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 写命令的命名管道服务端。与单实例激活管道分开，名字按程序目录作用域折叠，
/// 只接受同一目录、同一会话里正在运行的启动器连接。
/// </summary>
/// <para>
/// 每条请求在独立线程上执行；需要 UI 线程的副作用（置顶、切换语言）通过
/// <see cref="DispatcherQueue.TryEnqueue"/> 派发并等待完成。页面数据变更用
/// <see cref="AppServices"/> 的事件广播，页面自己 marshal 并重载。
/// </para>
public sealed class McpCommandServer
{
    private readonly DispatcherQueue _dispatcher;
    private CancellationTokenSource? _cts;

    public McpCommandServer(DispatcherQueue dispatcher) =>
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

    /// <summary>启动监听；重复调用无副作用。</summary>
    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var pipeName = PdxInstanceScope.CommandPipeNameForDataRoot(AppServices.DataRoot);
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await DelayAsync(cancellationToken, 200).ConfigureAwait(false);
                continue;
            }

            try
            {
                // 不要 using：这些包装器 Dispose 时会关掉底层管道，客户端还没读到响应就断了。
                var reader = new StreamReader(server, Encoding.UTF8);
                var writer = new StreamWriter(
                    server,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                    NewLine = "\n",
                };

                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                var request = McpCommandProtocol.TryParseRequest(line);
                var response = request is null
                    ? McpCommandResponse.Error(string.Empty, McpCommandResponse.InvalidArgument, "请求不是合法的写命令 JSON。")
                    : await ExecuteAsync(request).ConfigureAwait(false);
                await writer.WriteLineAsync(McpCommandProtocol.SerializeResponse(response)).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppServices.Logger.Warn("MCP 写命令管道处理失败：" + ex.Message);
            }
        }
    }

    private async Task<McpCommandResponse> ExecuteAsync(McpCommandRequest request)
    {
        var response = await McpCommandExecutor.ExecuteAsync(request).ConfigureAwait(false);
        if (!response.Ok || !McpSettingEffects.NeedsUiThread(request.Command == "set_setting"
                ? ReadString(request.Payload, "key") ?? string.Empty
                : string.Empty))
        {
            return response;
        }

        // 置顶 / 语言必须在 UI 线程生效；用 TaskCompletionSource 把结果带回来。
        var key = ReadString(request.Payload, "key") ?? string.Empty;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() =>
            {
                try
                {
                    tcs.TrySetResult(McpSettingEffects.ApplyOnUiThread(
                        key,
                        McpPageValueText.FromSetting(AppServices.Settings, key)));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }))
        {
            return McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.Failed,
                "无法把设置副作用派发到 UI 线程；设置已保存但界面可能尚未刷新。");
        }

        var sideEffectError = await tcs.Task.ConfigureAwait(false);
        return sideEffectError is null
            ? response
            : McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.Failed,
                "设置已保存，但界面副作用失败：" + sideEffectError);
    }

    private static string? ReadString(System.Text.Json.Nodes.JsonObject payload, string name) =>
        payload[name] is System.Text.Json.Nodes.JsonValue value
        && value.TryGetValue<string>(out var text)
            ? text
            : null;

    private static async Task DelayAsync(CancellationToken cancellationToken, int milliseconds)
    {
        try
        {
            await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
