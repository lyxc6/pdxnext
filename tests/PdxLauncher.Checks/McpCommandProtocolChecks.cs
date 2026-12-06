namespace PdxLauncher.Checks;

using System.Text.Json.Nodes;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Mcp;

/// <summary>MCP 写命令协议、管道错误码与幂等性自检。</summary>
public static class McpCommandProtocolChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var request = new McpCommandRequest(
            "id-1",
            "set_setting",
            McpCapabilityCatalog.SettingsWrite,
            "pdxmcp_token",
            new JsonObject { ["key"] = "AlwaysOnTop", ["value"] = "true" });

        var roundTrip = McpCommandProtocol.TryParseRequest(McpCommandProtocol.SerializeRequest(request));
        ChecksContext.Check("请求往返保留 id", roundTrip?.Id == "id-1");
        ChecksContext.Check("请求往返保留命令", roundTrip?.Command == "set_setting");
        ChecksContext.Check("请求往返保留能力", roundTrip?.Capability == McpCapabilityCatalog.SettingsWrite);
        ChecksContext.Check("请求往返保留原始密钥", roundTrip?.AccessKey == "pdxmcp_token");
        ChecksContext.Check(
            "请求往返保留 payload",
            roundTrip?.Payload["key"]?.GetValue<string>() == "AlwaysOnTop");

        var response = McpCommandResponse.Success("id-1", new JsonObject { ["ok"] = true });
        var responseBack = McpCommandProtocol.TryParseResponse(McpCommandProtocol.SerializeResponse(response));
        ChecksContext.Check("响应往返成功标记", responseBack is { Ok: true, ErrorCode: null });
        ChecksContext.Check("响应往返数据", responseBack?.Data?["ok"]?.GetValue<bool>() == true);

        var error = McpCommandResponse.Error("id-2", McpCommandResponse.AppNotRunning, "先打开启动器");
        var errorBack = McpCommandProtocol.TryParseResponse(McpCommandProtocol.SerializeResponse(error));
        ChecksContext.Check("错误响应往返", errorBack is { Ok: false, ErrorCode: McpCommandResponse.AppNotRunning });
        ChecksContext.Check("损坏响应返回 null", McpCommandProtocol.TryParseResponse("not json") is null);
        ChecksContext.Check("空响应返回 null", McpCommandProtocol.TryParseResponse(null) is null);

        return ChecksContext.Failures == before ? 0 : 1;
    }
}
