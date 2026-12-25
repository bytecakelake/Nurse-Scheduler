using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DatabaseService _databaseService;

    /// <summary>지우기 전에 묻는 대화상자. 근무표와 직원 삭제가 하나를 같이 쓴다.</summary>
    public PromptViewModel Prompt { get; } = new();

    public StaffManagementViewModel StaffManagementVm { get; }
    public RosterViewModel RosterVm { get; }
    public WantedOffViewModel WantedOffVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public UpdateViewModel UpdateVm { get; }
    public ShiftColorsViewModel ColorsVm => RosterVm.Colors;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRosterTab))]
    [NotifyPropertyChangedFor(nameof(IsWantedOffTab))]
    [NotifyPropertyChangedFor(nameof(IsStaffTab))]
    [NotifyPropertyChangedFor(nameof(IsColorsTab))]
    private int _selectedTabIndex;

    // 상단 탐색 버튼의 선택 표시용
    public bool IsRosterTab => SelectedTabIndex == 0;
    public bool IsWantedOffTab => SelectedTabIndex == 1;
    public bool IsStaffTab => SelectedTabIndex == 2;
    public bool IsColorsTab => SelectedTabIndex == 3;

    public MainViewModel()
        : this(exitApp: static () => { })
    {
    }

    /// <param name="exitApp">업데이트 설치를 시작한 뒤 앱을 종료하는 동작.</param>
    public MainViewModel(Action exitApp, DiagnosticLog? log = null)
        : this(exitApp, new DatabaseService(), log)
    {
    }

    /// <param name="log">진단 로그. 없으면 아무것도 남기지 않는다.</param>
    internal MainViewModel(Action exitApp, DatabaseService databaseService, DiagnosticLog? log = null)
    {
        _databaseService = databaseService;
        UpdateVm = new UpdateViewModel(new VelopackAppUpdater(), exitApp, log);
        StaffManagementVm = new StaffManagementViewModel(_databaseService, Prompt, log);
        SettingsVm = new SettingsViewModel(_databaseService, log);
        RosterVm = new RosterViewModel(_databaseService, Prompt, log, SettingsVm);
        WantedOffVm = new WantedOffViewModel(_databaseService);
    }

    [RelayCommand]
    private void SwitchToRosterTab()
    {
        SelectedTabIndex = 0;

        // 직원이나 희망 휴무가 바뀌었을 수 있으므로 저장된 근무표를 다시 불러와 규칙 검사를 새로 한다.
        RosterVm.LoadStaffAndSetupMonth();
    }

    [RelayCommand]
    private void SwitchToStaffTab()
    {
        SelectedTabIndex = 2;
        StaffManagementVm.LoadStaffList();
    }

    [RelayCommand]
    private void SwitchToWantedOffTab()
    {
        SelectedTabIndex = 1;
        WantedOffVm.LoadMonth();
    }

    [RelayCommand]
    private void SwitchToColorsTab()
    {
        SelectedTabIndex = 3;
        ColorsVm.ClearHexError();
    }

    public void Dispose()
    {
        _databaseService.Dispose();
        GC.SuppressFinalize(this);
    }
}
