using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 连接设置面板里的一格下拉项：Value 写进配置，Label 是展示文字。
/// <para>
/// U3 起 Label 分成两种来源：资源集 / 控制器的名字来自 interface.json（用户资源数据，
/// 任何语言下都原样显示），截图 / 输入方法的说明是字典文案（<c>SendMessage（后台，稳定）</c>）。
/// 后者若在构造时就把 <c>Strings.T</c> 的结果存成字符串，语言切换后不会重取 ——
/// 英文界面里标签已经是 Screenshot method，值还挂着中文说明。
/// 所以本地化条目走 <see cref="Localized"/>，展示时现算 <see cref="Label"/>，
/// 语言切换由 VM 调 <see cref="Refresh"/> 发通知，XAML 绑 <c>Label</c> 即可刷新。
/// </para>
/// </summary>
public sealed class ConnectionChoice : INotifyPropertyChanged
{
    private readonly Func<string> _labelFactory;

    private ConnectionChoice(string value, Func<string> labelFactory)
    {
        Value = value;
        _labelFactory = labelFactory;
    }

    /// <summary>与语言无关的名字：资源集 / 控制器的 Label，属于用户资源配置而非界面文案。</summary>
    public static ConnectionChoice Literal(string value, string label)
        => new(value, () => label);

    /// <summary>字典文案：截图 / 输入方式的说明，切语言要重取。</summary>
    public static ConnectionChoice Localized(string value, string key, string fallback)
        => new(value, () => Strings.T(key, fallback));

    public string Value { get; }

    public string Label => _labelFactory();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>语言切换后调用：让绑定到 <see cref="Label"/> 的显示重新取值。</summary>
    public void Refresh()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));

    /// <summary>
    /// P6.41：全局 ComboBox 是自绘模板（App.xaml 里 SelectionBoxItem 直接进 ContentPresenter），
    /// DisplayMemberPath 在这套模板上不生效，没有 ItemTemplate 的场合会退回 ToString()。
    /// 这里直接返回 Label，保证两种路径都显示说明，而不是类型全名。
    /// </summary>
    public override string ToString() => Label;
}

/// <summary>
/// 账号管理里的一行：持有配置条目引用，改名字/区服即时写回并落盘。
/// <para>用回调把修改/删除交回 <see cref="StartGameSettingsViewModel"/>，行本身不碰配置存储。</para>
/// </summary>
public sealed class AccountItemViewModel : ViewModelBase
{
    private readonly Action<string, string, string> _onChanged;
    private string _name;
    private string _server;

    /// <summary>
    /// 只持有 Id 与两个字段值，不持有 <see cref="AccountEntry"/> 引用 ——
    /// 落盘时 <c>ConfigurationStore.UpdateSettings</c> 会把列表里的条目深拷贝替换掉，
    /// 继续拿着旧引用改就成了「改了没保存」。回写统一按 Id 在配置里定位。
    /// </summary>
    public AccountItemViewModel(
        string id,
        string name,
        string server,
        Action<string, string, string> onChanged,
        IReadOnlyList<string> namePresets)
    {
        Id = id ?? string.Empty;
        _name = name ?? string.Empty;
        _server = server ?? string.Empty;
        _onChanged = onChanged;
        NamePresets = namePresets;

        // 区服有 160+ 个，直接铺进下拉太长；用 CollectionView 过滤（不换 ItemsSource，
        // 换 ItemsSource 会让可编辑 ComboBox 把输入中的文字清掉）。
        ServerView = new ListCollectionView(new List<string>(OnmyojiServerCatalog.Servers));
    }

    public string Id { get; }

    public IReadOnlyList<string> NamePresets { get; private set; }

    /// <summary>设置页改了备注后换一份新快照：共享同一个 ObservableCollection 会让多个
    /// ComboBox 的默认 CollectionView 把候选重复渲染（踩过这个坑），所以每行拿独立快照。</summary>
    public void UpdateNamePresets(IReadOnlyList<string> presets)
    {
        NamePresets = presets;
        OnPropertyChanged(nameof(NamePresets));
    }

