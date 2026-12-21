using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 새 버전 알림과 업데이트 진행 상태. 앱 시작 시 한 번 확인하고, 사용자가 확인하면 내려받아 설치한다.
/// </summary>
public partial class UpdateViewModel : ViewModelBase
{
    /// <summary>새 버전 확인에 쓰는 시간 한도. 내려받기는 따로 HttpClient 한도를 따른다.</summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    private readonly UpdateService _service;
    private readonly AppVersion _currentVersion;
    private readonly string _rid;
    private readonly Action _exitApp;
    private readonly Func<string?> _takeFailureMessage;
    private UpdateInfo? _update;

    public UpdateViewModel(
        UpdateService service, AppVersion currentVersion, string rid, Action exitApp, Func<string?>? takeFailureMessage = null)
    {
        _service = service;
        _currentVersion = currentVersion;
        _rid = rid;
        _exitApp = exitApp;
        _takeFailureMessage = takeFailureMessage ?? (() => UpdateInstaller.TakeFailureMessage());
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

    /// <summary>
    /// 지난 업데이트 실패를 알리고, 최신 버전을 확인한다. 네트워크 오류나 시간 초과는 조용히 넘긴다(업데이트 확인은 부가 기능).
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        string? failureNotice = _takeFailureMessage() is { } failure
            ? $"지난 업데이트를 마치지 못해 이전 버전을 그대로 사용합니다: {failure}"
            : null;
        if (failureNotice is not null)
        {
            Message = failureNotice;
            IsVisible = true;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            _update = await _service.CheckAsync(_currentVersion, _rid, timeout.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            _update = null;
        }

        if (_update is null)
        {
            return;
        }

        ReleaseUrl = _update.ReleaseUrl;
        // 지난 실패 이유는 이미 지웠으므로 새 버전 안내에 덮이지 않게 앞에 남긴다.
        string offer = $"새 버전 v{_update.Version}이 나왔습니다. 지금 사용 중인 버전은 v{_currentVersion}입니다.";
        Message = failureNotice is null ? offer : $"{failureNotice} {offer}";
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
        Message = "업데이트하려면 프로그램을 종료해야 합니다. 확정하지 않은 스케줄과 저장하지 않은 수정 내용은 사라집니다. 계속할까요?";
    }

    [RelayCommand]
    private void CancelInstall()
    {
        IsConfirming = false;
        if (_update is not null)
        {
            Message = $"새 버전 v{_update.Version}이 나왔습니다. 지금 사용 중인 버전은 v{_currentVersion}입니다.";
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
        Message = $"v{_update.Version}을 내려받는 중입니다...";
        string? directory = null;
        try
        {
            // 이 사용자만 쓸 수 있는 새 임시 폴더(Unix 0700). 이름을 미리 알 수 없어 다른 사용자가 끼어들 수 없다.
            directory = Directory.CreateTempSubdirectory("NurseScheduler-update-").FullName;
            var progress = new Progress<double>(p => Progress = p * 100);
            string package = await _service.DownloadAsync(_update, directory, progress);

            Message = "설치를 시작합니다. 잠시 뒤 프로그램이 다시 열립니다.";
            UpdateInstaller.StartInstall(package, _rid);
            _exitApp();
        }
        catch (Exception ex)
        {
            TryDelete(directory);
            Message = $"업데이트하지 못했습니다: {ex.Message} 릴리즈 페이지에서 직접 내려받을 수 있습니다.";
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Dismiss() => IsVisible = false;

    private static void TryDelete(string? directory)
    {
        if (directory is null)
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 임시 폴더라 남아도 사용에는 지장이 없다.
        }
    }
}
