using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Player.Core;

/// <summary>
/// 播放器设置模型（config\settings.json 的「播放器设置」分区）。
/// 复用软件工具箱 SettingsStore 的设计：已识别键映射为强类型属性，
/// 未识别键原样保留在 Extra 中，读取旧配置不会丢数据。
/// </summary>
public sealed class PlayerSettings
{
    /// <summary>窗口标题（默认 媒体播放器）。</summary>
    public string 标题 { get; set; } = "媒体播放器";

    /// <summary>皮肤方案 id：classic-light / classic-dark（默认 classic-light）。</summary>
    public string 皮肤方案 { get; set; } = "classic-light";

    /// <summary>界面语言：简 / 繁 / 英（当前先做简体，预留切换）。</summary>
    public string 界面语言 { get; set; } = "简";

    /// <summary>启动音量（0-100，默认 80）。</summary>
    public string 音量 { get; set; } = "80";

    /// <summary>播放模式：顺序播放 / 单曲循环 / 随机播放（默认顺序播放）。</summary>
    public string 播放模式 { get; set; } = "顺序播放";

    /// <summary>手动添加的具体文件，多个文件用 | 分隔（不经过时长/格式过滤，持久化）。</summary>
    public string 手动文件 { get; set; } = "";

    /// <summary>自动扫描时长规则：2分钟以上 / 30秒以上 / 全部时长（默认 2分钟以上）。</summary>
    public string 扫描时长 { get; set; } = "2分钟以上";

    /// <summary>自动扫描格式规则：常见格式 / 全部音频格式（默认 常见格式）。</summary>
    public string 扫描格式 { get; set; } = "常见格式";

    /// <summary>双击歌曲后是否自动切换到播放页：是 / 否（默认是）。</summary>
    public string 自动进播放页 { get; set; } = "是";

    /// <summary>下载文件命名规则：歌曲名-歌手 / 歌手-歌曲名（默认 歌曲名-歌手）。</summary>
    public string 下载命名 { get; set; } = "歌曲名-歌手";

    /// <summary>播放音质：标准MP3 / 高品质 / 无损FLAC（默认 标准MP3；音源不可用时自动回退）。</summary>
    public string 播放音质 { get; set; } = "标准MP3";

    /// <summary>下载音质：标准MP3 / 高品质 / 无损FLAC（默认 标准MP3；音源不可用时自动回退）。</summary>
    public string 下载音质 { get; set; } = "标准MP3";

    /// <summary>下载保存目录；为空时使用系统音乐文件夹（Environment.SpecialFolder.MyMusic）。</summary>
    public string 下载位置 { get; set; } = "";

    /// <summary>本地歌曲默认视图：详细数据 / 平铺 / 文件夹（默认 详细数据）。</summary>
    public string 本地视图 { get; set; } = "详细数据";

    /// <summary>本地歌曲被“清空列表”移除后忽略的文件路径，多个用 | 分隔；重扫目录时不再带回。</summary>
    public string 忽略文件 { get; set; } = "";

    /// <summary>视频自动扫描目录，多个目录用 | 分隔；为空时未指定。</summary>
    public string 视频目录 { get; set; } = "";

    /// <summary>视频自动扫描格式规则：常见格式 / 全部视频格式（默认 常见格式）。</summary>
    public string 视频格式规则 { get; set; } = "常见格式";

    /// <summary>视频默认视图：详细数据 / 平铺 / 文件夹（默认 详细数据）。</summary>
    public string 视频视图 { get; set; } = "详细数据";

    /// <summary>开机是否自动启动：是 / 否（默认否）。</summary>
    public string 开机自启动 { get; set; } = "否";

    /// <summary>开机自启动方式：启动文件夹 / 注册表 / 任务计划程序（默认启动文件夹）。</summary>
    public string 自启动方式 { get; set; } = "启动文件夹";

    /// <summary>启动时是否播放问候音：是 / 否（默认否）。</summary>
    public string 问候音 { get; set; } = "否";

