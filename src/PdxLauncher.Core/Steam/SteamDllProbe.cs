namespace PdxLauncher.Core.Steam;

using System.Globalization;
using System.Runtime.InteropServices;

/// <summary>
/// 直接加载游戏目录里那份 steam_api DLL，问 Steam「这些 DLC 授权了吗」。
/// <para>
/// 走 <see cref="NativeLibrary"/> 而不是静态 <c>DllImport</c>：静态解析器全进程只能绑一个
/// 路径，探测第二个游戏就会锁死；而且本类型现在只在 <c>--steam-host</c> 子进程里运行，
/// 每次只加载命令行指定的那一份 DLL。
/// </para>
/// <para>
/// 只读：不改游戏目录里的任何文件，也不联网；结束后必定 <c>SteamAPI_Shutdown</c> + Free。
/// </para>
/// <para>
/// <b>取接口一律走 <see cref="SteamInterfaceResolver"/></b>：CreamAPI 形态的 loader 把
/// <c>SteamAPI_SteamUser_v021()</c> / <c>SteamAPI_SteamApps_v008()</c> 编成转发槽为 0 的空壳，
/// 直接调就是 <c>call qword ptr [0]</c>（0xC0000005，托管 try/catch 拦不住）。详见该类型的说明。
/// </para>
/// <para>
/// 取 <c>ISteamUser</c> 只为读 SteamID64（界面展示与 <c>DisabledDLC</c> 采信闸门用），
/// 拿不到就退回 0，<b>不影响 DLC 表</b>——DLC 授权才是补丁是否生效的直接证据。
/// </para>
/// </summary>
internal sealed class SteamDllProbe : ISteamDllProbe
{
    /// <summary>喂给 steam_api 的环境变量名（与官方启动器的 <c>SteamAppId</c> 一致）。</summary>
    private const string AppIdVariable = "SteamAppId";

    private const string OwnerName = "DLC 授权探测";

    private const int NameBufferLength = 256;

    private const int InitFlatBufferLength = 1024;

    /// <summary>防止异常 DLL 报出离谱的 DLC 数量把界面拖死。</summary>
    private const uint MaxDlcCount = 8192;

