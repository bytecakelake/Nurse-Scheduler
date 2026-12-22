using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels;

public partial class DelegateSelectionItem : ObservableObject
{
    public StaffMemberEntity Staff { get; }

    [ObservableProperty]
    private bool _isSelected;

    public DelegateSelectionItem(StaffMemberEntity staff, bool isSelected = false)
    {
        Staff = staff;
        _isSelected = isSelected;
    }
}

public partial class RosterCellViewModel : ObservableObject
{
    public uint StaffId { get; }
    public int Day { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayShiftCode))]
    [NotifyPropertyChangedFor(nameof(IsDay))]
    [NotifyPropertyChangedFor(nameof(IsEvening))]
    [NotifyPropertyChangedFor(nameof(IsNight))]
    [NotifyPropertyChangedFor(nameof(IsMid))]
    [NotifyPropertyChangedFor(nameof(IsWantedOff))]
    private string _shiftCode = ShiftCodes.Off;

    // 화면은 이 값들로 셀 스타일 클래스(근무 코드 색)를 고른다. 색 자체는 Styles/Tokens.axaml에 있다.
    public bool IsDay => ShiftCode == ShiftCodes.Day;
    public bool IsEvening => ShiftCode == ShiftCodes.Evening;
    public bool IsNight => ShiftCode == ShiftCodes.Night;
    public bool IsMid => ShiftCode == ShiftCodes.Mid;
    public bool IsWantedOff => ShiftCode == ShiftCodes.WantedOff;

    public string DisplayShiftCode
    {
        get => ShiftCode == ShiftCodes.Off ? "/" : ShiftCode;
        set => ShiftCode = value == "/" ? ShiftCodes.Off : value;
    }

    [ObservableProperty]
    private bool _isManualEdit;

    [ObservableProperty]
    private bool _hasWarning;

    public RosterCellViewModel(uint staffId, int day, string shiftCode = ShiftCodes.Off, bool isManualEdit = false)
    {
        StaffId = staffId;
        Day = day;
        _shiftCode = shiftCode;
        _isManualEdit = isManualEdit;
    }
}

public partial class RosterRowViewModel : ObservableObject
{
    public StaffMemberEntity Staff { get; }

    [ObservableProperty]
    private ObservableCollection<RosterCellViewModel> _cells = [];

    [ObservableProperty]
    private int _dCount;

    [ObservableProperty]
    private int _eCount;

    [ObservableProperty]
    private int _nCount;

    [ObservableProperty]
    private int _mCount;

    [ObservableProperty]
    private int _offCount;

    [ObservableProperty]
    private int _totalWorkCount;

    public RosterRowViewModel(StaffMemberEntity staff, IEnumerable<RosterCellViewModel> cells)
    {
        Staff = staff;
        _cells = new ObservableCollection<RosterCellViewModel>(cells);
        RecalculateCounts();
    }

    public void RecalculateCounts()
    {
        DCount = Cells.Count(c => c.ShiftCode == ShiftCodes.Day);
        ECount = Cells.Count(c => c.ShiftCode == ShiftCodes.Evening);
        NCount = Cells.Count(c => c.ShiftCode == ShiftCodes.Night);
        MCount = Cells.Count(c => c.ShiftCode == ShiftCodes.Mid);
        OffCount = Cells.Count(c => ShiftCodes.IsOff(c.ShiftCode));
        TotalWorkCount = DCount + ECount + NCount + MCount;
    }
}

public partial class DailySummaryRowViewModel : ObservableObject
{
    public string SummaryType { get; set; } = string.Empty;

    [ObservableProperty]
    private ObservableCollection<int> _dailyCounts = [];
}

