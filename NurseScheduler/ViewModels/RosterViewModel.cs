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
using SQLite.Framework.Exceptions;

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
    private readonly string _staffName;
    private readonly Func<string, bool> _prefersLightText;

    public uint StaffId { get; }
    public int Day { get; }
    public string ShiftCode { get; }

    // 화면은 이 값들로 셀 스타일 클래스(근무 코드 색)를 고른다. 색 자체는 Models/ShiftPalette.cs가 정하고 Views/ShiftBrushes.cs가 앱 자원으로 채운다.
    public bool IsDay => ShiftCode == ShiftCodes.Day;
    public bool IsEvening => ShiftCode == ShiftCodes.Evening;
    public bool IsNight => ShiftCode == ShiftCodes.Night;
    public bool IsMid => ShiftCode == ShiftCodes.Mid;
    public bool IsWantedOff => ShiftCode == ShiftCodes.WantedOff;

    // 칸의 배경이 어두워 흰 글자와 밝은 표시(규칙 위반 고리)를 써야 하는지. 배경색 자체는 화면의 자원이 정한다.
    public bool UsesLightText => _prefersLightText(ShiftCode);

    // 색을 바꾼 뒤 칸의 표시만 다시 읽게 한다. 근무 코드는 건드리지 않는다.
    public void RefreshAppearance() => OnPropertyChanged(nameof(UsesLightText));

    public string DisplayShiftCode => ShiftCode == ShiftCodes.Off ? "/" : ShiftCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _hasWarning;

    // 읽기 전용 칸을 화면 낭독기가 읽는 이름. 직원, 날짜, 근무 뜻과 규칙 위반 여부를 담는다.
    public string AccessibleName => $"{_staffName} {Day}일 {ShiftCodes.Meaning(ShiftCode)}{(HasWarning ? ", 규칙 위반" : string.Empty)}";

    public RosterCellViewModel(
        uint staffId,
        string staffName,
        int day,
        string shiftCode = ShiftCodes.Off,
        Func<string, bool>? prefersLightText = null)
    {
        _prefersLightText = prefersLightText ?? ShiftPalette.Default.ScreenPrefersLightText;
        StaffId = staffId;
        _staffName = staffName;
        Day = day;
        ShiftCode = shiftCode;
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
    private readonly Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> _generate;
    private readonly RosterExcelService _excelService;

    public RosterViewModel(DatabaseService databaseService)
        : this(databaseService, new CpSatSchedulerEngine().GenerateSchedule)
    {
    }

    /// <param name="generate">근무표를 만드는 동작. 테스트가 솔버 대신 정해 둔 결과를 돌려주려고 바꿔 끼운다.</param>
    /// <param name="excelService">엑셀 입출력. 테스트가 읽는 중인 상태를 붙잡아 두려고 바꿔 끼운다.</param>
    internal RosterViewModel(
        DatabaseService databaseService,
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> generate,
        RosterExcelService? excelService = null)
    {
        _databaseService = databaseService;
        _generate = generate;
        Colors = new ShiftColorsViewModel(databaseService);
        Colors.PaletteChanged += RefreshCellAppearance;
        _excelService = excelService ?? new RosterExcelService();

        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;
        _shownYear = today.Year;
        _shownMonth = today.Month;

        LoadStaffAndSetupMonth();
    }

    /// <summary>근무 코드별 색 설정. 화면과 엑셀 내보내기가 같은 팔레트를 쓴다.</summary>
    public ShiftColorsViewModel Colors { get; }

    // 색만 바뀌었으므로 근무표는 그대로 두고 칸의 표시만 다시 읽는다.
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

    // 화면에 보이는 근무표의 연월. 집계, 검사, 저장, 내보내기는 선택기가 아니라 이 달에 적용한다.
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

    // 선택기만 바꿔서는 근무표를 다시 불러오지 않는다. 다시 불러오기나 만들기를 눌러야 그 달로 바뀐다.
    public string MonthMismatchHint => IsMonthMismatch
        ? $"지금 보이는 근무표는 {ShownYear}년 {ShownMonth}월입니다. {SelectedYear}년 {SelectedMonth}월을 보려면 다시 불러오기, 새로 만들려면 '스케줄 만들기'를 누르세요."
        : string.Empty;

    [ObservableProperty]
    private int _randomSeed = CreateSeed();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    [NotifyPropertyChangedFor(nameof(HasRoster))]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private bool _isGenerating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    private bool _isImporting;

    // 기존 근무표를 지워도 되는지 묻는 대화상자가 떠 있는 동안.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    private bool _isPromptOpen;

    [ObservableProperty]
    private string _promptMessage = string.Empty;

    [ObservableProperty]
    private string _promptAcceptLabel = string.Empty;

    private TaskCompletionSource<bool>? _promptAnswer;

    // 계산하거나 파일을 읽거나 대답을 기다리는 동안에는 다른 근무표를 불러오거나 만들지 못하게 한다.
    public bool IsBusy => IsGenerating || IsImporting || IsPromptOpen;

    public bool CanImport => !IsBusy;

    private CancellationTokenSource? _generationCts;

    // 실패 안내를 오류 색으로 보이기 위한 값. 진단 목록이 없는 실패도 포함한다.
    [ObservableProperty]
    private bool _hasError;

    // 화면에 저장된 근무표가 보이는지. 계산 중에 보이는 중간 결과는 저장된 근무표가 아니다.
    public bool HasRoster => RosterRows.Count > 0 && !IsGenerating;

    [ObservableProperty]
    private string _statusMessage = "스케줄을 만들거나 저장된 스케줄을 불러오세요.";

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    [ObservableProperty]
    private ObservableCollection<DelegateSelectionItem> _nightDelegateList = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRoster))]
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

        // 추가 밤 근무자 선택(일반·신규 직원)은 앱을 실행하는 동안 남아 있는 직원에 대해 유지하고, 새 직원은 선택한 채로 둔다.
        var previousChoices = NightDelegateList.ToDictionary(item => item.Staff.Id, item => item.IsSelected);
        var nonLeaders = staff.Where(s => s.Role != NurseRole.Leader).ToList();
        var delegateItems = nonLeaders
            .Select(s => new DelegateSelectionItem(s, isSelected: !previousChoices.TryGetValue(s.Id, out bool chosen) || chosen))
            .ToList();
        foreach (var item in delegateItems)
        {
            item.PropertyChanged += (_, _) => UpdateAdditionalStaffCount();
        }
        NightDelegateList = new ObservableCollection<DelegateSelectionItem>(delegateItems);
        UpdateAdditionalStaffCount();

        LoadSavedSchedule();
    }

    // 계산 중에 다시 불러오면 화면의 중간 결과와 저장된 근무표가 섞인다.
    private bool CanRefreshMonth => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefreshMonth))]
    private void RefreshMonth()
    {
        UpdateAdditionalStaffCount();
        LoadSavedSchedule();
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

    // 선택한 달의 저장된 근무표를 화면에 보인다. 직원이나 희망 휴무가 바뀌어 더는 맞지 않으면 경고도 함께 보인다.
    public void LoadSavedSchedule()
    {
        var saved = _databaseService.GetSavedSchedule(SelectedYear, SelectedMonth);
        if (saved.Count > 0)
        {
            var assignments = saved
                .GroupBy(c => c.StaffMemberId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.ShiftCode));

            DisplaySchedule(assignments);
            SetStatus(ValidationWarnings.Count == 0
                ? $"{SelectedYear}년 {SelectedMonth}월 저장된 근무표를 불러왔습니다."
                : $"{SelectedYear}년 {SelectedMonth}월 저장된 근무표를 불러왔습니다. 확인할 내용 {ValidationWarnings.Count}건이 있습니다. 직원이나 희망 휴무가 바뀌었다면 새로 만들어 다시 맞춰 보세요.");
        }
        else
        {
            ShowMonth();
            RosterRows = [];
            SummaryRows.Clear();
            ValidationWarnings.Clear();
            SetStatus($"{SelectedYear}년 {SelectedMonth}월 근무표가 없습니다. 새로 생성해 주세요.");
        }
    }

    // 기존 근무표가 있는 달을 바꾸기 전에 지워도 되는지 묻고 대답을 기다린다. 대답은 AcceptPrompt와 CancelPrompt가 준다.
    private async Task<bool> AskToReplaceAsync(string message, string acceptLabel)
    {
        var answer = new TaskCompletionSource<bool>();
        _promptAnswer = answer;
        PromptMessage = message;
        PromptAcceptLabel = acceptLabel;
        IsPromptOpen = true;
        try
        {
            return await answer.Task;
        }
        finally
        {
            IsPromptOpen = false;
            _promptAnswer = null;
        }
    }

    [RelayCommand]
    private void AcceptPrompt() => _promptAnswer?.TrySetResult(true);

    [RelayCommand]
    private void CancelPrompt() => _promptAnswer?.TrySetResult(false);

    // 화면에 보이는 근무표를 그 달의 저장본으로 바꾼다. 저장하지 못하면 저장된 근무표를 다시 보여 주고 이유를 알린다.
    private bool TrySaveShownSchedule()
    {
        try
        {
            _databaseService.ReplaceSavedSchedule(ShownYear, ShownMonth, CurrentAssignments());
            return true;
        }
        catch (SQLiteException e)
        {
            bool hadSaved = _databaseService.HasSavedSchedule(ShownYear, ShownMonth);
            LoadSavedSchedule();
            SetStatus($"근무표를 저장하지 못했습니다: {e.Message} {(hadSaved ? "이전에 저장된 근무표를 그대로 보여 줍니다." : "저장된 근무표는 없습니다.")}", isError: true);
            return false;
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

        // 솔버를 시작하기 전에 묻는다. 취소하면 화면도 저장된 근무표도 바꾸지 않는다.
        if (_databaseService.HasSavedSchedule(SelectedYear, SelectedMonth) &&
            !await AskToReplaceAsync(
                $"{SelectedYear}년 {SelectedMonth}월 근무표가 이미 있습니다. 새로 만들면 지금 근무표는 삭제됩니다. 계속할까요?",
                "삭제하고 새로 만들기"))
        {
            return;
        }

        IsGenerating = true;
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
            // 완료 뒤 늦게 도착한 중간 결과는 버린다. 중간 결과는 화면에만 보이고 저장하지 않는다.
            if (!ReferenceEquals(_generationCts, cts) || cts.IsCancellationRequested)
            {
                return;
            }

            DisplaySchedule(p.Assignments);
            StatusMessage = $"더 공정한 스케줄을 찾는 중입니다. 후보 {p.SolutionCount}번째, {p.ElapsedSeconds:0.0}초 경과. 지금 멈추면 화면의 스케줄을 저장합니다.";
        });
        IProgress<ScheduleProgress> reporter = progress;

        ScheduleResult result;
        try
        {
            result = await Task.Run(() => _generate(request, reporter.Report, cts.Token));
        }
        finally
        {
            _generationCts = null;
            IsGenerating = false;
        }

        // 계산하는 동안 직원을 고치거나 지웠으면 결과가 지금 직원과 맞지 않으므로 쓰지 않는다. 저장된 근무표는 그대로다.
        if (!IsSameStaff(request.StaffMembers, _databaseService.GetAllStaff()))
        {
            LoadStaffAndSetupMonth();
            SetStatus("스케줄을 계산하는 동안 직원 정보가 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요.", isError: true);
            return;
        }

        if (result.IsFeasible)
        {
            DisplaySchedule(result.Assignments);

            // 규칙 검사기가 하드 제약 위반을 찾은 근무표는 저장하지 않는다. 저장된 근무표가 있으면 그대로 둔다.
            var hardViolations = RosterValidator.ValidateRoster(
                    request.Year,
                    request.Month,
                    request.StaffMembers,
                    CurrentAssignments(),
                    request.WantedRequests,
                    request.LeaderNightDelegates,
                    request.Carryover)
                .Where(warning => warning.IsHardViolation)
                .ToList();
            if (hardViolations.Count > 0)
            {
                LoadSavedSchedule();
                SetStatus($"만든 근무표가 근무 규칙을 {hardViolations.Count}건 어겨 저장하지 않았습니다. 저장된 근무표는 그대로입니다. {hardViolations[0].Message}", isError: true);
                return;
            }

            if (!TrySaveShownSchedule())
            {
                return;
            }

            // 경고는 화면에 칸 표시와 함께 이미 계산해 두었다. 계산하는 동안 희망 휴무가 바뀌었으면 그 경고도 들어 있다.
            string outcome = DescribeOutcome(result);
            SetStatus(ValidationWarnings.Count == 0
                ? $"{SelectedYear}년 {SelectedMonth}월: {outcome} 저장했습니다."
                : $"{SelectedYear}년 {SelectedMonth}월: {outcome} 저장했습니다. 확인할 내용 {ValidationWarnings.Count}건이 있습니다.");
        }
        else
        {
            // 실패해도 저장된 근무표는 그대로이므로 다시 불러와 화면과 저장 상태를 맞춘다.
            LoadSavedSchedule();
            SetStatus(RosterRows.Count > 0
                ? $"{result.ErrorMessage ?? "스케줄 생성 실패"} 저장된 근무표를 그대로 보여 줍니다."
                : result.ErrorMessage ?? "스케줄 생성 실패", isError: true);
            DiagnosticBottlenecks = new ObservableCollection<string>(result.DiagnosticBottlenecks);
        }
    }

    internal static string DescribeOutcome(ScheduleResult result) => result switch
    {
        { IsFairnessSkipped: true } => "규칙은 모두 지키지만 근무 횟수는 고르게 맞추지 못한 스케줄입니다. 다시 만들면 더 고른 스케줄이 나올 수 있습니다.",
        { IsOptimal: true } => "가장 공정한 스케줄을 만들었습니다.",
        { StoppedByUser: true } => "생성을 멈췄고 지금까지 찾은 가장 공정한 스케줄입니다.",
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

    private void DisplaySchedule(Dictionary<uint, Dictionary<int, string>> assignments)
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

                cells.Add(new RosterCellViewModel(staff.Id, staff.Name, d, shift, code => Colors.Palette.ScreenPrefersLightText(code)));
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

    // 화면에 보이는 근무표의 직원별 날짜별 근무. 저장, 검사, 내보내기가 같은 값을 쓴다.
    private Dictionary<uint, Dictionary<int, string>> CurrentAssignments() =>
        RosterRows.ToDictionary(
            row => row.Staff.Id,
            row => row.Cells.ToDictionary(cell => cell.Day, cell => cell.ShiftCode));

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
        var assignments = CurrentAssignments();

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
    private void ExportToExcel(string? targetPath = null)
    {
        if (RosterRows.Count == 0)
        {
            SetStatus("내보낼 스케줄이 없습니다.", isError: true);
            return;
        }

        string path = targetPath ?? $"NurseSchedule_{ShownYear}_{ShownMonth:D2}.xlsx";

        try
        {
            _excelService.ExportScheduleToExcel(path, ShownYear, ShownMonth, StaffList, CurrentAssignments(), Colors.Palette);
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

    // 불러온 근무표는 읽은 직후 그 달의 근무표로 저장한다. 쓸 만한 내용이 없으면 화면의 근무표와 저장된 근무표를 그대로 둔다.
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

        // 희망 휴무로 신청하지 않은 날의 W는 받아들이지 않고 휴무로 둔다.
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

        // 파일을 정상적으로 읽은 뒤에 묻는다. 읽을 수 없는 파일이면 위에서 이미 끝났다.
        if (_databaseService.HasSavedSchedule(year, month) &&
            !await AskToReplaceAsync(
                $"{year}년 {month}월 근무표가 이미 있습니다. 파일의 근무표를 불러오면 지금 근무표는 삭제됩니다. 계속할까요?",
                "삭제하고 불러오기"))
        {
            return;
        }

        // 손으로 만든 이전 달 근무표도 이월에 쓰도록, 규칙을 어긴 파일도 경고와 함께 저장한다.
        DisplaySchedule(result.Assignments);
        if (!TrySaveShownSchedule())
        {
            return;
        }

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

        string message = $"스케줄 파일을 불러와 저장했습니다: {System.IO.Path.GetFileName(filePath)}.";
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
