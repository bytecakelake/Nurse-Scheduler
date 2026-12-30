using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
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

/// <summary>
/// 직원 화면: 검색이 되는 직원 목록 하나와, 늘 보이는 오른쪽 창(팀 구성, 직원 한 명의 입력 양식, 퇴사한 직원의 정보).
/// 퇴사 처리, 되돌리기, 삭제, 팀 관리는 같은 화면에서 대화상자와 알림으로 한다. 저장 규칙은 저장소(<see cref="DatabaseService"/>)가 지키고 여기서는 다시 만들지 않는다.
/// 양식에 바꾼 입력이 있으면 다른 직원을 고르거나 창을 닫기 전에 묻고, 다른 화면으로 갔다 와도 입력은 그대로 남는다.
/// </summary>
public partial class StaffManagementViewModel : ViewModelBase
{
    private const string DiscardTitle = "입력한 내용을 버릴까요?";
    private const string DiscardMessage = "저장하지 않은 입력이 있습니다.\n계속하면 입력한 내용이 사라집니다.";

    private readonly DatabaseService _databaseService;
    private readonly PromptViewModel _prompt;
    private readonly DiagnosticLog _log;
    private List<StaffMemberEntity> _all = [];
    private List<TeamEntity> _teams = [];
    private double _listHeight;

    // 양식을 열었을 때의 값. 지금 입력과 다르면 바꾼 입력이 있는 것이다.
    private (string Name, int TeamId, int RoleIndex, int MaxDaysIndex, string Tenure) _baseline = ("", 0, 1, 3, "");

    // 근속 월수 칸이 마지막으로 읽은 올바른 값. 잘못된 입력은 이 값으로 되돌린다.
    private int? _committedTenure;
    private bool _refreshingTenure;

    // 거절한 입력의 글자. 칸은 되돌려 두었으므로 사용자가 칸을 고치기 전까지 저장을 막는 데 쓴다(저장 단추를 누르며 포커스가 먼저 빠져나가 거절된 입력이 되돌려진 글자로 저장되지 않게).
    private string? _rejectedTenure;

    /// <param name="prompt">묻는 대화상자. 근무표 화면과 같은 대화상자 자리를 쓴다.</param>
    /// <param name="toast">저장, 퇴사, 삭제 뒤의 알림. 없으면 이 화면만의 알림을 만든다.</param>
    public StaffManagementViewModel(DatabaseService databaseService, PromptViewModel? prompt = null, DiagnosticLog? log = null, ToastViewModel? toast = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        _prompt = prompt ?? new PromptViewModel();
        Toast = toast ?? new ToastViewModel();
        LoadStaffList();
    }

    public ToastViewModel Toast { get; }

    private DialogHostViewModel Dialog => _prompt.Host;

    /// <summary>근무표 화면에서 보고 있는 달. 퇴사 처리의 처음 달, 모자란 팀 점검, 근무표를 다시 만들어야 하는지 알리는 데 쓴다.</summary>
    public Func<(int Year, int Month)> ShownMonth { get; set; } = () => (DateTime.Today.Year, DateTime.Today.Month);

    /// <summary>알림의 `근무표로 돌아가기`. 화면 전환은 <c>MainViewModel</c>이 한다.</summary>
    public event Action? RosterRequested;

    /// <summary>화면에 포커스를 옮겨 달라는 요청.</summary>
    public event Action<StaffFocusTarget, uint>? FocusRequested;

    // ---- 목록과 검색 ----

    [ObservableProperty]
    private string _query = string.Empty;

    /// <summary>퇴사한 직원도 목록에 보일지. 기본은 재직 중인 직원만 보인다.</summary>
    [ObservableProperty]
    private bool _showRetired;

    /// <summary>검색 결과. 재직 중인 직원이 먼저, 퇴사한 직원이 뒤에 나오고 각각 팀 번호, 역할, 직원 번호 순이다.</summary>
    [ObservableProperty]
    private ObservableCollection<StaffRowViewModel> _rows = [];

    [ObservableProperty]
    private string _countText = "0명";

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    private double _rowHeight = StaffListLayout.MinRowHeight;