    /// <inheritdoc />
    public SteamDllProbeResult Probe(string apiFilePath, int appId)
    {
        if (string.IsNullOrWhiteSpace(apiFilePath))
        {
            return SteamDllProbeResult.Fail(SteamProbeError.NoDll);
        }

        if (!OperatingSystem.IsWindows())
        {
            return SteamDllProbeResult.Fail(SteamProbeError.NotWindows);
        }

        IDisposable? session = null;
        var library = IntPtr.Zero;
        var initialized = false;
        var previousAppId = Environment.GetEnvironmentVariable(AppIdVariable);
        try
        {
            if (!SteamNativeSession.TryEnter(OwnerName, out session))
            {
                return SteamDllProbeResult.Fail(SteamProbeError.Busy);
            }

            Environment.SetEnvironmentVariable(
                AppIdVariable,
                appId.ToString(CultureInfo.InvariantCulture));

            library = NativeLibrary.Load(apiFilePath);

            if (TryGetDelegate<IsSteamRunningFn>(library, "SteamAPI_IsSteamRunning", out var isRunning)
                && isRunning is not null
                && isRunning() == 0)
            {
                return SteamDllProbeResult.Fail(SteamProbeError.SteamNotRunning);
            }

            initialized = Initialize(library);
            if (!initialized)
            {
                return SteamDllProbeResult.Fail(SteamProbeError.InitFailed);
            }

            return new SteamDllProbeResult(
                Initialized: true,
                SteamRunning: true,
                SteamId64: ReadSteamId(library),
                Dlcs: ReadDlcs(library),
                Error: null);
        }
        catch (DllNotFoundException ex)
        {
            return SteamDllProbeResult.Fail(SteamProbeError.NoDll, ex.Message);
        }
        catch (BadImageFormatException ex)
        {
            return SteamDllProbeResult.Fail(SteamProbeError.X86, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return SteamDllProbeResult.Fail(SteamProbeError.Native, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (library != IntPtr.Zero)
            {
                if (initialized)
                {
                    TryShutdown(library);
                }

                NativeLibrary.Free(library);
            }

            Environment.SetEnvironmentVariable(AppIdVariable, previousAppId);
            session?.Dispose();
        }
    }

    private static bool Initialize(IntPtr library)
    {
        // 启动器 sdk 里的 steam_api 暴露 InitFlat；游戏目录那份通常只有 Init / InitSafe。
        if (TryGetDelegate<InitFlatFn>(library, "SteamAPI_InitFlat", out var initFlat) && initFlat is not null)
        {
            var buffer = Marshal.AllocHGlobal(InitFlatBufferLength);
            try
            {
                Marshal.Copy(new byte[InitFlatBufferLength], 0, buffer, InitFlatBufferLength);

                if (initFlat(buffer) != 0)
                {
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        if (TryGetDelegate<InitFn>(library, "SteamAPI_Init", out var init) && init is not null && init() != 0)
        {
            return true;
        }

        if (TryGetDelegate<InitFn>(library, "SteamAPI_InitSafe", out var initSafe) && initSafe is not null && initSafe() != 0)
        {
            return true;
        }

        return false;
    }

    private static void TryShutdown(IntPtr library)
    {
        try
        {
            if (TryGetDelegate<ShutdownFn>(library, "SteamAPI_Shutdown", out var shutdown) && shutdown is not null)
            {
                shutdown();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 关不掉不影响判定结果，吞掉即可。
        }
    }

    private static ulong ReadSteamId(IntPtr library)
    {
        // 先问 FindOrCreate（所有实测 DLL 上都安全）；再退回版本化访问器，
        // 且只在确认转发槽非 0 时才真的调用。
        var user = SteamInterfaceResolver.FindInterface(library, ReadHSteamUser(library), SteamInterfaceResolver.UserVersions);
        if (user == IntPtr.Zero)
        {
            user = SteamInterfaceResolver.InvokeAccessor(
                library,
                "SteamAPI_SteamUser_v",
                new[] { 23, 22, 21, 20 });
        }

        if (user == IntPtr.Zero)
        {
            // 拿不到账号只是「这一行展示不了」，绝不该让整次探测失败。
            return 0;
        }

        if (!TryGetDelegate<GetSteamIdFn>(library, "SteamAPI_ISteamUser_GetSteamID", out var getSteamId)
            || getSteamId is null)
        {
            return 0;
        }

        try
        {
            return getSteamId(user);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// 取当前用户句柄；缺导出或调用失败时退回 1（Steam 的常规用户句柄值，
    /// 与 Valve 原版访问器内部用的 <c>SteamAPI_GetHSteamUser()</c> 默认情形一致）。
    /// </summary>
    /// <param name="library">已 Load 且已 Init 的模块句柄。</param>
    private static int ReadHSteamUser(IntPtr library)
    {
        if (!TryGetDelegate<GetHSteamUserFn>(library, "SteamAPI_GetHSteamUser", out var getHSteamUser)
            || getHSteamUser is null)
        {
            return 1;
        }

        try
        {
            return getHSteamUser();
        }
        catch (Exception)
        {
            return 1;
        }
    }

    /// <summary>
    /// DLC 源可用性判据：<c>GetDLCCount</c> 必须能读出来，且不超过 <see cref="MaxDlcCount"/>。
    /// <para>
    /// 这条防的是「版本串认了、对象却错位」：loader 对某些版本会返回一个假指针，读数是垃圾值。
    /// <b>0 不能算可用</b>：Valve 原版会认它不支持的版本串并返回一个恒 0 的对象
    /// （实测 SDK 版对 008 就是 0），而 loader 想要的那份表挂在 008 上 ——
    /// 停在 009 的 23 条就会把「补丁生效」判成「账号只有这些」。真·没有 DLC 的游戏
    /// 在正确版本上会读到合法的 <c>1..MaxDlcCount</c> 区间；读数离开这个区间就继续回退。
    /// </para>
    /// </summary>
    /// <param name="library">模块句柄。</param>
    /// <param name="apps">候选接口指针。</param>
    private static bool AcceptDlcSource(IntPtr library, IntPtr apps)
    {
        if (apps == IntPtr.Zero)
        {
            return false;
        }

        if (!TryGetDelegate<GetDlcCountFn>(library, "SteamAPI_ISteamApps_GetDLCCount", out var getCount)
            || getCount is null)
        {
            return false;
        }

        try
        {
            var count = getCount(apps);
            return count > 0 && count <= MaxDlcCount;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IReadOnlyList<SteamDlcOwnership> ReadDlcs(IntPtr library)
    {
        // 与 ReadSteamId 同理：FindOrCreate 优先，访问器兜底且先验槽。
        var apps = SteamInterfaceResolver.FindInterface(
            library,
            ReadHSteamUser(library),
            SteamInterfaceResolver.AppsVersions,
            candidate => AcceptDlcSource(library, candidate));

        if (apps == IntPtr.Zero)
        {
            // 一个候选都没验过（读数全是 0 或读不出）。再放一遍不带判据的取法：
            // 真·没有 DLC 的游戏会得到 count == 0 的空表（正确的结论），
            // 而不会因为「判据拒了 0」被误报成「DLL 不支持读 DLC」。
            apps = SteamInterfaceResolver.FindInterface(
                library,
                ReadHSteamUser(library),
                SteamInterfaceResolver.AppsVersions);
        }
        if (apps == IntPtr.Zero)
        {
            apps = SteamInterfaceResolver.InvokeAccessor(
                library,
                "SteamAPI_SteamApps_v",
                new[] { 9, 8 });
        }

        if (apps == IntPtr.Zero)
        {
            return Array.Empty<SteamDlcOwnership>();
        }

        if (!TryGetDelegate<GetDlcCountFn>(library, "SteamAPI_ISteamApps_GetDLCCount", out var getCount) || getCount is null)
        {
            return Array.Empty<SteamDlcOwnership>();
        }

        if (!TryGetDelegate<GetDlcDataFn>(library, "SteamAPI_ISteamApps_BGetDLCDataByIndex", out var getData) || getData is null)
        {
            return Array.Empty<SteamDlcOwnership>();
        }

        TryGetDelegate<BoolAppFn>(library, "SteamAPI_ISteamApps_BIsSubscribedApp", out var isSubscribed);
        TryGetDelegate<BoolAppFn>(library, "SteamAPI_ISteamApps_BIsDlcInstalled", out var isDlcInstalled);

        var count = getCount(apps);
        if (count > MaxDlcCount)
        {
            count = MaxDlcCount;
        }

        var results = new List<SteamDlcOwnership>((int)count);
        var buffer = Marshal.AllocHGlobal(NameBufferLength);
        try
        {
            for (uint index = 0; index < count; index++)
            {
                if (getData(apps, (int)index, out var dlcId, out var available, buffer, NameBufferLength) == 0)
                {
                    continue;
                }

                var name = Marshal.PtrToStringUTF8(buffer);
                if (string.IsNullOrWhiteSpace(name))
                {
                    // 官方启动器也把空名的条目滤掉。
                    continue;
                }

                var owned = (isSubscribed is not null && isSubscribed(apps, dlcId) != 0)
                    || (isDlcInstalled is not null && isDlcInstalled(apps, dlcId) != 0);

                results.Add(new SteamDlcOwnership(
                    dlcId.ToString(CultureInfo.InvariantCulture),
                    name!,
                    owned,
                    available != 0));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return results;
    }

    /// <summary>
    /// 绑定一个导出为委托；导出让「转发槽为 0 的空壳」时返回 false。
    /// <para>
    /// loader 会把一部分导出编成 <c>call/jmp qword ptr [槽]</c> 的壳子，槽里可能是 0 ——
    /// 那种导出绑出来一调就崩，所以绑定前先过一遍 <see cref="SteamInterfaceResolver.IsSafeToInvoke"/>。
    /// </para>
    /// </summary>
    private static bool TryGetDelegate<T>(IntPtr library, string exportName, out T? value)
        where T : Delegate
    {
        value = null;
        if (!SteamInterfaceResolver.TryGetExport(library, exportName, out var address)
            || !SteamInterfaceResolver.IsSafeToInvoke(address))
        {
            return false;
        }

        value = Marshal.GetDelegateForFunctionPointer<T>(address);
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte InitFlatFn(IntPtr errorBuffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte InitFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ShutdownFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsSteamRunningFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetHSteamUserFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetDlcCountFn(IntPtr apps);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte GetDlcDataFn(IntPtr apps, int index, out uint appId, out byte available, IntPtr nameBuffer, int nameLength);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolAppFn(IntPtr apps, uint appId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong GetSteamIdFn(IntPtr user);
}
