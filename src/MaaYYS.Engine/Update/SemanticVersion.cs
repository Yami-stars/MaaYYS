using System.Globalization;

namespace MaaYYS.Engine.Update;

/// <summary>
/// 极简语义化版本（够更新比对用，不追求完整 SemVer 规范）。
/// <para>
/// 解析规则（故意宽松，因为上游 tag 写法不统一）：
/// - 容忍前导 <c>v</c> / <c>V</c>（<c>v1.2.3</c> → 1.2.3）；
/// - 只取前 4 段数字，缺段补 0（<c>1.2</c> → 1.2.0.0）；
/// - <c>-</c> 之后的预发布标识只影响「同号时预发 &lt; 正式」，不参与数字比较；
/// - <c>+</c> 之后的构建元数据直接忽略；
/// - 段内允许尾部非数字（<c>1.0.0rc1</c> 取 1.0.0），不会整体解析失败。
/// </para>
/// </summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>
{
    public int Major { get; }

    public int Minor { get; }

    public int Build { get; }

    public int Revision { get; }

    public string Raw { get; }

    public bool IsPrerelease { get; }

    public SemanticVersion(int major, int minor, int build, int revision, bool prerelease, string raw)
    {
        Major = major;
        Minor = minor;
        Build = build;
        Revision = revision;
        IsPrerelease = prerelease;
        Raw = raw ?? $"{major}.{minor}.{build}.{revision}";
    }

    public static bool TryParse(string? input, out SemanticVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string raw = input!.Trim();
        string s = raw;

        // 先切掉构建元数据（+xxx），再切预发布（-xxx）
        int plus = s.IndexOf('+');
        if (plus >= 0)
        {
            s = s[..plus];
        }

        bool prerelease = false;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = true;
            s = s[..dash];
        }

        // 去掉前导 v / V
        if (s.Length > 0 && (s[0] is 'v' or 'V'))
        {
            s = s[1..];
        }

        if (string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        int[] nums = new int[4];
        for (int i = 0; i < parts.Length && i < 4; i++)
        {
            // 取段内前导数字（容忍 1.0.0rc1 这类写法）
            string p = parts[i];
            int j = 0;
            while (j < p.Length && char.IsDigit(p[j]))
            {
                j++;
            }

            if (j == 0 || !int.TryParse(p[..j], NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                return false;
            }

            nums[i] = n;
        }

        version = new SemanticVersion(nums[0], nums[1], nums[2], nums[3], prerelease, raw);
        return true;
    }

    public static SemanticVersion? ParseOrDefault(string? input)
        => TryParse(input, out SemanticVersion? v) ? v : null;

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int c = Major.CompareTo(other.Major);
        if (c != 0)
        {
            return c;
        }

        c = Minor.CompareTo(other.Minor);
        if (c != 0)
        {
            return c;
        }

        c = Build.CompareTo(other.Build);
        if (c != 0)
        {
            return c;
        }

        c = Revision.CompareTo(other.Revision);
        if (c != 0)
        {
            return c;
        }

        // 同号时：正式版 > 预发布版
        if (IsPrerelease != other.IsPrerelease)
        {
            return IsPrerelease ? -1 : 1;
        }

        return 0;
    }

    public static bool operator >(SemanticVersion? a, SemanticVersion? b) => (a?.CompareTo(b) ?? 0) > 0;

    public static bool operator <(SemanticVersion? a, SemanticVersion? b) => (a?.CompareTo(b) ?? 0) < 0;

    public override string ToString() => Raw;
}
