using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DatabaseService _databaseService;

    public StaffManagementViewModel StaffManagementVm { get; }
    public RosterViewModel RosterVm { get; }
    public WantedOffViewModel WantedOffVm { get; }
    public UpdateViewModel UpdateVm { get; }

    [ObservableProperty]
    private int _selectedTabIndex;

    public MainViewModel()
        : this(exitApp: static () => { })
    {
    }

    /// <param name="exitApp">업데이트 설치를 시작한 뒤 앱을 종료하는 동작.</param>
    public MainViewModel(Action exitApp)
    {
        _databaseService = new DatabaseService();
        UpdateVm = new UpdateViewModel(new UpdateService(), UpdateService.CurrentVersion, UpdateService.CurrentRid, exitApp);
        StaffManagementVm = new StaffManagementViewModel(_databaseService);
        RosterVm = new RosterViewModel(_databaseService);
        WantedOffVm = new WantedOffViewModel(_databaseService);
    }

    [RelayCommand]
    private void SwitchToRosterTab()
    {
        SelectedTabIndex = 0;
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

    public void Dispose()
    {
        _databaseService.Dispose();
        GC.SuppressFinalize(this);
    }
}
