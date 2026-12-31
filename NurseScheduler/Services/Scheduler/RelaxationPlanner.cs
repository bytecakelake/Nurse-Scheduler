using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 휴무 기준(토요일과 일요일 수 + 1일)을 지킬 수 없는 달에 어떤 완화를 어떤 순서로 시도할지 정한다. 엔진, 사전 점검, 불가능 진단이 같은 답을 쓴다.
/// 완화는 휴무 합계가 모자란 달에만 쓰고, 허락하지 않았으면 완화 없는 단계만 남는다(그 단계가 불가능하면 목록이 비어 사전 점검이 알린다).
/// </summary>
public static class RelaxationPlanner
{
    /// <summary>
    /// 휴무 합계만으로 가능한 단계를 시도 순서대로 돌려준다. 완화 없음(휴무 합계가 기준 이상)이면 그것 하나이고,
    /// 모자라면 허락한 경우에 한해 먼저 쓸 완화 하나, 다른 완화 하나, 둘 다 순서로 가능한 것만 담는다.
    /// 앞 단계가 이미 합계를 메우면 뒤의 단계(둘 다)는 앞 단계와 같으므로 담지 않는다.
    /// </summary>
    public static List<RelaxationStage> FeasibleStages(ScheduleRequest request)
    {
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        var options = request.Options.Relaxation;

        if (RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, RelaxationStage.None) is { Shortfall: 0 })
        {
            return [RelaxationStage.None];
        }

        var stages = new List<RelaxationStage>();
        if (!options.Allowed)
        {
            return stages;
        }

        int limit = Math.Clamp(options.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        var order = RelaxationOrder.From(options.First);
        var candidates = new List<RelaxationStage>();
        foreach (var kind in order)
        {
            candidates.Add(StageOf(kind, limit));
        }

        candidates.Add(new RelaxationStage(RemoveMid: true, OffDayDeviation: limit));

        foreach (var stage in candidates)
        {
            var plan = RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage);
            if (!plan.IsAchievable)
            {
                continue;
            }

            // M만 없애도 합계가 메워지면 휴무를 줄이는 단계는 같은 달에 필요 없는 완화이므로 M 없애기를 쓴 단계만 그대로 둔다.
            // 둘 다 쓰는 단계는 M만 없애는 단계로 이미 메워졌으면 같은 일이라 건너뛴다.
            if (stage is { RemoveMid: true, OffDayDeviation: > 0 } && stages.Any(s => s is { RemoveMid: true, OffDayDeviation: 0 }))
            {
                continue;
            }

            stages.Add(stage);
        }

        return stages;
    }

    private static RelaxationStage StageOf(RelaxationKind kind, int limit) => kind switch
    {
        RelaxationKind.OffDayDeviation => new RelaxationStage(RemoveMid: false, OffDayDeviation: limit),
        RelaxationKind.MidRemoval => new RelaxationStage(RemoveMid: true, OffDayDeviation: 0),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "알 수 없는 완화입니다."),
    };

    /// <summary>
    /// 엔진이 풀어 볼 단계를 순서대로 돌려준다. 휴무 줄이기가 든 단계는 줄어드는 사람 수의 상한을 가장 작은 수부터 직원 수까지 하나씩 늘려 가며 시도한다
    /// (줄어드는 사람 수를 가장 적게 하기 위해서다). 앞의 상한에서 규칙을 지키는 근무표가 있으면 더 큰 상한은 풀지 않는다.
    /// </summary>
    public static IEnumerable<RelaxationStage> Attempts(ScheduleRequest request)
    {
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        foreach (var stage in FeasibleStages(request))
        {
            var plan = RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage);
            if (plan.Shortfall == 0)
            {
                yield return stage;
                continue;
            }

            for (int people = Math.Max(1, plan.MinReducedPeople); people <= Math.Max(1, staffCount); people++)
            {
                yield return stage with { MaxReducedPeople = people };
            }
        }
    }

    /// <summary>
    /// 가장 느슨한 단계(허락한 완화를 모두 쓴 것). 불가능 진단이 사용자가 바꿀 수 있는 조건을 찾을 때, 사전 점검이 필요조건을 셀 때 쓴다.
    /// 휴무 합계가 모자라지 않거나 완화를 허락하지 않았으면 완화 없음이다.
    /// </summary>
    public static RelaxationStage Loosest(ScheduleRequest request)
    {
        var stages = FeasibleStages(request);
        return stages.Count == 0 ? RelaxationStage.None : stages[^1];
    }

    /// <summary>
    /// 사전 점검이 휴무 범위를 쓰는 점검에 넘길 1인당 휴무 일수의 범위. 가능한 모든 단계의 범위를 합쳐 필요조건만 센다.
    /// 가능한 단계가 없으면(휴무 기준을 지킬 수 없다고 따로 알린다) 완화를 모르는 2.0.0의 범위를 써서 같은 원인을 다시 알리지 않는다.
    /// </summary>
    public static (int Min, int Max) OffDayBounds(ScheduleRequest request)
    {
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        var stages = FeasibleStages(request);
        if (stages.Count == 0)
        {
            return RosterMath.OffDaysRange(request.Year, request.Month, staffCount, teamCount);
        }

        var plans = stages.Select(stage => RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage)).ToList();
        return (plans.Min(plan => plan.Min), plans.Max(plan => plan.Max));
    }

    /// <summary>
    /// 최종 근무표에서 쓴 완화를 읽는다. 모델이 아니라 근무표 자체에서 세므로 검사기와 같은 기준이다:
    /// 휴무(OFF, W)가 휴무 기준보다 적은 직원과 줄어든 일수, 단계가 M을 없앴는지.
    /// </summary>
    public static RosterRelaxation? Used(
        ScheduleRequest request,
        RelaxationStage stage,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int basis = RosterMath.OffDayBasis(request.Year, request.Month);
        var reductions = new Dictionary<uint, int>();
        foreach (var (id, days) in assignments)
        {
            int off = days.Values.Count(ShiftCodes.IsOff);
            if (off < basis)
            {
                reductions[id] = basis - off;
            }
        }

        var used = new RosterRelaxation(stage.RemoveMid, reductions, Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit));
        return used.IsNone ? null : used;
    }
}
