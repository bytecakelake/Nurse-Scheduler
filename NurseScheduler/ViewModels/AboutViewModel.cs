using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 설정 화면의 "프로그램 정보" 항목: 버전, 새 버전 확인, 로그 폴더 열기. 결과는 토스트 없이 버튼 옆 글자로 보인다.
/// </summary>
public partial class AboutViewModel : ViewModelBase
{
    public const string NotInstalledHint = "설치 파일로 설치한 프로그램이 아니라 새 버전을 확인할 수 없습니다.";

    private readonly IFolderOpener _folderOpener;
    private readonly string _logFolder;
    private readonly DiagnosticLog _log;

    /// <param name="update">새 버전 확인과 업데이트를 맡는 알림.</param>
    /// <param name="folderOpener">폴더를 여는 방법.</param>
    /// <param name="logFolder">로그를 두는 폴더. 열기 전에 없으면 만든다.</param>
    public AboutViewModel(UpdateViewModel update, IFolderOpener folderOpener, string logFolder, DiagnosticLog? log = null)
    {
        Update = update;
        _folderOpener = folderOpener;
        _logFolder = logFolder;
        _log = log ?? DiagnosticLog.Off;
        Update.PropertyChanged += UpdateChanged;
    }

    public UpdateViewModel Update { get; }

    public string Version => AppVersion.Current;

    /// <summary>설치 파일로 설치하지 않은 앱이면 새 버전을 확인하지 못하는 이유. 설치한 앱이면 빈 문자열이다.</summary>
    public string UpdateHint => Update.IsInstalled ? string.Empty : NotInstalledHint;

    public bool HasUpdateHint => UpdateHint.Length > 0;

    /// <summary>새 버전 확인의 결과 글자. 확인하기 전에는 비어 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateText))]
    private string _updateText = string.Empty;

    /// <summary><see cref="UpdateText"/>가 확인하지 못한 이유인지.</summary>
    [ObservableProperty]
    private bool _isUpdateError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdateCommand))]
    private bool _isChecking;

    public bool HasUpdateText => UpdateText.Length > 0;

    /// <summary>로그 폴더를 열었는지 못 열었는지 알리는 글자.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogText))]
    private string _logText = string.Empty;

    [ObservableProperty]
    private bool _isLogError;

    public bool HasLogText => LogText.Length > 0;

    private bool CanCheckUpdate() => Update.IsInstalled && !IsChecking && !Update.IsBusy && !Update.IsConfirming;

    [RelayCommand(CanExecute = nameof(CanCheckUpdate))]
    private async Task CheckUpdateAsync()
    {
        IsChecking = true;
        IsUpdateError = false;
        UpdateText = "새 버전을 확인하는 중입니다...";
        try
        {
            var result = await Update.CheckNowAsync();
            (UpdateText, IsUpdateError) = result.Outcome switch
            {
                UpdateCheckOutcome.Available => ($"새 버전 v{result.NewVersion}이 나왔습니다.", false),
                UpdateCheckOutcome.Failed => (ErrorTexts.Describe(result.Error!), true),
                UpdateCheckOutcome.NotInstalled => (NotInstalledHint, false),
                _ => ("지금 최신 버전을 쓰고 있습니다.", false),
            };
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>로그 폴더를 연다. 없으면 만든다. 열지 못하면 이유를 알린다.</summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_logFolder);
            _folderOpener.Open(_logFolder);
            (LogText, IsLogError) = ("로그 폴더를 열었습니다.", false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception or InvalidOperationException)
        {
            var error = LogFolderErrors.OpenFailed(_logFolder, e);
            _log.Error(error);
            (LogText, IsLogError) = (ErrorTexts.Describe(error), true);
        }
    }

    /// <summary>화면에 들어오거나 항목을 옮길 때 지난 오류와 로그 폴더 결과를 지운다. 새 버전 확인 결과는 그대로 둔다.</summary>
    public void ClearResults()
    {
        if (IsUpdateError)
        {
            UpdateText = string.Empty;
            IsUpdateError = false;
        }

        LogText = string.Empty;
        IsLogError = false;
    }

    // 업데이트를 시작하면 확인 단추를 잠그고 되돌아오면 다시 연다.
    private void UpdateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UpdateViewModel.IsBusy) or nameof(UpdateViewModel.IsConfirming))
        {
            CheckUpdateCommand.NotifyCanExecuteChanged();
        }
    }
}
