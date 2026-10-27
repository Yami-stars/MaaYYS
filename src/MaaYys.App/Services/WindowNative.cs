using System.Runtime.InteropServices;
using MaaYys.Engine.Ui;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace MaaYys.App.Services;

/// <summary>
/// 窗口几何的 Win32 侧（P6.4 第二批）：取/还原窗口位置，以及枚举显示器工作区。
/// <para>
/// 全部用**物理像素**：<c>GetWindowPlacement</c> / <c>SetWindowPos</c> / 显示器工作区
/// 本来就都在这个坐标系里。WPF 的 <c>Left/Top/Width/Height</c> 是设备无关像素，
/// 在 125%/150% 缩放下混用会差出一个身位，所以这里一个 WPF 坐标都不碰。
/// </para>
/// </summary>
public static class WindowNative
{
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    /// <summary>SW_SHOWMAXIMIZED：<c>WINDOWPLACEMENT.showCmd</c> 里的最大化取值。</summary>
    private const uint ShowMaximized = 3;

    /// <summary>
    /// 取窗口的「还原矩形」与最大化状态。
    /// <para>
    /// 用 <c>GetWindowPlacement</c> 而不是 <c>GetWindowRect</c>：最大化时后者返回的是
    /// 铺满屏幕后的外框，存下来下次还原就会变成全屏尺寸。
    /// </para>
    /// </summary>
    public static bool TryGetPlacement(
        IntPtr hwnd,
        out double left,
        out double top,
        out double width,
        out double height,
        out bool maximized)
    {
        left = top = width = height = 0;
        maximized = false;

        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var placement = new WindowPlacementData { Length = Marshal.SizeOf<WindowPlacementData>() };
        if (!GetWindowPlacement(hwnd, ref placement))
        {
            return false;
        }

        Rect rect = placement.NormalPosition;
        left = rect.Left;
        top = rect.Top;
        width = rect.Right - rect.Left;
        height = rect.Bottom - rect.Top;
        maximized = placement.ShowCmd == ShowMaximized;
        return width > 0 && height > 0;
    }

    /// <summary>按物理像素摆放窗口（不激活、不改 Z 序）。</summary>
    public static void SetPlacement(IntPtr hwnd, WindowArea area)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            (int)Math.Round(area.Left),
            (int)Math.Round(area.Top),
            (int)Math.Round(area.Width),
            (int)Math.Round(area.Height),
            SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
    }

    /// <summary>全部显示器的工作区（物理像素，**主屏在第一位**）。</summary>
    public static IReadOnlyList<ScreenArea> WorkAreas()
    {
        var areas = new List<ScreenArea>();
        try
        {
            WinForms.Screen? primary = WinForms.Screen.PrimaryScreen;
            if (primary is not null)
            {
                areas.Add(ToArea(primary));
            }

            foreach (WinForms.Screen screen in WinForms.Screen.AllScreens)
            {
                if (primary is null || !string.Equals(screen.DeviceName, primary.DeviceName, StringComparison.Ordinal))
                {
                    areas.Add(ToArea(screen));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 取不到显示器信息（远程会话刚断开等）：返回空表，摆放逻辑会保持原值不瞎猜
        }

        return areas;
    }

    private static ScreenArea ToArea(WinForms.Screen screen)
    {
        Drawing.Rectangle r = screen.WorkingArea;
        return new ScreenArea(r.X, r.Y, r.Width, r.Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacementData
    {
        public int Length;
        public uint Flags;
        public uint ShowCmd;
        public Point MinPosition;
        public Point MaxPosition;
        public Rect NormalPosition;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacementData placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);
}
