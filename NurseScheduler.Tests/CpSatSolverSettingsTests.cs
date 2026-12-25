using System;
using System.Globalization;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class CpSatSolverSettingsTests
{
    [Theory]
    [InlineData(1, 8)]
    [InlineData(4, 8)]
    [InlineData(8, 8)]
    [InlineData(12, 12)]
    [InlineData(16, 16)]
    [InlineData(64, 16)]
    [InlineData(128, 16)]
    public void ResolveWorkerCount_KeepsPortfolioMinimumAndCapsLargeMachines(int processors, int expected)
    {
        Assert.Equal(expected, CpSatSolverSettings.ResolveWorkerCount(processors));
    }

    [Fact]
    public void ComputeFairnessSafeGap_StandardMay2026Roster()
    {
        // 31일, 10명, 필요 근무 195회(6×31 + 월·금 9회), 휴무 11~12일.
        // 근무일 19~20, 평균 19 → 1인 최대 편차 1, 근무일 편차 합 최대 10.
        // 허용치 = (31 + 1) - 1 - 10 = 21.
        Assert.Equal(21, CpSatSolverSettings.ComputeFairnessSafeGap(31, 10, 195, 11, 12));
    }

    [Fact]
    public void ComputeFairnessSafeGap_FallsBackToOptimalProofWhenNoRoom()
    {
        // 인원이 많아 근무일 편차 합 상한이 공정성 가중치 이상이면 허용치를 두지 않는다.
        Assert.Equal(0, CpSatSolverSettings.ComputeFairnessSafeGap(30, 40, 30 * 6 + 8, 25, 26));
        Assert.Equal(0, CpSatSolverSettings.ComputeFairnessSafeGap(31, 0, 0, 0, 0));
    }

    [Fact]
    public void Build_UsesInvariantFormatting()
    {
        // 솔버 설정에 "10,0"처럼 쓰면 솔버가 프로세스를 끝낸다.
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(
                "random_seed:7 max_deterministic_time:2.5 num_workers:8 absolute_gap_limit:21 relative_gap_limit:0",
                CpSatSolverSettings.BuildFairness(7, 8, 21, 2.5));
            Assert.Equal("random_seed:7 max_deterministic_time:30.0 num_workers:1", CpSatSolverSettings.BuildConflictSearch(7, 30));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void NoStepUsesWallClockLimit()
    {
        // 벽시계 한도는 느린 PC에서 근무표를 찾기 전에 멈출 수 있다. 첫 근무표 단계에는 어떤 한도도 없다.
        Assert.Equal("random_seed:7 num_workers:8", CpSatSolverSettings.BuildFeasibility(7, 8));
        Assert.DoesNotContain("max_time_in_seconds", CpSatSolverSettings.BuildFairness(7, 8, 21, 2.5));
        Assert.DoesNotContain("max_time_in_seconds", CpSatSolverSettings.BuildConflictSearch(7, 30));
    }

    [Fact]
    public void FairnessBudget_GrowsWithEffort()
    {
        double fast = CpSatSolverSettings.FairnessBudget(FairnessEffort.Fast);
        double normal = CpSatSolverSettings.FairnessBudget(FairnessEffort.Normal);
        double thorough = CpSatSolverSettings.FairnessBudget(FairnessEffort.Thorough);

        Assert.True(0 < fast && fast < normal && normal < thorough, $"{fast} < {normal} < {thorough}");
    }

    [Fact]
    public void FairnessEffort_DefaultsToNormalAndKeepsStoredValues()
    {
        // 사용자의 선택을 저장할 수 있도록 값이 바뀌지 않아야 한다.
        Assert.Equal(FairnessEffort.Normal, new ScheduleRequest().Options.FairnessEffort);
        Assert.Equal([1, 2, 3], Enum.GetValues<FairnessEffort>().Select(e => (int)e));
    }

    [Fact]
    public void Options_DefaultsAreAutomatic()
    {
        var request = new ScheduleRequest { RandomSeed = 123 };

        Assert.Empty(CpSatSolverSettings.Validate(request.Options, processorCount: 2));
        Assert.Equal(CpSatSolverSettings.MinWorkers, CpSatSolverSettings.ResolveWorkers(request.Options, processorCount: 2));
        Assert.Equal(123, CpSatSolverSettings.ResolveSeed(request));
        Assert.Equal(CpSatSolverSettings.FairnessBudget(FairnessEffort.Normal), CpSatSolverSettings.ResolveFairnessBudget(request.Options));
    }

    [Fact]
    public void Options_OverridesWinOverDefaults()
    {
        var request = new ScheduleRequest
        {
            RandomSeed = 123,
            Options = new GenerationOptions { FairnessEffort = FairnessEffort.Fast, Workers = 2, FixedSeed = 7, FairnessBudget = 3.5 },
        };

        Assert.Empty(CpSatSolverSettings.Validate(request.Options, processorCount: 2));
        Assert.Equal(2, CpSatSolverSettings.ResolveWorkers(request.Options, processorCount: 2));
        Assert.Equal(7, CpSatSolverSettings.ResolveSeed(request));
        Assert.Equal(3.5, CpSatSolverSettings.ResolveFairnessBudget(request.Options));
    }

    [Theory]
    [InlineData(0, null, 2)]
    [InlineData(3, null, 2)]
    [InlineData(null, 0.0, 2)]
    [InlineData(null, 601.0, 2)]
    [InlineData(null, double.NaN, 2)]
    public void Options_OutOfRangeIsRejected(int? workers, double? budget, int processorCount)
    {
        var options = new GenerationOptions { Workers = workers, FairnessBudget = budget };

        Assert.Single(CpSatSolverSettings.Validate(options, processorCount));
    }

    [Fact]
    public void Options_UnknownEffortIsRejected()
    {
        Assert.Single(CpSatSolverSettings.Validate(new GenerationOptions { FairnessEffort = (FairnessEffort)9 }, processorCount: 8));
    }

    // 고정 시드는 정수라면 무엇이든 받는다. 0과 음수를 포함해 실제 솔버가 받아들이는지 아주 작은 문제로 확인한다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void CpSat_AcceptsAnyIntegerAsRandomSeed(int seed)
    {
        var model = new Google.OrTools.Sat.CpModel();
        var x = model.NewIntVar(0, 5, "x");
        model.Add(x >= 3);
        var solver = new Google.OrTools.Sat.CpSolver { StringParameters = CpSatSolverSettings.BuildFeasibility(seed, 1) };

        var status = solver.Solve(model);

        Assert.Equal(Google.OrTools.Sat.CpSolverStatus.Optimal, status);
        Assert.InRange(solver.Value(x), 3, 5);
    }

    [Fact]
    public void Build_NegativeSeed_UsesAPlainMinusSignInEveryCulture()
    {
        // 스웨덴어 등은 음수 부호가 U+2212라 CP-SAT가 읽지 못하고 앱을 강제 종료한다.
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NegativeSign = "\u2212";
            System.Globalization.CultureInfo.CurrentCulture = culture;

            Assert.All(
                [
                    CpSatSolverSettings.BuildFeasibility(-1, 2),
                    CpSatSolverSettings.BuildLookahead(-1, 2, 1),
                    CpSatSolverSettings.BuildFairness(-1, 2, 0, 1),
                    CpSatSolverSettings.BuildConflictSearch(-1, 1),
                ],
                text => Assert.StartsWith("random_seed:-1 ", text));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }
}
