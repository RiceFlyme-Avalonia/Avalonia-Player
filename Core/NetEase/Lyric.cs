using System.Globalization;
using System.Text.RegularExpressions;

namespace Player.Core.NetEase;

/// <summary>
/// 一行歌词：时间戳 + 正文 + 可选翻译。
/// </summary>
public sealed class LyricLine
{
    /// <summary>该行起始时间。</summary>
    public TimeSpan Time { get; init; }

    /// <summary>歌词正文。</summary>
    public string Text { get; init; } = "";

    /// <summary>翻译（无翻译时为 null）。</summary>
    public string? Translation { get; set; }
}

/// <summary>
/// LRC 歌词解析：把网易云 lrc/tlyric 文本解析为按时间排序的 <see cref="LyricLine"/>，并合并翻译。
/// </summary>
public static class LyricParser
{
    // 匹配 [mm:ss] 或 [mm:ss.xx] / [mm:ss.xxx] 时间标签；时间戳后允许 -1 等标志后缀（如 [00:00.00-1]）
    private static readonly Regex TimeTag = new(@"\[(\d{1,2}):(\d{1,2})(?:[.:](\d{1,3}))?[^\]]*\]", RegexOptions.Compiled);

    // lrcx 逐字歌词的行内字级时间标签（如 <00:12.345,00:13.000> 或 <00:12.345>）。
    // 当前仅剥离标签、保留整行文本；逐字变色需字级时间源与专用渲染，暂无稳定免登录来源，不伪造逐字效果。
    private static readonly Regex InlineWordTag =
        new(@"<[^>]*\d{1,2}:\d{2}[^>]*>", RegexOptions.Compiled);

    /// <summary>解析单段 LRC 文本为时间→文本映射（同一行多个时间标签会展开）。</summary>
    private static List<LyricLine> ParseOne(string lrc)
    {
        var result = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(lrc)) return result;

        foreach (var raw in lrc.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var matches = TimeTag.Matches(line);
            if (matches.Count == 0) continue;

            string text = InlineWordTag.Replace(TimeTag.Replace(line, ""), "").Trim();
            foreach (Match m in matches)
            {
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int frac = 0;
                if (m.Groups[3].Success)
                {
                    string f = m.Groups[3].Value;
                    // 两位按 1/100 秒，三位按 1/1000 秒归一
                    frac = f.Length == 3 ? int.Parse(f, CultureInfo.InvariantCulture)
                                         : int.Parse(f, CultureInfo.InvariantCulture) * 10;
                }
                result.Add(new LyricLine
                {
                    Time = TimeSpan.FromSeconds(min * 60 + sec) + TimeSpan.FromMilliseconds(frac),
                    Text = text,
                });
            }
        }
        return result;
    }

    /// <summary>解析原文与翻译并按时间合并，返回按时间排序的完整歌词。</summary>
    public static List<LyricLine> Parse(string? original, string? translation)
    {
        var main = ParseOne(original ?? "");
        if (main.Count == 0) return main;

        var trans = ParseOne(translation ?? "");
        if (trans.Count > 0)
        {
            // 翻译按时间就近匹配（容差 0.6 秒），把译文挂到对应原文行
            foreach (var line in main)
            {
                var best = trans
                    .Select(t => new { t, diff = Math.Abs((t.Time - line.Time).TotalSeconds) })
                    .Where(x => x.diff <= 0.6)
                    .OrderBy(x => x.diff)
                    .FirstOrDefault();
                if (best is not null && best.t.Text.Length > 0)
                    line.Translation = best.t.Text;
            }
        }

        main.Sort((a, b) => a.Time.CompareTo(b.Time));
        return main;
    }

    /// <summary>根据当前播放时间定位应高亮的行索引；无歌词返回 -1。</summary>
    public static int FindIndexAt(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0) return -1;
        int idx = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time <= position) idx = i;
            else break;
        }
        return idx;
    }
}
