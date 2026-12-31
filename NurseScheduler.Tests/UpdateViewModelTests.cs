using NurseScheduler.Services.Update;
using NurseScheduler.ViewModels;
using Velopack;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 업데이트 알림 화면 로직. Velopack 자체(확인·내려받기·교체)는 라이브러리가 맡으므로 가짜 업데이터로 흐름만 확인한다.
/// </summary>
public class UpdateViewModelTests
{
    internal sealed class FakeUpdater(bool installed, string? latest) : IAppUpdater
    {
        /// <summary>다음 확인이 찾을 새 버전. 없으면 최신이다.</summary>
        public string? Latest { get; set; } = latest;

        /// <summary>정해 두면 내려받기가 이것이 끝날 때까지 기다린다.</summary>
        public TaskCompletionSource? DownloadGate { get; init; }

        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public int Applies { get; private set; }
        public Exception? DownloadError { get; set; }

        public bool IsInstalled => installed;

        public string? CurrentVersion => installed ? "1.0.0" : null;

        /// <summary>정해 두면 다음 확인들이 차례로 하나씩 가져가 그 결과가 날 때까지 기다린다.</summary>
        public Queue<TaskCompletionSource<string?>> CheckGates { get; } = new();

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            if (CheckGates.TryDequeue(out var gate))
            {
                return Held(gate);
            }

            UpdateInfo? info = Latest is null
                ? null
                : new UpdateInfo(new VelopackAsset { Version = SemanticVersion.Parse(Latest) }, false, null, []);
            return Task.FromResult(info);
        }

        private static UpdateInfo? Info(string? version) => version is null
            ? null
            : new UpdateInfo(new VelopackAsset { Version = SemanticVersion.Parse(version) }, false, null, []);

        private static async Task<UpdateInfo?> Held(TaskCompletionSource<string?> gate) => Info(await gate.Task);

