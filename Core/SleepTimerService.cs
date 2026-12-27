using System.Diagnostics;
using Avalonia.Threading;
using Player.Core;

namespace Player.Core;

/// <summary>
/// 定时任务服务：支持「定时到指定时刻」「倒计时 N 分钟后」「播放 n 首后」触发，
/// 动作可为 暂停 / 退出程序 / 关机。每秒心跳一次；时间型触发后停止，避免重复动作。
/// 配置变更后由主窗调用 <see cref="Reload"/> 重置基准。
/// </summary>
public sealed class SleepTimerService
{
    private readonly DispatcherTimer _timer;
    private PlayerSettings _settings;
    private DateTime? _target;
    private bool _fired;
    /// <summary>“播放 n 首”模式已计数的曲目数。</summary>
    private int _songsCount;

    /// <summary>请求退出程序（由主窗订阅：保存状态、收托盘并结束生命周期）。关机动作也先触发一次以落盘。</summary>
    public event Action? ExitRequested;

    /// <summary>请求暂停播放（动作=暂停 时触发；不退出程序）。</summary>
    public event Action? PauseRequested;

    public SleepTimerService(PlayerSettings settings)
    {
        _settings = settings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        _timer.Start();
        Reload(settings);
    }

    /// <summary>按最新设置重算目标时刻；切换到「关闭 / 播放n首」时不安排时间动作。</summary>
    public void Reload(PlayerSettings settings)
    {
        _settings = settings;
        _fired = false;
        _songsCount = 0;
        _target = ComputeTarget(settings);
    }

    private static DateTime? ComputeTarget(PlayerSettings s)
    {
        if (s.定时模式 == "定时时刻")
        {
            if (TimeSpan.TryParse(s.定时时刻, out var t))
            {
                var today = DateTime.Today.Add(t);
                // 今天该时刻已过则排到明天同一时刻
                return today <= DateTime.Now ? today.AddDays(1) : today;
            }
            return null;
        }
        if (s.定时模式 == "倒计时" &&
            double.TryParse(s.倒计时分钟, out var mins) && mins > 0)
        {
            return DateTime.Now.AddMinutes(mins);
        }
        return null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_fired || _target is null) return;
        if (DateTime.Now < _target.Value) return;
        _fired = true;
        _timer.Stop();
        Fire();
    }

    /// <summary>每起播一首调用一次（仅“播放n首”模式计数）；达到首数后触发动作。</summary>
    public void RegisterSongStarted()
    {
        if (_fired || _settings.定时模式 != "播放n首") return;
        if (!int.TryParse(_settings.播放首数, out var n) || n <= 0) n = 5;
        if (++_songsCount >= n)
        {
            _fired = true;
            _timer.Stop();
            Fire();
        }
    }

    private void Fire()
    {
        try
        {
            switch (_settings.定时动作)
            {
                case "暂停":
                    PauseRequested?.Invoke();
                    break;
                case "关机":
                    // 先落盘当前播放状态与队列，再留 5 秒缓冲关机
                    ExitRequested?.Invoke();
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 5")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                    break;
                default: // 退出程序
                    ExitRequested?.Invoke();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("定时任务执行失败", ex);
        }
    }

    /// <summary>停止心跳（应用退出时调用）。</summary>
    public void Stop() => _timer.Stop();
}
