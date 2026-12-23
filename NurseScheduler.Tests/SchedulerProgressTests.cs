using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class SchedulerProgressTests
{
    private static ScheduleRequest CreateRequest(int seed, FairnessEffort effort = FairnessEffort.Normal, double? budget = null) => new()
    {
        Year = 2026,
        Month = 5,
        StaffMembers =
        [
            new StaffMemberEntity { Id = 1, Name = "김수간", Role = NurseRole.Leader, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 2, Name = "이간호", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 3, Name = "박간호", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 4, Name = "최간호", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 5, Name = "정신규", Role = NurseRole.Newbie, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 6, Name = "한수간", Role = NurseRole.Leader, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 7, Name = "윤간호", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 8, Name = "장간호", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 9, Name = "임간호", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { Id = 10, Name = "강신규", Role = NurseRole.Newbie, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
        ],
        LeaderNightDelegates = [2, 3, 4, 5, 7, 8, 9, 10],
        RandomSeed = seed,
        Options = new GenerationOptions { FairnessEffort = effort, FairnessBudget = budget }
    };

    private static List<ValidationWarning> Validate(ScheduleRequest request, Dictionary<uint, Dictionary<int, string>> assignments) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.StaffMembers, assignments,
            request.WantedRequests, request.LeaderNightDelegates, request.Carryover);

    [Fact]
    public void GenerateSchedule_ReportsImprovingHardFeasibleCandidates()
    {
        var request = CreateRequest(100);
        var progress = new List<ScheduleProgress>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.False(result.StoppedByUser);
        Assert.NotEqual(ScheduleStopReason.StoppedByUser, result.StopReason);
        Assert.NotEmpty(progress);
        Assert.Equal(Enumerable.Range(1, progress.Count), progress.Select(p => p.SolutionCount));
        for (int i = 1; i < progress.Count; i++)
        {
            Assert.True(progress[i].Objective <= progress[i - 1].Objective);
        }
        // 중간 결과도 근무 규칙(제약)을 모두 지켜야 화면에 보여줄 수 있다.
        Assert.All(progress, p => Assert.Empty(Validate(request, p.Assignments)));
    }

    [Fact]
    public void GenerateSchedule_StopAfterFirstCandidate_ReturnsBestSoFar()
    {
        // 보통 단계는 고른 근무표에서 스스로 멈출 수 있어, 멈춤만으로 끝나는 꼼꼼하게 단계로 본다.
        var request = CreateRequest(200, FairnessEffort.Thorough);
        using var cts = new CancellationTokenSource();
        ScheduleProgress? last = null;

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request,
            p =>
            {
                last = p;
                cts.Cancel();
            },
            cts.Token);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.NotNull(last);
        Assert.Empty(result.Warnings);
        Assert.Equal(!result.IsOptimal, result.StoppedByUser);
        Assert.Equal(result.IsOptimal ? ScheduleStopReason.ProvenFairest : ScheduleStopReason.StoppedByUser, result.StopReason);
    }

    [Fact]
    public void Normal_StopsAtFirstRosterWithEveryGroupWithinOne()
    {
        // 계산량을 넉넉히 줘서 고른 근무표 기준이 아니면 끝나지 않게 한다(이 입력은 고른 근무표에 금방 닿는다).
        var request = CreateRequest(300, budget: 50);
        var spreads = new List<int>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request, p => spreads.Add(CpSatSchedulerEngine.MaxFairnessSpread(request, p.Assignments)), CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Contains(result.StopReason, new[] { ScheduleStopReason.Balanced, ScheduleStopReason.ProvenFairest });
        Assert.True(CpSatSchedulerEngine.MaxFairnessSpread(request, result.Assignments) <= 1);
        // 고른 근무표에서 멈췄으면 그 뒤로 더 찾지 않았어야 한다(최적 증명과 겹친 경우만 예외).
        Assert.True(
            result.StopReason == ScheduleStopReason.Balanced || spreads.FindIndex(spread => spread <= 1) == spreads.Count - 1,
            $"{result.StopReason}: {string.Join(", ", spreads)}");
    }

    [Fact]
    public void Thorough_DoesNotStopAtBalancedRoster()
    {
        // 같은 입력에서 보통 단계는 고른 근무표에서 멈추지만, 꼼꼼하게 단계는 증명이나 계산량으로만 끝난다.
        var request = CreateRequest(300, FairnessEffort.Thorough, budget: 2);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Contains(result.StopReason, new[] { ScheduleStopReason.EffortLimit, ScheduleStopReason.ProvenFairest });
    }

    [Fact]
    public void GenerateSchedule_CancelledBeforeStart_ReturnsStoppedWithoutDiagnostics()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new CpSatSchedulerEngine().GenerateSchedule(CreateRequest(300), null, cts.Token);

        Assert.False(result.IsFeasible);
        Assert.True(result.StoppedByUser);
        Assert.Equal(ScheduleStopReason.None, result.StopReason);
        Assert.Empty(result.DiagnosticBottlenecks);
    }
}
