using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Logging;

namespace NurseScheduler.ViewModels;

/// <summary>설정 화면의 항목. 위쪽 버튼 줄에서 고르고, 내용은 위에서 아래로 쌓는다.</summary>
public enum SettingsTab
{
    View = 0,
    Generation = 1,
    Info = 2,
}

/// <summary>
/// 설정 화면. 항목(화면, 생성, 프로그램 정보)을 고르면 그 항목의 내용을 보이고, 저장하지 못한 이유는 어느 항목에서나 화면 위쪽에 보인다.
/// 값은 곧바로 저장하며, 저장하지 못하면 고르는 칸이 지금 쓰는 값으로 돌아온다.
/// </summary>
public partial class SettingsPageViewModel : ViewModelBase
{
    public SettingsPageViewModel(SettingsViewModel settings, ShiftColorsViewModel colors, UpdateViewModel update, IFolderOpener folderOpener, string logFolder, DiagnosticLog? log = null)
    {
        Settings = settings;
        Colors = colors;
        Generation = new GenerationSettingsViewModel(settings);
        About = new AboutViewModel(update, folderOpener, logFolder, log);
        settings.PropertyChanged += ErrorChanged;
        colors.PropertyChanged += ErrorChanged;
    }

    public SettingsViewModel Settings { get; }

    public ShiftColorsViewModel Colors { get; }

    public GenerationSettingsViewModel Generation { get; }

    public AboutViewModel About { get; }

    /// <summary>고른 항목의 번호(<see cref="SettingsTab"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewTab))]
    [NotifyPropertyChangedFor(nameof(IsGenerationTab))]
    [NotifyPropertyChangedFor(nameof(IsInfoTab))]
    private int _selectedTab;

    /// <summary>근무표에 들어가는 직원 수. 미리보기의 칸 크기를 근무표 격자와 같게 정하는 데 쓴다.</summary>
    [ObservableProperty]
    private int _staffCount;

    public bool IsViewTab => SelectedTab == (int)SettingsTab.View;

    public bool IsGenerationTab => SelectedTab == (int)SettingsTab.Generation;

    public bool IsInfoTab => SelectedTab == (int)SettingsTab.Info;

    /// <summary>표 밀도의 선택(0 자동, 1 넓게, 2 보통, 3 좁게).</summary>
    public int DensityIndex
    {
        get => (int)Settings.TableDensity;
        set
        {
            if (value is >= 0 and <= 3)
            {
                Settings.SetTableDensity((TableDensity)value);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>저장하지 못한 이유. 없으면 빈 문자열이다.</summary>
    public string ErrorMessage => Settings.HasError ? Settings.ErrorMessage : Colors.ErrorMessage;

    public bool HasError => ErrorMessage.Length > 0;

    partial void OnSelectedTabChanged(int value) => Clear();

    /// <summary>화면에 들어올 때 지난 오류와 입력을 지운다.</summary>
    public void Show() => Clear();

    private void Clear()
    {
        Colors.CloseAll();
        Settings.ClearError();
        Colors.ClearError();
        Generation.Refresh();
        About.ClearResults();
    }

    private void ErrorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.ErrorMessage) or nameof(ShiftColorsViewModel.ErrorMessage))
        {
            OnPropertyChanged(nameof(ErrorMessage));
            OnPropertyChanged(nameof(HasError));
        }
    }
}
