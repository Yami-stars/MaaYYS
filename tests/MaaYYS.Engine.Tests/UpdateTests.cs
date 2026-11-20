using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Update;
using Xunit;

namespace MaaYYS.Engine.Tests;

public class UpdateTests
{
    // ---------- SemanticVersion ----------

    [Theory]
    [InlineData("1.2.3", 1, 2, 3, 0, false)]
    [InlineData("v1.2.3", 1, 2, 3, 0, false)]
    [InlineData("V2.0", 2, 0, 0, 0, false)]
    [InlineData("0.1.0", 0, 1, 0, 0, false)]
    [InlineData("1.2.3.4", 1, 2, 3, 4, false)]
    [InlineData("3.0.0rc1", 3, 0, 0, 0, false)]
    [InlineData("1.2.0-beta", 1, 2, 0, 0, true)]
    public void SemanticVersion_Parse_ExtractsComponents(string input, int major, int minor, int build, int rev, bool pre)
    {
        Assert.True(SemanticVersion.TryParse(input, out SemanticVersion? v));
        Assert.NotNull(v);
        Assert.Equal(major, v!.Major);
        Assert.Equal(minor, v.Minor);
        Assert.Equal(build, v.Build);
        Assert.Equal(rev, v.Revision);
        Assert.Equal(pre, v.IsPrerelease);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("notaversion")]
    [InlineData("v")]
    [InlineData("1.2.x")]
    public void SemanticVersion_Parse_FailsOnGarbage(string input)
    {
        Assert.False(SemanticVersion.TryParse(input, out _));
    }

