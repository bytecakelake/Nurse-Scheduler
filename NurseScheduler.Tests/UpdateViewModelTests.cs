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
    private sealed class FakeUpdater(bool installed, string? latest) : IAppUpdater
    {
        /// <summary>다음 확인이 찾을 새 버전. 없으면 최신이다.</summary>
        public string? Latest { get; set; } = latest;

        /// <summary>정해 두면 내려받기가 이것이 끝날 때까지 기다린다.</summary>
        public TaskCompletionSource? DownloadGate { get; init; }

        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public int Applies { get; private set; }
        public Exception? DownloadError { get; init; }

        public bool IsInstalled => installed;

        public string? CurrentVersion => installed ? "1.0.0" : null;

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            UpdateInfo? info = Latest is null
                ? null
                : new UpdateInfo(new VelopackAsset { Version = SemanticVersion.Parse(Latest) }, false, null, []);
            return Task.FromResult(info);
        }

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
}
