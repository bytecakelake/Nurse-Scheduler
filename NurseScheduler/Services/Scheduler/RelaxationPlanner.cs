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

            // 둘 다 쓰는 단계는 M만 없애는 단계로 합계가 이미 메워지면 같은 일이라(휴무를 줄일 필요가 없다) 건너뛴다.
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
    /// 엔진이 풀어 볼 단계를 순서대로 돌려준다. 휴무 줄이기가 든 단계는 한도를 사람마다의 상한으로 보고, 가장 큰 줄임을 가장 작게(1일부터 한도까지),
    /// 그다음 줄어드는 사람 수를 가장 적게, 줄이는 날 수는 모자란 일수로 정해져 있으므로 따로 줄이지 않는 순서로 시도한다.
    /// 줄임 상한 c에서는 줄어드는 사람 수의 상한을 ceil(모자란 일수 / c)부터 min(직원 수, 모자란 일수 − (c − 1))까지 하나씩 늘린다
    /// (앞 상한이 모두 안 되었으므로 가장 큰 줄임이 정확히 c인 경우만 남고, 그 경우 줄어드는 사람은 모자란 일수 − (c − 1)명을 넘을 수 없다).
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

            for (int cut = 1; cut <= stage.OffDayDeviation; cut++)
            {
                int most = Math.Min(staffCount, plan.Shortfall - (cut - 1));
                for (int people = (plan.Shortfall + cut - 1) / cut; people <= most; people++)
                {
                    yield return stage with { OffDayDeviation = cut, MaxReducedPeople = people };
                }
            }
        }
    }

    /// <summary>
    /// 불가능 진단이 쓰는 가장 느슨한 모델: 허락한 완화를 모두 합친 것(<see cref="RelaxationStage.Union"/>). 먼저 쓸 완화 설정과 상관없이 같다.
    /// 어느 단계로도 근무표가 없다는 것은 이 모델에도 없다는 뜻이므로, 여기서 찾은 부딪히는 조건은 시도 순서와 상관없이 맞다.
    /// 휴무 합계가 모자라지 않거나 완화를 허락하지 않았거나 허락한 완화로도 메우지 못하면 완화 없음이다.
    /// </summary>
    public static RelaxationStage Loosest(ScheduleRequest request)
    {
        if (FeasibleStages(request).Count == 0)
        {
            return RelaxationStage.None;
        }

        int limit = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        return new RelaxationStage(RemoveMid: true, OffDayDeviation: limit, Union: true);
    }

    /// <summary>
    /// 합집합 모델(<see cref="RelaxationStage.Union"/>)의 1인당 휴무 범위: 가능한 모든 단계의 범위를 합친 것(가장 작은 최소, 가장 큰 최대).
    /// 합집합 모델은 근무표를 만들지 않고 진단에만 쓰므로 줄어드는 사람 수는 따로 세지 않는다.
    /// </summary>
    internal static OffDayPlan UnionPlan(ScheduleRequest request)
    {
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        var plans = FeasibleStages(request).Select(stage => RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage)).ToList();
        return new OffDayPlan(plans[0].Basis, plans.Min(plan => plan.Min), plans.Max(plan => plan.Max), plans.Min(plan => plan.Shortfall), true, 0);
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
    /// 불러온 근무표가 휴무 기준 완화로 설명되는지 본다. 휴무 합계가 모자라 기준을 지킬 수 없는 달(규칙 검사기와 같은 직원과 팀으로 센다)에서만 추정하고,
    /// 월요일과 금요일 모두에 M이 없으면 M 없애기, 휴무가 기준보다 적은 직원(한도 <see cref="RelaxationOptions.MaxOffDayLimit"/>일 이내)은 휴무 줄이기로 본다.
    /// 합계가 모자라지 않거나, 줄임이 한도를 넘거나, M이 월·금 일부에만 없으면 그만큼은 추정하지 않으므로 규칙 검사기가 위반으로 알린다.
    /// 추정한 완화는 저장된 정보에 기록하고 불러오기 안내에 알린다. 완화 없이 설명되면 <see cref="RosterRelaxation.None"/>이다.
    /// </summary>
    public static RosterRelaxation Infer(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> allStaff,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlyList<TeamEntity>? teamList)
    {
        var staff = StaffRoster.InRoster(allStaff, year, month, assignments.Keys);
        Dictionary<int, string> DaysOf(uint id) => assignments.TryGetValue(id, out var days) ? days : [];
        var teams = TeamRoster.ResolveSaved(teamList, allStaff, year, month, assignments.Keys);
        if (staff.Count == 0 || RosterMath.PlanOffDays(year, month, staff.Count, teams.Count, RelaxationStage.None).Shortfall == 0)
        {
            return RosterRelaxation.None;
        }

        int days = DateTime.DaysInMonth(year, month);
        var midDays = Enumerable.Range(1, days).Where(day => RosterMath.IsMidShiftDay(year, month, day)).ToList();
        bool midRemoved = midDays.Count > 0 && staff.All(s => midDays.All(day => DaysOf(s.Id).GetValueOrDefault(day, ShiftCodes.Off) != ShiftCodes.Mid));

        var reductions = new Dictionary<uint, int>();
        if (RosterMath.PlanOffDays(year, month, staff.Count, teams.Count, new RelaxationStage(midRemoved, 0)).Shortfall > 0)
        {
            int basis = RosterMath.OffDayBasis(year, month);
            foreach (var s in staff)
            {
                int cut = basis - DaysOf(s.Id).Values.Count(ShiftCodes.IsOff);
                if (cut > 0 && cut <= RelaxationOptions.MaxOffDayLimit)
                {
                    reductions[s.Id] = cut;
                }
            }
        }

        var inferred = new RosterRelaxation(midRemoved, reductions, RelaxationOptions.MaxOffDayLimit);
        return inferred.IsNone ? RosterRelaxation.None : inferred;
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