    [Theory]
    [InlineData("1.2.3", "1.2.4", -1)]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("1.2.3", "1.2.3", 0)]
    [InlineData("1.2.3", "1.10.0", -1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.0.0-beta", "1.0.0", -1)]   // 同号时预发 < 正式
    [InlineData("1.0.0", "1.0.0-beta", 1)]
    public void SemanticVersion_Compare_ComponentWise(string a, string b, int sign)
    {
        Assert.True(SemanticVersion.TryParse(a, out SemanticVersion? av));
        Assert.True(SemanticVersion.TryParse(b, out SemanticVersion? bv));
        int c = av!.CompareTo(bv!);
        Assert.Equal(sign, Math.Sign(c));
    }

    // ---------- NormalizeRepo ----------

    [Theory]
    [InlineData("Yami-stars/MaaYYS", "Yami-stars/MaaYYS")]
    [InlineData("https://github.com/Yami-stars/MaaYYS", "Yami-stars/MaaYYS")]
    [InlineData("https://github.com/Yami-stars/MaaYYS/", "Yami-stars/MaaYYS")]
    [InlineData("https://github.com/Yami-stars/MaaYYS.git", "Yami-stars/MaaYYS")]
    public void NormalizeRepo_ExtractsOwnerRepo(string input, string expected)
    {
        Assert.Equal(expected, GitHubClient.NormalizeRepo(input));
    }

    // ---------- GitHubRelease 解析 + 选包 ----------

    private const string SampleReleasesJson = """
[
  {"tag_name":"v0.1.0","name":"0.1.0","draft":false,"prerelease":false,"published_at":"2026-01-01T00:00:00Z","html_url":"https://github.com/x/y/releases/tag/v0.1.0","assets":[{"name":"app-win.zip","browser_download_url":"https://x/app-win.zip","size":1,"content_type":"application/zip"}]},
  {"tag_name":"v0.2.0","name":"0.2.0","draft":false,"prerelease":false,"published_at":"2026-06-01T00:00:00Z","html_url":"https://github.com/x/y/releases/tag/v0.2.0","assets":[{"name":"other.zip","browser_download_url":"https://x/other.zip","size":2,"content_type":"application/zip"}]},
  {"tag_name":"v0.3.0-beta","name":"0.3.0-beta","draft":false,"prerelease":true,"published_at":"2026-09-01T00:00:00Z","html_url":"https://x/beta","assets":[]}
]
""";

    [Fact]
    public async Task GitHubClient_PicksLatestNonPrerelease_WhenPrereleaseExcluded()
    {
        using var http = new HttpClient(new StubHandler(_ => JsonResponse(SampleReleasesJson)));
        GitHubRelease? release = await new GitHubClient(http).GetLatestReleaseAsync("x/y", includePrerelease: false);

        Assert.NotNull(release);
        Assert.Equal("v0.2.0", release!.TagName);
    }

    [Fact]
    public async Task GitHubClient_PicksLatestIncludingPrerelease_WhenIncluded()
    {
        using var http = new HttpClient(new StubHandler(_ => JsonResponse(SampleReleasesJson)));
        GitHubRelease? release = await new GitHubClient(http).GetLatestReleaseAsync("x/y", includePrerelease: true);

        Assert.NotNull(release);
        Assert.Equal("v0.3.0-beta", release!.TagName);
    }

    [Fact]
    public async Task GitHubClient_ReturnsNull_On404_NoRelease()
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        GitHubRelease? release = await new GitHubClient(http).GetLatestReleaseAsync("x/y", includePrerelease: false);

        Assert.Null(release);   // 仓库无 Release 时诚实返回 null，不报错
    }

    [Fact]
    public void SelectWindowsAsset_PrefersWinZip_ThenAnyZip()
    {
        var withWin = JsonSerializer.Deserialize<GitHubRelease>(
            """{"tag_name":"v0.1.0","assets":[{"name":"app-win.zip","browser_download_url":"https://x/app-win.zip"},{"name":"other.zip","browser_download_url":"https://x/other.zip"}]}""")!;

        GitHubAsset? win = GitHubClient.SelectWindowsAsset(withWin, null);
        Assert.Equal("app-win.zip", win!.Name);

        // 只有 other.zip 时回落到任意 zip
        var onlyOther = JsonSerializer.Deserialize<GitHubRelease>(
            """{"tag_name":"v0.2.0","assets":[{"name":"other.zip","browser_download_url":"https://x/other.zip"}]}""")!;
        Assert.Equal("other.zip", GitHubClient.SelectWindowsAsset(onlyOther, null)!.Name);

        // 显式过滤串命中
        Assert.Equal("other.zip", GitHubClient.SelectWindowsAsset(withWin, "other")!.Name);

        // 无资产时返回 null
        var empty = JsonSerializer.Deserialize<GitHubRelease>("""{"tag_name":"x","assets":[]}""")!;
        Assert.Null(GitHubClient.SelectWindowsAsset(empty, null));
    }

    // ---------- 下载 + 解压（真正走 HttpClient + 本地 TCP HTTP 服务） ----------

    private static byte[] MakeZip()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (StreamWriter w1 = new StreamWriter(archive.CreateEntry("hello.txt").Open()))
            {
                w1.Write("hello from update package");
            }

            using (StreamWriter w2 = new StreamWriter(archive.CreateEntry("sub/world.txt").Open()))
            {
                w2.Write("nested file");
            }
        }

        return ms.ToArray();
    }

    [Fact]
    public async Task UpdateDownloader_DownloadsFromLocalHttp_AndExtracts()
    {
        byte[] zip = MakeZip();
        using var server = new LocalHttpZipServer(zip);

        string stage = Path.Combine(Path.GetTempPath(), "MaaYYSUpdater-Test", Guid.NewGuid().ToString());
        try
        {
            var downloader = new UpdateDownloader();
            string downloaded = await downloader.DownloadAsync(server.Url, stage);
            Assert.True(File.Exists(downloaded));

            string extracted = Path.Combine(stage, "extracted");
            UpdateDownloader.ExtractZip(downloaded, extracted);

            Assert.True(File.Exists(Path.Combine(extracted, "hello.txt")));
            Assert.True(File.Exists(Path.Combine(extracted, "sub", "world.txt")));
            Assert.Equal("hello from update package", File.ReadAllText(Path.Combine(extracted, "hello.txt")));

            // 二次解压到已存在目录应清空旧文件（不会残留）
            File.WriteAllText(Path.Combine(extracted, "stale.txt"), "x");
            UpdateDownloader.ExtractZip(downloaded, extracted);
            Assert.False(File.Exists(Path.Combine(extracted, "stale.txt")));
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, recursive: true);
            }
        }
    }

    // ---------- AppSettings 接入 ----------

    [Fact]
    public void AppSettings_UpdateGroup_DefaultsAndSanitize()
    {
        AppSettings s = new AppSettings();
        Assert.True(s.Update.Enabled);
        Assert.Equal("Yami-stars/MaaYYS", s.Update.Repository);
        Assert.True(s.Update.AutoDownload);
        Assert.True(s.Update.AutoInstall);

        // Sanitize 只做去空格（不在每次按键时把用户输入的 URL 重写成 owner/repo，避免输入框抖动）；
        // URL → owner/repo 的规整由 GitHubClient.NormalizeRepo 在真正请求时做（另测）。
        s.Update.Repository = "  https://github.com/Yami-stars/MaaYYS/  ";
        s.Update.Sanitize();
        Assert.Equal("https://github.com/Yami-stars/MaaYYS/", s.Update.Repository);
        Assert.Equal("Yami-stars/MaaYYS", GitHubClient.NormalizeRepo(s.Update.Repository));
    }

    [Fact]
    public void AppSettings_UpdateGroup_CopyFrom()
    {
        AppSettings a = new AppSettings();
        AppSettings b = new AppSettings { Update = { Enabled = false, Repository = "owner/repo", AutoInstall = false } };
        a.CopyFrom(b);
        Assert.False(a.Update.Enabled);
        Assert.Equal("owner/repo", a.Update.Repository);
        Assert.False(a.Update.AutoInstall);
    }

    // ---------- 测试辅助 ----------

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_fn(request));
    }

    /// <summary>最小化本地 HTTP 服务（原始 TCP，避开 HttpListener 的 URL ACL 限制）。</summary>
    private sealed class LocalHttpZipServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly byte[] _body;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pump;

        public LocalHttpZipServer(byte[] body)
        {
            _body = body;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _pump = PumpAsync(_cts.Token);
        }

        public int Port { get; }

        public string Url => $"http://127.0.0.1:{Port}/update.zip";

        private async Task PumpAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch
                {
                    break;
                }

                _ = RespondAsync(client, ct);
            }
        }

        private async Task RespondAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using var ns = client.GetStream();
                var buf = new byte[1024];
                int total = 0;
                while (total < buf.Length)
                {
                    int r = await ns.ReadAsync(buf.AsMemory(total, buf.Length - total), ct);
                    if (r <= 0)
                    {
                        break;
                    }

                    total += r;
                    if (total >= 4 && buf[total - 4] == 13 && buf[total - 3] == 10 && buf[total - 2] == 13 && buf[total - 1] == 10)
                    {
                        break;
                    }
                }

                string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: {_body.Length}\r\nConnection: close\r\n\r\n";
                byte[] h = Encoding.ASCII.GetBytes(header);
                await ns.WriteAsync(h, ct);
                await ns.WriteAsync(_body, ct);
                await ns.FlushAsync(ct);
            }
            catch
            {
                // 测试用，忽略连接异常
            }
            finally
            {
                client.Dispose();
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _listener.Stop();
            }
            catch
            {
                // ignore
            }

            try
            {
                _pump.Wait(1000);
            }
            catch
            {
                // ignore
            }

            _cts.Dispose();
        }
    }
}
