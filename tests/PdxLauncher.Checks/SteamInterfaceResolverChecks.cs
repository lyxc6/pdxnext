namespace PdxLauncher.Checks;

using System.Runtime.InteropServices;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Steam;

/// <summary>
/// Steamworks 接口取法的自检：转发壳识别、候选版本表的前后顺序、判据（<c>accept</c>）的取舍、
/// 以及「拿不到就返回 0 而不是崩」这条底线。
/// <para>
/// 这里钉住的是这次修 V3 崩溃的**全部判定口径**，而判决本身在原生层（读导出入口的机器码），
/// 编译器与真机点测都看不见：判据宽松一格，宿主就重新变成 0xC0000005 必然崩溃；
/// 判据紧一格，好用的 DLL 会被误判成「不支持」，DLC 页又退回账号视图。
/// </para>
/// <para>
/// 全部离线跑：机器码用合成的字节数组，不加载任何 <c>steam_api64.dll</c>；
/// 只有「读真实模块」的两条用例需要 Windows，非 Windows 时只打印说明、不作断言。
/// </para>
/// </summary>
public static class SteamInterfaceResolverChecks
{
    /// <summary>合成代码段在测试进程里的基址（与真实模块无关，只用来算 rip 相对偏移）。</summary>
    private static readonly IntPtr FakeBase = new(0x1000_0000);

    public static int Run(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        CheckForwardSlotShapes();
        CheckVersionTableOrder();
        CheckAcceptFilter();
        CheckMissingFinderIsNotFatal();
        CheckRealModulePrologue();
        return 0;
    }

    /// <summary>三种转发壳形态都要认出来，真代码必须不被误认。</summary>
    private static void CheckForwardSlotShapes()
    {
        // FF 15 disp32 —— call qword ptr [rip+disp32]，CreamAPI loader 的访问器就是这种。
        var callShell = new byte[32];
        WriteCallShell(callShell, slotIndex: 16);
        var callSlot = SteamInterfaceResolver.FindForwardSlot(FakeBase, callShell);
        ChecksContext.Check("识别 call [rip+disp] 形态", callSlot is not null, Describe(callSlot));
        if (callSlot is not null)
        {
            ChecksContext.Equal("call 壳的槽地址", FakeBase + 16, callSlot.Value);
        }

        // FF 25 disp32 —— jmp qword ptr [rip+disp32]，Shutdown / SteamUserStats_v012 这种纯转发。
        var jmpShell = new byte[32];
        WriteJmpShell(jmpShell, slotIndex: 20);
        var jmpSlot = SteamInterfaceResolver.FindForwardSlot(FakeBase, jmpShell);
        ChecksContext.Check("识别 jmp [rip+disp] 形态", jmpSlot is not null, Describe(jmpSlot));
        if (jmpSlot is not null)
        {
            ChecksContext.Equal("jmp 壳的槽地址", FakeBase + 20, jmpSlot.Value);
        }

        // 48 8B 05 disp32 + 48 FF E0 —— mov rax, [rip+disp]; jmp rax，
        // ISteamUser_GetSteamID 这类「取函数指针再尾跳」的壳子。
        var movShell = new byte[32];
        WriteMovJmpShell(movShell, slotIndex: 24);
        var movSlot = SteamInterfaceResolver.FindForwardSlot(FakeBase, movShell);
        ChecksContext.Check("识别 mov [rip+disp]; jmp rax 形态", movSlot is not null, Describe(movSlot));
        if (movSlot is not null)
        {
            ChecksContext.Equal("mov 壳的槽地址", FakeBase + 24, movSlot.Value);
        }

        // 真代码：Valve 原版 SteamAPI_Init 的前导（push rsi; sub rsp,30; call [rip+...]）。
        // 它里面也有一次 call [rip+disp]，所以「有转发」不等于「是壳」——
        // 判据只看槽里的值，不看有没有转发指令。
        var realCode = new byte[]
        {
            0x40, 0x56,             // push rsi
            0x48, 0x83, 0xEC, 0x30, // sub rsp, 30h
            0xFF, 0x15, 0x00, 0x00, 0x00, 0x00, // call [rip+0]
            0x0F, 0xB6, 0xF0,       // movzx esi, al
            0x84, 0xC0,             // test al, al
        };
        var realSlot = SteamInterfaceResolver.FindForwardSlot(FakeBase, realCode);
        ChecksContext.Check(
            "真代码里也能算出转发目标地址（用于读槽值，不代表它是空壳）",
            realSlot is not null,
            Describe(realSlot));

        // 空数组 / 短机器码不能抛，只能返回 null。
        ChecksContext.Check("空机器码返回 null", SteamInterfaceResolver.FindForwardSlot(FakeBase, Array.Empty<byte>()) is null);
        ChecksContext.Check("短机器码返回 null", SteamInterfaceResolver.FindForwardSlot(FakeBase, new byte[4]) is null);

        // 地址为 0 的导出一律判不可调（这是 IsSafeToInvoke 的第一道闸）。
        ChecksContext.Check("地址为 0 的导出不可调", !SteamInterfaceResolver.IsSafeToInvoke(IntPtr.Zero));

        // 「空壳」与「有内容的壳」是两种结论，必须分得开 —— 这正是这次崩溃的分界线：
        // 槽里是 0 时调用等于 call qword ptr [0]（0xC0000005），槽里有函数指针才敢调。
        // 用一块自己分配的可写内存把两种情形都造出来，读完即释放。
        CheckShellSlotVerdicts();
    }

