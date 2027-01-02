using System.Collections.ObjectModel;
using NAudio.Wave;
using Player.Core;
using Player.Core.Download;
using Player.Core.Models;
using Player.Core.NetEase;

namespace Player.Core.Player;

/// <summary>
/// 音频播放引擎：FFmpeg 解封装解码 → swr 重采样为 S16 立体声 PCM，NAudio WaveOutEvent 输出，
/// 负责播放队列、播放/暂停/上下首/进度/音量/播放模式，并通过 .NET 事件向 UI 广播状态。
/// 纯音频运行；视频由独立的 <see cref="VideoPlayer"/>（FFmpeg 软解）渲染。
/// </summary>
public sealed class VlcPlayer
{
    private static VlcPlayer? _instance;
    /// <summary>全局唯一播放引擎。</summary>
    public static VlcPlayer Instance => _instance ??= new VlcPlayer();

    private IWavePlayer? _output;
    private FFmpegAudioDecoder? _decoder;
    private VolumeWaveProvider? _volProvider;

    /// <summary>播放倍速（变速变调，1.0 为原速）。</summary>
    private double _speed = 1.0;
    /// <summary>输出波形设备序号（-1 = 系统默认）。</summary>
    private int _outputDevice = -1;
    /// <summary>起播淡入时长（毫秒）。</summary>
    private float _fadeInMs;

    /// <summary>
    /// 正在播放队列（播放页"正在播放列表"数据源）。
    /// 用可观察集合：增删/插入自动通知 UI，播放页只需绑定一次，
    /// 避免整体替换/清空 ItemsSource 触发 Avalonia 容器生成器索引越界。
    /// </summary>
    public ObservableCollection<SongTrack> Queue { get; } = new();

    /// <summary>当前播放项在队列中的索引；无播放为 -1。</summary>
    public int CurrentIndex { get; private set; } = -1;

    /// <summary>当前播放歌曲。</summary>
    public SongTrack? Current => CurrentIndex >= 0 && CurrentIndex < Queue.Count ? Queue[CurrentIndex] : null;

    /// <summary>是否正在播放。</summary>
    public bool IsPlaying => _output is { PlaybackState: PlaybackState.Playing };

    /// <summary>当前播放模式（顺序播放/单曲循环/随机播放）。</summary>
    public string PlayMode => _playMode;

    /// <summary>当前歌词（播放时加载）。</summary>
    public List<LyricLine> Lyrics { get; private set; } = new();

    /// <summary>歌词时间偏移（秒）：正值歌词提前，负值滞后；桌面歌词与播放页共用同一口径。</summary>
    public double LyricOffsetSec { get; set; } = new();

    // ---------- 并发保护 ----------
    /// <summary>正在解析并加载新曲目，避免切歌重入叠加。</summary>
    private bool _loading;
    /// <summary>播放序号令牌：晚到的异步结果若令牌过期则丢弃，避免覆盖已切换的新曲。</summary>
    private int _playToken;

    /// <summary>程序化停止（切歌/清空）标记：阻止 PlaybackStopped 被误判为自然播完。</summary>
    private bool _manualStop;

    /// <summary>引擎加载串行门：同一时刻只允许一个曲目加载并构建输出设备，避免并发切歌时双开两首。</summary>
    private readonly SemaphoreSlim _playGate = new(1, 1);

    /// <summary>失败调度令牌：延迟跳下一首期间被手动切歌/停止时作废旧调度，避免叠加跳曲。</summary>
    private int _failScheduleToken;

    /// <summary>待恢复断点（毫秒）：媒体进入播放后一次性应用，随后清零（退出时保存、重启恢复）。</summary>
    private double _pendingResumeMs;

    /// <summary>执行“播放全部”前备份的上一次播放队列，供一键恢复。</summary>
    private List<SongTrack>? _previousQueue;
    /// <summary>备份队列中原当前项索引。</summary>
    private int _previousIndex;

    /// <summary>当前曲因缓存残缺被中断后的重试次数（仅重试一次，避免死循环）。</summary>
    private int _incompleteRetry;

    /// <summary>进度轮询定时器（向 UI 广播当前位置/总时长）。</summary>
    private Timer? _posTimer;

    /// <summary>加密音乐格式标识（kgm/kgma/kgg/vpr 等）：出现在扩展名或文件名分段中即判定加密缓存。</summary>
    private static readonly string[] EncryptedTags = { ".kgm.", ".kgma.", ".kgg.", ".vpr." };
    private static readonly string[] EncryptedExts = { ".kgm", ".kgma", ".kgg", ".vpr" };

