namespace MaaYYS.App.Services;

/// <summary>
/// 全局预览暂停开关（P2.5）：主窗口最小化 / 不在前台时置 true，让各预览采集泵停掉。
///
/// 为什么需要：预览泵的抓图 + 位图写入在窗口最小化期间照旧运行（实测挂后台时进程
/// 持续吃 100%~260% CPU）。既浪费资源，也会让最小化后再次点击任务栏时的窗口恢复
/// 明显迟滞（UI 线程被位图写入与 GC 抢占），表现为「点了没反应」。
///
/// 另一个必需场景：**队列运行期间也要停**。预览泵和任务执行共用同一个控制器抓图，
/// 两个线程同时 screencap 会让任务侧拿到旧画面/空白帧 —— 表现就是「识别全不命中」。
/// </summary>
public static class PreviewSuspension
{
    private static bool _suspended;
    private static bool _runActive;

    /// <summary>暂停状态变化（在设置线程上触发，订阅方自行切回 UI 线程）。</summary>
    public static event EventHandler? Changed;

    /// <summary>窗口不可见类暂停（最小化 / 隐藏）。</summary>
    public static bool IsSuspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value)
            {
                return;
            }

            _suspended = value;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>队列正在运行：预览泵必须让位给任务截图。</summary>
    public static bool RunActive
    {
        get => _runActive;
        set
        {
            if (_runActive == value)
            {
                return;
            }

            _runActive = value;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>采集泵是否应当停掉。</summary>
    public static bool ShouldPause => _suspended || _runActive;
}
