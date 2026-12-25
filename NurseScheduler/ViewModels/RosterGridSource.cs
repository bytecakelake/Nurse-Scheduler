using System;
using System.Collections.Generic;
using System.ComponentModel;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>격자 한 줄의 이름 칸. 팀 칸은 <see cref="TeamId"/>가 같은 이웃한 줄을 묶고(이름이 같은 팀도 따로), <see cref="Role"/>은 일반 직원이면 비어 있다.</summary>
public readonly record struct GridRowLabel(int TeamId, string Team, string Name, string Role);

/// <summary>합계 칸의 머리글. <see cref="ShiftCode"/>가 있으면 그 근무 색의 칸으로 보인다.</summary>
public readonly record struct GridTotalHeader(string Text, string? ShiftCode);

/// <summary>
/// 근무표 격자(<c>RosterGrid</c>)가 그리는 내용. 근무표 화면과 희망 휴무 화면이 같은 격자를 쓰도록 둘의 차이만 담는다.
/// 화면 코드에 의존하지 않고, 바뀌면 <see cref="Changed"/>로 알린다.
/// </summary>
public abstract class RosterGridSource
{
    public event Action? Changed;

    public abstract int Year { get; }
    public abstract int Month { get; }

    public int DayCount => Month is >= 1 and <= 12 && Year is >= 1 and <= 9999 ? DateTime.DaysInMonth(Year, Month) : 31;
    public abstract int RowCount { get; }

    public abstract GridRowLabel Row(int row);

    /// <summary>칸의 근무 코드. 비어 있으면 칸을 비워 둔다. 휴무(<c>OFF</c>)는 격자가 <c>/</c>로 보인다.</summary>
    public abstract string Code(int row, int day);

    public virtual bool HasWarning(int row, int day) => false;

    /// <summary>합계와 일별 인원이 0일 때 0을 쓰는지. 쓰지 않으면 칸을 비워 둔다.</summary>
    public virtual bool ShowZeros => true;

    /// <summary>칸 위의 글자가 흰색이어야 하는지(배경이 어두운지).</summary>
    public abstract bool PrefersLightText(string code);

    public abstract string AccessibleName(int row, int day);

    public abstract IReadOnlyList<GridTotalHeader> TotalHeaders { get; }
    public abstract int Total(int row, int index);

    public abstract string FooterLabel { get; }
    public abstract int Footer(int day);
    public abstract bool FooterLow(int day);

    /// <summary>일별 인원 칸에 마우스를 올렸을 때 보이는 설명.</summary>
    public virtual string? FooterTip(int day) => null;

    /// <summary>칸을 눌러 바꾸는 격자인지. 근무표는 읽기 전용이고 희망 휴무는 칸을 눌러 신청한다.</summary>
    public virtual bool CanToggle => false;

    public virtual void Toggle(int row, int day)
    {
    }

    /// <summary>확인 필요 목록에서 고른 칸. 격자가 칸 둘레를 강조해 그린다. 없으면 null.</summary>
    public (int Row, int Day)? Spotlight { get; private set; }

    /// <summary>고른 칸을 가운데로 옮겨 달라는 요청.</summary>
    public event Action<int, int>? CenterRequested;

    /// <summary>칸을 강조하고 격자 가운데로 옮긴다. <paramref name="row"/>는 0부터, <paramref name="day"/>는 1부터다.</summary>
    public void Spot(int row, int day)
    {
        Spotlight = (row, day);
        RaiseChanged();
        CenterRequested?.Invoke(row, day);
    }

    public void ClearSpot()
    {
        if (Spotlight is not null)
        {
            Spotlight = null;
            RaiseChanged();
        }
    }

    protected void RaiseChanged() => Changed?.Invoke();

    /// <summary>뷰모델의 속성이 바뀌면 격자를 다시 그리게 한다.</summary>
    protected void Watch(INotifyPropertyChanged source, params string[] names)
    {
        var set = new HashSet<string>(names);
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is null || set.Contains(e.PropertyName))
            {
                RaiseChanged();
            }
        };
    }

    protected static string RoleTag(StaffMemberEntity staff) => staff.Role == NurseRole.General ? string.Empty : staff.RoleDisplayName;
}
