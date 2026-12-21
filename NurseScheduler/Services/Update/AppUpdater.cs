using System;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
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

    private readonly UpdateManager _manager = new(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));

    public bool IsInstalled => _manager.IsInstalled;

    public string? CurrentVersion => _manager.CurrentVersion?.ToString();

    public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken) =>
        _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken);

    public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) =>
        _manager.DownloadUpdatesAsync(update, progress, cancellationToken);

    public void ApplyAfterExit(UpdateInfo update) =>
        _manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true);
}
