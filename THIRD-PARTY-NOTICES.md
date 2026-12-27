# 第三方组件声明 / Third-Party Notices

## FFmpeg（原生共享库）

本程序通过 **FFmpeg.AutoGen** 动态加载 FFmpeg 共享库，随 Release 一并分发的原生 DLL 包括：

- `avcodec-63.dll`（libavcodec 63.24.100）
- `avformat-63.dll`（libavformat 63.16.100）
- `avutil-61.dll`（libavutil 61.19.100）
- `swresample-7.dll`（libswresample 7.6.100）
- `swscale-10.dll`（libswscale 10.5.100）

这些库采用 **GNU Lesser General Public License v2.1 or later（LGPL-2.1-or-later）** 许可。

- 官方网站与源码：<https://ffmpeg.org>（对应版本源码见 <https://ffmpeg.org/download.html>）
- LGPL 许可证全文：<https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html>
- 分发方式：以**独立 DLL 文件**形式随程序发布（动态链接），未对其进行修改；用户可自行替换为同版本或兼容版本的官方构建。
- 为满足 CI 可复现构建，上述 DLL 被打包为 `ffmpeg-*-win-x64-shared.zip`，作为本仓库 `deps-ffmpeg-*` 预发布 Release 的构建依赖资产提供，包内同样附带本声明。

## NuGet 依赖

本项目使用的主要托管依赖包括 Avalonia（MIT）、NAudio（MIT）、TagLibSharp（LGPL-2.1-or-later）、FFmpeg.AutoGen（MIT）、System.Speech（MIT）等。各依赖的具体许可证与版权声明以对应 NuGet 包内的 LICENSE / NOTICE 文件为准。

> 说明：本程序不预置受版权保护的字体与启动音效；字体在运行时从系统提取或按 `config/font-sources.json` 配置的来源下载，相关资源版权归各自权利人所有。
