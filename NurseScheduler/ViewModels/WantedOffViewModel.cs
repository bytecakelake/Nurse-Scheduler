using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels;

public partial class WantedOffCellViewModel : ObservableObject
{
    private readonly DatabaseService _databaseService;
    private readonly int _year;
    private readonly int _month;

    public uint StaffId { get; }
    public int Day { get; }

    [ObservableProperty]
    private bool _isWantedOff;

    public event Action? Saved;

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

    /// <summary>줄 이름 칸에 보일 팀 이름. 그 달에 같은 이름의 팀이 또 있는 지운 팀은 `(삭제한 팀)`이 붙는다.</summary>
    public string TeamLabel { get; init; }

    public ObservableCollection<WantedOffCellViewModel> Cells { get; }

    public WantedOffRowViewModel(
        StaffMemberEntity staff,
        DatabaseService databaseService,
        int year,
        int month,
        System.Collections.Generic.IReadOnlySet<(uint StaffId, int Day)> selectedDays)
    {
        Staff = staff;
        TeamLabel = staff.TeamDisplayName;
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
    private string _statusMessage = string.Empty;

    public int[] AvailableYears { get; } = [2024, 2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    /// <summary>근무 코드 색. 근무표 화면과 같은 팔레트를 쓴다.</summary>
    public ShiftColorsViewModel Colors { get; }

    /// <summary>희망 휴무 격자가 그리는 내용.</summary>
    public WantedOffGridSource Grid { get; }

    /// <summary>앱 설정. 격자의 칸 너비(표 밀도)를 따른다.</summary>
    internal SettingsViewModel Settings { get; }

    public WantedOffViewModel(DatabaseService databaseService, ShiftColorsViewModel colors, SettingsViewModel settings)
    {
        _databaseService = databaseService;
        Colors = colors;
        Settings = settings;
        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;
        Grid = new WantedOffGridSource(this);
        LoadMonth();
    }

    // 연도와 월을 함께 정할 때는 한 번만 불러온다.
    private bool _settingMonth;

    partial void OnSelectedYearChanged(int value)
    {
        if (!_settingMonth)
        {
            LoadMonth();
        }
    }

    partial void OnSelectedMonthChanged(int value)
    {
        if (!_settingMonth)
        {
            LoadMonth();
        }
    }

    /// <summary>근무표 화면에서 고른 달로 옮겨 그 달의 희망 휴무를 불러온다.</summary>
    public void ShowMonth(int year, int month)
    {
        _settingMonth = true;
        SelectedYear = year;
        SelectedMonth = month;
        _settingMonth = false;
        LoadMonth();
    }

    [RelayCommand]
    private void StepMonth(int delta)
    {
        var (year, month) = MonthStep.Apply(SelectedYear, SelectedMonth, delta, AvailableYears[0], AvailableYears[^1]);
        ShowMonth(year, month);
    }

    public void LoadMonth()
    {
        // 그 달에 일하는 직원만 보인다. 퇴사한 직원의 희망 휴무는 지우지 않고 남겨 둔다.
        StaffList = new ObservableCollection<StaffMemberEntity>(_databaseService.GetStaffWorkingIn(SelectedYear, SelectedMonth));
        var shownIds = StaffList.Select(staff => staff.Id).ToHashSet();
        var selectedDays = _databaseService
            .GetWantedOffs(SelectedYear, SelectedMonth)
            .Where(item => shownIds.Contains(item.StaffMemberId))
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();

        var monthTeams = TeamRoster.Resolve(_databaseService.GetTeams(), StaffList, SelectedYear, SelectedMonth);
        var rows = StaffList.Select(staff => new WantedOffRowViewModel(
            staff,
            _databaseService,
            SelectedYear,
            SelectedMonth,
            selectedDays)
        {
            TeamLabel = monthTeams.FirstOrDefault(t => t.Id == staff.TeamId) is { } team ? TeamRoster.Label(team, monthTeams) : staff.TeamDisplayName,
        }).ToList();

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