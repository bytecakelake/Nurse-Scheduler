using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>한 달이 규칙을 지키며 끝나도 다음 달 첫 며칠을 이어 갈 수 없는 근무표를 만들지 않는지 본다.</summary>
public class MonthEndTests
{
    // 작업 하나, 고정 시드, 정해진 계산량: PC 속도와 상관없이 같은 근무표가 나온다.
    private static GenerationOptions Repeatable(int seed, double budget = 0.05) => new() { Workers = 1, FixedSeed = seed, FairnessBudget = budget };

    // 팀마다 리더 1명, 신규 1명, 나머지 일반. 리더가 아닌 모든 직원이 추가 밤 근무자다.
    private static List<StaffMemberEntity> Staff(int perTeam)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        foreach (int team in new[] { 1, 2 })
        {
            for (int k = 0; k < perTeam; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = id++, Name = $"{team}팀-{k}", Role = role, TeamId = team, MaxConsecutiveDays = 4 });
            }
        }

        return staff;
    }

    private static ScheduleRequest Request(List<StaffMemberEntity> staff, int month, int seed, double budget = 0.05) => new()
    {
        Year = 2026,
        Month = month,
        StaffMembers = staff,
        LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        Options = Repeatable(seed, budget),
    };

    // 6월 1일(월요일)에는 낮·저녁·밤 6명과 M 1명이 일해야 하는데 직원 10명 중 4명이 그날 쉬기를 원하면 6월을 만들 수 없다.
    // 5월 자체는 만들 수 있으므로 5월은 규칙대로 만들되, 6월 초를 이어 갈 수 없다고 알린다.
    [Fact]
    public void Generate_WhenNextMonthStartCannotBeStaffed_FallsBackToTheMonthAndSaysSo()
    {
        var staff = Staff(5);
        var request = Request(staff, 5, 7);
        request.WantedRequests = [.. staff.Take(4).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 6, Day = 1 })];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.True(result.NextMonthNotGuaranteed);
        Assert.Empty(result.Warnings);
        Assert.All(result.Assignments.Values, days => Assert.Equal(31, days.Count));
    }

    // 다음 달 희망 휴무가 다음 달 첫날을 막지 않으면 이어 갈 수 있다고 확인하고, 그 날은 근무표에 담지 않는다.
    [Fact]
    public void Generate_WhenNextMonthStartCanBeStaffed_GuaranteesIt()
    {
        var staff = Staff(5);
        var request = Request(staff, 5, 7);
        request.WantedRequests = [new WantedOffEntity { StaffMemberId = staff[2].Id, Year = 2026, Month = 6, Day = 1 }];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.False(result.NextMonthNotGuaranteed);
        Assert.All(result.Assignments.Values, days => Assert.Equal(Enumerable.Range(1, 31), days.Keys.Order()));
    }

    // 다음 달 희망 휴무 때문에 이어 갈 수 없는 것은 이번 달의 문제가 아니므로, 이번 달이 불가능할 때의 진단에 섞이지 않는다.
    [Fact]
    public void Generate_WhenTheMonthItselfIsImpossible_DiagnosticsDoNotMentionTheNextMonth()
    {
        var staff = Staff(5);
        var request = Request(staff, 5, 7);
        request.WantedRequests =
        [
            .. staff.Take(4).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 6, Day = 1 }),
            .. staff.Take(6).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 5, Day = 12 }),
        ];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.False(result.NextMonthNotGuaranteed);
        Assert.DoesNotContain(result.DiagnosticBottlenecks, line => line.Contains("(1일)"));
        Assert.Contains(result.DiagnosticBottlenecks, line => line.Contains("12일"));
    }

    // 취소는 다음 달을 미리 보는 단계에서도 듣는다. 이미 취소됐으면 풀지 않고, 미리 보지 못한 것으로 바꿔 계속하지 않는다.
    [Fact]
    public void Generate_CancelledBeforeTheFirstRoster_StopsInsteadOfFallingBack()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new CpSatSchedulerEngine().GenerateSchedule(Request(Staff(5), 5, 7), onProgress: null, cts.Token);

        Assert.False(result.IsFeasible);
        Assert.True(result.StoppedByUser);
        Assert.False(result.NextMonthNotGuaranteed);
    }

    // ── 고정한 근무로 보는 미리 보기 규칙 ─────────────────────────────
    // 날 번호가 이번 달 일수보다 크면 다음 달 날이다. 모델은 근무 몇 칸만 못 박고 나머지는 솔버가 찾게 하므로,
    // 가능한 쪽은 "그 근무가 규칙에 어긋나지 않는다"는 것을, 불가능한 쪽은 "그 규칙 하나가 미리 보는 날에도 적용된다"는 것을 보인다.
    // 쌍마다 불가능한 쪽과 가능한 쪽은 못 박은 근무 한두 칸만 다르다.

    private static bool CanBeSolved(ScheduleRequest request, int lookaheadDays, params (uint Staff, int Day, string Shift)[] pins)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays);
        foreach (var (staff, day, shift) in pins)
        {
            built.Model.Add(built.X[(staff, day, shift)] == 1);
        }

        return Solvable(built); // 계산량 한도 없이 푼다. 모델은 작아서 증명까지 금방 끝난다.
    }

    // 12월 → 1월(해가 바뀜). 직원 id: 1팀 리더 1, 신규 2, 일반 3~5 / 2팀 리더 6, 신규 7, 일반 8~10.
    private const int December = 12;
    private const int DaysInDecember = 31;
    private const uint Leader1 = 1, Newbie1 = 2, General1 = 3, General2 = 4, General3 = 5, Leader2 = 6, Newbie2 = 7;

    private static ScheduleRequest December2026() => Request(Staff(5), December, 1);

    [Fact]
    public void Lookahead_NightOnTheLastDayConflictsWithAWantedOffOnTheNextMonthFirstDay()
    {
        var request = December2026();
        request.WantedRequests = [new WantedOffEntity { StaffMemberId = General1, Year = 2027, Month = 1, Day = 1 }];

        Assert.False(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Night)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember - 1, ShiftCodes.Night)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Day)));
    }

    [Fact]
    public void Lookahead_WantedOffOfAnotherMonthIsNotTakenForTheNextMonth()
    {
        var request = December2026();
        request.WantedRequests =
        [
            new WantedOffEntity { StaffMemberId = General1, Year = 2027, Month = 2, Day = 1 },
            new WantedOffEntity { StaffMemberId = General1, Year = 2026, Month = 1, Day = 1 }, // 같은 달이지만 다른 해
        ];

        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Night)));
    }

    [Fact]
    public void Lookahead_MiddleDutyFollowsTheCalendarOfTheNextMonth()
    {
        var request = December2026();

        // 2027년 1월 1일은 금요일, 2일은 토요일, 4일은 월요일이다.
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember + 1, ShiftCodes.Mid)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember + 4, ShiftCodes.Mid)));
        Assert.False(CanBeSolved(request, 5, (General1, DaysInDecember + 2, ShiftCodes.Mid)));
        Assert.False(CanBeSolved(request, 5, (General1, DaysInDecember + 5, ShiftCodes.Mid)));
    }

    [Fact]
    public void Lookahead_ALeaderNightOnTheLastLookaheadDayNeedsNoPartnerInsideIt()
    {
        var request = December2026();

        // 5일 밤 근무의 짝(6일)은 미리 보는 날 밖이라 혼자여도 된다. 3일 밤 근무는 짝이 2일이나 4일에 있어야 한다.
        Assert.True(CanBeSolved(request, 5, (Leader1, DaysInDecember + 5, ShiftCodes.Night), (Leader1, DaysInDecember + 4, ShiftCodes.Off)));
        Assert.False(CanBeSolved(request, 5,
            (Leader1, DaysInDecember + 3, ShiftCodes.Night), (Leader1, DaysInDecember + 2, ShiftCodes.Off), (Leader1, DaysInDecember + 4, ShiftCodes.Off)));
        Assert.True(CanBeSolved(request, 5, (Leader1, DaysInDecember + 3, ShiftCodes.Night), (Leader1, DaysInDecember + 4, ShiftCodes.Night)));
    }

    [Fact]
    public void Lookahead_ALeaderNightBlockThatRunsPastTheMonthEndBreaksTheRules()
    {
        var request = December2026();

        // 30·31일 밤 근무 한 묶음에 1일 밤 근무를 더하면 밤 근무가 2일 묶음이 아니게 된다.
        Assert.False(CanBeSolved(request, 5,
            (Leader1, DaysInDecember - 1, ShiftCodes.Night), (Leader1, DaysInDecember, ShiftCodes.Night), (Leader1, DaysInDecember + 1, ShiftCodes.Night)));
        Assert.True(CanBeSolved(request, 5,
            (Leader1, DaysInDecember - 1, ShiftCodes.Night), (Leader1, DaysInDecember, ShiftCodes.Night), (Leader1, DaysInDecember + 1, ShiftCodes.Off)));
        // 밤 근무 3일 연속은 2일 묶음 둘이 맞닿은 것이라 안 된다.
        Assert.False(CanBeSolved(request, 5,
            (Leader1, DaysInDecember + 1, ShiftCodes.Night), (Leader1, DaysInDecember + 2, ShiftCodes.Night), (Leader1, DaysInDecember + 3, ShiftCodes.Night)));
        // 쉬는 이틀과 낮 근무 하루 뒤의 새 묶음은 괜찮다(휴무만 지나면 밤 근무 묶음 사이 근무일 규칙에 걸린다).
        Assert.False(CanBeSolved(request, 5,
            (Leader1, DaysInDecember - 1, ShiftCodes.Night), (Leader1, DaysInDecember, ShiftCodes.Night),
            (Leader1, DaysInDecember + 3, ShiftCodes.Night), (Leader1, DaysInDecember + 4, ShiftCodes.Night)));
        Assert.True(CanBeSolved(request, 5,
            (Leader1, DaysInDecember - 1, ShiftCodes.Night), (Leader1, DaysInDecember, ShiftCodes.Night), (Leader1, DaysInDecember + 3, ShiftCodes.Day),
            (Leader1, DaysInDecember + 4, ShiftCodes.Night), (Leader1, DaysInDecember + 5, ShiftCodes.Night)));
    }

    [Fact]
    public void Lookahead_FourLeaderNightsAtMostInTheNextMonthStart()
    {
        var request = December2026();
        int j = DaysInDecember;

        // 마지막 날의 밤은 짝이 없어도 되므로, 짝 규칙, 밤 근무 뒤 휴무, 밤 근무 묶음 사이 근무일만으로는 미리 보는 날이 11일일 때 밤 5회까지 들어간다. 4회 한도가 이것을 막는다.
        Assert.False(CanBeSolved(request, 11, [.. new[] { 1, 2, 6, 7, 11 }.Select(d => (Leader1, j + d, ShiftCodes.Night))]));
        Assert.True(CanBeSolved(request, 11, [.. new[] { 1, 2, 6, 7 }.Select(d => (Leader1, j + d, ShiftCodes.Night))]));
    }

    [Fact]
    public void Lookahead_ALeaderHasNoEveningShiftInTheNextMonthStart()
    {
        var request = December2026();

        Assert.False(CanBeSolved(request, 5, (Leader1, DaysInDecember + 2, ShiftCodes.Evening)));
        Assert.True(CanBeSolved(request, 5, (Leader1, DaysInDecember + 2, ShiftCodes.Day)));
    }

    [Fact]
    public void Lookahead_CountsAThreeNightRunAcrossTheMonthEnd()
    {
        var request = December2026();

        // 12월 29일부터 1월 1일까지 밤 근무 4일 연속은 안 되고, 30일부터 3일 연속은 된다.
        Assert.False(CanBeSolved(request, 5, [.. Enumerable.Range(DaysInDecember - 2, 4).Select(d => (General1, d, ShiftCodes.Night))]));
        Assert.True(CanBeSolved(request, 5, [.. Enumerable.Range(DaysInDecember - 1, 3).Select(d => (General1, d, ShiftCodes.Night))]));
    }

    [Fact]
    public void Lookahead_KeepsTheTwoNewbiesApartOnTheNextMonthStart()
    {
        var request = December2026();

        Assert.False(CanBeSolved(request, 5, (Newbie1, DaysInDecember + 2, ShiftCodes.Day), (Newbie2, DaysInDecember + 2, ShiftCodes.Day)));
        Assert.True(CanBeSolved(request, 5, (Newbie1, DaysInDecember + 2, ShiftCodes.Day), (Newbie2, DaysInDecember + 2, ShiftCodes.Evening)));
    }

    [Fact]
    public void Lookahead_KeepsNightsAwayFromThoseWhoAreNotExtraNightWorkers()
    {
        var request = Request(Staff(6), December, 1); // 팀마다 추가 밤 근무자가 4명 이상이어야 한 명을 뺄 수 있다(1인 월 7회).
        request.LeaderNightDelegates.Remove(General3);

        Assert.False(CanBeSolved(request, 5, (General3, DaysInDecember + 2, ShiftCodes.Night)));
        Assert.True(CanBeSolved(request, 5, (General2, DaysInDecember + 2, ShiftCodes.Night)));
    }

    [Fact]
    public void Lookahead_AppliesTheDayRulesAcrossTheMonthEnd()
    {
        var request = December2026();

        // 밤 근무 뒤 이틀 휴무
        Assert.False(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Night), (General1, DaysInDecember + 2, ShiftCodes.Day)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Night), (General1, DaysInDecember + 3, ShiftCodes.Day)));
        // 저녁 다음 날 낮 금지
        Assert.False(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Evening), (General1, DaysInDecember + 1, ShiftCodes.Day)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember, ShiftCodes.Evening), (General1, DaysInDecember + 1, ShiftCodes.Evening)));
        // 연속 근무 최대 4일(이번 달 28~31일 근무 뒤 1일 근무는 5일째)
        (uint, int, string)[] run = [.. Enumerable.Range(DaysInDecember - 3, 4).Select(d => (General1, d, ShiftCodes.Day))];
        Assert.False(CanBeSolved(request, 5, [.. run, (General1, DaysInDecember + 1, ShiftCodes.Day)]));
        Assert.True(CanBeSolved(request, 5, [.. run, (General1, DaysInDecember + 1, ShiftCodes.Off)]));
    }

    [Fact]
    public void Lookahead_KeepsTheDailyHeadcountOfTheNextMonthStart()
    {
        var request = December2026();

        // 1팀 다섯 명 중 셋이 1일에 쉬면 낮·저녁·밤 셋을 채울 수 없다. 둘이면 남은 셋으로 채운다.
        Assert.False(CanBeSolved(request, 5,
            (Newbie1, DaysInDecember + 1, ShiftCodes.Off), (General1, DaysInDecember + 1, ShiftCodes.Off), (General2, DaysInDecember + 1, ShiftCodes.Off)));
        Assert.True(CanBeSolved(request, 5, (General1, DaysInDecember + 1, ShiftCodes.Off), (General2, DaysInDecember + 1, ShiftCodes.Off)));
    }

    // 미리 보지 않던 때 나온 4월 근무표의 마지막 7일(24~30일)이다. 규칙은 모두 지키지만 5월을 만들 수 없다.
    // 월 단위 규칙을 세지 않는 미리 보기도 리더의 밤 근무가 2일 묶음이라는 규칙을 지켜야 이것을 알아본다.
    // 순서는 팀마다 리더, 신규, 일반 셋이고 O는 휴무다.
    private static readonly string[] TrappedAprilEnds =
    [
        "DDDOONN", "NOOENOO", "OEODDDD", "ENNNOOE", "OOEMEEO",
        "MDDOODD", "ENOOEON", "OONNNOO", "DEEEONO", "NOODDEE",
    ];

    private static void PinAprilEnds(RosterModel built, ScheduleRequest april)
    {
        for (int i = 0; i < april.StaffMembers.Count; i++)
        {
            for (int k = 0; k < 7; k++)
            {
                string shift = TrappedAprilEnds[i][k] == 'O' ? ShiftCodes.Off : TrappedAprilEnds[i][k].ToString();
                built.Model.Add(built.X[(april.StaffMembers[i].Id, 24 + k, shift)] == 1);
            }
        }
    }

    private static bool Solvable(RosterModel built)
    {
        var status = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" }.Solve(built.Model);
        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal or CpSolverStatus.Infeasible, status.ToString());
        return status != CpSolverStatus.Infeasible;
    }

    private static (bool Feasibility, bool Fairness) PhasesCanBeSolved(int lookaheadDays)
    {
        var april = Request(Staff(5), 4, 1);
        var (feasibility, fairness) = CpSatSchedulerEngine.BuildPhaseModels(april, lookaheadDays);
        PinAprilEnds(feasibility, april);
        PinAprilEnds(fairness, april);
        return (Solvable(feasibility), Solvable(fairness));
    }

    [Fact]
    public void Lookahead_RejectsAnAprilEndThatMakesMayImpossible()
    {
        var staff = Staff(5);
        var carryover = staff.Select((s, i) => (s.Id, Days: TrappedAprilEnds[i]))
            .ToDictionary(
                x => x.Id,
                x => CarryoverCalculator.Calculate(x.Id, x.Days.Select((c, k) => (Day: 24 + k, Shift: c == 'O' ? ShiftCodes.Off : c.ToString())).ToDictionary(d => d.Day, d => d.Shift), 30));
        var may = Request(staff, 5, 1);
        may.Carryover = carryover;

        Assert.False(new CpSatSchedulerEngine().GenerateSchedule(may).IsFeasible); // 이 4월 끝은 5월을 막는다.

        Assert.Equal((true, true), PhasesCanBeSolved(0)); // 4월만 보면 규칙을 모두 지킨다.
        Assert.Equal((false, false), PhasesCanBeSolved(CpSatSolverSettings.LookaheadDays)); // 첫 근무표 단계도 공정성 단계도 이 끝을 거절한다.
    }

    [Theory]
    [InlineData(CpSolverStatus.Feasible, false, "Use")]
    [InlineData(CpSolverStatus.Optimal, false, "Use")]
    [InlineData(CpSolverStatus.Optimal, true, "Use")]
    [InlineData(CpSolverStatus.Infeasible, false, "Fallback")]
    [InlineData(CpSolverStatus.Unknown, false, "Fallback")]
    [InlineData(CpSolverStatus.ModelInvalid, false, "Fallback")]
    [InlineData(CpSolverStatus.Infeasible, true, "Stopped")]
    [InlineData(CpSolverStatus.Unknown, true, "Stopped")]
    public void JudgeLookahead_NeverTurnsAFailedLookaheadIntoAnImpossibleMonth(CpSolverStatus status, bool cancelled, string expected)
    {
        Assert.Equal(expected, CpSatSchedulerEngine.JudgeLookahead(status, cancelled).ToString());
    }
}
