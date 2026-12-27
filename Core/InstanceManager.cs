using System.Threading;

namespace Player.Core;

/// <summary>
/// 单实例激活通道：互斥锁保证只运行一个实例；第二个实例不直接退出，
/// 而是通过命名事件通知首实例，由首实例在自身 UI 线程上把主窗口调出（显示/还原/前置）。
/// 事件为 AutoReset：每次 Set 唤醒一次等待循环。
/// </summary>
public static class InstanceManager
{
    /// <summary>激活信号事件名（与互斥锁同名体系，独立命名避免冲突）。</summary>
    private const string ActivateEventName = "RiceFlyme_Player_ActivateEvent";

    private static EventWaitHandle? _signal;

    /// <summary>首实例收到激活信号后触发（在后台等待线程上抛出，订阅方需自行切回 UI 线程）。</summary>
    public static event Action? ActivationRequested;

    /// <summary>首实例创建信号事件并启动后台等待循环（在取得互斥锁之后调用一次）。</summary>
    public static void CreateSignal()
    {
        try
        {
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _ = Task.Run(WaitLoop);
        }
        catch { /* 事件通道不可用时退化为普通单实例：第二实例直接退出 */ }
    }

    private static void WaitLoop()
    {
        var handle = _signal;
        if (handle is null) return;
        while (true)
        {
            try
            {
                if (!handle.WaitOne()) break;
                ActivationRequested?.Invoke();
            }
            catch { break; }
        }
    }

    /// <summary>第二实例调用：打开已存在的信号事件并置位，通知首实例唤起主窗口。</summary>
    public static void SignalExisting()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch { /* 通知失败不影响第二实例退出 */ }
    }
}
