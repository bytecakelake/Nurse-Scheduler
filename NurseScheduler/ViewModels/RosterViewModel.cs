using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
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
        _prefersLightText = prefersLightText ?? ShiftPalette.Default.PrefersLightText;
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
    private readonly DiagnosticLog _log;


    public RosterViewModel(DatabaseService databaseService, PromptViewModel? prompt = null, DiagnosticLog? log = null, SettingsViewModel? settings = null)
        : this(databaseService, new CpSatSchedulerEngine().GenerateSchedule, prompt: prompt, log: log, settings: settings)
    {
    }

    /// <param name="generate">근무표를 만드는 동작. 테스트가 솔버 대신 정해 둔 결과를 돌려주려고 바꿔 끼운다.</param>
    /// <param name="excelService">엑셀 입출력. 테스트가 읽는 중인 상태를 붙잡아 두려고 바꿔 끼운다.</param>
    /// <param name="prompt">지우기 전에 묻는 대화상자. 직원 삭제와 같은 대화상자를 쓰려고 바깥에서 받는다.</param>
    /// <param name="log">진단 로그. 없으면 아무것도 남기지 않는다(테스트가 사용자 폴더를 건드리지 않게).</param>
    /// <param name="settings">앱 설정. 설정 화면과 같은 것을 받아야 바꾼 값이 다음 만들기에 닿는다. 없으면 같은 데이터베이스에서 새로 읽는다.</param>
    internal RosterViewModel(
        DatabaseService databaseService,
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> generate,
        RosterExcelService? excelService = null,
        PromptViewModel? prompt = null,
        DiagnosticLog? log = null,
        SettingsViewModel? settings = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        Settings = settings ?? new SettingsViewModel(databaseService, _log);
        _generate = generate;
        Prompt = prompt ?? new PromptViewModel();
        Prompt.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PromptViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanImport));
                OnPropertyChanged(nameof(CanChooseNightDelegates));
                RefreshMonthCommand.NotifyCanExecuteChanged();
                ReloadDeferred();
            }
        };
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

    /// <summary>앱 설정. 만들 때마다 이 설정의 지금 값을 읽는다.</summary>
    internal SettingsViewModel Settings { get; }

    /// <summary>이번에 만들 때만 쓰는 공정성 단계. 없으면 저장된 기본값을 쓴다. 만들기를 시작하면 비우므로 다음 만들기는 다시 기본값에서 시작하고, 저장된 기본값은 바뀌지 않는다.</summary>
    [ObservableProperty]
    private FairnessEffort? _oneTimeFairness;

    [ObservableProperty]
    private int _randomSeed = CreateSeed();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    [NotifyPropertyChangedFor(nameof(CanChooseNightDelegates))]
    [NotifyPropertyChangedFor(nameof(HasRoster))]
    [NotifyPropertyChangedFor(nameof(IsMonthMismatch))]
    [NotifyPropertyChangedFor(nameof(MonthMismatchHint))]
    private bool _isGenerating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshMonthCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    [NotifyPropertyChangedFor(nameof(CanChooseNightDelegates))]
    private bool _isImporting;

    /// <summary>기존 근무표를 지워도 되는지 같은 것을 묻는 대화상자. 떠 있는 동안에는 바쁜 것으로 본다.</summary>
    public PromptViewModel Prompt { get; }

    // 계산하거나 파일을 읽거나 대답을 기다리는 동안에는 다른 근무표를 불러오거나 만들지 못하게 한다.
    public bool IsBusy => IsGenerating || IsImporting || Prompt.IsOpen;

    public bool CanImport => !IsBusy;

    // 선택은 계산할 때 읽어 가므로 계산하거나 읽거나 묻는 동안에는 바꿀 수 없다.
    public bool CanChooseNightDelegates => !IsBusy;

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

    /// <summary>저장된 팀(만든 순서). 직원 목록을 불러올 때 함께 불러온다.</summary>
    public IReadOnlyList<TeamEntity> Teams { get; private set; } = [];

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
        int leaderCount = WorkingStaff(SelectedYear, SelectedMonth).Count(staff => staff.Role == NurseRole.Leader);
        AdditionalNightShiftCount = Math.Max(0, (daysInMonth * MonthTeams(SelectedYear, SelectedMonth).Count) - (leaderCount * 4));
        RequiredAdditionalStaffCount = (int)Math.Ceiling(AdditionalNightShiftCount / 15d);
        SelectedNightDelegateCount = NightDelegateList.Count(item => item.IsSelected);
        OnPropertyChanged(nameof(AdditionalStaffMessage));
    }

    public int[] AvailableYears { get; } = [2024, 2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    public void LoadStaffAndSetupMonth()
    {
        // 계산하거나 파일을 읽거나 대답을 기다리는 동안에는 진행 중인 화면을 유지하고, 끝난 뒤에 다시 불러온다.
        if (IsBusy)
        {
            _reloadPending = true;
            return;
        }

        _reloadPending = false;

        StaffList = new ObservableCollection<StaffMemberEntity>(_databaseService.GetAllStaff());
        Teams = _databaseService.GetTeams();
        RebuildNightDelegates();

        LoadSavedSchedule();
        ShowFailureAgain();
    }

    // 지운 팀까지 담은 Teams에서 그 달에 있는 팀만 고른다. 어느 팀이 있는지는 StaffRoster가 정한다.
    private List<TeamEntity> MonthTeams(int year, int month) => TeamRoster.Resolve(Teams, StaffList, year, month);

    // 화면에 불러 둔 목록이 아니라 지금 저장된 팀과 직원으로 본 그 달의 팀.
    private List<TeamEntity> SavedMonthTeams(int year, int month) =>
        TeamRoster.Resolve(_databaseService.GetTeams(), _databaseService.GetAllStaff(), year, month);

    // 퇴사한 직원까지 담은 StaffList에서 그 달에 일하는 직원만 고른다. 누가 일하는지는 StaffRoster가 정한다.
    private List<StaffMemberEntity> WorkingStaff(int year, int month) => StaffRoster.WorkingIn(StaffList, year, month);

    // 추가 밤 근무자 선택(일반·신규 직원)은 앱을 실행하는 동안 직원마다 기억하고, 새 직원은 선택한 채로 둔다.
    // 목록에는 고른 달에 일하는 직원만 보이지만 기억은 그대로라, 달을 바꿨다 돌아와도 선택이 남는다.
    private readonly Dictionary<uint, bool> _nightChoices = [];

    private void RebuildNightDelegates()
    {
        foreach (var item in NightDelegateList)
        {
            _nightChoices[item.Staff.Id] = item.IsSelected;
        }

        var delegateItems = WorkingStaff(SelectedYear, SelectedMonth)
            .Where(s => s.Role != NurseRole.Leader)
            .Select(s => new DelegateSelectionItem(s, isSelected: _nightChoices.GetValueOrDefault(s.Id, true)))
            .ToList();
        foreach (var item in delegateItems)
        {
            item.PropertyChanged += (_, _) =>
            {
                _nightChoices[item.Staff.Id] = item.IsSelected;
                UpdateAdditionalStaffCount();
            };
        }

        NightDelegateList = new ObservableCollection<DelegateSelectionItem>(delegateItems);
        UpdateAdditionalStaffCount();
    }

    // 달을 바꾸면 그 달에 일하는 직원으로 추가 밤 근무자 목록을 다시 만든다. 바쁜 동안에는 선택을 바꿀 수 없으므로 끝난 뒤 다시 불러올 때 만든다.
    partial void OnSelectedYearChanged(int value)
    {
        if (!IsBusy)
        {
            RebuildNightDelegates();
        }
    }

    partial void OnSelectedMonthChanged(int value)
    {
        if (!IsBusy)
        {
            RebuildNightDelegates();
        }
    }

    // 만들기나 불러오기가 실패한 이유. 다른 탭에서 고치고 돌아와도 보이도록, 다시 만들거나 불러오거나 새로 고칠 때까지 남긴다.
    private (int Year, int Month, string Message, string[] Causes)? _lastFailure;

    private void RememberFailure() =>
        _lastFailure = HasError ? (ShownYear, ShownMonth, StatusMessage, [.. DiagnosticBottlenecks]) : null;

    private void ShowFailureAgain()
    {
        if (_lastFailure is { } failure && failure.Year == ShownYear && failure.Month == ShownMonth)
        {
            SetStatus(failure.Message, isError: true);
            DiagnosticBottlenecks = new ObservableCollection<string>(failure.Causes);
        }
    }

    // 바쁜 동안 미뤄 둔 다시 불러오기. 직원이 그대로면 화면의 결과와 안내를 덮어쓰지 않도록 건너뛴다.
    private bool _reloadPending;

    private void ReloadDeferred()
    {
        if (!_reloadPending || IsBusy)
        {
            return;
        }

        if (IsSameStaff(StaffList, _databaseService.GetAllStaff()) && IsShowingCurrentTeams())
        {
            _reloadPending = false;
            return;
        }

        LoadStaffAndSetupMonth();
    }

    // 계산 중에 다시 불러오면 화면의 중간 결과와 저장된 근무표가 섞인다.
    private bool CanRefreshMonth => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefreshMonth))]
    private void RefreshMonth()
    {
        _lastFailure = null;
        RebuildNightDelegates();
        LoadSavedSchedule();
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

            // 저장된 근무표는 직원 정보를 보고 정한 추가 밤 근무자 선택과 상관없이 검사한다.
            DisplaySchedule(assignments, SelectedYear, SelectedMonth);
            SetStatus(ValidationWarnings.Count == 0
                ? $"{SelectedYear}년 {SelectedMonth}월 저장된 근무표를 불러왔습니다."
                : $"{SelectedYear}년 {SelectedMonth}월 저장된 근무표를 불러왔습니다. 확인할 내용 {ValidationWarnings.Count}건이 있습니다. 직원이나 희망 휴무가 바뀌었다면 새로 만들어 다시 맞춰 보세요.");
        }
        else
        {
            ShowMonth(SelectedYear, SelectedMonth);
            RosterRows = [];
            SummaryRows.Clear();
            ValidationWarnings.Clear();
            SetStatus($"{SelectedYear}년 {SelectedMonth}월 근무표가 없습니다. 새로 생성해 주세요.");
        }
    }

    // 화면에 보이는 근무표를 그 달의 저장본으로 바꾼다. 저장하지 못하면 저장된 근무표가 있을 때만 다시 보여 주고 이유를 알린다.
    // 저장 중의 어떤 실패도 명령 밖으로 던지지 않는다. 앱이 그대로 종료되기 때문이다.
    private bool TrySaveShownSchedule(int year, int month)
    {
        try
        {
            _databaseService.ReplaceSavedSchedule(year, month, CurrentAssignments());
            return true;
        }
        catch (Exception e)
        {
            // 어떤 예외든 명령 밖으로 던지지 않지만, 원본 예외는 오류에 담아 남긴다.
            var shown = StorageErrors.ShownAfterSaveFailure.Nothing;
            try
            {
                bool hadSaved = _databaseService.HasSavedSchedule(year, month);
                LoadSavedSchedule();
                if (hadSaved)
                {
                    shown = StorageErrors.ShownAfterSaveFailure.PreviousRoster;
                }
            }
            catch (Exception)
            {
                // 저장소를 읽지도 못하면 저장되지 않은 근무표를 저장됨으로 보이지 않게 비운다.
                RosterRows = [];
                SummaryRows.Clear();
                ValidationWarnings.Clear();
                shown = StorageErrors.ShownAfterSaveFailure.Cleared;
            }

            ShowError(StorageErrors.SaveRosterFailed(year, month, shown, e));
            return false;
        }
    }

    // 묻거나 읽는 동안 달이나 직원, 팀이 바뀌지 않았는지 본다. 바뀌었으면 화면의 직원과 팀 목록도 지금 것으로 다시 불러온다.
    // 팀은 번호만 비교한다. 이름이 바뀌어도 모델과 규칙은 그대로이므로 결과는 쓸 수 있고, 화면의 이름만 새로 불러온다.
    private bool IsUnchanged(int year, int month, IReadOnlyList<StaffMemberEntity> staff, IReadOnlyList<TeamEntity> teams)
    {
        bool same = IsSameStaff(staff, _databaseService.GetStaffWorkingIn(year, month)) && IsSameTeams(teams, SavedMonthTeams(year, month));
        if (!same || !IsShowingCurrentTeams())
        {
            LoadStaffAndSetupMonth();
        }

        return same && year == SelectedYear && month == SelectedMonth;
    }

    [RelayCommand]
    private async Task GenerateScheduleAsync()
    {
        try
        {
            await RunGenerationAsync();
        }
        finally
        {
            RememberFailure();
            ReloadDeferred();
        }
    }

    // 근무표를 만들 수 있는 최소 직원 수: 팀마다 낮·저녁·밤에 1명씩.
    private int MinimumStaff(int year, int month) => 3 * MonthTeams(year, month).Count;

    private async Task RunGenerationAsync()
    {
        if (IsBusy)
        {
            return;
        }

        // 묻는 동안 바뀌지 않았는지 대답 뒤에 다시 보려고 달과 직원을 먼저 적어 둔다. 직원은 그 달에 일하는 사람만이다.
        int year = SelectedYear;
        int month = SelectedMonth;
        var staff = WorkingStaff(year, month);

        int minimumStaff = MinimumStaff(year, month);
        if (staff.Count < minimumStaff)
        {
            ShowError(GenerationErrors.TooFewStaff(staff.Count, minimumStaff));
            return;
        }

        var teams = MonthTeams(year, month);

        // 솔버를 시작하기 전에 묻는다. 취소하면 화면도 저장된 근무표도 바꾸지 않는다.
        // 기존 근무표를 지우는 것과 전월 근무표가 없는 것은 한 번에 묻는다.
        var previous = new DateTime(year, month, 1).AddMonths(-1);
        bool replaces = _databaseService.HasSavedSchedule(year, month);
        bool missingPrevious = !_databaseService.HasSavedSchedule(previous.Year, previous.Month);
        if (replaces || missingPrevious)
        {
            if (!await Prompt.AskAsync(
                replaces ? "기존 근무표를 삭제할까요?" : "전월 근무표가 없습니다",
                GenerationQuestion(year, month, previous, replaces, missingPrevious),
                replaces ? "삭제하고 새로 만들기" : "그대로 만들기"))
            {
                return;
            }

            if (!IsUnchanged(year, month, staff, teams))
            {
                ShowError(GenerationErrors.InputChangedWhileAsking(teamsChanged: !IsSameTeams(teams, MonthTeams(year, month))));
                return;
            }
        }

        IsGenerating = true;
        RandomSeed = CreateSeed();
        SetStatus("스케줄을 계산하는 중입니다...");
        ValidationWarnings.Clear();

        // 이번 만들기의 설정은 지금 값이다. 계산하는 동안 바뀐 설정은 다음 만들기에 쓴다.
        var options = Settings.Current.ToGenerationOptions(OneTimeFairness);
        OneTimeFairness = null;

        var request = new ScheduleRequest
        {
            Year = year,
            Month = month,
            StaffMembers = staff,
            Teams = _databaseService.GetTeams(), // 묻는 동안 이름만 바뀌었을 수 있다. 만들지 못한 이유에 지금 이름이 나와야 한다.
            WantedRequests = GetWantedOffsWithNextMonth(year, month),
            LeaderNightDelegates = SelectedNightDelegateIds(year, month),
            Carryover = _databaseService.GetCarryover(year, month, staff),
            RandomSeed = RandomSeed,
            Options = options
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

            DisplaySchedule(p.Assignments, year, month, request.LeaderNightDelegates);
            StatusMessage = $"더 공정한 스케줄을 찾는 중입니다. {p.ElapsedSeconds:0.0}초 경과. 지금 멈추면 화면의 스케줄을 저장합니다.";
        });
        IProgress<ScheduleProgress> reporter = progress;

        ScheduleResult result;
        var duration = Stopwatch.StartNew();
        try
        {
            result = await Task.Run(() => _generate(request, reporter.Report, cts.Token));
        }
        finally
        {
            _generationCts = null;
            IsGenerating = false;
        }

        _log.Write(request, result, duration.Elapsed);

        // 계산하는 동안 입력이 바뀌었으면 결과는 지금 입력으로는 규칙을 어길 수 있으므로 쓰지 않는다. 저장된 근무표는 그대로다.
        GenerationErrors.ChangedInput changed = 0;
        bool sameStaff = IsSameStaff(request.StaffMembers, _databaseService.GetStaffWorkingIn(year, month));
        if (!sameStaff)
        {
            changed |= GenerationErrors.ChangedInput.Staff;
        }

        // 팀이 늘거나 줄었으면 결과를 쓰지 않는다. 새 팀에는 근무자가 없어 결과가 지금 규칙을 어긴다. 이름만 바뀐 것은 규칙과 무관하므로 결과를 쓰고 이름만 새로 불러온다.
        // 다만 만들지 못한 이유에는 계산을 시작할 때의 팀 이름이 들어 있으므로, 이때는 이름만 바뀌어도 쓰지 않는다.
        var currentTeams = SavedMonthTeams(year, month);
        bool sameTeams = IsSameTeams(request.MonthTeams, currentTeams);
        bool sameTeamNames = request.MonthTeams.Select(t => t.Name).SequenceEqual(currentTeams.Select(t => t.Name));
        if (!sameTeams || (!result.IsFeasible && !sameTeamNames))
        {
            changed |= GenerationErrors.ChangedInput.Teams;
        }

        if (!IsSameWantedOffs(request.WantedRequests.Where(w => w.Year == year && w.Month == month), _databaseService.GetWantedOffs(year, month)))
        {
            changed |= GenerationErrors.ChangedInput.WantedOffs;
        }

        if (!request.LeaderNightDelegates.SetEquals(SelectedNightDelegateIds(year, month)))
        {
            changed |= GenerationErrors.ChangedInput.NightDelegates;
        }

        if (changed != 0)
        {
            if (sameStaff && sameTeams && IsShowingCurrentTeams())
            {
                LoadSavedSchedule();
            }
            else
            {
                LoadStaffAndSetupMonth();
                if (_reloadPending)
                {
                    // 다른 질문이 떠 있어 미뤄졌다. 저장하지 않은 중간 결과가 저장본처럼 남지 않게 근무표는 바로 되돌린다.
                    LoadSavedSchedule();
                }
            }

            ShowError(GenerationErrors.InputChangedWhileCalculating(changed, savedRosterKept: RosterRows.Count > 0));
            return;
        }

        if (!IsShowingCurrentTeams())
        {
            LoadStaffAndSetupMonth(); // 계산하는 동안 팀 이름이 바뀌었다. 결과를 보이기 전에 화면의 팀 이름을 새로 불러온다.
        }

        if (result.IsFeasible)
        {
            DisplaySchedule(result.Assignments, year, month, request.LeaderNightDelegates);

            // 화면의 근무표가 하드 제약 위반을 하나라도 가지면 저장하지 않는다. 저장된 근무표가 있으면 그대로 둔다.
            var hardViolations = ValidationWarnings.Where(warning => warning.IsHardViolation).ToList();
            if (hardViolations.Count > 0)
            {
                LoadSavedSchedule();
                ShowError(GenerationErrors.ResultBreaksRules(hardViolations, year, month, savedRosterKept: RosterRows.Count > 0));
                return;
            }

            if (!TrySaveShownSchedule(year, month))
            {
                return;
            }

            SetStatus($"{year}년 {month}월: {DescribeOutcome(result)}");
        }
        else
        {
            // 실패해도 저장된 근무표는 그대로이므로 다시 불러와 화면과 저장 상태를 맞춘다.
            LoadSavedSchedule();
            string reason = result.Error is { } error ? ErrorTexts.Describe(error) : result.ErrorMessage ?? "스케줄 생성 실패";
            SetStatus(RosterRows.Count > 0 ? $"{reason} 저장된 근무표를 그대로 보여 줍니다." : reason, isError: true);
            DiagnosticBottlenecks = new ObservableCollection<string>(result.DiagnosticBottlenecks);
        }
    }

    // 만들기 전에 묻는 말. 낱말이 꺾이지 않게 문장마다 줄을 나눈다.
    private static string GenerationQuestion(int year, int month, DateTime previous, bool replaces, bool missingPrevious)
    {
        var lines = new List<string>();
        if (replaces)
        {
            lines.Add($"{year}년 {month}월 근무표가 이미 있습니다.");
            lines.Add("새로 만들면 지금 근무표는 삭제됩니다.");
        }

        if (missingPrevious)
        {
            if (replaces)
            {
                lines.Add(string.Empty);
            }

            lines.Add($"{previous.Year}년 {previous.Month}월 근무표가 저장되어 있지 않습니다.");
            lines.Add("전월 근무를 몰라 모두 쉬었다고 보고 만듭니다.");
            lines.Add("월초의 연속 근무 일수와 밤 근무 뒤 휴무가");
            lines.Add("실제와 어긋날 수 있습니다.");
            lines.Add("전월을 고른 뒤 '파일에서 불러오기'로");
            lines.Add("엑셀 파일의 근무표를 가져올 수 있습니다.");
        }

        lines.Add(replaces ? "계속할까요?" : "그대로 만들까요?");
        return string.Join("\n", lines);
    }

    // 다음 달 첫 며칠을 이어 갈 수 있는지 볼 때 이미 입력된 다음 달 희망 휴무도 쓴다.
    private List<WantedOffEntity> GetWantedOffsWithNextMonth(int year, int month)
    {
        var following = new DateTime(year, month, 1).AddMonths(1);
        return [.. _databaseService.GetWantedOffs(year, month), .. _databaseService.GetWantedOffs(following.Year, following.Month)];
    }

    // 고른 달에 일하는 일반·신규 직원 중 추가 밤 근무자로 고른 사람.
    private HashSet<uint> SelectedNightDelegateIds(int year, int month) =>
        WorkingStaff(year, month)
            .Where(s => s.Role != NurseRole.Leader && _nightChoices.GetValueOrDefault(s.Id, true))
            .Select(s => s.Id)
            .ToHashSet();

    private static bool IsSameWantedOffs(IEnumerable<WantedOffEntity> before, IEnumerable<WantedOffEntity> after) =>
        before.Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order()
            .SequenceEqual(after.Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order());

    internal static string DescribeOutcome(ScheduleResult result)
    {
        string saved = result switch
        {
            { IsFairnessSkipped: true, StoppedByUser: true } => "생성을 멈추고 규칙을 모두 지키는 스케줄을 저장했습니다. 근무 횟수는 아직 고르게 맞추지 못했으니, 다시 만들면 더 고른 스케줄이 나올 수 있습니다.",
            { IsFairnessSkipped: true } => "규칙은 모두 지키지만 근무 횟수는 고르게 맞추지 못한 스케줄을 만들어 저장했습니다. 다시 만들면 더 고른 스케줄이 나올 수 있습니다.",
            { IsOptimal: true } => "가장 공정한 스케줄을 만들어 저장했습니다.",
            { StopReason: ScheduleStopReason.Balanced } => "모든 비교 그룹에서 근무 횟수 차이가 1회 이하인 스케줄을 만들어 저장했습니다.",
            { StoppedByUser: true } => "생성을 멈추고 지금까지 찾은 가장 공정한 스케줄을 저장했습니다.",
            _ => "정해진 계산량 안에서 찾은 가장 공정한 스케줄을 저장했습니다.",
        };

        if (!result.NextMonthNotGuaranteed)
        {
            return saved;
        }

        int next = new DateTime(result.Year, result.Month, 1).AddMonths(1).Month;
        return $"{saved} 다만 {next}월 1~{CpSatSolverSettings.LookaheadDays}일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다. " +
               $"이대로면 {next}월 근무표를 만들지 못할 수 있으니, {next}월 희망 휴무와 추가 밤 근무자를 확인하고 다시 만들어 보세요.";
    }

    private static bool IsSameStaff(IEnumerable<StaffMemberEntity> before, IEnumerable<StaffMemberEntity> after) =>
        before.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth))
            .SequenceEqual(after.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth)));

    // 팀의 번호가 같은지만 본다(팀은 번호 순서다). 비교하는 팀은 그 달에 있는 팀이다.
    private static bool IsSameTeams(IEnumerable<TeamEntity> before, IEnumerable<TeamEntity> after) =>
        before.Select(t => t.Id).SequenceEqual(after.Select(t => t.Id));

    // 화면의 팀 이름이 저장된 이름과 같은지 본다.
    private bool IsShowingCurrentTeams() =>
        Teams.Select(t => (t.Id, t.Name, t.IsDeleted)).SequenceEqual(_databaseService.GetTeams().Select(t => (t.Id, t.Name, t.IsDeleted)));

    [RelayCommand]
    private void StopGeneration()
    {
        SetStatus("생성을 멈추는 중입니다...");
        _generationCts?.Cancel();
    }

    // 근무표를 화면에 채우고 규칙을 검사한다. nightWorkers는 방금 만든 근무표에 쓴 추가 밤 근무자 선택이다.
    // 저장하거나 가져온 근무표에는 선택이 없으므로(null) 리더가 아닌 모든 직원이 밤 근무를 할 수 있는 것으로 검사한다.
    private void DisplaySchedule(Dictionary<uint, Dictionary<int, string>> assignments, int year, int month, IReadOnlySet<uint>? nightWorkers = null)
    {
        ShowMonth(year, month);
        int daysInMonth = DateTime.DaysInMonth(ShownYear, ShownMonth);
        var wanted = _databaseService.GetWantedOffs(ShownYear, ShownMonth);
        var wantedDays = wanted
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();
        var rows = new List<RosterRowViewModel>();

        // 그 달에 일하는 직원과, 퇴사를 나중에 입력했는데도 저장된 근무표에 줄이 있는 직원을 모두 보인다. 줄을 조용히 빼지 않는다.
        foreach (var staff in StaffRoster.InRoster(StaffList, year, month, assignments.Keys))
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

                cells.Add(new RosterCellViewModel(staff.Id, staff.Name, d, shift, code => Colors.Palette.PrefersLightText(code)));
            }

            rows.Add(new RosterRowViewModel(staff, cells));
        }

        RosterRows = new ObservableCollection<RosterRowViewModel>(rows);
        UpdateSummaryRows();
        RunRealTimeValidation(wanted, nightWorkers);
    }

    // 화면에 보이는 근무표의 연월을 정한다. 근무표를 새로 채우는 모든 경로가 먼저 부른다.
    private void ShowMonth(int year, int month)
    {
        ShownYear = year;
        ShownMonth = month;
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

    // 예상한 실패를 상태 줄에 보인다. 상태 줄과 원인 목록은 한 가지 실패를 말하므로 이전 실패의 원인은 지운다.
    private void ShowError(AppError error)
    {
        _log.Error(error);
        SetStatus(ErrorTexts.Describe(error), isError: error.Severity == ErrorSeverity.Error);
        DiagnosticBottlenecks.Clear();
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

    private void RunRealTimeValidation(IReadOnlyList<WantedOffEntity> wanted, IReadOnlySet<uint>? nightWorkers)
    {
        var assignments = CurrentAssignments();

        var shownStaff = RosterRows.Select(row => row.Staff).ToList();
        var delegates = nightWorkers ?? shownStaff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet();
        var carryover = _databaseService.GetCarryover(ShownYear, ShownMonth, shownStaff);

        var warnings = RosterValidator.ValidateRoster(
            ShownYear,
            ShownMonth,
            shownStaff,
            assignments,
            wanted,
            delegates,
            carryover,
            Teams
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
            ShowError(FileErrors.ExportEmpty());
            return;
        }

        string path = targetPath ?? $"NurseSchedule_{ShownYear}_{ShownMonth:D2}.xlsx";

        try
        {
            _excelService.ExportScheduleToExcel(path, ShownYear, ShownMonth, RosterRows.Select(row => row.Staff).ToList(), CurrentAssignments(), Colors.Palette);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            ShowError(FileErrors.ExportWriteFailed(path, e));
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
        try
        {
            await RunImportAsync(filePath);
        }
        finally
        {
            RememberFailure();
            ReloadDeferred();
        }
    }

    private async Task RunImportAsync(string filePath)
    {
        if (!CanImport)
        {
            ShowError(FileErrors.ImportBusy());
            return;
        }

        if (!System.IO.File.Exists(filePath))
        {
            ShowError(FileErrors.ImportNotFound());
            return;
        }

        // 읽는 동안 고른 달이나 직원이 바뀌면 읽은 내용이 지금 화면과 맞지 않는다.
        int year = SelectedYear;
        int month = SelectedMonth;
        var allStaff = StaffList.ToList();
        var staff = WorkingStaff(year, month);
        var teams = MonthTeams(year, month);

        RosterImportResult result;
        IsImporting = true;
        try
        {
            result = await Task.Run(() => _excelService.ImportScheduleFromExcel(filePath, year, month, allStaff));
        }
        catch (RosterImportException e)
        {
            ShowError(e.Error);
            return;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            ShowError(FileErrors.ImportReadFailed(filePath, e));
            return;
        }
        finally
        {
            IsImporting = false;
        }

        if (IsGenerating || !IsUnchanged(year, month, staff, teams))
        {
            ShowError(FileErrors.ImportChangedWhileReading());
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

        var notes = new List<string>();
        AddNote(notes, "일치하는 직원이 없어 건너뛴 행", result.UnmatchedRows);
        AddNote(notes, "다른 직원의 근무일 수 있어 건너뛴 행(다른 PC에서 만든 파일일 수 있습니다)", result.ConflictRows);
        AddNote(notes, "같은 이름의 직원이 여럿이라 구분할 수 없어 건너뛴 행", result.AmbiguousRows);
        AddNote(notes, "이름이 달라도 ID가 같아 그 직원으로 읽은 행", result.RenamedRows);
        AddNote(notes, "같은 직원이 또 나와 건너뛴 행", result.DuplicateRows);
        AddNote(notes, "파일에 없어 휴무로 채운 직원", result.MissingStaff.Select(s => s.Name).ToList());
        AddNote(notes, "알 수 없는 근무 코드라 휴무로 읽은 칸", result.UnknownCodes);
        AddNote(notes, "희망 휴무로 신청하지 않아 휴무로 읽은 W", unrequestedWanted);

        // 파일을 정상적으로 읽은 뒤에 묻는다. 읽을 수 없는 파일이면 위에서 이미 끝났다.
        if (_databaseService.HasSavedSchedule(year, month))
        {
            if (Prompt.IsOpen)
            {
                ShowError(FileErrors.ImportPromptOpen());
                return;
            }

            if (!await Prompt.AskAsync("기존 근무표를 삭제할까요?", ReplaceByImportQuestion(year, month, result), "삭제하고 불러오기"))
            {
                return;
            }

            if (!IsUnchanged(year, month, staff, teams))
            {
                ShowError(FileErrors.ImportChangedWhileAsking());
                return;
            }
        }

        // 손으로 만든 이전 달 근무표도 이월에 쓰도록, 규칙을 어긴 파일도 경고와 함께 저장한다.
        DisplaySchedule(result.Assignments, year, month);
        if (!TrySaveShownSchedule(year, month))
        {
            return;
        }

        DiagnosticBottlenecks.Clear();
        _log.Info(
            "roster.imported",
            ("year", year),
            ("month", month),
            ("matchedStaff", result.Assignments.Count),
            ("skippedRows", result.UnmatchedRows.Count + result.ConflictRows.Count + result.AmbiguousRows.Count + result.DuplicateRows.Count));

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

    // 지우기 전에 묻는 말. 파일에서 가져오지 못하거나 바꿔 읽는 내용이 있으면 가장 중요한 것을 함께 알린다.
    private static string ReplaceByImportQuestion(int year, int month, RosterImportResult result)
    {
        var lines = new List<string>
        {
            $"{year}년 {month}월 근무표가 이미 있습니다.",
            "파일의 근무표를 불러오면 지금 근무표는 삭제됩니다.",
        };

        int skipped = result.UnmatchedRows.Count + result.ConflictRows.Count + result.AmbiguousRows.Count + result.DuplicateRows.Count;
        var notes = new List<string>();
        if (skipped > 0)
        {
            notes.Add($"· 건너뛰는 행 {skipped}건");
        }

        if (result.MissingStaff.Count > 0)
        {
            var names = result.MissingStaff.Select(s => s.Name).ToList();
            notes.Add($"· 파일에 없어 휴무로 채울 직원 {names.Count}명: {string.Join(", ", names.Take(2))}{(names.Count > 2 ? $" 외 {names.Count - 2}명" : string.Empty)}");
        }

        if (result.UnknownCodes.Count > 0)
        {
            notes.Add($"· 알 수 없는 근무 코드라 휴무로 읽는 칸 {result.UnknownCodes.Count}칸");
        }

        if (notes.Count > 0)
        {
            lines.Add("이 파일은 다음과 같이 읽었습니다.");
            lines.AddRange(notes);
        }

        lines.Add("계속할까요?");
        return string.Join("\n", lines);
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