    /// <summary>判定本地文件是否为加密缓存（加密格式无法正常解码，送进引擎会卡死）。</summary>
    public static bool IsEncryptedFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string name = Path.GetFileName(path);
        if (EncryptedExts.Contains(Path.GetExtension(name).ToLowerInvariant())) return true;
        foreach (var tag in EncryptedTags)
            if (name.Contains(tag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // ---------- UI 广播事件 ----------
    /// <summary>当前歌曲变化（参数为新歌曲，null=清空）。</summary>
    public event Action<SongTrack?>? CurrentChanged;
    /// <summary>播放/暂停状态变化。</summary>
    public event Action<bool>? PlayingStateChanged;
    /// <summary>进度变化（当前时间、总时长）。</summary>
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    /// <summary>歌词已加载。</summary>
    public event Action<List<LyricLine>>? LyricsLoaded;
    /// <summary>队列变化。</summary>
    public event Action? QueueChanged;
    /// <summary>播放模式变化（参数为新模式名：顺序播放/单曲循环/随机播放）。</summary>
    public event Action<string>? PlayModeChanged;
    /// <summary>出错提示。</summary>
    public event Action<string>? ErrorOccurred;
    /// <summary>音量变化（参数为新音量 0-100），供播放页/状态栏/托盘滑块回写同步。</summary>
    public event Action<int>? VolumeChanged;

    /// <summary>输出电平变化（0~1），供播放页波纹动画订阅。</summary>
    public event Action<float>? LevelChanged;

    /// <summary>最近一批输出 PCM 峰值电平（0~1）。</summary>
    public float CurrentLevel => _volProvider?.Level ?? 0f;

    private VlcPlayer()
    {
        // FFmpeg 原生库在首曲播放时由解码器 EnsureNativeLoaded 定位；此处无需启动系统 Media Foundation。

        // 启动即恢复设置音量：引擎为单一音量源，播放页/托盘菜单/弹出控制条均以此为准。
        int savedVolume = int.TryParse(SettingsStore.Load().音量, out int sv) ? Math.Clamp(sv, 0, 100) : 80;
        _volume = savedVolume;
        _preMuteVolume = _volume > 0 ? _volume : 80;

        var init = SettingsStore.Load();
        _speed = double.TryParse(init.倍速, out var sp) && sp > 0 ? sp : 1.0;
        _outputDevice = int.TryParse(init.音频设备, out var dn) ? dn : -1;
        _fadeInMs = Math.Clamp(float.TryParse(init.淡入淡出毫秒, out var fm) ? fm : 1000f, 0f, 60000f);

        // 进度轮询：200ms 一次，向 UI 广播位置与总时长
        _posTimer = new Timer(PollPosition, null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200));

        // 启动即从设置恢复播放模式（此处仅初始化内部状态，不广播事件；UI 初始化时各自读取）
        string savedMode = SettingsStore.Load().播放模式;
        if (KnownModes.Contains(savedMode)) _playMode = savedMode;

        // 清理过期在线缓存
        PruneOnlineCache();
    }

    /// <summary>进度轮询回调：读取当前解码器位置并广播；无媒体时静默。</summary>
    private void PollPosition(object? state)
    {
        try
        {
            LevelChanged?.Invoke(CurrentLevel);
            if (_decoder is null) return;

            var total = TotalLen;

            // 搜索接口不返回时长的音源（咪咕/音乐库等），起播解析出总时长后回填当前曲目；
            // 仅补“未知（Zero）”，不覆盖搜索阶段已有的准确时长。Duration 变更会通知列表刷新。
            // 此处位于线程池定时器，仅改单个属性（不碰 ObservableCollection），Avalonia 绑定会自动封送到 UI 线程。
            var current = Current;
            if (total > TimeSpan.Zero && current is not null && current.Duration <= TimeSpan.Zero)
                current.Duration = total;

            PositionChanged?.Invoke(CurrentPos, total);
        }
        catch { }
    }

    /// <summary>当前播放位置。</summary>
    private TimeSpan CurrentPos => _decoder?.CurrentTime ?? TimeSpan.Zero;
    /// <summary>媒体总时长。</summary>
    private TimeSpan TotalLen => _decoder?.Length ?? TimeSpan.Zero;

    /// <summary>合法播放模式集合。</summary>
    private static readonly string[] KnownModes = { "顺序播放", "单曲循环", "随机播放" };

    /// <summary>设置播放队列并从指定索引开始播放。</summary>
    public void SetQueueAndPlay(IEnumerable<SongTrack> tracks, int startIndex)
    {
        // 覆盖队列前先备份当前队列，供“恢复上一次列表”还原
        if (Queue.Count > 0)
        {
            _previousQueue = Queue.ToList();
            _previousIndex = Math.Clamp(CurrentIndex, 0, Queue.Count - 1);
        }
        _pendingResumeMs = 0;
        Queue.Clear();
        // 恢复历史失败置灰，使“播放全部”时失败曲在队列中可见且被自动跳过
        FailedTrackStore.ApplyAll(tracks);
        foreach (var t in tracks) Queue.Add(t);
        CurrentIndex = Math.Clamp(startIndex, 0, Math.Max(0, Queue.Count - 1));
        QueueChanged?.Invoke();
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>是否存在可恢复的上一次播放队列。</summary>
    public bool HasPreviousQueue => _previousQueue is { Count: >0 };

    /// <summary>恢复“播放全部”前备份的上一次播放队列，并从原当前项继续播放。</summary>
    public void RestorePreviousQueue()
    {
        if (_previousQueue is not { Count: >0 }) return;
        Queue.Clear();
        foreach (var t in _previousQueue) Queue.Add(t);
        CurrentIndex = Math.Clamp(_previousIndex, 0, Queue.Count - 1);
        QueueChanged?.Invoke();
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>
    /// 双击播放单首：不清空现有队列，只确保被双击的歌曲在队列中并播放。
    /// 已在队列中（本地按路径、在线按网易云 ID 判定）则直接切到该索引，不重复添加；
    /// 不在队列则追加到队尾再播放。
    /// </summary>
    public void PlayOnlyThis(SongTrack track)
    {
        int idx = FindInQueue(track);
        if (idx < 0)
        {
            // 用户主动双击：若该曲有历史失败记录，先清除置灰再尝试播放
            if (track.IsFailed) { FailedTrackStore.Clear(track); track.IsFailed = false; }
            Queue.Add(track);
            idx = Queue.Count - 1;
            QueueChanged?.Invoke();
        }
        else if (Queue[idx].IsFailed)
        {
            // 已在队列中的失败曲被手动双击：清除其失败标记后重试
            FailedTrackStore.Clear(Queue[idx]);
            Queue[idx].IsFailed = false;
        }
        CurrentIndex = idx;
        _pendingResumeMs = 0;
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>在队列中查找与指定歌曲相同的项：本地比文件路径，在线比网易云 ID。找不到返回 -1。</summary>
    private int FindInQueue(SongTrack track)
    {
        for (int i = 0; i < Queue.Count; i++)
        {
            var q = Queue[i];
            if (track.IsLocal && q.IsLocal &&
                string.Equals(q.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
                return i;
            if (!track.IsLocal && !q.IsLocal && SameOnline(track, q))
                return i;
        }
        return -1;
    }

    /// <summary>在线曲是否同一首：音源一致且对应曲目标识一致。</summary>
    private static bool SameOnline(SongTrack a, SongTrack b)
        => a.Source == b.Source
           && a.NetEaseId == b.NetEaseId
           && a.KuwoRid == b.KuwoRid
           && a.KugouHash == b.KugouHash
           && a.MiguId == b.MiguId;

    /// <summary>追加歌曲到队列。</summary>
    public void Enqueue(SongTrack track)
    {
        FailedTrackStore.Apply(track);
        Queue.Add(track);
        QueueChanged?.Invoke();
    }

    /// <summary>清空播放队列并停止播放（播放页队列右键"清空列表"）。</summary>
    public void ClearQueue()
    {
        if (Queue.Count == 0) return;
        StopEngine();
        Queue.Clear();
        CurrentIndex = -1;
        Lyrics = new List<LyricLine>();
        QueueChanged?.Invoke();
        CurrentChanged?.Invoke(null);
    }

    /// <summary>
    /// 从队列删除指定歌曲：
    /// - 删的是当前正在播放的歌曲：自动切到下一首（末首删除则回到队首）并继续播放；
    /// - 删除后队列为空：停止播放并复位播放器；
    /// - 删非当前项且位于当前项之前：当前索引前移，保持指向原正在播放的歌曲。
    /// </summary>
    public void Remove(SongTrack track)
    {
        int idx = FindInQueue(track);
        if (idx < 0) return;

        bool removingCurrent = idx == CurrentIndex;
        Queue.RemoveAt(idx);

        if (Queue.Count == 0)
        {
            StopEngine();
            CurrentIndex = -1;
            Lyrics = new List<LyricLine>();
            QueueChanged?.Invoke();
            CurrentChanged?.Invoke(null);
            return;
        }

        if (removingCurrent)
        {
            // 落到被删项后的位置继续播放；若删的是末首则回到队首
            CurrentIndex = idx >= Queue.Count ? 0 : idx;
            _loading = false;
            _ = PlayCurrentAsync();
        }
        else if (idx < CurrentIndex)
        {
            CurrentIndex--;
        }
        QueueChanged?.Invoke();
    }

    // ---------- 播放队列持久化：启动恢复（不自动播放）/ 退出保存 ----------

    /// <summary>
    /// 从 playback-state.json 恢复队列与当前项：仅重建列表、定位当前索引并广播刷新，
    /// 不自动开始播放（避免启动即发声）。文件缺失项已在存储层剔除。
    /// </summary>
    public void RestoreState()
    {
        var (tracks, savedIndex, positionMs) = PlaybackStateStore.Load();
        if (tracks.Count == 0) return;

        Queue.Clear();
        foreach (var t in tracks)
        {
            // 在线曲持久化的直链多为带时效签名的 CDN 地址或官方外链兜底，重启后可能已失效；
            // 恢复时清空，交由播放链路按当前音源重新解析全曲直链，避免喂给引擎过期地址卡死。
            if (!t.IsLocal) t.PlayUrl = null;
            Queue.Add(t);
        }
        // 恢复历史失败置灰（仅显示；自动播放当前项时会给一次重试机会）
        FailedTrackStore.ApplyAll(Queue);

        CurrentIndex = Math.Clamp(savedIndex, 0, Queue.Count - 1);
        // 保留退出时的播放位置：媒体下次进入播放后一次性 seek 到该断点
        _pendingResumeMs = positionMs > 0 ? positionMs : 0;
        Lyrics = new List<LyricLine>();
        QueueChanged?.Invoke();
        CurrentChanged?.Invoke(Current);
    }

    /// <summary>启动自动播放：加载并播放恢复出的当前项（断点由待恢复位置一次性应用）。</summary>
    public void PlayRestored()
    {
        if (Current is null) return;
        // 启动自动播放给当前项一次重试机会：清除历史失败置灰，音源可能已恢复
        if (Current.IsFailed) { FailedTrackStore.Clear(Current); Current.IsFailed = false; }
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>媒体进入播放后应用待恢复断点（若有），随后清零。</summary>
    private void ApplyPendingResume()
    {
        if (_pendingResumeMs <= 0 || _decoder is null) return;
        try
        {
            var target = TimeSpan.FromMilliseconds(_pendingResumeMs);
            if (target > TotalLen) target = TotalLen;
            _decoder.Seek(target);
        }
        catch { /* 断点不可用时从头播 */ }
        _pendingResumeMs = 0;
    }

    /// <summary>持久化当前队列、当前索引与播放位置（应用退出/挂起时调用）。</summary>
    public void SaveState()
    {
        double positionMs = CurrentPos.TotalMilliseconds;
        PlaybackStateStore.Save(Queue, CurrentIndex, positionMs);
    }

    /// <summary>
    /// 下一首播放：把歌曲插入到当前播放项之后，不打断当前播放；
    /// 若当前没有播放队列，则直接播放该歌曲。
    /// </summary>
    public void PlayNext(SongTrack track)
    {
        if (Queue.Count == 0 || CurrentIndex < 0)
        {
            SetQueueAndPlay(new[] { track }, 0);
            return;
        }
        Queue.Insert(CurrentIndex + 1, track);
        QueueChanged?.Invoke();
    }

    /// <summary>
    /// 直接播放队列中指定索引。自动跳歌（userInitiated=false）遇到失败曲顺延到下一有效曲目；
    /// 用户主动双击/右键播放（userInitiated=true）时先清除该曲失败标记再重试。
    /// </summary>
    public void PlayAt(int index, bool userInitiated = false)
    {
        if (index < 0 || index >= Queue.Count) return;
        if (Queue[index].IsFailed)
        {
            if (userInitiated)
            {
                FailedTrackStore.Clear(Queue[index]);
                Queue[index].IsFailed = false;
            }
            else
            {
                AdvanceToNextValid(index);
                return;
            }
        }
        // 双击/重复触发当前正在播放项时不再 Stop/重载同一媒体，避免原生解码器重复初始化卡死
        if (index == CurrentIndex && IsPlaying) return;
        // 主动切曲：作废旧失败曲的延迟跳曲调度，避免 3 秒后打断新曲
        ++_failScheduleToken;
        _pendingResumeMs = 0;
        CurrentIndex = index;
        // 主动切歌接管旧的加载锁；旧请求由令牌过期丢弃结果，避免失败跳转时下一首被 _loading 挡住
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>播放当前项（解析地址 → 建 reader → 播放）。带并发保护、令牌防过期覆盖与失败自动跳下一首。</summary>
    private async Task PlayCurrentAsync()
    {
        var track = Current;
        if (track is null) return;
        if (_loading) return;
        _loading = true;
        int token = ++_playToken;
        try
        {
            // 整个加载/解码打开过程放线程池，避免大文件或慢盘阻塞 UI 线程导致界面卡死
            await Task.Run(() => InnerPlayCurrent(track, token)).ConfigureAwait(false);
        }
        finally
        {
            // 仅当前有效令牌复位加载锁，避免过期旧请求清掉新接管请求的锁
            if (token == _playToken) _loading = false;
        }
    }

    /// <summary>实际加载并播放当前项；<paramref name="token"/> 用于丢弃过期结果。</summary>
    private async Task InnerPlayCurrent(SongTrack track, int token)
    {
        await _playGate.WaitAsync().ConfigureAwait(false);
        // 本次播放是否按在线曲处理（本地文件丢失但仍保留在线音源标识时会临时回退为 true）
        bool online = !track.IsLocal;
        try
        {
            // 加密缓存（kgm/kgg/kgma/vpr）：无法正常解码，前置拦截，避免送进引擎卡死
            if (track.IsLocal && IsEncryptedFile(track.FilePath))
            {
                HandleFailure(track, "加密格式无法播放：" + track.Title);
                return;
            }

            // 切歌先停止旧播放并释放旧解码器/输出设备：放在解析/下载之前，
            // 点击新歌立即打断旧曲，不必等新曲加载完才切换（避免右键播放拖十几秒才切）
            StopEngine();

            // 本地曲直接取文件路径；在线曲优先用已下载完成的本地文件，否则解析多候选直链，
            // 逐个做内容校验、缓存复用/下载与解码器预检，首个可用者播放，失败自动轮换下一音源。
            // 本地文件被删/移动时：仍保留在线音源标识则回退在线重新缓存，否则明确提示并跳过，
            // 不把不存在的路径喂给解码器（避免播放异常/卡死）。
            string? source = null;
            if (track.IsLocal)
            {
                if (!string.IsNullOrEmpty(track.FilePath) && File.Exists(track.FilePath))
                {
                    source = track.FilePath;
                }
                else if (HasOnlineIdentity(track))
                {
                    online = true; // 下载转本地后源文件丢失：按在线曲重新解析/缓存
                    source = null;
                    AppLog.Warn("本地文件缺失，回退在线音源：" + track.FilePath);
                }
                else
                {
                    HandleFailure(track, "本地文件不存在或已被移动、删除：" + track.FilePath);
                    return;
                }
            }
            if (online)
            {
                // 1) 用户已下载完成的同名同歌手文件优先，绕开在线坏链/坏缓存
                source = FindCompletedDownload(track);
                if (!string.IsNullOrEmpty(source) && !TryOpenDecoder(source, out string? downloadedError))
                {
                    // 已下载文件损坏/为加密格式：不删除用户文件，弃用后继续走在线候选重新获取
                    AppLog.Warn("已下载文件无法解码，改用在线音源：" + source + " | " + downloadedError);
                    source = null;
                }

                if (string.IsNullOrEmpty(source))
                {
                    string playQuality = SettingsStore.Load().播放音质;
                    var candidates = await MusicResolver
                        .ResolveCandidatesAsync(track, playQuality).ConfigureAwait(false);

                    // 兼容已回填的直链（如下载管理器/上次解析）：作为额外候选先做内容探测
                    if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(track.PlayUrl))
                    {
                        var probe = await AudioSniffer.ProbeAsync(track.PlayUrl).ConfigureAwait(false);
                        if (probe.IsAudio)
                            candidates.Add(new ResolvedSource(
                                probe.FinalUri ?? track.PlayUrl,
                                string.IsNullOrWhiteSpace(probe.Format)
                                    ? InferOnlineExt(track.PlayUrl) : probe.Format,
                                probe.TotalBytes));
                    }

                    if (candidates.Count == 0)
                    {
                        HandleFailure(track, "无法获取有效音源（可能无版权或网络受限）");
                        return;
                    }

                    string prefix = CacheKeyPrefix(track);
                    string? lastError = null;

                    foreach (var cand in candidates)
                    {
                        if (token != _playToken) return;   // 解析/下载期间已切歌，丢弃

                        // 复用同曲目的已有缓存（任意扩展名）；错误页/残缺缓存会在内部清理
                        string? cachePath = FindExistingCache(track);
                        if (string.IsNullOrEmpty(cachePath))
                        {
                            string ext = MusicResolver.NormalizeFormat(cand.Format);
                            cachePath = BuildCachePathForKey(prefix, ext);

                            bool ok = await Http.DownloadToFileAsync(cand.Url, cachePath).ConfigureAwait(false);
                            if (token != _playToken) return;
                            if (!ok)
                            {
                                lastError = "音源下载失败（链接可能已失效）";
                                TryDeleteFile(cachePath);
                                continue;
                            }

                            // 落盘内容校验：网页/JSON/XML 错误体删除并换下一候选
                            string? kind = AudioSniffer.DetectFile(cachePath);
                            if (kind == "text")
                            {
                                lastError = "音源返回的是网页或错误内容";
                                TryDeleteFile(cachePath);
                                continue;
                            }
                        }

                        // 解码器预检：损坏/残缺/不支持的编码在此暴露，删除坏缓存并轮换下一候选，
                        // 避免进入正式播放后才抛异常并被直接置灰
                        if (TryOpenDecoder(cachePath, out string? openError))
                        {
                            source = cachePath;
                            track.PlayUrl = cand.Url;
                            break;
                        }

                        lastError = string.IsNullOrWhiteSpace(openError) ? "解码器打开失败" : openError;
                        TryDeleteFile(cachePath);
                    }

                    if (string.IsNullOrEmpty(source))
                    {
                        HandleFailure(track, "所有音源均无法播放：" + lastError);
                        return;
                    }
                }
            }
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
            {
                HandleFailure(track, string.IsNullOrEmpty(source)
                    ? "无法获取播放地址"
                    : "缓存文件已被删除，无法播放，请重新获取音源");
                return;
            }

            // FFmpeg 解封装解码 → swr 重采样为 S16 立体声 PCM，再交 NAudio 波形输出
            _decoder = new FFmpegAudioDecoder(source);
            var waveProvider = new FFmpegWaveProvider(_decoder, _speed);
            _volProvider = new VolumeWaveProvider(waveProvider)
            {
                Volume = (float)(_volume / 100.0),
                FadeInMs = _fadeInMs,
            };

            _output = new WaveOutEvent { DeviceNumber = _outputDevice };
            _output.PlaybackStopped += OnPlaybackStopped;
            _output.Init(_volProvider);

            // 应用待恢复断点（媒体就绪后一次性 seek）
            ApplyPendingResume();

            _output.Play();
            _volProvider.BeginFadeIn();
            _incompleteRetry = 0;
            // 真正起播即清除失败置灰与持久化记录（后续若再中断会重新标记）
            if (track.IsFailed) track.IsFailed = false;
            FailedTrackStore.Clear(track);
            PlayingStateChanged?.Invoke(true);

            // 等待期间已切到别的曲：丢弃本次结果，不广播、不加载歌词
            if (token != _playToken) return;
            // 按当前歌曲恢复其专属歌词偏移（不再使用全局统一偏移）
            LyricOffsetSec = LyricOffsetStore.Get(track);
            CurrentChanged?.Invoke(track);
            Lyrics = new List<LyricLine>();
            if (online)
            {
                if (track.Source == "音乐库" && !string.IsNullOrEmpty(track.YinyuekuId))
                {
                    // 音乐库为聚合源，歌词/封面凭复合 id 自取；不做网易同名匹配，避免错版本封面与歌词
                    _ = LoadLyricsAsync(track);
                }
                else if (track.Source == "咪咕" && !string.IsNullOrEmpty(track.MiguId))
                {
                    // 咪咕为独立音源，歌词/封面凭复合 id 自取；不做网易同名匹配，避免错版本封面与歌词
                    _ = LoadLyricsAsync(track);
                }
                else if (!string.IsNullOrEmpty(track.NetEaseId))
                {
                    _ = LoadLyricsAsync(track);
                    _ = NetEaseClient.FillDetailAsync(track);
                }
                else
                {
                    // 酷狗/酷我等跨源曲目：按歌名+歌手匹配网易云，命中后回填封面/写真并拉取歌词；
                    // 未命中时 LoadLyricsAsync 会再用音乐库按歌名歌手严格兜底
                    _ = MatchLocalAndFillAsync(track);
                }
                StartOnlineLoadTimeout(token);
            }
            else
            {
                // 本地曲：后台按歌名+歌手匹配网易云，命中后回填写真/封面并加载歌词
                _ = MatchLocalAndFillAsync(track);
            }
        }
        catch (Exception ex)
        {
            // 在线缓存文件在打开/起播阶段被删除或损坏：删缓存并重新解析下载一次，避免直接置灰
            if (online && _incompleteRetry < 1)
            {
                _incompleteRetry++;
                DeleteAllCacheFor(track);
                track.PlayUrl = null;
                AppLog.Warn("播放初始化失败，删除缓存后重试：" + track.Title + " | " + ex.Message);
                // PlayCurrentAsync 开头有 _loading 守卫，旧调用尚未走到 finally，需先复位；
                // 新调用会递增 _playToken，旧 finally 因令牌不符不会再把 _loading 置回 false。
                _loading = false;
                _ = PlayCurrentAsync();
                return;
            }
            HandleFailure(track, "播放失败：" + ex.Message);
        }
        finally
        {
            _playGate.Release();
        }
    }

    /// <summary>停止并释放当前解码器与输出设备；<see cref="_manualStop"/> 阻止结束回调误判为自然播完。</summary>
    private void StopEngine()
    {
        _manualStop = true;
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }
        _output = null;
        try { _decoder?.Dispose(); } catch { }
        _decoder = null;
        _volProvider = null;
        // 结束回调可能异步触发；复位标记交由回调自身处理
        _manualStop = false;
    }

    /// <summary>输出设备播完/停止回调：区分自然结束与程序化停止。</summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            var cur = Current;
            if (cur is not null)
            {
                AppLog.Error($"播放中断：{cur.Title} | 位置 {CurrentPos:hh\\:mm\\:ss} / {TotalLen:hh\\:mm\\:ss} | 缓存 {CacheSizeText(cur)}", e.Exception);
                // 在线曲异常中断（缓存被删/损坏/网络错误）：先删缓存重下一次，不直接置灰；
                // 重试耗尽或本地曲再判失败。“远未播完”的位置判断仅用于无异常的自然中断分支。
                if (!cur.IsLocal && _incompleteRetry < 1)
                {
                    RetryCurrentAfterIncomplete();
                    return;
                }
                HandleFailure(cur, "播放出错：" + e.Exception.Message);
                return;
            }
            ErrorOccurred?.Invoke("播放出错：" + e.Exception.Message);
            return;
        }

        if (_manualStop)
        {
            // 程序化切歌/清空：不广播结束、不触发下一首
            PlayingStateChanged?.Invoke(false);
            return;
        }

        PlayingStateChanged?.Invoke(false);

        // 在线曲远未播完就中断：多为缓存残缺/试听片段，删除缓存后重试本曲一次，不直接跳下一首
        if (IsLikelyIncomplete())
        {
            RetryCurrentAfterIncomplete();
            return;
        }
        OnEndReached();
    }

    /// <summary>在线曲加载超时：8 秒内未进入播放且无总长，判定加载失败跳下一首（本地曲不启用，避免慢盘误杀）。</summary>
    private void StartOnlineLoadTimeout(int token)
    {
        _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ =>
        {
            try
            {
                if (token != _playToken) return;                 // 已切歌
                if (IsPlaying || TotalLen > TimeSpan.Zero) return; // 已正常起来
                var cur = Current;
                if (cur is not null) HandleFailure(cur, "在线曲目加载超时");
            }
            catch { /* 超时回调异常忽略 */ }
        }, TaskScheduler.Default);
    }

    /// <summary>判断在线曲是否在远未播完时中断（缓存残缺/试听片段）：位置不足声明时长八成即视为残缺；时长未知时起播早期中断也允许重试。</summary>
    private bool IsLikelyIncomplete()
    {
        var t = Current;
        if (t is null || t.IsLocal || _decoder is null) return false;
        var total = TotalLen;
        if (total <= TimeSpan.Zero) return CurrentPos.TotalSeconds < 20;
        return CurrentPos.TotalSeconds < total.TotalSeconds * 0.8;
    }

    /// <summary>读取当前在线曲缓存文件大小（供失败日志定位残缺/试听片段）。</summary>
    private static string CacheSizeText(SongTrack track)
    {
        try
        {
            string? p = FindExistingCache(track);
            return p is not null ? new FileInfo(p).Length + " B" : "无缓存";
        }
        catch { return "?"; }
    }

    /// <summary>残缺中断后删除缓存并重试当前曲一次；重试仍残缺则按自然结束处理跳下一首。</summary>
    private void RetryCurrentAfterIncomplete()
    {
        if (_incompleteRetry >= 1)
        {
            OnEndReached();
            return;
        }
        _incompleteRetry++;
        var t = Current;
        if (t is not null && !t.IsLocal)
        {
            // 删除该曲所有扩展名的缓存（可能是错误内容/残缺文件），清空直链强制重新解析并换源
            DeleteAllCacheFor(t);
            t.PlayUrl = null;
        }
        _loading = false;
        _ = PlayCurrentAsync();
    }

    /// <summary>是否仍保留可用于重新解析的在线音源标识（下载转本地后网易/酷我 id 可能被清空，仅酷狗保留 hash）。</summary>
    private static bool HasOnlineIdentity(SongTrack t) =>
        !string.IsNullOrWhiteSpace(t.NetEaseId) ||
        !string.IsNullOrWhiteSpace(t.KuwoRid) ||
        !string.IsNullOrWhiteSpace(t.KugouHash) ||
        !string.IsNullOrWhiteSpace(t.PlayUrl);

    /// <summary>在线曲缓存文件名前缀（音源+id，非法文件名字符替换为下划线），不含扩展名。</summary>
    private static string CacheKeyPrefix(SongTrack track)
    {
        string key = track.Source switch
        {
            "酷我" => "kuwo:" + (track.KuwoRid ?? ""),
            "酷狗" => "kg:" + (track.KugouHash ?? ""),
            "音乐库" => "yk:" + (track.YinyuekuId ?? ""),
            "咪咕" => "mg:" + (track.MiguId ?? ""),
            _ => "ne:" + (track.NetEaseId ?? ""),
        };
        foreach (char c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
        return key;
    }

    /// <summary>按前缀与扩展名生成缓存路径（扩展名由真实格式/直链推断）。</summary>
    private static string BuildCachePathForKey(string prefix, string ext)
    {
        string dir = SettingsStore.Load().ResolveCacheDir();
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, prefix + "." + MusicResolver.NormalizeFormat(ext));
    }

    /// <summary>生成在线曲本地缓存路径（兼容旧调用，扩展名按 URL 推断）。</summary>
    private static string BuildOnlineCachePath(SongTrack track, string url)
        => BuildCachePathForKey(CacheKeyPrefix(track), InferOnlineExt(url));

    /// <summary>删除某在线曲所有扩展名的缓存文件（坏缓存自愈/重试换源）。</summary>
    private static void DeleteAllCacheFor(SongTrack track)
    {
        try
        {
            string prefix = CacheKeyPrefix(track);
            string dir = SettingsStore.Load().ResolveCacheDir();
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, prefix + ".*"))
                TryDeleteFile(f);
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>解码器预检：能成功打开（封装/编码有效）返回 true；失败返回 false 与错误信息。</summary>
    private static bool TryOpenDecoder(string path, out string? error)
    {
        try
        {
            using var decoder = new FFmpegAudioDecoder(path);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 查找用户已下载完成且与当前在线曲匹配（歌名+歌手+时长）的本地文件，命中则直接播放，
    /// 避免重复走在线坏链。下载完成后曲目会被转成本地项并清空 id，因此按标题/歌手/时长匹配。
    /// </summary>
    private static string? FindCompletedDownload(SongTrack track)
    {
        try
        {
            foreach (var item in DownloadManager.Instance.Items)
            {
                if (item.Status == DownloadStatus.Completed
                    && !string.IsNullOrEmpty(item.FilePath)
                    && File.Exists(item.FilePath)
                    && SameSong(item.Track, track))
                    return item.FilePath;
            }

            foreach (var rec in DownloadHistory.Load())
            {
                if (!string.Equals(rec.Status, nameof(DownloadStatus.Completed), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrEmpty(rec.FilePath) || !File.Exists(rec.FilePath) || rec.Track is null)
                    continue;
                var saved = DownloadHistory.ToTrack(rec.Track);
                if (SameSong(saved, track)) return rec.FilePath;
            }
        }
        catch { }
        return null;
    }

    /// <summary>判断两首歌是否为同一首：标题归一化相等、歌手互不冲突、时长差不超过 3 秒。</summary>
    private static bool SameSong(SongTrack a, SongTrack b)
    {
        if (a is null || b is null) return false;
        string ta = NormSongTitle(a.Title);
        string tb = NormSongTitle(b.Title);
        if (ta.Length == 0 || !string.Equals(ta, tb, StringComparison.Ordinal)) return false;

        string aa = (a.Artist ?? "").Trim();
        string ab = (b.Artist ?? "").Trim();
        if (aa.Length > 0 && ab.Length > 0 &&
            !aa.Contains(ab, StringComparison.OrdinalIgnoreCase) &&
            !ab.Contains(aa, StringComparison.OrdinalIgnoreCase))
            return false;

        if (a.Duration.TotalSeconds > 0 && b.Duration.TotalSeconds > 0 &&
            Math.Abs(a.Duration.TotalSeconds - b.Duration.TotalSeconds) > 3)
            return false;

        return true;
    }

    private static string NormSongTitle(string? title)
        => new string((title ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

    /// <summary>
    /// 查找当前曲目的可复用缓存（按 音源+id 前缀匹配任意扩展名）。
    /// 明确是网页/JSON 错误页或明显残缺/试听片段的缓存直接删除；多个候选时取体积最大的
    /// 已知音频文件，魔数未知的二进制暂保留（交解码器判定，避免误删冷门编码）。
    /// </summary>
    private static string? FindExistingCache(SongTrack track)
    {
        string prefix = CacheKeyPrefix(track);
        string dir = SettingsStore.Load().ResolveCacheDir();
        if (!Directory.Exists(dir)) return null;

        string? best = null;
        long bestLen = -1;
        foreach (var file in Directory.EnumerateFiles(dir, prefix + ".*"))
        {
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length <= 0) { TryDeleteFile(file); continue; }

                string? kind = AudioSniffer.DetectFile(file);
                if (kind == "text") { TryDeleteFile(file); continue; }
                if (IsSuspiciouslySmall(track, fi.Length)) { TryDeleteFile(file); continue; }

                if (kind is not null)
                {
                    if (fi.Length > bestLen) { best = file; bestLen = fi.Length; }
                }
                else if (best is null)
                {
                    best = file;
                }
            }
            catch { }
        }
        return best;
    }

    /// <summary>判断缓存是否明显偏小（残缺/试听/错误页残留）：按声明时长以 64kbps 下限估算，低于六成视为可疑。</summary>
    private static bool IsSuspiciouslySmall(SongTrack track, long length)
    {
        double sec = track.Duration.TotalSeconds;
        if (sec <= 0) return length < 100 * 1024;
        long minBytes = (long)(sec * 8000);
        return length < minBytes * 0.6;
    }

    /// <summary>从直链推断扩展名（忽略查询串），默认 mp3。</summary>
    private static string InferOnlineExt(string url)    {
        try
        {
            string pathPart = new Uri(url).AbsolutePath;
            string got = Path.GetExtension(pathPart).TrimStart('.').ToLowerInvariant();
            if (!string.IsNullOrEmpty(got) && got.Length <= 5) return got;
        }
        catch { }
        return "mp3";
    }

    /// <summary>清理超过 1 天的在线缓存文件，避免目录无限膨胀。</summary>
    private static void PruneOnlineCache()
    {
        try
        {
            string dir = SettingsStore.Load().ResolveCacheDir();
            if (!Directory.Exists(dir)) return;
            var cutoff = DateTime.Now.AddDays(-1);
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    /// <summary>从 from 起向后找第一个未失败曲目（循环）；全失败返回 -1。</summary>
    private int NextValidIndex(int from)
    {
        if (Queue.Count == 0) return -1;
        for (int step = 1; step <= Queue.Count; step++)
        {
            int i = (from + step) % Queue.Count;
            if (!Queue[i].IsFailed) return i;
        }
        return -1;
    }

    /// <summary>从 from 起向前找第一个未失败曲目（循环）；全失败返回 -1。</summary>
    private int PrevValidIndex(int from)
    {
        if (Queue.Count == 0) return -1;
        for (int step = 1; step <= Queue.Count; step++)
        {
            int i = (from - step + Queue.Count) % Queue.Count;
            if (!Queue[i].IsFailed) return i;
        }
        return -1;
    }

    /// <summary>当前队列已无有效（未失败）曲目：停止并重置播放器状态。</summary>
    private void StopAndReset()
    {
        StopEngine();
        CurrentIndex = -1;
        _incompleteRetry = 0;
        CurrentChanged?.Invoke(null);
        PlayingStateChanged?.Invoke(false);
    }

    /// <summary>失败后处理：标记置灰、状态栏提示、延迟 3 秒跳下一首；无有效曲目则停止重置。</summary>
    private void HandleFailure(SongTrack track, string message)
    {
        AppLog.Error($"标记失败：{track.Title} | {message}");
        track.IsFailed = true;
        FailedTrackStore.Mark(track, message);
        ErrorOccurred?.Invoke(message);

        if (Queue.Count == 0 || Queue.All(t => t.IsFailed)) { StopAndReset(); return; }

        int token = ++_failScheduleToken;
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            try
            {
                if (token != _failScheduleToken) return;  // 期间已手动切歌/停止
                if (_manualStop) return;
                AdvanceToNextValid();
            }
            catch { /* 调度回调异常忽略 */ }
        }, TaskScheduler.Default);
    }

    /// <summary>跳到下一个有效曲目；全失败则停止重置。</summary>
    private void AdvanceToNextValid(int? from = null)
    {
        int idx = NextValidIndex(from ?? CurrentIndex);
        if (idx < 0) { StopAndReset(); return; }
        PlayAt(idx);
    }

    /// <summary>手动替换当前歌词（歌词搜索选曲后调用）：直接写回歌词集合并广播刷新，不重新解析音源。</summary>
    public void ApplyManualLyrics(List<LyricLine> lines)
    {
        Lyrics = lines ?? new List<LyricLine>();
        LyricsLoaded?.Invoke(Lyrics);
    }

    /// <summary>加载歌词并广播：本地归档 lrc 优先，联网拉取成功后落盘。</summary>
    private async Task LoadLyricsAsync(SongTrack track)    {
        var local = LyricStore.TryLoad(track);
        if (local is not null)
        {
            Lyrics = local;
            LyricsLoaded?.Invoke(Lyrics);
            return;
        }

        List<LyricLine>? lines = null;
        string? original = null;
        if (track.Source == "音乐库" && !string.IsNullOrEmpty(track.YinyuekuId))
        {
            // 音乐库聚合源：凭复合 id 取标准 LRC（含译文）
            (lines, original) = await YinyuekuClient.GetLyricWithRawAsync(track.YinyuekuId).ConfigureAwait(false);
        }
        else if (track.Source == "咪咕" && !string.IsNullOrEmpty(track.MiguId))
        {
            // 咪咕独立音源：凭复合 id 内 lyricUrl 取标准 LRC
            (lines, original) = await MiguClient.GetLyricWithRawAsync(track.MiguId).ConfigureAwait(false);
        }
        else if (!string.IsNullOrEmpty(track.NetEaseId))
        {
            (lines, original, _) = await NetEaseClient.GetLyricWithRawAsync(track.NetEaseId).ConfigureAwait(false);
        }
        else
        {
            // 酷我/酷狗等无网易 id：音乐库按歌名+歌手严格匹配兜底，避免切歌后残留上一首歌词
            (lines, original) = await YinyuekuClient.SearchBestLyricAsync(track.Title, track.Artist).ConfigureAwait(false);
        }

        Lyrics = lines ?? new List<LyricLine>();
        if (Lyrics.Count > 0) LyricStore.Save(track, original ?? "");
        LyricsLoaded?.Invoke(Lyrics);
    }

    /// <summary>本地曲在线匹配网易云：命中后回填封面/写真；本地同名 lrc 优先，否则联网拉词并落盘。</summary>
    private async Task MatchLocalAndFillAsync(SongTrack track)
    {
        // 先尝试按歌名+歌手匹配网易云，回填 id/封面/写真；随后统一走歌词加载：
        // 本地同名 lrc 优先，其次网易，未命中再由音乐库按歌名歌手严格兜底（并广播空列表清空旧词）。
        await NetEaseClient.MatchLocalAsync(track).ConfigureAwait(false);
        await LoadLyricsAsync(track).ConfigureAwait(false);
    }

    /// <summary>暂停/继续切换；引擎异常只上报不抛出，避免阻塞 UI 线程。</summary>
    public void TogglePause()
    {
        // 无队列或当前项为空：无可播放对象，直接忽略
        if (Current is null || Queue.Count == 0) return;
        // 正在解析/加载新曲：不并发打断原生引擎，等待本次加载结果，避免原生死锁/界面卡死
        if (_loading) return;
        try
        {
            if (IsPlaying)
            {
                _output?.Pause();
                PlayingStateChanged?.Invoke(false);
                return;
            }

            // 媒体尚未就绪（空解码器 / 加载失败 / 尚未读到总长）：重新走加载流程，
            // 避免对空媒体直接 Play 阻塞引擎；正常暂停的曲目 TotalLen>0，在此直接续播
            if (_decoder is null || TotalLen <= TimeSpan.Zero)
            {
                _loading = false;
                _ = PlayCurrentAsync();
                return;
            }
            _output?.Play();
            PlayingStateChanged?.Invoke(true);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke("暂停/播放失败：" + ex.Message);
        }
    }

    /// <summary>暂停（互斥切到视频时调用）；不切换状态，仅强制暂停。</summary>
    public void PauseEngine()
    {
        try { _output?.Pause(); } catch { }
        PlayingStateChanged?.Invoke(false);
    }

    /// <summary>恢复播放（从暂停处继续，互斥切回音乐时调用）。</summary>
    public void ResumeEngine()
    {
        try { _output?.Play(); } catch { }
        PlayingStateChanged?.Invoke(true);
    }

    /// <summary>停止。</summary>
    public void Stop()
    {
        ++_failScheduleToken;  // 停止/清空：作废待调度的失败延迟跳曲
        StopEngine();
        CurrentIndex = -1;
        CurrentChanged?.Invoke(null);
    }

    /// <summary>上一首。</summary>
    public void Previous()
    {
        if (Queue.Count == 0) return;
        int idx = PrevValidIndex(CurrentIndex);
        if (idx < 0) { StopAndReset(); return; }
        PlayAt(idx);
    }

    /// <summary>下一首（按播放模式处理，自动跳过失败曲目）。</summary>
    public void Next()
    {
        if (Queue.Count == 0) return;
        int idx = NextValidIndex(CurrentIndex);
        if (idx < 0) { StopAndReset(); return; }
        PlayAt(idx);
    }

    /// <summary>一曲播放结束：单曲循环重播本曲；随机/顺序均循环整个正在播放列表（末首回队首）。</summary>
    private void OnEndReached()
    {
        if (Queue.Count == 0) return;
        string mode = _playMode;
        if (mode == "单曲循环")
        {
            // 停止后重新加载本曲重播，避免 EndReached 后 Position/Play 状态异常
            StopEngine();
            _ = PlayCurrentAsync();
            return;
        }
        if (mode == "随机播放" && Queue.Count > 1)
        {
            var valid = Enumerable.Range(0, Queue.Count)
                .Where(i => !Queue[i].IsFailed && i != CurrentIndex).ToList();
            if (valid.Count == 0) { StopAndReset(); return; }
            PlayAt(valid[_random.Next(valid.Count)]);
            return;
        }
        // 顺序播放：播完整支队列后由 Next() 回到队首继续循环
        Next();
    }

    private readonly Random _random = new();

    private string _playMode = "顺序播放";
    /// <summary>设置播放模式：合法且与当前不同则更新并广播 PlayModeChanged，否则忽略。</summary>
    public void SetPlayMode(string mode)
    {
        if (!KnownModes.Contains(mode) || mode == _playMode) return;
        _playMode = mode;
        PlayModeChanged?.Invoke(mode);
    }

    /// <summary>按相对比例 seek（0-1）。</summary>
    public void SeekRatio(float ratio)
    {
        if (_decoder is null || TotalLen <= TimeSpan.Zero) return;
        _decoder.Seek(TimeSpan.FromSeconds(TotalLen.TotalSeconds * Math.Clamp(ratio, 0f, 1f)));
    }

    /// <summary>当前音量真值（0-100）。</summary>
    private int _volume = 80;

    /// <summary>静音前保留的音量，恢复静音时还原。</summary>
    private int _preMuteVolume = 80;

    /// <summary>设置音量（0-100）：先记到自有字段，再镜像到采样提供器并广播同步。</summary>
    public void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        if (_volProvider is not null) _volProvider.Volume = (float)(_volume / 100.0);
        VolumeChanged?.Invoke(_volume);
    }

    /// <summary>当前音量（0-100）。</summary>
    public int Volume => _volume;

    /// <summary>按步长调整音量（delta 可为负），并落盘保存设置。</summary>
    public void ChangeVolume(int delta)
    {
        int v = Math.Clamp(Volume + delta, 0, 100);
        SetVolume(v);
        PersistVolume(v);
    }

    /// <summary>直接设定音量（0-100）并落盘保存设置（弹窗滑块释放时调用）。</summary>
    public void SetVolumePersisted(int volume)
    {
        int v = Math.Clamp(volume, 0, 100);
        SetVolume(v);
        PersistVolume(v);
    }

    /// <summary>静音切换：静音前记住当前音量，取消静音时还原。</summary>
    public void ToggleMute()
    {
        if (_volume > 0)
        {
            _preMuteVolume = _volume;
            SetVolume(0);
        }
        else
        {
            SetVolume(_preMuteVolume <= 0 ? 80 : _preMuteVolume);
        }
    }

    /// <summary>音量写入设置持久化（与播放页保存口径一致）。</summary>
    private static void PersistVolume(int v)
    {
        var s = SettingsStore.Load();
        s.音量 = v.ToString();
        SettingsStore.Save(s);
    }

    /// <summary>当前倍速档位文本（如 1.0）。</summary>
    public string SpeedText => _speed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>切换倍速档位并持久化；正在播放则重建当前媒体应用新采样率。</summary>
    public void SetSpeed(string speedStr)
    {
        if (!PlayerSettings.KnownSpeeds.Contains(speedStr)) speedStr = "1.0";
        _speed = double.Parse(speedStr, System.Globalization.CultureInfo.InvariantCulture);
        var s = SettingsStore.Load();
        s.倍速 = speedStr;
        SettingsStore.Save(s);
        if (Current is not null) { _loading = false; _ = PlayCurrentAsync(); }
    }

    /// <summary>设置输出波形设备序号（-1=系统默认）并持久化；正在播放则重建输出。</summary>
    public void SetOutputDevice(int number)
    {
        _outputDevice = number;
        var s = SettingsStore.Load();
        s.音频设备 = number < 0 ? "" : number.ToString();
        SettingsStore.Save(s);
        if (Current is not null) { _loading = false; _ = PlayCurrentAsync(); }
    }
}
