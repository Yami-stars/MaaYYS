using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views;

/// <summary>
/// 新手引导的驱动（P6.4 第四批）：五步分步高亮、可跳过、进度落盘。
/// <para>
/// 与托盘 / 页签动效一样单独成文件，<c>MainWindow.xaml.cs</c> 只留装配。
/// </para>
/// <para>
/// 两个容易做错的地方：
/// <list type="bullet">
/// <item>切页之后不能立刻量控件位置 —— 页面是 <c>DataTemplate</c> 现生成的，
/// 要等一次布局（<c>DispatcherPriority.Loaded</c>）再量，否则高亮框落在 0,0；</item>
/// <item>进度要在**每步**都写盘，不是只在结束时写 —— 引导的价值恰恰在于
/// 「中途关掉程序，下次接着讲」，只在结束写就等于没记住。</item>
/// </list>
/// </para>
/// </summary>
public partial class MainWindow
{
    private int _guideStep;
    private bool _guideActive;
    private bool _guideAutoStartChecked;

    /// <summary>构造期接好引导（截图模式只保留可被调试参数唤起的能力）。</summary>
    private void AttachGuide()
    {
        GuideMask.NextRequested += AdvanceGuide;
        GuideMask.PreviousRequested += RetreatGuide;
        GuideMask.SkipRequested += SkipGuide;

        GuideHost.StartRequested += step => StartGuide(step);

        // Esc = 跳过：键盘焦点可能落在任意控件上，只能在窗口这层拦
        PreviewKeyDown += (_, e) =>
        {
            if (_guideActive && e.Key == Key.Escape)
            {
                SkipGuide();
                e.Handled = true;
            }
        };

        // 窗口尺寸变了（拖拽、最大化）重新量一次：高亮框的坐标是绝对像素，不跟着走就会指错地方
        SizeChanged += (_, _) =>
        {
            if (_guideActive)
            {
                RenderGuideStep();
            }
        };

        Loaded += (_, _) => AutoStartGuide();
    }

    /// <summary>开始引导。<paramref name="step"/> 为空表示从头 / 从中途那一步续播。</summary>
    public void StartGuide(int? step = null)
    {
        GuideSettings guide = Settings.Guide;
        guide.Begin(step);
        _guideStep = guide.StepIndex;
        _guideActive = true;
        GuideLayer.Visibility = Visibility.Visible;
        SaveGuide();

        ShowGuideStep(navigate: true);
    }

    /// <summary>首次启动自动播：没看过、也没跳过，且不是截图 / 静默启动。</summary>
    private void AutoStartGuide()
    {
        if (_guideAutoStartChecked)
        {
            return;
        }

        _guideAutoStartChecked = true;

        // 静默启动（开机自启）只留托盘：用户没打开窗口，不该有东西盖在上面
        if (App.ScreenshotMode || App.SilentStart || !Settings.Guide.ShouldAutoStart)
        {
            return;
        }

        StartGuide(null);
    }

    private void ShowGuideStep(bool navigate)
    {
        if (_guideStep < 0 || _guideStep >= GuideTour.Steps.Count)
        {
            FinishGuide();
            return;
        }

        GuideStep step = GuideTour.Steps[_guideStep];

        // 这一步在别的页上：先切过去，等一次布局再量位置
        if (navigate && step.Page is not null && _viewModel.SelectPageByName(step.Page))
        {
            Dispatcher.BeginInvoke(RenderGuideStep, DispatcherPriority.Loaded);
        }
        else
        {
            RenderGuideStep();
        }

        Settings.Guide.MarkStep(_guideStep);
        SaveGuide();
    }

    private void RenderGuideStep()
    {
        if (!_guideActive || _guideStep < 0 || _guideStep >= GuideTour.Steps.Count)
        {
            return;
        }

        GuideLayer.UpdateLayout();
        GuideStep step = GuideTour.Steps[_guideStep];
        GuideMask.Show(step, _guideStep, GuideTour.Steps.Count, FindAnchor(step.AnchorId));
    }

    private void AdvanceGuide()
    {
        if (!_guideActive)
        {
            return;
        }

        if (_guideStep >= GuideTour.Steps.Count - 1)
        {
            FinishGuide();
            return;
        }

        _guideStep++;
        ShowGuideStep(navigate: true);
    }

    private void RetreatGuide()
    {
        if (!_guideActive || _guideStep <= 0)
        {
            return;
        }

        _guideStep--;
        ShowGuideStep(navigate: true);
    }

    private void FinishGuide()
    {
        Settings.Guide.Finish();
        CloseGuide();
        _viewModel.ShowToast(Strings.T("Code.MainWindow.Guide.001", "引导完成"), Strings.T("Code.MainWindow.Guide.002", "想再看一遍，去「设置 → 引导」点重新开始。"));
    }

    private void SkipGuide()
    {
        if (!_guideActive)
        {
            return;
        }

        Settings.Guide.Skip();
        CloseGuide();
    }

    private void CloseGuide()
    {
        _guideActive = false;
        GuideMask.Hide();
        GuideLayer.Visibility = Visibility.Collapsed;
        SaveGuide();
    }

    private void SaveGuide()
    {
        Settings.Sanitized();
        _viewModel.Workspace.Configurations.UpdateSettings(Settings);
        _viewModel.Workspace.NotifySettingsChanged();
    }

    /// <summary>
    /// 按锚点找目标控件：广度优先，取**当前可见的**第一个。
    /// 同一个锚点允许标在多处（例如任务链控件有两个宿主），可见的那个才是当前该指的。
    /// </summary>
    private FrameworkElement? FindAnchor(string anchorId)
    {
        var pending = new Queue<DependencyObject>();
        pending.Enqueue(this);

        while (pending.Count > 0)
        {
            DependencyObject current = pending.Dequeue();

            if (current is FrameworkElement element
                && element.IsVisible
                && string.Equals(GuideAnchor.GetId(element), anchorId, StringComparison.Ordinal))
            {
                return element;
            }

            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                pending.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }

        return null;
    }
}
