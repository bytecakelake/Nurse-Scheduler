using System;
using System.Collections.Generic;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// CP-SAT 솔버 파라미터 계산. 워커 수, 조기 종료 허용치, 계산량을 한곳에서 정한다.
/// 계산량은 벽시계 시간이 아니라 CP-SAT의 결정적 시간(deterministic time)으로 정해, PC 속도와 상관없이
/// 같은 만큼 탐색하고 끝난다. 느린 PC는 같은 계산을 더 오래 할 뿐 결과가 나빠지지 않는다.
/// </summary>
public static class CpSatSolverSettings
{
    /// <summary>
    /// CP-SAT 포트폴리오가 최적 증명용 LP 하한 워커(max_lp)를 포함하는 최소 워커 수.
    /// 4 이하로 줄이면 하한이 개선되지 않아 계산량을 모두 쓴다(실측).
    /// 코어가 이보다 적어도 이 값을 유지한다.
    /// </summary>
    public const int MinWorkers = 8;

    /// <summary>
    /// CP-SAT가 튜닝된 상한 구성. 그 이상은 이 규모의 모델에서 이득이 거의 없고,
    /// 128코어 같은 워크스테이션에서 데스크톱 앱이 CPU를 독점하지 않도록 막는다.
    /// </summary>
    public const int MaxWorkers = 16;

    /// <summary>
    /// 근무표를 만들 수 없을 때 부딪히는 조건을 찾는 추가 탐색의 계산량(결정적 시간).
    /// 근무표가 없다는 결론은 그 전에 이미 나 있으므로, 이 탐색이 끝나지 않아도 결과는 바뀌지 않는다.
    /// </summary>
    public const double ConflictSearchBudget = 30.0;

    /// <summary>
    /// 이번 달을 만들 때 다음 달에서 미리 보는 날 수. 연속 근무 규칙이 월초에 닿는 창은 최대 연속 근무일(4일) + 1일이고,
    /// 밤 근무 뒤 이틀 휴무와 밤 3일 연속 한도는 그 안에 든다. 미리 보는 날은 근무표에 담지 않는다.
    /// </summary>
    public const int LookaheadDays = 5;

    /// <summary>
    /// 다음 달 첫 며칠까지 이어 갈 수 있는 첫 근무표를 찾는 단계의 계산량(결정적 시간). 다 쓰면 그 조건 없이 다시 찾는다.
    /// </summary>
    public const double LookaheadBudget = 10.0;

    /// <summary>
    /// 연속 근무일을 늘린 근무표에서 4일을 넘는 연속 근무를 가장 적게 하는 근무표를 찾는 계산량(결정적 시간). 다 쓰면 그때까지 찾은 것을 쓴다.
    /// </summary>
    public const double RunRefineBudget = 10.0;

    /// <summary>합집합 모델에서 좁히지 못했을 때 완화 단계마다 부딪히는 조건을 찾는 계산량(결정적 시간).</summary>
    public const double StageConflictBudget = 5.0;

    /// <summary>
    /// 첫 근무표를 찾은 뒤 공정성을 다듬는 단계의 계산량(결정적 시간). 첫 근무표를 찾는 단계에는 한도가 없다.
    /// </summary>
    public static double FairnessBudget(FairnessEffort effort) => effort switch
    {
        FairnessEffort.Fast => 1.0,
        FairnessEffort.Thorough => 12.0,
        _ => 4.0,
    };

    /// <summary>
    /// 공정성 단계 뒤 하루짜리 밤 묶음을 줄이는 마지막 다듬기가 공정성 단계 계산량에서 쓰는 몫.
    /// 가장 낮은 우선순위의 선호라 공정성 단계보다 훨씬 적게 쓴다.
    /// </summary>
    public const double RefinementShare = 0.25;

    /// <summary>마지막 다듬기 계산량의 상한(결정적 시간). 꼼꼼하게 단계의 몫과 같고, 공정성 계산량을 크게 정해도 이보다 길게 다듬지 않는다.</summary>
    public const double MaxRefinementBudget = 3.0;

    /// <summary>마지막 다듬기의 계산량. 공정성 단계 계산량의 <see cref="RefinementShare"/>이고 <see cref="MaxRefinementBudget"/>를 넘지 않는다.</summary>
    public static double RefinementBudget(double fairnessBudget) =>
        Math.Min(fairnessBudget * RefinementShare, MaxRefinementBudget);