    public string LastColumnHeader => ShowRetired ? "최대 연속 근무 / 마지막 근무 달" : "최대 연속 근무";

    partial void OnQueryChanged(string value)
    {
        SuggestionsOpen = true;
        ApplyFilter();
    }

    partial void OnShowRetiredChanged(bool value)
    {
        OnPropertyChanged(nameof(LastColumnHeader));
        if (!value && Selected is { IsRetired: true })
        {
            Deselect();
        }

        ApplyFilter();
        FitRowHeight();
    }

    /// <summary>직원 목록의 높이를 알려 줘 줄 높이를 정한다.</summary>
    public void FitRows(double listHeight)
    {
        _listHeight = listHeight;
        FitRowHeight();
    }

    private void FitRowHeight() =>
        RowHeight = StaffListLayout.RowHeight(_listHeight, _all.Count(s => ShowRetired || !s.IsRetired));

    private IEnumerable<StaffMemberEntity> Candidates => _all.Where(s => ShowRetired || !s.IsRetired);

    private List<(string Label, bool IsDeleted)> TeamLabels => [.. _teams.Select(t => (TeamRoster.Label(t, _teams), t.IsDeleted))];

    private void ApplyFilter()
    {
        var query = StaffSearch.Parse(Query, TeamLabels.Select(t => t.Label));
        Rows = new ObservableCollection<StaffRowViewModel>(Candidates
            .Where(s => StaffSearch.Matches(s, query))
            .OrderBy(s => s.IsRetired)
            .Select(s => new StaffRowViewModel(s, s.Id == Selected?.Id)));
        CountText = $"{Rows.Count}명";
        EmptyText = Candidates.Any() ? "조건에 맞는 직원이 없습니다" : "등록된 직원이 없습니다";
        OnPropertyChanged(nameof(HasNoRows));
        RefreshSuggestions();
    }

    public bool HasNoRows => Rows.Count == 0;

    // ---- 검색 제안 ----

    public ObservableCollection<StaffSuggestionItem> Suggestions { get; } = [];

    /// <summary>검색 상자에 포커스가 있어 제안을 보일 수 있는지. Esc로 닫고, 글을 쓰거나 포커스가 돌아오면 다시 연다.</summary>
    [ObservableProperty]
    private bool _suggestionsOpen;

    [ObservableProperty]
    private bool _isSuggestionListVisible;

    private int _suggestionIndex;

    partial void OnSuggestionsOpenChanged(bool value) => RefreshSuggestions();

    private void RefreshSuggestions()
    {
        var found = SuggestionsOpen ? StaffSearch.Suggest(Query, [.. Candidates], TeamLabels) : [];
        _suggestionIndex = Math.Clamp(_suggestionIndex, 0, Math.Max(0, found.Count - 1));
        Suggestions.Clear();
        for (int i = 0; i < found.Count; i++)
        {
            Suggestions.Add(new StaffSuggestionItem(found[i], i == _suggestionIndex));
        }

        IsSuggestionListVisible = Suggestions.Count > 0;
    }

    /// <summary>검색 상자에 포커스가 들어왔다.</summary>
    public void OpenSuggestions()
    {
        if (SuggestionsOpen)
        {
            RefreshSuggestions();
        }
        else
        {
            SuggestionsOpen = true;
        }
    }

    /// <summary>Esc나 포커스가 나갔을 때.</summary>
    public void CloseSuggestions() => SuggestionsOpen = false;

    /// <summary>아래, 위 방향키. 제안이 닫혀 있으면 열기만 한다. 끝에서 반대쪽 끝으로 돈다.</summary>
    public void MoveSuggestion(int delta)
    {
        if (!IsSuggestionListVisible)
        {
            OpenSuggestions();
            return;
        }

        _suggestionIndex = (_suggestionIndex + delta + Suggestions.Count) % Suggestions.Count;
        for (int i = 0; i < Suggestions.Count; i++)
        {
            Suggestions[i].IsSelected = i == _suggestionIndex;
        }
    }

    /// <summary>Enter. 제안이 보이면 고른 제안을 쓰고 true, 아니면 false.</summary>
    public bool TakeCurrentSuggestion()
    {
        if (!IsSuggestionListVisible)
        {
            return false;
        }

        TakeSuggestion(Suggestions[_suggestionIndex]);
        return true;
    }

