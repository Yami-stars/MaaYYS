using System;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Localization;

/// <summary>
/// XAML 里取文案：<c>Text="{l10n:Loc MainWindow.TitleBar.Theme}"</c>。
/// <para>
/// 为什么不用 <c>{x:Static}</c> 读 resx：那样语言只能在启动时定一次，切换语言必须重启程序。
/// 这里自己实现一个会「重取值」的标记扩展 —— 切换语言时它把新值写回目标属性，
/// 界面当场变，与主题切换的手感一致（主题那套是 <c>DynamicResource</c> 天生支持，
/// 文案没有对应的内置机制，所以自己写一个）。
/// </para>
/// <para>
/// 目标用 <see cref="WeakReference{T}"/> 持有：监听挂在 <c>Strings.LanguageChanged</c>
/// 这个静态事件上，强引用会让每一个加载过的界面元素都活到程序结束。目标已被回收时
/// 顺手退订自己，不留悬挂监听。
/// </para>
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension(string key)
    {
        Key = key;
    }

    /// <summary>文案键（形如 <c>文件名.元素.属性</c>）。</summary>
    [ConstructorArgument("key")]
    public string Key { get; set; }

    public override object? ProvideValue(IServiceProvider serviceProvider)
    {
        if (string.IsNullOrEmpty(Key))
        {
            return string.Empty;
        }

        // 能拿到「要写到哪个对象的哪个属性」时，顺手挂上语言变更监听：
        // 之后切换语言，这个值会自己更新。
        if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget target
            && target.TargetObject is DependencyObject element
            && target.TargetProperty is DependencyProperty property)
        {
            // 模板里的元素每次实例化都会走一遍这里，监听挂在模板元素上会随模板一起回收
            _ = new LocUpdater(element, property, Key);
        }

        return Strings.T(Key);
    }

    /// <summary>把「语言变了 → 重新取值 → 写回属性」这件事挂在静态事件上。</summary>
    private sealed class LocUpdater
    {
        private readonly WeakReference<DependencyObject> _target;
        private readonly DependencyProperty _property;
        private readonly string _key;

        public LocUpdater(DependencyObject target, DependencyProperty property, string key)
        {
            _target = new WeakReference<DependencyObject>(target);
            _property = property;
            _key = key;
            Strings.LanguageChanged += OnLanguageChanged;
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (!_target.TryGetTarget(out DependencyObject? target))
            {
                // 界面元素已经被回收（页面关掉、模板重生成）：退订，别越攒越多
                Strings.LanguageChanged -= OnLanguageChanged;
                return;
            }

            // 语言切换由界面触发，但这层不假设调用线程；Dispatcher 判一下更稳
            if (!target.Dispatcher.CheckAccess())
            {
                target.Dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new Action(() => Apply(target)));
                return;
            }

            Apply(target);
        }

        private void Apply(DependencyObject target)
            => target.SetValue(_property, Strings.T(_key));
    }
}
