namespace PdxLauncher.Core.Steam;

using System.Runtime.InteropServices;

/// <summary>
/// 在已经 <c>SteamAPI_Init</c> 过的原生库里取一个 Steamworks 接口指针（<c>ISteamUser</c>、
/// <c>ISteamApps</c> 等），并且**绝不调用会崩的导出**。
/// <para>
/// <b>为什么不能直接调 <c>SteamAPI_SteamUser_v021()</c></b>：Valve 原版的这类导出是真代码
/// （内部走 <c>SteamInternal_FindOrCreateUserInterface</c>），但 CreamAPI 之类的代理 DLL 把它们
/// 编成了「<c>call [rip+disp]</c> → 转发槽」的壳子，并且**转发槽初值是 0**。一旦加载器没在某条
/// 初始化路径上把槽填掉（实测 V3 的 CreamAPI loader 在 <c>SteamAPI_Init</c> 成功之后槽仍然是 0），
/// 这次调用就是 <c>call qword ptr [0]</c> —— 0xC0000005 访问冲突，托管代码的 try/catch 拦不住
/// （崩溃发生时 CLR 自己也在同一个栈上）。这正是 <c>--steam-host probe</c> 必然崩溃的根因。
/// </para>
/// <para>
/// 可行路径只有一条：**先判断导出是不是「转发槽为 0 的空壳」，是就跳过；再从
/// <c>SteamInternal_FindOrCreateUserInterface(hUser, "STEAMAPPS_INTERFACE_VERSION008")</c>
/// 取接口**。后者在所有实测的 DLL 上都是真代码（Valve 原版、CreamAPI loader、自带的 SDK 版都可用），
/// 且用规范版本串而不是短名 <c>SteamApps008</c>：loader 只认规范长名，原版与 SDK 版两种都认。
/// </para>
/// <para>
/// 探针只读进程内内存（读导出入口的前若干字节），不执行任何原生代码，因此可以放在主进程里；
/// 真正的 <c>FindOrCreate</c> 调用仍只在 <c>--steam-host</c> 子进程里发生。
/// </para>
/// </summary>
public static class SteamInterfaceResolver
{
    /// <summary><c>SteamInternal_FindOrCreateUserInterface</c> 的导出名。</summary>
    public const string FinderExport = "SteamInternal_FindOrCreateUserInterface";

    /// <summary>取 <c>ISteamUser</c> 的候选版本串，从新到旧。</summary>
    /// <remarks>
    /// 两条都写：<c>SteamUser023</c> 是 Valve 原版 / SDK 版认的短名，
    /// <c>STEAMUSER_INTERFACE_VERSION021</c> 是旧版 Steamworks 头文件的规范名。
    /// 实测 loader 走 FindOrCreate 时短名也可用，但规范名更贴近 loader 内部按字符串建表的口径。
    /// </remarks>
    public static readonly IReadOnlyList<string> UserVersions = new[]
    {
        "SteamUser023",
        "SteamUser022",
        "SteamUser021",
        "SteamUser020",
        "STEAMUSER_INTERFACE_VERSION023",
        "STEAMUSER_INTERFACE_VERSION021",
        "STEAMUSER_INTERFACE_VERSION020",
    };

    /// <summary>取 <c>ISteamApps</c> 的候选版本串，从新到旧。</summary>
    /// <remarks>
    /// <b>008 必须排在 009 前面</b>：CreamAPI loader 只对 008 这条返回它的 <c>cream_api.ini</c> 表
    /// （实测 V3 507 条、Stellaris 490 条），对 009 则原样直通 Steam 目录（23 / 53 条）。
    /// DLC 页的「补丁生效」判定要的正是 loader 表，所以顺序不能反；Valve 原版 / SDK 版上
    /// 008 是 0 或等价的 23 条，回退到 009 也不会拿错。
    /// 短名 <c>SteamApps008</c> 在所有实测 DLL 上都不成立（loader 返回 0、原版也返回 0），故不列。
    /// </remarks>
    public static readonly IReadOnlyList<string> AppsVersions = new[]
    {
        "STEAMAPPS_INTERFACE_VERSION008",
        "STEAMAPPS_INTERFACE_VERSION009",
    };

