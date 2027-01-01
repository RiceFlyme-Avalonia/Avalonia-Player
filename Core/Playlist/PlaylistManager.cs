using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Models;

namespace Player.Core.Playlist;

/// <summary>
/// 我的歌单：一个歌单 = 名称 + 一组歌曲（在线/本地统一模型）。
/// 持久化到 config\playlists.json（UTF-8 无 BOM），在线曲目保存音源标识以便恢复后继续解析直链。
/// </summary>
public sealed class PlaylistItem
{
    /// <summary>歌单唯一标识。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>歌单名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>歌单内歌曲。</summary>
    public List<SongTrack> Items { get; set; } = new();
}

/// <summary>
/// 歌单管理器（静态单例）：内存集合 + 落盘。增删改后触发 Changed 供页面刷新。
/// </summary>
public static class PlaylistManager
{
    private static string StorePath => Path.Combine(Paths.ConfigDir, "playlists.json");

    private static readonly List<PlaylistItem> _all = new();
    private static bool _loaded;

    /// <summary>集合发生变化（增删歌单/曲目）时触发。</summary>
    public static event Action? Changed;

    /// <summary>全部歌单（只读视图）。</summary>
    public static IReadOnlyList<PlaylistItem> All
    {
        get { EnsureLoaded(); return _all; }
    }

    // ---------- DTO（源生成序列化） ----------

