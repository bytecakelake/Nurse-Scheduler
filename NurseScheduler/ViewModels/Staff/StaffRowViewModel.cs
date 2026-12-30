using CommunityToolkit.Mvvm.ComponentModel;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>직원 목록의 한 줄. 퇴사한 직원은 마지막 근무 달을 보인다.</summary>
public sealed partial class StaffRowViewModel : ObservableObject
{
    public StaffRowViewModel(StaffMemberEntity staff, bool isSelected)
    {
        Staff = staff;
        _isSelected = isSelected;
    }

    public StaffMemberEntity Staff { get; }

    public string Name => Staff.Name;

    public string TeamLabel => Staff.TeamLabel;

    public string RoleText => Staff.RoleDisplayName;

    public bool IsLeader => Staff.Role == NurseRole.Leader;

    public bool IsNewbie => Staff.Role == NurseRole.Newbie;

    public bool IsRetired => Staff.IsRetired;

    /// <summary>마지막 열: 재직 중이면 최대 연속 근무일, 퇴사했으면 마지막 근무 달.</summary>
    public string LastColumn => Staff.IsRetired ? $"퇴사 · {Staff.LastWorkMonthLabel}까지" : $"{Staff.MaxConsecutiveDays}일";

    /// <summary>근속 월수 열. 입력하지 않았으면 `-`.</summary>
    public string TenureText => Staff.TenureMonths is { } months ? $"{months}개월" : "-";

    public string AutomationName => $"{Name}, {TeamLabel}, {RoleText}, 근속 {(Staff.TenureMonths is null ? "입력 안 함" : TenureText)}, {LastColumn}";

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>옆 창 `팀 구성`의 팀 한 칸. 누르면 그 팀의 직원만 목록에 보인다.</summary>
public sealed class TeamCardViewModel
{
    public TeamCardViewModel(TeamEntity team, int active, int leaders, int generals, int newbies, string shortTitle, string shortDetail)
    {
        Team = team;
        IsShort = shortTitle.Length > 0;
        Title = $"{(IsShort ? "⚠ " : string.Empty)}{team.Name} · {active}명";
        RolesText = $"리더 {leaders} · 일반 {generals} · 신규 {newbies}";
        ShortText = shortTitle;
        ShortDetail = shortDetail;
    }

    public TeamEntity Team { get; }

    public string Title { get; }

    public string RolesText { get; }

    /// <summary>사전 점검이 알리는 짧은 이름(예: 인력 부족). 모자라지 않으면 비어 있다.</summary>
    public string ShortText { get; }

    /// <summary>사전 점검 문장 전체(마우스를 올리면 보인다).</summary>
    public string ShortDetail { get; }

    public bool IsShort { get; }

    public string AutomationName => $"{Title}, {RolesText}{(IsShort ? ", " + ShortText : string.Empty)}";
}

/// <summary>검색 상자 아래에 보이는 제안 한 줄.</summary>
public sealed partial class StaffSuggestionItem : ObservableObject
{
    public StaffSuggestionItem(StaffSuggestion suggestion, bool isSelected)
    {
        Suggestion = suggestion;
        _isSelected = isSelected;
    }

    public StaffSuggestion Suggestion { get; }

    public string Label => Suggestion.Label;

    public string Detail => Suggestion.Detail;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>직원 화면이 화면에 포커스를 옮겨 달라고 할 때의 자리.</summary>
public enum StaffFocusTarget
{
    Search,
    SearchEnd,
    Name,
    Tenure,
    Row,
}