    /// <summary>공정성 단계 계산량을 직접 정할 때의 범위(결정적 시간).</summary>
    public const double MinFairnessBudget = 0.01;

    public const double MaxFairnessBudget = 600.0;

    public static int ResolveWorkerCount(int processorCount) =>
        Math.Clamp(processorCount, MinWorkers, MaxWorkers);

    /// <summary>근무표 만들기 설정의 범위를 확인한다. 문제가 없으면 빈 목록.</summary>
    public static List<string> Validate(GenerationOptions options, int processorCount)
    {
        var issues = new List<string>();
        if (!Enum.IsDefined(options.FairnessEffort))
        {
            issues.Add($"알 수 없는 공정성 단계입니다({(int)options.FairnessEffort}).");
        }

        if (options.Workers is int workers && (workers < 1 || workers > processorCount))
        {
            issues.Add($"CPU 작업 수는 1~{processorCount} 사이여야 합니다(지금 {workers}).");
        }

        if (options.FairnessBudget is double budget && !(budget >= MinFairnessBudget && budget <= MaxFairnessBudget))
        {
            issues.Add($"공정성 계산량은 {MinFairnessBudget}~{MaxFairnessBudget} 사이여야 합니다(지금 {budget}).");
        }

        if (!Enum.IsDefined(options.Relaxation.First))
        {
            issues.Add($"알 수 없는 완화입니다({(int)options.Relaxation.First}).");
        }

        if (options.Relaxation.OffDayLimit is < RelaxationOptions.MinOffDayLimit or > RelaxationOptions.MaxOffDayLimit)
        {
            issues.Add($"휴무 줄이기 한도는 {RelaxationOptions.MinOffDayLimit}~{RelaxationOptions.MaxOffDayLimit}일 사이여야 합니다(지금 {options.Relaxation.OffDayLimit}).");
        }

        return issues;
    }

    public static int ResolveWorkers(GenerationOptions options, int processorCount) =>
        options.Workers ?? ResolveWorkerCount(processorCount);

    public static int ResolveSeed(ScheduleRequest request) =>
        request.Options.FixedSeed ?? request.RandomSeed;

    public static double ResolveFairnessBudget(GenerationOptions options) =>
        options.FairnessBudget ?? FairnessBudget(options.FairnessEffort);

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

    /// <summary>첫 근무표를 찾는 단계: 목적함수 없이, 한도 없이 푼다(멈춤 버튼으로만 멈춘다).</summary>
    public static string BuildFeasibility(int randomSeed, int workers) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} num_workers:{workers}");

    /// <summary>다음 달 첫 며칠까지 이어 갈 수 있는 첫 근무표를 찾는 단계: 계산량을 다 쓰면 끝나고, 그러면 그 조건 없이 다시 찾는다.</summary>
    public static string BuildLookahead(int randomSeed, int workers, double deterministicBudget) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} max_deterministic_time:{deterministicBudget:0.0##} num_workers:{workers}");

    /// <summary>공정성 단계: 허용치 안에서 증명되거나 계산량을 다 쓰면 끝난다.</summary>
    public static string BuildFairness(int randomSeed, int workers, int absoluteGapLimit, double deterministicBudget) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} max_deterministic_time:{deterministicBudget:0.0##} num_workers:{workers} absolute_gap_limit:{absoluteGapLimit} relative_gap_limit:0");

    /// <summary>하루짜리 밤 묶음 줄이기: 공정성 단계와 같은 시드와 워커로, 더 줄일 수 없다고 증명되거나 계산량을 다 쓰면 끝난다.</summary>
    public static string BuildRefinement(int randomSeed, int workers, double deterministicBudget) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} max_deterministic_time:{deterministicBudget:R} num_workers:{workers} relative_gap_limit:0");

    /// <summary>부딪히는 조건 찾기: 가정 핵심은 워커 하나로 찾고, 계산량을 넘기면 끝난다.</summary>
    public static string BuildConflictSearch(int randomSeed, double deterministicBudget) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"random_seed:{randomSeed} max_deterministic_time:{deterministicBudget:0.0##} num_workers:1");
}
