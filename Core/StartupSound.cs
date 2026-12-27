using System.Media;

namespace Player.Core;

/// <summary>
/// 启动音乐：播放工程内 config\Sound\启动.wav；本地缺失时回退参考工程绝对路径。
/// 后台线程同步播放，返回可等待任务：播放结束、失败或无文件均视为完成，不阻断启动流程。
/// </summary>
public static class StartupSound
{
    /// <summary>参考工程启动音绝对路径（本地文件缺失时兜底）。</summary>
    private const string FallbackPath = @"D:\ToolBox\软件工具箱XP\Sound\启动.wav";

    /// <summary>解析可用的 wav 路径；均不存在返回空串。</summary>
    private static string ResolvePath()
    {
        string local = Path.Combine(Paths.ConfigDir, "Sound", "启动.wav");
        if (File.Exists(local)) return local;
        if (File.Exists(FallbackPath)) return FallbackPath;
        return "";
    }

    /// <summary>
    /// 后台播放启动音，返回播放结束后完成的任务；无文件或任意异常均立即完成，不影响主流程。
    /// </summary>
    public static Task PlayAsync()
    {
        try
        {
            string path = ResolvePath();
            if (string.IsNullOrEmpty(path)) return Task.CompletedTask;

            return Task.Run(() =>
            {
                try
                {
                    using var player = new SoundPlayer(path);
                    player.PlaySync();
                }
                catch { /* 播放失败不阻断启动 */ }
            });
        }
        catch { /* 路径/线程异常不阻断启动 */ }
        return Task.CompletedTask;
    }
}
