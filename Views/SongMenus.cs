using System.IO;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core;
using Player.Core.Models;
using Player.Core.Playlist;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 构建在线/本地/播放队列歌曲列表的右键上下文菜单（含二级子菜单）。
/// 所有动作在 Click 时通过 current 取当前右键选中的歌曲，保证作用对象正确；
/// 搜索子菜单的标题在每次菜单打开时更新为当前歌曲的真实歌名/歌手名。
/// </summary>
public static class SongMenus
{
    /// <summary>
    /// 在线列表菜单：播放 / 下一首播放 / 播放全部 / 下载·打开文件所在位置 / 搜索▸真实歌名·歌手名。
    /// 已下载（文件存在或已转本地）的曲目显示“打开文件所在位置”，否则显示“下载”。
    /// </summary>
    public static ContextMenu BuildOnline(
        Func<SongTrack?> current,
        Action<SongTrack> play,
        Action<SongTrack> playNext,
        Action playAll,
        Func<SongTrack, string, Task> download,
        Action<SongTrack> openLocation,
        Action<string> search,
        Func<Window?>? owner = null,
        Action<SongTrack, string>? addToPlaylist = null)
    {
        var menu = new ContextMenu();

        menu.Items.Add(Item("播放", () => With(current, play), IconFont.Play));
        menu.Items.Add(Item("下一首播放", () => With(current, playNext), IconFont.Next));
        menu.Items.Add(Item("播放全部", playAll, IconFont.RepeatAll));

        // 本地项显示“打开文件所在位置”；在线项显示“下载▸普通/高品质/无损”，二者互斥
        var openItem = Item("打开文件所在位置", () => With(current, openLocation), IconFont.Folder);
        var downloadRoot = BuildDownloadSubmenu(current, download);
        menu.Items.Add(openItem);
        menu.Items.Add(downloadRoot);

        if (addToPlaylist is not null && owner is not null)
            menu.Items.Add(BuildAddToPlaylistSubmenu(current, owner, addToPlaylist));
        menu.Items.Add(new Separator());
        menu.Items.Add(BuildSearchSubmenu(current, search, menu));

        menu.Opening += (_, _) =>
        {
            var t = current();
            bool local = t is { IsLocal: true } || (t is not null && File.Exists(t.FilePath));
            openItem.IsVisible = local;
            downloadRoot.IsVisible = !local;
        };

        return menu;
    }

