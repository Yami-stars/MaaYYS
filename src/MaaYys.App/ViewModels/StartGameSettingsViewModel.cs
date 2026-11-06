using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Input;
using MaaYys.App.Services;
using MaaYys.Engine;
using MaaYys.Engine.Config;
using MaaYys.Engine.Localization;

namespace MaaYys.App.ViewModels;

/// <summary>连接设置面板里的一格下拉项：Value 写进配置，Label 带中文说明（对齐 MAA 的写法）。</summary>
public sealed class ConnectionChoice
{
    public ConnectionChoice(string value, string label)
    {
        Value = value;
        Label = label;
    }

    public string Value { get; }

    public string Label { get; }

    /// <summary>
    /// P6.41：全局 ComboBox 是自绘模板（App.xaml 里 SelectionBoxItem 直接进 ContentPresenter），
    /// DisplayMemberPath 在这套模板上不生效，选中项/展开项都会退回 ToString()。
    /// 这里直接返回 Label，保证两种路径都显示中文说明，而不是类型全名。
    /// </summary>
    public override string ToString() => Label;
}

/// <summary>
/// 「打开游戏」任务的常规设置面板（P6.41，对齐 MAA「开始唤醒」的常规设置）。
/// <para>
/// MAA 把连接相关的全局选项放在这个任务下，标题写明「以下选项为多任务共用」：
/// 客户端类型 / 连接配置 / 截图方式 / 鼠标输入 / 键盘输入 / 截图测试 / 最快截图耗时。
/// 这里全部接真实数据 —— 前两项来自 interface.json 的 resource[]/controller[]（客户端类型按需求只保留「官服」），
/// 后三项直接读写 <see cref="ConnectionSettings"/>（与「设置 → 连接」页同一份，改完立即落盘）。
/// F1 起前两项选中后会立即作用于当前实例，并作为新建实例默认值。
/// </para>
/// </summary>
public sealed class StartGameSettingsViewModel : ViewModelBase
{
    private readonly InstanceWorkspace? _workspace;
    private readonly SynchronizationContext? _uiContext;

    private ConnectionChoice? _selectedClientType;
    private ConnectionChoice? _selectedConnection;
    private ConnectionChoice? _selectedScreencap;
    private ConnectionChoice? _selectedMouse;
    private ConnectionChoice? _selectedKeyboard;
    private string _testResult = string.Empty;
    private bool _testing;
    private bool _hasFastestResult;

    public StartGameSettingsViewModel(InstanceWorkspace? workspace)
    {
        _workspace = workspace;
        _uiContext = SynchronizationContext.Current;

        // 客户端类型 / 连接配置：来自当前加载的 interface.json。
        // 2026-11-06 按需求只保留「官服」：其余 7 个资源集与渠道服相关内容已归档到
        // <workspace>/代存区（索引 README.md；接回步骤见 06-快速接入/恢复步骤.md）。
        // 要放开时把下面这段换成 06-快速接入/ClientTypes.还原片段.cs.txt 的片段 1 即可。
        InterfaceConfig? config = workspace?.Resources.Config;
        ResourceConfig? official = ConnectionSettingsDefaults.PickOfficialClient(config?.Resources ?? []);
        ClientTypes.Add(official is null
            ? new ConnectionChoice("base", "官服")
            : new ConnectionChoice(official.Name, string.IsNullOrWhiteSpace(official.Label) ? official.Name : official.Label!));

        // PlayCover（macOS）在 Windows 端没有对应控制器，过滤掉，避免留一个点不动的假选项
        foreach (ControllerConfig controller in config?.Controllers ?? [])
        {
            if (ConnectionSettingsDefaults.ResolveDeviceKind(controller.Name) is null)
            {
                continue;
            }

            Connections.Add(new ConnectionChoice(controller.Name, string.IsNullOrWhiteSpace(controller.Label)
                ? controller.Name
                : controller.Label!));
        }

        if (Connections.Count == 0)
        {
            Connections.Add(new ConnectionChoice("Win32", Strings.T("Code.StartGameSettingsViewModel.008", "桌面版（Windows）")));
        }

        // 截图 / 输入方式：值就是 MaaFramework 的方法名，括号里是给用户的中文说明
        foreach (string method in InstanceDefinition.Win32ScreencapMethods)
        {
            ScreencapMethods.Add(new ConnectionChoice(method, DescribeScreencap(method)));
        }

        foreach (string method in InstanceDefinition.Win32InputMethods)
        {
            MouseMethods.Add(new ConnectionChoice(method, DescribeInput(method)));
            KeyboardMethods.Add(new ConnectionChoice(method, DescribeInput(method)));
        }

        ConnectionSettings connection = workspace?.Configurations.Settings.Connection ?? new ConnectionSettings();
        _selectedClientType = Pick(ClientTypes, connection.ClientType, 0);
        _selectedConnection = Pick(Connections, connection.ConnectionPreset, Win32ControllerIndex());
        _selectedScreencap = Pick(ScreencapMethods, connection.ScreencapMethod, 0);
        _selectedMouse = Pick(MouseMethods, connection.InputMethod, 0);
        _selectedKeyboard = Pick(KeyboardMethods, connection.KeyboardMethod, 0);

        TestScreenshotCommand = new RelayCommand(_ => TestScreenshot(), _ => !_testing);
        _testResult = Strings.T("TasksView.StartGame.Fastest.Pending", "最快截图耗时: —");
    }