        public async Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken)
        {
            Downloads++;
            if (DownloadGate is not null)
            {
                await DownloadGate.Task;
            }

            if (DownloadError is not null)
            {
                throw DownloadError;
            }

            progress(100);
        }

        public void ApplyAfterExit(UpdateInfo update) => Applies++;
    }

    [Fact]
    public void VelopackUpdater_WithoutVelopackStartup_IsNotInstalled()
    {
        // 디자이너 미리보기와 테스트는 Program.Main(VelopackApp.Run)을 거치지 않는다. 이때 예외 없이 "설치 안 됨"이어야 한다.
        var updater = new VelopackAppUpdater();

        Assert.False(updater.IsInstalled);
        Assert.Null(updater.CurrentVersion);
    }

    [Theory]
    [InlineData("win-x64-beta", true)]
    [InlineData("osx-arm64-beta", true)]
    [InlineData("win-x64", false)]
    [InlineData("linux-arm64", false)]
    [InlineData(null, false)]
    public void BetaChannel_IsDetectedBySuffix(string? channel, bool expected)
    {
        Assert.Equal(expected, VelopackAppUpdater.IsBetaChannel(channel));
        // 시험판 설치본만 GitHub Pre-release까지 확인한다.
        Assert.Equal(expected, VelopackAppUpdater.CreateSource(channel).Prerelease);
    }

    [UiFact]
    public async Task NotInstalled_DoesNotCheck()
    {
        var updater = new FakeUpdater(installed: false, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { });

        await vm.CheckAsync();

        Assert.Equal(0, updater.Checks);
        Assert.False(vm.IsVisible);
    }

    [UiFact]
    public async Task NoUpdate_StaysHidden()
    {
        var vm = new UpdateViewModel(new FakeUpdater(installed: true, latest: null), () => { });

        await vm.CheckAsync();

        Assert.False(vm.IsVisible);
        Assert.False(vm.CanOfferInstall);
    }

    [UiFact]
    public async Task Update_AsksBeforeExitingThenAppliesAndExits()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        int exits = 0;
        var vm = new UpdateViewModel(updater, () => exits++);

        await vm.CheckAsync();
        Assert.True(vm.IsVisible);
        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v1.2.0", vm.Message);
        Assert.EndsWith("/releases/tag/v1.2.0", vm.ReleaseUrl);

        // "지금 업데이트"는 종료 확인만 묻고, 내려받거나 종료하지 않는다.
        vm.RequestInstallCommand.Execute(null);
        Assert.True(vm.IsConfirming);
        Assert.False(vm.CanOfferInstall);
        Assert.Contains("저장된 근무표는 그대로 남지만", vm.Message);
        Assert.DoesNotContain("확정", vm.Message);
        Assert.Equal(0, updater.Downloads);

        vm.CancelInstallCommand.Execute(null);
        Assert.False(vm.IsConfirming);
        Assert.Contains("v1.2.0", vm.Message);

        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        Assert.Equal(1, updater.Downloads);
        Assert.Equal(1, updater.Applies);
        Assert.Equal(1, exits);
        Assert.Equal(100, vm.Progress);
    }

    [UiFact]
    public async Task DownloadFailure_KeepsAppRunningAndExplains()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0") { DownloadError = new IOException("연결 끊김") };
        int exits = 0;
        var vm = new UpdateViewModel(updater, () => exits++);
        await vm.CheckAsync();

        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        Assert.Equal(0, updater.Applies);
        Assert.Equal(0, exits);
        Assert.False(vm.IsBusy);
        Assert.Contains("연결 끊김", vm.Message);
    }

    [UiFact]
    public async Task StartCheck_WhileTheQuestionIsOpen_LeavesTheQuestionAndTheOfferedVersionAlone()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        string question = vm.Message;
        updater.Latest = "1.3.0";

        await vm.CheckAsync();

        Assert.True(vm.IsConfirming);
        Assert.Equal(question, vm.Message);
        Assert.False(vm.CanOfferInstall);
        vm.CancelInstallCommand.Execute(null);
        Assert.Contains("v1.2.0", vm.Message); // 시작할 때의 확인은 질문 중에 결과를 바꾸지 않는다.
    }

    [UiFact]
    public async Task StartCheck_WhileDownloading_LeavesTheProgressMessageAlone()
    {
        var gate = new TaskCompletionSource();
        var updater = new FakeUpdater(installed: true, latest: "1.2.0") { DownloadGate = gate };
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        var installing = vm.ConfirmInstallCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        string message = vm.Message;
        updater.Latest = "1.3.0";

        await vm.CheckAsync();

        Assert.True(vm.IsBusy);
        Assert.Equal(message, vm.Message);
        Assert.Contains("v1.2.0", vm.Message);
        gate.SetResult();
        await installing;
    }

    [UiFact]
    public async Task ManualCheck_FindingANewerVersionWhileTheQuestionIsOpen_ShowsThatVersionAfterCancelling()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        string question = vm.Message;
        updater.Latest = "1.3.0";

        var result = await vm.CheckNowAsync();

        Assert.Equal(new UpdateCheckResult(UpdateCheckOutcome.Available, "1.3.0"), result);
        Assert.Equal(question, vm.Message); // 질문은 그대로다.
        Assert.True(vm.IsConfirming);

        vm.CancelInstallCommand.Execute(null);

        Assert.False(vm.IsConfirming);
        Assert.True(vm.IsVisible);
        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v1.3.0", vm.Message);
        Assert.EndsWith("/releases/tag/v1.3.0", vm.ReleaseUrl);

        await vm.ConfirmInstallCommand.ExecuteAsync(null);
        Assert.Equal(1, updater.Downloads);
    }

    [UiFact]
    public async Task ManualCheck_FindingLatestWhileTheQuestionIsOpen_RemovesTheOutdatedOfferAfterCancelling()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        updater.Latest = null;

        var result = await vm.CheckNowAsync();

        Assert.Equal(UpdateCheckOutcome.Latest, result.Outcome);
        Assert.True(vm.IsConfirming);

        vm.CancelInstallCommand.Execute(null);

        Assert.False(vm.IsConfirming);
        Assert.False(vm.IsVisible);
        Assert.False(vm.CanOfferInstall);
        Assert.False(vm.RequestInstallCommand.CanExecute(null));
    }

    [UiFact]
    public async Task ManualCheckWhileTheQuestionIsOpen_IsForgottenOnceTheQuestionIsConfirmedOrAnsweredAgain()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        updater.Latest = "1.3.0";
        await vm.CheckNowAsync();
        vm.CancelInstallCommand.Execute(null);
        Assert.Contains("v1.3.0", vm.Message);

        // 반영한 결과는 한 번만 쓴다. 다음 질문을 취소하면 그때의 안내로 돌아간다.
        vm.RequestInstallCommand.Execute(null);
        vm.CancelInstallCommand.Execute(null);

        Assert.Contains("v1.3.0", vm.Message);
        Assert.True(vm.CanOfferInstall);
    }

    [UiFact]
    public async Task Download_RefusedExit_KeepsTheKeptResult_AndDoesNotScheduleTheInstall()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        int exits = 0;
        bool allowExit = false;
        var vm = new UpdateViewModel(updater, () => exits++, canExit: () => allowExit);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);

        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        Assert.Equal(1, updater.Downloads);
        Assert.Equal(0, updater.Applies);
        Assert.Equal(0, exits);
        Assert.False(vm.IsBusy);
        Assert.True(vm.IsVisible);
        Assert.Contains("저장하지 못한 근무표", vm.Message);
        Assert.Contains("다음에 프로그램을 시작할 때 업데이트가 설치됩니다", vm.Message);
        Assert.Contains("v1.2.0", vm.Message);

        // 결과를 저장하거나 버린 뒤에는 같은 단추로 이어 갈 수 있다.
        allowExit = true;
        Assert.True(vm.CanOfferInstall);
        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        Assert.Equal(1, updater.Applies);
        Assert.Equal(1, exits);
    }

    [UiFact]
    public async Task LateStartupCheck_DoesNotReviveAnOfferWithdrawnByANewerManualCheck()
    {
        var updater = new FakeUpdater(installed: true, latest: null);
        var startup = new TaskCompletionSource<string?>();
        var manual = new TaskCompletionSource<string?>();
        updater.CheckGates.Enqueue(startup);
        updater.CheckGates.Enqueue(manual);
        var vm = new UpdateViewModel(updater, () => { });

        var startupCheck = vm.CheckAsync();
        var manualCheck = vm.CheckNowAsync();
        manual.SetResult(null);
        Assert.Equal(UpdateCheckOutcome.Latest, (await manualCheck).Outcome);

        startup.SetResult("2.0.0");
        await startupCheck;

        Assert.False(vm.IsVisible);
        Assert.False(vm.CanOfferInstall);
    }

    [UiFact]
    public async Task LateOlderManualCheck_DoesNotRevertTheVersionOfANewerCheck()
    {
        var updater = new FakeUpdater(installed: true, latest: null);
        var older = new TaskCompletionSource<string?>();
        var newer = new TaskCompletionSource<string?>();
        updater.CheckGates.Enqueue(older);
        updater.CheckGates.Enqueue(newer);
        var vm = new UpdateViewModel(updater, () => { });

        var olderCheck = vm.CheckNowAsync();
        var newerCheck = vm.CheckNowAsync();
        newer.SetResult("2.0.0");
        Assert.Equal("2.0.0", (await newerCheck).NewVersion);
        older.SetResult("1.5.0");
        Assert.Equal("1.5.0", (await olderCheck).NewVersion); // 그 확인이 찾은 결과는 그대로 돌려준다.

        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v2.0.0", vm.Message);
        Assert.EndsWith("/releases/tag/v2.0.0", vm.ReleaseUrl);
    }

    [UiFact]
    public async Task NewerStartupCheck_StillOffersWhenItIsTheLatestStarted()
    {
        var updater = new FakeUpdater(installed: true, latest: "2.0.0");
        var vm = new UpdateViewModel(updater, () => { });

        await vm.CheckAsync();

        Assert.True(vm.CanOfferInstall);
    }

    // 내려받는 동안 직접 확인이 끝나고(찾은 버전), 종료가 거절되어 설치가 멈춘 뒤의 안내.
    private static async Task<(UpdateViewModel Vm, UpdateCheckResult Manual, int Applies)> RefusedAfterManualCheckAsync(string? manualFinds)
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0") { DownloadGate = new TaskCompletionSource() };
        var manual = new TaskCompletionSource<string?>();
        var vm = new UpdateViewModel(updater, () => { }, canExit: () => false);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        var download = vm.ConfirmInstallCommand.ExecuteAsync(null);

        updater.CheckGates.Enqueue(manual);
        var check = vm.CheckNowAsync();
        manual.SetResult(manualFinds);
        var result = await check;
        Assert.Contains("내려받는 중", vm.Message); // 내려받는 동안에는 안내를 건드리지 않는다.

        updater.DownloadGate!.SetResult();
        await download;
        return (vm, result, updater.Applies);
    }

    [UiFact]
    public async Task ManualCheckDuringDownload_FindingLatest_WithdrawsTheOfferWhenTheExitIsRefused()
    {
        var (vm, manual, applies) = await RefusedAfterManualCheckAsync(manualFinds: null);

        Assert.Equal(UpdateCheckOutcome.Latest, manual.Outcome);
        Assert.Equal(0, applies);
        Assert.False(vm.IsBusy);
        Assert.False(vm.CanOfferInstall);
        Assert.True(vm.IsVisible); // 내려받아 둔 버전의 다음 시작 안내만 남는다.
        Assert.Equal(string.Empty, vm.Message);
        Assert.Contains("v1.2.0", vm.NextStartNotice);
    }

    [UiFact]
    public async Task ManualCheckDuringDownload_FindingANewerVersion_OffersItWhenTheExitIsRefused()
    {
        var (vm, manual, applies) = await RefusedAfterManualCheckAsync(manualFinds: "2.0.0");

        Assert.Equal("2.0.0", manual.NewVersion);
        Assert.Equal(0, applies);
        Assert.True(vm.IsVisible);
        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v2.0.0", vm.Message);
        Assert.EndsWith("/releases/tag/v2.0.0", vm.ReleaseUrl);
    }

    [UiFact]
    public async Task ManualCheckDuringDownload_FindingTheSameVersion_KeepsTheRefusedNotice()
    {
        var (vm, _, _) = await RefusedAfterManualCheckAsync(manualFinds: "1.2.0");

        Assert.True(vm.CanOfferInstall);
        Assert.Contains("다음에 프로그램을 시작할 때 업데이트가 설치됩니다", vm.Message);
    }

    // 종료 확인 질문이 떠 있는 동안 직접 확인이 끝나고, 그대로 확인해 내려받은 뒤 종료가 거절된 상태.
    private static async Task<UpdateViewModel> RefusedAfterCheckDuringQuestionAsync(string? manualFinds)
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var manual = new TaskCompletionSource<string?>();
        var vm = new UpdateViewModel(updater, () => { }, canExit: () => false);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        Assert.True(vm.IsConfirming);

        updater.CheckGates.Enqueue(manual);
        var check = vm.CheckNowAsync();
        manual.SetResult(manualFinds);
        await check;

        await vm.ConfirmInstallCommand.ExecuteAsync(null);
        Assert.Equal(1, updater.Downloads); // 받는 파일은 질문 때의 v1.2.0 그대로다.
        Assert.Equal(0, updater.Applies);
        return vm;
    }

    [UiFact]
    public async Task ManualCheckDuringQuestion_FindingLatest_IsKeptThroughConfirmation()
    {
        var vm = await RefusedAfterCheckDuringQuestionAsync(manualFinds: null);

        Assert.False(vm.CanOfferInstall);
        Assert.Contains("v1.2.0", vm.NextStartNotice); // 내려받아 둔 버전은 다음 시작 때 설치된다.
        Assert.True(vm.IsVisible);
        Assert.Equal(string.Empty, vm.Message);
    }

    [UiFact]
    public async Task ManualCheckDuringQuestion_FindingANewerVersion_IsKeptThroughConfirmation()
    {
        var vm = await RefusedAfterCheckDuringQuestionAsync(manualFinds: "2.0.0");

        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v2.0.0", vm.Message);
        Assert.EndsWith("/releases/tag/v2.0.0", vm.ReleaseUrl);
        Assert.True(vm.HasNextStartNotice);
        Assert.Contains("v1.2.0", vm.NextStartNotice);
        Assert.DoesNotContain("v2.0.0", vm.NextStartNotice);
    }

    [UiFact]
    public async Task RefusedExit_ThenALaterCheckWithdrawsTheOffer_KeepsTheNextStartNotice()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { }, canExit: () => false);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);
        Assert.False(vm.HasNextStartNotice); // 알림 막대의 글이 이미 알린다.

        updater.Latest = null;
        await vm.CheckNowAsync();

        Assert.False(vm.CanOfferInstall);
        Assert.True(vm.IsVisible);
        Assert.Contains("v1.2.0", vm.NextStartNotice);
        Assert.Equal(string.Empty, vm.Message);
        Assert.Null(vm.ReleaseUrl);
    }

    [UiFact]
    public async Task RefusedExit_ThenANewerCheck_ShowsTheNewerOfferAndTheNextStartNotice()
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { }, canExit: () => false);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        updater.Latest = "2.0.0";
        await vm.CheckNowAsync();

        Assert.True(vm.CanOfferInstall);
        Assert.Contains("v2.0.0", vm.Message);
        Assert.Contains("v1.2.0", vm.NextStartNotice);
    }

    [UiFact]
    public async Task RefusedExit_ThenANewerDownloadFails_DropsTheStaleNextStartNotice()
    {
        // 새 내려받기가 실패하면 앞서 내려받아 둔 버전이 남아 있다고 장담할 수 없으므로, 그 버전을 다음 시작 때 설치한다는 안내를 남기지 않는다.
        var updater = new FakeUpdater(installed: true, latest: "1.2.0");
        var vm = new UpdateViewModel(updater, () => { }, canExit: () => false);
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);
        updater.Latest = "2.0.0";
        await vm.CheckNowAsync();
        Assert.Contains("v1.2.0", vm.NextStartNotice);

        updater.DownloadError = new InvalidOperationException("네트워크 끊김");
        vm.RequestInstallCommand.Execute(null);
        await vm.ConfirmInstallCommand.ExecuteAsync(null);

        Assert.False(vm.HasNextStartNotice);
        Assert.DoesNotContain("v1.2.0", vm.NextStartNotice);
    }

    private static async Task<(UpdateViewModel Vm, FakeUpdater Updater)> FailedDownloadAfterManualCheckAsync(string? manualFinds)
    {
        var updater = new FakeUpdater(installed: true, latest: "1.2.0")
        {
            DownloadGate = new TaskCompletionSource(),
            DownloadError = new InvalidOperationException("네트워크 끊김"),
        };
        var manual = new TaskCompletionSource<string?>();
        var vm = new UpdateViewModel(updater, () => { });
        await vm.CheckAsync();
        vm.RequestInstallCommand.Execute(null);
        var download = vm.ConfirmInstallCommand.ExecuteAsync(null);

        updater.CheckGates.Enqueue(manual);
        var check = vm.CheckNowAsync();
        manual.SetResult(manualFinds);
        await check;
        updater.DownloadGate.SetResult();
        await download;
        return (vm, updater);
    }

    [UiFact]
    public async Task FailedDownload_WithANewerVersionFoundMeanwhile_RetriesTheNewerOneWithoutStartingIt()
    {
        var (vm, updater) = await FailedDownloadAfterManualCheckAsync("2.0.0");

        Assert.Contains("업데이트하지 못했습니다", vm.Message);
        Assert.Contains("네트워크 끊김", vm.Message);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanOfferInstall);
        Assert.EndsWith("/releases/tag/v2.0.0", vm.ReleaseUrl);
        Assert.Equal(1, updater.Downloads); // 자동으로 시작하지 않는다.
    }

    [UiFact]
    public async Task FailedDownload_WithNoUpdateFoundMeanwhile_KeepsTheFailureWithoutAStaleRetry()
    {
        var (vm, _) = await FailedDownloadAfterManualCheckAsync(null);

        Assert.True(vm.IsVisible);
        Assert.Contains("업데이트하지 못했습니다", vm.Message);
        Assert.False(vm.CanOfferInstall);
        Assert.False(vm.RequestInstallCommand.CanExecute(null));
        Assert.Null(vm.ReleaseUrl);
    }
}
