using MaaYYS.Engine.Devices;

namespace MaaYYS.P1Probe;

/// <summary>
/// 客户端更新对话框诊断：检测弹窗 + 找「确定」按钮；--click 时才真点（会触发游戏重启）。
/// <para>
/// 用法：
///   MaaYYS.P1Probe.exe clientupdate          # 只检测
///   MaaYYS.P1Probe.exe clientupdate --click  # 点确定（游戏会重启）
/// </para>
/// </summary>
public static class ProbeClientUpdate
{
    public static int Run(string[] args)
    {
        bool found = ClientUpdateDialog.TryFind(out IntPtr dialog, out string title);
        Console.WriteLine($"更新弹窗: {(found ? "已找到" : "未找到")}");
        if (!found)
        {
            return 0;
        }

        Console.WriteLine($"  hwnd={dialog} title={title}");

        bool buttonFound = ClientUpdateDialog.TryFindConfirmButton(dialog, out IntPtr button);
        Console.WriteLine($"  确定按钮: {(buttonFound ? $"hwnd={button}" : "未找到")}");
        if (!buttonFound)
        {
            return 1;
        }

        if (!args.Contains("--click", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("  未加 --click，未点击");
            return 0;
        }

        bool ok = ClientUpdateDialog.ClickConfirm(dialog);
        Console.WriteLine($"  BM_CLICK 已投递: {ok}");
        return ok ? 0 : 1;
    }
}
