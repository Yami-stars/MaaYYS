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
/// 这里全部接真实数据 —— 前两项来自 interface.json 的 resource[]/controller[]，
/// 后三项直接读写 <see cref="ConnectionSettings"/>（与「设置 → 连接」页同一份，改完立即落盘）。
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

    public StartGameSettingsViewModel(InstanceWorkspace? workspace)
    {
        _workspace = workspace;
        _uiContext = SynchronizationContext.Current;

        // 客户端类型 / 连接配置：来自当前加载的 interface.json（没加载到就给一组可读兜底）
        InterfaceConfig? config = workspace?.Resources.Config;
        foreach (ResourceConfig resource in config?.Resources ?? [])
        {
            ClientTypes.Add(new ConnectionChoice(resource.Name, string.IsNullOrWhiteSpace(resource.Label)
                ? resource.Name
                : resource.Label!));
        }

        if (ClientTypes.Count == 0)
        {
            ClientTypes.Add(new ConnectionChoice("base", "官服"));
        }

        foreach (ControllerConfig controller in config?.Controllers ?? [])
        {
            Connections.Add(new ConnectionChoice(controller.Name, string.IsNullOrWhiteSpace(controller.Label)
                ? controller.Name
                : controller.Label!));
        }

        if (Connections.Count == 0)
        {
            Connections.Add(new ConnectionChoice("Win32", "桌面版（Windows）"));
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
                }
            }
            catch (Exception ex)
            {
                message = string.Format(Strings.T("TasksView.StartGame.Test.Error", "截图测试异常：{0}"), ex.Message);
            }

            Post(() =>
            {
                TestResult = message;
                _testing = false;
                (TestScreenshotCommand as RelayCommand)?.RaiseCanExecuteChanged();
            });
        });
    }

    private void RefreshTestResult()
    {
        if (_testResult.StartsWith("最快截图耗时:", StringComparison.Ordinal)
            || _testResult.StartsWith("Fastest", StringComparison.Ordinal))
        {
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
        "FramePool" => "FramePool（前台，最快）",
        "PrintWindow" => "PrintWindow（后台，稳定，可靠）",
        "GDI" => "GDI（兼容，较慢）",
        "DXGI_DesktopDup" => "DXGI 桌面复制（高性能）",
        "DXGI_DesktopDup_Window" => "DXGI 窗口复制（后台）",
        _ => method,
    };

    private static string DescribeInput(string method) => method switch
    {
        "SendMessage" => "SendMessage（后台，稳定）",
        "PostMessage" => "PostMessage（后台，异步）",
        "PostMessageWithCursorPos" => "PostMessage（后台，带光标位置）",
        "Seize" => "Seize（前台，完全抢鼠标）",
        "LegacyEvent" => "LegacyEvent（兼容旧版）",
        _ => method,
    };
}
