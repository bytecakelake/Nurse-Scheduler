using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DatabaseService _databaseService;

    // 직원이나 희망 휴무가 바뀌었을 수 있어 근무표 화면을 다시 불러와야 하는지.
    private bool _rosterMayBeStale;

    public StaffManagementViewModel StaffManagementVm { get; }
    public RosterViewModel RosterVm { get; }
    public WantedOffViewModel WantedOffVm { get; }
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
    public MainViewModel(Action exitApp)
        : this(exitApp, new DatabaseService())
    {
    }

    internal MainViewModel(Action exitApp, DatabaseService databaseService)
    {
        _databaseService = databaseService;
        UpdateVm = new UpdateViewModel(new VelopackAppUpdater(), exitApp);
        StaffManagementVm = new StaffManagementViewModel(_databaseService);
        RosterVm = new RosterViewModel(_databaseService);
        WantedOffVm = new WantedOffViewModel(_databaseService);
    }

    [RelayCommand]
    private void SwitchToRosterTab()
    {
        SelectedTabIndex = 0;

        // 다시 불러오면 확정하지 않은 근무표가 사라지므로, 색만 바꾸고 돌아왔을 때는 불러오지 않는다.
        if (_rosterMayBeStale)
        {
            _rosterMayBeStale = false;
            RosterVm.LoadStaffAndSetupMonth();
        }
    }

    [RelayCommand]
    private void SwitchToStaffTab()
    {
        SelectedTabIndex = 2;
        _rosterMayBeStale = true;
        StaffManagementVm.LoadStaffList();
    }

    [RelayCommand]
    private void SwitchToWantedOffTab()
    {
        SelectedTabIndex = 1;
        _rosterMayBeStale = true;
        WantedOffVm.LoadMonth();
    }

    [RelayCommand]
    private void SwitchToColorsTab()
    {
        SelectedTabIndex = 3;
        ColorsVm.HexError = string.Empty;
    }

    public void Dispose()
    {
        _databaseService.Dispose();
        GC.SuppressFinalize(this);
    }
}
