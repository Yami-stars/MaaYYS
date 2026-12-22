using System.Runtime.InteropServices;
using System.Text;

namespace MaaYYS.Engine.Native;

/// <summary>
/// 框架原生日志落盘（<c>debug/framework/maafw.log</c>）。
/// <para>
/// 为什么需要：本程序自己的日志只记「任务级」状态，节点级卡在哪一步只有框架日志知道
/// （例如"识别始终不命中"和"点击发不进去"在界面上长得一模一样）。
/// 出问题让用户翻界面日志是没法定位的，所以默认就把框架日志留在程序目录。
/// </para>
/// <para>
/// 默认记 Info（含节点识别/动作结果，体积可控）；排查时设环境变量
/// <c>MAAYYS_FW_DEBUG=1</c> 打开 Trace（含每次识别尝试的分数与 ROI）。
/// </para>
/// </summary>
internal static class FrameworkLog
{
    private const int OptionLogDir = 1;
    private const int OptionStdoutLevel = 4;
    private const int OptionDebugMode = 6;
    private const int OptionSaveOnError = 7;

    private static readonly object Gate = new();
    private static bool _configured;

    [DllImport("MaaFramework", CallingConvention = CallingConvention.Cdecl)]
    private static extern byte MaaGlobalSetOption(int key, IntPtr value, ulong valueSize);

    /// <summary>进程内只配置一次（框架的全局选项本身就是进程级的）。</summary>
    public static void EnsureConfigured()
    {
        lock (Gate)
        {
            if (_configured)
            {
                return;
            }

            _configured = true;
            bool verbose = Environment.GetEnvironmentVariable("MAAYYS_FW_DEBUG") == "1";
            try
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "debug", "framework");
                Directory.CreateDirectory(dir);
                SetString(OptionLogDir, dir);
                SetBool(OptionDebugMode, verbose);
                SetBool(OptionSaveOnError, true);
                SetInt(OptionStdoutLevel, verbose ? 7 : 3);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException)
            {
                // 日志配置失败不能阻塞连接
            }
        }
    }

    private static void SetInt(int key, int value)
    {
        IntPtr buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, value);
            MaaGlobalSetOption(key, buffer, sizeof(int));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetBool(int key, bool value)
    {
        IntPtr buffer = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(buffer, value ? (byte)1 : (byte)0);
            MaaGlobalSetOption(key, buffer, 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetString(int key, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            MaaGlobalSetOption(key, buffer, (ulong)bytes.Length);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