    /// <summary>启动恢复队列后是否自动播放歌曲：是 / 否（默认否）。</summary>
    public string 自动播放歌曲 { get; set; } = "否";

    /// <summary>是否显示系统原生标题栏（含标题文字与右上最小化/最大化/关闭）：是 / 否（默认是）。隐藏时保留应用内品牌 logo。</summary>
    public string 原生标题栏 { get; set; } = "是";

    /// <summary>是否在资源管理器音频文件右键菜单注册“媒体播放器”级联菜单（播放/加本地/加歌单）：是 / 否（出厂默认否，由用户在设置页手动开启）。</summary>
    public string 资源管理器菜单 { get; set; } = "否";

    /// <summary>资源管理器级联菜单顶层显示名称（默认“媒体播放器”）。</summary>
    public string 右键菜单名称 { get; set; } = "媒体播放器";

    /// <summary>右键菜单是否显示“播放”固定项：是 / 否（默认是）。</summary>
    public string 右键显示播放 { get; set; } = "是";

    /// <summary>右键菜单是否显示“添加到本地歌曲”固定项：是 / 否（默认是）。</summary>
    public string 右键显示本地 { get; set; } = "是";

    /// <summary>右键菜单是否显示“新建歌单…”固定项：是 / 否（默认是）。</summary>
    public string 右键显示新建歌单 { get; set; } = "是";

    /// <summary>右键菜单是否显示“歌单”子菜单：是 / 否（默认是）。</summary>
    public string 右键显示歌单 { get; set; } = "是";

    /// <summary>右键菜单中被隐藏的歌单 Id，多个用 | 分隔。</summary>
    public string 右键隐藏歌单 { get; set; } = "";

    /// <summary>右键菜单歌单顺序（歌单 Id 用 | 分隔；未列出的新歌单按创建时间追加到末尾）。</summary>
    public string 右键歌单顺序 { get; set; } = "";

    // ---------- 桌面歌词 ----------

    /// <summary>是否显示桌面歌词悬浮窗：是 / 否（默认否）。</summary>
    public string 歌词显示 { get; set; } = "否";

    /// <summary>歌词字体名（默认 楷体）。</summary>
    public string 歌词字体 { get; set; } = "楷体";

    /// <summary>歌词字号（默认 36）。</summary>
    public string 歌词字号 { get; set; } = "36";

    /// <summary>歌词渐变起始色（#RRGGBB，默认暖黄）。</summary>
    public string 歌词颜色起 { get; set; } = "#FFD54F";

    /// <summary>歌词渐变结束色（#RRGGBB，默认暖黄）。</summary>
    public string 歌词颜色止 { get; set; } = "#FFA000";

    /// <summary>歌词不透明度百分比 0-100（默认 100 不透明）。</summary>
    public string 歌词透明度 { get; set; } = "100";

    /// <summary>歌词行模式：单行 / 双行（默认单行）。</summary>
    public string 歌词行模式 { get; set; } = "单行";

    /// <summary>歌词方向：横向 / 竖向（默认横向）。</summary>
    public string 歌词方向 { get; set; } = "横向";

    /// <summary>歌词是否置顶：是 / 否（默认是）。</summary>
    public string 歌词置顶 { get; set; } = "是";

    /// <summary>歌词窗口位置：x,y（为空时首次定位到屏幕上方居中）。</summary>
    public string 歌词位置 { get; set; } = "";

    /// <summary>歌词是否锁定：锁定后禁止拖动，控制按钮条折叠为小锁图标。是 / 否（默认否）。</summary>
    public string 歌词锁定 { get; set; } = "否";

    /// <summary>歌词时间偏移（秒，可为负；±0.5 秒步进，默认 0）。正值歌词提前，负值滞后。</summary>
    public string 歌词偏移 { get; set; } = "0";

    // ---------- 播放页歌词（内嵌歌词，与桌面悬浮歌词独立持久化） ----------

    /// <summary>播放页歌词字体名（默认 微软雅黑）。</summary>
    public string 播放页歌词字体 { get; set; } = "微软雅黑";

