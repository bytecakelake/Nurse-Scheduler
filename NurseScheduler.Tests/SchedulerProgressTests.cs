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
            new StaffMemberEntity { TenureMonths = 24, Id = 1, Name = "김수간", Role = NurseRole.Leader, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 2, Name = "이간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 3, Name = "박간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 4, Name = "최간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 5, Name = "정신규", Role = NurseRole.Newbie, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 6, Name = "한수간", Role = NurseRole.Leader, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 7, Name = "윤간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 8, Name = "장간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 9, Name = "임간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 10, Name = "강신규", Role = NurseRole.Newbie, TeamId = 2, MaxConsecutiveDays = 4 },
        ],
        LeaderNightDelegates = [2, 3, 4, 5, 7, 8, 9, 10],
        RandomSeed = seed,
        Options = new GenerationOptions { FairnessEffort = effort, FairnessBudget = budget }
    };

    private static List<ValidationWarning> Validate(ScheduleRequest request, Dictionary<uint, Dictionary<int, string>> assignments) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.StaffMembers, assignments, RosterRuleSet.Current,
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
        var request = CreateRequest(200, FairnessEffort.Thorough, CpSatSolverSettings.MaxFairnessBudget);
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

    [Theory]
    [InlineData(true, true, false, false, ScheduleStopReason.ProvenFairest)]
    [InlineData(true, false, true, false, ScheduleStopReason.ProvenFairest)]
    [InlineData(false, true, false, true, ScheduleStopReason.Balanced)]
    [InlineData(false, true, true, true, ScheduleStopReason.Balanced)]
    [InlineData(false, false, true, false, ScheduleStopReason.StoppedByUser)]
    [InlineData(false, false, false, false, ScheduleStopReason.EffortLimit)]
    public void ChooseFairnessRoster_KeepsTheBalancedRosterWhenAnotherArrivesLater(
        bool proven, bool hasBalanced, bool cancelled, bool usesBalanced, ScheduleStopReason expected)
    {
        Dictionary<uint, Dictionary<int, string>> last = [], balanced = [];

        var (assignments, reason) = CpSatSchedulerEngine.ChooseFairnessRoster(proven, last, hasBalanced ? balanced : null, cancelled);

        Assert.Same(usesBalanced ? balanced : last, assignments);
        Assert.Equal(expected, reason);
    }

    private static Dictionary<uint, Dictionary<int, string>> AllOff(ScheduleRequest request) =>
        request.StaffMembers.ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off));

    [Fact]
    public void FairnessReports_AfterTheBalancedRoster_ReportNothingMoreAndKeepIt()
    {
        // 솔버는 멈추라고 한 뒤에도 다른 작업이 찾은 근무표를 더 보낼 수 있다. 고른 근무표를 잡은 뒤에는 그것을 알리지 않아야 화면의 마지막 근무표가 돌려주는 것과 같다.
        var request = CreateRequest(1);
        var balanced = AllOff(request);
        var later = AllOff(request);
        later[1][1] = ShiftCodes.Day;
        var reported = new List<ScheduleProgress>();
        var reports = new FairnessReports(request, reported.Add);

        Assert.True(reports.Report(() => new ScheduleProgress { SolutionCount = 1, Assignments = balanced }));
        Assert.True(reports.Report(() => throw new InvalidOperationException("멈춘 뒤에는 근무표를 만들지 않는다.")));
        Assert.True(reports.Report(() => new ScheduleProgress { SolutionCount = 2, Assignments = later }));

        Assert.Same(balanced, reports.Balanced);
        Assert.Same(balanced, Assert.Single(reported).Assignments);
    }

    [Fact]
    public void FairnessReports_ReportEveryRosterThatIsNotBalancedAndKeepSearching()
    {
        var request = CreateRequest(1);
        var uneven = AllOff(request);
        uneven[2] = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Day); // 같은 팀 일반·신규와 낮 근무 횟수가 31회 차이
        var reported = new List<ScheduleProgress>();
        var reports = new FairnessReports(request, reported.Add);

        Assert.False(reports.Report(() => new ScheduleProgress { SolutionCount = 1, Assignments = uneven }));
        Assert.False(reports.Report(() => new ScheduleProgress { SolutionCount = 2, Assignments = uneven }));

        Assert.Null(reports.Balanced);
        Assert.Equal([1, 2], reported.Select(p => p.SolutionCount));
    }

    [Fact]
    public void FairnessReports_OtherEffortsNeverStopOnABalancedRoster()
    {
        var request = CreateRequest(1, FairnessEffort.Thorough);
        var reports = new FairnessReports(request, null);

        Assert.False(reports.Report(() => new ScheduleProgress { Assignments = AllOff(request) }));
        Assert.Null(reports.Balanced);
    }

    [Fact]
    public void Normal_StopsAtRosterWithEveryGroupWithinOne()
    {
        // 가장 공정한 근무표가 모든 그룹에서 차이 1회 이하인 입력이다. 계산량이 넉넉하면 어떤 순서로 탐색하든 고른 근무표를 만나 멈춘다.
        // 드물게 고른 근무표를 만나는 순간 가장 공정하다는 증명도 함께 끝나므로, 그때는 시드를 바꿔 다시 본다.
        // 꼼꼼하게 단계는 같은 종류의 입력에서 멈추지 않고 증명까지 간다(Thorough_ProvesFairestRosterAndBalancesSameGroupWithinOne).
        var reasons = new List<ScheduleStopReason>();
        for (int seed = 1; seed <= 5 && !reasons.Contains(ScheduleStopReason.Balanced); seed++)
        {
            var request = CreateRequest(seed, budget: CpSatSolverSettings.MaxFairnessBudget);
            var progress = new List<ScheduleProgress>();

            var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

            Assert.True(result.IsFeasible, result.ErrorMessage);
            Assert.True(CpSatSchedulerEngine.MaxFairnessSpread(request, result.Assignments) <= 1);
            Assert.Contains(result.StopReason, new[] { ScheduleStopReason.Balanced, ScheduleStopReason.ProvenFairest });
            reasons.Add(result.StopReason);
            if (result.StopReason == ScheduleStopReason.Balanced)
            {
                Assert.Equal(progress[^1].Assignments, result.Assignments); // 고른 근무표에서 멈추면 화면에 마지막으로 보인 근무표를 돌려준다.
            }
        }

        Assert.Contains(ScheduleStopReason.Balanced, reasons);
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
