namespace PdxLauncher.Core.Online;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// 联网域名白名单。这是本产品相对官方启动器的安全加固：
/// 只有 P 社元数据/素材域名与 Steam 商店域名允许被请求，其它一律拒绝。
/// </summary>
public static class OnlineHosts
{
    /// <summary>主题素材 CDN（实测图片 URL 均在此域名下）。</summary>
    public const string MetadataAssetsHost = "metadata-assets.paradox-interactive.com";

    /// <summary>GraphQL 元数据接口域名。</summary>
    public const string ApiHost = "api.paradox-interactive.com";

    /// <summary>Steam 商店接口域名（未安装游戏封面用）。</summary>
    public const string SteamStoreHost = "store.steampowered.com";

    /// <summary>
    /// Steam 商店图片 CDN。appdetails 返回的 <c>header_image</c> 已迁到
    /// <c>store_item_assets/steam/apps/&lt;appid&gt;/...</c>，库页大图 <c>library_hero.jpg</c> 也在同一主机。
    /// </summary>
    public const string SteamSharedCdnHost = "shared.akamai.steamstatic.com";

    /// <summary>Steam 旧版图片 CDN（老游戏的 <c>header.jpg</c> 仍指向这里，同域可取库页大图）。</summary>
    public const string SteamCloudflareCdnHost = "cdn.cloudflare.steamstatic.com";

    /// <summary>官方公告图 CDN（Braze content cards 的图片地址）。</summary>
    public const string BrazeImagesHost = "braze-images.com";

    /// <summary>Steam 用户内容 CDN（mods.thumbnailUrl 指向的 mod 缩略图）。</summary>
    public const string SteamUserContentHost = "images.steamusercontent.com";

    /// <summary>
    /// Steam 用户内容的老 CDN（Akamai 时代）。工坊详情页的画廊原图与部分正文配图仍指向这里，
    /// 实测真机日志里 30 条「素材域名不在白名单内」全部是它 —— 不放行会让详情页图片墙成片空白。
    /// 与 <see cref="SteamUserContentHost"/> 是同一批 ugc 图片，只是主机不同；只放行这一个精确主机。
    /// </summary>
    public const string SteamLegacyUserContentHost = "steamuserimages-a.akamaihd.net";

    /// <summary>
    /// Imgur 图床：Steam 创意工坊的简介配图大量放在这里（作者手写 BBCode 的 <c>[img]</c>），
    /// 不通融就只剩占位图标。只放行这两个精确主机，不做子域通配。
    /// </summary>
    public const string ImgurHost = "imgur.com";

    /// <summary>Imgur 图片直链主机（实际图片都在 <c>i.imgur.com</c>）。</summary>
    public const string ImgurImagesHost = "i.imgur.com";

    /// <summary>PDX Mods 内容 CDN（mod 封面、repository 文件与安装包都从这里取）。</summary>
    public const string ModsContentHost = "modscontent.paradox-interactive.com";

    /// <summary>PDX Mods 网页端（mod 详情页跳转用）。</summary>
    public const string ModsWebHost = "mods.paradoxplaza.com";

    /// <summary>Steam 创意工坊网页端（列表页解析 SSR 数据）。</summary>
    public const string SteamCommunityHost = "steamcommunity.com";

    /// <summary>
    /// Steam 社区官方素材 CDN。评论表情（<c>/economy/emoticon/&lt;name&gt;</c>）在这里。
    /// 本主机整体放行（Steam 头像/徽章/表情同域，按路径收窄会连带挡掉自检里
    /// <c>/avatars</c> 可下载的约定）；「这段内容是不是表情」由
    /// <see cref="SteamEmoticon"/> 负责识别，白名单不参与表情语义，也不做子域通配。
    /// </summary>
    public const string SteamCommunityAssetsHost = "community.fastly.steamstatic.com";

    /// <summary>Steam Web API（keyless 的 published file 详情接口）。</summary>
    public const string SteamApiHost = "api.steampowered.com";

    /// <summary>
    /// 内置免费翻译服务的主用主机（Google 翻译的公开 Web 接口）。
    /// 用户自填的 API 走「已授权主机」机制，不在这里写死。
    /// </summary>
    public const string TranslationHost = "translate.googleapis.com";

    /// <summary>
    /// 内置免费翻译服务的首选主机：谷歌翻译网页自己的公开接口
    /// （<c>translate.google.com/translate_a/t?client=dict-chrome-ex&amp;sl=auto&amp;tl=&amp;q=…</c>）。
    /// <para>
    /// 实测在网络对 <see cref="TranslationHost"/> 做按主机名阻断时，这台仍可连（TLS 握手正常），
    /// 而且它的 <c>translate_a/t</c> 支持一次带多个 <c>q</c>，整批译文一个请求就能拿回来。
    /// </para>
    /// </summary>
    public const string GoogleTranslateWebHost = "translate.google.com";

