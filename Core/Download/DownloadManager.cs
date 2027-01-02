using System.Collections.ObjectModel;
using System.Net;
using Player.Core.Local;
using Player.Core.Models;
using Player.Core.NetEase;

namespace Player.Core.Download;

/// <summary>
/// 内置下载管理器（单例）：用 .NET HttpClient 流式下载在线歌曲，统一管理下载任务、
/// 进度与状态，支持断点续传、暂停/继续/取消/重试。命名规则与下载目录来自设置，
/// 不依赖任何外部下载工具。下载任务集合可观察，供下载页绑定与历史持久化。
/// </summary>
public sealed class DownloadManager
{
    private static DownloadManager? _instance;
    /// <summary>全局唯一下载管理器。</summary>
    public static DownloadManager Instance => _instance ??= new DownloadManager();

    /// <summary>下载任务集合（按加入顺序）。</summary>
    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>任务集合发生变化（增删/完成）时触发，用于触发历史持久化。</summary>
    public event Action? Changed;

    /// <summary>
    /// UI 线程调度器（由应用层注入，封装 Avalonia Dispatcher），用于把集合变更 marshal
    /// 到 UI 线程；未设置时直接在当前线程执行（单元测试场景）。
    /// </summary>
    public Action<Action>? MarshalToUi;

    /// <summary>在 UI 线程执行动作（已注入调度器时），保证 ObservableCollection 变更安全。</summary>
    private void OnUi(Action action)
    {
        if (MarshalToUi is null) action();
        else MarshalToUi(action);
    }

    /// <summary>每个任务的运行控制：取消令牌源与“暂停/取消”意图。</summary>
    private readonly Dictionary<string, TaskControl> _controls = new();
    /// <summary>每个任务解析出的多候选直链（内容无效/下载失败时轮换），按任务 Id 关联。</summary>
    private readonly Dictionary<string, List<ResolvedSource>> _candidates = new();
    private readonly object _controlLock = new();
    private readonly object _saveLock = new();

    private DownloadManager()
    {
        // 任务在离散状态节点（加入/暂停/完成/失败/取消/清空）触发 Changed 时自动落盘，
        // 保证应用崩溃或被强杀也不丢下载记录；下载中的高频进度更新不触发 Changed，不会频繁写盘。
        Changed += Persist;
    }

