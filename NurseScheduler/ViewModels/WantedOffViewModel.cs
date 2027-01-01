using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Exceptions;

namespace NurseScheduler.ViewModels;

public partial class WantedOffCellViewModel : ObservableObject
{
    private readonly WantedOffViewModel _owner;

    public uint StaffId { get; }

    /// <summary>이 칸을 만든 달. 화면이 다른 달로 옮겨 간 뒤에 남은 칸이 눌려도 지금 보이는 달에 저장하지 않으려고 기억한다.</summary>
    public int Year { get; }

    public int Month { get; }

    public int Day { get; }

    [ObservableProperty]
    private bool _isWantedOff;

    public WantedOffCellViewModel(WantedOffViewModel owner, uint staffId, int year, int month, int day, bool isWantedOff)
    {
        _owner = owner;
        StaffId = staffId;
        Year = year;
        Month = month;
        Day = day;
        _isWantedOff = isWantedOff;
    }

    /// <summary>칸을 누르면 바로 저장한다. 저장하지 못하면 칸은 저장된 값 그대로이고 이유를 알린다.</summary>
    [RelayCommand]
    private void Toggle()
    {
        if (_owner.Save(this, !IsWantedOff))
        {
            IsWantedOff = !IsWantedOff;
        }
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
        WantedOffViewModel owner,
        int year,
        int month,
        System.Collections.Generic.IReadOnlySet<(uint StaffId, int Day)> selectedDays)
    {
        Staff = staff;
        TeamLabel = staff.TeamDisplayName;
        int daysInMonth = DateTime.DaysInMonth(year, month);
        Cells = new ObservableCollection<WantedOffCellViewModel>(
            Enumerable.Range(1, daysInMonth).Select(day =>
                new WantedOffCellViewModel(owner, staff.Id, year, month, day, selectedDays.Contains((staff.Id, day)))));
    }
}

