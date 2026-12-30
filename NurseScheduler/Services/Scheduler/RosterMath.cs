using System;
using System.Linq;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 한 달 근무표의 기본 수치(필요 근무 수, 휴무 범위, 개인별 근무 상한). 엔진과 사전 점검이 같은 값을 쓴다.
/// </summary>
public static class RosterMath
{
    public static bool IsMidShiftDay(int year, int month, int day)
    {
        var dow = new DateTime(year, month, day).DayOfWeek;
        return dow is DayOfWeek.Monday or DayOfWeek.Friday;
    }

    public static int MidShiftDays(int year, int month) =>
        Enumerable.Range(1, DateTime.DaysInMonth(year, month)).Count(d => IsMidShiftDay(year, month, d));

    /// <summary>한 달에 필요한 전체 근무 수: 매일 팀마다 낮·저녁·밤 3명(팀 수 × 3명) + 월·금 M 1명.</summary>
    public static int TotalWorkingShifts(int year, int month, int teamCount) =>
        3 * teamCount * DateTime.DaysInMonth(year, month) + MidShiftDays(year, month);

    /// <summary>휴무(OFF+W)를 전 직원에게 고르게 나눌 때 1인당 휴무 일수의 범위.</summary>
    public static (int Min, int Max) OffDaysRange(int year, int month, int staffCount, int teamCount)
    {
        int n = Math.Max(1, staffCount);
        int totalOff = staffCount * DateTime.DaysInMonth(year, month) - TotalWorkingShifts(year, month, teamCount);
        int min = (int)Math.Floor((double)totalOff / n);
        int max = (int)Math.Ceiling((double)totalOff / n);
        return (min, max);
    }

    /// <summary>모든 직원이 한 달에 할 수 있는 밤 근무(N)의 상한(이번 달 날짜만 센다).</summary>
    public const int MaxNightsPerMonth = 7;

    /// <summary>리더 한 명이 한 달에 맡는 밤 근무 횟수.</summary>
    public const int LeaderNights = 4;

    /// <summary>
    /// 한 팀이 추가 밤 근무자 몇 명이 필요한지. 팀의 밤 근무는 매일 1회이고 리더가 한 명당 4회를 맡으며,
    /// 나머지를 추가 밤 근무자가 한 사람당 <see cref="MaxNightsPerMonth"/>회까지 나눠 맡는다.
    /// </summary>
    public static int AdditionalNightStaffNeeded(int daysInMonth, int leaders) =>
        (int)Math.Ceiling(Math.Max(0, daysInMonth - leaders * LeaderNights) / (double)MaxNightsPerMonth);

    /// <summary>
    /// 연속 근무 상한(maxRun일 근무 뒤 하루 휴무)만으로 본 한 달 최대 근무일 수.
    /// </summary>
    public static int MaxWorkDaysByConsecutiveLimit(int days, int maxRun)
    {
        return days - days / (maxRun + 1);
    }

    /// <summary>
    /// 밤 근무만 놓고 본 1인 최대 횟수: 3일(연속 근무 상한이 더 짧으면 그 일수) 연속까지, 끝나면 이틀 휴무(NNNOO 반복).
    /// </summary>
    public static int MaxNightsPerPerson(int days, int maxRun)
    {
        int block = Math.Min(3, maxRun);
        return block * (days / (block + 2)) + Math.Min(days % (block + 2), block);
    }
}
