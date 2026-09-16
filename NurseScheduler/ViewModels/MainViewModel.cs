using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Services;

namespace NurseScheduler.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DatabaseService _databaseService;

    public StaffManagementViewModel StaffManagementVm { get; }
    public RosterViewModel RosterVm { get; }
    public WantedOffViewModel WantedOffVm { get; }

    [ObservableProperty]
    private int _selectedTabIndex;

    public MainViewModel()
    {
        _databaseService = new DatabaseService();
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
