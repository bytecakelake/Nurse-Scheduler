using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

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

    /// <summary>
    /// 한 달에 필요한 전체 근무 수: 매일 팀마다 낮·저녁·밤 3명(팀 수 × 3명) + 월·금 M 1명.
    /// <paramref name="removeMid"/>이면 그 달의 M을 없앤 것(휴무 기준 완화)이라 M 1명을 세지 않는다.
    /// </summary>
    public static int TotalWorkingShifts(int year, int month, int teamCount, bool removeMid = false) =>
        3 * teamCount * DateTime.DaysInMonth(year, month) + (removeMid ? 0 : MidShiftDays(year, month));

    /// <summary>그 달의 토요일과 일요일 수.</summary>
    public static int WeekendDays(int year, int month) =>
        Enumerable.Range(1, DateTime.DaysInMonth(year, month))
            .Count(d => new DateTime(year, month, d).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>휴무 기준: 한 달 휴무(OFF+W)는 그 달의 토요일과 일요일 수 + 1일 이상이어야 한다(2.1.0 이후 규칙).</summary>
    public static int OffDayBasis(int year, int month) => WeekendDays(year, month) + 1;

    /// <summary>휴무(OFF+W)를 전 직원에게 고르게 나눌 때 1인당 휴무 일수의 범위. 휴무 기준과는 상관없는 2.0.0의 규칙이다.</summary>
    public static (int Min, int Max) OffDaysRange(int year, int month, int staffCount, int teamCount, bool removeMid = false)
    {
        int n = Math.Max(1, staffCount);
        int totalOff = staffCount * DateTime.DaysInMonth(year, month) - TotalWorkingShifts(year, month, teamCount, removeMid);
        int min = (int)Math.Floor((double)totalOff / n);
        int max = (int)Math.Ceiling((double)totalOff / n);
        return (min, max);
    }

    /// <summary>
    /// 한 완화 단계에서 1인당 휴무 일수가 가질 수 있는 범위(2.1.0 이후 규칙).
    /// 휴무 합계(직원 수 × 일수 − 필요한 근무 수)가 휴무 기준의 합 이상이면 합계를 고르게 나눈 범위이고(<see cref="OffDayPlan.Shortfall"/>이 0),
    /// 모자라면 줄어들 수 있는 사람은 기준 − 한도까지, 나머지는 기준과 같다(합계가 모자라 기준보다 많은 사람은 있을 수 없다).
    /// </summary>
    public static OffDayPlan PlanOffDays(int year, int month, int staffCount, int teamCount, RelaxationStage stage)
    {
        int n = Math.Max(1, staffCount);
        int basis = OffDayBasis(year, month);
        int totalOff = staffCount * DateTime.DaysInMonth(year, month) - TotalWorkingShifts(year, month, teamCount, stage.RemoveMid);
        if (totalOff >= n * basis)
        {
            return new OffDayPlan(basis, totalOff / n, (totalOff + n - 1) / n, 0, true, 0);
        }

        int shortfall = n * basis - totalOff;
        int deviation = stage.OffDayDeviation;
        bool achievable = deviation > 0 && shortfall <= n * deviation;
        int minPeople = deviation > 0 ? (shortfall + deviation - 1) / deviation : int.MaxValue;
        return new OffDayPlan(basis, basis - deviation, basis, shortfall, achievable, minPeople);
    }

    /// <summary>
    /// 한 달 근무표에서 가장 긴 연속 근무일 수. 첫 연속 근무는 전월 말에서 이어진 <paramref name="carriedDays"/>일을 합쳐 센다. 빠진 날은 휴무로 본다.
    /// </summary>
    public static int LongestWorkRun(IReadOnlyDictionary<int, string> days, int daysInMonth, int carriedDays = 0)
    {
        int longest = 0;
        int run = carriedDays;
        for (int day = 1; day <= daysInMonth; day++)
        {
            run = ShiftCodes.IsWorking(days.GetValueOrDefault(day, ShiftCodes.Off)) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    /// <summary>모든 직원이 한 달에 할 수 있는 밤 근무(N)의 상한(이번 달 날짜만 센다).</summary>
    public const int MaxNightsPerMonth = 7;

    /// <summary>리더 한 명이 한 달에 맡는 밤 근무 횟수.</summary>
    public const int LeaderNights = 4;

    /// <summary>
    /// 한 사람이 한 달에 할 수 있는 밤 근무 횟수의 상한: 월 상한 <see cref="MaxNightsPerMonth"/>회와 밤 근무 간격 규칙까지 본 <see cref="MaxNightsWithGapRule"/> 중 작은 쪽.
    /// 사전 점검, 생성하기 대화상자, 직원 화면이 모두 이 값을 쓴다.
    /// </summary>
    public static int MaxNightsPerPerson(int days, int maxRun, int offDays = 0) =>
        Math.Min(MaxNightsPerMonth, MaxNightsWithGapRule(days, maxRun, offDays));

    /// <summary>
    /// 한 팀이 추가 밤 근무자 몇 명이 필요한지. 팀의 밤 근무는 매일 1회이고 리더가 한 명당 4회를 맡으며, 나머지를 추가 밤 근무자가 나눠 맡는다.
    /// 한 사람이 맡을 수 있는 상한은 <see cref="MaxNightsPerPerson"/>의 가장 큰 경우(연속 근무 3일 이상)라, 이 수는 최소한 이만큼은 필요하다는 뜻이다.
    /// <paramref name="minOffDays"/>는 1인당 최소 휴무 일수(<see cref="OffDaysRange"/>의 최소)이며 모르면 0이다.
    /// </summary>
    public static int AdditionalNightStaffNeeded(int daysInMonth, int leaders, int minOffDays = 0)
    {
        int remaining = Math.Max(0, daysInMonth - leaders * LeaderNights);
        int perPerson = MaxNightsPerPerson(daysInMonth, 3, minOffDays);
        return remaining == 0 ? 0 : (int)Math.Ceiling(remaining / (double)Math.Max(1, perPerson));
    }

    /// <summary>
    /// 연속 근무 상한(maxRun일 근무 뒤 하루 휴무)만으로 본 한 달 최대 근무일 수.
    /// </summary>
    public static int MaxWorkDaysByConsecutiveLimit(int days, int maxRun)
    {
        return days - days / (maxRun + 1);
    }

    /// <summary>
    /// 밤 근무 간격 규칙까지 놓고 본, 한 사람이 한 달(<paramref name="days"/>일)에 할 수 있는 밤 근무 횟수의 상한. 필요조건이라 실제 최대보다 클 수는 있어도 작지는 않다.
    /// <para>
    /// 증명: 밤 근무 n회는 한 번에 B = min(3, maxRun)일까지 이어지므로 묶음이 k = ceil(n/B)개 이상 있다. 묶음이 이어서 끝나면 이틀 휴무가 따르고(달 끝에서 잘린 마지막 묶음만 예외),
    /// 다음 묶음 전에 D·E·M 근무일이 하루 이상 있어야 하므로 이웃한 묶음 사이마다 서로 다른 날이 3일 이상(휴무 2 + 근무 1) 필요하다. 그래서 n + 3(k − 1) ≤ days.
    /// 또 사이의 근무일 k − 1일은 밤이 아닌 근무일이라 근무일은 n + (k − 1)일 이상이고, 근무일은 days − <paramref name="offDays"/>일을 넘지 못한다(휴무 일수는 최소 휴무와 희망 휴무 중 큰 쪽).
    /// 이월과 다음 달 이어 가기는 더 막기만 하므로 여기서는 세지 않는다. 두 부등식을 모두 만족하는 가장 큰 n이 상한이다.
    /// </para>
    /// </summary>
    public static int MaxNightsWithGapRule(int days, int maxRun, int offDays = 0)
    {
        int block = Math.Max(1, Math.Min(3, maxRun));
        for (int n = days; n >= 1; n--)
        {
            int blocks = (n + block - 1) / block;
            if (n + 3 * (blocks - 1) <= days && n + (blocks - 1) <= days - offDays)
            {
                return n;
            }
        }

        return 0;
    }
}

/// <summary>
/// 한 완화 단계의 1인당 휴무 일수 계획. <see cref="Shortfall"/>은 휴무 합계가 휴무 기준의 합보다 모자란 일수(0이면 기준을 지킬 수 있다),
/// <see cref="IsAchievable"/>은 그 단계가 모자람을 메울 수 있는지, <see cref="MinReducedPeople"/>은 메우려면 줄어들어야 하는 가장 적은 사람 수다.
/// </summary>
public readonly record struct OffDayPlan(int Basis, int Min, int Max, int Shortfall, bool IsAchievable, int MinReducedPeople);
