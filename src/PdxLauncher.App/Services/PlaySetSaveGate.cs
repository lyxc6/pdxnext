namespace PdxLauncher.App.Services;

/// <summary>
/// 播放集保存闸门：把「自动保存（Mods 页）」「DLC 保存（Dlc 页）」「激活集加载文件补写」串行化。
/// <para>
/// 三者都会「先读现状再整份写库」，并发时会互相把对方刚写的内容覆盖掉。共用一个
/// <see cref="SemaphoreSlim"/> 后同一时刻只有一个保存动作在跑，交错保存不再丢数据。
/// </para>
/// </summary>
public sealed class PlaySetSaveGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>进入保存临界区（不释放请勿调用）。</summary>
    public Task WaitAsync(CancellationToken cancellationToken) => _gate.WaitAsync(cancellationToken);

    /// <summary>离开保存临界区。</summary>
    public void Release() => _gate.Release();
}
