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

namespace NurseScheduler.ViewModels;

/// <summary>팀 관리 대화상자의 팀 한 줄. 이름은 입력칸에서 고치고, 지울 수 있는지와 이유는 대화상자가 정한다.</summary>
public sealed partial class TeamRowViewModel : ObservableObject
{
    public TeamRowViewModel(int? id, string name, int activeCount, bool keptWhenDeleted)
    {
        Id = id;
        _name = name;
        StoredName = name;
        ActiveCount = activeCount;
        KeptWhenDeleted = keptWhenDeleted;
    }

    /// <summary>저장된 팀의 번호. 새 팀이면 null.</summary>
    public int? Id { get; }

    /// <summary>저장된 이름. 줄의 이름을 고친 뒤 지워도 지운 팀은 이 이름으로 알린다.</summary>
    public string StoredName { get; }

    /// <summary>재직 중인 직원 수. 저장되지 않은 새 팀은 0이다.</summary>
    public int ActiveCount { get; }

    /// <summary>지우면 퇴사한 직원이 속했던 기록 때문에 지운 팀으로 남는지(<c>DatabaseService.IsKeptWhenDeleted</c>).</summary>
    public bool KeptWhenDeleted { get; }

    /// <summary>점검에서 팀을 가리키는 번호. 새 팀은 저장되기 전이라 음수로 구별한다.</summary>
    internal int Key { get; set; }

    [ObservableProperty]
    private string _name;

    internal event Action? NameEdited;

    partial void OnNameChanged(string value) => NameEdited?.Invoke();

    /// <summary>입력칸에 포커스를 줄 새 줄인지. 화면이 한 번 포커스를 주고 끈다.</summary>
    [ObservableProperty]
    private bool _wantsFocus;

    [ObservableProperty]
    private string _countText = string.Empty;

    [ObservableProperty]
    private bool _isShort;

    [ObservableProperty]
    private bool _canDelete;

    /// <summary>지우기 버튼을 쓸 수 없는 이유. 쓸 수 있으면 비어 있다.</summary>
    [ObservableProperty]
    private string _deleteHint = string.Empty;

    /// <summary>팀 점검이 알리는 문장(마우스를 올리면 보인다).</summary>
    [ObservableProperty]
    private string _shortDetail = string.Empty;

    /// <summary>입력칸의 접근성 이름(몇 번째 팀 이름).</summary>
    [ObservableProperty]
    private string _nameLabel = string.Empty;
}

/// <summary>
/// 팀 관리 대화상자: 팀을 더하고, 이름을 고치고, 지운 뒤 저장 버튼 하나로 한꺼번에 저장한다(<c>DatabaseService.SaveTeams</c>, 한 트랜잭션).
/// 재직 중인 직원이 있는 팀과 마지막 팀은 지울 수 없고 이유를 보인다. 퇴사한 직원만 속한 팀은 지워도 지난 근무표를 위해 기록이 남는다고 알린다.
/// 저장하지 못하면 이유를 보이고 대화상자는 닫지 않는다. 취소하면 아무것도 바뀌지 않는다. 결과는 저장했는지다.
/// </summary>
public sealed partial class TeamsDialogViewModel : DialogContent<bool>
{
    private readonly DatabaseService _database;
    private readonly DiagnosticLog _log;
    private readonly int _year;
    private readonly int _month;
    private readonly IReadOnlyList<StaffMemberEntity> _activeStaff;
    private int _nextKey = -1;

    /// <param name="teams">지금 저장된 지우지 않은 팀.</param>
    /// <param name="activeStaff">재직 중인 직원. 팀마다 인원과 모자란 팀을 세는 데 쓴다.</param>
    /// <param name="year">모자란 팀을 볼 달(근무표 화면의 달).</param>
    public TeamsDialogViewModel(DatabaseService database, DiagnosticLog log, IReadOnlyList<TeamEntity> teams, IReadOnlyList<StaffMemberEntity> activeStaff, int year, int month)
    {
        _database = database;
        _log = log;
        _activeStaff = activeStaff;
        _year = year;
        _month = month;
        Title = "팀 관리";
        foreach (var team in teams)
        {
            Attach(new TeamRowViewModel(team.Id, team.Name, activeStaff.Count(s => s.TeamId == team.Id), database.IsKeptWhenDeleted(team.Id)) { Key = team.Id });
        }

        Buttons.Add(new DialogButton("취소", DialogButtonKind.Normal, () => Complete(false)));
        Buttons.Add(new DialogButton("저장", DialogButtonKind.Primary, Save));
        Refresh();
    }

