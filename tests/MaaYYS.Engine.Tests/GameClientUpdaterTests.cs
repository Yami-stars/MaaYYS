using MaaYYS.Engine.Devices;
using Xunit;

namespace MaaYYS.Engine.Tests;

public class GameClientUpdaterTests
{
    [Fact]
    public async Task EnsureUpToDate_CopiesPatchIntoBin_AndWritesVersion()
    {
        string root = CreateTempGameDir();
        try
        {
            string bin = Path.Combine(root, "bin");
            string patch = Path.Combine(root, "bin_patch");

            File.WriteAllText(Path.Combine(bin, "bin_version"), "100");
            File.WriteAllText(Path.Combine(bin, "old.txt"), "old");

            File.WriteAllText(Path.Combine(patch, "bin_version"), "200");
            File.WriteAllText(Path.Combine(patch, "onmyoji.exe"), "new-exe");
            Directory.CreateDirectory(Path.Combine(patch, "sub"));
            File.WriteAllText(Path.Combine(patch, "sub", "new.dll"), "new-dll");

            GameClientUpdater.Result result = await GameClientUpdater.EnsureUpToDateCoreAsync(
                Path.Combine(root, "yys.bat"),
                null,
                patchQuietSeconds: 0,
                patchStableTimeoutSeconds: 2,
                CancellationToken.None);

            Assert.Equal(GameClientUpdater.SyncOutcome.Updated, result.Outcome);
            Assert.Equal("200", File.ReadAllText(Path.Combine(bin, "bin_version")).Trim());
            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(bin, "onmyoji.exe")));
            Assert.Equal("new-dll", File.ReadAllText(Path.Combine(bin, "sub", "new.dll")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(bin, "old.txt")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task EnsureUpToDate_SameVersion_DoesNotCopy()
    {
        string root = CreateTempGameDir();
        try
        {
            string bin = Path.Combine(root, "bin");
            string patch = Path.Combine(root, "bin_patch");

            File.WriteAllText(Path.Combine(bin, "bin_version"), "100");
            File.WriteAllText(Path.Combine(bin, "keep.txt"), "keep");
            File.WriteAllText(Path.Combine(patch, "bin_version"), "100");
            File.WriteAllText(Path.Combine(patch, "keep.txt"), "patched");

            GameClientUpdater.Result result = await GameClientUpdater.EnsureUpToDateCoreAsync(
                Path.Combine(root, "yys.bat"),
                null,
                patchQuietSeconds: 0,
                patchStableTimeoutSeconds: 2,
                CancellationToken.None);

            Assert.Equal(GameClientUpdater.SyncOutcome.AlreadyUpToDate, result.Outcome);
            Assert.Equal("keep", File.ReadAllText(Path.Combine(bin, "keep.txt")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task EnsureUpToDate_UnstablePatch_SkipsCopy()
    {
        string root = CreateTempGameDir();
        try
        {
            string bin = Path.Combine(root, "bin");
            string patch = Path.Combine(root, "bin_patch");

            File.WriteAllText(Path.Combine(bin, "bin_version"), "100");
            File.WriteAllText(Path.Combine(patch, "bin_version"), "200");
            File.WriteAllText(Path.Combine(patch, "onmyoji.exe"), "new-exe");

            GameClientUpdater.Result result = await GameClientUpdater.EnsureUpToDateCoreAsync(
                Path.Combine(root, "yys.bat"),
                null,
                patchQuietSeconds: 30,
                patchStableTimeoutSeconds: 1,
                CancellationToken.None);

            Assert.Equal(GameClientUpdater.SyncOutcome.PatchNotStable, result.Outcome);
            Assert.Equal("100", File.ReadAllText(Path.Combine(bin, "bin_version")).Trim());
            Assert.False(File.Exists(Path.Combine(bin, "onmyoji.exe")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateTempGameDir()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "MaaYYS-UpdaterTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, "bin_patch"));
        File.WriteAllText(Path.Combine(root, "yys.bat"), "start bin\\onmyoji.exe");
        return root;
    }
}
