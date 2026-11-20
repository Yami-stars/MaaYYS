using MaaYYS.Engine.Session;

namespace MaaYYS.Engine.Execution;

/// <summary>
/// 把 <see cref="MaaYYSEngine"/> 适配成 <see cref="IExecutionHost"/>：
/// 投递走 <see cref="MaaYYSEngine.RunTaskAsync"/>，心跳取 <see cref="MaaYYSEngine.Events"/>（节点级事件也算进展）。
/// </summary>
public sealed class MaaEngineExecutionHost : IExecutionHost, IDisposable
{
    private readonly MaaYYSEngine _engine;
    private readonly IDisposable _activitySubscription;

    public MaaEngineExecutionHost(MaaYYSEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
        _activitySubscription = engine.Events.Subscribe(_ => Activity?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? Activity;

    /// <summary>引擎已连接且资源/控制器已绑定到任务器。</summary>
    public bool IsReady => _engine.Ready;

    public Task<TaskRun> RunTaskAsync(string entry, string? pipelineOverride, CancellationToken cancellationToken)
        => _engine.RunTaskAsync(entry, pipelineOverride, cancellationToken);

    public bool Stop() => _engine.Stop();

    public void Dispose() => _activitySubscription.Dispose();
}
