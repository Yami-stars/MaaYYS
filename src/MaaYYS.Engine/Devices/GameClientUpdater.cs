namespace MaaYYS.Engine.Devices;

/// <summary>
/// 阴阳师 PC 客户端版本同步：直接把 <c>bin_patch</c> 里的更新包应用到 <c>bin</c>。
/// <para>
/// 为什么不跑官方 Launch.exe（2026-12-04 实测）：
/// ① Launch.exe 内嵌清单是 <c>requireAdministrator</c>，每次启动都会弹 UAC / 安全检测，必须用户手动点；
/// ② Launch.exe 自己失败时的提示就是「阴阳师大人可手动把 bin_patch 目录下的内容拷贝到 bin 目录下」；
/// ③ 从内嵌字符串还原，它实际做的也只是 杀旧进程 → 比版本 → copyDir(bin_patch→bin) → 写 bin_version → 拉起 bin 下 exe。
/// 所以我们直接做中间三步，既完成更新，又不触发提权，也不会顺带启动游戏。
/// </para>
/// <para>
/// 不直接运行 <c>bin_patch/onmyoji.exe</c>：那只是一次性跑补丁目录里的 exe，<c>bin</c> 仍是旧版，
/// yys.bat 下次还是拉起旧客户端，更新状态没真正落盘。
/// </para>
/// </summary>
public static class GameClientUpdater
{
    /// <summary>同步结果。</summary>
    public enum SyncOutcome
    {
        /// <summary>版本已一致，无需更新。</summary>
        AlreadyUpToDate,

        /// <summary>已把 bin_patch 复制进 bin，版本追平。</summary>
        Updated,

        /// <summary>无法从前置程序路径推导出游戏目录。</summary>
        GameDirNotFound,

        /// <summary>版本文件都不存在，无法判断，跳过。</summary>
        NoVersionFile,

        /// <summary>bin_patch 目录不存在。</summary>
        PatchDirNotFound,

        /// <summary>等了很久 bin_patch 仍在变化（还在下载），放弃本轮。</summary>
        PatchNotStable,

        /// <summary>复制失败或版本未追平。</summary>
        Failed,
    }

    /// <summary>同步结果详情。</summary>
    public sealed record Result(SyncOutcome Outcome, string Message);

    /// <summary>等 bin_patch 稳定的最长秒数。</summary>
    private const int PatchStableTimeoutSeconds = 120;

    /// <summary>bin_patch 连续多久没变化算稳定。</summary>
    private const int PatchQuietSeconds = 3;

    /// <summary>单个文件复制失败后的额外重试次数。</summary>
    private const int CopyRetryCount = 2;

    /// <summary>复制重试间隔。</summary>
    private const int CopyRetryDelayMs = 300;

    /// <summary>
    /// 从前置程序路径（如 <游戏目录>\yys.bat）推导游戏根目录。
    /// </summary>
    public static string? ResolveGameDirectory(string? preProgramPath)
    {
        if (string.IsNullOrWhiteSpace(preProgramPath))
        {
            return null;
        }

        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(preProgramPath);
            string? dir = Path.GetDirectoryName(expanded);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                return null;
            }

