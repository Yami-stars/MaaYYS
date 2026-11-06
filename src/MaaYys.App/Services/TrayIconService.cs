using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Services;

/// <summary>
/// 托盘图标（P6.4 第二批 / P6.40 重写）。
/// <para>
/// <b>为什么不用 WinForms 的 <c>NotifyIcon</c></b>：它按 (hWnd, uID) 认图标，进程被强杀、
/// 被更新程序替换、或崩溃时来不及 Dispose，Windows 会把那条记录当成「还活着」留着 ——
/// 用户看到的就是任务栏里堆了两三个一模一样的图标（我们实测复现：杀掉进程后图标仍在）。
/// </para>
/// <para>
/// 改成直接调 <c>Shell_NotifyIcon</c> 并用<b>固定 GUID</b> 注册（<c>NIF_GUID</c>）：
/// 系统按 GUID 唯一识别这一枚图标，同一程序再注册一次是「替换」而不是「新增」。
/// 进程意外死掉留下的残影，下次启动用同一个 GUID 注册时会被接管，不会再叠一个。
/// </para>
/// <para>
/// 只暴露「用户点了什么」三个事件，不直接操作窗口：窗口该显示还是隐藏由 <see cref="Views.MainWindow"/>
/// 决定，托盘不认识窗口类型，便于以后复用。菜单仍用 WinForms 的 <c>ContextMenuStrip</c> 自绘
/// （默认灰色菜单在暗色界面上像贴上去的补丁），只是由我们自己弹在鼠标位置。
/// </para>
/// </summary>
public sealed class TrayIconService : IDisposable
{
    /// <summary>
    /// 这枚图标在系统托盘里的「身份」。必须固定不变 —— 换一个 GUID 就等于换了一个新图标，
    /// 旧的残影又会被留下来。
    /// </summary>
    private static readonly Guid TrayGuid = new("6F1C4A52-9A3B-4E71-9C2D-6B8E4F1D7A35");

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIF_GUID = 0x00000020;

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_NULL = 0x0000;

    /// <summary>托盘回调用的自定义消息号（WM_APP 段，不会和系统消息撞）。</summary>
    private const int WM_TRAY_CALLBACK = 0x0400 + 1024;

    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _statusItem;
    private readonly HwndSource _source;
    private readonly int _taskbarCreatedMessage;
    private Drawing.Icon? _icon;
    private bool _balloonShown;
    private bool _disposed;
    private bool _visible;

    public TrayIconService()
    {
        _statusItem = new WinForms.ToolStripMenuItem("MaaYys") { Enabled = false };

        var showItem = new WinForms.ToolStripMenuItem(Strings.T("Code.TrayIconService.001", "显示主界面"));
        showItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        var logsItem = new WinForms.ToolStripMenuItem(Strings.T("Code.TrayIconService.002", "打开日志目录"));
        logsItem.Click += (_, _) => OpenLogsAction?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem(Strings.T("Code.TrayIconService.003", "退出 MaaYys"));
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Font = new Drawing.Font("Microsoft YaHei UI", 9F, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Point),
        };
        _menu.Items.AddRange([
            _statusItem,
            new WinForms.ToolStripSeparator(),
            showItem,
            logsItem,
            new WinForms.ToolStripSeparator(),
            exitItem,
        ]);

        // 每次展开都重新取一次状态与主题：避免为了「文案新鲜」到处手动刷新，
        // 也避免用户在设置里换了主题后，托盘菜单还是旧配色。
        _menu.Opening += (_, _) =>
        {
            RefreshText();
            ApplyTheme();
        };

        // 消息窗口：0 尺寸、不在任务栏、不参与布局，只用来收托盘的鼠标回调
        var parameters = new HwndSourceParameters("MaaYysTrayIconWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        // 资源管理器重启后托盘会被清空，系统广播 TaskbarCreated 让所有程序自己补回来
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        _icon = LoadAppIcon();
        AddIcon();
    }

    /// <summary>用户要看到主界面（左键单击托盘图标 / 菜单「显示主界面」）。</summary>
    public event EventHandler? ShowRequested;

    /// <summary>用户要退出程序（菜单「退出 MaaYys」）。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>菜单展开时取一次状态摘要（由持有方注入，通常指向 <c>MainViewModel.StatusText</c>）。</summary>
    public Func<string>? StatusProvider { get; set; }

    /// <summary>「打开日志目录」的动作（为空时该菜单项不显示）。</summary>
    public Action? OpenLogsAction { get; set; }

