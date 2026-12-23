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
        // 두 번째로 알린 근무표가 공정성 단계의 첫 근무표다. 멈춘 뒤에는 더 찾지 않고 그 근무표를 돌려줘야 한다.
        var request = CreateRequest(200, FairnessEffort.Thorough);
        request.Options.Workers = 1;
        using var cts = new CancellationTokenSource();
        var progress = new List<ScheduleProgress>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request,
            p =>
            {
                progress.Add(p);
                if (progress.Count == 2)
                {
                    cts.Cancel();
                }
            },
            cts.Token);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(2, progress.Count);
        Assert.Equal(progress[1].Assignments, result.Assignments);
        Assert.Empty(result.Warnings);
        Assert.False(result.IsFairnessSkipped);
        Assert.True(result.StoppedByUser);
        Assert.Equal(ScheduleStopReason.StoppedByUser, result.StopReason);
    }

    [Fact]
    public void GenerateSchedule_StopAtTheFirstRoster_ReturnsItAndSaysFairnessWasSkipped()
    {
        // 첫 근무표가 화면에 나온 뒤, 공정성 단계가 근무표를 내기 전에 멈춘 경우.
        var request = CreateRequest(200);
        using var cts = new CancellationTokenSource();
        var progress = new List<ScheduleProgress>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request,
            p =>
            {
                progress.Add(p);
                cts.Cancel();
            },
            cts.Token);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(progress.Single().Assignments, result.Assignments);
        Assert.Empty(result.Warnings);
        Assert.True(result.IsFairnessSkipped);
        Assert.True(result.StoppedByUser);
        Assert.Equal(ScheduleStopReason.StoppedByUser, result.StopReason);
    }

    [Fact]
    public void Normal_StopsAtFirstRosterWithEveryGroupWithinOne()
    {
        // 작업 하나로 풀면 탐색 순서가 정해져 결과가 PC와 상관없다.
        // 2026년 9월, 시드 16은 작업 하나로 풀 때 계산량 15 안에 고른 근무표에 닿고, 증명에는 이르지 않는다.
        var request = CreateRequest(16, budget: 15);
        request.Month = 9;
        request.Options.Workers = 1;
        var spreads = new List<int>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request, p => spreads.Add(CpSatSchedulerEngine.MaxFairnessSpread(request, p.Assignments)), CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(ScheduleStopReason.Balanced, result.StopReason);
        Assert.False(result.IsOptimal);
        Assert.True(spreads[^1] <= 1, string.Join(", ", spreads));
        Assert.All(spreads[..^1], spread => Assert.True(spread > 1, string.Join(", ", spreads)));
    }

    [Fact]
    public void Thorough_DoesNotStopAtBalancedRoster()
    {
        // 같은 입력과 탐색 순서에서 보통 단계는 고른 근무표에서 멈추지만, 꼼꼼하게 단계는 그 뒤로도 계속한다.
        var request = CreateRequest(16, FairnessEffort.Thorough, budget: 15);
        request.Month = 9;
        request.Options.Workers = 1;
        var spreads = new List<int>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request, p => spreads.Add(CpSatSchedulerEngine.MaxFairnessSpread(request, p.Assignments)), CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Contains(result.StopReason, new[] { ScheduleStopReason.EffortLimit, ScheduleStopReason.ProvenFairest });
        Assert.True(spreads.FindIndex(spread => spread <= 1) < spreads.Count - 1, string.Join(", ", spreads));
    }

    [Fact]
    public void FairnessBudget_EndsSearchThatAlreadyFoundRosters()
    {
        // 공정성 단계가 근무표를 찾은 뒤 계산량을 다 쓰면 끝난 이유는 계산량이다(멈춤이나 증명이 아니다).
        var request = CreateRequest(300, FairnessEffort.Thorough, budget: 2);
        request.Options.Workers = 1;
        int found = 0;

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, _ => found++, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.True(found > 0);
        Assert.Equal(ScheduleStopReason.EffortLimit, result.StopReason);
        Assert.False(result.StoppedByUser);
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
