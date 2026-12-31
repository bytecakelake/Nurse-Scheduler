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
    /// 휴무 합계만으로 가능한 단계를 시도 순서대로 돌려준다. 휴무 합계가 기준 이상이면 완화 없음이고, 허락했으면 연속 근무일 늘리기 하나가 뒤따른다.
    /// 모자라면 허락한 경우에 한해 휴무 기준 완화를 우선순위(먼저 쓸 완화, 나머지는 기본 순서)대로 하나씩, 둘 다 묶은 단계 중 합계를 메우는 것만 담고,
    /// 그 뒤에 같은 단계마다 연속 근무일 늘리기를 더한 단계를 같은 순서로 이어 붙인다(연속 근무일 늘리기는 항상 마지막이다).
    /// 휴무 줄이기는 한도 안에서 필요한 만큼만 쓰므로, 휴무 줄이기를 뺀 단계가 이미 합계를 메우면 그 단계를 담지 않는다(같은 일이다).
    /// </summary>
    public static List<RelaxationStage> FeasibleStages(ScheduleRequest request)
    {
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        var options = request.Options.Relaxation;

        if (RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, RelaxationStage.None) is { Shortfall: 0 })
        {
            return options.Allowed ? [RelaxationStage.None, new RelaxationStage(false, 0, RelaxRun: true)] : [RelaxationStage.None];
        }

        var stages = new List<RelaxationStage>();
        if (!options.Allowed)
        {
            return stages;
        }

        int limit = Math.Clamp(options.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        foreach (var kinds in Combinations(RelaxationOrder.From(options.First)))
        {
            var stage = new RelaxationStage(
                RemoveMid: kinds.Contains(RelaxationKind.MidRemoval),
                OffDayDeviation: kinds.Contains(RelaxationKind.OffDayDeviation) ? limit : 0);
            if (!RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage).IsAchievable)
            {
                continue;
            }

            if (stage is { RemoveMid: true, OffDayDeviation: > 0 } &&
                RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage with { OffDayDeviation = 0 }).Shortfall == 0)
            {
                continue;
            }

            stages.Add(stage);
        }

        // 연속 근무일 늘리기를 더한 단계는 휴무 기준 완화만 쓰는 모든 단계 뒤에 온다.
        stages.AddRange(stages.Select(stage => stage with { RelaxRun = true }).ToList());
        return stages;
    }

    // 우선순위 목록의 부분 집합을 개수가 적은 것부터, 같은 개수 안에서는 우선순위 순서로 돌려준다.
    private static IEnumerable<List<RelaxationKind>> Combinations(IReadOnlyList<RelaxationKind> order)
    {
        for (int size = 1; size <= order.Count; size++)
        {
            foreach (var combination in Choose(order, size, 0))
            {
                yield return combination;
            }
        }
    }

    private static IEnumerable<List<RelaxationKind>> Choose(IReadOnlyList<RelaxationKind> order, int size, int from)
    {
        if (size == 0)
        {
            yield return [];
            yield break;
        }

        for (int i = from; i <= order.Count - size; i++)
        {
            foreach (var rest in Choose(order, size - 1, i + 1))
            {
                yield return [order[i], .. rest];
            }
        }
    }

    /// <summary>
    /// 시도를 연속 근무일 늘리기를 쓰는지에 따라 같은 것끼리 이어진 묶음으로 나눈다. 엔진은 묶음 하나의 모든 시도가 불가능으로 증명되어야 다음 묶음으로 가므로,
    /// 연속 근무일 늘리기가 든 시도는 그보다 앞선 모든 시도가 불가능으로 증명된 뒤에만 풀린다.
    /// </summary>
    public static List<List<RelaxationStage>> Segments(IEnumerable<RelaxationStage> attempts)
    {
        var segments = new List<List<RelaxationStage>>();
        foreach (var attempt in attempts)
        {
            if (segments.Count == 0 || segments[^1][0].RelaxRun != attempt.RelaxRun)
            {
                segments.Add([]);
            }

            segments[^1].Add(attempt);
        }

        return segments;
    }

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
    /// 휴무 줄이기나 M 없애기가 가능한 달(휴무 합계가 모자란 달)이면 합집합 모델이고, 아니면 완화 없음에 허락했으면 연속 근무일 늘리기만 더한 것이다.
    /// 휴무 합계가 모자란데 완화를 허락하지 않았거나 허락한 완화로도 메우지 못하면 완화 없음이다.
    /// </summary>
    public static RelaxationStage Loosest(ScheduleRequest request)
    {
        var stages = FeasibleStages(request);
        if (stages.Count == 0)
        {
            return RelaxationStage.None;
        }

        bool run = stages.Any(stage => stage.RelaxRun);
        if (!stages.Any(stage => stage.RemoveMid || stage.OffDayDeviation > 0))
        {
            return new RelaxationStage(false, 0, RelaxRun: run);
        }

        int limit = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        return new RelaxationStage(RemoveMid: true, OffDayDeviation: limit, Union: true, RelaxRun: run);
    }

    /// <summary>
    /// 불가능 진단이 합집합 모델에서 좁히지 못했을 때 완화 단계마다 따로 찾는 모델들: 휴무 줄이기, M 없애기, 둘 다의 고정된 순서(먼저 쓸 완화 설정과 상관없다)로,
    /// 허락했으면 연속 근무일 늘리기를 더한다. 이름은 사용자에게 어느 완화를 쓴 경우인지 밝히는 말이다. 완화가 필요 없는 달은 완화 없음(허락했으면 연속 근무일 늘리기) 하나다.
    /// </summary>
    internal static List<(string Name, RelaxationStage Stage)> DiagnosisStages(ScheduleRequest request)
    {
        var feasible = FeasibleStages(request);
        bool run = feasible.Any(stage => stage.RelaxRun);
        string suffix = run ? "와 연속 근무일 늘리기" : string.Empty;
        if (!feasible.Any(stage => stage.RemoveMid || stage.OffDayDeviation > 0))
        {
            return [(run ? "연속 근무일 늘리기" : "완화 없이", new RelaxationStage(false, 0, RelaxRun: run))];
        }

        int limit = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        int staffCount = request.WorkingStaff.Count;
        int teamCount = request.MonthTeams.Count;
        var candidates = new List<(string, RelaxationStage)>
        {
            ($"휴무 줄이기{suffix}", new RelaxationStage(false, limit, RelaxRun: run)),
            ($"M 없애기{suffix}", new RelaxationStage(true, 0, RelaxRun: run)),
            ($"휴무 줄이기와 M 없애기{suffix}", new RelaxationStage(true, limit, RelaxRun: run)),
        };
        return [.. candidates.Where(c => RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, c.Item2).IsAchievable)];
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
    /// 불러온 근무표가 완화로 설명되는지 본다.
    /// 휴무 기준 완화는 휴무 합계가 모자라 기준을 지킬 수 없는 달(규칙 검사기와 같은 직원과 팀으로 센다)에서만 추정하고,
    /// 월요일과 금요일 모두에 M이 없으면 M 없애기, 휴무가 기준보다 적은 직원(한도 <see cref="RelaxationOptions.MaxOffDayLimit"/>일 이내)은 휴무 줄이기로 본다.
    /// 합계가 모자라지 않거나, 줄임이 한도를 넘거나, M이 월·금 일부에만 없으면 그만큼은 추정하지 않으므로 규칙 검사기가 위반으로 알린다.
    /// 연속 근무일 늘리기는 달과 상관없이 추정한다: 한도가 4일인 직원의 가장 긴 연속 근무(전월에서 이어진 일수 포함)가 5일 이상 30일 이하이면 그 일수로 본다.
    /// 30일을 넘거나 직원 자신의 한도가 4일보다 짧으면 추정하지 않는다.
    /// 추정한 완화는 저장된 정보에 기록하고 불러오기 안내에 알린다. 완화 없이 설명되면 <see cref="RosterRelaxation.None"/>이다.
    /// </summary>
    public static RosterRelaxation Infer(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> allStaff,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlyList<TeamEntity>? teamList,
        IReadOnlyDictionary<uint, PreviousMonthCarryover>? carryover = null)
    {
        var staff = StaffRoster.InRoster(allStaff, year, month, assignments.Keys);
        Dictionary<int, string> DaysOf(uint id) => assignments.TryGetValue(id, out var days) ? days : [];
        if (staff.Count == 0)
        {
            return RosterRelaxation.None;
        }

        var teams = TeamRoster.ResolveSaved(teamList, allStaff, year, month, assignments.Keys);
        int days = DateTime.DaysInMonth(year, month);

        bool midRemoved = false;
        var reductions = new Dictionary<uint, int>();
        if (RosterMath.PlanOffDays(year, month, staff.Count, teams.Count, RelaxationStage.None).Shortfall > 0)
        {
            var midDays = Enumerable.Range(1, days).Where(day => RosterMath.IsMidShiftDay(year, month, day)).ToList();
            midRemoved = midDays.Count > 0 && staff.All(s => midDays.All(day => DaysOf(s.Id).GetValueOrDefault(day, ShiftCodes.Off) != ShiftCodes.Mid));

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
        }

        var runs = new Dictionary<uint, int>();
        foreach (var s in staff.Where(s => s.MaxConsecutiveDays == RelaxationOptions.StandardConsecutiveDays))
        {
            int carried = carryover is not null && carryover.TryGetValue(s.Id, out var carry) ? carry.ConsecutiveWorkDaysAtMonthEnd : 0;
            int longest = RosterMath.LongestWorkRun(DaysOf(s.Id), days, carried);
            if (longest > RelaxationOptions.StandardConsecutiveDays && longest <= RelaxationOptions.RelaxedConsecutiveDays)
            {
                runs[s.Id] = longest;
            }
        }

        var inferred = new RosterRelaxation(midRemoved, reductions, RelaxationOptions.MaxOffDayLimit, runs);
        return inferred.IsNone ? RosterRelaxation.None : inferred;
    }

    /// <summary>
    /// 최종 근무표에서 쓴 완화를 읽는다. 모델이 아니라 근무표 자체에서 세므로 검사기와 같은 기준이다:
    /// 휴무(OFF, W)가 휴무 기준보다 적은 직원과 줄어든 일수, 단계가 M을 없앴는지,
    /// 단계가 연속 근무일을 늘렸으면 한도가 4일인 직원의 가장 긴 연속 근무(전월에서 이어진 일수 포함)가 5일 이상인 직원과 그 일수.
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

        var runs = new Dictionary<uint, int>();
        if (stage.RelaxRun)
        {
            int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);
            foreach (var s in request.WorkingStaff.Where(s => s.MaxConsecutiveDays == RelaxationOptions.StandardConsecutiveDays && assignments.ContainsKey(s.Id)))
            {
                int carried = request.Carryover.TryGetValue(s.Id, out var carry) ? carry.ConsecutiveWorkDaysAtMonthEnd : 0;
                int longest = RosterMath.LongestWorkRun(assignments[s.Id], daysInMonth, carried);
                if (longest > RelaxationOptions.StandardConsecutiveDays)
                {
                    runs[s.Id] = longest;
                }
            }
        }

        var used = new RosterRelaxation(stage.RemoveMid, reductions, Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit), runs);
        return used.IsNone ? null : used;
    }
}
