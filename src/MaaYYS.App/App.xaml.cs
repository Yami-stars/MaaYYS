using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.App.Themes;
using MaaYYS.App.ViewModels;
using MaaYYS.App.Views;
using MaaYYS.Engine.Cleanup;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Update;

namespace MaaYYS.App;

public partial class App : Application
{
    /// <summary>
    /// 是否为「截图验收」进程（<c>--screenshot</c>）。
    /// 截图模式要跳过窗口位置还原与保存：脚本每次用 <c>--size</c> 指定尺寸，
    /// 让记忆位置插一脚会得到忽大忽小的图，还会把临时尺寸写进用户配置。
    /// </summary>
    public static bool ScreenshotMode { get; private set; }

    /// <summary>
    /// 命令行是否用 <c>--size</c> 指定了窗口尺寸（调试用）。
    /// 指定了就以它为准：位置/尺寸的记忆不许再盖回来，否则调尺寸永远调不动。
    /// </summary>
    public static bool HasForcedSize { get; private set; }

    /// <summary>
    /// 是否静默启动（<c>--silent</c>，开机自启）：窗口不显示，因此引导也不能自动弹。
    /// </summary>
    public static bool SilentStart { get; private set; }

    /// <summary>单实例守卫（P6.20）。从实例在这里为空 —— 它连窗口都没建就退出了。</summary>
    private SingleInstanceGuard? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 必须先于任何窗口构造 —— MainWindow 构造期就会读它决定要不要接托盘
        ScreenshotMode = e.Args.Contains("--screenshot");

        // 单实例（P6.20）：程序已经开着时不再开第二个 —— 把那个窗口提到最前就行。
        // 两个实例会各跑一套引擎、抢同一份配置，谁最后保存谁赢，参数会莫名其妙回退。
        // 截图 / 诊断进程不受约束：验收脚本要连着起多个进程，而且它们本来就不常驻。
        if (!ScreenshotMode)
        {
            _singleInstance = SingleInstanceGuard.Acquire();
            if (!_singleInstance.IsPrimary)
            {
                // 通知主实例「有人又点了一次图标」。对方刚好在退出时可能连不上，
                // 那也不该在这里自己开一个窗口 —— 用户再点一次就成主实例了。
                SingleInstanceGuard.SignalPrimary();
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown();
                return;
            }
        }

        // 调试：--motion-scale 8 把动效时长成倍拉长。动效本身是瞬时的，不拉长的话
        // 「到底有没有动画」只能靠读代码判断 —— 截图永远只拍得到终态。
        if (int.TryParse(ReadOption(e.Args, "--motion-scale"), out int motionScale))
        {
            UiMotion.DurationScale = motionScale;
        }

        // GUI 子系统进程没有控制台，异常必须落文件，否则崩溃后无迹可查
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            CrashLog(string.Format(Strings.T("Code.App.xaml.001", "【致命】{0}"), args.ExceptionObject));
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLog(string.Format(Strings.T("Code.App.xaml.002", "【UI 线程未处理】{0}"), args.Exception));

            // 数据绑定异常兜底（P6.11）：典型场景是把只读属性绑到默认 TwoWay 的属性上
            // （WPF 里 Run.Text / TextBox.Text 都是 TwoWay），异常在渲染阶段才抛，
            // 代价只是那一个控件显示不出来 —— 不该因此让整个界面退出。
            // 只放行这一种（栈里出现 System.Windows.Data）；其余异常照旧崩，
            // 因为那时程序状态可能已经不可信，硬撑下去更容易丢配置。
            if (args.Exception is InvalidOperationException
                && args.Exception.StackTrace?.Contains("System.Windows.Data") == true)
            {
                args.Handled = true;
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    vm.ShowToast(Strings.T("Code.App.xaml.003", "界面异常"), "某个控件的数据绑定失败，已跳过它的显示；详细信息见 debug/crash.log。");
                }
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
            CrashLog(string.Format(Strings.T("Code.App.xaml.004", "【未观察的 Task 异常】{0}"), args.Exception));

        // 关掉 Windows 效率模式：否则最小化后进程被降频/挂起，恢复时渲染表面重建慢，
        // 表现为「窗口弹出来了但内容是空的」。
        ProcessPowerMode.DisableEfficiencyMode();

        // 与 App.xaml 默认字典保持一致，并初始化 ThemeManager 状态
        ThemeManager.Apply(ThemeKind.Dark);
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;

        // 界面语言：窗口已经构造完，但还没 Show —— 这时候定语言不会看到闪烁。
        // （LocExtension 在 XAML 解析时就取过一次值，之后再改也能自己刷新，
        //   所以这里晚一步并不影响正确性，只是省掉一次无谓的重绘。）
        if (window.DataContext is MainViewModel mainWindow)
        {
            AppSettings appearance = mainWindow.Workspace.Configurations.Settings;
            Strings.SetLanguage(string.IsNullOrWhiteSpace(appearance.Appearance.Language)
                ? Strings.DetectFromSystem()
                : appearance.Appearance.Language);
        }

