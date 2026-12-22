using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Devices;
using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Native;
using MaaYYS.Engine.Resources;
using MaaYYS.Engine.Session;

namespace MaaYYS.P1Probe;

/// <summary>
/// 实机任务探针：真实窗口 → ConnectAsync → LoadResourceChainAsync → 投递任务，用于验证
/// 「资源链替换后 agent 会话重建」是否生效（Custom 动作不再解析为 null）。
/// <para>
/// 用法：<c>livetask [--root 资源目录] [--set 资源集] [--task 任务名] [--seconds 超时秒]</c>
/// 框架原生日志写到 <c>输出目录/live-logs/maafw.log</c>（MaaGlobalSetOption：LogDir + DebugMode + StdoutLevel=All）。
/// </para>
/// </summary>
internal static class ProbeLiveTask
{
    private const int OptionLogDir = 1;
    private const int OptionStdoutLevel = 4;
    private const int OptionDebugMode = 6;
    private const int OptionSaveOnError = 7;

    [DllImport("MaaFramework", CallingConvention = CallingConvention.Cdecl)]
    private static extern byte MaaGlobalSetOption(int key, IntPtr value, ulong valueSize);

    public static async Task<int> RunAsync(string[] args)
    {
        string root = ReadOption(args, "--root") ?? @"<repo>\resource";
        string taskName = ReadOption(args, "--task") ?? "打开游戏";
        int seconds = int.TryParse(ReadOption(args, "--seconds"), out int parsed) ? parsed : 120;

        string interfacePath = Path.Combine(root, "interface.json");
        if (!File.Exists(interfacePath))
        {
            Console.Error.WriteLine($"[失败] interface.json 不存在：{interfacePath}");
            return 1;
        }

        // 框架原生日志：节点级 Trace 只有 StdoutLevel=All 时才会输出
        string logDir = Path.Combine(AppContext.BaseDirectory, "live-logs");
        Directory.CreateDirectory(logDir);
        SetString(OptionLogDir, logDir);
        SetBool(OptionDebugMode, true);
        SetBool(OptionSaveOnError, true);
        SetInt(OptionStdoutLevel, 7);
        Console.WriteLine($"[log] 框架日志目录：{logDir}");

        List<string> errors = [];
        InterfaceConfig config = InterfaceConfig.Load(interfacePath, errors);
        Console.WriteLine($"[清单] {config.DisplayName} v{config.Version} | 资源集 {config.Resources.Count} | 任务 {config.MergedTasks.Count}");
        foreach (string error in errors)
        {
            Console.WriteLine($"  ⚠ {error}");
        }

        Win32ControllerConfig? win32 = config.Controllers.FirstOrDefault(c => c.Type == "Win32")?.Win32;
        if (win32 is null)
        {
            Console.Error.WriteLine("[失败] interface.json 未配置 Win32 控制器");
            return 1;
        }

        IReadOnlyList<DeviceDescriptor> windows = DeviceScanner.ScanWin32(win32.WindowRegex, win32.ClassRegex);
        if (windows.Count == 0)
        {
            Console.Error.WriteLine($"[失败] 未命中窗口（title={win32.WindowRegex} class={win32.ClassRegex}），请先启动游戏");
            return 1;
        }

        DeviceDescriptor target = windows[0];
        Console.WriteLine($"[窗口] {target.DisplayName} | {target.Detail}");
        Console.WriteLine();

        using MaaYYSEngine engine = MaaYYSEngine.CreateWin32(target.WindowHandle, new Win32EngineOptions
        {
            // 登录框是 WebView 子窗口，SendMessage 穿不进去；--seize 用真实鼠标
            // --post 走 PostMessage：阴阳师的卡片/列表点击实测只认 PostMessage，
            // SendMessage 会「消息发了但游戏没反应」（2026-12-01 选人页实测）。
            MouseMethod = args.Contains("--seize")
                ? MaaWin32InputMethod.Seize
                : args.Contains("--post") ? MaaWin32InputMethod.PostMessage : MaaWin32InputMethod.SendMessage,
            KeyboardMethod = args.Contains("--seize")
                ? MaaWin32InputMethod.Seize
                : args.Contains("--post") ? MaaWin32InputMethod.PostMessage : MaaWin32InputMethod.SendMessage,
        });

        // --log：把 agent 子进程的 stdout（Go 侧 logf 输出，如「检测到系列委派【鸟之羽】」）
        // 与节点级事件都打到控制台，排查选人逻辑时必备。
        if (args.Contains("--log"))
        {
            engine.Log = new EngineLogPipeline(new ConsoleLogSink(), new LogOptions { NodeEvents = true });
            Console.WriteLine("[log] 控制台日志已开启（含 agent 输出与节点事件）");
        }

        EngineConnectResult connect = await engine.ConnectAsync();
        Console.WriteLine($"[connect] success={connect.Success} status={connect.Status} uuid={connect.Uuid ?? "-"}");
        if (!connect.Success)
        {
            Console.Error.WriteLine($"[失败] 连接失败：{connect.Error}");
            return 2;
        }

        // 关键步骤：资源链整体替换 —— 旧 agent 会话必须在这里被重建
        string setName = ReadOption(args, "--set") ?? config.Resources.First().Name;
        ResourceChain chain = ResourceChainResolver.Resolve(config, setName);
        ResourceLoadResult load = await engine.LoadResourceChainAsync(chain.BundlePaths);
        Console.WriteLine($"[resource] {setName} success={load.Success} packs={load.LoadedBundles.Count}");
        if (!load.Success)
        {
            Console.Error.WriteLine($"[失败] 资源加载失败：{load.Error}");
            return 3;
        }

        TaskConfig? task = config.MergedTasks.FirstOrDefault(t => t.Name == taskName);
        if (task is null)
        {
            Console.Error.WriteLine($"[失败] 找不到任务「{taskName}」");
            return 4;
        }

        // 账号/区服注入：与 QueueRunService 走同一条 ExecutionPlan 编译路径
        string? account = ReadOption(args, "--account");
        string? server = ReadOption(args, "--server");
        Dictionary<string, System.Text.Json.Nodes.JsonObject>? extra = null;
        System.Text.Json.Nodes.JsonObject? login = LoginOverrideBuilder.Build(account, server);
        if (login is not null)
        {
            extra = new Dictionary<string, System.Text.Json.Nodes.JsonObject>(StringComparer.Ordinal)
            {
                [task.Name] = login,
            };
            Console.WriteLine($"[login] account={(account ?? "-")} server={(server ?? "-")}");
        }

        string overrideJson = ExecutionPlan
            .BuildItem(config, new TaskSelection { Name = task.Name }, null, extra)
            .PipelineOverride ?? "{}";
        Console.WriteLine($"[override] {overrideJson}");

        // --entry：绕过任务入口，直接从指定 pipeline 节点起跑（分段验证登录子链用）
        string entry = ReadOption(args, "--entry") ?? task.Entry;

        Console.WriteLine();
        Console.WriteLine($"[run] 投递「{taskName}」→ entry「{entry}」，超时 {seconds}s");
        var watch = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        TaskRun run = await engine.RunTaskAsync(entry, overrideJson, cts.Token);
        watch.Stop();

        Console.WriteLine();
        Console.WriteLine($"[result] state={run.State} elapsed={watch.Elapsed.TotalSeconds:F1}s failure={run.FailureMessage ?? "-"}");

        if (File.Exists(Path.Combine(logDir, "maafw.log")))
        {
            await SummarizeLogAsync(Path.Combine(logDir, "maafw.log"));
        }

        return run.State == TaskState.Succeeded ? 0 : 5;
    }

