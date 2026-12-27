using Player.Core;
using Player.Core.Models;
using Player.Core.Video;

namespace Player.Core.Player;

/// <summary>
/// 视频播放引擎：FFmpeg 软解（视频 swscale 转 BGRA 上屏，音频 swr 重采样后 NAudio 输出），
/// 独立于音频 <see cref="VlcPlayer"/>。对外保留播放列表、状态、进度、音量与事件契约，
/// 画面帧通过 <see cref="FrameReady"/> 事件交给视频窗渲染。
/// </summary>
public sealed class VideoPlayer
{
    private static readonly Lazy<VideoPlayer> _instance = new(() => new VideoPlayer());
    public static VideoPlayer Instance => _instance.Value;

    private FFmpegVideoEngine? _engine;
    private Timer? _posTimer;

    /// <summary>当前播放的视频；无则为 null。</summary>
    public VideoTrack? Current { get; private set; }

    /// <summary>当前视频在播放列表中的索引；无播放为 -1。</summary>
    public int CurrentIndex { get; private set; } = -1;

    private int _volume = 80;

    /// <summary>待恢复的断点（毫秒）：媒体进入播放后一次性应用，随后清零。</summary>
    private double _pendingResumeMs;

    /// <summary>当前播放列表（与视频页列表同一批对象引用）。</summary>
    public List<VideoTrack> Playlist { get; } = new();

    /// <summary>当前是否正在播放。</summary>
    public bool IsPlaying => _engine?.IsPlaying ?? false;

    /// <summary>当前播放位置。</summary>
    public TimeSpan Time => TimeSpan.FromSeconds(_engine?.CurrentSeconds ?? 0);

    /// <summary>媒体总时长。</summary>
    public TimeSpan Length => _engine?.Length ?? TimeSpan.Zero;

    /// <summary>当前音量（0-100）。</summary>
    public int Volume => _volume;

    /// <summary>当前视频已切换。</summary>
    public event Action<VideoTrack?>? CurrentChanged;
    /// <summary>播放/暂停状态变化。</summary>
    public event Action<bool>? PlayingStateChanged;
    /// <summary>进度变化（当前位置 / 总时长）。</summary>
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    /// <summary>出错提示。</summary>
    public event Action<string>? ErrorOccurred;
    /// <summary>音量变化（参数为新音量 0-100）。</summary>
    public event Action<int>? VolumeChanged;
    /// <summary>一帧可上屏画面（后台线程触发，视频窗自行切线程）。</summary>
    public event Action<VideoFrame>? FrameReady;

