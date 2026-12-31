using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Update;
using Velopack;

namespace NurseScheduler.ViewModels;

/// <summary>설정에서 직접 확인한 결과의 종류.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>설치 파일로 설치한 앱이 아니라 확인하지 않았다.</summary>
    NotInstalled,

    /// <summary>지금 쓰는 버전이 최신이다.</summary>
    Latest,

    /// <summary>새 버전이 있다.</summary>
    Available,

    /// <summary>확인하지 못했다.</summary>
    Failed,
}

/// <param name="NewVersion">새 버전. <see cref="UpdateCheckOutcome.Available"/>일 때만 있다.</param>
/// <param name="Error">확인하지 못한 이유. <see cref="UpdateCheckOutcome.Failed"/>일 때만 있다.</param>
public readonly record struct UpdateCheckResult(UpdateCheckOutcome Outcome, string? NewVersion = null, AppError? Error = null);

/// <summary>
/// 새 버전 알림과 업데이트 진행 상태. 앱 시작 시 한 번 확인하고, 사용자가 종료를 확인하면 내려받아 설치한다.
/// </summary>
public partial class UpdateViewModel : ViewModelBase
{
    /// <summary>새 버전 확인에 쓰는 시간 한도.</summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    private readonly IAppUpdater _updater;
    private readonly Action _exitApp;
    private readonly DiagnosticLog _log;
    private UpdateInfo? _update;

    // 확인을 시작할 때마다 올리는 번호. 더 늦게 시작한 확인이 있으면 먼저 시작한 확인의 응답은 상태를 바꾸지 않는다.
    private int _checkSerial;

    // 종료 확인 질문이 떠 있는 동안 직접 확인이 찾은 결과. 질문을 취소하면 낡은 안내 대신 이 결과를 보인다.
    private bool _checkedWhileConfirming;
    private UpdateInfo? _foundWhileConfirming;

    public UpdateViewModel(IAppUpdater updater, Action exitApp, DiagnosticLog? log = null)
    {
        _updater = updater;
        _exitApp = exitApp;
        _log = log ?? DiagnosticLog.Off;
    }