            return Path.GetFullPath(dir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// 确保客户端版本是最新的：版本不一致时把 bin_patch 覆盖到 bin。
    /// <para>
    /// 不启动游戏、不跑 Launch.exe、不需要提权，在 Maa 连接之前就能跑。
    /// </para>
    /// </summary>
    /// <param name="preProgramPath">配置里的前置程序路径（yys.bat），用来推导游戏目录。</param>
    /// <param name="report">进度回调。</param>
    /// <param name="cancellationToken">取消。</param>
    public static async Task<Result> EnsureUpToDateAsync(
        string? preProgramPath,
        Action<string>? report = null,
        CancellationToken cancellationToken = default)
        => await EnsureUpToDateCoreAsync(
            preProgramPath,
            report,
            PatchQuietSeconds,
            PatchStableTimeoutSeconds,
            cancellationToken).ConfigureAwait(false);

    /// <summary>供测试注入较短的稳定等待时间。</summary>
    internal static async Task<Result> EnsureUpToDateCoreAsync(
        string? preProgramPath,
        Action<string>? report,
        int patchQuietSeconds,
        int patchStableTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        string? gameDir = ResolveGameDirectory(preProgramPath);
        if (gameDir is null)
        {
            return new Result(SyncOutcome.GameDirNotFound, "无法从前置程序路径推导游戏目录，跳过客户端版本同步");
        }

        string binDir = Path.Combine(gameDir, "bin");
        string patchDir = Path.Combine(gameDir, "bin_patch");
        string binVersionPath = Path.Combine(binDir, "bin_version");
        string patchVersionPath = Path.Combine(patchDir, "bin_version");

        if (!File.Exists(binVersionPath) || !File.Exists(patchVersionPath))
        {
            return new Result(SyncOutcome.NoVersionFile, "bin/bin_version 或 bin_patch/bin_version 不存在，跳过版本同步");
        }

        string localVersion = ReadVersion(binVersionPath);
        string patchVersion = ReadVersion(patchVersionPath);
        if (VersionsEqual(localVersion, patchVersion))
        {
            return new Result(SyncOutcome.AlreadyUpToDate, $"客户端版本已是最新（{localVersion}）");
        }

        report?.Invoke($"客户端版本落后（本地 {localVersion} → 更新包 {patchVersion}），等待更新包下载完成…");

        // bin_patch 可能还在下载：等它不再变化再应用，否则会应用到半截文件。
        if (!await WaitForPatchStableAsync(
                patchVersionPath,
                patchQuietSeconds,
                patchStableTimeoutSeconds,
                cancellationToken).ConfigureAwait(false))
        {
            return new Result(SyncOutcome.PatchNotStable, "更新包仍在下载中，本轮跳过客户端更新");
        }

        // 下载期间 bin_patch/bin_version 可能被重写，重读一次。
        patchVersion = ReadVersion(patchVersionPath);
        if (VersionsEqual(localVersion, patchVersion))
        {
            return new Result(SyncOutcome.AlreadyUpToDate, $"客户端版本已是最新（{localVersion}）");
        }

        if (!Directory.Exists(patchDir))
        {
            return new Result(SyncOutcome.PatchDirNotFound, $"找不到更新包目录：{patchDir}");
        }

        report?.Invoke("手动应用客户端更新：复制 bin_patch → bin（不启动 Launch.exe）…");
        CopyStats copy = await CopyPatchIntoBinAsync(
            patchDir,
            binDir,
            report,
            cancellationToken).ConfigureAwait(false);

        if (!copy.Success)
        {
            return new Result(
                SyncOutcome.Failed,
                $"客户端更新失败：复制 {copy.Copied}/{copy.Total} 个文件后出错（{copy.Error}）。请确认游戏已完全退出后重试");
        }

        // Launch.exe 的 CopyVersionFile 在 copyDir 之后写版本文件，这里也最后落盘。
        try
        {
            File.WriteAllText(binVersionPath, patchVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Result(SyncOutcome.Failed, $"客户端文件已复制，但写入 bin_version 失败：{ex.Message}");
        }

        string current = ReadVersion(binVersionPath);
        if (!VersionsEqual(current, patchVersion))
        {
            return new Result(
                SyncOutcome.Failed,
                $"客户端文件已复制，但版本未追平（本地 {current}，期望 {patchVersion}）");
        }

        report?.Invoke($"客户端已更新到 {current}（复制 {copy.Copied} 个文件）");
        return new Result(SyncOutcome.Updated, $"客户端已从 {localVersion} 更新到 {current}");
    }

    /// <summary>等 bin_patch/bin_version 连续几秒不再变化（下载完成）。</summary>
    private static async Task<bool> WaitForPatchStableAsync(
        string patchVersionPath,
        int quietSeconds,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.Now.AddSeconds(timeoutSeconds);
        string lastSignature = string.Empty;
        DateTimeOffset? quietSince = null;

        while (DateTimeOffset.Now < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string signature = Signature(patchVersionPath);
            if (signature != lastSignature)
            {
                lastSignature = signature;
                quietSince = DateTimeOffset.Now;
            }
            else if (quietSince is not null
                     && (DateTimeOffset.Now - quietSince.Value).TotalSeconds >= quietSeconds)
            {
                return true;
            }

            await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>用「版本文件内容 + 关键文件大小」当稳定性签名。</summary>
    private static string Signature(string patchVersionPath)
    {
        string version = ReadVersion(patchVersionPath);
        string? dir = Path.GetDirectoryName(patchVersionPath);
        string exe = dir is null ? string.Empty : Path.Combine(dir, "onmyoji.exe");
        long size = File.Exists(exe) ? new FileInfo(exe).Length : 0;
        return $"{version}|{size}";
    }

    /// <summary>把更新包递归覆盖到 bin；bin_version 放最后。</summary>
    private static async Task<CopyStats> CopyPatchIntoBinAsync(
        string patchDir,
        string binDir,
        Action<string>? report,
        CancellationToken cancellationToken)
    {
        List<string> files = Directory
            .EnumerateFiles(patchDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => Path.GetFileName(p).Equals("bin_version", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int copied = 0;
        foreach (string source in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relative = Path.GetRelativePath(patchDir, source);
            string destination = Path.Combine(binDir, relative);
            string? parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            if (!await TryCopyFileAsync(source, destination, cancellationToken).ConfigureAwait(false))
            {
                return new CopyStats(files.Count, copied, relative);
            }

            copied++;
            if (copied % 25 == 0 || copied == files.Count)
            {
                report?.Invoke($"已复制 {copied}/{files.Count} 个文件…");
            }
        }

        return new CopyStats(files.Count, copied, null);
    }

    /// <summary>单文件复制，失败时重试（游戏刚退出时 dll/exe 可能短暂被锁）。</summary>
    private static async Task<bool> TryCopyFileAsync(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt <= CopyRetryCount; attempt++)
        {
            try
            {
                if (File.Exists(destination))
                {
                    File.SetAttributes(destination, FileAttributes.Normal);
                }

                File.Copy(source, destination, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (attempt == CopyRetryCount)
                {
                    return false;
                }

                await Task.Delay(CopyRetryDelayMs, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private sealed record CopyStats(int Total, int Copied, string? Error)
    {
        public bool Success => Error is null;
    }

    private static string ReadVersion(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static bool VersionsEqual(string a, string b)
        => a.Length > 0 && string.Equals(a, b, StringComparison.Ordinal);
}
