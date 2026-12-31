using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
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

public partial class RosterCellViewModel : ObservableObject
{
    private readonly string _staffName;

    public uint StaffId { get; }
    public int Day { get; }
    public string ShiftCode { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _hasWarning;

    // 읽기 전용 칸을 화면 낭독기가 읽는 이름. 직원, 날짜, 근무 뜻과 규칙 위반 여부를 담는다.
    public string AccessibleName => $"{_staffName} {Day}일 {ShiftCodes.Meaning(ShiftCode)}{(HasWarning ? ", 규칙 위반" : string.Empty)}";

    public RosterCellViewModel(uint staffId, string staffName, int day, string shiftCode = ShiftCodes.Off)
    {
        StaffId = staffId;
        _staffName = staffName;
        Day = day;
        ShiftCode = shiftCode;
    }
}

public partial class RosterRowViewModel : ObservableObject
{
    public StaffMemberEntity Staff { get; }

    /// <summary>줄 이름 칸에 보일 팀 이름. 그 달에 같은 이름의 팀이 또 있는 지운 팀은 `(삭제한 팀)`이 붙는다.</summary>
    public string TeamLabel { get; init; }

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
        TeamLabel = staff.TeamDisplayName;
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

/// <summary>근무표 화면에서 다른 화면으로 가 달라는 요청.</summary>
public enum RosterNavigation
{
    Staff,
    WantedOff,
}

/// <summary>
/// 근무표 화면. 달 이동, 저장된 근무표 보기, 옆 창(이 달의 상태)을 맡고, 만들기와 파일 입출력의 대화상자 흐름은
/// 같은 클래스의 다른 파일(<c>RosterViewModel.Generation.cs</c>, <c>RosterViewModel.Files.cs</c>)에 있다.
/// </summary>
public partial class RosterViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;
    private readonly Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> _generate;
    private readonly RosterExcelService _excelService;
    private readonly DiagnosticLog _log;
    private readonly IPathOpener _opener;

    public RosterViewModel(DatabaseService databaseService, DialogHostViewModel? dialog = null, DiagnosticLog? log = null, SettingsViewModel? settings = null, ToastViewModel? toast = null)
        : this(databaseService, new CpSatSchedulerEngine().GenerateSchedule, dialog: dialog, log: log, settings: settings, toast: toast)
    {
    }