    /// <summary>
    /// 候选版本表的前后顺序是这次修复的核心口径之一，写反了不崩但会拿错数据。
    /// </summary>
    private static void CheckVersionTableOrder()
    {
        // Apps：008 必须排 009 前面。loader 只对 008 返回 cream_api.ini 的表
        // （实测 V3 507 条 / Stellaris 490 条），009 会直通 Steam 真目录（23 / 53 条）。
        // 顺序反了，DLC 页会把「补丁生效」判成「账号只有这些」，直接毁掉授权判定的结论。
        var apps = SteamInterfaceResolver.AppsVersions;
        ChecksContext.Equal("Apps 候选首位是 008（loader 的表挂在这条上）", "STEAMAPPS_INTERFACE_VERSION008", apps[0]);
        ChecksContext.Check("Apps 候选里仍有 009 作为回退", apps.Contains("STEAMAPPS_INTERFACE_VERSION009"));
        ChecksContext.Check("Apps 候选不含短名 SteamApps008（所有实测 DLL 都不认）", !apps.Contains("SteamApps008"));

        // UserStats：012 必须排在新版本串前面。旧 DLL 认 013 却返回错位对象
        // （GetNumAchievements 读出几亿的垃圾值），012 才是正确的 152 / 226 / 298。
        var stats = SteamInterfaceResolver.UserStatsVersions;
        ChecksContext.Equal("UserStats 候选首位是 012（旧 DLL 上只有它读数正确）", "STEAMUSERSTATS_INTERFACE_VERSION012", stats[0]);
        ChecksContext.Equal("UserStats 候选次位是 011", "STEAMUSERSTATS_INTERFACE_VERSION011", stats[1]);
        ChecksContext.Check("UserStats 候选仍保留 013（现行 SDK 只认它）", stats.Contains("STEAMUSERSTATS_INTERFACE_VERSION013"));

        // User：短名与规范名都要在候选里，loader 与 Valve 原版认的不是同一套。
        var user = SteamInterfaceResolver.UserVersions;
        ChecksContext.Check("User 候选含短名 SteamUser023", user.Contains("SteamUser023"));
        ChecksContext.Check("User 候选含规范名 STEAMUSER_INTERFACE_VERSION021", user.Contains("STEAMUSER_INTERFACE_VERSION021"));
        ChecksContext.Check("User 候选含更旧的 SteamUser020", user.Contains("SteamUser020"));

        // 工坊两族只走访问器（不走 FindOrCreate）：loader 对规范名会返回假对象。
        ChecksContext.Check(
            "UGC 走访问器表（21 起）",
            SteamInterfaceResolver.UgcAccessorVersions.Count > 0
            && SteamInterfaceResolver.UgcAccessorVersions[0] == 21);
        ChecksContext.Check(
            "RemoteStorage 走访问器表（16/14 都在）",
            SteamInterfaceResolver.RemoteStorageAccessorVersions.Contains(16)
            && SteamInterfaceResolver.RemoteStorageAccessorVersions.Contains(14));

        // 每条候选都非空且不重复：重复只会白多一次原生往返。
        foreach (var (name, list) in new (string, IReadOnlyList<string>)[]
        {
            ("User", SteamInterfaceResolver.UserVersions),
            ("Apps", SteamInterfaceResolver.AppsVersions),
            ("UserStats", SteamInterfaceResolver.UserStatsVersions),
            ("RemoteStorage", SteamInterfaceResolver.RemoteStorageVersions),
        })
        {
            ChecksContext.Check("候选表 " + name + " 无空项", list.All(v => !string.IsNullOrWhiteSpace(v)));
            ChecksContext.Equal("候选表 " + name + " 无重复", list.Count, list.Distinct(StringComparer.Ordinal).Count());
        }
    }

