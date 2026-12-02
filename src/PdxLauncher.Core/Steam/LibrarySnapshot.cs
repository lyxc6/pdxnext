namespace PdxLauncher.Core.Steam;

/// <summary>
/// 全进程共享的 Steam 库列表快照：把「探测」与「消费」解耦，所有消费者读同一份缓存。
/// <para>
/// 库搬迁、拔掉移动硬盘、注册表失效之后调用 <see cref="Invalidate"/>，下次读
/// <see cref="Value"/> 会重新探测一次；不会再出现某个组件拿着旧的 Lazy 值不放的问题。
/// </para>
/// </summary>
public sealed class LibrarySnapshot
{
    private readonly Func<IReadOnlyList<string>> _probe;
    private readonly object _gate = new();
    private IReadOnlyList<string>? _value;

    /// <summary>构造；<paramref name="probe"/> 在首次读取或失效后再次读取时调用一次。</summary>
    public LibrarySnapshot(Func<IReadOnlyList<string>> probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>当前快照；首次访问时探测，之后一直复用直到 <see cref="Invalidate"/>。</summary>
    public IReadOnlyList<string> Value
    {
        get
        {
            lock (_gate)
            {
                if (_value is null)
                {
                    var probed = _probe() ?? Array.Empty<string>();
                    _value = probed.ToArray();
                }

                return _value;
            }
        }
    }

    /// <summary>让下一轮读取重新探测；不清空当前值，并发读仍然能看到一致的内容。</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _value = null;
        }
    }
}
