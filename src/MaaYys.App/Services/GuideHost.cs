namespace MaaYys.App.Services;

/// <summary>
/// 引导的取用通道（P6.4 第四批）：设置页（以及调试参数）要开引导，但引导遮罩挂在
/// 主窗口上，两边拿不到彼此的引用，所以走一个静态请求。
/// <para>
/// 用事件而不是服务定位，是因为主窗口**一定存在**才谈得上引导；没人订阅时请求自然丢弃，
/// 不需要处理「窗口还没建好」这种中间状态。
/// </para>
/// </summary>
public static class GuideHost
{
    /// <summary>请求开始引导。<paramref name="step"/> 为空表示从头（或从上次那一步续播）。</summary>
    public static event Action<int?>? StartRequested;

    public static void RequestStart(int? step = null) => StartRequested?.Invoke(step);
}
