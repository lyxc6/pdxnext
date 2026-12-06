namespace PdxLauncher.Core.Mcp;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

/// <summary>
/// MCP 写命令的请求 / 响应协议，由 MCP 进程与 App 进程共同引用。
/// <para>
/// 请求携带原始访问密钥：App 侧会用它做第二次认证与能力复核，避免任何本机进程
/// 直接连上管道就能改数据。响应一律是「一行 JSON」，错误码供 AI 区分
/// 「没权限」/「启动器没开」/「参数错」/「执行失败」。
/// </para>
/// </summary>
public sealed record McpCommandRequest(
    string Id,
    string Command,
    string Capability,
    string AccessKey,
    JsonObject Payload);

/// <summary>App 侧执行结果。</summary>
public sealed record McpCommandResponse(
    string Id,
    bool Ok,
    string? ErrorCode,
    string? Message,
    JsonObject? Data = null)
{
    /// <summary>启动器没在运行 —— AI 应让用户先打开 PdxNext，而不是重试或改盘。</summary>
    public const string AppNotRunning = "APP_NOT_RUNNING";

    /// <summary>密钥无效或能力不足。</summary>
    public const string Forbidden = "FORBIDDEN";

    /// <summary>参数缺失、类型错误或目标不存在。</summary>
    public const string InvalidArgument = "INVALID_ARGUMENT";

    /// <summary>App 侧执行失败（写盘失败、Steam 不可用、配额超限等）。</summary>
    public const string Failed = "FAILED";

    /// <summary>未知命令（版本不匹配）。</summary>
    public const string UnknownCommand = "UNKNOWN_COMMAND";

    public static McpCommandResponse Success(string id, JsonObject? data = null) =>
        new(id, true, null, null, data);

    public static McpCommandResponse Error(string id, string code, string message) =>
        new(id, false, code, message);
}

/// <summary>协议的 JSON 序列化设定（一行、无缩进、属性 camelCase）。</summary>
public static class McpCommandProtocol
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string SerializeRequest(McpCommandRequest request) =>
        JsonSerializer.Serialize(request, Options);

    public static string SerializeResponse(McpCommandResponse response) =>
        JsonSerializer.Serialize(response, Options);

    public static McpCommandResponse? TryParseResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<McpCommandResponse>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static McpCommandRequest? TryParseRequest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<McpCommandRequest>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
