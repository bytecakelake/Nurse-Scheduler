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
    public static string Summary(int year, int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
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
        return $"휴무 기준(토·일 {weekends}일 + 1일 = {weekends + 1}일)을 완화했습니다: {Summary(year, month, relaxation, nameOf)}";
    }
}
