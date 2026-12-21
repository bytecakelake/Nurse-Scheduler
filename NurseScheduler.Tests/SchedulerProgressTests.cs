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
    private static ScheduleRequest CreateRequest(int seed) => new()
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
        RandomSeed = seed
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
        // 최적 증명 여부는 CPU 부하에 따라 시간 한도에 걸릴 수 있어 단언하지 않는다.
        Assert.False(result.StoppedByUser);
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
        var request = CreateRequest(200);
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
    }

    [Fact]
    public void GenerateSchedule_CancelledBeforeStart_ReturnsStoppedWithoutDiagnostics()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new CpSatSchedulerEngine().GenerateSchedule(CreateRequest(300), null, cts.Token);

        Assert.False(result.IsFeasible);
        Assert.True(result.StoppedByUser);
        Assert.Empty(result.DiagnosticBottlenecks);
    }
}
