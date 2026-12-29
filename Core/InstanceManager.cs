using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Player.Core;

/// <summary>
/// 单实例激活通道：互斥锁保证只运行一个实例；第二个实例不直接退出，
/// 而是通过命名事件通知首实例把主窗口调出；若带有命令行参数（资源管理器右键菜单），
/// 再通过命名管道把参数转发给首实例执行（播放/加本地/加歌单）。
/// 事件为 AutoReset：每次 Set 唤醒一次等待循环。
/// </summary>
public static class InstanceManager
{
    /// <summary>激活信号事件名（与互斥锁同名体系，独立命名避免冲突）。</summary>
    private const string ActivateEventName = "RiceFlyme_Player_ActivateEvent";

    /// <summary>命令行参数转发命名管道名。</summary>
    private const string CommandPipeName = "RiceFlyme_Player_CommandPipe";

    /// <summary>管道载荷前缀：后接 Base64(UTF8，参数以 \n 分隔)，避免分隔符/编码问题。</summary>
    private const string PayloadPrefix = "RFC1 ";

    private static EventWaitHandle? _signal;
    private static CancellationTokenSource? _pipeCts;

    /// <summary>首实例主窗口订阅 CommandReceived 之前早到的命令（仅缓存最新一条，订阅后取走）。</summary>
    private static string[]? _pendingCommand;

    /// <summary>首实例收到激活信号后触发（在后台等待线程上抛出，订阅方需自行切回 UI 线程）。</summary>
    public static event Action? ActivationRequested;

    /// <summary>首实例收到第二实例转发的命令行参数（后台线程触发，订阅方需切回 UI 线程）。</summary>
    public static event Action<string[]>? CommandReceived;

    /// <summary>首实例创建信号事件并启动后台等待循环（在取得互斥锁之后调用一次）。</summary>
    public static void CreateSignal()
    {
        try
        {
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _ = Task.Run(WaitLoop);
        }
        catch { /* 事件通道不可用时退化为普通单实例：第二实例直接退出 */ }

        StartPipeServer();
    }

    private static void WaitLoop()
    {
        var handle = _signal;
        if (handle is null) return;
        while (true)
        {
            try
            {
                if (!handle.WaitOne()) break;
                ActivationRequested?.Invoke();
            }
            catch { break; }
        }
    }

    /// <summary>第二实例调用：打开已存在的信号事件并置位，通知首实例唤起主窗口。</summary>
    public static void SignalExisting()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch { /* 通知失败不影响第二实例退出 */ }
    }

    /// <summary>取走主窗口订阅前缓存的命令行（仅一次，取后清空）。</summary>
    public static string[]? TakePendingCommand() =>
        Interlocked.Exchange(ref _pendingCommand, null);

    /// <summary>
    /// 第二实例把命令行参数经命名管道发给首实例。首实例尚未就绪时重试约 3 秒；
    /// 全部失败返回 false（调用方仍会 SignalExisting 唤醒窗口，命令丢弃）。
    /// </summary>
    public static bool SendCommand(string[] args)
    {
        if (args is null || args.Length == 0) return false;
        string payload;
        try
        {
            payload = PayloadPrefix + Convert.ToBase64String(
                Encoding.UTF8.GetBytes(string.Join('\n', args)));
        }
        catch { return false; }

        for (int attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", CommandPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                client.Connect(300);
                var bytes = Encoding.UTF8.GetBytes(payload + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                // 读取首实例应答，避免对端尚未读完即关闭导致 Broken pipe
                try
                {
                    using var reader = new StreamReader(client, Encoding.UTF8, false, 4096, leaveOpen: true);
                    _ = reader.ReadLine();
                }
                catch { /* 应答读取失败不影响命令已发送 */ }
                return true;
            }
            catch (TimeoutException) { Thread.Sleep(200); }
            catch (IOException) { Thread.Sleep(200); }
            catch { return false; }
        }
        return false;
    }

    /// <summary>首实例管道服务端：循环接收一行载荷，解码后抛出 CommandReceived。</summary>
    private static void StartPipeServer()
    {
        _pipeCts?.Cancel();
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        CommandPipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    using (server)
                    {
                        using var reader = new StreamReader(server, Encoding.UTF8, false, 4096, leaveOpen: true);
                        string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(line) && line.StartsWith(PayloadPrefix, StringComparison.Ordinal))
                        {
                            try
                            {
                                var raw = Encoding.UTF8.GetString(
                                    Convert.FromBase64String(line[PayloadPrefix.Length..].Trim()));
                                var parts = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length > 0)
                                {
                                    var handler = CommandReceived;
                                    if (handler is null) _pendingCommand = parts;
                                    else handler(parts);
                                }
                            }
                            catch { /* 载荷损坏忽略 */ }
                        }

                        try
                        {
                            var resp = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                            await server.WriteAsync(resp, token).ConfigureAwait(false);
                        }
                        catch { }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    try { server?.Dispose(); } catch { }
                }
            }
        }, token);
    }
}