    /// <summary>取 <c>ISteamUserStats</c> 的候选版本串，从新到旧。</summary>
    /// <remarks>
    /// <b>012 必须排在 013 前面</b>：旧版 DLL（V3 的 loader 与原版备份）认 013 但返回的是
    /// 一个「版本号对不上」的对象 —— 拿它调 <c>GetNumAchievements</c> 会读出几亿的垃圾值，
    /// 不崩但结果不可用。012 在那些 DLL 上是正确的 152 / 226 / 298。现行的 SDK 版反过来
    /// 只认 013，所以 013 仍留在候选里，由调用方的验证回调筛掉不可信的读数。
    /// </remarks>
    public static readonly IReadOnlyList<string> UserStatsVersions = new[]
    {
        "STEAMUSERSTATS_INTERFACE_VERSION012",
        "STEAMUSERSTATS_INTERFACE_VERSION011",
        "STEAMUSERSTATS_INTERFACE_VERSION013",
    };

    /// <summary>取 <c>ISteamUGC</c> 的候选版本串，从新到旧。</summary>
    /// <remarks>
    /// 这一族**只走版本化访问器**，不走 <see cref="FinderExport"/>：实测 loader 对
    /// <c>STEAMUGC_INTERFACE_VERSION021</c> 会返回一个非 0 的假对象，拿它调
    /// <c>GetNumSubscribedItems</c> 直接 0xC0000005。CreamAPI 本来就不实现工坊，
    /// 这里保持「拿不到就当不支持」，而不是硬取一个会崩的指针。
    /// </remarks>
    public static readonly IReadOnlyList<int> UgcAccessorVersions = new[] { 21, 20, 18, 17, 16, 15, 14, 13, 12 };

    /// <summary>取 <c>ISteamRemoteStorage</c> 的候选版本串，从新到旧。</summary>
    public static readonly IReadOnlyList<string> RemoteStorageVersions = new[]
    {
        "STEAMREMOTESTORAGE_INTERFACE_VERSION016",
        "STEAMREMOTESTORAGE_INTERFACE_VERSION014",
    };

    /// <summary><c>ISteamRemoteStorage</c> 的访问器版本号（<see cref="InvokeAccessor"/> 用）。</summary>
    public static readonly IReadOnlyList<int> RemoteStorageAccessorVersions = new[] { 16, 15, 14, 13 };

    /// <summary><c>SteamInternal_FindOrCreateUserInterface</c> 的签名（cdecl，返回接口指针）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr FindOrCreateInterfaceFn(int hSteamUser, IntPtr versionName);

    /// <summary>
    /// 取一个导出地址；不存在或地址为 0 时返回 false。
    /// </summary>
    /// <param name="library">已 <c>Load</c> 的模块句柄。</param>
    /// <param name="exportName">导出名。</param>
    /// <param name="address">导出地址。</param>
    public static bool TryGetExport(IntPtr library, string exportName, out IntPtr address)
    {
        address = IntPtr.Zero;
        if (library == IntPtr.Zero || string.IsNullOrEmpty(exportName))
        {
            return false;
        }

        return NativeLibrary.TryGetExport(library, exportName, out address) && address != IntPtr.Zero;
    }