    /// <summary>
    /// 内置免费翻译服务的备用主机：谷歌 Chrome 词典扩展用的同一个公开接口
    /// （<c>clients5.google.com/translate_a/single?client=gtx&amp;dt=t</c>，返回结构与主用主机完全一致）。
    /// <para>
    /// 主用主机在部分网络（实测国内宽带）TLS 握手直接失败，而这台主机可直连；
    /// 两台都放行、由引擎按顺序回落，才能在「不开代理、不填密钥」时真的译出东西。
    /// </para>
    /// </summary>
    public const string Clients5TranslationHost = "clients5.google.com";

    /// <summary>
    /// 微软 Azure Translator 文本翻译接口（v3）。
    /// 需要订阅密钥与区域两个凭据，所以单独放行这一个精确主机。
    /// </summary>
    public const string MicrosoftTranslatorHost = "api.cognitiveservices.azure.com";

    /// <summary>
    /// 谷歌云端翻译（Cloud Translation）官方 REST 接口（v2）。
    /// 与 <see cref="TranslationHost"/>（谷歌公开网页端点、无需密钥）是两个不同主机。
    /// </summary>
    public const string GoogleCloudTranslationHost = "translation.googleapis.com";

    /// <summary>
    /// 免密钥的 MyMemory 翻译接口。
    /// 谷歌那几个端点在部分网络下不可达（TLS 握手失败），这台主机是实测可直连的兜底。
    /// </summary>
    public const string MyMemoryTranslationHost = "api.mymemory.translated.net";

    /// <summary>
    /// 本地翻译模型的下载源：Hugging Face（Index-Translate-2B 的 GGUF 权重）。
    /// 只放行精确主机名，模型文件走 <c>resolve/main/…</c> 直链。
    /// <para>
    /// 直链会 302 到 Hugging Face 的 CDN 主机，那个跳转由 HttpClient 自己跟随，
    /// 不再二次过白名单，所以这里只需要放行起始主机。
    /// </para>
    /// </summary>
    public const string HuggingFaceHost = "huggingface.co";

    /// <summary>
    /// Mozilla 翻译数据仓库（Bergamot 模型的官方来源）。
    /// 只放行精确主机名。
    /// </summary>
    public const string MozillaTranslationsHost = "storage.googleapis.com";

    /// <summary>
    /// 更新清单与安装包的托管入口（GitHub Releases 的 latest/download 链接）。
    /// 实际下载会 302 到 objects.githubusercontent.com，由 HttpClient 跟随，不再二次过白名单。
    /// </summary>
    public const string GitHubHost = "github.com";

    /// <summary>GitHub Release 资产重定向后的 CDN 主机（只作为显式备注，起始 URI 不经过它）。</summary>
    public const string GitHubReleaseAssetsHost = "objects.githubusercontent.com";

    /// <summary>
    /// 用户自行授权的额外主机（自填 OpenAI 兼容 API 的域名）。
    /// 授权后按精确主机名放行，仍然不做子域通配。
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> AuthorizedHosts =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>GetMetadata 的 GraphQL 端点（实测匿名可用）。</summary>
    public static Uri MetadataEndpoint { get; } = new("https://api.paradox-interactive.com/metadata/graphql");

    /// <summary>PDX Mods 列表/搜索端点（<c>POST /mods</c>，匿名可读）。</summary>
    public static Uri ModsSearchEndpoint { get; } = new("https://api.paradox-interactive.com/mods");

    /// <summary>Steam 创意工坊列表页（HTML + <c>valve-ssr-data</c>）。</summary>
    public static Uri SteamWorkshopBrowseEndpoint { get; } = new("https://steamcommunity.com/workshop/browse/");

    /// <summary>Steam 创意工坊物品页（作者主页、描述配图与评论区都在这份 HTML 里）。</summary>
    public static Uri SteamCommunityItemEndpoint { get; } = new("https://steamcommunity.com/sharedfiles/filedetails/");

    /// <summary>
    /// Steam 创意工坊评论翻页接口的前缀：<c>…/comment/PublishedFile_Public/render/{作者}/{文件}/</c>。
    /// <para>物品页只内嵌首屏评论，翻页由页面脚本请求这个地址，返回 JSON 里的 <c>comments_html</c>。</para>
    /// </summary>
    public static Uri SteamCommunityCommentEndpoint { get; } =
        new("https://steamcommunity.com/comment/PublishedFile_Public/render/");


    /// <summary>Steam 商店 appdetails（<c>filters=categories</c> 用来判定有没有创意工坊）。</summary>
    public static Uri SteamAppDetailsEndpoint { get; } = new("https://store.steampowered.com/api/appdetails");