    /// <summary>播放页歌词字号（默认 14）。</summary>
    public string 播放页歌词字号 { get; set; } = "14";

    /// <summary>播放页歌词渐变起始色（#RRGGBB，默认黑）。</summary>
    public string 播放页歌词颜色起 { get; set; } = "#000000";

    /// <summary>播放页歌词渐变结束色（#RRGGBB，默认黑）。</summary>
    public string 播放页歌词颜色止 { get; set; } = "#000000";

    /// <summary>播放页歌词不透明度百分比 0-100（默认 100）。</summary>
    public string 播放页歌词透明度 { get; set; } = "100";

    // ---------- 定时任务 ----------

    /// <summary>定时模式：关闭 / 定时时刻 / 倒计时（默认关闭）。</summary>
    public string 定时模式 { get; set; } = "关闭";

    /// <summary>定时动作：退出程序 / 关机（默认退出程序）。</summary>
    public string 定时动作 { get; set; } = "退出程序";

    /// <summary>定时时刻（HH:mm，定时时刻模式使用，默认 23:00）。</summary>
    public string 定时时刻 { get; set; } = "23:00";

    /// <summary>倒计时分钟数（倒计时模式使用，默认 30）。</summary>
    public string 倒计时分钟 { get; set; } = "30";

    // ---------- 视频 ----------

    /// <summary>视频渲染模式：适应 / 填充 / 拉伸 / 原始（默认适应）。</summary>
    public string 渲染模式 { get; set; } = "适应";

    /// <summary>视频是否启用硬件加速解码：是 / 否（默认否；开启失败自动回退软解）。</summary>
    public string 硬件加速 { get; set; } = "否";

    // ---------- 目录（自定义为空时回退 Paths 默认目录） ----------

    /// <summary>播放缓存目录（在线曲本地缓存）；为空回退 Paths.OnlineCacheDir。</summary>
    public string 缓存目录 { get; set; } = "";

    /// <summary>歌词保存目录；为空回退 Paths.LyricDir。</summary>
    public string 歌词目录 { get; set; } = "";

    /// <summary>歌手写真目录；为空回退 Paths.ArtistDir。</summary>
    public string 写真目录 { get; set; } = "";

    // ---------- 播放 ----------

    /// <summary>淡入淡出时长（毫秒，默认 1000；起播淡入、结束淡出）。</summary>
    public string 淡入淡出毫秒 { get; set; } = "1000";

    /// <summary>缓存大小模式：无限制 / 限制（默认无限制）。</summary>
    public string 缓存限制 { get; set; } = "无限制";

    /// <summary>缓存大小上限（MB，至少 2048，默认 2048）。</summary>
    public string 缓存上限MB { get; set; } = "2048";

    // ---------- 视频 / 设备 ----------

    /// <summary>硬件加速后端：自动选择 / DXVA2 / D3D11 / NVIDIA CUDA（默认自动选择）。</summary>
    public string 硬件加速后端 { get; set; } = "自动选择";

    /// <summary>音频输出设备标识；为空使用系统默认设备。</summary>
    public string 音频设备 { get; set; } = "";

    // ---------- 播放页样式 ----------

    /// <summary>播放器背景样式：歌手写真 / 唱片封面 / 随机精选背景（默认歌手写真）。</summary>
    public string 播放器样式 { get; set; } = "歌手写真";

    /// <summary>写真背景不透明度百分比 0-100（默认 32）。</summary>
    public string 写真透明度 { get; set; } = "32";

    /// <summary>是否显示波纹动画：是 / 否（默认否）。</summary>
    public string 波纹显示 { get; set; } = "否";

    /// <summary>波纹颜色（#RRGGBB，默认暖黄）。</summary>
    public string 波纹颜色 { get; set; } = "#FFD54F";

    /// <summary>波纹形状：曲线 / 柱形 / 阶梯条形（默认曲线）。</summary>
    public string 波纹形状 { get; set; } = "曲线";

    /// <summary>波纹是否启用纵向渐变：是 / 否（默认否；渐变顶部固定白色，底部沿用波纹颜色）。</summary>
    public string 波纹渐变 { get; set; } = "否";