    /// <summary>
    /// 本地列表菜单：播放 / 下一首播放 / 播放全部 / 查看歌曲信息 / 打开文件所在位置 /
    /// 添加到歌单 / 批量操作区 / 排序方式▸7字段（当前生效项打勾）/ 搜索▸真实歌名·歌手名 / 清空列表。
    /// 批量操作状态下隐藏播放类单曲动作，仅保留查看信息、打开位置、批量删除等适配项。
    /// </summary>
    public static ContextMenu BuildLocal(
        Func<SongTrack?> current,
        Action<SongTrack> play,
        Action<SongTrack> playNext,
        Action playAll,
        Action<SongTrack> openLocation,
        Action<SongSortKey> sort,
        Func<SongSortKey> currentSort,
        Action<string> search,
        Action? clearList = null,
        Func<Window?>? owner = null,
        Action<SongTrack, string>? addToPlaylist = null,
        Action? toggleBatch = null,
        Action? dedup = null,
        Action? deleteChecked = null,
        Func<bool>? batchState = null,
        Action<SongTrack>? viewInfo = null,
        Action<SongTrack>? deleteFile = null,
        Action<SongTrack>? removeTrack = null,
        Action? deleteCheckedWithFiles = null)
    {
        var menu = new ContextMenu();

        var playItem = Item("播放", () => With(current, play), IconFont.Play);
        var nextItem = Item("下一首播放", () => With(current, playNext), IconFont.Next);
        var playAllItem = Item("播放全部", playAll, IconFont.RepeatAll);
        var infoItem = Item("查看歌曲信息", () => With(current, t => viewInfo?.Invoke(t)), IconFont.Info);
        var fileItem = Item("打开文件所在位置", () => With(current, openLocation), IconFont.Folder);
        var removeItem = Item("删除", () => With(current, t => removeTrack?.Invoke(t)), IconFont.Delete);
        var addItem = (addToPlaylist is not null && owner is not null)
            ? BuildAddToPlaylistSubmenu(current, owner, addToPlaylist)
            : Item("添加到歌单", null, IconFont.Add);

        menu.Items.Add(playItem);
        menu.Items.Add(nextItem);
        menu.Items.Add(playAllItem);
        menu.Items.Add(infoItem);
        menu.Items.Add(fileItem);
        if (removeTrack is not null) menu.Items.Add(removeItem);
        if (addToPlaylist is not null && owner is not null)
            menu.Items.Add(addItem);

        // 批量操作区：进入/退出批量、一键去重、批量删除勾选、删除(包含文件)
        MenuItem batchItem = Item("批量操作", toggleBatch, IconFont.BatchEnter);
        MenuItem dedupItem = Item("一键去重", dedup, IconFont.Dedup);
        MenuItem delItem = Item("批量删除勾选", deleteChecked, IconFont.Delete);
        MenuItem delFileItem = Item("批量删除勾选(包含文件)", deleteCheckedWithFiles, IconFont.Delete);
        delFileItem.IsVisible = false;
        MenuItem deleteFileItem = Item("删除(包含文件)", () => With(current, t => deleteFile?.Invoke(t)), IconFont.Delete);
        if (toggleBatch is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(batchItem);
            menu.Items.Add(dedupItem);
            menu.Items.Add(delItem);
            if (deleteCheckedWithFiles is not null) menu.Items.Add(delFileItem);
            if (deleteFile is not null) menu.Items.Add(deleteFileItem);
        }

        menu.Items.Add(new Separator());

        var sortRoot = Item("排序方式", null, IconFont.Sort);
        var sortItems = new List<(MenuItem Item, SongSortKey Key)>
        {
            (SortItem("歌曲名", SongSortKey.Title, sort), SongSortKey.Title),
            (SortItem("歌手", SongSortKey.Artist, sort), SongSortKey.Artist),
            (SortItem("专辑", SongSortKey.Album, sort), SongSortKey.Album),
            (SortItem("时长", SongSortKey.Duration, sort), SongSortKey.Duration),
            (SortItem("大小", SongSortKey.Size, sort), SongSortKey.Size),
            (SortItem("格式", SongSortKey.Format, sort), SongSortKey.Format),
            (SortItem("文件夹", SongSortKey.Folder, sort), SongSortKey.Folder),
        };
        foreach (var (mi, _) in sortItems) sortRoot.Items.Add(mi);
        menu.Items.Add(sortRoot);

        // 菜单打开时按当前生效排序刷新勾选标记，一眼可见当前排序方式
        menu.Opening += (_, _) =>
        {
            var active = currentSort();
            foreach (var (mi, key) in sortItems)
                mi.Icon = key == active ? CheckGlyph() : null;
        };

        MenuItem? clearItem = null;
        if (clearList is not null)
        {
            clearItem = Item("清空列表", clearList, IconFont.Clear);
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildSearchSubmenu(current, search, menu));
            menu.Items.Add(new Separator());
            menu.Items.Add(clearItem);
        }
        else
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildSearchSubmenu(current, search, menu));
        }

        // 批量区：进入/退出切换标题；批量删除/去重仅在批量模式下可用
        menu.Opening += (_, _) =>
        {
            bool on = batchState?.Invoke() == true;
            batchItem.Header = on ? "退出批量" : "批量操作";
            batchItem.Icon = on ? Glyph(IconFont.BatchExit) : Glyph(IconFont.BatchEnter);
            // 单曲动作在批量态隐藏：播放、下一首、播放全部、添加歌单、单曲删文件、清空列表
            playItem.IsVisible = !on;
            nextItem.IsVisible = !on;
            playAllItem.IsVisible = !on;
            addItem.IsVisible = !on && addToPlaylist is not null && owner is not null;
            deleteFileItem.IsVisible = !on;
            removeItem.IsVisible = !on;
            if (clearItem is not null) clearItem.IsVisible = !on;
            // 批量专属项仅批量态显示
            dedupItem.IsVisible = on;
            delItem.IsVisible = on;
            delFileItem.IsVisible = on && deleteCheckedWithFiles is not null;
        };

        return menu;
    }

    /// <summary>
    /// 播放页“正在播放”队列菜单：播放 / 下一首播放 / 删除 / 下载·打开文件所在位置 /
    /// 搜索▸真实歌名·歌手名 / 清空列表。本地项走“打开文件所在位置”，在线项走“下载”。
    /// </summary>
    /// <param name="remove">从队列删除选中歌曲（删当前曲自动切下一首，删空复位播放器）</param>
    /// <param name="download">在线歌曲下载（本地项不会调用）</param>
    /// <param name="clear">清空整个播放队列</param>
    public static ContextMenu BuildQueue(
        Func<SongTrack?> current,
        Action<SongTrack> play,
        Action<SongTrack> playNext,
        Action<SongTrack> remove,
        Action<SongTrack> openLocation,
        Func<SongTrack, string, Task> download,
        Action<string> search,
        Action clear,
        Func<Window?>? owner = null,
        Action<SongTrack, string>? addToPlaylist = null,
        Action? restorePrevious = null,
        Func<bool>? hasPrevious = null)
    {
        var menu = new ContextMenu();

        menu.Items.Add(Item("播放", () => With(current, play), IconFont.Play));
        menu.Items.Add(Item("下一首播放", () => With(current, playNext), IconFont.Next));
        menu.Items.Add(Item("删除", () => With(current, remove), IconFont.Delete));

        // 本地项显示“打开文件所在位置”；在线项显示“下载▸普通/高品质/无损”，二者互斥
        var openItem = Item("打开文件所在位置", () => With(current, openLocation), IconFont.Folder);
        var downloadRoot = BuildDownloadSubmenu(current, download);
        menu.Items.Add(openItem);
        menu.Items.Add(downloadRoot);
        if (addToPlaylist is not null && owner is not null)
            menu.Items.Add(BuildAddToPlaylistSubmenu(current, owner, addToPlaylist));
        menu.Items.Add(new Separator());
        menu.Items.Add(BuildSearchSubmenu(current, search, menu));
        menu.Items.Add(new Separator());

        // 恢复上一次播放列表（执行“播放全部”前备份的队列）；无可恢复项时隐藏
        MenuItem? restoreItem = null;
        if (restorePrevious is not null)
        {
            restoreItem = Item("恢复上一次列表", restorePrevious, IconFont.History);
            menu.Items.Add(restoreItem);
        }
        menu.Items.Add(Item("清空列表", clear, IconFont.Clear));

        // 打开时根据当前项是本地还是在线切换“打开位置/下载子菜单”；并按是否存在备份队列显隐恢复项
        menu.Opening += (_, _) =>
        {
            var t = current();
            bool local = t is { IsLocal: true };
            openItem.IsVisible = local;
            downloadRoot.IsVisible = !local;
            if (restoreItem is not null) restoreItem.IsVisible = hasPrevious?.Invoke() == true;
        };

        return menu;
    }

    /// <summary>
    /// 构建“下载”父菜单：普通 / 高品质 / 无损 三个子项，点击按所选音质交给下载管理器；
    /// 无损等高档音源不可用时由下载链路自动逐级降级（无损→高品质→普通）。
    /// </summary>
    private static MenuItem BuildDownloadSubmenu(
        Func<SongTrack?> current, Func<SongTrack, string, Task> download)
    {
        var root = Item("下载", null, IconFont.Download);
        // 菜单展示名按用户口径用“普通”，实际档位常量仍为 AudioQuality.Standard（标准MP3）
        (string Label, string Quality)[] tiers =
        {
            ("普通", AudioQuality.Standard),
            ("高品质", AudioQuality.High),
            ("无损", AudioQuality.Lossless),
        };
        foreach (var (label, quality) in tiers)
        {
            var tierItem = Item(label);
            tierItem.Click += (_, _) =>
            {
                if (current() is { } t) _ = download(t, quality);
            };
            root.Items.Add(tierItem);
        }
        return root;
    }

    /// <summary>
    /// 构建“搜索”二级子菜单：两个子项分别以当前歌曲的真实歌名、歌手名作为标题，
    /// 点击后用对应关键词触发在线搜索。订阅宿主菜单的 Opening 事件动态刷新标题。
    /// </summary>
    private static MenuItem BuildSearchSubmenu(
        Func<SongTrack?> current, Action<string> search, ContextMenu menu)
    {
        var titleItem = Item("歌曲名", () =>
        {
            var t = current();
            if (t is not null) search(t.Title);
        });
        var artistItem = Item("歌手名", () =>
        {
            var t = current();
            if (t is not null) search(t.Artist);
        });

        var root = Item("搜索", null, IconFont.Search);
        root.Items.Add(titleItem);
        root.Items.Add(artistItem);

        menu.Opening += (_, _) =>
        {
            var t = current();
            titleItem.Header = t is not null && !string.IsNullOrWhiteSpace(t.Title)
                ? t.Title : "歌曲名";
            // 歌手名为空时隐藏歌手名子菜单，避免出现空白或占位项
            bool hasArtist = t is not null && !string.IsNullOrWhiteSpace(t.Artist);
            artistItem.IsVisible = hasArtist;
            artistItem.Header = hasArtist ? t!.Artist : "歌手名";
        };

        return root;
    }

    /// <summary>
    /// “添加到歌单”二级子菜单：列出全部已有歌单（点击加入当前选中曲目），
    /// 末项“新建歌单…”弹出名称框，创建后把曲目加入新歌单。菜单每次打开时重建，反映最新歌单列表。
    /// </summary>
    private static MenuItem BuildAddToPlaylistSubmenu(
        Func<SongTrack?> current, Func<Window?> owner, Action<SongTrack, string> add)
    {
        var root = Item("添加到歌单", null, IconFont.Add);

        void Refresh()
        {
            root.Items.Clear();
            var track = current();
            foreach (var pl in PlaylistManager.All)
            {
                var pid = pl.Id;
                // 按音源+标识判断当前曲目是否已在该歌单，已存在则在菜单文本上加“（已存在）”；
                // 同一首歌可同时属于多个歌单，其它歌单项仍可正常点击加入。
                bool exists = track is not null && pl.Items
                    .Select(PlaylistManager.TrackKey)
                    .Contains(PlaylistManager.TrackKey(track));
                var header = exists ? $"添加到{pl.Name}歌单（已存在）" : $"添加到{pl.Name}歌单";
                root.Items.Add(Item(header, () =>
                {
                    // 已在该歌单：静默跳过，不调用添加、不弹任何提示（菜单文本已标注“（已存在）”）。
                    if (current() is not { } t || exists) return;
                    add(t, pid);
                }));
            }
            root.Items.Add(new Separator());
            root.Items.Add(Item("＋ 新建歌单…", () =>
            {
                if (current() is { } t) _ = AddToNewPlaylistAsync(owner(), t);
            }));
        }

        root.SubmenuOpened += (_, _) => Refresh();
        Refresh();
        return root;
    }

    /// <summary>新建歌单并把曲目加入其中；取消则不创建。</summary>
    private static async Task AddToNewPlaylistAsync(Window? owner, SongTrack track)
    {
        var name = await NamePromptDialog.ShowAsync(owner, "新建歌单", "歌单名称", "例如：我喜欢的歌");
        if (string.IsNullOrEmpty(name)) return;
        var pl = PlaylistManager.Create(name);
        PlaylistManager.AddTracks(pl.Id, new[] { track });
    }

    /// <summary>创建普通菜单项（可再挂子菜单）。glyph 为 Segoe Fluent Icons 字形码，留空则无图标。</summary>
    public static MenuItem Item(string header, Action? onClick = null, string? glyph = null)
    {
        var mi = new MenuItem { Header = header };
        // 前景不做静态画刷快照：由 App.axaml 的 MenuItem 样式经 DynamicResource 绑定 Skin.TextPrimary，
        // 换肤时自动跟随；否则菜单实例在旧皮肤下创建后，静态画刷会定格在旧色，换肤后文字看不见。
        if (!string.IsNullOrEmpty(glyph))
            mi.Icon = Glyph(glyph);
        if (onClick is not null) mi.Click += (_, _) => onClick();
        return mi;
    }

    /// <summary>Segoe Fluent Icons 线型菜单图标：透明底，字形颜色跟随菜单主文字色。</summary>
    private static TextBlock Glyph(string glyph)
    {
        return new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 12,
            Width = 16,
            Height = 16,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>创建排序菜单项（当前生效项由菜单 Opening 显示勾选图标）。</summary>
    private static MenuItem SortItem(string header, SongSortKey key, Action<SongSortKey> sort)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => sort(key);
        return mi;
    }

    /// <summary>当前排序项的勾选标记（✓）。</summary>
    private static TextBlock CheckGlyph() => new()
    {
        Text = "✓",
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    /// <summary>取选中歌曲并执行同步动作；无选中则忽略。</summary>
    private static void With(Func<SongTrack?> current, Action<SongTrack> action)
    {
        if (current() is { } t) action(t);
    }

    /// <summary>取选中歌曲并执行异步动作；无选中则忽略。</summary>
    private static void WithTask(Func<SongTrack?> current, Func<SongTrack, Task> action)
    {
        if (current() is { } t) _ = action(t);
    }
}

/// <summary>本地列表排序字段。</summary>
public enum SongSortKey
{
    Title,
    Artist,
    Album,
    Duration,
    Size,
    Format,
    Folder
}
