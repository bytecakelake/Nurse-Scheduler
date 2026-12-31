using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>
/// 휴무 기준 완화를 쓴 근무표를 알리는 문장. 저장 안내와 옆 창 `이 달의 상태`가 같은 말을 쓴다.
/// 이름은 따옴표로 묶어 이름의 받침에 따라 달라지는 조사를 쓰지 않는다.
/// </summary>
public static class RelaxationTexts
{
    /// <summary>쓴 완화의 내용: 휴무가 줄어든 직원과 일수, M을 없앴는지. 완화가 없으면 빈 글이다.</summary>
    public static string Summary(int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        var parts = new List<string>();
        foreach (var (id, days) in relaxation.OffDayReductions.OrderBy(pair => pair.Key))
        {
            parts.Add($"'{nameOf(id)}' 휴무 {days}일 줄임");
        }

        if (relaxation.MidRemoved)
        {
            parts.Add($"{month}월 M 근무 없앰");
        }

        return string.Join(", ", parts);
    }

    /// <summary>저장 안내에 덧붙이는 말(앞에 쉼표나 마침표는 붙이지 않는다). 완화가 없으면 빈 글이다.</summary>
    public static string SaveNote(int year, int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        if (relaxation.IsNone)
        {
            return string.Empty;
        }

        int weekends = RosterMath.WeekendDays(year, month);
        return $"휴무 기준(토·일 {weekends}일 + 1일 = {weekends + 1}일)을 완화했습니다: {Summary(month, relaxation, nameOf)}";
    }

    /// <summary>
    /// 생성하기 대화상자가 시작 전에 알리는 말: 이번 달은 휴무가 모자라 완화를 쓰게 된다는 것과 시도할 순서.
    /// 완화를 허락하지 않았거나, 휴무가 모자라지 않거나, 허락한 완화로도 메우지 못하면(사전 점검이 따로 막는다) 빈 글이다.
    /// </summary>
    public static string Preview(ScheduleRequest request)
    {
        var stages = RelaxationPlanner.FeasibleStages(request);
        var plan = RosterMath.PlanOffDays(request.Year, request.Month, request.WorkingStaff.Count, request.MonthTeams.Count, RelaxationStage.None);
        if (plan.Shortfall == 0 || stages.Count == 0)
        {
            return string.Empty;
        }

        int people = request.WorkingStaff.Count;
        int limit = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        int mids = RosterMath.MidShiftDays(request.Year, request.Month);
        string Name(RelaxationStage stage) => stage switch
        {
            { RemoveMid: true, OffDayDeviation: > 0 } => "휴무 줄이기와 M 없애기를 함께",
            { RemoveMid: true } => $"M 없애기(월·금 M {mids}회)",
            _ => $"휴무 줄이기(한 사람당 최대 {limit}일)",
        };

        return $"{request.Month}월은 휴무가 {plan.Shortfall}일 모자라(휴무 기준 {plan.Basis}일 × {people}명) 휴무 기준을 완화해 만듭니다. " +
               $"완화 없이는 만들 수 없어 다음 순서로 시도하고, 앞의 것으로 되면 뒤의 것은 쓰지 않습니다: {string.Join(" → ", stages.Select(Name))}";
    }

    /// <summary>불러온 근무표가 휴무 기준을 완화한 것으로 설명되어 그렇게 기록했다는 불러오기 안내. 완화가 없으면 빈 글이다.</summary>
    public static string ImportNote(int year, int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        if (relaxation.IsNone)
        {
            return string.Empty;
        }

        int weekends = RosterMath.WeekendDays(year, month);
        return $"휴무가 모자란 달이라 휴무 기준(토·일 {weekends}일 + 1일 = {weekends + 1}일)을 완화한 근무표로 보고 기록했습니다: {Summary(month, relaxation, nameOf)}";
    }
}