    /// <summary>当前倍速档位（默认 1.0）。</summary>
    public string 倍速 { get; set; } = "1.0";

    /// <summary>定时“播放 n 首”触发的首数（默认 5）。</summary>
    public string 播放首数 { get; set; } = "5";

    /// <summary>settings.json 中未识别的键（原样保留，后续功能逐步迁移为类型化属性）。</summary>
    public Dictionary<string, string> Extra { get; } = new(StringComparer.Ordinal);

    /// <summary>合法下载命名规则集合。</summary>
    public static readonly string[] KnownDownloadNaming = { "歌曲名-歌手", "歌手-歌曲名" };

    /// <summary>合法音质档位集合（播放/下载共用）。</summary>
    public static readonly string[] KnownQualities = AudioQuality.Known;

    /// <summary>合法本地视图集合。</summary>
    public static readonly string[] KnownLocalViews = { "详细数据", "平铺", "文件夹" };

    /// <summary>合法视频视图集合（与本地歌曲三视图口径一致）。</summary>
    public static readonly string[] KnownVideoViews = { "详细数据", "平铺", "文件夹" };

    /// <summary>合法开机自启动方式集合。</summary>
    public static readonly string[] KnownAutostartMethods = { "启动文件夹", "注册表", "任务计划程序" };

    /// <summary>合法歌词行模式集合。</summary>
    public static readonly string[] KnownLyricLineModes = { "单行", "双行" };

    /// <summary>合法歌词方向集合。</summary>
    public static readonly string[] KnownLyricOrientations = { "横向", "竖向" };

    /// <summary>合法定时模式集合。</summary>
    public static readonly string[] KnownTimerModes = { "关闭", "定时时刻", "倒计时", "播放n首" };

    /// <summary>合法定时动作集合。</summary>
    public static readonly string[] KnownTimerActions = { "暂停", "退出程序", "关机" };

    /// <summary>合法缓存大小模式集合。</summary>
    public static readonly string[] KnownCacheModes = { "无限制", "限制" };

    /// <summary>合法硬件加速后端集合。</summary>
    public static readonly string[] KnownHwBackends = { "自动选择", "DXVA2", "D3D11", "NVIDIA CUDA" };

    /// <summary>合法播放器背景样式集合。</summary>
    public static readonly string[] KnownPlayerStyles = { "歌手写真", "唱片封面", "随机精选背景" };

    /// <summary>合法波纹形状集合。</summary>
    public static readonly string[] KnownWaveShapes = { "曲线", "柱形", "阶梯条形" };

    /// <summary>合法开关（是 / 否）集合。</summary>
    public static readonly string[] KnownOnOff = { "是", "否" };

    /// <summary>合法倍速档位集合。</summary>
    public static readonly string[] KnownSpeeds = { "0.5", "0.75", "1.0", "1.25", "1.5", "2.0" };

    /// <summary>歌词渐变颜色套餐（名称 / 起始色 / 结束色）；歌词窗右键菜单与设置页下拉框共用。</summary>
    public static readonly (string Name, string From, string To)[] LyricColorSchemes =
    {
        ("海洋蓝", "#1E90FF", "#00BFFF"),
        ("纯白", "#FFFFFF", "#E8E8E8"),
        ("暖黄", "#FFD54F", "#FFA000"),
        ("翠绿", "#4CAF50", "#00C853"),
        ("粉红", "#F06292", "#EC407A"),
        ("朱红", "#EF5350", "#C62828"),
        ("青蓝", "#26C6DA", "#0097A7"),
    };

    /// <summary>合法视频渲染模式集合。</summary>
    public static readonly string[] KnownRenderModes = { "适应", "填充", "拉伸", "原始" };

    /// <summary>
    /// 实际下载目录：自定义位置优先，否则返回系统音乐文件夹（确保目录存在）。
    /// </summary>
    public string ResolveDownloadDir()
    {
        if (!string.IsNullOrWhiteSpace(下载位置)) return 下载位置.Trim();
        return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
    }

