using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>퇴사 처리에서 고르는 마지막 근무 달 하나.</summary>
public sealed record RetireMonth(int Year, int Month)
{
    public string Label => $"{Year}년 {Month}월";
}

/// <summary>
/// 퇴사 처리 대화상자: 마지막으로 근무하는 달을 고른다. 처음에는 근무표 화면의 달이 골라져 있고, 앱이 다루는 모든 달(1월부터 12월까지, 해마다)에서 고를 수 있다.
/// 고른 달 뒤의 달에 저장된 근무표가 있으면 그 근무표에는 이 직원이 남는다고 알린다. 결과는 고른 달이고 취소하면 null이다.
/// </summary>
public sealed partial class RetireDialogViewModel : DialogContent<RetireMonth?>
{
    /// <summary>앱의 달 이동이 다루는 해의 범위. 고른 달이 밖에 있으면 그 해까지 넓힌다.</summary>
    public const int FirstYear = 2024;
    public const int LastYear = 2030;

    private readonly IReadOnlyList<int> _savedMonths;

    /// <param name="savedMonths">이 직원의 근무 기록이 저장된 달(연 × 100 + 월).</param>
    public RetireDialogViewModel(string staffName, int shownYear, int shownMonth, IReadOnlyList<int> savedMonths)
    {
        _savedMonths = savedMonths;
        Title = $"{staffName} 님 퇴사 처리";
        Months = [.. Enumerable.Range(Math.Min(FirstYear, shownYear), Math.Max(LastYear, shownYear) - Math.Min(FirstYear, shownYear) + 1)
            .SelectMany(year => Enumerable.Range(1, 12).Select(month => new RetireMonth(year, month)))];
        _selected = Months.First(m => m.Year == shownYear && m.Month == shownMonth);
        _laterText = LaterRosters(_selected);
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, () => Complete(null));
        var retire = new DialogButton("퇴사 처리", DialogButtonKind.Primary, () => Complete(Selected));
        Buttons.Add(cancel);
        Buttons.Add(retire);
    }

    public override bool IsWide => false;

    public override bool FocusesInput => true;

    protected override RetireMonth? CancelResult => null;

    public IReadOnlyList<RetireMonth> Months { get; }

    [ObservableProperty]
    private RetireMonth _selected;

    /// <summary>고른 달 뒤의 달에 저장된 근무표가 있을 때의 안내. 없으면 비어 있다.</summary>
    [ObservableProperty]
    private string _laterText;

    public bool HasLaterText => LaterText.Length > 0;

    partial void OnSelectedChanged(RetireMonth value) => LaterText = LaterRosters(value);

    partial void OnLaterTextChanged(string value) => OnPropertyChanged(nameof(HasLaterText));

    private string LaterRosters(RetireMonth month)
    {
        int later = _savedMonths.Count(saved => saved > StaffRoster.MonthKey(month.Year, month.Month));
        return later == 0 ? string.Empty : $"{later}개 달의 저장된 근무표에는 이 직원이 남아 있어, 그 근무표를 열면 확인할 내용으로 알려 줍니다.";
    }

    public override string? Description => "고른 달까지 근무표에 들어가고, 그다음 달부터 빠집니다. 지난 기록은 그대로 남고, 언제든 재직으로 되돌릴 수 있습니다.";
}

/// <summary>직원 삭제 질문. 지워지는 것과 되돌릴 수 없다는 것을 알리고, 기본 동작은 취소다.</summary>
public sealed class DeleteStaffDialogViewModel : DialogContent<bool>
{
    public DeleteStaffDialogViewModel(string staffName, int savedMonths)
    {
        Title = $"{staffName} 님을 삭제할까요?";
        Warning = savedMonths > 0
            ? $"저장된 근무표 {savedMonths}개에서 이 직원의 근무가 지워지고, 희망 휴무도 함께 지워집니다. 되돌릴 수 없습니다."
            : "저장된 근무표에는 이 직원이 없습니다. 희망 휴무가 있으면 함께 지워집니다. 되돌릴 수 없습니다.";
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, () => Complete(false));
        Buttons.Add(cancel);
        Buttons.Add(new DialogButton("삭제", DialogButtonKind.Danger, () => Complete(true)));
        InitialFocus = cancel;
    }

    public override bool IsWide => false;

    protected override bool CancelResult => false;

    public string Warning { get; }

    public string Hint => "기록을 남기려면 퇴사 상태로 그대로 두세요.";

    public override string? Description => $"{Warning} {Hint}";
}
