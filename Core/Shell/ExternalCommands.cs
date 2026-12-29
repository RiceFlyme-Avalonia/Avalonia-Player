using Avalonia.Controls;
using Player.Core.Local;
using Player.Core.Models;
using Player.Core.Playlist;
using Player.Core.Player;
using Player.Views;

namespace Player.Core.Shell;

/// <summary>
/// 处理资源管理器右键菜单经命令行 / 单实例管道传入的指令：
/// <code>
/// Player.exe --play &lt;文件...&gt;
/// Player.exe --add-local &lt;文件...&gt;
/// Player.exe --add-playlist &lt;歌单Id&gt; &lt;文件...&gt;
/// Player.exe --new-playlist &lt;文件...&gt;
/// </code>
/// 必须在 UI 线程调用（内部有弹窗、播放、页面切换）。
/// </summary>
public static class ExternalCommands
{
    /// <param name="addLocalAsync">把外部文件加入“本地歌曲”手动列表并刷新（由 MainWindow 接 LocalPage）。</param>
    public static async Task HandleAsync(
        string[] args,
        Window owner,
        Action<string>? notify = null,
        Action? showPlayPage = null,
        Action? showLocalPage = null,
        Action? showPlaylistPage = null,
        Func<List<string>, Task>? addLocalAsync = null)
    {
        if (args is null || args.Length == 0) return;

        var tokens = args.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        string? action = null;
        string? playlistId = null;
        var files = new List<string>();

        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t is "--play" or "--add-local" or "--new-playlist")
            {
                action = t[2..];
            }
            else if (t == "--add-playlist")
            {
                action = "add-playlist";
                if (i + 1 < tokens.Count && !tokens[i + 1].StartsWith("--", StringComparison.Ordinal))
                    playlistId = tokens[++i];
            }
            else if (!t.StartsWith("--", StringComparison.Ordinal))
            {
                files.Add(t);
            }
        }

        files = files
            .Where(f => File.Exists(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            notify?.Invoke("未识别到可处理的音频文件");
            return;
        }

        // TagLib 读标签放后台，避免多选大文件卡住 UI
        var tracks = await Task.Run(() => LocalLibrary.ReadFiles(files)).ConfigureAwait(true);
        if (tracks.Count == 0)
        {
            notify?.Invoke("没有受支持的音频文件");
            return;
        }

        switch (action)
        {
            case "play":
                VlcPlayer.Instance.SetQueueAndPlay(tracks, 0);
                showPlayPage?.Invoke();
                notify?.Invoke($"正在播放 {tracks.Count} 首");
                break;

            case "add-local":
                if (addLocalAsync is not null)
                    await addLocalAsync(files).ConfigureAwait(true);
                else
                    await AddLocalFallbackAsync(files).ConfigureAwait(true);
                showLocalPage?.Invoke();
                notify?.Invoke($"已添加 {tracks.Count} 首到本地歌曲");
                break;

            case "add-playlist":
                if (!string.IsNullOrEmpty(playlistId) && PlaylistManager.Get(playlistId) is { } pl)
                {
                    PlaylistManager.AddTracks(pl.Id, tracks);
                    showPlaylistPage?.Invoke();
                    notify?.Invoke($"已添加 {tracks.Count} 首到歌单《{pl.Name}》");
                }
                else
                {
                    // 注册表歌单为旧项/歌单已删除：引导新建
                    await CreateAndAddAsync(owner, tracks, showPlaylistPage, notify).ConfigureAwait(true);
                }
                break;

            case "new-playlist":
            default:
                await CreateAndAddAsync(owner, tracks, showPlaylistPage, notify).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>未接 LocalPage 时的兜底：仅写“手动文件”并保存（不刷新界面）。</summary>
    private static Task AddLocalFallbackAsync(List<string> files)
    {
        var settings = SettingsStore.Load();
        var existing = settings.手动文件
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) existing.Add(f);
        settings.手动文件 = string.Join("|", existing);
        SettingsStore.Save(settings);
        return Task.CompletedTask;
    }

    private static async Task CreateAndAddAsync(
        Window owner,
        List<SongTrack> tracks,
        Action? showPlaylistPage,
        Action<string>? notify)
    {
        var name = await NamePromptDialog
            .ShowAsync(owner, "新建歌单", "歌单名称", "例如：我喜欢的歌")
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(name)) return;

        var pl = PlaylistManager.Create(name.Trim());
        PlaylistManager.AddTracks(pl.Id, tracks);
        showPlaylistPage?.Invoke();
        notify?.Invoke($"已创建歌单《{pl.Name}》并加入 {tracks.Count} 首");
    }
}
