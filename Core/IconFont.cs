namespace Player.Core;

/// <summary>
/// 图标字体常量：统一管理 Segoe Fluent Icons 字体名与各图标的 Unicode 码位（PUA 区）。
/// 全项目字体图标统一从这里取，避免散落的魔法字符串；同时 Assets\icons 下有同源
/// 高清 PNG（由系统字体渲染），供需要 Image 资源或不依赖字体的场景使用。
/// 码位已经真机渲染核对，与参考截图一致。
/// </summary>
public static class IconFont
{
    /// <summary>图标字体名（Windows 10/11 自带 Segoe Fluent Icons）。</summary>
    public const string Family = "Segoe Fluent Icons";

    // ---------- 播放控制 ----------
    public const string Play = "\uE768";        // 播放
    public const string Pause = "\uE769";       // 暂停
    public const string Previous = "\uE892";    // 上一首
    public const string Next = "\uE893";        // 下一首

    // ---------- 播放模式 ----------
    public const string RepeatAll = "\uE8EE";   // 列表循环（全部重复）
    public const string RepeatOne = "\uE8ED";   // 单曲循环
    public const string Shuffle = "\uE8B1";     // 随机播放

    // ---------- 音量 ----------
    public const string Volume = "\uE767";      // 音量
    public const string Mute = "\uE74F";       // 静音

    // ---------- 下载 / 文件 ----------
    public const string Download = "\uE896";    // 下载
    public const string Upload = "\uE898";      // 上传
    public const string Folder = "\uE838";      // 文件夹
    public const string Delete = "\uE74D";      // 删除（垃圾桶）
    public const string Refresh = "\uE895";     // 刷新

    // ---------- 搜索 / 历史 ----------
    public const string Search = "\uE721";      // 搜索
    public const string History = "\uE81C";     // 历史（时钟带箭头）

    // ---------- 视图切换 ----------
    public const string List = "\uE8FD";        // 列表（详细）
    public const string Grid = "\uE8A9";        // 网格（平铺）

    // ---------- 通用 ----------
    public const string Close = "\uE711";       // 关闭
    public const string Power = "\uE7E8";       // 电源
    public const string Help = "\uE897";        // 帮助
    public const string Add = "\uE710";         // 添加（加号）
    public const string Info = "\uE946";        // 信息（圆圈 i）
    public const string Sort = "\uE7C1";        // 排序
    public const string Clear = "\uE75D";      // 清空（橡皮擦）
    public const string CheckList = "\uE73E";    // 复选列表（批量）
    public const string BatchEnter = "\uE10B";   // 进入批量管理
    public const string BatchExit = "\uE10A";    // 退出批量
    public const string Dedup = "\uE16E";        // 一键去重
    public const string Lyric = "\uE142";        // 歌词
}