    /// <summary>实际播放缓存目录：自定义优先，否则默认在线缓存目录。</summary>
    public string ResolveCacheDir() =>
        !string.IsNullOrWhiteSpace(缓存目录) ? 缓存目录.Trim() : Paths.OnlineCacheDir;

    /// <summary>实际歌词保存目录：自定义优先，否则默认歌词目录。</summary>
    public string ResolveLyricDir() =>
        !string.IsNullOrWhiteSpace(歌词目录) ? 歌词目录.Trim() : Paths.LyricDir;

    /// <summary>实际歌手写真目录：自定义优先，否则默认写真目录。</summary>
    public string ResolveArtistDir() =>
        !string.IsNullOrWhiteSpace(写真目录) ? 写真目录.Trim() : Paths.ArtistDir;

    /// <summary>重置为出厂默认值，并清空用户数据项与未识别键。</summary>
    public void ResetDefaults()
    {
        var d = new PlayerSettings();
        标题 = d.标题;
        皮肤方案 = d.皮肤方案;
        界面语言 = d.界面语言;
        音量 = d.音量;
        播放模式 = d.播放模式;
        手动文件 = d.手动文件;
        扫描时长 = d.扫描时长;
        扫描格式 = d.扫描格式;
        自动进播放页 = d.自动进播放页;
        下载命名 = d.下载命名;
        播放音质 = d.播放音质;
        下载音质 = d.下载音质;
        下载位置 = d.下载位置;
        本地视图 = d.本地视图;
        忽略文件 = d.忽略文件;
        视频目录 = d.视频目录;
        视频格式规则 = d.视频格式规则;
        视频视图 = d.视频视图;
        开机自启动 = d.开机自启动;
        自启动方式 = d.自启动方式;
        问候音 = d.问候音;
        自动播放歌曲 = d.自动播放歌曲;
        原生标题栏 = d.原生标题栏;
        资源管理器菜单 = d.资源管理器菜单;
        右键菜单名称 = d.右键菜单名称;
        右键显示播放 = d.右键显示播放;
        右键显示本地 = d.右键显示本地;
        右键显示新建歌单 = d.右键显示新建歌单;
        右键显示歌单 = d.右键显示歌单;
        右键隐藏歌单 = d.右键隐藏歌单;
        右键歌单顺序 = d.右键歌单顺序;
        歌词显示 = d.歌词显示;
        歌词字体 = d.歌词字体;
        歌词字号 = d.歌词字号;
        歌词颜色起 = d.歌词颜色起;
        歌词颜色止 = d.歌词颜色止;
        歌词透明度 = d.歌词透明度;
        歌词行模式 = d.歌词行模式;
        歌词方向 = d.歌词方向;
        歌词置顶 = d.歌词置顶;
        歌词位置 = d.歌词位置;
        歌词锁定 = d.歌词锁定;
        歌词偏移 = d.歌词偏移;
        播放页歌词字体 = d.播放页歌词字体;
        播放页歌词字号 = d.播放页歌词字号;
        播放页歌词颜色起 = d.播放页歌词颜色起;
        播放页歌词颜色止 = d.播放页歌词颜色止;
        播放页歌词透明度 = d.播放页歌词透明度;
        定时模式 = d.定时模式;
        定时动作 = d.定时动作;
        定时时刻 = d.定时时刻;
        倒计时分钟 = d.倒计时分钟;
        渲染模式 = d.渲染模式;
        硬件加速 = d.硬件加速;
        缓存目录 = d.缓存目录;
        歌词目录 = d.歌词目录;
        写真目录 = d.写真目录;
        淡入淡出毫秒 = d.淡入淡出毫秒;
        缓存限制 = d.缓存限制;
        缓存上限MB = d.缓存上限MB;
        硬件加速后端 = d.硬件加速后端;
        音频设备 = d.音频设备;
        播放器样式 = d.播放器样式;
        写真透明度 = d.写真透明度;
        波纹显示 = d.波纹显示;
        波纹颜色 = d.波纹颜色;
        波纹形状 = d.波纹形状;
        波纹渐变 = d.波纹渐变;
        倍速 = d.倍速;
        播放首数 = d.播放首数;
        Extra.Clear();
    }
}