    private VideoPlayer()
    {
        // 进度轮询：200ms 一次向 UI 广播位置与总时长
        _posTimer = new Timer(PollPosition, null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200));
    }

    private void PollPosition(object? state)
    {
        try
        {
            if (_engine is null) return;
            PositionChanged?.Invoke(Time, Length);
        }
        catch { }
    }

    /// <summary>用视频页列表刷新播放列表（保持与列表一致的顺序与对象引用）。</summary>
    public void SetPlaylist(IEnumerable<VideoTrack> tracks)
    {
        Playlist.Clear();
        foreach (var t in tracks) Playlist.Add(t);
        if (Current is not null && Playlist.IndexOf(Current) is var idx and >= 0)
            CurrentIndex = idx;
        else
            CurrentIndex = -1;
    }

    /// <summary>播放指定视频（本地文件或在线网址），自动定位其在列表中的索引。</summary>
    public void Play(VideoTrack track)
    {
        int idx = Playlist.IndexOf(track);
        if (idx < 0)
        {
            Playlist.Add(track);
            idx = Playlist.Count - 1;
        }
        PlayAt(idx);
    }

    /// <summary>直接播放列表中指定索引。</summary>
    public void PlayAt(int index)
    {
        if (index < 0 || index >= Playlist.Count) return;
        CurrentIndex = index;
        LoadMedia(Playlist[index]);
    }

    /// <summary>上一部：列表循环，队首回到队尾。</summary>
    public void Previous()
    {
        if (Playlist.Count == 0) return;
        int idx = CurrentIndex - 1;
        if (idx < 0) idx = Playlist.Count - 1;
        PlayAt(idx);
    }

    /// <summary>下一部：列表循环，队尾回到队首。</summary>
    public void Next()
    {
        if (Playlist.Count == 0) return;
        int idx = CurrentIndex + 1;
        if (idx >= Playlist.Count) idx = 0;
        PlayAt(idx);
    }

    /// <summary>加载媒体并播放；带断点恢复。</summary>
    private void LoadMedia(VideoTrack track)
    {
        Current = track;
        StopEngine();

        _pendingResumeMs = track.PositionMs > 0 ? track.PositionMs : 0;

        string? source = track.IsLocal
            ? string.IsNullOrEmpty(track.FilePath) ? null : track.FilePath
            : string.IsNullOrEmpty(track.Url) ? null : track.Url;
        if (string.IsNullOrEmpty(source))
        {
            ErrorOccurred?.Invoke("视频播放失败：地址为空");
            return;
        }

        try
        {
            var settings = SettingsStore.Load();
            var engine = new FFmpegVideoEngine();
            // 硬件后端由设置选择（自动选择/DXVA2/D3D11/NVIDIA CUDA）；初始化失败自动回退软解
            engine.EnableHardwareAccel = true;
            engine.HwBackend = settings.硬件加速后端;
            engine.OutputDevice = int.TryParse(settings.音频设备, out var vdn) ? vdn : -1;
            _engine = engine;

            engine.FrameReady += frame => FrameReady?.Invoke(frame);
            engine.PlayingStateChanged += p => PlayingStateChanged?.Invoke(p);
            engine.ErrorOccurred += e => ErrorOccurred?.Invoke(e);

            engine.Open(source);

            // 应用待恢复断点（媒体就绪后一次性 seek）
            if (_pendingResumeMs > 0)
            {
                engine.SeekTo(_pendingResumeMs / 1000.0);
                _pendingResumeMs = 0;
            }

            engine.SetVolume(_volume);
            engine.Play();
            CurrentChanged?.Invoke(track);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke("视频播放失败：" + ex.Message);
        }
    }

    /// <summary>暂停/继续切换；引擎异常只上报不抛出。</summary>
    public void TogglePause()
    {
        try { _engine?.TogglePause(); }
        catch (Exception ex) { ErrorOccurred?.Invoke("暂停/播放失败：" + ex.Message); }
    }

    /// <summary>停止并清空当前视频（不保存断点）。</summary>
    public void Stop()
    {
        StopEngine();
        Current = null;
        CurrentIndex = -1;
        CurrentChanged?.Invoke(null);
    }

    /// <summary>按相对比例 seek（0-1）。</summary>
    public void SeekRatio(float ratio)
    {
        if (_engine is null || Length <= TimeSpan.Zero) return;
        _engine.SeekTo(Length.TotalSeconds * Math.Clamp(ratio, 0f, 1f));
    }

    /// <summary>按毫秒偏移调整进度（deltaMs 可为负），越界自动夹取。</summary>
    public void SeekBy(int deltaMs)
    {
        if (_engine is null) return;
        double target = _engine.CurrentSeconds + deltaMs / 1000.0;
        if (Length > TimeSpan.Zero) target = Math.Min(target, Length.TotalSeconds);
        target = Math.Max(0, target);
        _engine.SeekTo(target);
    }

    /// <summary>
    /// 保存当前视频断点并落盘（仅在切去播歌曲等保留进度的路径调用）。
    /// </summary>
    public void SaveCurrentPosition()
    {
        if (Current is null || _engine is null) return;
        try { Current.PositionMs = _engine.CurrentSeconds * 1000.0; } catch { }
        VideoStore.Save(Playlist);
    }

    /// <summary>丢弃当前断点（直接关窗路径）：仅清空内存断点，不落盘。</summary>
    public void DiscardCurrentPosition()
    {
        if (Current is not null) Current.PositionMs = 0;
    }

    /// <summary>设置音量（0-100）。</summary>
    public void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        _engine?.SetVolume(_volume);
        VolumeChanged?.Invoke(_volume);
    }

    /// <summary>按步长调整音量（delta 可为负）。</summary>
    public void ChangeVolume(int delta) => SetVolume(_volume + delta);

    /// <summary>停止并释放当前引擎。</summary>
    private void StopEngine()
    {
        try { _engine?.Stop(); } catch { }
        try { _engine?.Dispose(); } catch { }
        _engine = null;
    }
}
