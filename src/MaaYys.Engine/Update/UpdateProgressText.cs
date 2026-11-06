using System.Globalization;
using MaaYys.Engine.Localization;

namespace MaaYys.Engine.Update;

/// <summary>
/// 更新下载进度的文案（P6.29）：对标 MAA 运行日志里的那一行
/// <c>正在使用「海外源」下载..... [0.510MiB/13.632MiB (3.738%) 23.224 KiB/s]</c>。
/// <para>
/// 纯函数、无状态：格式写死在单元测试里，避免以后改一处小数位就把界面对齐弄乱。
/// 单位选择跟 MAA 一致 —— 已下载量与总量用**同一个单位**（由总量决定），
/// 否则「0.5MiB / 13312KiB」这种组合读起来要先换算再比较。
/// </para>
/// </summary>
public static class UpdateProgressText
{
    private const double Mebibyte = 1024d * 1024d;
    private const double Kibibyte = 1024d;

    /// <summary>拼一整行日志正文（不含时间，时间由日志行自己显示）。</summary>
    /// <param name="source">下载源显示名（如 GitHub）。</param>
    /// <param name="received">已下载字节数。</param>
    /// <param name="total">总字节数；未知（0 或负数）时只显示已下载量。</param>
    /// <param name="bytesPerSecond">瞬时速度（字节/秒）。</param>
    public static string Format(string source, long received, long total, double bytesPerSecond)
    {
        string name = string.IsNullOrWhiteSpace(source) ? "更新源" : source.Trim();
        string speed = Rate(bytesPerSecond);

        if (total <= 0)
        {
            return string.Format(Strings.T("Code.UpdateProgressText.001", "正在使用「{0}」下载..... [{1} {2}]"), name, Size(received, received), speed);
        }

        return string.Format(Strings.T("Code.UpdateProgressText.002", "正在使用「{0}」下载..... [{1}/{2} ({3}) {4}]"), name, Size(received, total), Size(total, total), Percent(received, total), speed);
    }

    /// <summary>把字节数按「与总量同一单位」显示，保留三位小数。</summary>
    /// <param name="bytes">要显示的字节数。</param>
    /// <param name="total">总量，用来决定用 MiB 还是 KiB。</param>
    public static string Size(long bytes, long total)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        return total >= Mebibyte
            ? $"{(bytes / Mebibyte).ToString("0.000", CultureInfo.InvariantCulture)}MiB"
            : $"{(bytes / Kibibyte).ToString("0.000", CultureInfo.InvariantCulture)}KiB";
    }

    /// <summary>速度：≥1MiB/s 用 MiB/s，否则 KiB/s。</summary>
    public static string Rate(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || bytesPerSecond < 0)
        {
            bytesPerSecond = 0;
        }

        return bytesPerSecond >= Mebibyte
            ? $"{(bytesPerSecond / Mebibyte).ToString("0.000", CultureInfo.InvariantCulture)} MiB/s"
            : $"{(bytesPerSecond / Kibibyte).ToString("0.000", CultureInfo.InvariantCulture)} KiB/s";
    }

    /// <summary>百分比（0~100，三位小数）。总量未知时返回空串。</summary>
    public static string Percent(long received, long total)
    {
        if (total <= 0)
        {
            return string.Empty;
        }

        double percent = Math.Clamp(received / (double)total * 100d, 0d, 100d);
        return percent.ToString("0.000", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>从下载地址里取一个给人看的源名字（github.com → GitHub，其余用主机名）。</summary>
    public static string SourceName(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return Strings.T("Code.UpdateProgressText.003", "更新源");
        }

        string host = uri.Host;
        if (host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return "GitHub";
        }

        return host;
    }
}
