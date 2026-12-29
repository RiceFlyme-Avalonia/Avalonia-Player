using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Player.Core.Models;
using Player.Core.Player;

namespace Player.Views;

/// <summary>
/// 歌曲列表控件：封装表头 + ListBox，对外暴露数据源、选中项与双击激活事件。
/// 在线页与本地页共用，保证列口径一致；同时支持右键选中与挂载上下文菜单。
/// 批量模式下首列出现复选框，支持勾选 / 全选与多选。
/// </summary>
public partial class SongListView : UserControl
{
    /// <summary>双击（或回车）激活某行时触发，参数为对应歌曲。</summary>
    public event Action<SongTrack>? ItemActivated;

    /// <summary>本次右键是否命中了歌曲行（空白区为 false），用于阻止空白处弹出菜单。</summary>
    private bool _rightClickOnItem;

    /// <summary>当前是否处于批量操作模式（显示复选框、允许多选）。</summary>
    public bool BatchMode { get; private set; }

    /// <summary>
    /// 是否禁止对“无有效音源”的失败置灰行弹出右键菜单（在线搜索页启用）。
    /// 失败行已无法播放/解析，右键播放类操作无意义，直接拦截。
    /// </summary>
    public bool BlockMenuForFailed { get; set; }

    public SongListView()
    {
        InitializeComponent();
        PartList.DoubleTapped += (_, _) => RaiseActivated();
        PartList.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) RaiseActivated();
        };
        // 右键按下时先选中所在行，保证菜单作用于正确的歌曲；点空白区则标记不弹菜单。
        // 用 handledEventsToo=true：ListBox/ListBoxItem 内部会处理 PointerPressed 并标记 Handled，
        // 普通 += 订阅会被跳过，导致空白区判定失效。
        PartList.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(PartList).Properties.IsRightButtonPressed) return;
            _rightClickOnItem = false;
            if (e.Source is Visual src)
            {
                var row = src.FindAncestorOfType<ListBoxItem>();
                if (row?.DataContext is SongTrack track)
                {
                    PartList.SelectedItem = track;
                    _rightClickOnItem = true;
                }
            }
        }, RoutingStrategies.Bubble, true);

        // 表头复选框：批量模式下全选 / 全不选。
        HeadCheck.IsCheckedChanged += OnHeadCheckChanged;
    }

    /// <summary>表头全选勾选变化：批量模式下把勾选同步到所有曲目。</summary>
    private void OnHeadCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (!BatchMode) return;
        bool? v = HeadCheck.IsChecked;
        foreach (var t in AllItems()) t.IsChecked = v == true;
        RefreshChecks();
    }

    /// <summary>设置列表数据源。</summary>
    public void SetItems(IEnumerable<SongTrack> tracks)
    {
        var list = tracks.ToList();
        // 恢复失败置灰持久化状态（搜索/本地/歌单等所有共用此列表的页面统一生效）
        FailedTrackStore.ApplyAll(list);
        foreach (var t in list) { t.ShowCheckbox = BatchMode; }
        PartList.ItemsSource = list;
        RefreshChecks();
    }

    /// <summary>当前选中歌曲；无选中返回 null。</summary>
    public SongTrack? SelectedItem => PartList.SelectedItem as SongTrack;

    /// <summary>全部当前曲目（批量操作 / 去重分组用）。</summary>
    public IReadOnlyList<SongTrack> AllItems() =>
        (PartList.ItemsSource as IEnumerable<SongTrack>)?.ToList() ?? new List<SongTrack>();

    /// <summary>当前被勾选的曲目。</summary>
    public IReadOnlyList<SongTrack> CheckedItems() => AllItems().Where(t => t.IsChecked).ToList();

    /// <summary>行容器复用时按是否属于去重重复组切换分组底色（dup 类绑定 GroupBack）。</summary>
    private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is ListBoxItem item && item.DataContext is SongTrack t)
            item.Classes.Set("dup", t.InDupGroup);
    }

    /// <summary>选中指定索引。</summary>
    public void SelectIndex(int index) => PartList.SelectedIndex = index;

    /// <summary>进入 / 退出批量模式：切换复选框显隐与多选模式，并清空既有勾选。</summary>
    public void SetBatchMode(bool on)
    {
        BatchMode = on;
        HeadCheck.IsVisible = on;
        HeadCheck.IsChecked = false;
        PartList.SelectionMode = on ? SelectionMode.Multiple : SelectionMode.Single;
        foreach (var t in AllItems())
        {
            t.ShowCheckbox = on;
            t.IsChecked = false;
        }
        // 普通属性无变更通知，重建数据源以重新绑定行模板，确保行内复选框显隐生效。
        SetItems(AllItems());
    }

    /// <summary>把指定曲目预先勾选（去重核对用）。</summary>
    public void PreCheck(IEnumerable<SongTrack> tracks)
    {
        var set = tracks.ToHashSet();
        foreach (var t in AllItems()) t.IsChecked = set.Contains(t);
        SetItems(AllItems());
    }

    /// <summary>切换“专辑”列表头：去重态下该列展示真实歌曲文件名，表头显示“歌曲文件名”，其余状态恢复“专辑”。</summary>
    public void SetAlbumHeader(bool showFileName)
    {
        AlbumHead.Text = showFileName ? "歌曲文件名" : "专辑";
    }

    /// <summary>挂载上下文菜单（由在线页/本地页分别构建）；空白区右键时取消打开。</summary>
    public void AttachContextMenu(ContextMenu menu)
    {
        PartList.ContextMenu = menu;
        menu.Opening += (_, e) =>
        {
            // 空白区右键不弹菜单
            if (!_rightClickOnItem) { e.Cancel = true; return; }
            // 在线搜索结果中的失败置灰行：不弹右键菜单
            if (BlockMenuForFailed &&
                PartList.SelectedItem is SongTrack failed && failed.IsFailed)
            {
                e.Cancel = true;
            }
        };
    }

    /// <summary>刷新复选框与表头全选态显示。</summary>
    private void RefreshChecks()
    {
        var items = AllItems();
        int checkedCount = items.Count(t => t.IsChecked);
        // 先解绑表头回调，避免下方设置 IsChecked 反向把所有曲目清零（同步态由代码直接驱动）。
        HeadCheck.IsCheckedChanged -= OnHeadCheckChanged;
        HeadCheck.IsChecked = checkedCount == 0 ? false : checkedCount == items.Count ? true : null;
        HeadCheck.IsCheckedChanged += OnHeadCheckChanged;
        // 触发行模板重绘以同步 IsChecked / ShowCheckbox 绑定状态。
        PartList.InvalidateVisual();
    }

    private void RaiseActivated()
    {
        if (PartList.SelectedItem is SongTrack track)
            ItemActivated?.Invoke(track);
    }
}
