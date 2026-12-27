using System.Collections.ObjectModel;
using System.Net;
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
    /// 添加并开始下载一首歌曲。同一首歌（按网易云 id）已有任务时直接返回原任务，避免重复。
    /// </summary>
    public async Task<DownloadItem?> StartAsync(SongTrack track)
    {
        if (string.IsNullOrEmpty(SourceKey(track))) return null;

        // 去重：同一音源同一曲目的任务（含已完成）直接复用
        var key = SourceKey(track);
        var existing = Items.FirstOrDefault(i =>
            SourceKey(i.Track) == key &&
            i.Status is not DownloadStatus.Canceled);
        if (existing is not null) return existing;

        var settings = SettingsStore.Load();

        // 1. 按所选下载音质解析直链（不复用播放缓存的低音质直链，避免下载到标准 MP3）
        string? url = await MusicResolver.ResolveAsync(track, settings.下载音质).ConfigureAwait(false);
        if (string.IsNullOrEmpty(url)) return null;
        track.PlayUrl = url;

        // 2. 推断扩展名
        string ext = InferExtension(url);

        // 3. 按设置构建文件名（清洗非法字符）
        string baseName = BuildBaseName(track, settings.下载命名);
        if (string.IsNullOrEmpty(baseName)) baseName = SourceKey(track);

        string dir = settings.ResolveDownloadDir();
        Directory.CreateDirectory(dir);

        // 重名追加序号
        string file = Path.Combine(dir, baseName + "." + ext);
        int n = 1;
        while (File.Exists(file))
        {
            file = Path.Combine(dir, baseName + " (" + n + ")." + ext);
            n++;
        }

        var item = new DownloadItem(track, Path.GetFileName(file), file);
        lock (_controlLock) _controls[item.Id] = new TaskControl();
        // 集合变更 marshal 到 UI 线程（StartAsync 可能因 ConfigureAwait(false) 处于后台线程）
        OnUi(() =>
        {
            Items.Add(item);
            Changed?.Invoke();
        });

        _ = Task.Run(() => RunDownloadAsync(item));
        return item;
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
        ReplaceControl(item);
        _ = Task.Run(() => RunDownloadAsync(item));
    }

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
                 string.IsNullOrEmpty(rec.Track.KugouHash))) continue;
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
    /// 执行下载：根据本地半成品大小发 Range 请求实现断点续传，流式分块写入并更新进度/速度。
    /// 取消时按意图区分暂停（保留）与取消（删除）。
    /// </summary>
    private async Task RunDownloadAsync(DownloadItem item)
    {
        var ctl = GetControl(item);
        if (ctl is null) return;
        var token = ctl.Cts.Token;

        string? url = item.Track.PlayUrl;
        if (string.IsNullOrEmpty(url))
        {
            string dlQuality = SettingsStore.Load().下载音质;
            url = await MusicResolver.ResolveAsync(item.Track, dlQuality).ConfigureAwait(false);
            if (string.IsNullOrEmpty(url))
            {
                MarkFailed(item, "无法获取下载地址");
                return;
            }
            item.Track.PlayUrl = url;
        }

        try
        {
            // 起点：本地半成品大小
            long startPos = 0;
            if (File.Exists(item.FilePath))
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

            // 完成：若总大小已知则对齐，标记完成
            item.SpeedBytesPerSec = 0;
            if (item.TotalBytes > 0) item.ReceivedBytes = item.TotalBytes;
            item.Status = DownloadStatus.Completed;
            item.FinishedAt = DateTime.UtcNow;
            lock (_controlLock) _controls.Remove(item.Id);
            RegisterAsLocal(item);
            Changed?.Invoke();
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
        }
        catch (Exception ex)
        {
            MarkFailed(item, ex.Message);
        }
    }

    // ---------- 辅助 ----------

    /// <summary>音源+曲目唯一标识，用于跨音源去重与兜底命名。</summary>
    private static string SourceKey(SongTrack track) => DownloadHistory.SourceKey(track);

    /// <summary>下载完成后入库：文件路径加入手动文件列表，曲目由在线类型转为本地类型（供右键切换为“打开文件所在位置”）。</summary>
    private void RegisterAsLocal(DownloadItem item)
    {
        try
        {
            var settings = SettingsStore.Load();
            var manual = settings.手动文件.Split(
                '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            manual.Add(item.FilePath);
            settings.手动文件 = string.Join("|", manual);
            SettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载入库手动文件失败", ex);
        }

        var t = item.Track;
        t.IsLocal = true;
        t.FilePath = item.FilePath;
        t.PlayUrl = null;
        t.NetEaseId = null;
        t.KuwoRid = null;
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
