using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Update;
using Velopack;

namespace NurseScheduler.ViewModels;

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

    /// <summary>
    /// 최신 버전을 확인한다. 설치되지 않은 실행(dotnet run, 테스트)에서는 확인하지 않는다.
    /// 네트워크 오류나 시간 초과는 조용히 넘긴다(업데이트 확인은 부가 기능).
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_updater.IsInstalled)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            _update = await _updater.CheckAsync(timeout.Token);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            _log.Warn("update.check-failed", e);
            _update = null;
        }

        if (_update is null)
        {
            return;
        }

        ReleaseUrl = $"{VelopackAppUpdater.RepositoryUrl}/releases/tag/v{NewVersion}";
        Message = OfferMessage;
        IsVisible = true;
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