    protected override bool CancelResult => false;

    public ObservableCollection<TeamRowViewModel> Rows { get; } = [];

    /// <summary>저장하지 못한 이유나 이름의 오류. 비어 있으면 보이지 않는다.</summary>
    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>지우는 팀 중 지난 근무표를 위해 기록이 남는 팀이 있다는 안내.</summary>
    [ObservableProperty]
    private string _keptText = string.Empty;

    [ObservableProperty]
    private string _footerText = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool HasKeptText => KeptText.Length > 0;

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnKeptTextChanged(string value) => OnPropertyChanged(nameof(HasKeptText));

    private readonly List<TeamRowViewModel> _removed = [];

    /// <summary>새 팀 한 줄을 더한다. 이름은 비어 있지 않은 첫 `N팀`이고 입력칸이 선택되어 바로 고칠 수 있다.</summary>
    [RelayCommand]
    private void Add()
    {
        int number = Rows.Count + 1;
        while (Rows.Any(r => r.Name.Trim() == $"{number}팀"))
        {
            number++;
        }

        Attach(new TeamRowViewModel(null, $"{number}팀", 0, false) { Key = _nextKey--, WantsFocus = true });
        Refresh();
    }

    [RelayCommand]
    private void Delete(TeamRowViewModel? row)
    {
        if (row is null || !row.CanDelete)
        {
            return;
        }

        Rows.Remove(row);
        if (row.Id is not null)
        {
            _removed.Add(row);
        }

        Renumber();
        Refresh();
    }

    // 이름을 고치면 이전 오류 안내는 더는 맞지 않는다. 점검은 이름이 아니라 번호로 하므로 다시 세지는 않는다.
    private void Attach(TeamRowViewModel row)
    {
        row.NameEdited += () => ErrorText = string.Empty;
        Rows.Add(row);
        Renumber();
    }

    private void Renumber()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].NameLabel = $"{i + 1}번째 팀 이름";
        }
    }

    // 줄마다 인원, 모자람, 지울 수 있는지를 지금 줄 목록으로 다시 정한다.
    private void Refresh()
    {
        var teams = Rows.Select(r => new TeamEntity { Id = r.Key, Name = r.Name }).ToList();
        var request = new ScheduleRequest
        {
            Year = _year,
            Month = _month,
            StaffMembers = [.. _activeStaff],
            Teams = teams,
        };
        var issues = InfeasibilityDiagnostics.TeamStaffing(request).ToLookup(i => i.TeamId);
        foreach (var row in Rows)
        {
            var found = issues[row.Key].ToList();
            row.IsShort = found.Count > 0;
            row.CountText = $"{row.ActiveCount}명" + (row.IsShort ? $" · ⚠ {string.Join(" · ", found.Select(i => i.Title))}" : string.Empty);
            row.ShortDetail = string.Join("\n", found.Select(i => i.Text));
            row.DeleteHint = Rows.Count < 2 ? "마지막 팀은 지울 수 없습니다"
                : row.ActiveCount > 0 ? "직원을 다른 팀으로 옮기거나 퇴사 처리한 뒤 지울 수 있습니다"
                : string.Empty;
            row.CanDelete = row.DeleteHint.Length == 0;
        }

        int perDay = Rows.Count * 3;
        FooterText = $"재직 중인 직원이 있는 팀은 직원을 먼저 옮기거나 퇴사 처리해야 지울 수 있습니다. 하루에 {perDay}명, 월요일과 금요일에는 {perDay + 1}명이 필요합니다.";
        var kept = _removed.Where(r => r.KeptWhenDeleted).Select(r => r.StoredName).ToList();
        KeptText = kept.Count == 0
            ? string.Empty
            : $"퇴사한 직원이 속했던 팀({string.Join(", ", kept)})은 지난 근무표가 이름과 직원을 그대로 보이도록 기록이 남고, 새 근무표와 직원의 팀 선택에서만 빠집니다.";
    }

    private void Save()
    {
        ErrorText = string.Empty;
        if (_database.SaveTeams([.. Rows.Select(r => new TeamEdit(r.Id, r.Name))]) is { } error)
        {
            _log.Error(error);
            ErrorText = ErrorTexts.Describe(error);
            return;
        }

        Complete(true);
    }

    public override string? Description => FooterText;
}
