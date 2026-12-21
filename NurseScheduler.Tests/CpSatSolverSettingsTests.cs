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
        Assert.Equal(
            "random_seed:7 max_time_in_seconds:15.0 num_workers:8 absolute_gap_limit:21 relative_gap_limit:0",
            CpSatSolverSettings.Build(7, 8, 21));
    }
}
