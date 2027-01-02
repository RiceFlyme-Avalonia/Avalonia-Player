# Avalonia-Player 媒体播放器

基于 **Avalonia UI 12 + .NET 10（C#）** 的桌面音乐播放器，使用 **FFmpeg** 解码、**NAudio** 输出，支持在线搜索、本地歌曲与播放页三种模式，兼容 ape / flac / mp3 等常见格式，并提供歌词、下载、多皮肤与欢迎窗口等功能。

> 当前版本：**v1.3.0**　|　目标框架：`net10.0-windows`　|　平台：Windows 10/11 x64

## 功能特性

- **三种使用模式**：在线搜索、本地歌曲库、沉浸式播放页，可自由切换。
- **格式兼容**：FFmpeg 解码，支持 mp3 / flac / ape / wav / m4a / ogg 等常见音频格式；TagLibSharp 读取标题、歌手、专辑、时长等元数据。
- **播放控制**：顺序/随机/单曲循环、上一首/下一首、音量与倍速、播放列表、进度拖动、波形展示等。
- **歌词与写真**：桌面/播放页歌词显示、字号颜色与对齐设置、歌手写真。
- **在线音源**：通过网易云、酷我、酷狗、音乐库等公开接口聚合搜索与播放，多源候选自动轮换；搜索结果按播放音质显示对应格式与大小，支持普通/高品质/无损下载；接口为第三方公共服务，可能变动、限流或失效。
- **本地音乐**：目录扫描、时长与格式过滤、多视图（紧凑卡片/详细列表）、搜索与收藏；本地歌曲列表独立 JSON 持久化，默认纯手动扫描，清空/增删只改列表不删歌曲文件。
- **下载管理**：下载命名、普通/高品质/无损三档下载子菜单（无损不可用时自动逐级降级到高品质、普通）、下载列表与状态持久化。
- **个性化**：多套皮肤（含经典 Windows XP「Luna Blue」风格）、原生/自定义标题栏、窗口透明度等。
- **欢迎窗口**：可在设置中开启，启动时显示欢迎窗并播放启动音乐；欢迎窗与主窗口创建、音乐播放进行汇合控制，避免主窗口过早显示或闪退。
- **单实例唤醒**：重复启动时激活已有窗口。

## 技术栈

- .NET 10（`net10.0-windows`）、C#、Avalonia UI 12.1.5
- FFmpeg.AutoGen 9.x + 外置 FFmpeg 共享库（avcodec / avformat / avutil / swresample / swscale）
- NAudio 2.4（WaveOut 输出）、TagLibSharp（元数据）、System.Speech（可选语音问候）
- 单文件自包含发布（`PublishSingleFile` + 裁剪，FFmpeg 原生库外置）

## 环境要求

- Windows 10 / 11（x64）。
- 在线功能需要可访问对应音乐接口与网络；本地播放无需联网。
- 开发构建需安装 [.NET 10 SDK](https://dotnet.microsoft.com/download)。

## 构建

```powershell
dotnet restore
dotnet build -c Release
```

发布：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -o publish
```

> **FFmpeg 原生库**：仓库不包含 FFmpeg 二进制。发布时需将以下 5 个 DLL 放到 `native\ffmpeg\`（构建会复制到 exe 同目录），或直接使用 Release 压缩包（已附带）：
> `avcodec-63.dll`、`avformat-63.dll`、`avutil-61.dll`、`swresample-7.dll`、`swscale-10.dll`。
> FFmpeg 为开源软件，遵循 LGPL/GPL 许可，详见 <https://ffmpeg.org/legal.html>。

## 目录结构

```
Avalonia-Player/
├─ Assets/            # 图标、按钮等 Avalonia 资源
├─ config/            # font-sources.json、默认 settings.json（运行时生成其余数据）
├─ Core/              # 音频引擎、FFmpeg 封装、音源解析、下载、歌词、设置、PwshHost 等
├─ Views/             # 主窗口、在线/本地/播放页、欢迎窗等 AXAML
├─ native/ffmpeg/     # （不入库）FFmpeg 共享库，发布时准备
├─ App.axaml(.cs)
├─ Program.cs
├─ Player.csproj
└─ 发布.ps1
```

## 配置与数据

- `config/settings.json`：播放器设置（首次运行可自动生成）。
- 运行时还会生成 `playlists.json`、`search-history.json`、`playback-state.json`、`downloads.json`、`videos.json`、`local-dirs.json`、`player.log` 以及 `config/cache/` 图片缓存等，均可删除后重建。
- **字体**：程序运行时优先从 Windows 系统目录提取字体；缺失时按 `config/font-sources.json` 中的直链下载。公开仓库已清空其中的下载 URL（保留字体族与许可说明），如需自动下载请自行填写合法可用的地址。
- **启动音乐**：`config/Sound/启动.wav` 未随仓库/Release 分发（可能涉及系统音效版权）。如需该功能，请自行准备合法音频并放到该路径。

## 免责声明

- 本项目仅供学习与技术交流，按“现状”提供。
- 在线搜索/解析能力来自第三方公开接口，本项目不存储、不提供任何音乐版权内容；音乐的版权归原平台与权利人所有，请仅用于个人学习并遵守相关法律法规，勿用于侵权传播或商业用途。
- FFmpeg、NAudio、TagLibSharp 等第三方组件遵循各自开源许可；字体、音效等资源版权归各自权利人所有。


<!-- SCREENSHOTS:START -->
## 界面预览

![本地歌曲与右键操作](docs/screenshots/01-main.png)

<!-- SCREENSHOTS:END -->


## 许可

本项目基于 [MIT License](LICENSE) 开源，版权所有 © 2026 RiceFlyme。

> 第三方组件（如 Avalonia 等 NuGet 依赖）遵循其各自许可证，具体以各依赖包内的 LICENSE 为准。
> 媒体播放器动态链接的 FFmpeg 原生库采用 LGPL-2.1-or-later，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
