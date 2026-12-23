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
        foreach (var team in new[] { NurseTeam.Team1, NurseTeam.Team2 })
        {
            for (int k = 0; k < perTeam; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { Id = id++, Name = $"{(int)team}팀-{k}", Role = role, Team = team, MaxConsecutiveDays = 4 });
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

    // 팀마다 5명이면 연속 근무를 다 채운 사람과 밤 근무를 마친 사람이 4월 말에 한 팀에 몰려, 5월 1일에 일할 사람이 모자라는 근무표가 나왔다.
    // 아래 시드와 계산량은 미리 보지 않던 때 4월 근무표가 규칙을 모두 지키는데도 5월을 만들 수 없던 것들이다.
    // 계산량이 큰 둘은 공정성 단계의 근무표도 미리 보아야 이어 갈 수 있다는 것을 본다.
    [Theory]
    [InlineData(19, 0.05)]
    [InlineData(74, 0.05)]
    [InlineData(17, 0.5)]
    [InlineData(27, 0.5)]
    public void Generate_FivePerTeam_NextMonthCanBeGenerated(int seed, double budget)
    {
        var staff = Staff(5);
        var engine = new CpSatSchedulerEngine();

        var april = engine.GenerateSchedule(Request(staff, 4, seed, budget));

        Assert.True(april.IsFeasible, april.ErrorMessage);
        Assert.False(april.NextMonthNotGuaranteed);
        Assert.All(april.Assignments.Values, days => Assert.Equal(30, days.Count));
        var may = Request(staff, 5, 1, budget);
        may.Carryover = staff.ToDictionary(s => s.Id, s => CarryoverCalculator.Calculate(s.Id, april.Assignments[s.Id], 30));
        var result = engine.GenerateSchedule(may);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
    }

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

    // 미리 보지 않던 때 나온 4월 근무표의 마지막 7일(24~30일)이다. 규칙은 모두 지키지만 5월을 만들 수 없다.
    // 월 단위 규칙을 세지 않는 미리 보기도 리더의 밤 근무가 2일 묶음이라는 규칙을 지켜야 이것을 알아본다.
    // 순서는 팀마다 리더, 신규, 일반 셋이고 O는 휴무다.
    private static readonly string[] TrappedAprilEnds =
    [
        "DDDOONN", "NOOENOO", "OEODDDD", "ENNNOOE", "OOEMEEO",
        "MDDOODD", "ENOOEON", "OONNNOO", "DEEEONO", "NOODDEE",
    ];

    private static RosterModel PinAprilEnds(ScheduleRequest april, int lookaheadDays)
    {
        var built = RosterModel.Build(april, diagnosticMode: false, lookaheadDays);
        for (int i = 0; i < april.StaffMembers.Count; i++)
        {
            for (int k = 0; k < 7; k++)
            {
                string shift = TrappedAprilEnds[i][k] == 'O' ? ShiftCodes.Off : TrappedAprilEnds[i][k].ToString();
                built.Model.Add(built.X[(april.StaffMembers[i].Id, 24 + k, shift)] == 1);
            }
        }

        return built;
    }

    [Fact]
    public void Lookahead_RejectsAnAprilEndThatMakesMayImpossible()
    {
        var staff = Staff(5);
        var april = Request(staff, 4, 1);
        var carryover = staff.Select((s, i) => (s.Id, Days: TrappedAprilEnds[i]))
            .ToDictionary(
                x => x.Id,
                x => CarryoverCalculator.Calculate(x.Id, x.Days.Select((c, k) => (Day: 24 + k, Shift: c == 'O' ? ShiftCodes.Off : c.ToString())).ToDictionary(d => d.Day, d => d.Shift), 30));
        var may = Request(staff, 5, 1);
        may.Carryover = carryover;

        Assert.False(new CpSatSchedulerEngine().GenerateSchedule(may).IsFeasible); // 이 4월 끝은 5월을 막는다.

        Assert.True(CanBeSolved(PinAprilEnds(april, 0))); // 4월만 보면 규칙을 모두 지킨다.
        Assert.False(CanBeSolved(PinAprilEnds(april, CpSatSolverSettings.LookaheadDays)));
    }

    private static bool CanBeSolved(RosterModel built)
    {
        var status = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" }.Solve(built.Model);
        Assert.NotEqual(CpSolverStatus.Unknown, status);
        return status is CpSolverStatus.Feasible or CpSolverStatus.Optimal;
    }
}