    /// <param name="generate">근무표를 만드는 동작. 테스트가 솔버 대신 정해 둔 결과를 돌려주려고 바꿔 끼운다.</param>
    /// <param name="excelService">엑셀 입출력. 테스트가 읽는 중인 상태를 붙잡아 두려고 바꿔 끼운다.</param>
    /// <param name="dialog">대화상자 자리를 같이 쓰려고 바깥에서 받는다. 없으면 이 화면만의 자리를 만든다.</param>
    /// <param name="log">진단 로그. 없으면 아무것도 남기지 않는다(테스트가 사용자 폴더를 건드리지 않게).</param>
    /// <param name="settings">앱 설정. 설정 화면과 같은 것을 받아야 바꾼 값이 다음 만들기에 닿는다. 없으면 같은 데이터베이스에서 새로 읽는다.</param>
    /// <param name="toast">알림 자리. 없으면 이 화면만의 알림을 만든다.</param>
    /// <param name="opener">내보낸 파일과 폴더를 여는 동작. 테스트가 운영체제를 부르지 않으려고 바꿔 끼운다.</param>
    internal RosterViewModel(
        DatabaseService databaseService,
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> generate,
        RosterExcelService? excelService = null,
        DialogHostViewModel? dialog = null,
        DiagnosticLog? log = null,
        SettingsViewModel? settings = null,
        ToastViewModel? toast = null,
        IPathOpener? opener = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        Settings = settings ?? new SettingsViewModel(databaseService, _log);
        _generate = generate;
        Dialog = dialog ?? new DialogHostViewModel();
        Toast = toast ?? new ToastViewModel();
        _opener = opener ?? new SystemPathOpener();
        Dialog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DialogHostViewModel.Current))
            {
                RaiseBusyChanged();
                ReloadDeferred();
            }
        };
        Colors = new ShiftColorsViewModel(databaseService);
        Grid = new ScheduleGridSource(this);
        _excelService = excelService ?? new RosterExcelService();
        Panel.IssueChosen += OpenIssue;

        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;
        _shownYear = today.Year;
        _shownMonth = today.Month;

        LoadStaffAndSetupMonth();
    }

    /// <summary>근무 코드별 색 설정. 화면과 엑셀 내보내기가 같은 팔레트를 쓴다.</summary>
    public ShiftColorsViewModel Colors { get; }

    /// <summary>근무표 격자가 그리는 내용.</summary>
    public ScheduleGridSource Grid { get; }

    /// <summary>창 안의 대화상자 자리. 만들기, 내보내기, 불러오기와 질문이 나눠 쓴다.</summary>
    public DialogHostViewModel Dialog { get; }

    /// <summary>화면 아래의 알림 자리.</summary>
    public ToastViewModel Toast { get; }

    /// <summary>옆 창 "이 달의 상태"의 내용.</summary>
    public StatePanelViewModel Panel { get; } = new();

    /// <summary>다른 화면으로 가 달라는 요청. 화면 전환은 <c>MainViewModel</c>이 한다.</summary>
    public event Action<RosterNavigation>? NavigationRequested;

    /// <summary>창을 닫아 달라는 요청(저장하지 못한 결과를 버리고 닫기).</summary>
    public event Action? CloseRequested;

    // 옆 창(이 달의 상태)이 열려 있는지. 사용자가 상태 버튼으로 열고 닫는다.
    [ObservableProperty]
    private bool _isStatePanelOpen;

    partial void OnIsStatePanelOpenChanged(bool value)
    {
        if (!value)
        {
            Panel.MarkCurrent(null);
            Grid.ClearSpot();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenPanel))]
    private void ToggleStatePanel() => IsStatePanelOpen = !IsStatePanelOpen;

    // 상태 버튼: 근무표가 없으면 안내(만들지 못한 이유가 남아 있으면 그 이유를 볼 수 있다), 있으면 규칙을 지키는지 한눈에 알린다.
    public bool HasFailureShown => Panel.HasFailure;
    public bool HasWarnings => Panel.HasIssues;
    public bool IsStateOk => RosterRows.Count > 0 && !HasWarnings;
    public bool IsStateBad => RosterRows.Count > 0 ? HasWarnings : HasFailureShown;
    public bool IsStateNone => RosterRows.Count == 0 && !HasFailureShown;
    public bool CanOpenPanel => !IsStateNone;
    public bool HasNoRoster => RosterRows.Count == 0;

    /// <summary>
    /// 이 달의 근무표를 저장했지만 화면을 채우지 못해 비어 있다(가져오기 직후의 읽기 실패). 근무표를 새로 채우는 모든 경로가 이 상태를 지운다.
    /// 저장소를 다시 읽지 않고 알리려는 상태라, 화면의 근무표가 없어도 '근무표가 아직 없다'고 하지 않는다.
    /// </summary>
    [ObservableProperty]
    private bool _isSavedNotShown;

    partial void OnIsSavedNotShownChanged(bool value) => RaiseStateChanged();

    /// <summary>
    /// 이 달을 저장소에서 읽지 못해 화면의 근무표를 비웠다(달 이동, 다시 불러오기, 재생성의 읽기 실패). 저장된 근무표가 있는지 모르므로
    /// '근무표가 아직 없다'고 하지 않는다. 근무표를 새로 채우는 모든 경로가 이 상태를 지운다.
    /// </summary>
    [ObservableProperty]
    private bool _isUnread;

    partial void OnIsUnreadChanged(bool value) => RaiseStateChanged();

    /// <summary>근무표가 없다는 안내(희망 휴무 건수, 만들기·불러오기 버튼)를 보이는 달.</summary>
    public bool ShowsEmptyMonth => RosterRows.Count == 0 && !IsSavedNotShown && !IsUnread;

    /// <summary>저장했지만 보이지 못했다는 안내를 보이는 달.</summary>
    public bool ShowsSavedNotShown => RosterRows.Count == 0 && IsSavedNotShown;

    /// <summary>읽지 못했다는 안내를 보이는 달.</summary>
    public bool ShowsUnread => RosterRows.Count == 0 && IsUnread;

    /// <summary>위쪽의 희망 휴무·재생성 버튼. 근무표가 보이거나 저장되어 있거나, 읽지 못해 있는지 모를 때 보인다.</summary>
    public bool ShowsRosterActions => RosterRows.Count > 0 || IsSavedNotShown || IsUnread;

    public string SavedNotShownText => $"{ShownMonth}월 근무표는 저장했지만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.";

    public string UnreadText => $"{ShownMonth}월 근무표를 읽지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.";

    /// <summary>그 달에 일하는 직원이 한 명도 없다. 이때 근무표 없는 달 화면은 직원 화면으로 안내한다.</summary>
    public bool HasNoStaff => WorkingStaff(SelectedYear, SelectedMonth).Count == 0;

    public string StateText => RosterRows.Count == 0
        ? IsSavedNotShown ? "저장됨 · 표시 못 함" : IsUnread ? "읽지 못함" : HasFailureShown ? "⚠ 만들지 못함" : "근무표 없음"
        : HasWarnings ? $"⚠ 확인 필요 {Panel.Count}건" : "✓ 규칙 모두 지킴";

    public string GenerateLabel => RosterRows.Count > 0 || IsSavedNotShown ? "재생성하기" : "생성하기";

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(GenerateLabel));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasFailureShown));
        OnPropertyChanged(nameof(IsStateOk));
        OnPropertyChanged(nameof(IsStateBad));
        OnPropertyChanged(nameof(IsStateNone));
        OnPropertyChanged(nameof(CanOpenPanel));
        OnPropertyChanged(nameof(HasNoRoster));
        OnPropertyChanged(nameof(ShowsEmptyMonth));
        OnPropertyChanged(nameof(ShowsSavedNotShown));
        OnPropertyChanged(nameof(ShowsUnread));
        OnPropertyChanged(nameof(ShowsRosterActions));
        OnPropertyChanged(nameof(SavedNotShownText));
        OnPropertyChanged(nameof(UnreadText));
        OnPropertyChanged(nameof(HasNoStaff));
        OnPropertyChanged(nameof(StateText));
        ToggleStatePanelCommand.NotifyCanExecuteChanged();
        if (!CanOpenPanel)
        {
            IsStatePanelOpen = false;
        }
    }

    // 근무표를 새로 채우면 '저장했지만 보이지 못함'과 '읽지 못함' 상태는 끝난다. 실패 처리는 비운 뒤에 상태를 켠다.
    partial void OnRosterRowsChanged(ObservableCollection<RosterRowViewModel> value)
    {
        IsSavedNotShown = false;
        IsUnread = false;
        RaiseStateChanged();
    }

    /// <summary>
    /// 달 이동 버튼. 고른 달의 저장된 근무표를 바로 보이고 옆 창을 닫는다. 그 달에서 만들지 못했던 이유가 남아 있으면 옆 창에서 다시 볼 수 있다.
    /// 계산하거나 파일을 읽거나 대화상자가 떠 있는 동안에는 누를 수 없다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStepMonth))]
    private void StepMonth(int delta)
    {
        var (year, month) = MonthStep.Apply(SelectedYear, SelectedMonth, delta, AvailableYears[0], AvailableYears[^1]);
        if ((year, month) == (SelectedYear, SelectedMonth))
        {
            return;
        }

        IsStatePanelOpen = false;
        SelectedYear = year;
        SelectedMonth = month;
        LoadSavedSchedule();
    }

    private bool CanStepMonth => !IsBusy;

    /// <summary>
    /// 다른 화면(희망 휴무)에서 고른 달로 근무표의 달을 옮긴다. 달 이동 버튼과 같이 작업 중에는 옮기지 않고 false를 돌려준다.
    /// 만들기나 불러오기가 저장할 달이 작업 도중에 바뀌지 않게 하려는 것이다. 근무표는 부른 쪽이 다시 불러온다.
    /// </summary>
    internal bool TrySelectMonth(int year, int month)
    {
        if (IsBusy)
        {
            return false;
        }

        SelectedYear = year;
        SelectedMonth = month;
        return true;
    }

    // 달 이동 버튼으로 고른 연월. 만들기와 불러오기는 이 달에 적용한다.
    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private int _selectedMonth;

    // 화면에 보이는 근무표의 연월. 집계, 검사, 저장, 내보내기는 이 달에 적용한다.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RosterTitle))]
    private int _shownYear;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RosterTitle))]
    private int _shownMonth;

    /// <summary>보이는 근무표가 다루는 팀 수. 일별 인원의 기준(팀 수 × 3명)이 된다. 지운 팀은 그 팀 직원의 줄이 있는 근무표에서만 센다.</summary>
    public int ShownTeamCount { get; private set; }

    /// <summary>보이는 근무표가 쓴 휴무 기준 완화. 일별 인원의 기준(M을 없앤 달은 월·금도 팀 수 × 3명)이 된다. 완화 없이 만든 근무표는 <see cref="RosterRelaxation.None"/>이다.</summary>
    public RosterRelaxation ShownRelaxation { get; private set; } = RosterRelaxation.None;

    public string RosterTitle => $"{ShownYear}년 {ShownMonth}월 근무표";

    /// <summary>근무표가 없는 달 화면에 보이는, 그 달에 입력된 희망 휴무 건수.</summary>
    [ObservableProperty]
    private int _wantedOffCount;

    /// <summary>앱 설정. 만들 때마다 이 설정의 지금 값을 읽는다.</summary>
    internal SettingsViewModel Settings { get; }

    /// <summary>이번에 만들 때만 쓰는 공정성 단계. 없으면 저장된 기본값을 쓴다. 만들기를 시작하면 비우므로 다음 만들기는 다시 기본값에서 시작하고, 저장된 기본값은 바뀌지 않는다.</summary>
    [ObservableProperty]
    private FairnessEffort? _oneTimeFairness;

    [ObservableProperty]
    private int _randomSeed = CreateSeed();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRoster))]
    private bool _isGenerating;

    [ObservableProperty]
    private bool _isImporting;

    // 만들기, 내보내기, 불러오기 한 흐름이 대화상자 사이에서 파일을 고르는 동안에도 이어지고 있는지.
    [ObservableProperty]
    private bool _isInFlow;

    /// <summary>저장하지 못해 메모리에 남겨 둔 만든 결과가 있는지. 있는 동안에는 달이나 입력을 바꿀 수 없다.</summary>
    [ObservableProperty]
    private bool _hasKeptResult;

    partial void OnIsGeneratingChanged(bool value) => RaiseBusyChanged();

    partial void OnIsImportingChanged(bool value) => RaiseBusyChanged();

    partial void OnIsInFlowChanged(bool value) => RaiseBusyChanged();

    partial void OnHasKeptResultChanged(bool value) => RaiseBusyChanged();

    private void RaiseBusyChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanImport));
        StepMonthCommand.NotifyCanExecuteChanged();
    }

    // 계산하거나 파일을 읽거나 대답을 기다리는 동안에는 달을 옮기거나 다른 근무표를 불러오거나 만들지 못하게 한다.
    public bool IsBusy => IsGenerating || IsImporting || IsInFlow || HasKeptResult || Dialog.IsOpen;

    public bool CanImport => !IsBusy;

    // 화면에 저장된 근무표가 보이는지.
    public bool HasRoster => RosterRows.Count > 0;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // 마지막 안내가 오류인지.
    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    /// <summary>저장된 팀(만든 순서). 직원 목록을 불러올 때 함께 불러온다.</summary>
    public IReadOnlyList<TeamEntity> Teams { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRoster))]
    private ObservableCollection<RosterRowViewModel> _rosterRows = [];

    [ObservableProperty]
    private ObservableCollection<ValidationWarning> _validationWarnings = [];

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

        List<StaffMemberEntity> staff;
        List<TeamEntity> teams;
        try
        {
            staff = _databaseService.GetAllStaff();
            teams = _databaseService.GetTeams();
        }
        catch (SQLiteException e)
        {
            ShowUnread(SelectedYear, SelectedMonth);
            ShowError(StorageErrors.ReadRosterFailed(SelectedYear, SelectedMonth, StorageErrors.ReadFailedWhile.Showing, e));
            return;
        }

        StaffList = new ObservableCollection<StaffMemberEntity>(staff);
        Teams = teams;

        LoadSavedSchedule();
    }

    // 지운 팀까지 담은 Teams에서 그 달에 있는 팀만 고른다. 어느 팀이 있는지는 StaffRoster가 정한다.
    private List<TeamEntity> MonthTeams(int year, int month) => TeamRoster.Resolve(Teams, StaffList, year, month);

    // 화면에 불러 둔 목록이 아니라 지금 저장된 팀과 직원으로 본 그 달의 팀.
    private List<TeamEntity> SavedMonthTeams(int year, int month) =>
        TeamRoster.Resolve(_databaseService.GetTeams(), _databaseService.GetAllStaff(), year, month);

    // 퇴사한 직원까지 담은 StaffList에서 그 달에 일하는 직원만 고른다. 누가 일하는지는 StaffRoster가 정한다.
    private List<StaffMemberEntity> WorkingStaff(int year, int month) => StaffRoster.WorkingIn(StaffList, year, month);

    // 추가 밤 근무자 선택(일반·신규 직원)은 앱을 실행하는 동안 직원마다 기억하고, 새 직원은 선택한 채로 둔다.
    // 생성하기 대화상자가 고르며, 달을 바꿨다 돌아와도 선택이 남는다.
    private readonly Dictionary<uint, bool> _nightChoices = [];

    internal bool IsNightChosen(uint staffId) => _nightChoices.GetValueOrDefault(staffId, true);

    internal void SetNightChoice(uint staffId, bool selected) => _nightChoices[staffId] = selected;

    // 만들기가 실패한 이유. 다른 화면에서 고치고 돌아오거나 다른 달을 보고 돌아와도 보이도록, 다시 만들 때까지 남긴다.
    private (int Year, int Month, string Message, string[] Causes)? _lastFailure;

    // 바쁜 동안 미뤄 둔 다시 불러오기. 직원, 팀, 보이는 달의 희망 휴무가 그대로면 화면의 결과를 덮어쓰지 않도록 건너뛴다.
    private bool _reloadPending;

    // 화면의 근무표(없으면 그 달의 안내)를 채울 때 읽은 희망 휴무. 미룬 다시 불러오기가 희망 휴무만 바뀐 것도 알아차리게 남긴다.
    private List<WantedOffEntity> _shownWantedOffs = [];

    private void ReloadDeferred()
    {
        if (!_reloadPending || IsBusy)
        {
            return;
        }

        bool unchanged;
        try
        {
            unchanged = IsSameStaff(StaffList, _databaseService.GetAllStaff()) && IsShowingCurrentTeams() && IsShowingCurrentWantedOffs();
        }
        catch (SQLiteException)
        {
            unchanged = false; // 견주지 못했다. 다시 불러오기가 읽지 못한 것을 알린다.
        }

        if (unchanged)
        {
            _reloadPending = false;
            return;
        }

        LoadStaffAndSetupMonth();
    }

    private static int CreateSeed()
    {
        return Math.Max(1, unchecked((int)(DateTime.UtcNow.Ticks & 0x7FFFFFFF)));
    }

    // 선택한 달의 저장된 근무표를 화면에 보인다. 직원이나 희망 휴무가 바뀌어 더는 맞지 않으면 옆 창이 알린다.
    // 저장소를 읽지 못하면 던지지 않고 화면을 '읽지 못함'으로 두고 이유를 알린다.
    public void LoadSavedSchedule()
    {
        if (TryLoadSavedSchedule() is { } failure)
        {
            ShowError(StorageErrors.ReadRosterFailed(SelectedYear, SelectedMonth, StorageErrors.ReadFailedWhile.Showing, failure));
        }
    }

    // LoadSavedSchedule과 같되 알리지 않는다. 읽지 못하면 화면을 '읽지 못함'으로 두고 원인을 돌려준다. 읽었으면 null이다.
    private SQLiteException? TryLoadSavedSchedule()
    {
        try
        {
            ReadSavedSchedule();
            return null;
        }
        catch (SQLiteException e)
        {
            ShowUnread(SelectedYear, SelectedMonth);
            return e;
        }
    }

    // 그 달을 읽지 못했다. 저장된 근무표가 있는지 모르므로 근무표가 없는 달로 보이지 않게, 화면을 비우고 '읽지 못함'으로 둔다.
    // 저장소를 더 읽지 않는다(옆 창은 근무표가 없을 때 저장소를 읽지 않는다).
    private void ShowUnread(int year, int month)
    {
        ShowMonth(year, month);
        ShownRelaxation = RosterRelaxation.None;
        RosterRows = [];
        ValidationWarnings.Clear();
        _shownWantedOffs = [];
        WantedOffCount = 0;
        IsUnread = true;
        IsStatePanelOpen = false; // 옆 창에 보일 것이 없다.
        RefreshPanel();
    }

    // 희망 휴무는 한 번만 읽어 칸(W), 규칙 검사, 옆 창, 희망 휴무 건수, 미룬 다시 불러오기의 비교에 모두 쓴다.
    // 따로 읽으면 그사이 다른 곳에서 바뀐 신청이 건수에만 들어가고 칸에는 없으며, 미룬 다시 불러오기도 바뀌지 않았다고 본다.
    // 그 달의 근무표를 저장했지만 화면을 채우지 못했다. 저장소를 다시 읽지 않고 화면만 비운다. 더 읽다가 근무표가 보이면
    // '보이지 못했다'는 안내와 어긋난다. 비운 화면은 달을 옮기거나 다시 불러오면 평소대로 채워진다.
    private void ShowSavedNotShown(int year, int month)
    {
        ShowMonth(year, month);
        ShownRelaxation = RosterRelaxation.None;
        RosterRows = [];
        IsSavedNotShown = true; // '근무표가 아직 없다'가 아니라 저장했지만 보이지 못했다고 보인다.
        ValidationWarnings.Clear();
        _shownWantedOffs = [];
        try
        {
            RefreshPanel();
        }
        catch (Exception)
        {
            // 옆 창을 다시 읽지 못해도 저장한 근무표는 그대로다.
        }
    }

    private void ReadSavedSchedule()
    {
        Grid.ClearSpot();
        var saved = _databaseService.GetSavedSchedule(SelectedYear, SelectedMonth);
        var wanted = _databaseService.GetWantedOffs(SelectedYear, SelectedMonth);
        if (saved.Count > 0)
        {
            var assignments = saved
                .GroupBy(c => c.StaffMemberId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.ShiftCode));

            // 저장된 근무표는 직원 정보를 보고 정한 추가 밤 근무자 선택과 상관없이 검사한다.
            DisplaySchedule(assignments, SelectedYear, SelectedMonth, wanted: wanted);
        }
        else
        {
            ShowMonth(SelectedYear, SelectedMonth);
            ShownRelaxation = RosterRelaxation.None;
            RosterRows = [];
            ValidationWarnings.Clear();
            _shownWantedOffs = wanted;
            RefreshPanel();
        }

        WantedOffCount = wanted.Count;
    }

    // 묻거나 읽는 동안 달이나 직원, 팀이 바뀌지 않았는지 본다. 바뀌었으면 화면의 직원과 팀 목록도 지금 것으로 다시 불러온다.
    // 팀은 번호만 비교한다. 이름이 바뀌어도 모델과 규칙은 그대로이므로 결과는 쓸 수 있고, 화면의 이름만 새로 불러온다.
    private bool IsUnchanged(int year, int month, IReadOnlyList<StaffMemberEntity> staff, IReadOnlyList<TeamEntity> teams)
    {
        return InputsUnchanged(year, month, staff, teams) && year == SelectedYear && month == SelectedMonth;
    }

    // 그 달의 직원과 팀이 그대로인지만 본다(고른 달은 보지 않는다). 바뀌었으면 화면의 목록도 새로 불러온다.
    private bool InputsUnchanged(int year, int month, IReadOnlyList<StaffMemberEntity> staff, IReadOnlyList<TeamEntity> teams)
    {
        bool same = IsSameStaff(staff, _databaseService.GetStaffWorkingIn(year, month)) && IsSameTeams(teams, SavedMonthTeams(year, month));
        if (!same || !IsShowingCurrentTeams())
        {
            LoadStaffAndSetupMonth();
        }

        return same;
    }

    // 고른 달에 일하는 일반·신규 직원 중 추가 밤 근무자로 고른 사람.
    private HashSet<uint> SelectedNightDelegateIds(int year, int month) =>
        WorkingStaff(year, month)
            .Where(s => s.Role != NurseRole.Leader && IsNightChosen(s.Id))
            .Select(s => s.Id)
            .ToHashSet();

    private static bool IsSameWantedOffs(IEnumerable<WantedOffEntity> before, IEnumerable<WantedOffEntity> after) =>
        before.Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order()
            .SequenceEqual(after.Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order());

    private static bool IsSameStaff(IEnumerable<StaffMemberEntity> before, IEnumerable<StaffMemberEntity> after) =>
        before.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth, s.TenureMonths))
            .SequenceEqual(after.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth, s.TenureMonths)));

    // 팀의 번호가 같은지만 본다(팀은 번호 순서다).
    private static bool IsSameTeams(IEnumerable<TeamEntity> before, IEnumerable<TeamEntity> after) =>
        before.Select(t => t.Id).SequenceEqual(after.Select(t => t.Id));

    // 화면이 고른 달을 보이고, 그 달의 희망 휴무가 화면을 채울 때 읽은 것과 같은지 본다.
    private bool IsShowingCurrentWantedOffs() =>
        (ShownYear, ShownMonth) == (SelectedYear, SelectedMonth) && IsSameWantedOffs(_shownWantedOffs, _databaseService.GetWantedOffs(ShownYear, ShownMonth));

    // 화면의 팀 이름이 저장된 이름과 같은지 본다.
    private bool IsShowingCurrentTeams() => IsSameTeamNames(Teams, _databaseService.GetTeams());

    // 팀의 번호, 이름, 지웠는지가 모두 같은지 본다.
    private static bool IsSameTeamNames(IEnumerable<TeamEntity> before, IEnumerable<TeamEntity> after) =>
        before.Select(t => (t.Id, t.Name, t.IsDeleted)).SequenceEqual(after.Select(t => (t.Id, t.Name, t.IsDeleted)));

    // 근무표를 화면에 채우고 규칙을 검사한다. nightWorkers는 방금 만든 근무표에 쓴 추가 밤 근무자 선택이다.
    // rules는 저장하기 전에 보이는 근무표(불러온 파일)의 규칙 모음이다. 저장된 근무표는 저장된 정보가 정한다.
    // 저장하거나 가져온 근무표에는 선택이 없으므로(null) 리더가 아닌 모든 직원이 밤 근무를 할 수 있는 것으로 검사한다.
    // relaxation은 방금 만든 근무표가 쓴 휴무 기준 완화다. 주지 않으면 저장된 정보의 완화 기록을 쓴다.
    // wanted는 이미 읽은 그 달의 희망 휴무다. 주지 않으면 여기서 한 번 읽는다. 칸, 규칙 검사, 옆 창이 모두 이 목록을 쓴다.
    private void DisplaySchedule(Dictionary<uint, Dictionary<int, string>> assignments, int year, int month, IReadOnlySet<uint>? nightWorkers = null, RosterRuleSet? rules = null,
        RosterRelaxation? relaxation = null, List<WantedOffEntity>? wanted = null)
    {
        ShowMonth(year, month);
        int daysInMonth = DateTime.DaysInMonth(ShownYear, ShownMonth);
        wanted ??= _databaseService.GetWantedOffs(ShownYear, ShownMonth);
        _shownWantedOffs = wanted;
        var wantedDays = wanted
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();
        var rows = new List<RosterRowViewModel>();
        var shownTeams = TeamRoster.ResolveSaved(Teams, StaffList, year, month, assignments.Keys);
        ShownTeamCount = shownTeams.Count;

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

                cells.Add(new RosterCellViewModel(staff.Id, staff.Name, d, shift));
            }

            var team = shownTeams.FirstOrDefault(t => t.Id == staff.TeamId);
            rows.Add(new RosterRowViewModel(staff, cells) { TeamLabel = team is null ? staff.TeamDisplayName : TeamRoster.Label(team, shownTeams) });
        }

        RosterRows = new ObservableCollection<RosterRowViewModel>(rows);
        RunRealTimeValidation(wanted, nightWorkers, rules, relaxation);
    }

    // 화면에 보이는 근무표의 연월을 정한다. 근무표를 새로 채우는 모든 경로가 먼저 부른다.
    private void ShowMonth(int year, int month)
    {
        ShownYear = year;
        ShownMonth = month;
    }

    // 화면에 보이는 근무표의 직원별 날짜별 근무. 저장, 검사, 내보내기가 같은 값을 쓴다.
    private Dictionary<uint, Dictionary<int, string>> CurrentAssignments() =>
        RosterRows.ToDictionary(
            row => row.Staff.Id,
            row => row.Cells.ToDictionary(cell => cell.Day, cell => cell.ShiftCode));

    /// <summary>
    /// 예상한 실패를 알린다. 로그에 한 번 남기고, 대화상자 자리가 비어 있으면 확인 대화상자로, 아니면 알림으로 보인다.
    /// </summary>
    private void ShowError(AppError error)
    {
        _log.Error(error);
        Announce(ErrorTexts.Describe(error), isError: error.Severity == ErrorSeverity.Error);
    }

    // 사용자에게 알릴 문장 하나. 마지막 안내로 남기고, 오류는 놓치지 않게 확인 대화상자로 보인다.
    private void Announce(string message, bool isError = false, params (string Text, Action Invoke)[] actions)
    {
        StatusMessage = message;
        HasError = isError;
        if (isError && !Dialog.IsOpen)
        {
            var notice = new NoticeDialogViewModel("확인해 주세요", message);
            Dialog.Show(notice);
            _ = CloseNoticeAsync(notice);
            return;
        }

        Toast.Show(message, actions);
    }

    private async System.Threading.Tasks.Task CloseNoticeAsync(NoticeDialogViewModel notice)
    {
        await notice.Result;
        Dialog.Close(notice);
    }

    private void RunRealTimeValidation(IReadOnlyList<WantedOffEntity> wanted, IReadOnlySet<uint>? nightWorkers, RosterRuleSet? rules, RosterRelaxation? relaxation)
    {
        var savedInfo = _databaseService.GetSavedRosterInfo(ShownYear, ShownMonth);
        var shownRelaxation = relaxation ?? savedInfo?.Relaxation ?? RosterRelaxation.None;
        ShownRelaxation = shownRelaxation;
        var assignments = CurrentAssignments();

        var shownStaff = RosterRows.Select(row => row.Staff).ToList();
        var delegates = nightWorkers ?? shownStaff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet();
        var carryover = _databaseService.GetCarryover(ShownYear, ShownMonth, shownStaff);

        var warnings = RosterValidator.ValidateRoster(
            ShownYear,
            ShownMonth,
            shownStaff,
            assignments,
            // 저장된 근무표는 저장된 정보가 정한 규칙으로, 방금 만든 근무표는 지금 규칙으로 검사한다.
            nightWorkers is not null ? RosterRuleSet.Current : rules ?? RosterRuleSets.For(savedInfo),
            wanted,
            delegates,
            carryover,
            Teams,
            savedRoster: nightWorkers is null,
            relaxation: shownRelaxation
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

        RefreshPanel();
    }

    // 옆 창의 내용을 지금 화면의 근무표와 저장된 정보로 다시 만든다.
    // 읽지 못한 달에는 만들지 못했던 이유를 보이지 않는다(그사이 저장되었을 수 있다). 이유는 남겨 두어 다시 읽으면 보인다.
    private void RefreshPanel()
    {
        (string, IReadOnlyList<string>)? failure = !IsUnread && _lastFailure is { } f && f.Year == ShownYear && f.Month == ShownMonth
            ? (f.Message, f.Causes)
            : null;

        if (RosterRows.Count == 0)
        {
            Panel.Update(ShownYear, ShownMonth, [], null, null, failure);
        }
        else
        {
            var assignments = CurrentAssignments();
            var info = _databaseService.GetSavedRosterInfo(ShownYear, ShownMonth);
            var issues = RosterIssueFinder.Find(
                ShownYear, ShownMonth, StaffList, MonthTeams(ShownYear, ShownMonth), assignments, _shownWantedOffs, ValidationWarnings, info);
            int spread = RosterIssueFinder.MaxSpread(ShownYear, ShownMonth, RosterRows.Select(r => r.Staff).ToList(), MonthTeams(ShownYear, ShownMonth), assignments);
            string relaxationText = info is { Relaxation.IsNone: false }
                ? RelaxationTexts.Summary(ShownMonth, info.Relaxation, NameOfStaff)
                : string.Empty;
            Panel.Update(ShownYear, ShownMonth, issues, info, spread, failure, relaxationText);
        }

        RaiseStateChanged();
    }

    // 저장된 직원 이름. 지워진 직원이면 번호로 알린다.
    private string NameOfStaff(uint id) => StaffList.FirstOrDefault(s => s.Id == id)?.Name ?? $"직원 {id}";

    // 목록의 항목을 눌렀다. 직원과 날짜가 있으면 그 칸으로, 직원만 있으면 직원 화면으로 간다.
    private void OpenIssue(RosterIssue issue)
    {
        Panel.MarkCurrent(issue);
        if (issue.StaffId is { } staffId && issue.Day is { } day)
        {
            int row = RosterRows.ToList().FindIndex(r => r.Staff.Id == staffId);
            if (row >= 0 && day >= 1 && day <= Grid.DayCount)
            {
                Grid.Spot(row, day);
                return;
            }
        }

        Grid.ClearSpot();
        if (issue.StaffId is not null)
        {
            NavigationRequested?.Invoke(RosterNavigation.Staff);
        }
        else if (issue.Day is { } onlyDay && RosterRows.Count > 0 && onlyDay >= 1 && onlyDay <= Grid.DayCount)
        {
            Grid.Spot(0, onlyDay);
        }
    }

    /// <summary>창을 닫아도 되는지. 저장하지 못한 결과가 있으면 닫지 않고 버려도 되는지 묻는다.</summary>
    public bool TryCloseWindow()
    {
        if (!HasKeptResult)
        {
            return true;
        }

        _keptDialog?.AskBeforeClosing();
        return false;
    }
}
