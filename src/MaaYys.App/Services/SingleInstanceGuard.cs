using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MaaYys.App.Services;

/// <summary>
/// 单实例守卫：保证同一用户会话里只有一个主窗口。
///
/// 用户双击第二次时，期望的是「把已经开着的那个窗口提到前面」，而不是多出一个一模一样的窗口
/// （两个实例会各跑一套引擎、抢同一份配置，谁最后保存谁赢，参数会莫名其妙回退）。
///
/// 两个进程之间用命名管道通信，而不是靠「按进程名找窗口」：
/// 后者在托盘隐藏（窗口 Visible=false）、或者主窗刚启动还没建 HWND 时会找不到，
/// 表现就是「点了图标什么都没发生」。管道则由主实例主动监听，只要进程活着就一定收得到。
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>互斥体名字。加 <c>Local\</c> 前缀＝限制在当前登录会话内：
    /// 远程桌面另开一个会话时应该是独立的两个程序，而不是互相顶掉。</summary>
    private const string MutexName = @"Local\MaaYys.SingleInstance";

    private const string ActivateCommand = "activate";

    private static string PipeName => $"MaaYys.Activate.{Process.GetCurrentProcess().SessionId}";

    private readonly Mutex _mutex;
    private readonly bool _isPrimary;
    private CancellationTokenSource? _cancellation;
    private Task? _listener;

    private SingleInstanceGuard(Mutex mutex, bool isPrimary)
    {
        _mutex = mutex;
        _isPrimary = isPrimary;
    }

    /// <summary>本进程是不是第一个（主实例）。</summary>
    public bool IsPrimary => _isPrimary;

    /// <summary>
    /// 取一份守卫。主实例继续往下走；从实例应当调用 <see cref="SignalPrimary"/> 后退出。
    /// </summary>
    public static SingleInstanceGuard Acquire()
    {
        bool createdNew;
        var mutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);

        // createdNew 为 true 只是「这个互斥体刚被创建」，还得看有没有别的进程正持有它：
        // 极端情况下前一个实例刚退出、互斥体对象还没销毁，此时 createdNew=false 但没人持有，
        // WaitOne(0) 会立刻拿到 —— 那种情况我们应该当主实例，否则程序会「打不开」。
        if (!createdNew)
        {
            bool heldByOther;
            try
            {
                heldByOther = !mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // 上一个主实例是被强杀的，互斥体所有权已转到我们手上
                heldByOther = false;
            }

            if (!heldByOther)
            {
                return new SingleInstanceGuard(mutex, isPrimary: true);
            }
        }

        // createdNew == true：互斥体是本次建的，所有权一开始就在我们手上，当然是主实例。
        // 走到这里只剩「没有新建」且「有人在持有」两种情况 → 从实例。
        return new SingleInstanceGuard(mutex, isPrimary: createdNew);
    }

    /// <summary>
    /// 通知已在跑的主实例「把窗口提到前面」。返回 false 表示对方没接上
    /// （可能刚好在退出）—— 调用方仍然应该退出，不该再开一个窗口。
    /// </summary>
    public static bool SignalPrimary(int timeoutMs = 2000)
    {
        // 主实例的管道是「一次连接一条命令」，处理完会销毁并重建 server，中间有几毫秒空窗。
        // 正好撞上就重试两次 —— 否则用户看到的是「点了图标，什么都没发生」。
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (TrySendActivate(timeoutMs))
            {
                return true;
            }

            Thread.Sleep(120);
        }

        return false;
    }

    private static bool TrySendActivate(int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeoutMs);

            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(ActivateCommand);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 主实例开始监听「有人又点了一次图标」。回调在 UI 线程上执行。
    /// </summary>
    public void ListenForActivation(Dispatcher dispatcher, Action onActivate)
    {
        if (!_isPrimary || _listener is not null)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        CancellationToken token = _cancellation.Token;

        // 后台线程一直挂着 WaitForConnectionAsync：管道是「一次连接一条命令」，
        // 处理完立刻重建一个新的 server 等下一次，所以监听循环里每一轮都新建实例。
        _listener = Task.Run(
            async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await using var server = new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.In,
                            maxNumberOfServerInstances: 1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous);

                        await server.WaitForConnectionAsync(token);

                        using var reader = new StreamReader(server, Encoding.UTF8);
                        string? command = await reader.ReadLineAsync(token);
                        if (string.Equals(command, ActivateCommand, StringComparison.Ordinal))
                        {
                            // 不 await：这里在后台线程，只负责把回调排到 UI 线程队列上
                            _ = dispatcher.BeginInvoke(onActivate);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (IOException)
                    {
                        // 对端刚连上就断了（用户双击两次、第二个进程被别的东西杀掉了），
                        // 不是错误，继续等下一个人。
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // 管道权限问题（极少见）：退让一下再来，别把线程烧满
                        try
                        {
                            await Task.Delay(500, token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            },
            token);
    }

    /// <summary>
    /// 把窗口提到最前。窗口可能正被最小化、或者被收进托盘（<see cref="Window.Hide"/>），
    /// 两种都要先恢复成「可见」再抢前台。
    /// </summary>
    public static void ActivateWindow(Window window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();

        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (IsIconic(handle))
        {
            ShowWindow(handle, SwRestore);
        }

        // SetForegroundWindow 在前台不是自己时会静默失败（系统防抢焦点）。
        // 两招一起上：
        // 1) AttachThreadInput 把自己的输入队列挂到当前前台线程，借此取得「可以置前」的资格；
        // 2) 置顶再取消置顶 —— 用户看到的效果就是窗口弹到最前面，而不是永久 Topmost。
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint currentThread = GetCurrentThreadId();
        bool attached = foregroundThread != 0
                        && foregroundThread != currentThread
                        && AttachThreadInput(currentThread, foregroundThread, true);

        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
        SetWindowPos(handle, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;

        if (_isPrimary)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 没持有（Acquire 走了 AbandonedMutex 分支之外的路径）时释放会抛，忽略
            }
        }

        _mutex.Dispose();
    }

    private const int SwRestore = 9;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
