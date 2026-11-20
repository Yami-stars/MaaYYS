using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 新手引导的进度（P6.4 第四批）：走到第几步、看完没有、是不是跳过了。
/// <para>
/// 状态机放在配置层而不是界面层，是因为这些判定要在**窗口还没建起来**时回答
/// 「这次启动要不要自动弹引导」，而界面层那时还不存在。放在这里也才能被单测覆盖。
/// </para>
/// <para>
/// 四个字段的分工：
/// <list type="bullet">
/// <item><see cref="Started"/> —— 引导正开着（中途关掉程序，下次从 <see cref="StepIndex"/> 续播）；</item>
/// <item><see cref="Completed"/> —— 走完了最后一步；</item>
/// <item><see cref="Skipped"/> —— 点了「跳过引导」；</item>
/// <item><see cref="Version"/> —— 引导内容是哪一版（步骤改版时用）。</item>
/// </list>
/// 后两者都表示「不要再自动打扰」，分开存只是为了在设置页说清是哪种
/// （「已完成」和「上次跳过了」给用户的下一步动作不一样）。
/// </para>
/// </summary>
public sealed class GuideSettings
{
    /// <summary>
    /// 当前引导内容的版本。步骤有增删或改写时 +1。
    /// <para>
    /// 版本变了**不会**让已经看完的人重看一遍：引导只在用户还没表态时才有价值，
    /// 对一个用过一段时间的人再弹一次遮罩，只是挡住他要做的事。
    /// </para>
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>步号上限（纯防御：配置被手改成几万也不至于把界面算崩）。</summary>
    public const int MaxStepIndex = 63;

    /// <summary>
    /// 引导内容的版本（默认取当前版本：新建的配置不该是「过期的」）。
    /// 老配置里这一值是上一版，<see cref="Sanitize"/> 据此判断要不要重来一遍。
    /// </summary>
    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("started")]
    public bool Started { get; set; }

    [JsonPropertyName("step_index")]
    public int StepIndex { get; set; }

    [JsonPropertyName("completed")]
    public bool Completed { get; set; }

    [JsonPropertyName("skipped")]
    public bool Skipped { get; set; }

    /// <summary>
    /// 这次启动是否自动弹引导：没看完、也没跳过。
    /// 已经表态过的人一律不弹 —— 想再看可以在设置页点「重新开始」。
    /// <para>
    /// 标 <see cref="JsonIgnore"/>：这是算出来的判定而不是一项设置，
    /// 写进配置后一旦与 completed / skipped 不一致（例如手改过配置），
    /// 读回来就成了个说不清谁说了算的第三状态。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool ShouldAutoStart => !Completed && !Skipped;

    /// <summary>
    /// 开始（或续播）引导。不带步号时：中途退出过就从上次那一步继续，否则从头。
    /// </summary>
    public void Begin(int? step = null)
    {
        // 先算再置位：Started 本身就是「上次是不是中途退出的」这个判据
        int resume = step ?? (Started ? StepIndex : 0);
        Started = true;
        StepIndex = Clamp(resume);
    }

    /// <summary>记录当前步号（引导进行中每步调一次，中途退出据此续播）。</summary>
    public void MarkStep(int index)
    {
        if (Started)
        {
            StepIndex = Clamp(index);
        }
    }

    /// <summary>走完最后一步。</summary>
    public void Finish()
    {
        Started = false;
        Completed = true;
        Skipped = false;
        StepIndex = 0;
    }

    /// <summary>跳过：与「完成」一样不再自动弹，但设置页会照实说「上次跳过了」。</summary>
    public void Skip()
    {
        Started = false;
        Skipped = true;
        Completed = false;
        StepIndex = 0;
    }

    /// <summary>重置为「没看过」（设置页的「重新开始」）。</summary>
    public void Reset()
    {
        Started = false;
        Completed = false;
        Skipped = false;
        StepIndex = 0;
        Version = CurrentVersion;
    }

    public void Sanitize()
    {
        StepIndex = Clamp(StepIndex);

        // 手改配置可能写出「已完成又跳过」这种矛盾状态：以「完成」为准，
        // 它意味着用户走到了最后一步，信息比「中途跳过」更靠后。
        if (Completed)
        {
            Started = false;
            Skipped = false;
            StepIndex = 0;
        }
        else if (Skipped)
        {
            Started = false;
            StepIndex = 0;
        }

        if (Version != CurrentVersion)
        {
            // 引导改版：还没表态的人从头开始看新的；已经表态的只把版本号对齐，不打扰。
            if (!Completed && !Skipped)
            {
                Started = false;
                StepIndex = 0;
            }

            Version = CurrentVersion;
        }
    }

    public void CopyFrom(GuideSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Version = other.Version;
        Started = other.Started;
        StepIndex = other.StepIndex;
        Completed = other.Completed;
        Skipped = other.Skipped;
    }

    private static int Clamp(int value) => Math.Clamp(value, 0, MaxStepIndex);
}
