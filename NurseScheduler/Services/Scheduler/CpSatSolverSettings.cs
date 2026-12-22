using System;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// CP-SAT 솔버 파라미터 계산. 워커 수와 조기 종료 허용치를 한곳에서 정한다.
/// </summary>
public static class CpSatSolverSettings
{
    /// <summary>
    /// CP-SAT 포트폴리오가 최적 증명용 LP 하한 워커(max_lp)를 포함하는 최소 워커 수.
    /// 4 이하로 줄이면 하한이 개선되지 않아 시간 한도를 모두 쓴다(실측).
    /// 코어가 이보다 적어도 이 값을 유지한다.
    /// </summary>
    public const int MinWorkers = 8;

    /// <summary>
    /// CP-SAT가 튜닝된 상한 구성. 그 이상은 이 규모의 모델에서 이득이 거의 없고,
    /// 128코어 같은 워크스테이션에서 데스크톱 앱이 CPU를 독점하지 않도록 막는다.
    /// </summary>
    public const int MaxWorkers = 16;

    public const double MaxTimeInSeconds = 15.0;

    public static int ResolveWorkerCount(int processorCount) =>
        Math.Clamp(processorCount, MinWorkers, MaxWorkers);

    /// <summary>
    /// 목적함수에서 근무 형태별 공정성 편차 합에 곱하는 가중치.
    /// 엔진의 목적함수와 <see cref="ComputeFairnessSafeGap"/>이 같은 값을 써야 허용치가 안전하다.
    /// </summary>
    public static int FairnessWeight(int daysInMonth) => daysInMonth + 1;

    /// <summary>
    /// 공정성 손실 없이 조기 종료할 수 있는 절대 허용치(absolute_gap_limit).
    /// 목적함수 = 근무 형태별 공정성 편차 합 × fairnessWeight + 총 근무일 편차 합.
    /// 총 근무일 편차 합은 월 휴무 균등 제약 때문에 0..maxWorkPenalty 범위에 갇힌다.
    /// 허용치 g가 fairnessWeight - 1 - maxWorkPenalty 이하이면, 종료 시점의 해는
    /// 최적해보다 공정성 편차 합이 클 수 없다(1단위만 커져도 목적값 차이가
    /// fairnessWeight - maxWorkPenalty 이상이 되어 g를 넘는다).
    /// 이 조건을 만족할 여유가 없으면 0을 돌려 최적 증명까지 진행한다.
    /// </summary>
    public static int ComputeFairnessSafeGap(
        int daysInMonth,
        int staffCount,
        int totalWorkingShifts,
        int minimumOffDays,
        int maximumOffDays)
    {
        if (staffCount <= 0)
        {
            return 0;
        }

        int fairnessWeight = FairnessWeight(daysInMonth);
        int averageWork = totalWorkingShifts / staffCount;
        int maxDeviationPerStaff = Math.Max(
            Math.Abs(daysInMonth - maximumOffDays - averageWork),
            Math.Abs(daysInMonth - minimumOffDays - averageWork));
        long maxWorkPenalty = (long)staffCount * maxDeviationPerStaff;

        long gap = fairnessWeight - 1 - maxWorkPenalty;
        return gap > 0 ? (int)gap : 0;
    }

    public static string Build(int randomSeed, int workers, int absoluteGapLimit, double maxTimeInSeconds = MaxTimeInSeconds) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} max_time_in_seconds:{maxTimeInSeconds:0.0##} num_workers:{workers} absolute_gap_limit:{absoluteGapLimit} relative_gap_limit:0");
}