    /// <summary>统计 agent 动作调用结果：session.action=true/false 与 Action is null 的次数。</summary>
    private static async Task SummarizeLogAsync(string path)
    {
        Console.WriteLine($"[log] {path}");
        int actionTrue = 0;
        int actionFalse = 0;
        int actionNull = 0;
        int nodeFailed = 0;

        // 框架进程仍持有日志句柄，必须以 FileShare.ReadWrite 打开
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Contains("session.action=true", StringComparison.Ordinal))
            {
                actionTrue++;
            }
            else if (line.Contains("session.action=false", StringComparison.Ordinal))
            {
                actionFalse++;
            }

            if (line.Contains("Action is null", StringComparison.Ordinal))
            {
                actionNull++;
            }

            if (line.Contains("Node.Action.Failed", StringComparison.Ordinal))
            {
                nodeFailed++;
            }
        }

        Console.WriteLine($"[log] session.action=true {actionTrue} | =false {actionFalse} | Action is null {actionNull} | Node.Action.Failed {nodeFailed}");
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

    /// <summary>控制台日志落点：把引擎日志（含 agent 子进程输出）原样打到 stdout。</summary>
    private sealed class ConsoleLogSink : ILogSink
    {
        public void Write(LogEntry entry)
        {
            string details = string.IsNullOrEmpty(entry.Details) ? string.Empty : " | " + entry.Details;
            Console.WriteLine(
                $"[{entry.Time:HH:mm:ss.fff}][{LogLevels.Abbreviation(entry.Level)}][{entry.Source}] {entry.Message}{details}");
        }
    }

    private static string? ReadOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length)
            {
                return args[i + 1];
            }

            if (args[i].StartsWith(name + "=", StringComparison.Ordinal))
            {
                return args[i][(name.Length + 1)..];
            }
        }

        return null;
    }
}
