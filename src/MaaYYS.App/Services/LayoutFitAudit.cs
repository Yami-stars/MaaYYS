using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MaaYYS.App.Services;

/// <summary>
/// 排版体检（调试开关 <c>--fit-audit</c>）：遍历可视化树，找出「文字放不下」的控件。
/// <para>
/// 为什么要它：界面文字写的是中文，宽度（标签列 88、按钮 64……）也是照中文定的。
/// 换成英文后同一个意思往往长一大截，写死的宽度就出事 —— 而且**看不出错**：
/// 不像「显示键名」那样一眼发现，切掉半个词在截图里只是「好像有点挤」。
/// 目测穷举不了（页签 × 分类 × 语言 × 窗口尺寸），所以交给程序量。
/// </para>
/// <para>
/// 两类问题，都要抓：
/// <list type="bullet">
/// <item><b>盒内截断</b>：文字自然宽度 &gt; 控件实际宽度（控件被挤窄，字在盒子里被切）。</item>
/// <item><b>溢出压人</b>：控件实际宽度 &gt; 它所在布局格的宽度（WPF 的 TextBlock 不裁剪，
/// 于是文字画到邻居身上，被后画的下拉框整个盖住 —— 截图里看到的就是「标签被配置框吃掉」）。</item>
/// </list>
/// 会自己换行的控件（<c>TextWrapping != NoWrap</c>）与主动省略号（<c>TextTrimming</c>）不算问题：
/// 它们的自然宽度本来就是换行后的结果。
/// </para>
/// </summary>
public static class LayoutFitAudit
{
    /// <summary>一处的排版问题。</summary>
    /// <param name="Kind">控件类型名。</param>
    /// <param name="Text">被切掉的文案。</param>
    /// <param name="FontSize">字号。</param>
    /// <param name="Actual">控件实际宽度（DIP）。</param>
    /// <param name="Natural">文字自然宽度（DIP）。</param>
    /// <param name="Slot">布局格宽度（DIP）。</param>
    /// <param name="Path">从窗口到该控件的类型链。</param>
    public sealed record FitIssue(string Kind, string Text, double FontSize, double Actual, double Natural, double Slot, string Path)
    {
        /// <summary>「盒子比格子宽」的溢出量：压到邻居身上的那部分。</summary>
        public double Spill => Actual - Slot;

        /// <summary>「文字比盒子宽」的溢出量：在自己盒子里被切掉的那部分。</summary>
        public double Clip => Natural - Actual;
    }

    private const double Tolerance = 0.5;

    /// <summary>体检一棵可视化树。</summary>
    public static List<FitIssue> Collect(DependencyObject root)
    {
        var issues = new List<FitIssue>();
        Walk(root, issues, new List<string>());
        return issues;
    }

    /// <summary>把体检结果写成多行文本（供 <c>debug/fit-audit.log</c>）。</summary>
    public static string Format(IReadOnlyList<FitIssue> issues, string header)
    {
        var text = new StringBuilder();
        text.AppendLine($"=== {header} ===");
        if (issues.Count == 0)
        {
            text.AppendLine("  干净：没有文字被切掉，也没有压到邻居");
            return text.ToString();
        }

        foreach (FitIssue issue in issues.OrderByDescending(i => Math.Max(i.Spill, i.Clip)))
        {
            string kind = issue.Spill > Tolerance ? "溢出压人" : "盒内截断";
            double amount = Math.Max(issue.Spill, issue.Clip);
            text.AppendLine(
                $"  {kind} {amount,6:0.0} DIP | {issue.Kind,-12} {issue.FontSize,4:0.#}px " +
                $"格 {issue.Slot,6:0.0} / 盒 {issue.Actual,6:0.0} / 字 {issue.Natural,6:0.0} | {Trim(issue.Text)}");
            text.AppendLine($"      {issue.Path}");
        }

        return text.ToString();
    }

