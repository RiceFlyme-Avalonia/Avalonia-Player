using System.Text;
using System.Text.Json;
using Player.Core.Models;

namespace Player.Core;

/// <summary>
/// 歌曲级歌词时间偏移持久化：
/// 偏移按歌曲分别保存（本地按路径，在线按音源+id），写入 config\lyric-offsets.json。
/// 调整后先更新内存；落盘时若映射文件被占用则挂起，待退出（文件释放）时 <see cref="FlushPending"/> 落盘；
/// 进程被直接结束则挂起项随内存丢弃，不写盘。
/// </summary>
public static class LyricOffsetStore
{
    private static readonly string StorePath = Path.Combine(Paths.ConfigDir, "lyric-offsets.json");
    private static readonly Dictionary<string, double> _offsets = new();
    private static readonly HashSet<string> _pending = new();
    private static bool _loaded;

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(StorePath)) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, double>>(
                File.ReadAllText(StorePath, Encoding.UTF8));
            if (dict is null) return;
            foreach (var kv in dict) _offsets[kv.Key] = kv.Value;
        }
        catch { /* 损坏或缺失文件：回退空表 */ }
    }

    /// <summary>取某曲偏移（秒）；无记录返回 0。</summary>
    public static double Get(SongTrack? track)
    {
        if (track is null) return 0;
        EnsureLoaded();
        return _offsets.TryGetValue(TrackKey(track), out var v) ? Math.Clamp(v, -30, 30) : 0;
    }

    /// <summary>记录某曲偏移（秒）；尝试立即落盘，文件被占用则挂起待退出时写回。</summary>
    public static void Set(SongTrack? track, double offset)
    {
        if (track is null) return;
        EnsureLoaded();
        _offsets[TrackKey(track)] = Math.Clamp(offset, -30, 30);
        _pending.Add(TrackKey(track));
        TrySave();
    }

    /// <summary>退出前调用：把挂起未落盘的偏移写回文件。</summary>
    public static void FlushPending()
    {
        if (_pending.Count == 0) return;
        TrySave();
    }

    private static void TrySave()
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            string json = JsonSerializer.Serialize(_offsets);
            File.WriteAllText(StorePath, json, new UTF8Encoding(false));
            _pending.Clear();
        }
        catch (IOException)
        {
            // 文件被占用：保留挂起，待 FlushPending 重试
        }
        catch { /* 其他异常不影响播放 */ }
    }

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
}