        // 调试：--fake-update resource|version 模拟「检测到新资源 / 新版本」。
        // 真实检测链路还没接通（也拿不到真资源），验收顶栏炫彩提示只能靠这个开关。
        if (ReadOption(e.Args, "--fake-update") is { } fakeUpdate
            && window.DataContext is MainViewModel updateHost)
        {
            updateHost.SimulateUpdate(fakeUpdate);
        }

        // 调试：--seed-logs 往日志缓冲注入几条任务流示例，供右侧「运行日志」列表验收。
        // 夹带的系统消息与带路径的消息用于验证过滤规则确实把它们挡掉了。
        if (e.Args.Contains("--seed-logs") && window.DataContext is MainViewModel logHost)
        {
            SeedTaskLogs(logHost);
        }

        // 调试：--size 1280x720 指定窗口尺寸（P6.1 的验收条件就是「1280×720 布局无截断」，
        // 靠默认尺寸截图无法证明这一点）。
        // 必须赶在 Show() 之前设：Show 之后的首次布局已经按 XAML 尺寸定下来了，
        // 再改 Width 会被忽略（实测 720×520 照样出 800×600 的图）。
        // 同时把下限放开 —— 窗口 MinWidth/MinHeight 已经是 800×600，不让开的话
        // 更小的调试尺寸会被夹回去，「窄窗口下会不会截断」就再也验不了。
        if (ReadOption(e.Args, "--size") is { } size && TryParseSize(size, out double requestedWidth, out double requestedHeight))
        {
            HasForcedSize = true;
            window.MinWidth = 0;
            window.MinHeight = 0;
            window.Width = requestedWidth;
            window.Height = requestedHeight;
        }

        // P6.2/P6.4：开机自启（--silent）不打断用户正在做的事。
        // 有托盘图标时**根本不显示窗口**（不是先弹出来再最小化，那样任务栏会闪一下）；
        // 托盘图标被关掉时退回「最小化到任务栏」——否则程序启动后没有任何入口。
        bool silentStart = e.Args.Contains(AutoStartService.SilentArgument);
        SilentStart = silentStart;
        bool startInTray = silentStart && window.CanStartInTray;
        if (startInTray)
        {
            window.StartHiddenInTray();
        }
        else
        {
            window.Show();
        }

        if (silentStart && !startInTray)
        {
            window.WindowState = System.Windows.WindowState.Minimized;
        }

        // 调试（P6.29）：--demo-update 演示「更新进行中」——右上角提示卡片 +
        // 运行日志里那行可原地刷新的下载进度。放在这里是因为截图分支与交互分支
        // 从这里之后就分叉了：写在任一支里，另一支就看不到效果。
        if (e.Args.Contains("--demo-update") && window.DataContext is MainViewModel updateDemo)
        {
            _ = RunUpdateDemoAsync(updateDemo);
        }

        // P6.30：上次自动更新的收尾。覆盖安装发生在进程已退出之后，脚本只能写一个标记；
        // 「游戏资源已更新。」这句话得由**新进程**在启动时补上：弹通知 + 日志写一行。
        if (!silentStart && window.DataContext is MainViewModel finishedHost)
        {
            finishedHost.TryShowPendingUpdateCompletion();
        }

        // 调试（P6.30）：--demo-update-done 直接停在「更新已完成」——通知 + 日志那行可点链接。
        // 与 --demo-update 分开：那个演示的是下载中，截图两者不能同时要。
        if (e.Args.Contains("--demo-update-done") && window.DataContext is MainViewModel doneDemo)
        {
            doneDemo.NotifyUpdateFinished(new UpdateCompletion
            {
                Version = "v6.20.1",
                Time = DateTimeOffset.Now,
            });
        }

        // P6.20：主实例开始监听「用户又双击了一次图标」。
        // 最小化在任务栏、被收进托盘、被别的窗口盖住 —— 三种情况都拉回前台。
        _singleInstance?.ListenForActivation(
            window.Dispatcher,
            () => SingleInstanceGuard.ActivateWindow(window));

        // P6.2：注册表里的启动命令与本程序实际路径对齐（程序被移到别的目录后能自愈）
        if (window.DataContext is MainViewModel main && main.SettingsPage is not null)
        {
            AppSettings appSettings = main.Workspace.Configurations.Settings;
            if (appSettings.Startup.AutoStartWithWindows)
            {
                AutoStartService.Sync(appSettings.Startup.SilentStart);
            }
        }

        // 调试：--light 以浅色主题截图，校验两套主题下新版布局都不漏字
        if (e.Args.Contains("--light"))
        {
            ThemeManager.Apply(MaaYYS.App.Themes.ThemeKind.Light);
        }

        // 调试：--dark 强制暗色（配置里存的是浅色时，验收机器没法只靠 --light 反着验）
        if (e.Args.Contains("--dark"))
        {
            ThemeManager.Apply(ThemeKind.Dark);
        }

        // 调试：--lang en-US 强制用英文截图。语言默认来自配置（没配过就按系统语言猜），
        // 而验收机器的系统语言未必是想验的那门，所以给一个强开关。
        if (ReadOption(e.Args, "--lang") is { } forcedLanguage)
        {
            Strings.SetLanguage(forcedLanguage);
        }

