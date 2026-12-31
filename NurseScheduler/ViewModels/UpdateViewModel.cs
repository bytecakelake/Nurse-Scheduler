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
    private readonly Func<bool> _canExit;
    private readonly DiagnosticLog _log;
    private UpdateInfo? _update;

    // 확인을 시작할 때마다 올리는 번호. 더 늦게 시작한 확인이 있으면 먼저 시작한 확인의 응답은 상태를 바꾸지 않는다.
    private int _checkSerial;

    // 종료 확인 질문이 떠 있거나 내려받는 동안 직접 확인이 찾은 결과. 질문을 취소하거나 설치가 멈추면 낡은 안내 대신 이 결과를 보인다.
    private bool _checkedWhileUpdating;
    private UpdateInfo? _foundWhileUpdating;

    // 내려받았지만 종료가 거절되어 설치하지 못한 버전. 프로그램을 다시 시작할 때 Velopack이 설치한다.
    private string? _pendingVersion;

    /// <param name="canExit">앱을 종료해도 되는지. 저장하지 못한 근무표 때문에 물어야 하면 묻고 거짓을 돌려준다. 없으면 늘 종료한다.</param>
    public UpdateViewModel(IAppUpdater updater, Action exitApp, DiagnosticLog? log = null, Func<bool>? canExit = null)
    {
        _updater = updater;
        _exitApp = exitApp;
        _canExit = canExit ?? (() => true);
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

    /// <summary>알림 막대의 안내가 다른 것으로 바뀐 뒤에도 내려받아 둔 버전이 다음 시작 때 설치된다는 짧은 안내. 없으면 빈 글자.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextStartNotice))]
    private string _nextStartNotice = string.Empty;

    public bool HasNextStartNotice => NextStartNotice.Length > 0;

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
        // 찾은 결과는 적어 두었다가 질문을 취소하거나 설치가 멈출 때 안내에 반영한다. 내려받는 파일은 그대로다.
        if (IsBusy || IsConfirming)
        {
            _checkedWhileUpdating = true;
            _foundWhileUpdating = found;

            return found is null
                ? new UpdateCheckResult(UpdateCheckOutcome.Latest)
                : new UpdateCheckResult(UpdateCheckOutcome.Available, found.TargetFullRelease.Version.ToString());
        }

        _update = found;
        if (_update is null)
        {
            // 앞서 보여 준 새 버전 알림이 남아 있으면 거두고, 낡은 "지금 업데이트"가 남지 않게 알린다.
            Withdraw();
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
        ReleaseUrl = OfferLink;
        Message = OfferMessage;
        IsVisible = true;
        NotifyOfferChanged();
    }

    // 새 버전 알림을 거둔다. 내려받아 둔 버전의 안내가 있으면 그것만 남긴다.
    private void Withdraw()
    {
        NotifyOfferChanged();
        IsVisible = HasNextStartNotice;
        if (IsVisible)
        {
            Message = string.Empty;
            ReleaseUrl = null;
        }
    }

    private string OfferLink => $"{VelopackAppUpdater.RepositoryUrl}/releases/tag/v{NewVersion}";

    private void NotifyOfferChanged()
    {
        // 내려받아 둔 버전을 알림 막대가 더는 가리키지 않을 때만 따로 알린다.
        NextStartNotice = _pendingVersion is not null && NewVersion != _pendingVersion
            ? $"내려받아 둔 v{_pendingVersion} 업데이트는 다음에 프로그램을 시작할 때 설치됩니다."
            : string.Empty;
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
        if (ApplyKnownCheck())
        {
            return;
        }

        if (_update is not null)
        {
            Message = OfferMessage;
        }
    }

    // 업데이트 중에 직접 확인이 찾은 결과가 있으면 그 결과로 안내를 바꾼다. 바꿨으면 참.
    // 찾은 결과가 이미 내려받은 버전(downloaded)과 같으면 바꿀 것이 없다.
    private bool ApplyKnownCheck(string? downloaded = null)
    {
        if (!_checkedWhileUpdating)
        {
            return false;
        }

        _checkedWhileUpdating = false;
        if (downloaded is not null && _foundWhileUpdating?.TargetFullRelease.Version.ToString() == downloaded)
        {
            _foundWhileUpdating = null;
            return false;
        }

        _update = _foundWhileUpdating;
        _foundWhileUpdating = null;
        if (_update is null)
        {
            Withdraw();
        }
        else
        {
            Offer();
        }

        return true;
    }

    // 내려받기가 실패한 뒤에도 실패 안내는 그대로 두되, 그동안 직접 확인이 찾은 결과를 받을 파일과 릴리즈 링크에 반영한다.
    // 더 새 버전이면 그 버전으로 다시 시도할 수 있고, 찾은 것이 없으면 낡은 다시 시도를 내놓지 않는다.
    private void ReconcileAfterFailure()
    {
        if (!_checkedWhileUpdating)
        {
            return;
        }

        var known = _foundWhileUpdating;
        _checkedWhileUpdating = false;
        _foundWhileUpdating = null;
        if (known is null)
        {
            _update = null;
            ReleaseUrl = null;
        }
        else if (known.TargetFullRelease.Version.ToString() != NewVersion)
        {
            _update = known;
            ReleaseUrl = OfferLink;
        }

        NotifyOfferChanged();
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
        _pendingVersion = null;
        // 새로 내려받기 시작하면 앞서 내려받아 둔 버전은 바뀔 수 있으므로, 다음 시작 때 설치한다는 안내를 지운다.
        NextStartNotice = string.Empty;
        IsBusy = true;
        Progress = 0;
        Message = $"v{NewVersion}을 내려받는 중입니다...";
        try
        {
            await _updater.DownloadAsync(_update, p => Progress = p, CancellationToken.None);

            // 내려받는 동안 저장하지 못한 근무표가 생겼을 수 있다. 종료를 예약하기 전에 묻고, 거절하면 설치를 예약하지 않고 결과를 그대로 둔다.
            if (!_canExit())
            {
                string downloaded = NewVersion;
                _pendingVersion = downloaded;
                IsBusy = false;

                // 내려받는 동안 직접 확인이 더 새 결과를 찾았으면 그 결과가 맞다.
                if (!ApplyKnownCheck(downloaded))
                {
                    Message = $"v{downloaded}을 내려받았습니다. 저장하지 못한 근무표가 있어 종료하지 않았습니다. 다음에 프로그램을 시작할 때 업데이트가 설치됩니다. 바로 설치하려면 근무표를 저장하거나 버린 뒤 \"지금 업데이트\"를 다시 누르세요.";
                }

                return;
            }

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
            ReconcileAfterFailure();
        }
    }

    [RelayCommand]
    private void Dismiss() => IsVisible = false;
}
