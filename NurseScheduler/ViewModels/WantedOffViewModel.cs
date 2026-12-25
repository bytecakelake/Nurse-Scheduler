using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;

namespace NurseScheduler.ViewModels;

public partial class WantedOffCellViewModel : ObservableObject
{
    private readonly DatabaseService _databaseService;
    private readonly int _year;
    private readonly int _month;

    public uint StaffId { get; }
    public int Day { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayCode))]
    private bool _isWantedOff;

    public event Action? Saved;

    public string DisplayCode => IsWantedOff ? ShiftCodes.WantedOff : "-";

    public WantedOffCellViewModel(
        DatabaseService databaseService,
        uint staffId,
        int year,
        int month,
        int day,
        bool isWantedOff)
    {
        _databaseService = databaseService;
        StaffId = staffId;
        _year = year;
        _month = month;
        Day = day;
        _isWantedOff = isWantedOff;
    }

    [RelayCommand]
    private void Toggle()
    {
        IsWantedOff = !IsWantedOff;
        if (IsWantedOff)
        {
            _databaseService.SetWantedOff(StaffId, _year, _month, Day);
        }
        else
        {
            _databaseService.RemoveWantedOff(StaffId, _year, _month, Day);
        }

        Saved?.Invoke();
    }
}

public sealed class WantedOffRowViewModel
{
    public StaffMemberEntity Staff { get; }
    public ObservableCollection<WantedOffCellViewModel> Cells { get; }

    public WantedOffRowViewModel(
        StaffMemberEntity staff,
        DatabaseService databaseService,
        int year,
        int month,
        System.Collections.Generic.IReadOnlySet<(uint StaffId, int Day)> selectedDays)
    {
        Staff = staff;
        int daysInMonth = DateTime.DaysInMonth(year, month);
        Cells = new ObservableCollection<WantedOffCellViewModel>(
            Enumerable.Range(1, daysInMonth).Select(day =>
                new WantedOffCellViewModel(
                    databaseService,
                    staff.Id,
                    year,
                    month,
                    day,
                    selectedDays.Contains((staff.Id, day)))));
    }
}

public partial class WantedOffViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private int _selectedMonth;

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    [ObservableProperty]
    private ObservableCollection<WantedOffRowViewModel> _wantedOffRows = [];

    [ObservableProperty]
    private ObservableCollection<int> _daysHeader = [];

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public int[] AvailableYears { get; } = [2024, 2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    public WantedOffViewModel(DatabaseService databaseService)
    {
        _databaseService = databaseService;
        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;
        LoadMonth();
    }

    partial void OnSelectedYearChanged(int value)
    {
        LoadMonth();
    }

    partial void OnSelectedMonthChanged(int value)
    {
        LoadMonth();
    }

    [RelayCommand]
    private void RefreshMonth()
    {
        LoadMonth();
    }

    public void LoadMonth()
    {
        // 그 달에 일하는 직원만 보인다. 퇴사한 직원의 희망 휴무는 지우지 않고 남겨 둔다.
        StaffList = new ObservableCollection<StaffMemberEntity>(_databaseService.GetStaffWorkingIn(SelectedYear, SelectedMonth));
        DaysHeader = new ObservableCollection<int>(
            Enumerable.Range(1, DateTime.DaysInMonth(SelectedYear, SelectedMonth)));
        var shownIds = StaffList.Select(staff => staff.Id).ToHashSet();
        var selectedDays = _databaseService
            .GetWantedOffs(SelectedYear, SelectedMonth)
            .Where(item => shownIds.Contains(item.StaffMemberId))
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();

        var rows = StaffList.Select(staff => new WantedOffRowViewModel(
            staff,
            _databaseService,
            SelectedYear,
            SelectedMonth,
            selectedDays)).ToList();

        foreach (var cell in rows.SelectMany(row => row.Cells))
        {
            cell.Saved += UpdateSavedStatus;
        }

        WantedOffRows = new ObservableCollection<WantedOffRowViewModel>(rows);

        int count = selectedDays.Count;
        StatusMessage = count == 0
            ? $"{SelectedYear}년 {SelectedMonth}월 희망 휴무를 선택해 주세요."
            : $"{SelectedYear}년 {SelectedMonth}월 희망 휴무 {count}건을 저장했습니다.";
    }

    private void UpdateSavedStatus()
    {
        var shownIds = StaffList.Select(staff => staff.Id).ToHashSet();
        int count = _databaseService.GetWantedOffs(SelectedYear, SelectedMonth).Count(item => shownIds.Contains(item.StaffMemberId));
        StatusMessage = $"{SelectedYear}년 {SelectedMonth}월 희망 휴무 {count}건을 저장했습니다.";
    }
}