    /// <summary>自动持久化快照（先复制再写，缩小并发窗口；失败仅记录日志，不影响下载）。</summary>
    private void Persist()
    {
        try
        {
            List<DownloadItem> snapshot;
            lock (_saveLock)
            {
                snapshot = Items.ToList();
                DownloadHistory.Save(snapshot);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载历史自动保存失败", ex);
        }
    }

    /// <summary>任务运行控制信息。</summary>
    private sealed class TaskControl
    {
        public CancellationTokenSource Cts = new();
        /// <summary>true=用户暂停（保留半成品）；false=用户取消（删除半成品）。</summary>
        public bool PauseIntent;
    }

    // ---------- 启动下载 ----------

    /// <summary>
    /// 添加并开始下载一首歌曲。同一首歌（按音源 id）已有任务时直接返回原任务，避免重复。
    /// <paramref name="quality"/> 为右键下载子菜单选择的音质；为空时回退设置项“下载音质”（兼容旧入口）。
    /// 高档音源不可用时按 无损→高品质→普通 逐级降级解析与下载。
    /// </summary>
    public async Task<DownloadItem?> StartAsync(SongTrack track, string? quality = null)
    {
        if (string.IsNullOrEmpty(SourceKey(track))) return null;

        // 去重：同一音源同一曲目的任务（含已完成）直接复用
        var key = SourceKey(track);
        var existing = Items.FirstOrDefault(i =>
            SourceKey(i.Track) == key &&
            i.Status is not DownloadStatus.Canceled);
        if (existing is not null) return existing;

        var settings = SettingsStore.Load();

        // 下载音质：子菜单显式选择优先；未指定时回退旧设置项，再回退普通 MP3
        string requestedQuality = AudioQuality.Normalize(
            string.IsNullOrWhiteSpace(quality) ? settings.下载音质 : quality);
        string[] qualityChain = BuildQualityChain(requestedQuality);

        // 1. 按降级链逐档解析候选直链（已做内容校验，不复用播放缓存）；
        //    某一档无有效候选时自动尝试下一档（无损→高→普通），取首个有候选的档位。
        List<ResolvedSource> candidates = new();
        int qualityIndex = 0;
        for (int qi = 0; qi < qualityChain.Length; qi++)
        {
            var tierCandidates = await MusicResolver
                .ResolveCandidatesAsync(track, qualityChain[qi], qualityOrder: true).ConfigureAwait(false);
            if (tierCandidates.Count > 0)
            {
                candidates = tierCandidates;
                qualityIndex = qi;
                break;
            }
        }
        if (candidates.Count == 0) return null;
        var first = candidates[0];
        track.PlayUrl = first.Url;

        // 2. 推断扩展名：优先探测到的真实格式（魔数），其次 URL 扩展名
        string ext = MusicResolver.NormalizeFormat(
            string.IsNullOrWhiteSpace(first.Format) ? InferExtension(first.Url) : first.Format);

        // 3. 按设置构建文件名（清洗非法字符）
        string baseName = BuildBaseName(track, settings.下载命名);
        if (string.IsNullOrEmpty(baseName)) baseName = SourceKey(track);

        string dir = settings.ResolveDownloadDir();
        Directory.CreateDirectory(dir);

        // 已存在同主名音频且大小与远端一致：跳过下载，直接登记为本地音乐（不重复下载、不生成序号副本）。
        string? existingFile = await TryFindSameSizeFileAsync(dir, baseName, ext, candidates).ConfigureAwait(false);
        if (existingFile is not null)
        {
            // 同一文件已有完成记录（重复点击下载）时直接复用，避免堆积“已存在，跳过”历史项。
            var sameDone = Items.FirstOrDefault(i =>
                i.Status == DownloadStatus.Completed &&
                string.Equals(i.FilePath, existingFile, StringComparison.OrdinalIgnoreCase));
            if (sameDone is not null) return sameDone;

            long localLen = new FileInfo(existingFile).Length;
            var skipped = new DownloadItem(track, Path.GetFileName(existingFile), existingFile)
            {
                Status = DownloadStatus.Completed,
                TotalBytes = localLen,
                ReceivedBytes = localLen,
                FinishedAt = DateTime.UtcNow,
                SkippedExisting = true,
            };
            OnUi(() =>
            {
                Items.Add(skipped);
                Changed?.Invoke();
            });
            RegisterAsLocal(skipped);
            return skipped;
        }

        // 大小不一致或无法判定时，重名追加序号，绝不覆盖已有文件
        string file = Path.Combine(dir, baseName + "." + ext);
        int n = 1;
        while (File.Exists(file))
        {
            file = Path.Combine(dir, baseName + " (" + n + ")." + ext);
            n++;
        }

        var item = new DownloadItem(track, Path.GetFileName(file), file)
        {
            RequestedQuality = requestedQuality,
            QualityChain = qualityChain,
            QualityIndex = qualityIndex,
        };
        lock (_controlLock)
        {
            _controls[item.Id] = new TaskControl();
            _candidates[item.Id] = candidates;
        }
        // 集合变更 marshal 到 UI 线程（StartAsync 可能因 ConfigureAwait(false) 处于后台线程）
        OnUi(() =>
        {
            Items.Add(item);
            Changed?.Invoke();
        });

        _ = Task.Run(() => RunDownloadAsync(item));
        return item;
    }

    /// <summary>
    /// 在下载目录查找与目标主名一致、字节大小与远端完全相同的已存在音频，用于跳过重复下载。
    /// 先匹配期望扩展名的精确文件，再匹配同主名其它受支持音频扩展名（上次真实格式可能不同）。
    /// 远端大小取不到、本地是网页错误体或大小不一致时返回 null，调用方按重名序号下载，不覆盖用户文件。
    /// </summary>
    private async Task<string?> TryFindSameSizeFileAsync(
        string dir, string baseName, string expectedExt, List<ResolvedSource> candidates)
    {
        try
        {
            // 枚举目录全部音频并按“主名完全相等”匹配（不使用 baseName.* 搜索模式，
            // 避免歌名含 [ ] 等字符时被 .NET 当作通配符；主名不等也天然排除 “歌名 (1).mp3” 序号副本）。
            var localFiles = new List<string>();
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string fe = Path.GetExtension(f).ToLowerInvariant();
                if (!Array.Exists(LocalLibrary.SupportedExtensions, e => e == fe)) continue;
                if (!string.Equals(Path.GetFileNameWithoutExtension(f), baseName,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (!localFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                    localFiles.Add(f);
            }
            if (localFiles.Count == 0) return null;

            // 远端总大小：优先候选自带探测值；缺失时对各候选发 Range 探测（仅在确有本地同名文件时才请求）。
            long remoteSize = candidates.FirstOrDefault()?.SizeBytes ?? 0;
            if (remoteSize <= 0)
            {
                foreach (var c in candidates)
                {
                    var probe = await AudioSniffer.ProbeAsync(c.Url).ConfigureAwait(false);
                    if (probe.IsAudio && probe.TotalBytes is long ps && ps > 0)
                    {
                        remoteSize = ps;
                        break;
                    }
                }
            }
            if (remoteSize <= 0) return null; // 无法判定大小：不冒险跳过

            foreach (var f in localFiles)
            {
                long len = new FileInfo(f).Length;
                if (len != remoteSize) continue;
                if (AudioSniffer.DetectFile(f) == "text") continue; // 排除“mp3 实为网页”的错误落盘
                return f;
            }
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("检查已存在下载文件失败，按新下载处理", ex);
            return null;
        }
    }

    // ---------- 暂停 / 继续 / 取消 / 重试 ----------

    /// <summary>暂停任务：取消当前请求但保留已下载部分，可断点续传。</summary>
    public void Pause(DownloadItem item)
    {
        if (!item.CanPause) return;
        var ctl = GetControl(item);
        if (ctl is null) return;
        ctl.PauseIntent = true;
        ctl.Cts.Cancel();
    }

    /// <summary>继续任务：基于已有半成品断点续传（服务器不支持则重下）。</summary>
    public void Resume(DownloadItem item)
    {
        if (!item.CanResume) return;
        ReplaceControl(item);
        item.Status = DownloadStatus.Queued;
        item.ErrorMessage = null;
        _ = Task.Run(() => RunDownloadAsync(item));
    }

    /// <summary>取消任务：取消请求并删除半成品文件。</summary>
    public void Cancel(DownloadItem item)
    {
        if (!item.IsActive && item.Status != DownloadStatus.Paused) return;
        var ctl = GetControl(item);
        if (ctl is not null)
        {
            ctl.PauseIntent = false;
            ctl.Cts.Cancel();
        }
        else
        {
            // 无运行控制（理论上不会到这），直接收尾
            FinalizeCanceled(item);
        }
    }

    /// <summary>重试失败任务：删除半成品后重新下载。</summary>
    public void Retry(DownloadItem item)
    {
        if (item.Status != DownloadStatus.Failed) return;
        TryDelete(item.FilePath);
        item.ReceivedBytes = 0;
        item.TotalBytes = 0;
        item.ErrorMessage = null;
        // 重试时丢弃旧候选，从用户最初选择的音质档重新解析（旧直链可能已失效）
        item.QualityIndex = 0;
        lock (_controlLock) _candidates.Remove(item.Id);
        ReplaceControl(item);
        _ = Task.Run(() => RunDownloadAsync(item));
    }

    /// <summary>下载音质降级链：无损无效→高品质→普通；高品质无效→普通；普通仅自身。</summary>
    private static string[] BuildQualityChain(string quality) => AudioQuality.Normalize(quality) switch
    {
        AudioQuality.Lossless => new[] { AudioQuality.Lossless, AudioQuality.High, AudioQuality.Standard },
        AudioQuality.High => new[] { AudioQuality.High, AudioQuality.Standard },
        _ => new[] { AudioQuality.Standard },
    };

    /// <summary>移除所有非活动（已完成/失败/取消）任务项；活动任务保留。</summary>
    public void ClearFinished()
    {
        var done = Items.Where(i =>
            i.Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Canceled).ToList();
        foreach (var i in done)
        {
            Items.Remove(i);
            lock (_controlLock) _controls.Remove(i.Id);
        }
        Changed?.Invoke();
    }

    /// <summary>仅移除已完成项（保留失败/取消记录）。</summary>
    public void ClearCompletedOnly()
    {
        var done = Items.Where(i => i.Status == DownloadStatus.Completed).ToList();
        foreach (var i in done)
        {
            Items.Remove(i);
            lock (_controlLock) _controls.Remove(i.Id);
        }
        Changed?.Invoke();
    }

    // ---------- 持久化：启动恢复 / 退出保存 ----------

    /// <summary>
    /// 启动时从 downloads.json 重建任务：已完成项保留为历史；
    /// 下载中/排队（上次异常退出）恢复为暂停；暂停/失败项原样恢复。不自动开始下载。
    /// </summary>
    public void Restore()
    {
        foreach (var rec in DownloadHistory.Load())
        {
            if (rec.Track is null ||
                (string.IsNullOrEmpty(rec.Track.NetEaseId) && string.IsNullOrEmpty(rec.Track.KuwoRid) &&
                 string.IsNullOrEmpty(rec.Track.KugouHash) && string.IsNullOrEmpty(rec.Track.YinyuekuId) &&
                 string.IsNullOrEmpty(rec.Track.MiguId))) continue;
            // 同一任务 id 已存在则跳过，避免重复恢复
            if (Items.Any(i => i.Id == rec.Id)) continue;

            var track = DownloadHistory.ToTrack(rec.Track);
            var item = new DownloadItem(track, rec.FileName, rec.FilePath)
            {
                TotalBytes = rec.TotalBytes,
                ReceivedBytes = rec.ReceivedBytes,
                FinishedAt = rec.FinishedAt,
            };

            if (Enum.TryParse<DownloadStatus>(rec.Status, out var st))
            {
                item.Status = st switch
                {
                    DownloadStatus.Completed => DownloadStatus.Completed,
                    DownloadStatus.Failed => DownloadStatus.Failed,
                    DownloadStatus.Paused => DownloadStatus.Paused,
                    // 下载中/排队/取消等异常态：恢复为暂停，半成品若在可继续
                    _ => DownloadStatus.Paused,
                };
            }
            else
            {
                item.Status = DownloadStatus.Paused;
            }

            Items.Add(item);
            lock (_controlLock) _controls[item.Id] = new TaskControl();
        }

        // 恢复过程不逐项触发事件，末尾统一通知一次，让下载页刷新空状态/计数并落盘
        Changed?.Invoke();
    }

    /// <summary>持久化当前任务快照（应用退出或任务变化时调用）。</summary>
    public void SaveState() => DownloadHistory.Save(Items);

    // ---------- 下载核心循环 ----------

    /// <summary>
    /// 执行下载：优先使用启动时解析的多候选直链；单个候选网络异常、落盘内容为网页/错误页或
    /// 长度残缺时自动换下一个候选重试。断点续传仅用于同一候选的网络中断；切换候选会删除半成品
    /// 从头下载，避免不同来源字节拼接损坏。取消时按意图区分暂停（保留）与取消（删除）。
    /// </summary>
    private async Task RunDownloadAsync(DownloadItem item)
    {
        var ctl = GetControl(item);
        if (ctl is null) return;
        var token = ctl.Cts.Token;

        // 音质降级链：启动时按用户选择生成；继续/重试/恢复的旧任务缺省时回退设置项/普通档
        string[] chain = item.QualityChain is { Length: > 0 }
            ? item.QualityChain
            : BuildQualityChain(SettingsStore.Load().下载音质);
        int startQi = Math.Clamp(item.QualityIndex, 0, chain.Length - 1);

        bool switched = false;

        // 外层：音质档位逐级降级（无损→高品质→普通）。某档候选全部失败或落盘无效时，
        // 删除半成品并按更低音质档重新解析；任一档下载成功即结束。
        for (int qi = startQi; qi < chain.Length; qi++)
        {
            item.QualityIndex = qi;

            // 首选档优先用启动时缓存；切换到更低档或缓存缺失（重试/恢复）时按该档重新解析
            List<ResolvedSource> candidates = new();
            bool useCache = qi == startQi;
            lock (_controlLock)
            {
                if (useCache && _candidates.TryGetValue(item.Id, out var cached) && cached.Count > 0)
                    candidates = cached;
            }
            if (candidates.Count == 0)
            {
                candidates = await MusicResolver
                    .ResolveCandidatesAsync(item.Track, chain[qi], qualityOrder: true).ConfigureAwait(false);
                lock (_controlLock) _candidates[item.Id] = candidates;
            }
            // 仅首选档在完全无候选时用歌曲自带 PlayUrl 兜底（旧任务/历史恢复）
            if (candidates.Count == 0 && qi == startQi && !string.IsNullOrWhiteSpace(item.Track.PlayUrl))
                candidates.Add(new ResolvedSource(item.Track.PlayUrl, InferExtension(item.Track.PlayUrl), null));
            if (candidates.Count == 0) continue; // 当前音质档无可用地址，尝试更低档

            // 进入更低音质档：旧半成品来自另一档位/来源，删除后从头下载
            if (qi > startQi)
            {
                TryDelete(item.FilePath);
                switched = false;
            }

            for (int ci = 0; ci < candidates.Count; ci++)
            {
                if (token.IsCancellationRequested) break;
                var cand = candidates[ci];
                item.Track.PlayUrl = cand.Url;

                try
                {
                    // 切换到下一候选：旧半成品来自另一来源，删除后从头下载
                    if (switched) TryDelete(item.FilePath);

                    bool completed = await DownloadOnceAsync(item, cand.Url, token, resume: !switched)
                        .ConfigureAwait(false);
                    if (!completed) return; // 暂停/取消已在内部收尾

                    // 落盘内容校验：网页/JSON/XML 错误体删除并换下一候选（防止“mp3 实为网页”）
                    string? kind = AudioSniffer.DetectFile(item.FilePath);
                    if (kind == "text")
                    {
                        TryDelete(item.FilePath);
                        switched = true;
                        continue;
                    }

                    // 长度完整性：声明总大小已知但实际偏小，视为残缺，换候选重下
                    var fi = new FileInfo(item.FilePath);
                    if (item.TotalBytes > 0 && fi.Length < item.TotalBytes)
                    {
                        TryDelete(item.FilePath);
                        switched = true;
                        continue;
                    }

                    // 真实格式与文件名扩展名不一致时对齐（如 .mp3 实际是 m4a/flac）
                    if (kind is not null && kind != "text") AlignExtension(item, kind);

                    item.SpeedBytesPerSec = 0;
                    if (item.TotalBytes > 0) item.ReceivedBytes = item.TotalBytes;
                    item.Status = DownloadStatus.Completed;
                    item.FinishedAt = DateTime.UtcNow;
                    lock (_controlLock)
                    {
                        _controls.Remove(item.Id);
                        _candidates.Remove(item.Id);
                    }
                    RegisterAsLocal(item);
                    Changed?.Invoke();
                    return;
                }
                catch (OperationCanceledException)
                {
                    // 暂停意图 → 保留半成品；否则按取消删除
                    if (ctl.PauseIntent)
                    {
                        item.SpeedBytesPerSec = 0;
                        item.Status = DownloadStatus.Paused;
                        Changed?.Invoke();
                    }
                    else
                    {
                        FinalizeCanceled(item);
                    }
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"下载异常（音质 {chain[qi]}，候选 {ci + 1}/{candidates.Count}）：{item.Title} — {ex.Message}");
                    switched = true;
                    TryDelete(item.FilePath);
                    // 最后一个候选异常：结束本档内层循环，由外层尝试更低音质档
                    if (ci >= candidates.Count - 1) break;
                }
            }

            // 候选间隙收到取消：按暂停/取消收尾并退出，不再尝试更低档
            if (token.IsCancellationRequested)
            {
                if (ctl.PauseIntent)
                {
                    item.SpeedBytesPerSec = 0;
                    item.Status = DownloadStatus.Paused;
                    Changed?.Invoke();
                }
                else
                {
                    FinalizeCanceled(item);
                }
                return;
            }

            // 当前音质档所有候选均未成功：删除半成品后进入下一更低档
            TryDelete(item.FilePath);
        }

        // 所有音质档/候选均未成功（取消已在 catch 处理，此处兜底标记失败）
        if (item.Status is not (DownloadStatus.Completed or DownloadStatus.Paused or DownloadStatus.Canceled))
            MarkFailed(item, "所有音质/音源下载均失败，或返回的不是有效音频文件");
    }

    /// <summary>
    /// 单次 HTTP 流式下载（支持 Range 断点续传），把字节写入 item.FilePath 并更新进度/速度。
    /// 正常读完返回 true；暂停/取消通过 OperationCanceledException 抛出，由调用方区分处理。
    /// </summary>
    private async Task<bool> DownloadOnceAsync(DownloadItem item, string url, CancellationToken token, bool resume)
    {
        long startPos = 0;
        if (resume && File.Exists(item.FilePath))
            startPos = new FileInfo(item.FilePath).Length;

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/120.0 Safari/537.36");

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (startPos > 0)
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(startPos, null);

        using var response = await client.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

        bool append;
        long total;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            // 206：服务器支持断点，追加写入
            append = true;
            long? remain = response.Content.Headers.ContentLength;
            total = startPos + (remain ?? 0);
        }
        else
        {
            // 200 或其他：服务器忽略 Range，从头覆盖下载
            response.EnsureSuccessStatusCode();
            append = false;
            startPos = 0;
            total = response.Content.Headers.ContentLength ?? 0;
        }

        item.TotalBytes = total;
        item.ReceivedBytes = startPos;
        item.Status = DownloadStatus.Downloading;

        await using (var src = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var fs = new FileStream(
            item.FilePath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = startPos;
            var lastTick = DateTime.UtcNow;
            long lastBytes = received;

            int read;
            while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                .ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                received += read;
                item.ReceivedBytes = received;

                // 每约 0.5 秒更新一次瞬时速度
                var now = DateTime.UtcNow;
                double elapsed = (now - lastTick).TotalSeconds;
                if (elapsed >= 0.5)
                {
                    item.SpeedBytesPerSec = (received - lastBytes) / elapsed;
                    lastTick = now;
                    lastBytes = received;
                }
            }
        }
        return true;
    }

    /// <summary>下载完成后按真实音频格式校正文件名扩展名（魔数探测），同步任务显示名与路径。</summary>
    private static void AlignExtension(DownloadItem item, string format)
    {
        try
        {
            string ext = MusicResolver.NormalizeFormat(format);
            string cur = Path.GetExtension(item.FilePath).TrimStart('.').ToLowerInvariant();
            if (string.Equals(cur, ext, StringComparison.OrdinalIgnoreCase)) return;

            string dir = Path.GetDirectoryName(item.FilePath) ?? "";
            string baseName = Path.GetFileNameWithoutExtension(item.FilePath);
            string target = Path.Combine(dir, baseName + "." + ext);
            int n = 1;
            while (File.Exists(target))
                target = Path.Combine(dir, baseName + " (" + n++ + ")." + ext);

            File.Move(item.FilePath, target);
            item.FilePath = target;
            item.FileName = Path.GetFileName(target);
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载文件扩展名校正失败（不影响播放）", ex);
        }
    }

    // ---------- 辅助 ----------

    /// <summary>音源+曲目唯一标识，用于跨音源去重与兜底命名。</summary>
    private static string SourceKey(SongTrack track) => DownloadHistory.SourceKey(track);

    /// <summary>下载完成（或命中已存在同大小文件跳过）后入库：曲目由在线类型转为本地类型，
    /// 用 TagLib 补全大小/格式/时长/专辑/内嵌封面，并合并写入本地歌曲库 local-songs.json，
    /// 供本地页与播放页直接展示。不再写旧的“手动文件”黑名单/清单字段。</summary>
    private void RegisterAsLocal(DownloadItem item)
    {
        var t = item.Track;
        t.IsLocal = true;
        t.Source = "本地";
        t.FilePath = item.FilePath;
        t.PlayUrl = null;
        t.NetEaseId = null;
        t.KuwoRid = null;
        t.KugouHash = null;
        t.YinyuekuId = null;
        t.MiguId = null;

        // 用文件标签补全元数据；标题/歌手优先保留在线解析值（通常比“文件名兜底”更干净），仅缺失时才用标签。
        try
        {
            var local = LocalLibrary.ReadOne(item.FilePath);
            if (local.SizeBytes is long sz && sz > 0) t.SizeBytes = sz;
            if (!string.IsNullOrWhiteSpace(local.Format)) t.Format = local.Format;
            if (local.Duration > TimeSpan.Zero) t.Duration = local.Duration;
            if (string.IsNullOrWhiteSpace(t.Album) && !string.IsNullOrWhiteSpace(local.Album))
                t.Album = local.Album;
            if (string.IsNullOrWhiteSpace(t.CoverUrl) && !string.IsNullOrWhiteSpace(local.CoverUrl))
                t.CoverUrl = local.CoverUrl; // embedded:// 本地内嵌封面
            if (string.IsNullOrWhiteSpace(t.Title) && !string.IsNullOrWhiteSpace(local.Title))
                t.Title = local.Title;
            if (string.IsNullOrWhiteSpace(t.Artist) && !string.IsNullOrWhiteSpace(local.Artist))
                t.Artist = local.Artist;
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载入库读取音频标签失败", ex);
        }

        // 合并进独立本地歌曲库（按路径去重；已存在则刷新元数据），线程安全。
        try
        {
            LocalSongStore.AddTracks(new[] { t }, out _, out _);
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载入库本地歌曲库失败", ex);
        }
    }

    /// <summary>标记失败并记录原因。</summary>
    private void MarkFailed(DownloadItem item, string message)
    {
        item.SpeedBytesPerSec = 0;
        item.ErrorMessage = message;
        item.Status = DownloadStatus.Failed;
        AppLog.Warn($"下载失败：{item.Title} — {message}");
        Changed?.Invoke();
    }

    /// <summary>取消收尾：删除半成品、标记取消。</summary>
    private void FinalizeCanceled(DownloadItem item)
    {
        TryDelete(item.FilePath);
        item.ReceivedBytes = 0;
        item.SpeedBytesPerSec = 0;
        item.Status = DownloadStatus.Canceled;
        lock (_controlLock) _controls.Remove(item.Id);
        Changed?.Invoke();
    }

    private TaskControl? GetControl(DownloadItem item)
    {
        lock (_controlLock)
        {
            return _controls.TryGetValue(item.Id, out var c) ? c : null;
        }
    }

    /// <summary>替换（新建）任务的取消令牌源，保留键位。</summary>
    private void ReplaceControl(DownloadItem item)
    {
        lock (_controlLock)
        {
            if (_controls.TryGetValue(item.Id, out var old)) old.Cts.Dispose();
            _controls[item.Id] = new TaskControl();
        }
    }

    /// <summary>按命名规则构建文件名主体。</summary>
    private static string BuildBaseName(SongTrack track, string naming)
    {
        string raw = naming == "歌手-歌曲名"
            ? $"{track.Artist}-{track.Title}"
            : $"{track.Title}-{track.Artist}";
        return Sanitize(raw);
    }

    /// <summary>从 URL 推断扩展名（忽略查询串），默认 mp3。</summary>
    private static string InferExtension(string url)
    {
        try
        {
            string pathPart = new Uri(url).AbsolutePath;
            string got = Path.GetExtension(pathPart).TrimStart('.').ToLowerInvariant();
            if (!string.IsNullOrEmpty(got) && got.Length <= 5) return got;
        }
        catch { }
        return "mp3";
    }

    /// <summary>清洗文件名非法字符为下划线，去首尾空白与结尾点。</summary>
    private static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { AppLog.Warn($"删除半成品失败：{path}", ex); }
    }
}