public partial class RosterViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;
    private readonly CpSatSchedulerEngine _schedulerEngine;
    private readonly RosterExcelService _excelService;

    public RosterViewModel(DatabaseService databaseService)
    {
        _databaseService = databaseService;
        _schedulerEngine = new CpSatSchedulerEngine();
        _excelService = new RosterExcelService();

        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;

        LoadStaffAndSetupMonth();
    }

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private int _selectedMonth;

    [ObservableProperty]
    private int _randomSeed = CreateSeed();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    private bool _isGenerating;

    private CancellationTokenSource? _generationCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnconfirmedCandidate))]
    private bool _hasCandidate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnconfirmedCandidate))]
    private bool _hasConfirmedSchedule;

    // 실패 안내를 오류 색으로 보이기 위한 값. 진단 목록이 없는 실패도 포함한다.
    [ObservableProperty]
    private bool _hasError;

    // 화면의 "후보" 표시용. 확정 저장하기 전의 근무표다.
    public bool IsUnconfirmedCandidate => HasCandidate && !HasConfirmedSchedule;

    [ObservableProperty]
    private string _statusMessage = "스케줄을 만들거나 저장된 스케줄을 불러오세요.";

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    [ObservableProperty]
    private ObservableCollection<DelegateSelectionItem> _nightDelegateList = [];

    [ObservableProperty]
    private ObservableCollection<RosterRowViewModel> _rosterRows = [];

    [ObservableProperty]
    private ObservableCollection<DailySummaryRowViewModel> _summaryRows = [];

    [ObservableProperty]
    private ObservableCollection<ValidationWarning> _validationWarnings = [];

    [ObservableProperty]
    private ObservableCollection<string> _diagnosticBottlenecks = [];

    [ObservableProperty]
    private ObservableCollection<int> _daysHeader = [];

    [ObservableProperty]
    private int _additionalNightShiftCount;

    [ObservableProperty]
    private int _requiredAdditionalStaffCount;

    [ObservableProperty]
    private int _selectedNightDelegateCount;

    public string AdditionalStaffMessage =>
        RequiredAdditionalStaffCount == 0
            ? "추가 밤 근무자가 필요하지 않습니다."
            : $"추가 밤 근무자 필요 인원 {RequiredAdditionalStaffCount}명 · 선택 인원 {SelectedNightDelegateCount}명";

    private void UpdateAdditionalStaffCount()
    {
        int daysInMonth = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        int leaderCount = StaffList.Count(staff => staff.Role == NurseRole.Leader);
        AdditionalNightShiftCount = Math.Max(0, (daysInMonth * 2) - (leaderCount * 4));
        RequiredAdditionalStaffCount = (int)Math.Ceiling(AdditionalNightShiftCount / 15d);
        SelectedNightDelegateCount = NightDelegateList.Count(item => item.IsSelected);
        OnPropertyChanged(nameof(AdditionalStaffMessage));
    }

    public int[] AvailableYears { get; } = [2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    public string[] ShiftOptions { get; } = [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Mid, ShiftCodes.Off, ShiftCodes.WantedOff];

    public void LoadStaffAndSetupMonth()
    {
        // 계산 중에 다른 탭에 다녀와도 진행 중인 화면을 유지한다.
        if (IsGenerating)
        {
            return;
        }

        var staff = _databaseService.GetAllStaff();
        StaffList = new ObservableCollection<StaffMemberEntity>(staff);

        // Populate night delegates selection (General/Newbie staff)
        var nonLeaders = staff.Where(s => s.Role != NurseRole.Leader).ToList();
        var delegateItems = nonLeaders.Select(s => new DelegateSelectionItem(s, isSelected: true)).ToList();
        foreach (var item in delegateItems)
        {
            item.PropertyChanged += (_, _) => UpdateAdditionalStaffCount();
        }
        NightDelegateList = new ObservableCollection<DelegateSelectionItem>(delegateItems);
        UpdateAdditionalStaffCount();

        // Days in month
        int days = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        DaysHeader = new ObservableCollection<int>(Enumerable.Range(1, days));

        // Check if there is already a confirmed schedule in SQLite
        CheckAndLoadConfirmedSchedule();
    }

    // 계산 중에 다시 불러오면 화면의 중간 결과와 저장된 확정본이 섞인다.
    private bool CanRefreshMonth => !IsGenerating;

    [RelayCommand(CanExecute = nameof(CanRefreshMonth))]
    private void RefreshMonth()
    {
        int days = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        DaysHeader = new ObservableCollection<int>(Enumerable.Range(1, days));
        UpdateAdditionalStaffCount();
        CheckAndLoadConfirmedSchedule();
    }

    [RelayCommand]
    private void RandomizeSeed()
    {
        RandomSeed = new Random().Next(1, 999999);
    }

    private static int CreateSeed()
    {
        return Math.Max(1, unchecked((int)(DateTime.UtcNow.Ticks & 0x7FFFFFFF)));
    }

    public void CheckAndLoadConfirmedSchedule()
    {
        var confirmed = _databaseService.GetConfirmedSchedule(SelectedYear, SelectedMonth);
        if (confirmed.Count > 0)
        {
            var assignments = confirmed
                .GroupBy(c => c.StaffMemberId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.ShiftCode));

            var manualEdits = confirmed
                .Where(c => c.IsManualEdit)
                .GroupBy(c => c.StaffMemberId)
                .ToDictionary(g => g.Key, g => g.Select(c => c.Day).ToHashSet());

            DisplaySchedule(assignments, manualEdits);
            HasConfirmedSchedule = true;
            HasCandidate = true;
            HasError = false;
            DiagnosticBottlenecks.Clear();
            StatusMessage = $"{SelectedYear}년 {SelectedMonth}월 저장된 확정 스케줄을 불러왔습니다.";
        }
        else
        {
            HasConfirmedSchedule = false;
            HasCandidate = false;
            RosterRows.Clear();
            SummaryRows.Clear();
            ValidationWarnings.Clear();
            DiagnosticBottlenecks.Clear();
            HasError = false;
            StatusMessage = $"{SelectedYear}년 {SelectedMonth}월 확정 스케줄이 없습니다. 새로 생성해 주세요.";
        }
    }

    [RelayCommand]
    private async Task GenerateScheduleAsync()
    {
        if (StaffList.Count < 6)
        {
            SetStatus("최소 6명 이상의 간호사가 필요합니다.", isError: true);
            return;
        }

        IsGenerating = true;
        // 생성 중에는 화면의 중간 결과를 확정·내보내기하지 못하고, 이전 확정본으로 보이지도 않게 한다.
        HasCandidate = false;
        HasConfirmedSchedule = false;
        HasError = false;
        RandomSeed = CreateSeed();
        StatusMessage = "스케줄을 계산하는 중입니다...";
        ValidationWarnings.Clear();
        DiagnosticBottlenecks.Clear();

        var selectedDelegates = NightDelegateList.Where(d => d.IsSelected).Select(d => d.Staff.Id).ToHashSet();
        var wanted = _databaseService.GetWantedOffs(SelectedYear, SelectedMonth);
        var carryover = _databaseService.GetCarryover(SelectedYear, SelectedMonth, StaffList);

        var request = new ScheduleRequest
        {
            Year = SelectedYear,
            Month = SelectedMonth,
            StaffMembers = StaffList.ToList(),
            WantedRequests = wanted,
            LeaderNightDelegates = selectedDelegates,
            Carryover = carryover,
            RandomSeed = RandomSeed
        };

        using var cts = new CancellationTokenSource();
        _generationCts = cts;
        var progress = new Progress<ScheduleProgress>(p =>
        {
            // 완료 뒤 늦게 도착한 중간 결과는 버린다.
            if (!ReferenceEquals(_generationCts, cts) || cts.IsCancellationRequested)
            {
                return;
            }

            DisplaySchedule(p.Assignments);
            StatusMessage = $"더 공정한 스케줄을 찾는 중입니다. 후보 {p.SolutionCount}번째, {p.ElapsedSeconds:0.0}초 경과. 지금 멈추면 화면의 스케줄을 사용합니다.";
        });
        IProgress<ScheduleProgress> reporter = progress;

        ScheduleResult result;
        try
        {
            result = await Task.Run(() => _schedulerEngine.GenerateSchedule(request, reporter.Report, cts.Token));
        }
        finally
        {
            _generationCts = null;
            IsGenerating = false;
        }

        // 계산하는 동안 직원을 고치거나 지웠으면 결과가 지금 직원과 맞지 않으므로 쓰지 않는다.
        if (!IsSameStaff(request.StaffMembers, _databaseService.GetAllStaff()))
        {
            LoadStaffAndSetupMonth();
            SetStatus("스케줄을 계산하는 동안 직원 정보가 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요.", isError: true);
            return;
        }

        if (result.IsFeasible)
        {
            HasCandidate = true;
            DisplaySchedule(result.Assignments);
            ValidationWarnings = new ObservableCollection<ValidationWarning>(result.Warnings);
            string outcome = DescribeOutcome(result);
            StatusMessage = result.Warnings.Count == 0
                ? $"{SelectedYear}년 {SelectedMonth}월: {outcome}"
                : $"{SelectedYear}년 {SelectedMonth}월: {outcome} 확인할 내용 {result.Warnings.Count}건이 있습니다.";
        }
        else
        {
            // 실패해도 저장된 확정본은 그대로이므로 다시 불러와 화면과 저장 상태를 맞춘다.
            CheckAndLoadConfirmedSchedule();
            HasError = true;
            StatusMessage = HasConfirmedSchedule
                ? $"{result.ErrorMessage ?? "스케줄 생성 실패"} 저장된 확정 스케줄을 그대로 보여 줍니다."
                : result.ErrorMessage ?? "스케줄 생성 실패";
            DiagnosticBottlenecks = new ObservableCollection<string>(result.DiagnosticBottlenecks);
        }
    }

    internal static string DescribeOutcome(ScheduleResult result) => result switch
    {
        { IsFairnessSkipped: true } => "규칙은 모두 지키지만 근무 횟수는 고르게 맞추지 못한 스케줄입니다. 다시 만들면 더 고른 스케줄이 나올 수 있습니다.",
        { IsOptimal: true } => "가장 공정한 스케줄을 만들었습니다.",
        { StoppedByUser: true } => "생성을 멈추고 지금까지 찾은 가장 공정한 스케줄을 사용합니다.",
        _ => $"시간 한도({CpSatSolverSettings.MaxTimeInSeconds:0}초) 안에서 찾은 가장 공정한 스케줄입니다.",
    };

    private static bool IsSameStaff(IEnumerable<StaffMemberEntity> before, IEnumerable<StaffMemberEntity> after) =>
        before.Select(s => (s.Id, s.Name, s.Role, s.Team, s.MaxConsecutiveDays))
            .SequenceEqual(after.Select(s => (s.Id, s.Name, s.Role, s.Team, s.MaxConsecutiveDays)));

    [RelayCommand]
    private void StopGeneration()
    {
        _generationCts?.Cancel();
        StatusMessage = "생성을 멈추는 중입니다...";
    }

    private void DisplaySchedule(
        Dictionary<uint, Dictionary<int, string>> assignments,
        Dictionary<uint, HashSet<int>>? manualEdits = null)
    {
        int daysInMonth = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        var wantedDays = _databaseService
            .GetWantedOffs(SelectedYear, SelectedMonth)
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();
        var rows = new List<RosterRowViewModel>();

        foreach (var staff in StaffList)
        {
            var cells = new List<RosterCellViewModel>();
            for (int d = 1; d <= daysInMonth; d++)
            {
                string shift = ShiftCodes.Off;
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(d, out var code))
                {
                    shift = code;
                }

                if (wantedDays.Contains((staff.Id, d)) && ShiftCodes.IsOff(shift))
                {
                    shift = ShiftCodes.WantedOff;
                }

                bool isManual = manualEdits != null &&
                                manualEdits.TryGetValue(staff.Id, out var daySet) &&
                                daySet.Contains(d);

                cells.Add(new RosterCellViewModel(staff.Id, d, shift, isManual));
            }

            rows.Add(new RosterRowViewModel(staff, cells));
        }

        RosterRows = new ObservableCollection<RosterRowViewModel>(rows);
        UpdateSummaryRows();
        RunRealTimeValidation();
    }

    public void OnCellShiftChanged(RosterCellViewModel cell, string newShift)
    {
        if (cell.ShiftCode == newShift) return;

        cell.ShiftCode = newShift;
        cell.IsManualEdit = true;

        var row = RosterRows.FirstOrDefault(r => r.Staff.Id == cell.StaffId);
        row?.RecalculateCounts();

        UpdateSummaryRows();
        RunRealTimeValidation();
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        HasError = isError;
        if (!isError)
        {
            DiagnosticBottlenecks.Clear();
        }
    }

    private void UpdateSummaryRows()
    {
        int daysInMonth = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        var dCounts = new List<int>();
        var eCounts = new List<int>();
        var nCounts = new List<int>();
        var mCounts = new List<int>();
        var offCounts = new List<int>();

        for (int d = 1; d <= daysInMonth; d++)
        {
            int dTotal = 0, eTotal = 0, nTotal = 0, mTotal = 0, offTotal = 0;
            foreach (var row in RosterRows)
            {
                var cell = row.Cells.FirstOrDefault(c => c.Day == d);
                string code = cell?.ShiftCode ?? ShiftCodes.Off;
                switch (code)
                {
                    case ShiftCodes.Day: dTotal++; break;
                    case ShiftCodes.Evening: eTotal++; break;
                    case ShiftCodes.Night: nTotal++; break;
                    case ShiftCodes.Mid: mTotal++; break;
                    default: offTotal++; break;
                }
            }

            dCounts.Add(dTotal);
            eCounts.Add(eTotal);
            nCounts.Add(nTotal);
            mCounts.Add(mTotal);
            offCounts.Add(offTotal);
        }

        var list = new List<DailySummaryRowViewModel>
        {
            new() { SummaryType = "낮 (D)", DailyCounts = new ObservableCollection<int>(dCounts) },
            new() { SummaryType = "저녁 (E)", DailyCounts = new ObservableCollection<int>(eCounts) },
            new() { SummaryType = "밤 (N)", DailyCounts = new ObservableCollection<int>(nCounts) },
            new() { SummaryType = "M", DailyCounts = new ObservableCollection<int>(mCounts) },
            new() { SummaryType = "휴무 (OFF·W)", DailyCounts = new ObservableCollection<int>(offCounts) },
        };

        SummaryRows = new ObservableCollection<DailySummaryRowViewModel>(list);
    }

    private void RunRealTimeValidation()
    {
        int daysInMonth = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
        var assignments = new Dictionary<uint, Dictionary<int, string>>();

        foreach (var row in RosterRows)
        {
            assignments[row.Staff.Id] = [];
            foreach (var cell in row.Cells)
            {
                assignments[row.Staff.Id][cell.Day] = cell.ShiftCode;
            }
        }

        var delegates = NightDelegateList.Where(d => d.IsSelected).Select(d => d.Staff.Id).ToHashSet();
        var wanted = _databaseService.GetWantedOffs(SelectedYear, SelectedMonth);
        var carryover = _databaseService.GetCarryover(SelectedYear, SelectedMonth, StaffList);

        var warnings = RosterValidator.ValidateRoster(
            SelectedYear,
            SelectedMonth,
            StaffList,
            assignments,
            wanted,
            delegates,
            carryover
        );

        ValidationWarnings = new ObservableCollection<ValidationWarning>(warnings);

        // Highlight cells that have warnings
        var warningStaffDays = warnings
            .Where(w => w.StaffMemberId.HasValue && w.Day.HasValue)
            .Select(w => (StaffId: w.StaffMemberId!.Value, Day: w.Day!.Value))
            .ToHashSet();

        foreach (var row in RosterRows)
        {
            foreach (var cell in row.Cells)
            {
                cell.HasWarning = warningStaffDays.Contains((cell.StaffId, cell.Day));
            }
        }
    }

    [RelayCommand]
    private void ConfirmSchedule()
    {
        if (!HasCandidate || RosterRows.Count == 0)
        {
            SetStatus("저장할 스케줄이 없습니다.", isError: true);
            return;
        }

        var assignments = new Dictionary<uint, Dictionary<int, string>>();
        var manualEdits = new Dictionary<uint, HashSet<int>>();

        foreach (var row in RosterRows)
        {
            assignments[row.Staff.Id] = [];
            manualEdits[row.Staff.Id] = [];

            foreach (var cell in row.Cells)
            {
                assignments[row.Staff.Id][cell.Day] = cell.ShiftCode;
                if (cell.IsManualEdit)
                {
                    manualEdits[row.Staff.Id].Add(cell.Day);
                }
            }
        }

        var hardViolations = RosterValidator.ValidateRoster(
            SelectedYear,
            SelectedMonth,
            StaffList,
            assignments,
            _databaseService.GetWantedOffs(SelectedYear, SelectedMonth),
            NightDelegateList.Where(d => d.IsSelected).Select(d => d.Staff.Id).ToHashSet(),
            _databaseService.GetCarryover(SelectedYear, SelectedMonth, StaffList))
            .Where(warning => warning.IsHardViolation)
            .ToList();

        if (hardViolations.Count > 0)
        {
            ValidationWarnings = new ObservableCollection<ValidationWarning>(hardViolations);
            HasConfirmedSchedule = false;
            SetStatus($"근무 규칙을 어긴 곳이 {hardViolations.Count}건 있어 확정 저장할 수 없습니다.", isError: true);
            return;
        }

        _databaseService.SaveConfirmedSchedule(SelectedYear, SelectedMonth, assignments, manualEdits);
        HasConfirmedSchedule = true;
        SetStatus($"{SelectedYear}년 {SelectedMonth}월 스케줄을 확정 저장했습니다.");
    }

    [RelayCommand]
    private void ExportToExcel(string? targetPath = null)
    {
        if (RosterRows.Count == 0)
        {
            SetStatus("저장할 스케줄이 없습니다.", isError: true);
            return;
        }

        string path = targetPath ?? $"NurseSchedule_{SelectedYear}_{SelectedMonth:D2}.xlsx";

        var assignments = new Dictionary<uint, Dictionary<int, string>>();
        foreach (var row in RosterRows)
        {
            assignments[row.Staff.Id] = [];
            foreach (var cell in row.Cells)
            {
                assignments[row.Staff.Id][cell.Day] = cell.ShiftCode;
            }
        }

        try
        {
            _excelService.ExportScheduleToExcel(path, SelectedYear, SelectedMonth, StaffList, assignments);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            SetStatus($"스케줄 파일을 저장하지 못했습니다. 다른 프로그램에서 파일을 열어 두었거나 저장 권한이 없는지 확인해 주세요: {path}", isError: true);
            return;
        }

        SetStatus($"스케줄 파일을 저장했습니다: {path}");
    }

    public void ExportScheduleToExcel(string targetPath)
    {
        ExportToExcel(targetPath);
    }

    [RelayCommand]
    private void ImportFromExcel(string filePath)
    {
        if (!System.IO.File.Exists(filePath))
        {
            StatusMessage = "지정한 파일이 존재하지 않습니다.";
            return;
        }

        var assignments = _excelService.ImportScheduleFromExcel(filePath, SelectedYear, SelectedMonth, StaffList);
        DisplaySchedule(assignments);
        HasCandidate = true;
        StatusMessage = $"스케줄 파일을 불러왔습니다: {System.IO.Path.GetFileName(filePath)}";
    }
}
