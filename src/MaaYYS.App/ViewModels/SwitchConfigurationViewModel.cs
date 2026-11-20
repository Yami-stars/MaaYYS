using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 设置页「切换配置」（全局配置，排在第一项）：上方下拉切换配置组，
/// 下方输入名字 + 添加，把**当前一键长草里的任务与选项**整体另存成新配置组。
/// <para>
/// 这里不自己维护任务数据：配置组本身就是任务列表与选项的落点（每次改动都已写进
/// <see cref="ConfigurationStore"/>），所以「保存当前」= 以当前组为源做一次
/// <see cref="ConfigurationStore.DuplicateAs"/>，切过去即可看到同一份内容。
/// </para>
/// </summary>
public sealed class SwitchConfigurationViewModel : SettingsSectionViewModel
{
    /// <summary>刷新下拉时暂停回写，避免重建列表的过程中误触发切换。</summary>
    private bool _loading;

    private string _selectedConfiguration = string.Empty;
    private string _newConfigurationName = string.Empty;

    public SwitchConfigurationViewModel()
        : this(null)
    {
    }

    public SwitchConfigurationViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        AddConfigurationCommand = new RelayCommand(_ => AddConfiguration(), _ => Workspace is not null);
        DeleteConfigurationCommand = new RelayCommand(p => DeleteConfiguration(p as string));

        if (workspace is not null)
        {
            workspace.Configurations.Changed += OnStoreChanged;
        }

        Refresh(Workspace?.Configurations.Current);
    }

    /// <summary>全部配置组名（下拉项，顺序与配置文件一致）。</summary>
    public ObservableCollection<string> Configurations { get; } = [];

    /// <summary>「添加」按钮：把当前配置另存为输入框里的名字。</summary>
    public ICommand AddConfigurationCommand { get; }

    /// <summary>下拉项里的垃圾桶：删除该配置组。</summary>
    public ICommand DeleteConfigurationCommand { get; }

    /// <summary>当前选中的配置组，改动即切换（写回 <c>Current</c> 指针）。</summary>
    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set
        {
            if (!SetProperty(ref _selectedConfiguration, value ?? string.Empty) || _loading || Workspace is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (Workspace.Configurations.SetCurrent(value))
            {
                // 卡片里不再写「已切换到…」这种小字：下拉本身显示的就是结果，留痕进日志即可
                Message = string.Empty;
                Log(string.Format(
                    Strings.T("Code.SwitchConfigurationViewModel.003", "已切换到配置组「{0}」"), value));
            }
        }
    }

    /// <summary>新配置组的名字（输入框）。</summary>
    public string NewConfigurationName
    {
        get => _newConfigurationName;
        set => SetProperty(ref _newConfigurationName, value ?? string.Empty);
    }

    /// <summary>把当前配置的组织结构与任务选项整体另存成新组，并切过去。</summary>
    public void AddConfiguration()
    {
        if (Workspace is null)
        {
            return;
        }

        string name = (NewConfigurationName ?? string.Empty).Trim();
        bool autoNamed = name.Length == 0;

        // 输入框空着就按当前时间起名（26/11/20 22:45:28），省得用户先想名字。
        // 「一个时刻」只取一次：名字里的时分秒和 Toast 第二行必须一致，否则会差 1 秒。
        DateTime stamp = DateTime.Now;
        if (autoNamed)
        {
            name = stamp.ToString("yy/MM/dd HH:mm:ss");
        }

        if (name.Length > TaskConfiguration.MaxNameLength)
        {
            Fail(string.Format(
                Strings.T("Code.SwitchConfigurationViewModel.005", "配置名称不能超过 {0} 个字符"),
                TaskConfiguration.MaxNameLength));
            return;
        }

        // 手打的名字撞名要报错；自动生成的时间名撞名交给 store 去重（追加编号）
        if (!autoNamed && Workspace.Configurations.Find(name) is not null)
        {
            Fail(string.Format(
                Strings.T("Code.SwitchConfigurationViewModel.006", "已存在同名配置组「{0}」，请换一个名字"), name));
            return;
        }

        TaskConfiguration? source = Workspace.Configurations.CurrentConfiguration;
        TaskConfiguration? created = Workspace.Configurations.DuplicateAs(source?.Name ?? string.Empty, name);
        if (created is null)
        {
            Fail(Strings.T("Code.SwitchConfigurationViewModel.007", "保存失败：当前没有可复制的配置组"));
            return;
        }

        NewConfigurationName = string.Empty;
        Refresh(created.Name);

        // 成功不再往卡片里写一行字：结果由右上角 Toast 承担，卡片高度保持稳定
        Message = string.Empty;
        Log(string.Format(
            Strings.T("Code.SwitchConfigurationViewModel.008", "已保存为「{0}」并切换到该配置"), created.Name));

        // 右上角轻提示（照参考图：标题写结果，第二行是这一刻的时间）
        Workspace.Notifier.ShowToast(
            string.Format(Strings.T("Code.SwitchConfigurationViewModel.012", "配置 <{0}> 添加成功"), created.Name),
            stamp.ToString("yyyy/MM/dd HH:mm:ss"));
    }

    /// <summary>删除一个配置组（下拉项垃圾桶调用）。</summary>
    public void DeleteConfiguration(string? name)
    {
        if (Workspace is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (Workspace.Configurations.Configurations.Count <= 1)
        {
            Fail(Strings.T("Code.SwitchConfigurationViewModel.009", "至少要保留一个配置组"));
            return;
        }

        if (!Workspace.Configurations.Remove(name, out string? error))
        {
            Fail(string.Format(Strings.T("Code.SwitchConfigurationViewModel.010", "删除失败：{0}"), error));
            return;
        }

        // 定时计划指向它的条目回落到当前组，实例绑定一并清掉，避免指向不存在的组
        Workspace.Configurations.RetargetTimers(name, Workspace.Configurations.Current);
        Workspace.DetachConfiguration(name);

        Refresh(Workspace.Configurations.Current);
        Message = string.Empty;
        Log(string.Format(Strings.T("Code.SwitchConfigurationViewModel.011", "已删除配置组「{0}」"), name),
            MaaYYS.Engine.Logging.LogLevel.Warn);
    }

    /// <summary>
    /// 失败提示：卡片里不再画提示文字，统一弹右上角 Toast（失败也用同一套样式）。
    /// </summary>
    private void Fail(string message)
    {
        Message = message;
        Log(message, MaaYYS.Engine.Logging.LogLevel.Warn);
        Workspace?.Notifier.ShowToast(message, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"));
    }

    private void Refresh(string? select)
    {
        _loading = true;
        try
        {
            Configurations.Clear();

            if (Workspace is not null)
            {
                foreach (TaskConfiguration group in Workspace.Configurations.Configurations)
                {
                    Configurations.Add(group.Name);
                }

                string target = SelectName(select);
                _selectedConfiguration = target;
                OnPropertyChanged(nameof(SelectedConfiguration));
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private string SelectName(string? wanted)
    {
        if (!string.IsNullOrWhiteSpace(wanted) && Configurations.Contains(wanted))
        {
            return wanted;
        }

        return Configurations.FirstOrDefault() ?? string.Empty;
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        // 任何来源的改动（本页增删、实例页改名、切 Current）都让下拉重新对齐
        Refresh(Workspace?.Configurations.Current);
    }
}