    /// <summary>
    /// 弹一次气泡提示。<paramref name="once"/> 为 true 时整个进程生命周期只弹一次
    /// （「已收进托盘」这种提示反复出现会很烦）。
    /// </summary>
    public void ShowBalloon(string title, string message, bool once = true)
    {
        if (_disposed || (once && _balloonShown))
        {
            return;
        }

        _balloonShown = true;

        var data = CreateData();
        data.uFlags = NIF_INFO | NIF_GUID;
        data.szInfo = Truncate(message, 255);
        data.szInfoTitle = Truncate(title, 63);
        data.dwInfoFlags = 0x1; // NIIF_INFO

        try
        {
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // 气泡通知在部分系统上会被策略禁用，弹不出来不影响托盘本身
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_visible)
        {
            var data = CreateData();
            data.uFlags = NIF_GUID;
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _visible = false;
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();
        _menu.Dispose();
        _icon?.Dispose();
        _icon = null;
    }

    /// <summary>注册托盘图标（NIM_ADD）。Explorer 重启后也要重来一遍。</summary>
    private void AddIcon()
    {
        if (_disposed)
        {
            return;
        }

        var data = CreateData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_GUID;
        data.szTip = Truncate(CurrentTip(), 127);

        // 先删再加：同 GUID 重复 ADD 在多数系统上是替换，但先删一次能覆盖
        // 「上一版程序用 (hWnd,uID) 注册过、残留了一条同名记录」这种历史包袱。
        var delete = CreateData();
        delete.uFlags = NIF_GUID;
        Shell_NotifyIcon(NIM_DELETE, ref delete);

        _visible = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATA CreateData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _source.Handle,
        uID = 0,
        uCallbackMessage = WM_TRAY_CALLBACK,
        hIcon = _icon?.Handle ?? IntPtr.Zero,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
        guidItem = TrayGuid,
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAY_CALLBACK)
        {
            // lParam 的低 16 位是鼠标消息（Win11 上托盘仍走这套老协议）
            switch ((int)lParam & 0xFFFF)
            {
                case WM_LBUTTONUP:
                    ShowRequested?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;

                case WM_RBUTTONUP:
                    RefreshText();
                    ApplyTheme();
                    _menu.Show(WinForms.Cursor.Position);
                    // 菜单关掉后要「吃掉」那条空消息，否则菜单第一次点击会失效（经典 Win32 坑）
                    PostMessage(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
                    handled = true;
                    break;
            }
        }
        else if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            // 资源管理器重启：托盘记录全被清空，重新注册一次
            AddIcon();
        }

        return IntPtr.Zero;
    }

    private string CurrentTip()
    {
        string status = StatusProvider?.Invoke() ?? string.Empty;
        return string.IsNullOrWhiteSpace(status) ? "MaaYys" : $"MaaYys · {status}";
    }

    private void RefreshText()
    {
        _statusItem.Text = CurrentTip();
    }

    private void ApplyTheme()
    {
        Drawing.Color panel = MediaColor("PanelBackgroundBrush", Drawing.Color.FromArgb(37, 37, 43));
        Drawing.Color foreground = MediaColor("ForegroundPrimaryBrush", Drawing.Color.FromArgb(236, 236, 236));
        Drawing.Color secondary = MediaColor("ForegroundSecondaryBrush", Drawing.Color.FromArgb(156, 156, 172));
        Drawing.Color hover = MediaColor("NavHoverBrush", Drawing.Color.FromArgb(46, 46, 54));
        Drawing.Color border = MediaColor("BorderBrush", Drawing.Color.FromArgb(58, 58, 68));

        _menu.BackColor = panel;
        _menu.ForeColor = foreground;
        _menu.Renderer = new FlatMenuRenderer(panel, foreground, secondary, hover, border);
        foreach (WinForms.ToolStripItem item in _menu.Items)
        {
            item.ForeColor = item.Enabled ? foreground : secondary;
        }
    }

    /// <summary>NOTIFYICONDATA 的字符串字段是定长缓冲，超长会截断（不是抛异常，是直接不显示）。</summary>
    private static string Truncate(string text, int max)
        => string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..max];

    /// <summary>把 WPF 主题画刷的颜色转成 GDI+ 颜色（WinForms 菜单只吃后者）。</summary>
    private static Drawing.Color MediaColor(string key, Drawing.Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is SolidColorBrush brush)
        {
            return Drawing.Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B);
        }

        return fallback;
    }

    /// <summary>从嵌入资源读图标（多尺寸，高分屏取对应档；比 ExtractAssociatedIcon 只有 32×32 清晰）。</summary>
    private static Drawing.Icon? LoadAppIcon()
    {
        try
        {
            Uri uri = new("pack://application:,,,/Assets/MaaYys.ico");
            using Stream? stream = Application.GetResourceStream(uri)?.Stream;
            if (stream is not null)
            {
                // 托盘只要小图标尺寸，按系统 DPI 取最合适的那一档
                return new Drawing.Icon(new Drawing.Icon(stream), WinForms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UriFormatException)
        {
            // 资源缺失也要有图标，否则托盘完全不可见（等于用户没法唤回窗口）
        }

        return Drawing.SystemIcons.Application;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string lpString);

    /// <summary>
    /// Windows Vista 之后的 NOTIFYICONDATAW 布局（Unicode）。
    /// 字段顺序和定长缓冲长度都不能改：cbSize 报错的话 Shell_NotifyIcon 会直接失败、图标根本不出现。
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    /// <summary>自绘菜单：无渐变、无图标槽、跟随主题的纯色块。</summary>
    private sealed class FlatMenuRenderer : WinForms.ToolStripRenderer
    {
        private readonly Drawing.Color _background;
        private readonly Drawing.Color _foreground;
        private readonly Drawing.Color _secondary;
        private readonly Drawing.Color _hover;
        private readonly Drawing.Color _border;

        public FlatMenuRenderer(
            Drawing.Color background,
            Drawing.Color foreground,
            Drawing.Color secondary,
            Drawing.Color hover,
            Drawing.Color border)
        {
            _background = background;
            _foreground = foreground;
            _secondary = secondary;
            _hover = hover;
            _border = border;
        }

        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using var brush = new Drawing.SolidBrush(_background);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Drawing.Pen(_border);
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                return;
            }

            using var brush = new Drawing.SolidBrush(_hover);
            e.Graphics.FillRectangle(brush, new Drawing.Rectangle(0, 0, e.Item.Width, e.Item.Height));
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? _foreground : _secondary;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Drawing.Pen(_border);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }
}
