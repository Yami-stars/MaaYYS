using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// MVVM 基类：统一属性变更通知。P2.1 引入，供 P5/P6 各 ViewModel 复用。
/// <para>
/// D3：语言切换时统一让所有存活的 VM 重新取值一次。XAML 侧的 <c>{l10n:Loc}</c> 自己订阅
/// <see cref="Strings.LanguageChanged"/>，但 C# 侧的状态文字、动态选项、下拉项没有这个机制 ——
/// 以前只有 4 个 VM 手动订阅，其余切到英文后仍停在中文，界面会长期中英混排。
/// </para>
/// <para>
/// 订阅挂在<b>静态</b>事件上，所以用弱引用表持有 VM：强引用会让每一个打开过的页面都活到
/// 进程结束。这里只发一次「全部属性变了」的通知，不重建 VM、不碰集合，队列滚动位置与
/// 运行状态关联都不会丢。
/// </para>
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    private static readonly object Sync = new();
    private static readonly List<WeakReference<ViewModelBase>> Instances = [];

    static ViewModelBase() => Strings.LanguageChanged += OnLanguageChanged;

    protected ViewModelBase()
    {
        lock (Sync)
        {
            Instances.Add(new WeakReference<ViewModelBase>(this));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>语言切换时的刷新动作。子类需要重算缓存型文案时可覆盖。</summary>
    protected virtual void OnLanguageChanged() => OnPropertyChanged(string.Empty);

    private static void OnLanguageChanged(object? sender, EventArgs e)
    {
        ViewModelBase[] alive;
        lock (Sync)
        {
            Instances.RemoveAll(reference => !reference.TryGetTarget(out _));
            var snapshot = new List<ViewModelBase>(Instances.Count);
            foreach (WeakReference<ViewModelBase> reference in Instances)
            {
                if (reference.TryGetTarget(out ViewModelBase? vm))
                {
                    snapshot.Add(vm);
                }
            }

            alive = [.. snapshot];
        }

        // 语言设置页在 UI 线程触发，但不假设一定如此：跨线程时整批 marshal 回 UI 线程
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => RefreshAll(alive)));
            return;
        }

        RefreshAll(alive);
    }

    private static void RefreshAll(IEnumerable<ViewModelBase> targets)
    {
        foreach (ViewModelBase vm in targets)
        {
            vm.OnLanguageChanged();
        }
    }
}