/// <summary>config\settings.json 读取与写回（UTF-8 无 BOM，保持「播放器设置」分区结构）。</summary>
public static class SettingsStore
{
    private const string Section = "播放器设置";

    public static string SettingsPath => Path.Combine(Paths.ConfigDir, "settings.json");

    /// <summary>读取设置；文件不存在/损坏时返回默认值（不抛异常、不覆盖用户文件）。</summary>
    public static PlayerSettings Load()
    {
        var s = new PlayerSettings();
        string path = SettingsPath;
        if (!File.Exists(path)) return s;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, new UTF8Encoding(false)));
            if (doc.RootElement.TryGetProperty(Section, out var sec) && sec.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in sec.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.String) continue;
                    string v = p.Value.GetString() ?? "";
                    switch (p.Name)
                    {
                        case "标题": s.标题 = v.Length > 0 ? v : "媒体播放器"; break;
                        case "皮肤方案": s.皮肤方案 = v; break;
                        case "界面语言": s.界面语言 = v; break;
                        case "音量": s.音量 = v; break;
                        case "播放模式": s.播放模式 = v; break;
                        case "手动文件": s.手动文件 = v; break;
                        case "扫描时长": s.扫描时长 = v; break;
                        case "扫描格式": s.扫描格式 = v; break;
                        case "自动进播放页": s.自动进播放页 = v; break;
                        case "下载命名": s.下载命名 = v; break;
                        case "播放音质": s.播放音质 = v; break;
                        case "下载音质": s.下载音质 = v; break;
                        case "下载位置": s.下载位置 = v; break;
                        case "本地视图": s.本地视图 = v; break;
                        case "忽略文件": s.忽略文件 = v; break;
                        case "视频目录": s.视频目录 = v; break;
                        case "视频格式规则": s.视频格式规则 = v; break;
                        case "视频视图": s.视频视图 = v; break;
                        case "开机自启动": s.开机自启动 = v; break;
                        case "自启动方式": s.自启动方式 = v; break;
                        case "问候音": s.问候音 = v; break;
                        case "自动播放歌曲": s.自动播放歌曲 = v; break;
                        case "原生标题栏": s.原生标题栏 = v; break;
                        case "资源管理器菜单": s.资源管理器菜单 = v; break;
                        case "右键菜单名称": s.右键菜单名称 = string.IsNullOrWhiteSpace(v) ? "媒体播放器" : v; break;
                        case "右键显示播放": s.右键显示播放 = v; break;
                        case "右键显示本地": s.右键显示本地 = v; break;
                        case "右键显示新建歌单": s.右键显示新建歌单 = v; break;
                        case "右键显示歌单": s.右键显示歌单 = v; break;
                        case "右键隐藏歌单": s.右键隐藏歌单 = v; break;
                        case "右键歌单顺序": s.右键歌单顺序 = v; break;
                        case "歌词显示": s.歌词显示 = v; break;
                        case "歌词字体": s.歌词字体 = v; break;
                        case "歌词字号": s.歌词字号 = v; break;
                        case "歌词颜色起": s.歌词颜色起 = v; break;
                        case "歌词颜色止": s.歌词颜色止 = v; break;
                        case "歌词透明度": s.歌词透明度 = MigrateOpacity(v); break;
                        case "歌词行模式": s.歌词行模式 = v; break;
                        case "歌词方向": s.歌词方向 = v; break;
                        case "歌词置顶": s.歌词置顶 = v; break;
                        case "歌词位置": s.歌词位置 = v; break;
                        case "歌词锁定": s.歌词锁定 = v; break;
                        case "歌词偏移": s.歌词偏移 = v; break;
                        case "播放页歌词字体": s.播放页歌词字体 = v; break;
                        case "播放页歌词字号": s.播放页歌词字号 = v; break;
                        case "播放页歌词颜色起": s.播放页歌词颜色起 = v; break;
                        case "播放页歌词颜色止": s.播放页歌词颜色止 = v; break;
                        case "播放页歌词透明度": s.播放页歌词透明度 = v; break;
                        case "定时模式": s.定时模式 = v; break;
                        case "定时动作": s.定时动作 = v; break;
                        case "定时时刻": s.定时时刻 = v; break;
                        case "倒计时分钟": s.倒计时分钟 = v; break;
                        case "渲染模式": s.渲染模式 = v; break;
                        case "硬件加速": s.硬件加速 = v; break;
                        case "缓存目录": s.缓存目录 = v; break;
                        case "歌词目录": s.歌词目录 = v; break;
                        case "写真目录": s.写真目录 = v; break;
                        case "淡入淡出毫秒": s.淡入淡出毫秒 = v; break;
                        case "缓存限制": s.缓存限制 = v; break;
                        case "缓存上限MB": s.缓存上限MB = v; break;
                        case "硬件加速后端": s.硬件加速后端 = v; break;
                        case "音频设备": s.音频设备 = v; break;
                        case "播放器样式": s.播放器样式 = v; break;
                        case "写真透明度": s.写真透明度 = v; break;
                        case "波纹显示": s.波纹显示 = v; break;
                        case "波纹颜色": s.波纹颜色 = v; break;
                        case "波纹形状": s.波纹形状 = v; break;
                        case "波纹渐变": s.波纹渐变 = v; break;
                        case "倍速": s.倍速 = v; break;
                        case "播放首数": s.播放首数 = v; break;
                        default: s.Extra[p.Name] = v; break;
                    }
                }
            }
        }
        catch { /* 解析失败用默认值 */ }
        // 非法枚举值回退默认；兼容旧配置
        if (!PlayerSettings.KnownHwBackends.Contains(s.硬件加速后端)) s.硬件加速后端 = "自动选择";
        if (!PlayerSettings.KnownCacheModes.Contains(s.缓存限制)) s.缓存限制 = "无限制";
        if (!PlayerSettings.KnownPlayerStyles.Contains(s.播放器样式)) s.播放器样式 = "歌手写真";
        if (!PlayerSettings.KnownWaveShapes.Contains(s.波纹形状)) s.波纹形状 = "曲线";
        if (!PlayerSettings.KnownOnOff.Contains(s.波纹渐变)) s.波纹渐变 = "否";
        if (!PlayerSettings.KnownSpeeds.Contains(s.倍速)) s.倍速 = "1.0";
        if (!PlayerSettings.KnownQualities.Contains(s.播放音质)) s.播放音质 = AudioQuality.Standard;
        if (!PlayerSettings.KnownQualities.Contains(s.下载音质)) s.下载音质 = AudioQuality.Standard;
        return s;
    }

    /// <summary>旧配置透明度为 0-255 口径（大于 100），加载时迁移为 0-100 百分比；新口径原样保留。</summary>
    private static string MigrateOpacity(string v)
    {
        if (!int.TryParse(v, out int n)) return v;
        if (n > 100) n = (int)Math.Round(n / 255.0 * 100);
        return Math.Clamp(n, 0, 100).ToString();
    }

    /// <summary>写回设置（已识别键 + 保留的 Extra 键）。</summary>
    public static void Save(PlayerSettings s)
    {
        try
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                w.WritePropertyName(Section);
                w.WriteStartObject();
                w.WriteString("标题", s.标题);
                w.WriteString("皮肤方案", s.皮肤方案);
                w.WriteString("界面语言", s.界面语言);
                w.WriteString("音量", s.音量);
                w.WriteString("播放模式", s.播放模式);
                w.WriteString("手动文件", s.手动文件);
                w.WriteString("扫描时长", s.扫描时长);
                w.WriteString("扫描格式", s.扫描格式);
                w.WriteString("自动进播放页", s.自动进播放页);
                w.WriteString("下载命名", s.下载命名);
                w.WriteString("播放音质", s.播放音质);
                w.WriteString("下载音质", s.下载音质);
                w.WriteString("下载位置", s.下载位置);
                w.WriteString("本地视图", s.本地视图);
                w.WriteString("忽略文件", s.忽略文件);
                w.WriteString("视频目录", s.视频目录);
                w.WriteString("视频格式规则", s.视频格式规则);
                w.WriteString("视频视图", s.视频视图);
                w.WriteString("开机自启动", s.开机自启动);
                w.WriteString("自启动方式", s.自启动方式);
                w.WriteString("问候音", s.问候音);
                w.WriteString("自动播放歌曲", s.自动播放歌曲);
                w.WriteString("原生标题栏", s.原生标题栏);
                w.WriteString("资源管理器菜单", s.资源管理器菜单);
                w.WriteString("右键菜单名称", s.右键菜单名称);
                w.WriteString("右键显示播放", s.右键显示播放);
                w.WriteString("右键显示本地", s.右键显示本地);
                w.WriteString("右键显示新建歌单", s.右键显示新建歌单);
                w.WriteString("右键显示歌单", s.右键显示歌单);
                w.WriteString("右键隐藏歌单", s.右键隐藏歌单);
                w.WriteString("右键歌单顺序", s.右键歌单顺序);
                w.WriteString("歌词显示", s.歌词显示);
                w.WriteString("歌词字体", s.歌词字体);
                w.WriteString("歌词字号", s.歌词字号);
                w.WriteString("歌词颜色起", s.歌词颜色起);
                w.WriteString("歌词颜色止", s.歌词颜色止);
                w.WriteString("歌词透明度", s.歌词透明度);
                w.WriteString("歌词行模式", s.歌词行模式);
                w.WriteString("歌词方向", s.歌词方向);
                w.WriteString("歌词置顶", s.歌词置顶);
                w.WriteString("歌词位置", s.歌词位置);
                w.WriteString("歌词锁定", s.歌词锁定);
                w.WriteString("歌词偏移", s.歌词偏移);
                w.WriteString("播放页歌词字体", s.播放页歌词字体);
                w.WriteString("播放页歌词字号", s.播放页歌词字号);
                w.WriteString("播放页歌词颜色起", s.播放页歌词颜色起);
                w.WriteString("播放页歌词颜色止", s.播放页歌词颜色止);
                w.WriteString("播放页歌词透明度", s.播放页歌词透明度);
                w.WriteString("定时模式", s.定时模式);
                w.WriteString("定时动作", s.定时动作);
                w.WriteString("定时时刻", s.定时时刻);
                w.WriteString("倒计时分钟", s.倒计时分钟);
                w.WriteString("渲染模式", s.渲染模式);
                w.WriteString("硬件加速", s.硬件加速);
                w.WriteString("缓存目录", s.缓存目录);
                w.WriteString("歌词目录", s.歌词目录);
                w.WriteString("写真目录", s.写真目录);
                w.WriteString("淡入淡出毫秒", s.淡入淡出毫秒);
                w.WriteString("缓存限制", s.缓存限制);
                w.WriteString("缓存上限MB", s.缓存上限MB);
                w.WriteString("硬件加速后端", s.硬件加速后端);
                w.WriteString("音频设备", s.音频设备);
                w.WriteString("播放器样式", s.播放器样式);
                w.WriteString("写真透明度", s.写真透明度);
                w.WriteString("波纹显示", s.波纹显示);
                w.WriteString("波纹颜色", s.波纹颜色);
                w.WriteString("波纹形状", s.波纹形状);
                w.WriteString("波纹渐变", s.波纹渐变);
                w.WriteString("倍速", s.倍速);
                w.WriteString("播放首数", s.播放首数);
                foreach (var kv in s.Extra)
                    w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            string json = Encoding.UTF8.GetString(ms.ToArray());
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(SettingsPath, json, new UTF8Encoding(false)); // 无 BOM，与工具箱一致
        }
        catch { /* 保存失败静默：不影响使用，下次启动仍读旧值 */ }
    }
}