    /// <summary>
    /// <c>accept</c> 判据的取舍：判据说「不」就必须继续往下试，说「是」就停下并返回那个指针。
    /// 判据自己崩掉时按「不接受」处理，绝不能把异常泄到调用方。
    /// </summary>
    private static void CheckAcceptFilter()
    {
        // 用一个假候选表 + 假 finder 来驱动：不碰原生库，只验「判据决定停在哪一个」。
        var visited = new List<string>();
        var accepts = new Func<IntPtr, bool>[]
        {
            _ => false,
            _ => false,
            _ => true,
        };

        var chosen = ChooseCandidate(visited, accepts, out var chosenIndex);
        ChecksContext.Equal("判据连拒两次后停在第三个候选", 2, chosenIndex);
        // visited 含命中那一次：前两个被拒 + 第三个命中 = 3。
        ChecksContext.Equal("三个候选都被访问过（含命中的那个）", 3, visited.Count);
        ChecksContext.Check("返回的是判据认可的指针", chosen == CandidatePointer(2));

        // 全部拒绝 → 返回 0（调用方据此降级，而不是拿一个没验过的指针去用）。
        var allRejected = ChooseCandidate(new List<string>(), new[] { (Func<IntPtr, bool>)(_ => false), _ => false }, out var index);
        ChecksContext.Check("判据全拒时返回 0", allRejected == IntPtr.Zero, "index=" + index);

        // 判据抛异常 → 当成「不接受」，继续下一个，不把异常扔给调用方。
        var throwing = ChooseCandidate(
            new List<string>(),
            new Func<IntPtr, bool>[] { _ => throw new InvalidOperationException("boom"), _ => true },
            out var afterThrow);
        ChecksContext.Equal("判据抛异常后继续落到下一个候选", 1, afterThrow);

        // 判据抛异常且后面没有候选 → 0，且不抛。
        var throwOnly = ChooseCandidate(new List<string>(), new Func<IntPtr, bool>[] { _ => throw new InvalidOperationException("boom") }, out _);
        ChecksContext.Check("判据抛异常且无后备时返回 0", throwOnly == IntPtr.Zero);
    }