    public sealed class PlaylistDto
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("createdAt")] public DateTime CreatedAt { get; set; }
        [JsonPropertyName("items")] public List<PlaylistTrackDto> Items { get; set; } = new();
    }

    public sealed class PlaylistTrackDto
    {
        [JsonPropertyName("isLocal")] public bool IsLocal { get; set; }
        [JsonPropertyName("filePath")] public string? FilePath { get; set; }
        [JsonPropertyName("netEaseId")] public string? NetEaseId { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("kuwoRid")] public string? KuwoRid { get; set; }
        [JsonPropertyName("kugouHash")] public string? KugouHash { get; set; }
        [JsonPropertyName("yinyuekuId")] public string? YinyuekuId { get; set; }
        [JsonPropertyName("miguId")] public string? MiguId { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("artist")] public string Artist { get; set; } = "";
        [JsonPropertyName("album")] public string Album { get; set; } = "";
        [JsonPropertyName("durationMs")] public double DurationMs { get; set; }
        [JsonPropertyName("format")] public string Format { get; set; } = "mp3";
        [JsonPropertyName("sizeBytes")] public long? SizeBytes { get; set; }
        [JsonPropertyName("coverUrl")] public string? CoverUrl { get; set; }
        [JsonPropertyName("playUrl")] public string? PlayUrl { get; set; }
        [JsonPropertyName("artistImageUrl")] public string? ArtistImageUrl { get; set; }
    }

    // ---------- 加载 / 保存 ----------

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        Load();
    }

    /// <summary>从磁盘载入歌单；文件不存在/损坏返回空集合，不阻断启动。</summary>
    public static void Load()
    {
        _all.Clear();
        if (!File.Exists(StorePath)) return;
        try
        {
            var dtos = JsonSerializer.Deserialize(
                File.ReadAllText(StorePath, Encoding.UTF8), AppJsonContext.Relaxed.ListPlaylistDto);
            if (dtos is null) return;
            foreach (var d in dtos)
            {
                var pl = new PlaylistItem
                {
                    Id = string.IsNullOrEmpty(d.Id) ? Guid.NewGuid().ToString("N") : d.Id,
                    Name = string.IsNullOrEmpty(d.Name) ? "未命名歌单" : d.Name,
                    CreatedAt = d.CreatedAt,
                    Items = d.Items.Select(ToTrack).Where(t => t is not null).Select(t => t!).ToList(),
                };
                _all.Add(pl);
            }
        }
        catch (Exception ex) { AppLog.Warn("歌单读取失败", ex); }
    }

    /// <summary>写回全部歌单（UTF-8 无 BOM）。</summary>
    public static void Save()
    {
        try
        {
            var dtos = _all.Select(p => new PlaylistDto
            {
                Id = p.Id,
                Name = p.Name,
                CreatedAt = p.CreatedAt,
                Items = p.Items.Select(ToDto).ToList(),
            }).ToList();
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(StorePath,
                JsonSerializer.Serialize(dtos, AppJsonContext.Relaxed.ListPlaylistDto),
                new UTF8Encoding(false));
        }
        catch (Exception ex) { AppLog.Warn("歌单保存失败", ex); }
    }

    // ---------- 歌单操作 ----------

    /// <summary>新建歌单并返回；重名时追加序号。</summary>
    public static PlaylistItem Create(string name)
    {
        EnsureLoaded();
        name = string.IsNullOrWhiteSpace(name) ? "未命名歌单" : name.Trim();
        var pl = new PlaylistItem { Name = name };
        _all.Add(pl);
        Save();
        Notify();
        return pl;
    }

    /// <summary>重命名歌单；空名忽略。</summary>
    public static void Rename(string id, string name)
    {
        var pl = Get(id);
        if (pl is null || string.IsNullOrWhiteSpace(name)) return;
        pl.Name = name.Trim();
        Save();
        Notify();
    }

    /// <summary>删除歌单及其曲目。</summary>
    public static void Delete(string id)
    {
        EnsureLoaded();
        _all.RemoveAll(p => p.Id == id);
        Save();
        Notify();
    }

    /// <summary>按 id 取歌单；不存在返回 null。</summary>
    public static PlaylistItem? Get(string id)
    {
        EnsureLoaded();
        return _all.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>向歌单加入曲目（按音源+标识去重，避免同一首重复入单）。</summary>
    /// <summary>
    /// 把曲目加入指定歌单（按 TrackKey 歌单内去重）。返回实际新增条数；
    /// 全部已存在时不写盘、不触发变更事件（调用方据此静默跳过、不弹提示）。
    /// </summary>
    public static int AddTracks(string playlistId, IEnumerable<SongTrack> tracks)
    {
        var pl = Get(playlistId);
        if (pl is null) return 0;
        var existing = pl.Items.Select(TrackKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (var t in tracks)
        {
            var key = TrackKey(t);
            if (string.IsNullOrEmpty(key) || existing.Contains(key)) continue;
            existing.Add(key);
            pl.Items.Add(t);
            added++;
        }
        if (added > 0)
        {
            Save();
            Notify();
        }
        return added;
    }

    /// <summary>从歌单移除指定曲目（按音源+标识匹配）。</summary>
    public static void RemoveTrack(string playlistId, SongTrack track)
    {
        var pl = Get(playlistId);
        if (pl is null) return;
        var key = TrackKey(track);
        pl.Items.RemoveAll(t => TrackKey(t) == key);
        Save();
        Notify();
    }

    /// <summary>清空歌单内曲目。</summary>
    public static void Clear(string playlistId)
    {
        var pl = Get(playlistId);
        if (pl is null) return;
        pl.Items.Clear();
        Save();
        Notify();
    }

    // ---------- 辅助 ----------

    /// <summary>曲目跨音源唯一标识（本地按路径，在线按音源+id）。</summary>
    public static string TrackKey(SongTrack t)
    {
        if (t.IsLocal) return "local:" + (t.FilePath ?? "");
        return t.Source switch
        {
            "酷我" => "kuwo:" + (t.KuwoRid ?? ""),
            "酷狗" => "kg:" + (t.KugouHash ?? ""),
            "音乐库" => "yk:" + (t.YinyuekuId ?? ""),
            "咪咕" => "mg:" + (t.MiguId ?? ""),
            _ => "ne:" + (t.NetEaseId ?? ""),
        };
    }

    private static void Notify() => Changed?.Invoke();

    private static PlaylistTrackDto ToDto(SongTrack t) => new()
    {
        IsLocal = t.IsLocal,
        FilePath = t.FilePath,
        NetEaseId = t.NetEaseId,
        Source = t.Source,
        KuwoRid = t.KuwoRid,
        KugouHash = t.KugouHash,
        YinyuekuId = t.YinyuekuId,
        MiguId = t.MiguId,
        Title = t.Title,
        Artist = t.Artist,
        Album = t.Album,
        DurationMs = t.Duration.TotalMilliseconds,
        Format = t.Format,
        SizeBytes = t.SizeBytes,
        CoverUrl = t.CoverUrl,
        PlayUrl = t.PlayUrl,
        ArtistImageUrl = t.ArtistImageUrl,
    };

    private static SongTrack? ToTrack(PlaylistTrackDto d)
    {
        if (string.IsNullOrWhiteSpace(d.Title)) return null;
        return new SongTrack
        {
            IsLocal = d.IsLocal,
            FilePath = d.FilePath,
            NetEaseId = d.NetEaseId,
            Source = string.IsNullOrEmpty(d.Source) ? "网易云" : d.Source!,
            KuwoRid = d.KuwoRid,
            KugouHash = d.KugouHash,
            YinyuekuId = d.YinyuekuId,
            MiguId = d.MiguId,
            Title = d.Title,
            Artist = d.Artist,
            Album = d.Album,
            Duration = TimeSpan.FromMilliseconds(d.DurationMs),
            Format = string.IsNullOrEmpty(d.Format) ? "mp3" : d.Format,
            SizeBytes = d.SizeBytes,
            CoverUrl = d.CoverUrl,
            PlayUrl = d.PlayUrl,
            ArtistImageUrl = d.ArtistImageUrl,
        };
    }
}
