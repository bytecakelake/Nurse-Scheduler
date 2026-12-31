using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels;

/// <summary>확인 필요 목록의 한 줄. 누르면 그 칸이나 직원 화면으로 간다.</summary>
public sealed partial class IssueItem : ObservableObject
{
    private const string Weekdays = "일월화수목금토";

    public IssueItem(RosterIssue issue, int year, int month)
    {
        Issue = issue;
        Title = issue.Day is { } day && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? $"{issue.Name} · {day}일 ({Weekdays[(int)new DateTime(year, month, day).DayOfWeek]})"
            : issue.Name;
    }

    public RosterIssue Issue { get; }

    public string Title { get; }

    public string Text => Issue.Text;

    /// <summary>격자에서 강조해 보이는 항목.</summary>
    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>
/// 근무표 옆 창 "이 달의 상태". 확인 필요 목록과 개수(비어 있으면 0건), 그 아래에 근무 횟수 차이, 만들기가 끝난 이유, 만든 날을 보인다.
/// 이 달에서 만들지 못했던 이유가 남아 있으면 목록 위에 함께 보인다. 자리는 항상 같고 값만 바뀐다.
/// </summary>
public sealed partial class StatePanelViewModel : ObservableObject
{
    public const string Heading = "이 달의 상태";

    public ObservableCollection<IssueItem> Issues { get; } = [];

    public ObservableCollection<string> FailureCauses { get; } = [];

    public int Count => Issues.Count;

    public string CountText => $"{Count}건";

    public bool HasIssues => Count > 0;

    public bool IsClean => Count == 0;

    public string EmptyText => "✓ 규칙을 어기거나 희망 휴무와 어긋난 근무가 없습니다";

    public string RegenerateHint => "재생성하면 지금 조건에 맞춰 다시 만듭니다.";

    [ObservableProperty]
    private string _spreadText = "근무표 없음";

    [ObservableProperty]
    private string _endReasonText = "근무표 없음";

    [ObservableProperty]
    private string _madeOnText = "근무표 없음";

    /// <summary>휴무 기준 완화를 쓴 근무표이면 쓴 완화의 내용. 아니면 비어 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRelaxation))]
    private string _relaxationText = string.Empty;

    public bool HasRelaxation => RelaxationText.Length > 0;

    /// <summary>이 달에서 만들지 못했던 이유. 없으면 비어 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailure))]
    private string _failureMessage = string.Empty;

    public bool HasFailure => FailureMessage.Length > 0;

    /// <summary>항목을 눌렀다.</summary>
    public event Action<RosterIssue>? IssueChosen;

    [RelayCommand]
    private void Choose(IssueItem? item)
    {
        if (item is null)
        {
            return;
        }

        IssueChosen?.Invoke(item.Issue);
    }

    /// <summary>강조한 항목을 표시한다. 없으면 null.</summary>
    public void MarkCurrent(RosterIssue? issue)
    {
        foreach (var item in Issues)
        {
            item.IsCurrent = issue is not null && ReferenceEquals(item.Issue, issue);
        }
    }

    public void Update(int year, int month, IReadOnlyList<RosterIssue> issues, SavedRosterInfoEntity? info, int? spread, (string Message, IReadOnlyList<string> Causes)? failure, string relaxation = "")
    {
        RelaxationText = spread is null ? string.Empty : relaxation;
        Issues.Clear();
        foreach (var issue in issues)
        {
            Issues.Add(new IssueItem(issue, year, month));
        }

        FailureCauses.Clear();
        FailureMessage = failure?.Message ?? string.Empty;
        foreach (var cause in failure?.Causes ?? [])
        {
            FailureCauses.Add(cause);
        }

        SpreadText = spread is { } value ? $"가장 큰 곳이 {value}회" : "근무표 없음";
        EndReasonText = spread is null ? "근무표 없음" : EndReason(info);
        MadeOnText = spread is null ? "근무표 없음" : info is null ? "기록 없음" : info.MadeOn;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IsClean));
    }

    /// <summary>만들기가 끝난 이유. 불러온 근무표는 만든 것이 아니므로 그렇게 알린다. 기록이 없는 달(개발 중인 빌드가 저장)은 없다고 알린다.</summary>
    public static string EndReason(SavedRosterInfoEntity? info) => info switch
    {
        null => "기록 없음",
        { Origin: RosterOrigin.Imported } => "파일에서 불러온 근무표입니다",
        { StopReason: ScheduleStopReason.ProvenFairest } => "더 공정한 근무표가 없다고 증명함",
        { StopReason: ScheduleStopReason.Balanced } => "모든 비교 그룹에서 차이가 1회 이하",
        { StopReason: ScheduleStopReason.EffortLimit } => "정해진 계산량을 다 씀",
        { StopReason: ScheduleStopReason.StoppedByUser } => "사용자가 멈춤",
        _ => "기록 없음",
    };
}