    /// <summary>
    /// 没有 <see cref="SteamInterfaceResolver.FinderExport"/> 的库只能是「拿不到」，不能崩。
    /// </summary>
    private static void CheckMissingFinderIsNotFatal()
    {
        ChecksContext.Check(
            "模块句柄为 0 时取接口返回 0（不尝试调用）",
            SteamInterfaceResolver.FindInterface(IntPtr.Zero, 1, SteamInterfaceResolver.AppsVersions) == IntPtr.Zero);

        ChecksContext.Check(
            "访问器前缀为空时返回 0",
            SteamInterfaceResolver.InvokeAccessor(IntPtr.Zero, "SteamAPI_SteamApps_v", new[] { 9, 8 }) == IntPtr.Zero);

        ChecksContext.Check(
            "版本号为空的访问器表返回 0",
            SteamInterfaceResolver.InvokeAccessor(IntPtr.Zero, "SteamAPI_SteamApps_v", Array.Empty<int>()) == IntPtr.Zero);

        ChecksContext.Check(
            "取不存在的导出返回 false 且地址为 0",
            !SteamInterfaceResolver.TryGetExport(IntPtr.Zero, "SteamAPI_DefinitelyNotHere", out var address)
            && address == IntPtr.Zero);

        // 空导出名不能抛。
        ChecksContext.Check(
            "空导出名返回 false",
            !SteamInterfaceResolver.TryGetExport(IntPtr.Zero, string.Empty, out _));
    }

    /// <summary>
    /// 在半真实的内存布局上验 <see cref="SteamInterfaceResolver.IsSafeToInvoke"/>：
    /// 合成一段「转发壳 + 槽」，槽里先放 0（loader 的真实状态）再放一个非 0 值，
    /// 断言前者判不可调、后者判可调。
    /// <para>
    /// 只用 <see cref="NativeLibrary"/> 拿一块可执行无关的内存（VirtualAlloc 走 Marshal），
    /// 不执行任何原生代码，也不加载 steam_api64.dll。
    /// </para>
    /// </summary>
    private static void CheckShellSlotVerdicts()
    {
        // 一块 256 字节：前 32 字节放壳代码，第 64 字节处放槽。
        const int size = 256;
        const int slotOffset = 64;
        var block = Marshal.AllocHGlobal(size);
        try
        {
            var zero = new byte[size];
            Marshal.Copy(zero, 0, block, size);

            // 写 `call [rip+disp]` 指向 slotOffset；disp = slotOffset - (6 + 0)。
            var shell = new byte[32];
            WriteCallShell(shell, slotIndex: slotOffset);
            Marshal.Copy(shell, 0, block, shell.Length);

            // 槽为 0 —— 这就是 V3 那份 CreamAPI loader 的真实状态。
            ChecksContext.Check(
                "槽为 0 的转发壳判不可调（正是本次崩溃的现场）",
                !SteamInterfaceResolver.IsSafeToInvoke(block));

            // 槽填一个非 0 值 —— 正常转发，可以调。
            Marshal.WriteIntPtr(block, slotOffset, new IntPtr(0x4242));
            ChecksContext.Check(
                "槽非 0 的转发壳判可调（正常转发不误伤）",
                SteamInterfaceResolver.IsSafeToInvoke(block));
        }
        finally
        {
            Marshal.FreeHGlobal(block);
        }
    }

