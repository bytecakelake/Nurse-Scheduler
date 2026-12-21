using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 새 버전 알림과 업데이트 진행 상태. 앱 시작 시 한 번 확인하고, 사용자가 누르면 내려받아 설치한다.
/// </summary>
public partial class UpdateViewModel : ViewModelBase
{
    private readonly UpdateService _service;
    private readonly AppVersion _currentVersion;
    private readonly string _rid;
    private readonly Action _exitApp;
    private UpdateInfo? _update;

    public UpdateViewModel(UpdateService service, AppVersion currentVersion, string rid, Action exitApp)
    {
        _service = service;
        _currentVersion = currentVersion;
        _rid = rid;
        _exitApp = exitApp;
    }

    /// <summary>알림 막대를 보여줄지.</summary>
    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _releaseUrl;

    /// <summary>
    /// 최신 버전을 확인한다. 네트워크 오류 같은 실패는 조용히 넘긴다(업데이트 확인은 부가 기능).
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _update = await _service.CheckAsync(_currentVersion, _rid, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _update = null;
        }

        if (_update is null)
        {
            return;
        }

        ReleaseUrl = _update.ReleaseUrl;
        Message = $"새 버전 v{_update.Version}이 나왔습니다. 지금 사용 중인 버전은 v{_currentVersion}입니다.";
        IsVisible = true;
        InstallCommand.NotifyCanExecuteChanged();
    }

    private bool CanInstall() => _update is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (_update is null)
        {
            return;
        }

        IsBusy = true;
        Progress = 0;
        Message = $"v{_update.Version}을 내려받는 중입니다...";
        try
        {
            string directory = Path.Combine(Path.GetTempPath(), "NurseScheduler-update", _update.Version.ToString());
            var progress = new Progress<double>(p => Progress = p * 100);
            string package = await _service.DownloadAsync(_update, directory, progress);

            Message = "설치를 시작합니다. 잠시 뒤 프로그램이 다시 열립니다.";
            UpdateInstaller.StartInstall(package, _rid);
            _exitApp();
        }
        catch (Exception ex)
        {
            Message = $"업데이트하지 못했습니다: {ex.Message} 릴리즈 페이지에서 직접 내려받을 수 있습니다.";
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Dismiss() => IsVisible = false;
}