    [RelayCommand]
    private void TakeSuggestion(StaffSuggestionItem? item)
    {
        if (item is null)
        {
            return;
        }

        _suggestionIndex = 0;
        Query = StaffSearch.Apply(Query, item.Suggestion);
        FocusRequested?.Invoke(StaffFocusTarget.SearchEnd, 0);
    }

    // ---- 팀 구성(오른쪽 창의 처음 모습) ----

    [ObservableProperty]
    private ObservableCollection<TeamCardViewModel> _teamCards = [];

    [ObservableProperty]
    private string _teamFooter = string.Empty;

    /// <summary>인원이 모자란 첫 팀의 안내 버튼(예: ⚠ 내과 부족). 모자란 팀이 없으면 비어 있다.</summary>
    [ObservableProperty]
    private string _shortTeamText = string.Empty;

    public bool HasShortTeam => ShortTeamText.Length > 0;

    partial void OnShortTeamTextChanged(string value) => OnPropertyChanged(nameof(HasShortTeam));

    private void BuildTeamCards()
    {
        var (year, month) = ShownMonth();
        var active = _all.Where(s => !s.IsRetired).ToList();
        var request = new ScheduleRequest { Year = year, Month = month, StaffMembers = active, Teams = _teams };
        var issues = InfeasibilityDiagnostics.TeamStaffing(request).ToLookup(i => i.TeamId);
        var cards = _teams.Where(t => !t.IsDeleted).Select(team =>
        {
            var members = active.Where(s => s.TeamId == team.Id).ToList();
            var found = issues[team.Id].ToList();
            return new TeamCardViewModel(
                team,
                members.Count,
                members.Count(s => s.Role == NurseRole.Leader),
                members.Count(s => s.Role == NurseRole.General),
                members.Count(s => s.Role == NurseRole.Newbie),
                string.Join(" · ", found.Select(i => i.Title)),
                string.Join("\n", found.Select(i => i.Text)));
        }).ToList();
        TeamCards = new ObservableCollection<TeamCardViewModel>(cards);
        int perDay = cards.Count * 3;
        TeamFooter = $"하루에 {perDay}명, 월요일과 금요일에는 {perDay + 1}명이 일합니다.";
        ShortTeamText = cards.FirstOrDefault(c => c.IsShort) is { } first ? $"⚠ {first.Team.Name} 부족" : string.Empty;
    }

    /// <summary>팀 구성의 팀을 눌렀다. 그 팀의 직원만 목록에 보인다.</summary>
    [RelayCommand]
    private void FilterTeam(TeamCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        Deselect();
        Query = $"{StaffSearch.TeamKey}{TeamRoster.Label(card.Team, _teams)} ";
        FocusRequested?.Invoke(StaffFocusTarget.SearchEnd, 0);
    }