        // 资源版本更新后，旧版本留下的不可达节点 / 未引用模板与模型 / *.bak 在后台自动清掉。
        // 截图模式不跑：那种模式进程几秒就退出，后台任务半途被杀没有意义。
        if (!e.Args.Contains("--screenshot"))
        {
            ResourceMaintenance.RunInBackground((window.DataContext as MainViewModel)?.InterfacePath);
        }

        // 调试能力（P2.3 起）：--page N 切页签、--screenshot path 渲染界面截图后退出。
        // 用于无人工干预地校验界面布局（P6 界面阶段会频繁使用）。
        int page = int.TryParse(ReadOption(e.Args, "--page"), out int parsed) ? parsed : 0;
        string? screenshot = ReadOption(e.Args, "--screenshot");
        if (screenshot is null)
        {
            // 诊断：验证「1px 尺寸抖动」兜底路径不会破坏窗口尺寸（P2.5 二次修复自检）
            if (e.Args.Contains("--diag-nudge"))
            {
                window.Dispatcher.InvokeAsync(
                    async () =>
                    {
                        await Task.Delay(3000);
                        WindowRenderRecovery.RunNudgeSelfTest(window);
                    },
                    DispatcherPriority.ApplicationIdle);
            }
            // 调试：--tab / --settings 在交互启动时也生效（原先只有截图与 --autoconnect
            // 分支会切页，于是「脚本点真实控件」的验证根本进不了目标页面）。
            if (ReadOption(e.Args, "--tab") is not null || ReadOption(e.Args, "--settings") is not null)
            {
                window.Dispatcher.InvokeAsync(
                    () => ApplyTab(window.DataContext as MainViewModel, e.Args, page),
                    DispatcherPriority.ApplicationIdle);
            }

            // 调试：--confirm-demo 直接弹一次「确认删除」，用于无人值守截图核对对话框样式
            // （点行内垃圾桶按钮再去截屏会因为 hover 提示挡住按钮而时灵时不灵）
            if (e.Args.Contains("--confirm-demo"))
            {
                window.Dispatcher.InvokeAsync(
                    async () =>
                    {
                        await Task.Delay(1500);
                        Views.Dialogs.ConfirmDialog.ConfirmDelete(window, 5, "自动地鬼", "自动地鬼");
                    },
                    DispatcherPriority.ApplicationIdle);
            }

            // 仅自动连接、程序保持运行：用于验证最小化/恢复等交互行为（无人值守诊断）。
            // 与真实操作路径一致：先切到实例页（预览泵只在实例页激活时跑）再连接。
            if (e.Args.Contains("--autoconnect"))
            {
                string? switchResource = ReadOption(e.Args, "--switch-resource");
                window.Dispatcher.InvokeAsync(
                    async () =>
                    {
                        ApplyTab(window.DataContext as MainViewModel, e.Args, page);
                        await Task.Delay(1200);
                        await ConnectCurrentInstanceAsync(window, switchResource);
                    },
                    DispatcherPriority.ApplicationIdle);
            }
            else
            {
                // 启动设置驱动：按配置拉起 PC 客户端 / 连接并自动运行任务队列。
                // 与 --autoconnect 互斥（那是诊断参数），且在窗口显示后异步进行，不挡启动。
                _ = RunStartupAutomationAsync(window);
            }

            // 调试：--run-queue 等价于用户点一次「Link Start!」。
            // 启动设置里 RunOnStart 关着时也能无人值守验收整条「打开游戏」链
            //（窗口检查 → 按需拉起客户端 → 连接 → 跑队列），不必每次手点按钮。
            if (e.Args.Contains("--run-queue"))
            {
                window.Dispatcher.InvokeAsync(
                    async () =>
                    {
                        await Task.Delay(1500);
                        if ((window.DataContext as MainViewModel)?.Tasks is { } queue
                            && queue.RunQueueCommand.CanExecute(null))
                        {
                            queue.RunQueueCommand.Execute(null);
                        }
                    },
                    DispatcherPriority.ApplicationIdle);
            }

            return;
        }

