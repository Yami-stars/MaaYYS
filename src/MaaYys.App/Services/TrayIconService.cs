using System.IO;
using System.Windows;
using System.Windows.Media;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace MaaYys.App.Services;

/// <summary>
/// 托盘图标（P6.4 第二批）：关闭到托盘 / 静默启动只留托盘的落地点。
/// <para>
/// 用 WinForms 的 <c>NotifyIcon</c> 承载（WPF 没有原生托盘，自己写 Shell_NotifyIcon
/// 还要处理资源管理器重启后重新注册、气泡通知、DPI 等一堆细节）。菜单是 WinForms 的
/// <c>ContextMenuStrip</c>，但配色从 WPF 主题资源里取并自绘 —— 默认的灰色菜单在暗色界面上
/// 会像贴上去的补丁。
/// </para>
/// <para>
/// 只暴露「用户点了什么」三个事件，不直接操作窗口：窗口该显示还是隐藏由 <see cref="Views.MainWindow"/>
/// 决定，托盘不认识窗口类型，便于以后复用。
/// </para>
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notify;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _statusItem;
    private bool _balloonShown;
    private bool _disposed;

    public TrayIconService()
    {
        _statusItem = new WinForms.ToolStripMenuItem("MaaYys") { Enabled = false };

        var showItem = new WinForms.ToolStripMenuItem("显示主界面");
        showItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        var logsItem = new WinForms.ToolStripMenuItem("打开日志目录");
        logsItem.Click += (_, _) => OpenLogsAction?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem("退出 MaaYys");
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

        _notify = new WinForms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "MaaYys",
            ContextMenuStrip = _menu,
            Visible = true,
        };

        // 左键单击 = 唤回主界面（Windows 的通行习惯；双击会额外再触发一次，无副作用）
        _notify.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ShowRequested?.Invoke(this, EventArgs.Empty);
            }
        };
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
        try
        {
            _notify.ShowBalloonTip(4000, title, message, WinForms.ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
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
        _notify.Visible = false;
        _notify.Dispose();
        _menu.Dispose();
    }

    private void RefreshText()
    {
        string status = StatusProvider?.Invoke() ?? string.Empty;
        _statusItem.Text = string.IsNullOrWhiteSpace(status) ? "MaaYys" : $"MaaYys · {status}";

        // NotifyIcon.Text 上限 63 字符，超了会抛异常
        string balloon = _statusItem.Text;
        _notify.Text = balloon.Length <= 63 ? balloon : balloon[..60] + "…";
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
    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            Uri uri = new("pack://application:,,,/Assets/MaaYys.ico");
            using Stream? stream = Application.GetResourceStream(uri)?.Stream;
            if (stream is not null)
            {
                return new Drawing.Icon(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UriFormatException)
        {
            // 资源缺失也要有图标，否则托盘完全不可见（等于用户没法唤回窗口）
        }

        return Drawing.SystemIcons.Application;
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
