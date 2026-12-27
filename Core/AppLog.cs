using System.Text;

namespace Player.Core;

/// <summary>
/// 轻量文件日志：追加写入 config\player.log，线程安全、单文件大小受控。
/// 用于记录本地标签读取失败、扫描异常等原本被静默吞掉的诊断信息，
/// 不依赖任何第三方库，写日志本身的异常不再向外抛出（避免影响主流程）。
/// </summary>
public static class AppLog
{
    private static readonly object _gate = new();
    private const long MaxBytes = 2 * 1024 * 1024; // 2MB 上限，超出后滚动一次

    /// <summary>记录警告（含可选异常）。</summary>
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);

    /// <summary>记录错误（含可选异常）。</summary>
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    /// <summary>记录普通信息。</summary>
    public static void Info(string message) => Write("INFO", message, null);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Paths.ConfigDir);
                string file = Paths.LogFile;

                // 超上限：把旧日志改名为 .1（覆盖），新日志从头开始
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                {
                    string bak = Path.ChangeExtension(file, ".1.log");
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(file, bak);
                }

                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.Append(" [").Append(level).Append("] ");
                sb.Append(message);
                if (ex is not null)
                {
                    sb.Append(" | ").Append(ex.GetType().Name);
                    sb.Append(": ").Append(ex.Message);
                }
                File.AppendAllText(file, sb.ToString() + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }
}