    /// <summary>
    /// 在真实模块上验「真代码判可调、空壳判不可调」。只读进程内存，不执行原生代码。
    /// 非 Windows / 拿不到 kernel32 时只打印，不作断言（CI 上没意义）。
    /// </summary>
    private static void CheckRealModulePrologue()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("  info 非 Windows：跳过真实模块的转发壳判定（离线合成用例已覆盖）");
            return;
        }

        // kernel32 的导出都是真代码，没有转发槽：必须判可调。
        // 这不是「随便挑一个」，而是拿一个确定的真实现来验证「不误判」这一侧。
        if (!NativeLibrary.TryLoad("kernel32.dll", out var kernel32) || kernel32 == IntPtr.Zero)
        {
            Console.WriteLine("  info 加载 kernel32.dll 失败：跳过真实模块用例");
            return;
        }

        try
        {
            if (!SteamInterfaceResolver.TryGetExport(kernel32, "GetTickCount", out var realExport))
            {
                Console.WriteLine("  info kernel32 缺 GetTickCount 导出：跳过");
                return;
            }

            ChecksContext.Check(
                "kernel32 的真代码导出判为可调（不误伤真实实现）",
                SteamInterfaceResolver.IsSafeToInvoke(realExport),
                "0x" + realExport.ToString("x", System.Globalization.CultureInfo.InvariantCulture));

            // 不存在的导出不能凭空判可调。
            NativeLibrary.TryGetExport(kernel32, "PdxNextNotAnExport", out var missing);
            ChecksContext.Check("不存在的导出地址为 0 且判不可调", !SteamInterfaceResolver.IsSafeToInvoke(missing));
        }
        finally
        {
            NativeLibrary.Free(kernel32);
        }
    }

    /// <summary>
    /// 假的「按判据走候选表」循环，与 <see cref="SteamInterfaceResolver.FindInterface"/> 的选择语义一致。
    /// 抽出来是为了能在不加载原生库的前提下测判据取舍；生产实现见该类型。
    /// </summary>
    /// <param name="visited">被访问过的候选（顺序）。</param>
    /// <param name="accepts">每个候选的判据结果。</param>
    /// <param name="chosenIndex">命中的候选下标；未命中为 -1。</param>
    private static IntPtr ChooseCandidate(List<string> visited, Func<IntPtr, bool>[] accepts, out int chosenIndex)
    {
        for (var i = 0; i < accepts.Length; i++)
        {
            var candidate = CandidatePointer(i);
            visited.Add("#" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));

            bool ok;
            try
            {
                ok = accepts[i](candidate);
            }
            catch (Exception)
            {
                ok = false;
            }

            if (ok)
            {
                chosenIndex = i;
                return candidate;
            }
        }

        chosenIndex = -1;
        return IntPtr.Zero;
    }

    /// <summary>第 <paramref name="index"/> 个假候选指针（非 0 即可，值本身无意义）。</summary>
    private static IntPtr CandidatePointer(int index) => new(0x2000_0000 + (index * 0x10));

    /// <summary>写一段 <c>FF 15 disp32</c> 的转发壳，disp 指向 <paramref name="slotIndex"/>。</summary>
    private static void WriteCallShell(byte[] code, int slotIndex)
    {
        code[0] = 0x48;
        code[1] = 0x89;
        code[2] = 0x5C;
        code[3] = 0x24;
        code[4] = 0x08;
        code[5] = 0xFF;
        code[6] = 0x15;
        WriteDisp32(code, 7, slotIndex - 11);
    }

    /// <summary>写一段 <c>FF 25 disp32</c> 的转发壳，disp 指向 <paramref name="slotIndex"/>。</summary>
    private static void WriteJmpShell(byte[] code, int slotIndex)
    {
        code[0] = 0xFF;
        code[1] = 0x25;
        WriteDisp32(code, 2, slotIndex - 6);
    }

    /// <summary>写一段 <c>48 8B 05 disp32; 48 FF E0</c> 的转发壳，disp 指向 <paramref name="slotIndex"/>。</summary>
    private static void WriteMovJmpShell(byte[] code, int slotIndex)
    {
        code[0] = 0x48;
        code[1] = 0x8B;
        code[2] = 0x05;
        WriteDisp32(code, 3, slotIndex - 7);
        code[7] = 0x48;
        code[8] = 0xFF;
        code[9] = 0xE0;
    }

    /// <summary>把 <paramref name="value"/> 写成小端 disp32 落到 <paramref name="offset"/>。</summary>
    private static void WriteDisp32(byte[] code, int offset, int value)
    {
        BitConverter.TryWriteBytes(code.AsSpan(offset, 4), value);
    }

    /// <summary>把槽地址格式化成断言详情（null 时说清楚）。</summary>
    private static string Describe(IntPtr? slot) => slot is null
        ? "null"
        : "0x" + slot.Value.ToString("x", System.Globalization.CultureInfo.InvariantCulture);
}