        string? instanceKey = ReadOption(e.Args, "--instance");
        string? closeInstance = ReadOption(e.Args, "--close-instance");
        int addInstances = e.Args.Count(a => a == "--add-instance");
        bool autoConnect = e.Args.Contains("--connect");
        window.Dispatcher.InvokeAsync(
            async () =>
            {
                MainViewModel? viewModel = window.DataContext as MainViewModel;
                ApplyTab(viewModel, e.Args, page);

                // 可选：清空当前配置组的队列（--clear-queue），用于截空队列状态
                if (e.Args.Contains("--clear-queue") && viewModel?.Tasks is { } emptyQueue)
                {
                    while (emptyQueue.Queue.Count > 0)
                    {
                        emptyQueue.Queue[^1].RemoveCommand.Execute(null);
                    }

                    await Task.Delay(250);
                }

                // 可选：改设置项（--set-setting "运行.MaxRetries=3"，可重复）
                // 走设置页子 ViewModel 的属性 setter —— 与用户点界面同一条路径，
                // 因此能验证「改完立刻落盘 + 立即生效」，而不是只验证读配置。
                foreach (string spec in ReadOptions(e.Args, "--set-setting"))
                {
                    ApplySetting(viewModel, spec);
                    await Task.Delay(180);
                }

                // 可选：往当前配置组的队列里加任务（--add-task 名称，可重复）
                // 走与「添加任务」下拉完全相同的一条路，用于无人值守校验任务链 / 状态总览
                foreach (string entryName in ReadOptions(e.Args, "--add-task"))
                {
                    viewModel?.Tasks.AddTaskCommand.Execute(entryName);
                    await Task.Delay(150);
                }

                // 可选：任务页自动选中某个任务（配合 --screenshot 校验参数面板）
                if (ReadOption(e.Args, "--task") is { } taskName && viewModel?.Tasks is { } tasksPage)
                {
                    tasksPage.SelectedQueueItem = tasksPage.Queue.FirstOrDefault(
                        q => string.Equals(q.DisplayName, taskName, StringComparison.Ordinal)
                             || string.Equals(q.Name, taskName, StringComparison.Ordinal));
                    await Task.Delay(400);
                }

                // 调试（P6.21）：--demo-status 给队列前几条灌「成功 / 失败」，验收三色行；
                // --demo-run-end 再写一条结束汇总，验收日志末尾那条提示。
                // 真跑一轮要连设备、要等好几分钟，状态着色和汇总文案不能靠碰运气验收。
                if (e.Args.Contains("--demo-status") && viewModel?.Tasks is { } statusPage)
                {
                    for (int i = 0; i < statusPage.Queue.Count; i++)
                    {
                        statusPage.Queue[i].Status = i switch
                        {
                            0 or 1 => MaaYYS.Engine.TaskRunStatus.Done,
                            2 => MaaYYS.Engine.TaskRunStatus.Failed,
                            _ => MaaYYS.Engine.TaskRunStatus.None,
                        };

                        if (i < 3)
                        {
                            statusPage.Queue[i].LastDuration =
                                TimeSpan.FromMinutes((i * 3) + 1) + TimeSpan.FromSeconds(19);
                        }
                    }

                    await Task.Delay(250);
                }

                if (e.Args.Contains("--demo-run-end") && viewModel?.Tasks is { } summaryPage)
                {
                    summaryPage.SimulateRunEnd();
                    await Task.Delay(500);
                }

                // 调试（P6.29）：--demo-update 的演示由窗口显示后统一启动（见上方），
                // 这里只等它跑到中途，截图才截得到「下载中」而不是 0%。
                if (e.Args.Contains("--demo-update"))
                {
                    await Task.Delay(2600);
                }

                // 调试（P6.30）：--demo-update-done 的通知在窗口显示时已弹出，
                // 稍等一下让日志行也轮询进来（200ms 一次），截图才两处都有。
                if (e.Args.Contains("--demo-update-done"))
                {
                    await Task.Delay(700);
                }

                // 调试：--demo-toast 弹一条「添加配置成功」样式的主内提示，
                // 用于无人值守截图核对右上角 Toast（图标 + 结果 + 时间那两行）。
                if (e.Args.Contains("--demo-toast"))
                {
                    viewModel?.ShowToast(
                        string.Format("配置 <{0}> 添加成功", DateTime.Now.ToString("yy/MM/dd HH:mm:ss")),
                        DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"));
                    await Task.Delay(320);
                }

                // 可选：切到「高级设置」二级页（--right-tab 1），校验全局选项与编译预览
                if (ReadOption(e.Args, "--right-tab") is { } rightTabRaw
                    && int.TryParse(rightTabRaw, out int rightTab)
                    && viewModel?.Tasks is { } rightTabPage)
                {
                    rightTabPage.SelectedRightTab = rightTab;
                    await Task.Delay(300);
                }

                // 可选：预置选项值（--set-option "任务|选项|取值"，可重复），走与界面相同的保存路径
                foreach (string raw in ReadOptions(e.Args, "--set-option"))
                {
                    string[] parts = raw.Split('|');
                    if (parts.Length == 3 && viewModel?.Tasks is { } page)
                    {
                        page.ApplyOption(parts[0], parts[1], parts[2]);
                        await Task.Delay(150);
                    }
                }

                // 可选：设置页直接清一次图片缓存（跳过确认框，供无人值守校验清理路径）
                if (e.Args.Contains("--clear-cache") && viewModel?.CurrentPage is SettingsViewModel settingsPage)
                {
                    await settingsPage.ClearAsync();
                    await Task.Delay(300);
                }

                // 可选：实例增删（P2.4 多开验证，走与 UI 按钮完全相同的命令）
                for (int i = 0; i < addInstances; i++)
                {
                    viewModel?.AddInstanceCommand.Execute(null);
                }

                if (addInstances > 0)
                {
                    await Task.Delay(300);
                }

                // 可选：按名称/Id 选中实例
                if (instanceKey is not null)
                {
                    viewModel?.SelectInstance(instanceKey);
                }

                // 等页面首轮异步加载（设备扫描）完成后再渲染。
                // --delay 可拉长等待：验证「跟随系统主题」时要在等待期间从外部改 Windows 设置，
                // 默认 1.2 秒不够用（进程刚起来，外部脚本还没反应过来）。
                int settleMs = int.TryParse(ReadOption(e.Args, "--delay"), out int parsedDelay)
                    ? Math.Clamp(parsedDelay, 0, 60_000)
                    : 1200;
                await Task.Delay(settleMs);

                // 可选：自动连接，用于校验截图/预览链路。
                // 连接页有独立设备列表；实例页则连接当前激活实例。
                if (autoConnect)
                {
                    if (viewModel?.CurrentPage is ConnectionViewModel connection)
                    {
                        connection.ConnectCommand.Execute(null);
                        await Task.Delay(2500);
                    }
                    else if (viewModel?.CurrentInstance is { } instance)
                    {
                        instance.ConnectCommand.Execute(null);
                        await Task.Delay(3000);
                    }
                }

                // 可选：逐个连接所有实例（P2.4 多开/设备独占验证：第二个实例应报"设备已被占用"）
                if (e.Args.Contains("--connect-all") && viewModel is not null)
                {
                    foreach (InstanceViewModel instance in viewModel.Instances.ToList())
                    {
                        instance.ConnectCommand.Execute(null);
                        await Task.Delay(3600);
                    }
                }

                // 可选：删除实例（放在连接之后，可验证"删除已连接实例"会释放引擎与设备占用）
                if (closeInstance is not null && viewModel is not null)
                {
                    viewModel.SelectInstance(closeInstance);
                    viewModel.CloseInstanceCommand.Execute(viewModel.CurrentInstance);
                    await Task.Delay(600);
                }

                // 可选：开新手引导（--guide），--guide-step N 直接停在某一
                // 步。默认只有「没看过引导」时才自动弹，截图进程通常不满足，所以给一个强开关。
                if (e.Args.Contains("--guide") && window is { } guideWindow)
                {
                    int step = int.TryParse(ReadOption(e.Args, "--guide-step"), out int guideStep) ? guideStep : 0;
                    guideWindow.StartGuide(step);
                    await Task.Delay(400);
                }

                // 可选：滚到底部再截图（校验长页面下半部分）
                if (e.Args.Contains("--scroll-end"))
                {
                    foreach (System.Windows.Controls.ScrollViewer scroller in FindAll<System.Windows.Controls.ScrollViewer>(window))
                    {
                        scroller.ScrollToEnd();
                    }

                    await Task.Delay(500);
                }

                // 排版体检（--fit-audit）：换语言后英文普遍比中文长，写死的列宽/按钮宽会把字切掉。
                // 这里在截图前量一遍「自然宽度 vs 实际宽度」，结果落在 debug/fit-audit.log，
                // 让「有没有被切」可以逐页签逐语言地复现，而不是靠翻截图。
                if (e.Args.Contains("--fit-audit"))
                {
                    window.UpdateLayout();
                    FitLog(LayoutFitAudit.Format(
                        LayoutFitAudit.Collect(window),
                        string.Format(Strings.T("Code.App.xaml.005", "语言 {0} | 窗口 {1}x{2} | {3}"), Strings.Language, (int)window.ActualWidth, (int)window.ActualHeight, string.Join(' ', e.Args))));
                }

                window.UpdateLayout();
                double scale = double.TryParse(ReadOption(e.Args, "--scale"), out double parsedScale)
                    ? Math.Clamp(parsedScale, 1, 4)
                    : 1;
                SaveRender(window, screenshot, scale);
                Shutdown();
            },
            DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// 退出时交还单实例所有权，让下一次启动能立刻成为主实例
    /// （否则要等上一个进程的互斥体句柄真正回收，极端情况下表现为「双击图标没反应」）。
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }

    /// <summary>
    /// 启动设置里的三项自动化：拉起 PC 客户端 / 连接后运行任务队列 / 更新重启跳过。
    /// <para>
    /// 从配置读取（不是命令行 flag），普通启动和开机自启都生效；在 UI 空闲后异步执行，
    /// 不阻塞窗口显示。运行前必须等连接 + 资源加载完成，否则队列执行宿主会拒绝。
    /// </para>
    /// </summary>
    private static async Task RunStartupAutomationAsync(Window window)
    {
        if (window.DataContext is not MainViewModel viewModel)
        {
            return;
        }

        StartupSettings startup = viewModel.Workspace.Configurations.Settings.Startup;
        bool launchClient = startup.LaunchClientOnStart;
        bool runTasks = startup.RunOnStart;
        if (!launchClient && !runTasks)
        {
            return;
        }

        // 更新后立即重启：一次性标记存在就跳过本轮自动运行（标记读一次即删）。
        if (runTasks)
        {
            string configDir = Path.GetDirectoryName(ConfigurationStore.DefaultPath)!;
            if (UpdateResultStore.TryConsumeSkipAutoRun(configDir))
            {
                DiagLog("更新后重启：跳过自动运行任务队列");
                runTasks = false;
            }
        }

        if (!launchClient && !runTasks)
        {
            return;
        }

        await Task.Delay(1200).ConfigureAwait(true);

        if (launchClient && viewModel.Workspace.Launch is not null)
        {
            InstanceDefinition definition = viewModel.CurrentInstance?.Definition
                ?? new InstanceDefinition { Win32TitleRegex = viewModel.Workspace.Configurations.Settings.Connection.Win32TitleRegex };
            DiagLog("启动时自动拉起 PC 客户端…");
            LaunchResult result = await viewModel.Workspace.Launch
                .LaunchAndWaitAsync(definition, ignoreToggle: true).ConfigureAwait(true);
            DiagLog($"启动客户端结果：{result.Outcome} | {result.Message}");
        }

        if (!runTasks)
        {
            return;
        }

        // 复用 --autoconnect 的现成连接 + 等资源加载流程
        await ConnectCurrentInstanceAsync(window).ConfigureAwait(true);

        // 刚拉起的客户端通常还在播开场动画：这一刻建立的截图会话经常锁死在全黑帧上，
        // 之后无论画面怎么变都拿不到新帧（FramePool 冻结），所有识别必然不命中。
        // 实测证据：同一秒、同一窗口，新建会话的探针拿得到登录页，长会话的应用只有黑帧。
        // 所以等窗口稳定后**无条件重建一次会话**——新建会话绑的是稳定后的窗口，能持续出帧。
        if (viewModel.CurrentInstance is { } liveCheck && liveCheck.State == InstanceState.Connected)
        {
            bool live = await liveCheck.WaitForLiveFrameAsync(90).ConfigureAwait(true);
            DiagLog(live ? "首次会话画面已出内容" : "首次会话持续黑屏");

            // 首次会话即使在「有内容」的阶段也可能已经冻结（拿到的只是开场动画那几帧），
            // 所以这里不看结论，一律重建：代价约 3 秒，换来后续整条链能正常识别。
            DiagLog("重建截图会话（绑定窗口稳定后的画面）…");
            liveCheck.DisconnectCommand.Execute(null);
            await Task.Delay(1200).ConfigureAwait(true);
            await ConnectCurrentInstanceAsync(window).ConfigureAwait(true);

            if (viewModel.CurrentInstance is { } rebuilt && rebuilt.State == InstanceState.Connected)
            {
                bool ok = await rebuilt.WaitForLiveFrameAsync(60).ConfigureAwait(true);
                DiagLog(ok ? "重建后画面已出内容，开始投递任务" : "重建后仍是黑屏（继续尝试投递任务）");
            }
            else
            {
                DiagLog("重建会话失败，沿用原连接继续");
            }
        }

        // 不要求「已连接」才跑：窗口没开 / 没连上时，队列自己会走
        // 「检查窗口 → 按启动设置决定报错还是拉起 → 连接」这条统一通道。
        // 否则「启动后自动运行」在游戏没开时会被静默跳过，用户什么提示都看不到。
        if (viewModel.Tasks?.RunQueueCommand is System.Windows.Input.ICommand run)
        {
            if (run.CanExecute(null))
            {
                DiagLog("启动后自动运行任务队列");
                run.Execute(null);
            }
            else
            {
                DiagLog("自动运行跳过：队列不可运行（忙 / 空队列）");
            }
        }
    }

    /// <summary>
    /// 连接当前激活实例并等待结果，同时写入 <c>debug/autoconnect.log</c>
    /// （GUI 子系统进程没有控制台，只能落文件）。
    /// </summary>
    private static async Task ConnectCurrentInstanceAsync(Window window, string? switchResource = null)
    {
        if (window.DataContext is not MainViewModel viewModel || viewModel.CurrentInstance is null)
        {
            DiagLog("无可连接的实例（instances.json 为空）");
            return;
        }

        InstanceViewModel instance = viewModel.CurrentInstance;
        DiagLog(string.Format(Strings.T("Code.App.xaml.006", "连接实例「{0}」…"), instance.DisplayName));
        instance.ConnectCommand.Execute(null);
        for (int i = 0; i < 60 && instance.State is InstanceState.Connecting or InstanceState.Disconnected; i++)
        {
            await Task.Delay(150);
        }

        // 资源链加载在连接成功后异步进行，等它落定再记录（D3：读结构化加载标记，不看文案）
        for (int i = 0; i < 40 && instance.IsResourceLoading; i++)
        {
            await Task.Delay(150);
        }

        DiagLog(string.Format(Strings.T("Code.App.xaml.007", "状态={0} | {1} | {2} | 资源={3}"), instance.State, instance.StatusText, instance.FrameInfo, instance.ResourceStatus));

        // P2.5：资源集热切换验证（不重连、不重启）。支持逗号分隔多目标，便于验证双向切换。
        if (switchResource is not null && instance.State == InstanceState.Connected)
        {
            // 用 | 分隔：资源集名里本身可能含逗号（如「官服(雷电,mumu下载的选这个)」）
            foreach (string target in switchResource.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                (bool ok, string message) = await instance.SwitchResourceAsync(target);
                DiagLog($"热切换 → 「{target}」：{(ok ? "成功" : "失败")} | {message}");
            }
        }
    }

    /// <summary>
    /// 调试用（<c>--seed-logs</c>）：往日志缓冲注入一批示例，让右侧「运行日志」列表
    /// 在没有真实运行的情况下也能验收排版、着色与过滤规则。
    /// <para>
    /// 末尾两条是故意夹带的「噪音」：一条带 Windows 路径、一条是 System 生命周期，
    /// 它们必须不出现在列表里 —— 出现了就说明 <c>TaskLogViewModel</c> 的过滤失效。
    /// </para>
    /// </summary>
    private static void SeedTaskLogs(MainViewModel viewModel)
    {
        (LogLevel Level, string Message)[] samples =
        [
            (LogLevel.Info, "开始执行一键长草：5 项启用 / 共 5 项"),
            (LogLevel.Info, "开始执行：开始唤醒"),
            (LogLevel.Info, "完成：开始唤醒（3.2s）"),
            (LogLevel.Info, "开始执行：收取信用及购物"),
            (LogLevel.Info, "完成：收取信用及购物（6.5s）"),
            (LogLevel.Info, "开始执行：自动公招"),
            (LogLevel.Warn, "跳过：自动公招 · 公招标签未识别，本次已跳过"),
            (LogLevel.Info, "开始执行：基建换班"),
            (LogLevel.Error, "失败：基建换班（2.0s） · 截图超时 2000ms，正在重试（1/3）"),
            (LogLevel.Info, "开始执行：基建换班"),
            (LogLevel.Info, "完成：基建换班（12.8s）"),
            (LogLevel.Info, "整轮完成：成功 4 · 失败 0 · 跳过 1"),
        ];

        LogBuffer log = viewModel.Workspace.Log;
        DateTimeOffset start = DateTimeOffset.Now.AddSeconds(-samples.Length * 4);
        for (int i = 0; i < samples.Length; i++)
        {
            log.Write(new LogEntry
            {
                Time = start.AddSeconds(i * 4),
                Level = samples[i].Level,
                Source = "Runner",
                Category = "queue",
                Message = samples[i].Message,
            });
        }

        // 噪音样本：应被过滤掉
        log.Write(new LogEntry
        {
            Time = DateTimeOffset.Now.AddSeconds(-3),
            Level = LogLevel.Info,
            Source = "Engine",
            Category = string.Empty,
            Message = @"资源清单已加载：D:\MaaYYS\resources\interface.json",
        });
        log.Write(new LogEntry
        {
            Time = DateTimeOffset.Now.AddSeconds(-2),
            Level = LogLevel.Info,
            Source = "System",
            Category = "lifecycle",
            Message = Strings.T("Code.App.xaml.008", "日志页已打开"),
        });
    }

    private static void DiagLog(string message) => AppendLog("autoconnect.log", message);

    private static void FitLog(string message) => AppendLog("fit-audit.log", message);

    private static void CrashLog(string message) => AppendLog("crash.log", message);

    private static void AppendLog(string fileName, string message)
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "debug");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, fileName),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // 诊断日志写失败不影响主流程
        }
    }

    /// <summary>
    /// 把窗口渲染为 PNG。<paramref name="scale"/> &gt; 1 时按倍数分辨率渲染，
    /// 用于检查小字号/图标细节（截图默认 96 DPI，细小控件在缩略图上无法辨认）。
    /// </summary>
    private static void SaveRender(Window window, string path, double scale = 1)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap(
            (int)(window.ActualWidth * dpi.DpiScaleX * scale),
            (int)(window.ActualHeight * dpi.DpiScaleY * scale),
            dpi.PixelsPerInchX * scale,
            dpi.PixelsPerInchY * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// 切页签（调试用）：<c>--tab 一键长草</c> 按名字，<c>--page N</c> 按下标。
    /// 名字优先 —— 页签重排后下标会漂移，脚本里写名字更稳。
    /// </summary>
    private static void ApplyTab(MainViewModel? viewModel, string[] args, int page)
    {
        if (viewModel is null)
        {
            return;
        }

        bool byName = ReadOption(args, "--tab") is { } name && viewModel.SelectPageByName(name);
        if (!byName)
        {
            viewModel.SelectPage(page);
        }

        // 可选：小工具的第二级分类（--tool 定时任务|运行日志|设备探测，也吃下标）
        if (ReadOption(args, "--tool") is { } tool)
        {
            ToolsViewModel tools = viewModel.Tools;
            if (!tools.Select(tool) && int.TryParse(tool, out int toolIndex))
            {
                tools.Select(toolIndex);
            }
        }

        // 可选：设置页的第二级分类（--settings 连接|启动|运行|日志与缓存|关于）
        // 注意不能放在 --tab 分支的 return 后面，否则按名字切页时永远轮不到它
        if (ReadOption(args, "--settings") is { } section)
        {
            viewModel.SettingsPage.Select(section);
        }

        // 调试：--advanced 让设置页默认展开「高级设置」分组
        // （截图模式点不了按钮，只能靠参数把状态摆出来）
        if (args.Contains("--advanced"))
        {
            viewModel.SettingsPage.ShowAdvanced = true;
        }

        // 调试：--search 关键词，填进设置页左栏搜索框，用来看过滤结果
        if (ReadOption(args, "--search") is { } keyword)
        {
            viewModel.SettingsPage.SearchText = keyword;
        }
    }

    /// <summary>
    /// 调试用：<c>--set-setting "分类.属性=值"</c>，通过设置子页 ViewModel 的属性 setter 赋值。
    /// </summary>
    private static void ApplySetting(MainViewModel? viewModel, string spec)
    {
        if (viewModel is null)
        {
            return;
        }

        int equals = spec.IndexOf('=');
        int dot = spec.IndexOf('.');
        if (equals <= 0 || dot <= 0 || dot > equals)
        {
            return;
        }

        string section = spec[..dot];
        string property = spec[(dot + 1)..equals];
        string raw = spec[(equals + 1)..];

        viewModel.SettingsPage.Select(section);
        if (viewModel.SettingsPage.Current is not { } page)
        {
            return;
        }

        System.Reflection.PropertyInfo? info = page.GetType().GetProperty(property);
        if (info is null || !info.CanWrite)
        {
            return;
        }

        object? converted = info.PropertyType == typeof(string)
            ? raw
            : Convert.ChangeType(raw, info.PropertyType, System.Globalization.CultureInfo.InvariantCulture);
        info.SetValue(page, converted);
    }

    /// <summary>
    /// 演示一次「正在更新」：卡片与日志进度走的是和真实更新完全相同的两个入口
    /// （<see cref="MainViewModel.ApplyUpdateProgress"/> + <c>LogBuffer.WriteReplaceable</c>），
    /// 区别只是数据由这里编出来。
    /// </summary>
    private static async Task RunUpdateDemoAsync(MainViewModel vm)
    {
        const long total = 13_632_000;   // 13.632 MiB —— 与 MAA 那张图同一量级，宽度观感可比

        // 截图验收时停在半路：跑完整轮的话，截到的是「已完成」，看不到下载速度
        const int totalSteps = 12;
        int steps = ScreenshotMode ? 6 : totalSteps;

        vm.Workspace.Log.Info("Updater", Strings.T("Code.App.xaml.009", "检测到新版本且已开启自动更新，开始后台下载并安装…"), "update");

        for (int step = 1; step <= steps; step++)
        {
            long received = total * step / totalSteps;
            double speed = 23_224 + (step * 1_837);

            vm.Workspace.Log.WriteReplaceable(new LogEntry
            {
                Level = LogLevel.Info,
                Source = "Updater",
                Category = LogCategories.UpdateProgress,
                Message = MaaYYS.Engine.Update.UpdateProgressText.Format("GitHub", received, total, speed),
            });

            vm.ApplyUpdateProgress(new UpdateProgressEventArgs("downloading", Strings.T("Code.App.xaml.010", "游戏资源正在更新")));

            await Task.Delay(420);
        }

        if (ScreenshotMode)
        {
            return;
        }

        // 非截图：把整条链路走完 —— 安装包就绪 → 重启后由新进程补的「已更新」提示。
        // 这里不重启，直接用完成通知表现那一刻，界面与实际更新后看到的一致。
        vm.ApplyUpdateProgress(new UpdateProgressEventArgs("ready", Strings.T("Code.App.xaml.010", "游戏资源正在更新")));
        vm.Workspace.Log.Info("Updater", Strings.T("Code.App.xaml.011", "更新包已就绪，准备重启以完成安装。"), "update");
        await Task.Delay(1200);

        vm.NotifyUpdateFinished(new UpdateCompletion
        {
            Version = "v6.20.1",
            Time = DateTimeOffset.Now,
        });
    }

    private static string? ReadOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>
    /// 解析 <c>1280x720</c> 形式的窗口尺寸。
    /// 下限只挡住明显的笔误（0 或负数）：调试要验的就是「窄窗口下会不会截断」，
    /// 门槛卡在 800×560 的话，比最小尺寸小的尺寸永远试不出来。
    /// </summary>
    private static bool TryParseSize(string raw, out double width, out double height)
    {
        width = 0;
        height = 0;
        string[] parts = raw.Split('x', 'X');
        return parts.Length == 2
               && double.TryParse(parts[0], out width)
               && double.TryParse(parts[1], out height)
               && width >= 320
               && height >= 240;
    }

    /// <summary>读取可重复出现的选项（<c>--set-option a --set-option b</c>）。</summary>
    private static IEnumerable<string> ReadOptions(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal))
            {
                yield return args[i + 1];
            }
        }
    }

    /// <summary>深度优先找第一个指定类型的子元素（调试截图用）。</summary>
    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>找出全部指定类型的子元素（调试截图用：把页面上所有 ScrollViewer 滚到底）。</summary>
    private static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        List<T> found = [];
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                found.Add(match);
            }

            found.AddRange(FindAll<T>(child));
        }

        return found;
    }
}
