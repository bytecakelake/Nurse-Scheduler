using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NurseScheduler.Services.Logging;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace NurseScheduler.Services.Update;

/// <summary>
/// 앱 업데이트 기능. 화면 로직이 Velopack에 직접 묶이지 않고, 테스트에서 가짜로 바꿀 수 있게 나눈다.
/// </summary>
public interface IAppUpdater
{
    /// <summary>
    /// Velopack 설치 파일로 설치된 앱인지. <c>dotnet run</c>이나 테스트처럼 설치되지 않은 실행에서는 false이며,
    /// 이때는 업데이트를 확인하지 않는다.
    /// </summary>
    bool IsInstalled { get; }

    /// <summary>실행 중인 앱의 버전(설치되지 않았으면 null).</summary>
    string? CurrentVersion { get; }

    /// <summary>새 버전이 있으면 그 정보를, 없으면 null을 돌려준다.</summary>
    Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>업데이트 패키지를 내려받아 검증한다. 진행률은 0~100.</summary>
    Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken);

    /// <summary>앱이 종료되면 업데이트를 적용하고 다시 실행하도록 Velopack 업데이터를 띄운다. 호출한 뒤 앱을 종료해야 한다.</summary>
    void ApplyAfterExit(UpdateInfo update);
}

/// <summary>GitHub Releases에 올린 Velopack 패키지로 업데이트한다.</summary>
public sealed class VelopackAppUpdater : IAppUpdater
{
    public const string RepositoryUrl = "https://github.com/bytecakelake/Nurse-Scheduler";

    /// <summary>
    /// 시험판 채널 꼬리표. 시험판은 <c>&lt;rid&gt;-beta</c> 채널과 GitHub Pre-release로 배포한다
    /// (<c>.github/workflows/release.yml</c>의 <c>CHANNEL</c>과 맞춘다).
    /// </summary>
    public const string BetaChannelSuffix = "-beta";

    /// <summary>
    /// 시험판 채널인지. 시험판으로 설치한 앱은 Pre-release까지 봐야 다음 시험판을 찾는다.
    /// 안정판 앱은 Pre-release를 보지 않으므로 시험판을 받지 않는다.
    /// </summary>
    public static bool IsBetaChannel(string? channel) =>
        channel?.EndsWith(BetaChannelSuffix, StringComparison.Ordinal) == true;

    /// <summary>
    /// 시험 전용 환경 변수. 폴더 경로를 넣으면 GitHub 대신 그 폴더(<c>vpk pack</c>의 출력 폴더)에서 업데이트를 찾는다.
    /// 설치 시험 워크플로(<c>.github/workflows/install-test.yml</c>)만 설정하며, 설정하지 않으면 아무 일도 하지 않는다.
    /// </summary>
    public const string TestSourceVariable = "NURSE_SCHEDULER_UPDATE_SOURCE";

    /// <summary>설치된 채널에 맞는 GitHub Releases 업데이트 원본.</summary>
    public static GithubSource CreateSource(string? channel) =>
        new(RepositoryUrl, accessToken: null, prerelease: IsBetaChannel(channel));

    /// <summary>설치 시험으로 설치한 버전의 꼬리표(예: <c>2.0.0-beta.1.install.1</c>)에 들어 있는 낱말.</summary>
    public const string TestVersionLabel = "install";

    /// <summary>
    /// 업데이트 원본을 고른다. <see cref="TestSourceVariable"/>에 존재하는 폴더가 있고 설치된 버전의 꼬리표(prerelease)에
    /// <see cref="TestVersionLabel"/>이 들어 있을 때만 그 폴더를, 아니면 GitHub Releases를 쓴다.
    /// 실제 릴리즈로 설치한 앱은 환경 변수가 있어도 무시하므로, 변수 하나로 업데이트 경로를 바꿔치는 일을 막는다.
    /// 폴더가 없는 값도 잘못 설정한 것이므로 무시한다. 변수가 설정되었으면 쓰였는지 무시되었는지 로그 한 줄을 남긴다(경로는 쓰지 않는다).
    /// </summary>
    public static IUpdateSource ResolveSource(string? channel, string? installedVersion, Func<string, string?> getEnvironmentVariable, DiagnosticLog? log = null)
    {
        string? folder = getEnvironmentVariable(TestSourceVariable);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return CreateSource(channel);
        }

        bool testBuild = IsTestVersion(installedVersion);
        if (testBuild && Directory.Exists(folder))
        {
            log?.Info("update.source.override", ("active", true));
            return new SimpleFileSource(new DirectoryInfo(folder));
        }

        log?.Warn("update.source.override_ignored", ("testVersion", testBuild), ("folderExists", Directory.Exists(folder)));
        return CreateSource(channel);
    }

    /// <summary>설치 시험용 버전인지: 꼬리표(<c>+</c> 앞에서 첫 <c>-</c> 뒤)에 <see cref="TestVersionLabel"/>이 점으로 나뉜 한 조각으로 들어 있다.</summary>
    public static bool IsTestVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return false;
        }

        // 빌드 메타데이터(+ 뒤)에 든 '-'는 꼬리표가 아니므로 먼저 떼어 낸다.
        int plus = version.IndexOf('+', StringComparison.Ordinal);
        string core = plus < 0 ? version : version[..plus];
        int dash = core.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return false;
        }

        string label = core[(dash + 1)..];
        return label.Split('.').Any(part => part.Equals(TestVersionLabel, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Velopack 관리자. <c>Program.Main</c>의 <c>VelopackApp.Run()</c>을 거치지 않은 실행(Avalonia 디자이너 미리보기,
    /// 테스트에서 만든 <c>MainViewModel</c>)에서는 Velopack이 예외를 던지므로 만들지 않는다.
    /// </summary>
    private readonly UpdateManager? _manager;

    public VelopackAppUpdater(DiagnosticLog? log = null)
    {
        if (VelopackLocator.IsCurrentSet)
        {
            var locator = VelopackLocator.Current;
            _manager = new UpdateManager(ResolveSource(locator.Channel, locator.CurrentlyInstalledVersion?.ToString(), Environment.GetEnvironmentVariable, log));
        }
    }

    public bool IsInstalled => _manager?.IsInstalled == true;

    public string? CurrentVersion => _manager?.CurrentVersion?.ToString();

    private UpdateManager Manager => _manager ?? throw new InvalidOperationException("Velopack으로 설치한 앱이 아닙니다.");

    public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken) =>
        Manager.CheckForUpdatesAsync().WaitAsync(cancellationToken);

    public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) =>
        Manager.DownloadUpdatesAsync(update, progress, cancellationToken);

    public void ApplyAfterExit(UpdateInfo update) =>
        Manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true);
}