    public ObservableCollection<ConnectionChoice> ClientTypes { get; } = [];
    public ObservableCollection<ConnectionChoice> Connections { get; } = [];
    public ObservableCollection<ConnectionChoice> ScreencapMethods { get; } = [];
    public ObservableCollection<ConnectionChoice> MouseMethods { get; } = [];
    public ObservableCollection<ConnectionChoice> KeyboardMethods { get; } = [];

    public ConnectionChoice? SelectedClientType
    {
        get => _selectedClientType;
        set
        {
            if (SetProperty(ref _selectedClientType, value) && value is not null)
            {
                Save(s => s.ClientType = value.Value);
                ApplyToCurrent(clientType: value.Value, clientLabel: value.Label);
            }
        }
    }

    public ConnectionChoice? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            if (SetProperty(ref _selectedConnection, value) && value is not null)
            {
                Save(s => s.ConnectionPreset = value.Value);
                ApplyToCurrent(connectionPreset: value.Value);
            }
        }
    }

    public ConnectionChoice? SelectedScreencap
    {
        get => _selectedScreencap;
        set
        {
            if (SetProperty(ref _selectedScreencap, value) && value is not null)
            {
                Save(s => s.ScreencapMethod = value.Value);
                RefreshTestResult();
            }
        }
    }

    public ConnectionChoice? SelectedMouse
    {
        get => _selectedMouse;
        set
        {
            if (SetProperty(ref _selectedMouse, value) && value is not null)
            {
                Save(s => s.InputMethod = value.Value);
            }
        }
    }

    public ConnectionChoice? SelectedKeyboard
    {
        get => _selectedKeyboard;
        set
        {
            if (SetProperty(ref _selectedKeyboard, value) && value is not null)
            {
                Save(s => s.KeyboardMethod = value.Value);
            }
        }
    }

    public string TestResult
    {
        get => _testResult;
        private set => SetProperty(ref _testResult, value);
    }

    public ICommand TestScreenshotCommand { get; }

    /// <summary>截图测试：真跑一次当前实例的引擎截图并计时；没连上就给明确提示，不做假按钮。</summary>
    private void TestScreenshot()
    {
        if (_testing)
        {
            return;
        }

        _testing = true;
        (TestScreenshotCommand as RelayCommand)?.RaiseCanExecuteChanged();
        TestResult = Strings.T("TasksView.StartGame.Testing", "正在测试截图…");

        string method = _selectedScreencap?.Value ?? "FramePool";
        _ = Task.Run(() =>
        {
            string message;
            bool hasFastest = false;
            try
            {
                MaaYysEngine? engine = _workspace?.Current?.Engine;
                if (engine is null)
                {
                    message = Strings.T("TasksView.StartGame.Test.NoDevice", "未连接设备，请先在多实例页连接后再测试");
                }
                else
                {
                    var watch = Stopwatch.StartNew();
                    var frame = engine.Capture();
                    watch.Stop();
                    message = frame is null
                        ? Strings.T("TasksView.StartGame.Test.Failed", "截图失败，请检查连接与截图方式")
                        : string.Format(Strings.T("TasksView.StartGame.Fastest", "最快截图耗时: {0}ms ({1})"),
                            watch.ElapsedMilliseconds, method);
                    hasFastest = frame is not null;
                }
            }
            catch (Exception ex)
            {
                message = string.Format(Strings.T("TasksView.StartGame.Test.Error", "截图测试异常：{0}"), ex.Message);
            }

            Post(() =>
            {
                TestResult = message;
                _hasFastestResult = hasFastest;
                _testing = false;
                (TestScreenshotCommand as RelayCommand)?.RaiseCanExecuteChanged();
            });
        });
    }

    /// <summary>D3：语言切换时重取占位文案（已有实测耗时则保留历史结果）。</summary>
    protected override void OnLanguageChanged()
    {
        if (!_hasFastestResult)
        {
            TestResult = Strings.T("TasksView.StartGame.Fastest.Pending", "最快截图耗时: —");
        }

        base.OnLanguageChanged();
    }

    private void RefreshTestResult()
    {
        if (_hasFastestResult)
        {
            _hasFastestResult = false;
            TestResult = Strings.T("TasksView.StartGame.Fastest.Pending", "最快截图耗时: —");
        }
    }

    private void Post(Action action)
    {
        if (_uiContext is not null)
        {
            _uiContext.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    /// <summary>
    /// F1：选中后立即把选择落到当前实例并持久化，让「官服 / 连接配置」不再是只记住不生效的选项。
    /// 新建实例默认值由 <see cref="InstanceWorkspace.Add"/> 走同一套
    /// <see cref="ConnectionSettingsDefaults"/> 规则处理。
    /// </summary>
    private void ApplyToCurrent(string? clientType = null, string? connectionPreset = null, string? clientLabel = null)
    {
        InstanceWorkspace? workspace = _workspace;
        InstanceViewModel? current = workspace?.Current;
        if (workspace is null || current is null)
        {
            return;
        }

        // 收敛判定：客户端类型只允许「官服」，且这个名字必须真的能在资源清单里解析到
        string? officialName = ConnectionSettingsDefaults
            .PickOfficialClient(workspace.Resources.Config?.Resources ?? [])?.Name;

        var changed = ConnectionSettingsDefaults.ApplySelection(
            current.Definition,
            clientType,
            connectionPreset,
            name => string.Equals(name, officialName, StringComparison.Ordinal)
                    && workspace.Resources.Resolve(name) is not null);

        if (changed.Count == 0)
        {
            return;
        }

        current.NotifyDefinitionChanged();
        workspace.Store.Save();

        if (changed.Contains(nameof(InstanceDefinition.ResourceName)) && clientType is not null)
        {
            if (current.State == InstanceState.Connected)
            {
                _ = SwitchCurrentResourceAsync(workspace, current, clientType, clientLabel ?? clientType);
            }
            else
            {
                workspace.Notifier.ShowToast(Strings.T("Code.StartGameSettingsViewModel.001", "客户端类型已生效"), Strings.T("Code.StartGameSettingsViewModel.002", "当前实例定义已更新，下次连接加载「官服」资源集"));
            }
        }

        if (changed.Contains(nameof(InstanceDefinition.DeviceKind)))
        {
            ApplyControllerChange(workspace, current);
        }
    }

    /// <summary>已连接时做不重连的资源集热切换（P2.5 现成能力）。</summary>
    private async Task SwitchCurrentResourceAsync(
        InstanceWorkspace workspace,
        InstanceViewModel current,
        string clientType,
        string label)
    {
        (bool success, string message) = await current.SwitchResourceAsync(clientType).ConfigureAwait(true);
        Post(() => workspace.Notifier.ShowToast(
            success ? Strings.T("Code.StartGameSettingsViewModel.001", "客户端类型已生效") : "资源集切换失败",
            success ? string.Format(Strings.T("Code.StartGameSettingsViewModel.009", "当前实例已切换到「{0}」"), label) : message));
    }

    /// <summary>
    /// 控制器类型变了必须重建连接：空闲时立即断开重连；正在跑任务时不打断，
    /// 定义已经持久化，任务结束后重连即生效。
    /// </summary>
    private void ApplyControllerChange(InstanceWorkspace workspace, InstanceViewModel current)
    {
        if (current.State != InstanceState.Connected)
        {
            workspace.Notifier.ShowToast(Strings.T("Code.StartGameSettingsViewModel.003", "连接配置已生效"), Strings.T("Code.StartGameSettingsViewModel.004", "当前实例定义已更新，下次连接使用新的控制器类型"));
            return;
        }

        if (workspace.Runner.IsBusy)
        {
            workspace.Notifier.ShowToast(Strings.T("Code.StartGameSettingsViewModel.005", "连接配置已保存"), Strings.T("Code.StartGameSettingsViewModel.006", "任务运行中，为避免打断，新的控制器类型将在下次连接时生效"));
            return;
        }

        current.DisconnectCommand.Execute(null);
        current.ConnectCommand.Execute(null);
        workspace.Notifier.ShowToast(Strings.T("Code.StartGameSettingsViewModel.003", "连接配置已生效"), Strings.T("Code.StartGameSettingsViewModel.007", "当前实例已按新的控制器类型重新连接"));
    }

    private void Save(Action<ConnectionSettings> mutate)
    {
        if (_workspace is null)
        {
            // 设计器 / 单测没有工作区：改内存里的临时对象即可，不落盘
            mutate(new ConnectionSettings());
            return;
        }

        AppSettings settings = _workspace.Configurations.Settings;
        mutate(settings.Connection);
        _workspace.Configurations.UpdateSettings(settings);
        _workspace.NotifySettingsChanged();
    }

    private int Win32ControllerIndex()
    {
        int index = Connections.ToList().FindIndex(c => string.Equals(c.Value, "Win32", StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : 0;
    }

    private static ConnectionChoice Pick(ObservableCollection<ConnectionChoice> items, string value, int fallback)
    {
        int index = -1;
        if (!string.IsNullOrWhiteSpace(value))
        {
            index = items.ToList().FindIndex(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase));
        }

        return items[index >= 0 ? index : Math.Clamp(fallback, 0, items.Count - 1)];
    }

    private static string DescribeScreencap(string method) => method switch
    {
        "FramePool" => Strings.T("Code.StartGameSettingsViewModel.010", "FramePool（前台，最快）"),
        "PrintWindow" => Strings.T("Code.StartGameSettingsViewModel.011", "PrintWindow（后台，稳定，可靠）"),
        "GDI" => Strings.T("Code.StartGameSettingsViewModel.012", "GDI（兼容，较慢）"),
        "DXGI_DesktopDup" => Strings.T("Code.StartGameSettingsViewModel.013", "DXGI 桌面复制（高性能）"),
        "DXGI_DesktopDup_Window" => Strings.T("Code.StartGameSettingsViewModel.014", "DXGI 窗口复制（后台）"),
        _ => method,
    };

    private static string DescribeInput(string method) => method switch
    {
        "SendMessage" => Strings.T("Code.StartGameSettingsViewModel.015", "SendMessage（后台，稳定）"),
        "PostMessage" => Strings.T("Code.StartGameSettingsViewModel.016", "PostMessage（后台，异步）"),
        "PostMessageWithCursorPos" => Strings.T("Code.StartGameSettingsViewModel.017", "PostMessage（后台，带光标位置）"),
        "Seize" => Strings.T("Code.StartGameSettingsViewModel.018", "Seize（前台，完全抢鼠标）"),
        "LegacyEvent" => Strings.T("Code.StartGameSettingsViewModel.019", "LegacyEvent（兼容旧版）"),
        _ => method,
    };
}