    /// <summary>Steam keyless 的已发布文件详情（只吃 form-urlencoded）。</summary>
    public static Uri SteamPublishedFileDetailsEndpoint { get; } =
        new("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/");

    /// <summary>主机名是否在白名单内（大小写不敏感，只允许精确匹配，不允许子域）。</summary>
    public static bool IsAllowedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || IsUnsafeHost(host.Trim().TrimEnd('.')))
        {
            return false;
        }

        return string.Equals(host, MetadataAssetsHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, ApiHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamStoreHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamSharedCdnHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamCloudflareCdnHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, BrazeImagesHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamUserContentHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamLegacyUserContentHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, ImgurHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, ImgurImagesHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, ModsContentHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, ModsWebHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamCommunityHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamCommunityAssetsHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, SteamApiHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, TranslationHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, GoogleTranslateWebHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, Clients5TranslationHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, MicrosoftTranslatorHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, GoogleCloudTranslationHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, MyMemoryTranslationHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, HuggingFaceHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, MozillaTranslationsHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, GitHubHost, StringComparison.OrdinalIgnoreCase)
        || IsAuthorizedHost(host);
    }

    /// <summary>
    /// 授权一个额外主机（用户在设置页自填翻译 API 时调用）。
    /// 只放行精确主机名，不做子域通配；传 null/空白/非法主机一律忽略。
    /// </summary>
    /// <param name="host">主机名（不含协议、端口与路径）。</param>
    public static void AuthorizeHost(string? host)
    {
        var normalized = NormalizeHost(host);
        if (normalized is not null)
        {
            AuthorizedHosts[normalized] = byte.MaxValue;
        }
    }

    /// <summary>
    /// 授权用户自填的接口地址：只取其中的主机名做精确匹配，不放行子域。
    /// </summary>
    /// <param name="baseUrl">用户填的接口地址（可以带协议与路径）。</param>
    /// <returns>成功授权返回 true；地址为空或解析不出主机名返回 false。</returns>
    public static bool AuthorizeBaseUrl(string? baseUrl)
    {
        var host = NormalizeHost(baseUrl);
        if (host is null)
        {
            return false;
        }

        AuthorizedHosts[host] = byte.MaxValue;
        return true;
    }

    /// <summary>撤销之前授权的主机。</summary>
    /// <param name="host">主机名。</param>
    public static void RevokeHost(string? host)
    {
        var normalized = NormalizeHost(host);
        if (normalized is not null)
        {
            AuthorizedHosts.TryRemove(normalized, out _);
        }
    }

    /// <summary>主机是否已被用户授权。</summary>
    /// <param name="host">主机名。</param>
    public static bool IsAuthorizedHost(string? host)
    {
        var normalized = NormalizeHost(host);
        return normalized is not null && AuthorizedHosts.ContainsKey(normalized);
    }

    /// <summary>把用户填的主机名收拾成规范形式；非法输入返回 null。</summary>
    /// <param name="host">主机名或完整地址。</param>
    private static string? NormalizeHost(string? host)
    {
        var trimmed = host?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        // 允许用户直接贴完整地址；只取主机部分。
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
            {
                return null;
            }

            trimmed = parsed.Host;
        }

        trimmed = trimmed.Trim().TrimEnd('.');
        if (trimmed.Length == 0 || trimmed.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        // 安全出口：localhost / 环回 / 私有 / 保留地址一律不授权（用户自填接口也不例外）。
        if (IsUnsafeHost(trimmed))
        {
            return null;
        }

        return trimmed;
    }

    /// <summary>主机名是否是 localhost、环回、私有或保留地址（解析不出 IP 时不算，按普通域名处理）。</summary>
    private static bool IsUnsafeHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 纯 IP 字面量（IPv4/IPv6）直接判断。
        if (IPAddress.TryParse(host, out var ip))
        {
            return IsUnsafeIp(ip);
        }

        return false;
    }

    private static bool IsUnsafeIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 10                                  // 10/8
                || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31  // 172.16/12
                || bytes[0] == 192 && bytes[1] == 168              // 192.168/16
                || bytes[0] == 169 && bytes[1] == 254              // link-local
                || bytes[0] == 127                                  // loopback
                || bytes[0] == 0                                    // "this network"
                || bytes[0] >= 224;                                 // multicast / reserved
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                || ip.IsIPv4MappedToIPv6 && IsUnsafeIp(ip.MapToIPv4());
        }

        return false;
    }

    /// <summary>绝对 URI 是否可请求：必须是 http/https 且主机在白名单内。</summary>
    public static bool IsAllowed(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsAllowedHost(uri.Host);
    }
}