public partial class WantedOffViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;
    private readonly DiagnosticLog _log;

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))] // 읽지 못했다는 안내에 달이 들어간다.
    private int _selectedMonth;

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    [ObservableProperty]
    private ObservableCollection<WantedOffRowViewModel> _wantedOffRows = [];

    /// <summary>이 달의 근무표가 이미 있는지. 있으면 희망 휴무를 바꾼 뒤 다시 만들어야 한다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GenerateLabel))]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _hasRoster;

    public string GenerateLabel => HasRoster ? "재생성하기" : "생성하기";

    public string Hint => IsUnread
        ? $"{SelectedMonth}월 희망 휴무를 읽지 못했습니다. 다른 달로 갔다가 다시 열어 주세요"
        : HasRoster ? "칸을 누르면 바로 저장됩니다. 바꾸면 재생성해야 합니다" : "칸을 누르면 바로 저장됩니다";

    /// <summary>
    /// 이 달을 저장소에서 읽지 못해 칸을 비웠다. 읽지 못한 칸을 누르면 저장된 값과 어긋나게 저장하므로 칸을 보이지 않는다.
    /// 근무표가 있는지(<see cref="HasRoster"/>)는 마지막으로 읽은 값을 그대로 둔다. 다시 읽으면 끝난다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _isUnread;

    /// <summary>만들기 대화상자를 열어 달라는 요청. 대화상자와 만들기는 근무표 화면의 것을 쓰고, 화면 전환은 <c>MainViewModel</c>이 한다.</summary>
    public event Action? GenerateRequested;

    [RelayCommand]
    private void Generate() => GenerateRequested?.Invoke();

    public int[] AvailableYears { get; } = [2024, 2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    /// <summary>근무 코드 색. 근무표 화면과 같은 팔레트를 쓴다.</summary>
    public ShiftColorsViewModel Colors { get; }

    /// <summary>희망 휴무 격자가 그리는 내용.</summary>
    public WantedOffGridSource Grid { get; }

    /// <summary>앱 설정. 격자의 칸 너비(표 밀도)를 따른다.</summary>
    internal SettingsViewModel Settings { get; }

    /// <summary>저장하지 못한 이유를 알리는 알림 자리.</summary>
    public ToastViewModel Toast { get; }

    public WantedOffViewModel(DatabaseService databaseService, ShiftColorsViewModel colors, SettingsViewModel settings, ToastViewModel? toast = null, DiagnosticLog? log = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        Colors = colors;
        Settings = settings;
        Toast = toast ?? new ToastViewModel();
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
        _toldRegenerate = false; // 화면에 들어오거나 달을 옮길 때마다 그 달의 안내를 다시 한 번 한다.
        LoadMonth();
    }

    // 이 화면에서 지금 보이는 달에 대해 '재생성해야 반영된다'는 알림을 이미 보였는지. 칸을 누를 때마다 보이지 않으려는 것이다.
    private bool _toldRegenerate;

    [RelayCommand]
    private void StepMonth(int delta)
    {
        var (year, month) = MonthStep.Apply(SelectedYear, SelectedMonth, delta, AvailableYears[0], AvailableYears[^1]);
        ShowMonth(year, month);
    }

    /// <summary>그 달의 직원과 희망 휴무를 읽어 칸을 채운다. 저장소를 읽지 못하면 던지지 않고 칸을 비운 채 '읽지 못함'으로 두고 알린다.</summary>
    public void LoadMonth()
    {
        List<StaffMemberEntity> staff;
        List<WantedOffEntity> wanted;
        List<TeamEntity> teams;
        try
        {
            // 그 달에 일하는 직원만 보인다. 퇴사한 직원의 희망 휴무는 지우지 않고 남겨 둔다.
            staff = _databaseService.GetStaffWorkingIn(SelectedYear, SelectedMonth);
            wanted = _databaseService.GetWantedOffs(SelectedYear, SelectedMonth);
            teams = _databaseService.GetTeams();
        }
        catch (SQLiteException e)
        {
            StaffList = [];
            WantedOffRows = [];
            IsUnread = true;
            var error = StorageErrors.ReadWantedOffsFailed(SelectedYear, SelectedMonth, e);
            _log.Error(error);
            Toast.Show(ErrorTexts.Describe(error));
            RefreshRosterState();
            return;
        }

        IsUnread = false;
        StaffList = new ObservableCollection<StaffMemberEntity>(staff);
        var shownIds = StaffList.Select(s => s.Id).ToHashSet();
        var selectedDays = wanted
            .Where(item => shownIds.Contains(item.StaffMemberId))
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();

        var monthTeams = TeamRoster.Resolve(teams, StaffList, SelectedYear, SelectedMonth);
        WantedOffRows = new ObservableCollection<WantedOffRowViewModel>(StaffList.Select(person => new WantedOffRowViewModel(
            person,
            this,
            SelectedYear,
            SelectedMonth,
            selectedDays)
        {
            TeamLabel = monthTeams.FirstOrDefault(t => t.Id == person.TeamId) is { } team ? TeamRoster.Label(team, monthTeams) : person.TeamDisplayName,
        }));

        RefreshRosterState();
    }

    /// <summary>
    /// 이 달의 근무표가 있는지 다시 읽는다. 만들기가 끝나면 버튼과 안내가 따라 바뀐다. 근무표를 읽지 못하면 던지지 않고 마지막으로 읽은 값을 둔다.
    /// 읽지 못한 달을 근무표가 없는 달로 보이지 않으려는 것이다. 알리지는 않는다(같은 실패를 근무표 화면이나 칸 읽기가 이미 알린다).
    /// 생성하기는 바꿀 근무표가 있는지 저장소에서 다시 읽어 정하므로 버튼 이름이 오래되어도 저장된 근무표를 묻지 않고 바꾸지는 않는다.
    /// </summary>
    public void RefreshRosterState()
    {
        try
        {
            HasRoster = _databaseService.HasSavedSchedule(SelectedYear, SelectedMonth);
        }
        catch (SQLiteException)
        {
        }
    }

    /// <summary>
    /// 칸 하나를 저장한다. 저장하지 못하면 이유를 알리고 false를 돌려주며, 칸은 저장된 값 그대로 둔다.
    /// </summary>
    internal bool Save(WantedOffCellViewModel cell, bool wanted)
    {
        // 읽지 못한 달에는 칸이 없다. 그 전에 받아 둔 칸이 눌려도 저장된 값을 모르므로 저장하지 않는다. 안내 자리가 이유를 보인다.
        if (IsUnread)
        {
            return false;
        }

        // 다른 달을 보일 때 만든 칸이다(달을 옮기기 전에 받아 둔 칸). 지금 보이는 달에 넣으면 누른 적 없는 날이 신청되고,
        // 그 칸의 달에 넣으면 보이지 않는 달이 바뀌므로 어느 쪽에도 저장하지 않는다. 칸은 그대로 둔다.
        if ((cell.Year, cell.Month) != (SelectedYear, SelectedMonth))
        {
            return false;
        }

        try
        {
            if (wanted)
            {
                _databaseService.SetWantedOff(cell.StaffId, SelectedYear, SelectedMonth, cell.Day);
            }
            else
            {
                _databaseService.RemoveWantedOff(cell.StaffId, SelectedYear, SelectedMonth, cell.Day);
            }

            // 저장된 근무표는 희망 휴무를 바꿔도 그대로이므로, 새로 신청한 칸은 다시 만들어야 반영된다고 알린다.
            if (wanted && HasRoster && !_toldRegenerate)
            {
                _toldRegenerate = true;
                Toast.Show($"희망 휴무를 저장했습니다. 이미 저장된 {SelectedMonth}월 근무표는 바뀌지 않았습니다. 새로 입력한 희망 휴무를 반영하려면 ‘재생성하기’를 눌러 주세요.");
            }

            return true;
        }
        catch (SQLiteException e)
        {
            var staff = StaffList.FirstOrDefault(s => s.Id == cell.StaffId);
            var error = StorageErrors.SaveWantedOffFailed(cell.StaffId, staff?.Name ?? string.Empty, SelectedYear, SelectedMonth, cell.Day, e);
            _log.Error(error);
            Toast.Show(ErrorTexts.Describe(error));
            return false;
        }
    }
}
