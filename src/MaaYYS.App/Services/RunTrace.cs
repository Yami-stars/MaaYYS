using System.IO;

namespace MaaYYS.App.Services;

/// <summary>
/// 队列运行的落盘轨迹（<c>debug/run.log</c>）。
/// <para>
/// 界面日志只在内存里，进程一关就没了；无人值守（启动后自动运行、更新后自动跑）出问题时
/// 只能靠这份文件回看「哪一项开始、哪一项完成/失败、耗时多久」。
/// 只写一行一条，不做滚动清理 —— 排查完手动删即可。
/// </para>
/// </summary>
internal static class RunTrace
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "debug");
            Directory.CreateDirectory(dir);
            lock (Gate)
            {
                File.AppendAllText(
                    Path.Combine(dir, "run.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 诊断日志失败不能影响执行
        }
    }
}