    // ---- 선택과 오른쪽 창 ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRetiredPanel))]
    [NotifyPropertyChangedFor(nameof(IsTeamPanel))]
    [NotifyPropertyChangedFor(nameof(CanRetire))]
    [NotifyPropertyChangedFor(nameof(IsRetiredSelected))]
    private StaffMemberEntity? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRetiredPanel))]
    [NotifyPropertyChangedFor(nameof(IsTeamPanel))]
    [NotifyPropertyChangedFor(nameof(AddIsPrimary))]
    private bool _isFormOpen;

    /// <summary>퇴사한 직원의 정보 창.</summary>
    public bool IsRetiredPanel => !IsFormOpen && Selected is { IsRetired: true };

    /// <summary>팀 구성 창. 양식도 퇴사한 직원의 정보도 없을 때 보인다.</summary>
    public bool IsTeamPanel => !IsFormOpen && Selected is not { IsRetired: true };

    public bool CanRetire => Selected is { IsRetired: false };

    public bool IsRetiredSelected => Selected is { IsRetired: true };

    public bool AddIsPrimary => !IsFormOpen;

    private void MarkSelected()
    {
        foreach (var row in Rows)
        {
            row.IsSelected = row.Staff.Id == Selected?.Id;
        }
    }

    private void Deselect()
    {
        Selected = null;
        IsFormOpen = false;
        ClearFormErrors();
        MarkSelected();
    }

    /// <summary>목록의 직원을 눌렀다. 이미 고른 직원이면 고름을 푼다.</summary>
    [RelayCommand]
    private async Task PickAsync(StaffRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (Selected?.Id == row.Staff.Id)
        {
            await CloseAsync();
            return;
        }

        if (!await ConfirmLeaveFormAsync())
        {
            return;
        }

        Select(row.Staff);
        FocusRequested?.Invoke(StaffFocusTarget.Row, row.Staff.Id);
    }

    private void Select(StaffMemberEntity staff)
    {
        Selected = staff;
        if (staff.IsRetired)
        {
            IsFormOpen = false;
            ClearFormErrors();
        }
        else
        {
            OpenForm(staff);
        }

        MarkSelected();
    }

    /// <summary>Esc, 창의 닫기, 안내 버튼. 바꾼 입력이 있으면 먼저 묻는다.</summary>
    [RelayCommand]
    public async Task CloseAsync()
    {
        if (!await ConfirmLeaveFormAsync())
        {
            return;
        }

        uint id = Selected?.Id ?? 0;
        Deselect();
        FocusRequested?.Invoke(id == 0 ? StaffFocusTarget.Search : StaffFocusTarget.Row, id);
    }

    /// <summary>양식의 취소 버튼. 누른 사람이 입력을 버리겠다는 뜻이므로 묻지 않는다.</summary>
    [RelayCommand]
    private void CancelForm()
    {
        uint id = Selected?.Id ?? 0;
        Deselect();
        FocusRequested?.Invoke(id == 0 ? StaffFocusTarget.Search : StaffFocusTarget.Row, id);
    }

    // 양식에 바꾼 입력이 있으면 버려도 되는지 묻는다. 입력이 없거나 양식이 닫혀 있으면 묻지 않는다.
    private async Task<bool> ConfirmLeaveFormAsync() =>
        !IsFormOpen || !IsDirty || await _prompt.AskAsync(DiscardTitle, DiscardMessage, "버리기");

    // ---- 직원 양식 ----

    public NurseRole[] AvailableRoles { get; } = [NurseRole.Leader, NurseRole.General, NurseRole.Newbie];

    /// <summary>직원이 속할 수 있는 팀(지우지 않은 팀을 만든 순서대로). 재직 중인 직원만 양식을 열므로 지운 팀은 나오지 않는다.</summary>
    [ObservableProperty]
    private ObservableCollection<TeamChoice> _availableTeams = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _nameInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private TeamChoice? _selectedTeam;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyPropertyChangedFor(nameof(SelectedRole))]
    private int _roleIndex = 1;

    /// <summary>최대 연속 근무일 − 1(0~3). 선택 묶음의 번호다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyPropertyChangedFor(nameof(MaxConsecutiveDaysInput))]
    private int _maxDaysIndex = StaffMemberEntity.ConsecutiveDaysLimit - 1;

    /// <summary>근속 월수 입력칸의 글자. 입력하는 동안에는 검사하지 않고 <see cref="CommitTenure"/>가 읽는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _tenureInput = string.Empty;

    /// <summary>근속 월수 입력칸 아래의 이유. 비어 있으면 보이지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTenureError))]
    private string _tenureError = string.Empty;

    public bool HasTenureError => TenureError.Length > 0;

    partial void OnTenureInputChanged(string value)
    {
        if (!_refreshingTenure)
        {
            _rejectedTenure = null;
            if (TenureError.Length > 0)
            {
                TenureError = string.Empty;
            }
        }
    }

    /// <summary>
    /// 근속 월수 입력을 읽는다(Enter, 포커스를 잃을 때, 저장할 때). 비어 있으면 입력하지 않은 것이고, 0~<see cref="StaffMemberEntity.MaxTenureMonths"/>의
    /// 정수이면 글자를 다듬어 둔다. 읽을 수 없거나 범위를 벗어나면 입력한 글자를 넣어 이유를 보이고 칸을 마지막으로 읽은 올바른 값으로 되돌린다.
    /// </summary>
    /// <returns>입력이 올바르면 true. 거절한 입력은 칸을 고치기 전까지 계속 false다.</returns>
    public bool CommitTenure()
    {
        if (_rejectedTenure is not null)
        {
            return false; // 칸을 고치기 전에는 되돌려 둔 글자를 입력으로 받지 않는다.
        }

        string text = TenureInput.Trim();
        if (text.Length == 0)
        {
            SetTenure(null);
            return true;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int months) && months <= StaffMemberEntity.MaxTenureMonths)
        {
            SetTenure(months);
            return true;
        }

        string rejected = text;
        SetTenure(_committedTenure);
        _rejectedTenure = rejected;
        TenureError = $"근속 월수는 0~{StaffMemberEntity.MaxTenureMonths} 사이의 정수(개월)로 입력해 주세요. 입력한 값: '{rejected}'";
        return false;
    }

    // 칸을 이 값의 글자로 바꾸고 이유를 지운다.
    private void SetTenure(int? months)
    {
        _committedTenure = months;
        _refreshingTenure = true;
        TenureInput = months?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        TenureError = string.Empty;
        _refreshingTenure = false;
    }

    public NurseRole SelectedRole => AvailableRoles[Math.Clamp(RoleIndex, 0, AvailableRoles.Length - 1)];

    public int MaxConsecutiveDaysInput => MaxDaysIndex + 1;

    // 고를 수 있는 번호를 벗어나면(선택이 풀렸거나 범위 밖) 가까운 값으로 바꿔 저장하지 않고 이유를 알려 주는 데 쓴다.
    private bool IsRoleChosen => RoleIndex >= 0 && RoleIndex < AvailableRoles.Length;

    private bool IsMaxDaysChosen => MaxConsecutiveDaysInput is >= 1 and <= StaffMemberEntity.ConsecutiveDaysLimit;

    /// <summary>이름 입력칸 아래의 이유. 비어 있으면 보이지 않는다.</summary>
    [ObservableProperty]
    private string _nameError = string.Empty;

    /// <summary>저장하지 못한 이유. 비어 있으면 보이지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    private string _saveError = string.Empty;

    public bool HasNameError => NameError.Length > 0;

    public bool HasSaveError => SaveError.Length > 0;

    public string SaveLabel => HasSaveError ? "다시 저장" : "저장";

    public string FormTitle => Selected is null ? "새 직원" : "직원 정보";

    partial void OnNameErrorChanged(string value) => OnPropertyChanged(nameof(HasNameError));

    partial void OnSaveErrorChanged(string value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnNameInputChanged(string value)
    {
        if (NameError.Length > 0)
        {
            NameError = string.Empty;
        }
    }

    /// <summary>입력이 양식을 열었을 때와 다른지.</summary>
    public bool IsDirty => IsFormOpen && (NameInput, SelectedTeam?.Id ?? 0, RoleIndex, MaxDaysIndex, TenureInput.Trim()) != _baseline;

    partial void OnIsFormOpenChanged(bool value) => OnPropertyChanged(nameof(FormTitle));

    partial void OnSelectedChanged(StaffMemberEntity? value) => OnPropertyChanged(nameof(FormTitle));

    private void ClearFormErrors()
    {
        _rejectedTenure = null;
        NameError = string.Empty;
        TenureError = string.Empty;
        SaveError = string.Empty;
    }

    private void LoadTeamChoices()
    {
        AvailableTeams = new ObservableCollection<TeamChoice>(_teams
            .Where(t => !t.IsDeleted)
            .Select(t => new TeamChoice(t.Id, TeamRoster.Label(t, _teams))));
    }

    private void OpenForm(StaffMemberEntity? staff)
    {
        ClearFormErrors();
        LoadTeamChoices();
        var team = AvailableTeams.FirstOrDefault(t => t.Id == staff?.TeamId) ?? AvailableTeams.FirstOrDefault();
        int role = staff is null ? 1 : Array.IndexOf(AvailableRoles, staff.Role);
        int maxIndex = (staff?.MaxConsecutiveDays ?? StaffMemberEntity.ConsecutiveDaysLimit) - 1;
        _baseline = (staff?.Name ?? string.Empty, team?.Id ?? 0, role, maxIndex, staff?.TenureMonths?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        NameInput = _baseline.Name;
        SetTenure(staff?.TenureMonths);
        SelectedTeam = team;
        RoleIndex = role;
        MaxDaysIndex = maxIndex;
        IsFormOpen = true;
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>`직원 추가`. 바꾼 입력이 있는 양식이 열려 있으면 먼저 묻는다.</summary>
    [RelayCommand]
    private async Task AddAsync()
    {
        if (!await ConfirmLeaveFormAsync())
        {
            return;
        }

        Selected = null;
        MarkSelected();
        OpenForm(null);
        FocusRequested?.Invoke(StaffFocusTarget.Name, 0);
    }

    /// <summary>
    /// 양식의 저장. 이름이 비어 있으면 이름 칸에 이유를 보이고, 저장소가 거절하거나 저장하지 못하면 양식에 이유를 보인다. 어느 경우에도 입력은 그대로 남는다.
    /// 저장하면 알림을 보이고, 근무표를 이미 만든 달이면 다시 만들어야 한다고 함께 알린다.
    /// </summary>
    [RelayCommand]
    private void SaveStaff()
    {
        if (_rejectedTenure is not null)
        {
            FocusRequested?.Invoke(StaffFocusTarget.Tenure, 0); // 거절한 근속 월수가 그대로이므로 이유를 둔 채 저장하지 않는다.
            return;
        }

        ClearFormErrors();
        string name = NameInput.Trim();
        if (name.Length == 0)
        {
            NameError = "이름을 입력해 주세요";
            FocusRequested?.Invoke(StaffFocusTarget.Name, 0);
            return;
        }

        if (!IsRoleChosen)
        {
            SaveError = "역할을 골라 주세요";
            return;
        }

        if (!IsMaxDaysChosen)
        {
            SaveError = $"최대 연속 근무일은 1~{StaffMemberEntity.ConsecutiveDaysLimit}일 사이여야 합니다";
            return;
        }

        if (!CommitTenure())
        {
            FocusRequested?.Invoke(StaffFocusTarget.Tenure, 0);
            return;
        }

        if (SelectedTeam is null)
        {
            SaveError = "팀을 골라 주세요";
            return;
        }

        var member = new StaffMemberEntity
        {
            Id = Selected?.Id ?? 0,
            Name = name,
            Role = SelectedRole,
            TeamId = SelectedTeam.Id,
            MaxConsecutiveDays = MaxConsecutiveDaysInput,
            TenureMonths = _committedTenure,
        };

        AppError? error;
        try
        {
            error = Selected is null ? _databaseService.AddStaff(member) : _databaseService.UpdateStaff(member);
        }
        catch (SQLiteException e)
        {
            error = StaffErrors.SaveFailed(e);
        }

        if (error is not null)
        {
            _log.Error(error);
            SaveError = ErrorTexts.Describe(error);
            ReloadKeepingForm();
            return;
        }

        Deselect();
        LoadStaffList();
        Touch("저장했습니다");
        FocusRequested?.Invoke(StaffFocusTarget.Search, 0);
    }

    // 저장하지 못한 뒤 저장소의 지금 모습으로 목록과 팀을 다시 불러온다. 쓰던 입력과 고른 직원은 그대로 둔다.
    // 고른 팀이 없어졌으면 다른 팀으로 바꾸지 않고 비워 두어 다시 고르게 한다. 고치던 직원이 없어졌으면 입력을 새 직원 양식에 옮겨 이유와 함께 남긴다.
    private void ReloadKeepingForm()
    {
        var team = SelectedTeam;
        var typed = (NameInput, RoleIndex, MaxDaysIndex, TenureInput);
        string reason = SaveError;
        bool wasEditing = Selected is not null;
        LoadStaffList();
        if (wasEditing && Selected is null)
        {
            OpenForm(null);
            (NameInput, RoleIndex, MaxDaysIndex, TenureInput) = typed;
            SaveError = $"{reason} 입력한 내용은 새 직원으로 저장할 수 있습니다";
            FocusRequested?.Invoke(StaffFocusTarget.Name, 0);
        }

        if (IsFormOpen)
        {
            LoadTeamChoices();
            SelectedTeam = AvailableTeams.FirstOrDefault(t => t.Id == team?.Id);
        }
    }

    // ---- 알림과 오류 ----

    // 저장한 일을 알린다. 지금 보는 달에 만든 근무표가 있으면 다시 만들어야 한다고 알리고 근무표로 가는 버튼을 붙인다.
    private void Touch(string text)
    {
        var (year, month) = ShownMonth();
        if (_databaseService.HasSavedSchedule(year, month))
        {
            Toast.Show($"{text}. {month}월 근무표를 재생성해야 합니다", ("근무표로 돌아가기", () => RosterRequested?.Invoke()));
        }
        else
        {
            Toast.Show(text);
        }
    }

    // 보인 오류는 로그에도 남긴다. 대화상자 자리가 비어 있으면 놓치지 않게 확인 대화상자로, 아니면 알림으로 보인다.
    private void ShowError(AppError error)
    {
        _log.Error(error);
        string text = ErrorTexts.Describe(error);
        if (Dialog.IsOpen)
        {
            Toast.Show(text);
            return;
        }

        var notice = new NoticeDialogViewModel("확인해 주세요", text);
        Dialog.Show(notice);
        _ = CloseNoticeAsync(notice);
    }

    private async Task CloseNoticeAsync(NoticeDialogViewModel notice)
    {
        await notice.Result;
        Dialog.Close(notice);
    }

    // ---- 데이터 불러오기 ----

    /// <summary>저장소의 지금 직원과 팀으로 목록, 팀 구성, 양식의 팀 선택을 다시 만든다. 쓰던 검색어와 고른 직원, 양식의 입력은 그대로 둔다.</summary>
    public void LoadStaffList()
    {
        _all = _databaseService.GetAllStaff();
        _teams = _databaseService.GetTeams();
        if (Selected is { } selected)
        {
            var current = _all.FirstOrDefault(s => s.Id == selected.Id);
            if (current is null)
            {
                Deselect();
            }
            else
            {
                Selected = current;
            }
        }

        BuildTeamCards();
        ApplyFilter();
        FitRowHeight();
        MarkSelected();
    }

    // ---- 퇴사, 되돌리기, 삭제 ----

    /// <summary>`퇴사 처리`. 마지막 근무 달을 고르는 대화상자를 띄우고, 고르면 처리한 뒤 되돌리기 알림을 보인다.</summary>
    [RelayCommand]
    private async Task RetireSelectedAsync()
    {
        if (Selected is not { IsRetired: false } staff || Dialog.IsOpen)
        {
            return;
        }

        var (year, month) = ShownMonth();
        var dialog = new RetireDialogViewModel(staff.Name, year, month, _databaseService.GetSavedMonthsOf(staff.Id));
        Dialog.Show(dialog);
        var chosen = await dialog.Result;
        Dialog.Close(dialog);
        if (chosen is null || !await ConfirmLeaveFormAsync())
        {
            return;
        }

        if (RetireStaff(staff, chosen.Year, chosen.Month))
        {
            Deselect();
            string until = chosen.Year == year ? $"{chosen.Month}월" : $"{chosen.Year}년 {chosen.Month}월";
            Toast.Show($"{staff.Name} 님은 {until}까지 근무합니다", ("되돌리기", () => ReinstateStaff(staff)));
            FocusRequested?.Invoke(StaffFocusTarget.Search, 0);
        }
    }

    /// <summary>
    /// 직원을 퇴사 처리한다. 고른 달까지 근무표에 들어가고 그다음 달부터 빠진다. 지난 근무표와 희망 휴무는 그대로다.
    /// 이미 퇴사 처리한 직원이면 마지막 근무 달을 바꾼다. 처리하면 true.
    /// </summary>
    public bool RetireStaff(StaffMemberEntity staff, int lastWorkYear, int lastWorkMonth)
    {
        if (Run(() => _databaseService.RetireStaff(staff.Id, lastWorkYear, lastWorkMonth)) is { } error)
        {
            ShowError(error);
            LoadStaffList();
            return false;
        }

        LoadStaffList();
        return true;
    }

    /// <summary>`재직으로 되돌리기`와 퇴사 알림의 되돌리기.</summary>
    [RelayCommand]
    private void ReinstateSelected()
    {
        if (Selected is { IsRetired: true } staff && ReinstateStaff(staff))
        {
            Deselect();
            FocusRequested?.Invoke(StaffFocusTarget.Search, 0);
        }
    }

    /// <summary>퇴사 처리를 되돌려 다시 재직 중으로 둔다. 되돌리면 true.</summary>
    public bool ReinstateStaff(StaffMemberEntity staff)
    {
        if (Run(() => _databaseService.ReinstateStaff(staff.Id)) is { } error)
        {
            ShowError(error);
            LoadStaffList();
            return false;
        }

        LoadStaffList();
        Toast.Show($"{staff.Name} 님을 재직으로 되돌렸습니다");
        return true;
    }

    // 저장소가 거부해 예외가 나면 오류 객체로 바꾼다.
    private static AppError? Run(Func<AppError?> action)
    {
        try
        {
            return action();
        }
        catch (SQLiteException e)
        {
            return StaffErrors.SaveFailed(e);
        }
    }

    /// <summary>
    /// 퇴사한 직원을 삭제한다. 직원의 희망 휴무와 저장된 모든 달의 근무 기록도 함께 지워지고 되돌릴 수 없으므로, 지워지는 달 수를 알리고 먼저 묻는다.
    /// 재직 중인 직원은 묻지 않고 알린다.
    /// </summary>
    [RelayCommand]
    private async Task DeleteStaffAsync(StaffMemberEntity? staff)
    {
        if (staff is null || Dialog.IsOpen)
        {
            return;
        }

        if (!staff.IsRetired)
        {
            ShowError(StaffErrors.DeleteActive(staff.Id, staff.Name));
            return;
        }

        var dialog = new DeleteStaffDialogViewModel(staff.Name, _databaseService.GetSavedMonthsOf(staff.Id).Count);
        Dialog.Show(dialog);
        bool confirmed = await dialog.Result;
        Dialog.Close(dialog);
        if (!confirmed)
        {
            return;
        }

        try
        {
            if (_databaseService.DeleteStaff(staff.Id) is { } error)
            {
                ShowError(error);
                LoadStaffList();
                return;
            }
        }
        catch (Exception e)
        {
            ShowError(StorageErrors.DeleteStaffFailed(staff.Id, staff.Name, e));
            return;
        }

        if (Selected?.Id == staff.Id)
        {
            Deselect();
        }

        LoadStaffList();
        Toast.Show("직원을 삭제했습니다");
        FocusRequested?.Invoke(StaffFocusTarget.Search, 0);
    }

    // ---- 팀 관리 ----

    // 보이는 달 근무표에 들어가는 팀의 번호(팀 이름이나 개수가 아니라 어느 팀인지). 달에 있는 팀은 TeamRoster가 정한다.
    private HashSet<int> MonthTeamIds()
    {
        var (year, month) = ShownMonth();
        return [.. TeamRoster.Resolve(_teams, _all, year, month).Select(t => t.Id)];
    }

    /// <summary>`팀 관리`. 대화상자에서 고친 것을 저장 버튼 하나로 한꺼번에 저장한다.</summary>
    [RelayCommand]
    private async Task OpenTeamsAsync()
    {
        if (Dialog.IsOpen)
        {
            return;
        }

        var (year, month) = ShownMonth();
        var teams = _teams.Where(t => !t.IsDeleted).ToList();
        var before = MonthTeamIds();
        var dialog = new TeamsDialogViewModel(_databaseService, _log, teams, [.. _all.Where(s => !s.IsRetired)], year, month);
        Dialog.Show(dialog);
        bool saved = await dialog.Result;
        Dialog.Close(dialog);
        if (!saved)
        {
            return;
        }

        LoadStaffList();
        if (!MonthTeamIds().SetEquals(before))
        {
            Touch("팀을 저장했습니다");
        }
        else
        {
            Toast.Show("팀을 저장했습니다");
        }
    }
}

/// <summary>양식의 팀 선택 한 칸. 이름은 같은 이름의 지운 팀과 구별되는 이름이다.</summary>
public sealed record TeamChoice(int Id, string Label);