    /// <summary>알림 막대를 보여줄지.</summary>
    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RequestInstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmInstallCommand))]
    private bool _isBusy;

    /// <summary>"지금 업데이트"를 누른 뒤 종료 확인을 기다리는 중인지.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOfferInstall))]
    [NotifyCanExecuteChangedFor(nameof(RequestInstallCommand))]
    private bool _isConfirming;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _releaseUrl;

    /// <summary>"지금 업데이트" 버튼을 보여줄지(설치할 새 버전이 있고 확인 단계가 아닐 때).</summary>
    public bool CanOfferInstall => _update is not null && !IsConfirming;

    private string NewVersion => _update?.TargetFullRelease.Version.ToString() ?? string.Empty;

    private string OfferMessage => $"새 버전 v{NewVersion}이 나왔습니다. 지금 사용 중인 버전은 v{_updater.CurrentVersion}입니다.";

    /// <summary>Velopack 설치 파일로 설치한 앱인지. 아니면 새 버전을 확인하지 않는다.</summary>
    public bool IsInstalled => _updater.IsInstalled;

    /// <summary>
    /// 시작할 때 최신 버전을 확인한다. 설치되지 않은 실행(dotnet run, 테스트)에서는 확인하지 않는다.
    /// 네트워크 오류나 시간 초과는 조용히 넘긴다(업데이트 확인은 부가 기능).
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_updater.IsInstalled)
        {
            return;
        }

        int serial = ++_checkSerial;
        UpdateInfo? found = null;
        try
        {
            found = await FetchAsync(cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            _log.Warn("update.check-failed", e);
        }

        if (found is not null && serial == _checkSerial && !IsBusy && !IsConfirming)
        {
            _update = found;
            Offer();
        }
    }

    /// <summary>
    /// 사용자가 설정에서 직접 확인한다. 시작할 때와 달리 결과를 돌려주고, 실패하면 오류를 돌려주며 로그에 남긴다.
    /// 새 버전이 있으면 알림 막대도 다시 보여 주어, 막대의 "지금 업데이트"로 이어 갈 수 있다.
    /// </summary>
    public async Task<UpdateCheckResult> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        if (!_updater.IsInstalled)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.NotInstalled);
        }

        int serial = ++_checkSerial;
        UpdateInfo? found;
        try
        {
            found = await FetchAsync(cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            var error = UpdateErrors.CheckFailed(e);
            _log.Error(error);
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, Error: error);
        }

        // 이 확인을 하는 동안 더 늦게 시작한 확인이 있으면 그 결과가 맞다. 이 응답은 안내와 받을 파일을 바꾸지 않고 결과만 돌려준다.
        if (serial != _checkSerial)
        {
            return found is null
                ? new UpdateCheckResult(UpdateCheckOutcome.Latest)
                : new UpdateCheckResult(UpdateCheckOutcome.Available, found.TargetFullRelease.Version.ToString());
        }

        // 확인하는 동안 사용자가 이미 업데이트를 시작했으면 종료 확인 질문, 내려받는 중 메시지, 받을 파일을 건드리지 않는다.
        // 질문이 떠 있었다면 찾은 결과를 적어 두었다가 질문을 취소할 때 안내에 반영한다.
        if (IsBusy || IsConfirming)
        {
            if (IsConfirming)
            {
                _checkedWhileConfirming = true;
                _foundWhileConfirming = found;
            }

            return found is null
                ? new UpdateCheckResult(UpdateCheckOutcome.Latest)
                : new UpdateCheckResult(UpdateCheckOutcome.Available, found.TargetFullRelease.Version.ToString());
        }

        _update = found;
        if (_update is null)
        {
            // 앞서 보여 준 새 버전 알림이 남아 있으면 거두고, 낡은 "지금 업데이트"가 남지 않게 알린다.
            IsVisible = false;
            NotifyOfferChanged();
            return new UpdateCheckResult(UpdateCheckOutcome.Latest);
        }

        Offer();
        return new UpdateCheckResult(UpdateCheckOutcome.Available, NewVersion);
    }

    private async Task<UpdateInfo?> FetchAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        return await _updater.CheckAsync(timeout.Token);
    }

    // 새 버전을 알림 막대에 보여 준다.
    private void Offer()
    {
        ReleaseUrl = $"{VelopackAppUpdater.RepositoryUrl}/releases/tag/v{NewVersion}";
        Message = OfferMessage;
        IsVisible = true;
        NotifyOfferChanged();
    }

    private void NotifyOfferChanged()
    {
        OnPropertyChanged(nameof(CanOfferInstall));
        RequestInstallCommand.NotifyCanExecuteChanged();
        ConfirmInstallCommand.NotifyCanExecuteChanged();
    }

    private bool CanRequestInstall() => _update is not null && !IsBusy && !IsConfirming;

    /// <summary>업데이트하려면 프로그램을 종료해야 하므로 먼저 확인을 받는다.</summary>
    [RelayCommand(CanExecute = nameof(CanRequestInstall))]
    private void RequestInstall()
    {
        IsConfirming = true;
        Message = "업데이트하려면 프로그램을 종료해야 합니다. 저장된 근무표는 그대로 남지만 계산 중이던 근무표는 저장되지 않습니다. 계속할까요?";
    }

    [RelayCommand]
    private void CancelInstall()
    {
        IsConfirming = false;
        if (_checkedWhileConfirming)
        {
            // 질문이 떠 있는 동안 직접 확인이 더 새 버전이나 최신이라는 결과를 찾았다. 낡은 안내를 되살리지 않고 그 결과를 보인다.
            _checkedWhileConfirming = false;
            _update = _foundWhileConfirming;
            _foundWhileConfirming = null;
            if (_update is null)
            {
                IsVisible = false;
                NotifyOfferChanged();
            }
            else
            {
                Offer();
            }

            return;
        }

        if (_update is not null)
        {
            Message = OfferMessage;
        }
    }

    private bool CanConfirmInstall() => _update is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanConfirmInstall))]
    private async Task ConfirmInstallAsync()
    {
        if (_update is null)
        {
            return;
        }

        IsConfirming = false;
        _checkedWhileConfirming = false;
        _foundWhileConfirming = null;
        IsBusy = true;
        Progress = 0;
        Message = $"v{NewVersion}을 내려받는 중입니다...";
        try
        {
            await _updater.DownloadAsync(_update, p => Progress = p, CancellationToken.None);
            Message = "설치를 시작합니다. 잠시 뒤 프로그램이 다시 열립니다.";
            _updater.ApplyAfterExit(_update);
            _log.Info("update.apply", ("version", NewVersion));
            _exitApp();
        }
        catch (Exception ex)
        {
            _log.Error("update.install-failed", ex);
            Message = $"업데이트하지 못했습니다: {ex.Message} 릴리즈 페이지에서 직접 내려받을 수 있습니다.";
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Dismiss() => IsVisible = false;
}