    /// <summary>区服下拉的数据源（带过滤）。</summary>
    public ICollectionView ServerView { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _onChanged(Id, _name, _server);
            }
        }
    }

    public string Server
    {
        get => _server;
        set
        {
            if (!SetProperty(ref _server, value ?? string.Empty))
            {
                return;
            }

            ApplyServerFilter();
            _onChanged(Id, _name, _server);
        }
    }

    /// <summary>
    /// 按当前输入过滤区服候选：输入「晴」只剩「晴空日和」。
    /// 完全匹配（用户刚好选中/填完一个区服）时恢复全量，方便下次再展开。
    /// <para>
    /// 下拉的展开不在这里做 —— 见 <c>EditableComboBoxAssist</c>，ComboBox 自己对下拉开关更敏感。
    /// </para>
    /// </summary>
    private void ApplyServerFilter()
    {
        string query = (_server ?? string.Empty).Trim();
        bool exact = OnmyojiServerCatalog.IsExact(query);

        ServerView.Filter = query.Length == 0 || exact
            ? null
            : item => item is string server
                      && server.Contains(query, StringComparison.OrdinalIgnoreCase);
        ServerView.Refresh();
    }
}

/// <summary>
/// 「打开游戏」任务的常规设置面板（P6.41，对齐 MAA「开始唤醒」的常规设置）。
/// <para>
/// MAA 把连接相关的全局选项放在这个任务下，标题写明「以下选项为多任务共用」：
/// 截图方式 / 鼠标输入 / 键盘输入 / 截图测试 / 最快截图耗时。
/// 这三项直接读写 <see cref="ConnectionSettings"/>（与「设置 → 连接」页同一份，改完立即落盘）。
/// </para>
/// <para>
/// 2026-11-18 起「客户端类型 / 连接配置」两个下拉已从 UI 删除（渠道服归档、客户端固定官服、
/// 连接实际只有 Win32/ADB 且由多实例页管理），改为一段连接须知提示语（<c>TasksView.StartGame.Notice</c>）。
/// 但 <see cref="SelectedClientType"/> / <see cref="SelectedConnection"/> 及两个集合仍保留：
/// 它们承载配置里 clientType / connectionPreset 的默认取值，供 F1 的实例默认值与新实例创建使用，
/// 只是不再有界面入口去改（构造时按配置 Pick 出默认值，不触发 ApplyToCurrent）。
/// </para>
/// </summary>
public sealed class StartGameSettingsViewModel : ViewModelBase
{
    private readonly InstanceWorkspace? _workspace;
    private readonly SynchronizationContext? _uiContext;
    private DispatcherTimer? _saveTimer;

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
            ? ConnectionChoice.Literal("base", "官服")
            : ConnectionChoice.Literal(official.Name, string.IsNullOrWhiteSpace(official.Label) ? official.Name : official.Label!));

        // PlayCover（macOS）在 Windows 端没有对应控制器，过滤掉，避免留一个点不动的假选项
        foreach (ControllerConfig controller in config?.Controllers ?? [])
        {
            if (ConnectionSettingsDefaults.ResolveDeviceKind(controller.Name) is null)
            {
                continue;
            }

            Connections.Add(ConnectionChoice.Literal(controller.Name, string.IsNullOrWhiteSpace(controller.Label)
                ? controller.Name
                : controller.Label!));
        }

        if (Connections.Count == 0)
        {
            Connections.Add(ConnectionChoice.Localized("Win32", "Code.StartGameSettingsViewModel.008", "桌面版（Windows）"));
        }

        // 截图 / 输入方式：值就是 MaaFramework 的方法名，括号里是给用户的说明（字典文案，随语言变）
        foreach (string method in InstanceDefinition.Win32ScreencapMethods)
        {
            ScreencapMethods.Add(CreateScreencap(method));
        }

        foreach (string method in InstanceDefinition.Win32InputMethods)
        {
            MouseMethods.Add(CreateInput(method));
            KeyboardMethods.Add(CreateInput(method));
        }

        ConnectionSettings connection = workspace?.Configurations.Settings.Connection ?? new ConnectionSettings();
        _selectedClientType = Pick(ClientTypes, connection.ClientType, 0);
        _selectedConnection = Pick(Connections, connection.ConnectionPreset, Win32ControllerIndex());
        _selectedScreencap = Pick(ScreencapMethods, connection.ScreencapMethod, 0);
        _selectedMouse = Pick(MouseMethods, connection.InputMethod, 0);
        _selectedKeyboard = Pick(KeyboardMethods, connection.KeyboardMethod, 0);

        TestScreenshotCommand = new RelayCommand(_ => TestScreenshot(), _ => !_testing);
        _testResult = Strings.T("TasksView.StartGame.Fastest.Pending", "最快截图耗时: —");

        // 账号管理：从配置加载已有账号；命令走同一份配置并即时落盘
        foreach (AccountEntry entry in workspace?.Configurations.Settings.Accounts.Accounts ?? [])
        {
            Accounts.Add(CreateAccountRow(entry));
        }

        AddFirstAccountCommand = new RelayCommand(_ => AddAccount(asMain: true));
        AddAccountCommand = new RelayCommand(_ => AddAccount(asMain: false));
        OpenManageAccountsCommand = new RelayCommand(_ => OpenManageAccounts());

        // 「设置 → 高级设置 → 账号管理」里改了备注（=账户名称），这里要实时同步到下拉候选
        RefreshAccountNameChoices();
        if (_workspace is not null)
        {
            _workspace.SettingsChanged += OnSettingsChanged;
        }
    }

    /// <summary>设置页保存后重算账户名称候选（用户随手改的备注也要进「打开游戏」下拉）。</summary>
    private void OnSettingsChanged(object? sender, EventArgs e) => RefreshAccountNameChoices();

    /// <summary>候选 = 账号条目里填过的备注 + 内置预设，按引用共享，Rows 里的下拉会跟着刷新。</summary>
    private void RefreshAccountNameChoices()
    {
        List<string> wanted = [];
        foreach (AccountEntry entry in _workspace?.Configurations.Settings.Accounts.Accounts ?? [])
        {
            if (!string.IsNullOrWhiteSpace(entry.Name) && !wanted.Contains(entry.Name))
            {
                wanted.Add(entry.Name);
            }
        }

        foreach (string preset in AccountSettings.NamePresets)
        {
            if (!wanted.Contains(preset))
            {
                wanted.Add(preset);
            }
        }

        if (_nameSnapshot is not null && _nameSnapshot.SequenceEqual(wanted))
        {
            return;
        }

        // 每行一份独立 List：AllRows 共用集合 → 弹出列表候选重复（之前在定时页踩过）
        _nameSnapshot = [.. wanted];
        foreach (AccountItemViewModel row in Accounts)
        {
            row.UpdateNamePresets(_nameSnapshot);
        }
    }

    private IReadOnlyList<string>? _nameSnapshot;

    /// <summary>供任务页释放时退订设置广播。</summary>
    public void Dispose()
    {
        if (_workspace is not null)
        {
            _workspace.SettingsChanged -= OnSettingsChanged;
        }
    }

    /// <summary>弹管理账号对话框：界面注入实现。结构变化由对话框实时回调重建行，关窗再兜底刷一次。</summary>
    private void OpenManageAccounts()
    {
        if (_workspace is null || ManageAccountsPrompt is null)
        {
            return;
        }

        AccountSettings accounts = _workspace.Configurations.Settings.Accounts;
        // 第三个参数是「结构变了」回调：删除/设主号当场重建主界面账号行，不用等关闭窗口。
        ManageAccountsPrompt(accounts, SaveAccounts, ReloadAccountRows);
        ReloadAccountRows();
    }

    /// <summary>把配置条目包成行 VM；行内改名/改区服按 Id 回写并落盘。</summary>
    private AccountItemViewModel CreateAccountRow(AccountEntry entry)
        => new(entry.Id, entry.Name, entry.Server, SaveAccountField, AccountNameChoices);

    /// <summary>按 Id 把行里的账户名/区服写回配置再落盘（条目可能已被深拷贝替换，不能持引用）。</summary>
    private void SaveAccountField(string id, string name, string server)
    {
        if (_workspace is null)
        {
            return;
        }

        AccountSettings accounts = _workspace.Configurations.Settings.Accounts;
        AccountEntry? target = accounts.Accounts
            .FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (target is null)
        {
            return;
        }

        target.Name = name ?? string.Empty;
        target.Server = server ?? string.Empty;

        // 区服是边输入边落盘的（过滤要实时看得到），每敲一个字就写一遍配置太重，
        // 合并成一次延迟写入；结构性变更（增删、设主号）仍走立即保存。
        ScheduleSaveAccounts();
    }

    /// <summary>合并连续输入：400ms 内的多次改动只落盘一次。</summary>
    private void ScheduleSaveAccounts()
    {
        if (_workspace is null)
        {
            return;
        }

        _saveTimer ??= CreateSaveTimer();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private DispatcherTimer CreateSaveTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            SaveAccounts();
        };
        return timer;
    }

    /// <summary>新增账号并落盘；asMain 表示这是「添加主号」的第一个账号。</summary>
    private void AddAccount(bool asMain)
    {
        AccountSettings accounts = _workspace?.Configurations.Settings.Accounts ?? new AccountSettings();
        AccountEntry entry = accounts.Add(asMain: asMain);
        if (_workspace is null)
        {
            // 设计器/单测无工作区：仅在内存里加一行，不落盘
            Accounts.Add(CreateAccountRow(entry));
        }
        else
        {
            SaveAccounts();
            ReloadAccountRows();
        }

        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(NoAccounts));
    }

    /// <summary>管理对话框改过（删除 / 设主号）后由界面调用，重建行列表。</summary>
    public void ReloadAccountRows()
    {
        Accounts.Clear();
        foreach (AccountEntry entry in _workspace?.Configurations.Settings.Accounts.Accounts ?? [])
        {
            Accounts.Add(CreateAccountRow(entry));
        }

        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(NoAccounts));
    }

    public ObservableCollection<ConnectionChoice> ClientTypes { get; } = [];
    public ObservableCollection<ConnectionChoice> Connections { get; } = [];
    public ObservableCollection<ConnectionChoice> ScreencapMethods { get; } = [];
    public ObservableCollection<ConnectionChoice> MouseMethods { get; } = [];
    public ObservableCollection<ConnectionChoice> KeyboardMethods { get; } = [];

    // ---- 账号管理（打开游戏 → 高级设置）----

    /// <summary>账号行（首次为空 → 界面显示「添加主号」）。</summary>
    public ObservableCollection<AccountItemViewModel> Accounts { get; } = [];

    public bool HasAccounts => Accounts.Count > 0;

    public bool NoAccounts => Accounts.Count == 0;

    /// <summary>账户名称候选：账号备注 + 内置预设，由 <see cref="RefreshAccountNameChoices"/> 维护。</summary>
    public IReadOnlyList<string> AccountNameChoices => _nameSnapshot ?? [];

    public IReadOnlyList<string> ServerPresets => AccountSettings.ServerPresets;

    /// <summary>
    /// 打开「管理账号」对话框（删除 / 设主号），由界面注入实现。
    /// 参数：账号设置引用、改动后落盘的回调、**结构变化后重建账号行**的回调。
    /// 最后一个让主界面在删除/设主号时当场更新，而不是等用户关掉对话框。
    /// </summary>
    public System.Action<AccountSettings, System.Action, System.Action>? ManageAccountsPrompt { get; set; }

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

    /// <summary>首次添加主号（空列表时的按钮）。</summary>
    public ICommand AddFirstAccountCommand { get; }

    /// <summary>在末尾新增账号（最后一条下方按钮）。</summary>
    public ICommand AddAccountCommand { get; }

    /// <summary>打开「管理账号」对话框（删除 / 设主号）。</summary>
    public ICommand OpenManageAccountsCommand { get; }

    /// <summary>把账号列表的当前状态落盘（行 VM 修改后回调）。</summary>
    private void SaveAccounts()
    {
        if (_workspace is null)
        {
            return;
        }

        // 立即落盘时就别再让合并计时器再写一遍
        _saveTimer?.Stop();

        AppSettings settings = _workspace.Configurations.Settings;
        settings.Accounts.Sanitize();
        _workspace.Configurations.UpdateSettings(settings);
        _workspace.NotifySettingsChanged();
    }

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
                MaaYYSEngine? engine = _workspace?.Current?.Engine;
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

        // U3：截图 / 输入方式的说明是字典文案，构造时取值会在英文界面留下中文，这里逐条重取。
        // 资源集 / 控制器的名字走 Literal，Refresh 是空操作（它们不随语言变）。
        foreach (ConnectionChoice choice in ScreencapMethods)
        {
            choice.Refresh();
        }

        foreach (ConnectionChoice choice in MouseMethods)
        {
            choice.Refresh();
        }

        foreach (ConnectionChoice choice in KeyboardMethods)
        {
            choice.Refresh();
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

    private static ConnectionChoice CreateScreencap(string method) => method switch
    {
        "FramePool" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.010", "FramePool（前台，最快）"),
        "PrintWindow" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.011", "PrintWindow（后台，稳定，可靠）"),
        "GDI" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.012", "GDI（兼容，较慢）"),
        "DXGI_DesktopDup" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.013", "DXGI 桌面复制（高性能）"),
        "DXGI_DesktopDup_Window" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.014", "DXGI 窗口复制（后台）"),
        _ => ConnectionChoice.Literal(method, method),
    };

    private static ConnectionChoice CreateInput(string method) => method switch
    {
        "SendMessage" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.015", "SendMessage（后台，稳定）"),
        "PostMessage" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.016", "PostMessage（后台，异步）"),
        "PostMessageWithCursorPos" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.017", "PostMessage（后台，带光标位置）"),
        "Seize" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.018", "Seize（前台，完全抢鼠标）"),
        "LegacyEvent" => ConnectionChoice.Localized(method, "Code.StartGameSettingsViewModel.019", "LegacyEvent（兼容旧版）"),
        _ => ConnectionChoice.Literal(method, method),
    };
}
