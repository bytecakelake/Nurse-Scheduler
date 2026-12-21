using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NurseScheduler.Services.Update;
using Xunit;

namespace NurseScheduler.Tests;

public class UpdateServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ns_update_{Guid.NewGuid():N}");

    public UpdateServiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static readonly Uri Feed = new("https://example.test/releases/latest");

    private static string ReleaseJson(string tag, string assetName, string? digest, bool prerelease = false) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/bytecakelake/Nurse-Scheduler/releases/tag/{{tag}}",
          "body": "변경 내용",
          "draft": false,
          "prerelease": {{(prerelease ? "true" : "false")}},
          "assets": [
            { "name": "other.zip", "size": 1, "digest": "sha256:00", "browser_download_url": "https://example.test/other.zip" },
            { "name": "{{assetName}}", "size": 5, {{(digest is null ? "" : $"\"digest\": \"{digest}\",")}} "browser_download_url": "https://example.test/{{assetName}}" }
          ]
        }
        """;

    private static UpdateService ServiceReturning(string json, out FakeHandler handler, byte[]? payload = null)
    {
        handler = new FakeHandler(request => request.RequestUri == Feed
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload ?? []) });
        return new UpdateService(new HttpClient(handler), Feed);
    }

    private static AppVersion V(string text) => AppVersion.TryParse(text, out var v) ? v : throw new ArgumentException(text);

    [Theory]
    [InlineData("1.0.1", "1.0.0")]
    [InlineData("1.1.0", "1.0.9")]
    [InlineData("2.0.0", "1.99.99")]
    [InlineData("1.0.0", "1.0.0-ci.42")]
    [InlineData("1.0.0-ci.10", "1.0.0-ci.9")]
    [InlineData("v1.2.3", "1.2.2+abc123")]
    public void AppVersion_ComparesBySemVerPrecedence(string higher, string lower)
    {
        Assert.True(V(higher) > V(lower));
        Assert.True(V(lower) < V(higher));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.2.3.4")]
    [InlineData("1.x.0")]
    [InlineData("1.0.0-")]
    public void AppVersion_RejectsInvalidText(string text) => Assert.False(AppVersion.TryParse(text, out _));

    [Theory]
    [InlineData("win-x64", "NurseScheduler-1.2.0-win-x64-setup.exe")]
    [InlineData("win-arm64", "NurseScheduler-1.2.0-win-arm64-setup.exe")]
    [InlineData("osx-arm64", "NurseScheduler-1.2.0-osx-arm64.zip")]
    [InlineData("linux-x64", "NurseScheduler-1.2.0-linux-x64.tar.gz")]
    public void AssetName_MatchesReleaseWorkflowNaming(string rid, string expected) =>
        Assert.Equal(expected, UpdateService.AssetNameFor(V("1.2.0"), rid));

    [Fact]
    public async Task Check_ReturnsUpdateForNewerReleaseWithMatchingAsset()
    {
        var service = ServiceReturning(ReleaseJson("v1.2.0", "NurseScheduler-1.2.0-linux-x64.tar.gz", "sha256:ABCDEF"), out _);

        var update = await service.CheckAsync(V("1.0.0"), "linux-x64");

        Assert.NotNull(update);
        Assert.Equal(V("1.2.0"), update.Version);
        Assert.Equal("NurseScheduler-1.2.0-linux-x64.tar.gz", update.AssetName);
        Assert.Equal("abcdef", update.Sha256);
        Assert.Equal(new Uri("https://example.test/NurseScheduler-1.2.0-linux-x64.tar.gz"), update.DownloadUrl);
    }

    [Theory]
    [InlineData("v1.0.0", false, "sha256:ab", "linux-x64")]   // 같은 버전
    [InlineData("v0.9.0", false, "sha256:ab", "linux-x64")]   // 낮은 버전
    [InlineData("v1.2.0", true, "sha256:ab", "linux-x64")]    // 사전 배포
    [InlineData("v1.2.0", false, null, "linux-x64")]          // 해시 없음
    [InlineData("v1.2.0", false, "sha256:ab", "osx-arm64")]   // 이 플랫폼용 파일 없음
    [InlineData("nightly", false, "sha256:ab", "linux-x64")]  // 버전이 아닌 태그
    public async Task Check_ReturnsNullWhenUpdateShouldNotBeOffered(string tag, bool prerelease, string? digest, string rid)
    {
        string asset = $"NurseScheduler-{tag.TrimStart('v')}-linux-x64.tar.gz";
        var service = ServiceReturning(ReleaseJson(tag, asset, digest, prerelease), out _);

        Assert.Null(await service.CheckAsync(V("1.0.0"), rid));
    }

    [Fact]
    public async Task Download_VerifiesSha256AndKeepsFile()
    {
        byte[] payload = Encoding.UTF8.GetBytes("hello");
        string digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(payload));
        var service = ServiceReturning(ReleaseJson("v1.2.0", "NurseScheduler-1.2.0-linux-x64.tar.gz", digest), out _, payload);
        var update = (await service.CheckAsync(V("1.0.0"), "linux-x64"))!;
        var reports = new List<double>();

        string path = await service.DownloadAsync(update, _directory, new SyncProgress(reports.Add));

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(1.0, reports.Last(), 3);
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Download_RejectsTamperedFile()
    {
        byte[] payload = Encoding.UTF8.GetBytes("tampered");
        string digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("hello")));
        var service = ServiceReturning(ReleaseJson("v1.2.0", "NurseScheduler-1.2.0-linux-x64.tar.gz", digest), out _, payload);
        var update = (await service.CheckAsync(V("1.0.0"), "linux-x64"))!;

        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(update, _directory));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void FindAppBundle_LocatesEnclosingAppDirectory()
    {
        string bundle = Path.Combine(_directory, "Applications", "NurseScheduler.app");
        string macOsDir = Path.Combine(bundle, "Contents", "MacOS") + Path.DirectorySeparatorChar;

        Assert.Equal(Path.GetFullPath(bundle), UpdateInstaller.FindAppBundle(macOsDir));
        Assert.Null(UpdateInstaller.FindAppBundle(Path.Combine(_directory, "opt", "NurseScheduler")));
    }

    /// <summary>
    /// Linux 교체 스크립트를 실제로 실행한다: 가짜 설치 폴더를 새 배포 파일로 바꾸고 다시 실행하는지 확인한다.
    /// </summary>
    [Fact]
    public async Task LinuxScript_ReplacesInstallDirectoryAndRelaunches()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string install = Path.Combine(_directory, "app with space");
        Directory.CreateDirectory(install);
        await File.WriteAllTextAsync(Path.Combine(install, "NurseScheduler"), "#!/bin/sh\necho old\n");
        await File.WriteAllTextAsync(Path.Combine(install, "kept-user-file.txt"), "keep");

        // 새 버전 배포 파일: 최상위 폴더 하나에 새 실행 파일(실행되면 표식 파일을 만든다)
        string marker = Path.Combine(_directory, "relaunched");
        string stage = Path.Combine(_directory, "stage", "NurseScheduler-1.2.0-linux-x64");
        Directory.CreateDirectory(stage);
        string newExe = Path.Combine(stage, "NurseScheduler");
        await File.WriteAllTextAsync(newExe, $"#!/bin/sh\ntouch '{marker}'\n");
        File.SetUnixFileMode(newExe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string package = Path.Combine(_directory, "download", "NurseScheduler-1.2.0-linux-x64.tar.gz");
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        Run("tar", "-czf", package, "-C", Path.Combine(_directory, "stage"), "NurseScheduler-1.2.0-linux-x64");

        // 이미 끝난 프로세스 번호를 넘겨 기다리지 않게 한다.
        using var done = Process.Start("true")!;
        await done.WaitForExitAsync();
        string script = Path.Combine(_directory, "download", "apply-update.sh");
        await File.WriteAllTextAsync(script, UpdateInstaller.BuildLinuxScript(done.Id, package, install, Path.Combine(install, "NurseScheduler")));
        Run("/bin/sh", script);

        for (int i = 0; i < 50 && !File.Exists(marker); i++)
        {
            await Task.Delay(100);
        }

        Assert.True(File.Exists(marker), "새 실행 파일이 다시 실행되지 않았습니다.");
        Assert.Contains("touch", await File.ReadAllTextAsync(Path.Combine(install, "NurseScheduler")));
        Assert.True(File.Exists(Path.Combine(install, "kept-user-file.txt")));
        Assert.False(Directory.Exists(install + ".update-backup"));
        Assert.False(File.Exists(package));
        Assert.False(File.Exists(script));
    }

    private static void Run(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
