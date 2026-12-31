using System;
using System.Collections.Generic;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 전월 저장 근무표에서 이번 달 시작에 이어지는 상태(연속 근무, 밤 근무, 밤 근무 뒤 휴무)를 계산한다.
/// </summary>
public static class CarryoverCalculator
{
    /// <param name="staffId">직원 ID.</param>
    /// <param name="previousMonth">전월 일자별 근무 코드. 빠진 날은 휴무로 본다.</param>
    /// <param name="previousMonthDays">전월 일수.</param>
    public static PreviousMonthCarryover Calculate(uint staffId, IReadOnlyDictionary<int, string> previousMonth, int previousMonthDays)
    {
        string ShiftOn(int day) => previousMonth.TryGetValue(day, out var code) ? code : ShiftCodes.Off;

        var carryover = new PreviousMonthCarryover { StaffMemberId = staffId, HasKnownPreviousMonthLastDay = previousMonth.ContainsKey(previousMonthDays) };

        for (int d = Math.Max(1, previousMonthDays - 3); d <= previousMonthDays; d++)
        {
            carryover.Last4DaysShifts.Add(ShiftOn(d));
        }

        // 월말까지 이어진 연속 근무일
        int work = 0;
        for (int d = previousMonthDays; d >= 1 && ShiftCodes.IsWorking(ShiftOn(d)); d--)
        {
            work++;
        }

        carryover.ConsecutiveWorkDaysAtMonthEnd = work;

        // 월말에 끝나지 않은 밤 근무 연속 횟수: 마지막 날이 밤 근무일 때만 센다.
        int nights = 0;
        for (int d = previousMonthDays; d >= 1 && ShiftOn(d) == ShiftCodes.Night; d--)
        {
            nights++;
        }

        carryover.ConsecutiveNightsAtMonthEnd = nights;

        // 마지막 밤 근무 뒤 이어진 휴무 일수(이틀이면 이미 충족). 밤 근무 뒤 다른 근무가 있었으면 해당 없음.
        if (nights > 0)
        {
            carryover.OffDaysAfterLastNightAtMonthEnd = 0;
        }
        else
        {
            int offs = 0;
            int d = previousMonthDays;
            while (d >= 1 && ShiftCodes.IsOff(ShiftOn(d)))
            {
                offs++;
                d--;
            }

            bool followsNight = d >= 1 && ShiftOn(d) == ShiftCodes.Night;
            carryover.OffDaysAfterLastNightAtMonthEnd = followsNight ? Math.Min(offs, 2) : 2;

            // 밤 근무 묶음이 끝난 뒤 휴무만 이어졌다면(며칠이든) 다음 밤 근무 전에 근무일이 필요하다. 위 값은 2로 막아 두므로 따로 센다.
            carryover.OffOnlySinceLastNightAtMonthEnd = followsNight;
        }

        return carryover;
    }
}
