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
    [NotifyPropertyChangedFor(nameof(UsesLightText))]
    private string _shiftCode = ShiftCodes.Off;

    // 화면은 이 값들로 셀 스타일 클래스(근무 코드 색)를 고른다. 색 자체는 Models/ShiftPalette.cs가 정하고 Views/ShiftBrushes.cs가 앱 자원으로 채운다.
    public bool IsDay => ShiftCode == ShiftCodes.Day;
    public bool IsEvening => ShiftCode == ShiftCodes.Evening;
    public bool IsNight => ShiftCode == ShiftCodes.Night;
    public bool IsMid => ShiftCode == ShiftCodes.Mid;
    public bool IsWantedOff => ShiftCode == ShiftCodes.WantedOff;

    // 칸의 배경이 어두워 흰 글자와 밝은 표시(직접 수정 막대, 포커스 테두리)를 써야 하는지. 배경색 자체는 화면의 자원이 정한다.
    public bool UsesLightText => _prefersLightText(ShiftCode);

    // 색을 바꾼 뒤 칸의 표시만 다시 읽게 한다. 근무 코드와 수정 표시는 건드리지 않는다.
    public void RefreshAppearance() => OnPropertyChanged(nameof(UsesLightText));

    public string DisplayShiftCode
    {
        get => ShiftCode == ShiftCodes.Off ? "/" : ShiftCode;
        // 사용자가 입력한 글자는 모두 RosterViewModel.TryEditCell을 거친다. 규칙 판단은 화면이 아니라 거기서 한다.
        set => _editHandler?.Invoke(this, value ?? string.Empty);
    }

    [ObservableProperty]
    private bool _isManualEdit;

    [ObservableProperty]
    private bool _hasWarning;

    private readonly Func<RosterCellViewModel, string, bool>? _editHandler;
    private readonly Func<string, bool> _prefersLightText;

    public RosterCellViewModel(
        uint staffId,
        int day,
        string shiftCode = ShiftCodes.Off,
        bool isManualEdit = false,
        Func<RosterCellViewModel, string, bool>? editHandler = null,
        Func<string, bool>? prefersLightText = null)
    {
        _prefersLightText = prefersLightText ?? ShiftPalette.Default.ScreenPrefersLightText;
        StaffId = staffId;
        Day = day;
        _shiftCode = shiftCode;
        _isManualEdit = isManualEdit;
        _editHandler = editHandler;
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
        Colors = new ShiftColorsViewModel(databaseService);
        Colors.PaletteChanged += RefreshCellAppearance;
        _schedulerEngine = new CpSatSchedulerEngine();
        _excelService = new RosterExcelService();

        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;
        _shownYear = today.Year;
        _shownMonth = today.Month;

        LoadStaffAndSetupMonth();
    }

    /// <summary>근무 코드별 색 설정. 화면과 엑셀 내보내기가 같은 팔레트를 쓴다.</summary>
    public ShiftColorsViewModel Colors { get; }

    // 색만 바뀌었으므로 근무표, 수정 표시, 확정 상태는 그대로 두고 칸의 표시만 다시 읽는다.
    private void RefreshCellAppearance()
    {
        foreach (var cell in RosterRows.SelectMany(row => row.Cells))
        {
            cell.RefreshAppearance();
        }
    }

    // 선택기에서 고른 연월. 만들기와 다시 불러오기는 이 달에 적용한다.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private int _selectedYear;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private int _selectedMonth;

    // 화면에 보이는 근무표의 연월. 수정, 집계, 검사, 확정, 내보내기는 선택기가 아니라 이 달에 적용한다.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RosterTitle))]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private int _shownYear;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RosterTitle))]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private int _shownMonth;

    public string RosterTitle => $"{ShownYear}년 {ShownMonth}월 근무표";

    // 계산 중에는 이미 고른 달을 만들고 있으므로 안내하지 않는다.
    public bool IsMonthMismatch => !IsGenerating && (ShownYear != SelectedYear || ShownMonth != SelectedMonth);

    // 선택기만 바꾸면 근무표를 다시 불러오지 않는다. 저장하지 않은 수정을 잃지 않기 위해서다.
    public string MonthMismatchHint => IsMonthMismatch
        ? $"지금 보이는 근무표는 {ShownYear}년 {ShownMonth}월입니다. {SelectedYear}년 {SelectedMonth}월을 보려면 다시 불러오기, 새로 만들려면 '스케줄 만들기'를 누르세요."
        : string.Empty;

    [ObservableProperty]
    private int _randomSeed = CreateSeed();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private bool _isGenerating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    private bool _isImporting;

    // 계산하거나 파일을 읽는 동안에는 다른 근무표를 불러오거나 만들지 못하게 한다.
    public bool IsBusy => IsGenerating || IsImporting;

    public bool CanImport => !IsBusy;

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

        // Check if there is already a confirmed schedule in SQLite
        CheckAndLoadConfirmedSchedule();
    }

    // 계산 중에 다시 불러오면 화면의 중간 결과와 저장된 확정본이 섞인다.
    private bool CanRefreshMonth => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefreshMonth))]
    private void RefreshMonth()
    {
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
            SetStatus($"{SelectedYear}년 {SelectedMonth}월 저장된 확정 스케줄을 불러왔습니다.");
        }
        else
        {
            HasConfirmedSchedule = false;
            HasCandidate = false;
            ShowMonth();
            RosterRows.Clear();
            SummaryRows.Clear();
            ValidationWarnings.Clear();
            SetStatus($"{SelectedYear}년 {SelectedMonth}월 확정 스케줄이 없습니다. 새로 생성해 주세요.");
        }
    }

    [RelayCommand]
    private async Task GenerateScheduleAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (StaffList.Count < 6)
        {
            SetStatus("최소 6명 이상의 간호사가 필요합니다.", isError: true);
            return;
        }

        IsGenerating = true;
        // 생성 중에는 화면의 중간 결과를 확정·내보내기하지 못하고, 이전 확정본으로 보이지도 않게 한다.
        HasCandidate = false;
        HasConfirmedSchedule = false;
        RandomSeed = CreateSeed();
        SetStatus("스케줄을 계산하는 중입니다...");
        ValidationWarnings.Clear();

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
            SetStatus(result.Warnings.Count == 0
                ? $"{SelectedYear}년 {SelectedMonth}월: {outcome}"
                : $"{SelectedYear}년 {SelectedMonth}월: {outcome} 확인할 내용 {result.Warnings.Count}건이 있습니다.");
        }
        else
        {
            // 실패해도 저장된 확정본은 그대로이므로 다시 불러와 화면과 저장 상태를 맞춘다.
            CheckAndLoadConfirmedSchedule();
            SetStatus(HasConfirmedSchedule
                ? $"{result.ErrorMessage ?? "스케줄 생성 실패"} 저장된 확정 스케줄을 그대로 보여 줍니다."
                : result.ErrorMessage ?? "스케줄 생성 실패", isError: true);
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
        SetStatus("생성을 멈추는 중입니다...");
    }

    private void DisplaySchedule(
        Dictionary<uint, Dictionary<int, string>> assignments,
        Dictionary<uint, HashSet<int>>? manualEdits = null)
    {
        ShowMonth();
        int daysInMonth = DateTime.DaysInMonth(ShownYear, ShownMonth);
        var wanted = _databaseService.GetWantedOffs(ShownYear, ShownMonth);
        var wantedDays = wanted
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

                cells.Add(new RosterCellViewModel(staff.Id, d, shift, isManual, TryEditCell, code => Colors.Palette.ScreenPrefersLightText(code)));
            }

            rows.Add(new RosterRowViewModel(staff, cells));
        }

        RosterRows = new ObservableCollection<RosterRowViewModel>(rows);
        UpdateSummaryRows();
        RunRealTimeValidation(wanted);
    }

    // 화면에 보이는 근무표를 선택기의 연월로 맞춘다. 근무표를 새로 채우는 모든 경로가 먼저 부른다.
    private void ShowMonth()
    {
        ShownYear = SelectedYear;
        ShownMonth = SelectedMonth;
        DaysHeader = new ObservableCollection<int>(Enumerable.Range(1, DateTime.DaysInMonth(ShownYear, ShownMonth)));
    }

    // 두벌식 자판에서 근무 코드 키에 해당하는 자모. 한글 입력 상태로 쳐도 같은 코드로 받는다.
    private static char KeyOf(char c) => c switch
    {
        'ㅇ' => 'D',
        'ㄷ' or 'ㄸ' => 'E',
        'ㅜ' => 'N',
        'ㅡ' => 'M',
        'ㅈ' or 'ㅉ' => 'W',
        'ㅐ' or 'ㅒ' => 'O',
        'ㄹ' => 'F',
        _ => c,
    };

    // 사용자가 셀에 입력한 글자를 받는 유일한 경로다. 받아들이면 수동 수정 표시, 행 합계, 일별 집계, 규칙 검사를 갱신한다.
    // 받아들이지 못한 글자는 근무표에 넣지 않고 상태 메시지로 이유를 알린다(칸의 글자는 화면이 저장된 값으로 되돌린다).
    public bool TryEditCell(RosterCellViewModel cell, string text)
    {
        var row = RosterRows.FirstOrDefault(r => r.Staff.Id == cell.StaffId);
        if (row == null || !row.Cells.Contains(cell))
        {
            return false;
        }

        // 계산 중에는 화면이 칸을 읽기 전용으로 두므로 오류 없이 무시한다.
        if (IsGenerating)
        {
            return false;
        }

        string trimmed = text.Trim();
        string input = new string(trimmed.Select(KeyOf).ToArray()).ToUpperInvariant();
        string code = input == "/" ? ShiftCodes.Off : input;
        if (trimmed.Length == 0)
        {
            SetStatus("빈 칸은 근무 코드가 아니어서 고치지 않았습니다. 휴무는 OFF 또는 /를 입력해 주세요.", isError: true);
            return false;
        }

        if (!ShiftCodes.AllShifts.Contains(code) && code != ShiftCodes.WantedOff)
        {
            SetStatus($"'{trimmed}'은(는) 근무 코드가 아니어서 고치지 않았습니다. D, E, N, M, OFF(/), W 중에서 입력해 주세요.", isError: true);
            return false;
        }

        var wanted = _databaseService.GetWantedOffs(ShownYear, ShownMonth);
        bool isWantedDay = wanted.Any(w => w.StaffMemberId == cell.StaffId && w.Day == cell.Day);
        if (code == ShiftCodes.WantedOff && !isWantedDay)
        {
            SetStatus($"'{row.Staff.Name}'은(는) {cell.Day}일을 희망 휴무로 신청하지 않아 W로 고치지 않았습니다.", isError: true);
            return false;
        }

        // 희망 휴무일의 휴무는 OFF가 아니라 W로 둔다. 불러올 때와 같은 표시다.
        if (code == ShiftCodes.Off && isWantedDay)
        {
            code = ShiftCodes.WantedOff;
        }

        if (cell.ShiftCode == code)
        {
            return true;
        }

        cell.ShiftCode = code;
        cell.IsManualEdit = true;
        row.RecalculateCounts();
        UpdateSummaryRows();
        RunRealTimeValidation(wanted);

        // 고친 근무표는 저장된 확정본과 달라졌으므로 다시 확정 저장하기 전까지 확정으로 표시하지 않는다.
        HasConfirmedSchedule = false;
        SetStatus(ValidationWarnings.Count == 0
            ? $"{row.Staff.Name} {cell.Day}일을 {code}(으)로 고쳤습니다. 저장하려면 '스케줄 확정'을 누르세요."
            : $"{row.Staff.Name} {cell.Day}일을 {code}(으)로 고쳤습니다. 확인할 내용 {ValidationWarnings.Count}건이 있습니다. 저장하려면 '스케줄 확정'을 누르세요.");
        return true;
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
        int daysInMonth = DateTime.DaysInMonth(ShownYear, ShownMonth);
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

    private void RunRealTimeValidation(IReadOnlyList<WantedOffEntity> wanted)
    {
        int daysInMonth = DateTime.DaysInMonth(ShownYear, ShownMonth);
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
        var carryover = _databaseService.GetCarryover(ShownYear, ShownMonth, StaffList);

        var warnings = RosterValidator.ValidateRoster(
            ShownYear,
            ShownMonth,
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
            ShownYear,
            ShownMonth,
            StaffList,
            assignments,
            _databaseService.GetWantedOffs(ShownYear, ShownMonth),
            NightDelegateList.Where(d => d.IsSelected).Select(d => d.Staff.Id).ToHashSet(),
            _databaseService.GetCarryover(ShownYear, ShownMonth, StaffList))
            .Where(warning => warning.IsHardViolation)
            .ToList();

        if (hardViolations.Count > 0)
        {
            ValidationWarnings = new ObservableCollection<ValidationWarning>(hardViolations);
            HasConfirmedSchedule = false;
            SetStatus($"근무 규칙을 어긴 곳이 {hardViolations.Count}건 있어 확정 저장할 수 없습니다.", isError: true);
            return;
        }

        _databaseService.SaveConfirmedSchedule(ShownYear, ShownMonth, assignments, manualEdits);
        HasConfirmedSchedule = true;
        SetStatus($"{ShownYear}년 {ShownMonth}월 스케줄을 확정 저장했습니다.");
    }

    [RelayCommand]
    private void ExportToExcel(string? targetPath = null)
    {
        if (RosterRows.Count == 0)
        {
            SetStatus("저장할 스케줄이 없습니다.", isError: true);
            return;
        }

        string path = targetPath ?? $"NurseSchedule_{ShownYear}_{ShownMonth:D2}.xlsx";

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
            _excelService.ExportScheduleToExcel(path, ShownYear, ShownMonth, StaffList, assignments, Colors.Palette);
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

    public Task ImportScheduleFromExcel(string sourcePath) => ImportFromExcelCommand.ExecuteAsync(sourcePath);

    // 불러온 근무표는 확정본이 아니라 후보다. 쓸 만한 내용이 없으면 화면의 근무표를 그대로 둔다.
    // 파일은 화면이 멈추지 않게 다른 스레드에서 읽고, 읽는 동안에는 다시 불러올 수 없다.
    [RelayCommand]
    private async Task ImportFromExcelAsync(string filePath)
    {
        if (!CanImport)
        {
            SetStatus("스케줄을 계산하는 중이거나 다른 파일을 읽는 중에는 파일을 불러올 수 없습니다.", isError: true);
            return;
        }

        if (!System.IO.File.Exists(filePath))
        {
            SetStatus("지정한 파일이 존재하지 않습니다.", isError: true);
            return;
        }

        // 읽는 동안 고른 달이나 직원이 바뀌면 읽은 내용이 지금 화면과 맞지 않는다.
        int year = SelectedYear;
        int month = SelectedMonth;
        var staff = StaffList.ToList();

        RosterImportResult result;
        IsImporting = true;
        try
        {
            result = await Task.Run(() => _excelService.ImportScheduleFromExcel(filePath, year, month, staff));
        }
        catch (RosterImportException e)
        {
            SetStatus($"{e.Message} 화면의 스케줄은 그대로 두었습니다.", isError: true);
            return;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            SetStatus($"스케줄 파일을 읽지 못했습니다. 다른 프로그램에서 파일을 잠가 두었거나 읽기 권한이 없는지 확인해 주세요: {filePath} 화면의 스케줄은 그대로 두었습니다.", isError: true);
            return;
        }
        finally
        {
            IsImporting = false;
        }

        if (IsGenerating || year != SelectedYear || month != SelectedMonth || !IsSameStaff(staff, StaffList))
        {
            SetStatus("파일을 읽는 동안 달이나 직원이 바뀌었거나 계산이 시작되어 불러오지 않았습니다. 화면의 스케줄은 그대로 두었습니다.", isError: true);
            return;
        }

        // 희망 휴무로 신청하지 않은 날의 W는 직접 고칠 때와 같이 받아들이지 않고 휴무로 둔다.
        var wantedDays = _databaseService.GetWantedOffs(year, month)
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();
        var unrequestedWanted = new List<string>();
        foreach (var (staffId, dayMap) in result.Assignments)
        {
            foreach (var day in dayMap.Where(pair => pair.Value == ShiftCodes.WantedOff && !wantedDays.Contains((staffId, pair.Key))).Select(pair => pair.Key).ToList())
            {
                dayMap[day] = ShiftCodes.Off;
                unrequestedWanted.Add($"{StaffList.First(s => s.Id == staffId).Name} {day}일");
            }
        }

        DisplaySchedule(result.Assignments);
        HasCandidate = true;
        HasConfirmedSchedule = false;
        DiagnosticBottlenecks.Clear();

        var notes = new List<string>();
        AddNote(notes, "일치하는 직원이 없어 건너뛴 행", result.UnmatchedRows);
        AddNote(notes, "다른 직원의 근무일 수 있어 건너뛴 행(다른 PC에서 만든 파일일 수 있습니다)", result.ConflictRows);
        AddNote(notes, "같은 이름의 직원이 여럿이라 구분할 수 없어 건너뛴 행", result.AmbiguousRows);
        AddNote(notes, "이름이 달라도 ID가 같아 그 직원으로 읽은 행", result.RenamedRows);
        AddNote(notes, "같은 직원이 또 나와 건너뛴 행", result.DuplicateRows);
        AddNote(notes, "파일에 없어 휴무로 채운 직원", result.MissingStaff.Select(s => s.Name).ToList());
        AddNote(notes, "알 수 없는 근무 코드라 휴무로 읽은 칸", result.UnknownCodes);
        AddNote(notes, "희망 휴무로 신청하지 않아 휴무로 읽은 W", unrequestedWanted);

        string message = $"스케줄 파일을 불러왔습니다: {System.IO.Path.GetFileName(filePath)}. 확정 전의 후보이니 확인 후 '스케줄 확정'을 누르세요.";
        if (notes.Count > 0)
        {
            message += " " + string.Join(" ", notes);
        }

        if (ValidationWarnings.Count > 0)
        {
            message += $" 확인할 내용 {ValidationWarnings.Count}건이 있습니다.";
        }

        SetStatus(message, isError: notes.Count > 0);
    }

    // 건너뛴 항목을 모두 늘어놓으면 배너가 길어지므로 앞의 3개만 보이고 나머지는 개수로 알린다.
    private static void AddNote(List<string> notes, string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        string shown = string.Join(", ", items.Take(3));
        notes.Add(items.Count > 3
            ? $"{title}: {shown} 외 {items.Count - 3}건."
            : $"{title}: {shown}.");
    }
}