    private static void Walk(DependencyObject node, List<FitIssue> issues, List<string> path)
    {
        string name = node is FrameworkElement { } named && !string.IsNullOrEmpty(named.Name) ? named.Name : node.GetType().Name;
        path.Add(name);

        if (node is FrameworkElement element && IsMeasurable(element))
        {
            double natural = NaturalWidth(element);
            double slot = SlotWidth(element);
            bool spill = element.ActualWidth - slot > Tolerance;
            bool clip = natural - element.ActualWidth > Tolerance;
            if (spill || clip)
            {
                issues.Add(new FitIssue(
                    element.GetType().Name,
                    TextOf(element),
                    element is TextBlock textBlock ? textBlock.FontSize : 0,
                    element.ActualWidth,
                    natural,
                    slot,
                    string.Join('/', path)));
            }
        }

        // 下拉框里的文字是数据（资源名、级别名……），Combo 自己的模板会裁掉，不会压到邻居；
        // 且长度由数据决定，不是排版能兜住的，所以整棵子树跳过。
        if (node is ComboBox)
        {
            path.RemoveAt(path.Count - 1);
            return;
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(node, i);
            if (child is not null)
            {
                Walk(child, issues, path);
            }
        }

        path.RemoveAt(path.Count - 1);
    }

    /// <summary>只看承载文字、且不会自己换行的控件：会换行的控件量出来就是换行后的结果。</summary>
    private static bool IsMeasurable(FrameworkElement element)
    {
        // 只量 TextBlock：按钮被挤窄时先吃掉的是内边距，文字未必被切，
        // 拿按钮的 DesiredSize 去比会把「内边距少了 8 DIP」误报成「文字被切」。
        // 按钮里的文字同样是 TextBlock，遍历时会被单独量到，不会漏。
        if (element is not TextBlock block)
        {
            return false;
        }

        return element.Visibility == Visibility.Visible
               && element.IsVisible
               && element.ActualWidth > 0
               && block.TextWrapping == TextWrapping.NoWrap
               && block.TextTrimming == TextTrimming.None
               && !string.IsNullOrWhiteSpace(block.Text);
    }

    /// <summary>控件所在布局格的宽度（Grid 取所在列，其余取父级内宽）。</summary>
    private static double SlotWidth(FrameworkElement element)
    {
        if (VisualTreeHelper.GetParent(element) is not FrameworkElement parent)
        {
            return double.PositiveInfinity;
        }

        switch (parent)
        {
            case Grid grid when grid.ColumnDefinitions.Count > 0:
                int column = Math.Clamp(Grid.GetColumn(element), 0, grid.ColumnDefinitions.Count - 1);
                int span = Math.Clamp(Grid.GetColumnSpan(element), 1, grid.ColumnDefinitions.Count - column);
                double width = 0;
                for (int i = column; i < column + span; i++)
                {
                    width += grid.ColumnDefinitions[i].ActualWidth;
                }

                // 跨列时中间列的间隔也要算进去
                return width + Math.Max(0, span - 1);
            case Border border:
                return border.ActualWidth
                       - border.BorderThickness.Left - border.BorderThickness.Right
                       - border.Padding.Left - border.Padding.Right;
            case Control control:
                return control.ActualWidth - control.Padding.Left - control.Padding.Right;
            case Panel panel:
                // Margin 在盒子外面，Padding 才算挤占子项；横向面板按整宽算会漏判，但不会误判
                return panel.ActualWidth;
            default:
                return parent.ActualWidth;
        }
    }

    /// <summary>
    /// 用无限宽度重测一次，拿到「不受约束」的自然宽度。
    /// 注意：<c>DesiredSize</c> 是含 Margin 的，比的是盒子里的文字，所以要减掉自己的 Margin，
    /// 否则带 Margin 的标签会按 Margin 宽度恒差几个 DIP 地误报。
    /// </summary>
    private static double NaturalWidth(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width - element.Margin.Left - element.Margin.Right;
    }

    /// <summary>取控件上的文字，用于人工定位（按钮取 Content / 内部 TextBlock）。</summary>
    private static string TextOf(FrameworkElement element)
    {
        if (element is ContentControl { Content: string text })
        {
            return text;
        }

        if (element is TextBlock block)
        {
            return block.Text;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            if (VisualTreeHelper.GetChild(element, i) is TextBlock inner)
            {
                return inner.Text;
            }
        }

        return string.Empty;
    }

    private static string Trim(string value)
    {
        string flat = value.Replace("\r", " ").Replace("\n", " ");
        return flat.Length <= 40 ? flat : flat[..40] + "…";
    }
}