    /// <summary>
    /// 这个导出能不能安全调用。
    /// <para>
    /// 只读入口处的最多 <see cref="ScanWindowBytes"/> 个字节找 <c>call/jmp [rip+disp32]</c> 形态：
    /// 找到就把转发槽的值读出来，槽为 0 即「空壳」，不能调；找不到（入口就是真代码）就算能调。
    /// 读不到内存时保守返回 false —— 宁可当成不可用去走 FindOrCreate，也不要赌一次访问冲突。
    /// </para>
    /// </summary>
    /// <param name="address">导出地址。</param>
    public static bool IsSafeToInvoke(IntPtr address)
    {
        if (address == IntPtr.Zero)
        {
            return false;
        }

        var slot = TryFindForwardSlot(address);
        if (slot is null)
        {
            // 不是转发壳：入口本身就是实现代码。
            return true;
        }

        try
        {
            return Marshal.ReadIntPtr(slot.Value) != IntPtr.Zero;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 按候选版本串从新到旧问 <see cref="FinderExport"/> 要接口；拿不到就返回 <see cref="IntPtr.Zero"/>。
    /// <para>
    /// <b>必须在 <c>SteamAPI_Init</c> 成功后调用</b>：Init 之前 <c>FindOrCreate</c> 拿到的是 0。
    /// 每次 <c>FindOrCreate</c> 失败都是返回 0 而不是崩溃，可以放心逐个版本试。
    /// </para>
    /// <para>
    /// 带 <paramref name="accept"/> 时，拿到指针还要再过一道「这个对象像是真的吗」：
    /// 旧版 DLL 会认某些版本串却返回一个错位的对象（调用不崩，读数却是几亿的垃圾值），
    /// 那种指针必须当成没拿到，让候选表继续往下试。判据由调用方给（各自知道什么读数是合理的）。
    /// </para>
    /// </summary>
    /// <param name="library">已 <c>Load</c> 且已 <c>Init</c> 的模块句柄。</param>
    /// <param name="hSteamUser">当前用户句柄（<c>SteamAPI_GetHSteamUser</c> 的返回值；拿不到可给 1）。</param>
    /// <param name="versions">候选版本串。</param>
    /// <param name="accept">可选的可用性判据；给定时返回 false 的指针会被丢弃。</param>
    /// <returns>接口指针；全试完仍拿不到时为 <see cref="IntPtr.Zero"/>。</returns>
    public static IntPtr FindInterface(
        IntPtr library,
        int hSteamUser,
        IReadOnlyList<string> versions,
        Func<IntPtr, bool>? accept = null)
    {
        if (!TryGetExport(library, FinderExport, out var finderAddress) || !IsSafeToInvoke(finderAddress))
        {
            return IntPtr.Zero;
        }

        FindOrCreateInterfaceFn finder;
        try
        {
            finder = Marshal.GetDelegateForFunctionPointer<FindOrCreateInterfaceFn>(finderAddress);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }

        foreach (var version in versions)
        {
            var result = TryFindInterface(finder, hSteamUser, version);
            if (result == IntPtr.Zero)
            {
                continue;
            }

            if (accept is null || SafeAccept(accept, result))
            {
                return result;
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 判据本身抛异常或崩不到时按「不接受」处理：判据说不出话的指针不值得再往下用。
    /// </summary>
    /// <param name="accept">调用方给的判据。</param>
    /// <param name="candidate">候选接口指针。</param>
    private static bool SafeAccept(Func<IntPtr, bool> accept, IntPtr candidate)
    {
        try
        {
            return accept(candidate);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>单个版本串的一次 <c>FindOrCreate</c>；抛异常或返回 0 都当成拿不到。</summary>
    /// <param name="finder">已绑定的 <c>FindOrCreate</c> 委托。</param>
    /// <param name="hSteamUser">当前用户句柄。</param>
    /// <param name="version">版本串。</param>
    public static IntPtr TryFindInterface(FindOrCreateInterfaceFn finder, int hSteamUser, string version)
    {
        ArgumentNullException.ThrowIfNull(finder);
        if (string.IsNullOrWhiteSpace(version))
        {
            return IntPtr.Zero;
        }

        IntPtr name = IntPtr.Zero;
        try
        {
            name = Marshal.StringToHGlobalAnsi(version);
            return finder(hSteamUser, name);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
        finally
        {
            if (name != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(name);
            }
        }
    }

    /// <summary>
    /// 按候选表取一个版本化访问器并调用它；只在确认可调时才碰。
    /// <para>
    /// 保留了访问器形态作为**第二条路**：有些裁剪过的 DLL 只导出访问器、不导出
    /// <see cref="FinderExport"/>。两条路都失败时返回 <see cref="IntPtr.Zero"/>。
    /// </para>
    /// </summary>
    /// <param name="library">已 <c>Load</c> 且已 <c>Init</c> 的模块句柄。</param>
    /// <param name="accessorPrefix">访问器前缀，例如 <c>SteamAPI_SteamApps_v</c>。</param>
    /// <param name="versions">版本号（三位补零前的整数）。</param>
    public static IntPtr InvokeAccessor(IntPtr library, string accessorPrefix, IReadOnlyList<int> versions)
    {
        if (library == IntPtr.Zero || string.IsNullOrEmpty(accessorPrefix) || versions is null)
        {
            return IntPtr.Zero;
        }

        foreach (var version in versions)
        {
            var exportName = accessorPrefix + version.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            if (!TryGetExport(library, exportName, out var address) || !IsSafeToInvoke(address))
            {
                continue;
            }

            try
            {
                var accessor = Marshal.GetDelegateForFunctionPointer<AccessorFn>(address);
                var result = accessor();
                if (result != IntPtr.Zero)
                {
                    return result;
                }
            }
            catch (Exception)
            {
                // 单个访问器不可用不影响后面的候选。
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 在入口处的机器码里找 <c>call/jmp qword ptr [rip+disp32]</code> 的转发槽地址。
    /// 找不到返回 null（说明入口是真代码，或者形态不认识）。
    /// </summary>
    /// <param name="address">导出地址。</param>
    private static IntPtr? TryFindForwardSlot(IntPtr address)
        => TryReadPrologue(address, out var prologue) ? FindForwardSlot(address, prologue) : null;

    /// <summary>读入口处的前 <see cref="ScanWindowBytes"/> 个字节；读不到返回 false。</summary>
    /// <param name="address">导出地址。</param>
    /// <param name="prologue">读到的机器码。</param>
    private static bool TryReadPrologue(IntPtr address, out byte[] prologue)
    {
        var buffer = new byte[ScanWindowBytes];
        try
        {
            Marshal.Copy(address, buffer, 0, buffer.Length);
            prologue = buffer;
            return true;
        }
        catch (Exception)
        {
            prologue = Array.Empty<byte>();
            return false;
        }
    }

    /// <summary>在机器码里匹配三种 x64 转发壳形态（见方法内注释）。</summary>
    /// <param name="address">入口地址（用于计算 rip 相对偏移）。</param>
    /// <param name="code">入口处机器码。</param>
    internal static IntPtr? FindForwardSlot(IntPtr address, byte[] code)
    {
        ArgumentNullException.ThrowIfNull(code);

        for (var i = 0; i + 7 <= code.Length; i++)
        {
            // FF 15 disp32 —— call qword ptr [rip+disp32]
            if (code[i] == 0xFF && code[i + 1] == 0x15)
            {
                return address + i + 6 + BitConverter.ToInt32(code, i + 2);
            }

            // FF 25 disp32 —— jmp qword ptr [rip+disp32]（SteamAPI_Shutdown 这类纯转发的形态）
            if (code[i] == 0xFF && code[i + 1] == 0x25)
            {
                return address + i + 6 + BitConverter.ToInt32(code, i + 2);
            }

            // 48 FF 25 disp32 —— 带 REX.W 前缀的 jmp qword ptr [rip+disp32]
            if (code[i] == 0x48 && code[i + 1] == 0xFF && code[i + 2] == 0x25 && i + 8 <= code.Length)
            {
                return address + i + 7 + BitConverter.ToInt32(code, i + 3);
            }

            // 48 8B 05 disp32 / 48 FF E0 —— mov rax, [rip+disp32]; jmp rax
            // ISteamUser_GetSteamID 这类「取函数指针再尾跳」的壳子是这种形态。
            if (code[i] == 0x48 && code[i + 1] == 0x8B && (code[i + 2] & 0xC7) == 0x05
                && i + 10 <= code.Length
                && code[i + 7] == 0x48 && code[i + 8] == 0xFF && code[i + 9] == 0xE0)
            {
                return address + i + 7 + BitConverter.ToInt32(code, i + 3);
            }
        }

        return null;
    }

    /// <summary>扫描窗口：覆盖 Valve 与常见 loader 的前导 <c>push</c> / <c>sub rsp</c> 后紧跟的一次转发。</summary>
    private const int ScanWindowBytes = 32;

    /// <summary>无参访问器（<c>SteamAPI_SteamXxx_vNNN</c>）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr AccessorFn();
}
