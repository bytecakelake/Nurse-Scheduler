using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

public class CpSatSchedulerEngine
{
    /// <summary>생성이 불가능할 때 원인 조건을 찾는 추가 탐색의 시간 한도(초).</summary>
    private const int ConflictSearchSeconds = 10;

    /// <summary>공정한 근무표를 찾는 시간 한도(초).</summary>
    internal double MaxTimeInSeconds { get; init; } = CpSatSolverSettings.MaxTimeInSeconds;

    public ScheduleResult GenerateSchedule(ScheduleRequest request) =>
        GenerateSchedule(request, onProgress: null, CancellationToken.None);

    /// <summary>
    /// 근무표를 생성한다. 솔버가 더 나은 해를 찾을 때마다 <paramref name="onProgress"/>가
    /// 솔버 스레드에서 호출된다. <paramref name="cancellationToken"/>이 취소되면 탐색을 멈추고
    /// 그 시점의 최선해를 돌려준다(해가 아직 없으면 실패 결과).
    /// </summary>
    public ScheduleResult GenerateSchedule(
        ScheduleRequest request,
        Action<ScheduleProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var result = new ScheduleResult
        {
            Year = request.Year,
            Month = request.Month
        };

        // 1. 사전 점검: 풀기 전에 확실히 불가능한 조건을 사람이 읽을 수 있게 알려 준다.
        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(request);
        if (!isValid)
        {
            result.IsFeasible = false;
            result.ErrorMessage = "스케줄을 만들 수 있는 조건이 갖춰지지 않았습니다. 아래 내용을 확인해 주세요.";
            result.DiagnosticBottlenecks = issues;
            return result;
        }

        var built = RosterModel.Build(request, diagnosticMode: false);
        AddFairnessObjective(built, request);

        int daysInMonth = built.DaysInMonth;
        var solver = new CpSolver();
        var (minimumOffDays, maximumOffDays) = RosterMath.OffDaysRange(request.Year, request.Month, request.StaffMembers.Count);
        int fairnessSafeGap = CpSatSolverSettings.ComputeFairnessSafeGap(
            daysInMonth, request.StaffMembers.Count, RosterMath.TotalWorkingShifts(request.Year, request.Month),
            minimumOffDays, maximumOffDays);
        solver.StringParameters = CpSatSolverSettings.Build(
            request.RandomSeed,
            CpSatSolverSettings.ResolveWorkerCount(Environment.ProcessorCount),
            fairnessSafeGap,
            MaxTimeInSeconds);

        SolutionProgressCallback? callback = onProgress is null
            ? null
            : new SolutionProgressCallback(cb => onProgress(new ScheduleProgress
            {
                SolutionCount = cb.SolutionCount,
                ElapsedSeconds = cb.WallTime(),
                Objective = cb.ObjectiveValue(),
                BestBound = cb.BestObjectiveBound(),
                Assignments = built.ExtractAssignments(v => cb.BooleanValue(v))
            }));

        var status = Solve(solver, built.Model, callback, cancellationToken);

        if (status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible)
        {
            SetRoster(result, request, built.ExtractAssignments(v => solver.BooleanValue(v)));
            result.IsOptimal = status == CpSolverStatus.Optimal;
            result.StoppedByUser = cancellationToken.IsCancellationRequested && !result.IsOptimal;
        }
        else if (status == CpSolverStatus.Infeasible)
        {
            result.ErrorMessage = "모든 규칙을 지키는 근무표가 없습니다.";
            result.DiagnosticBottlenecks = FindConflicts(request, cancellationToken).Messages;
        }
        else if (status == CpSolverStatus.Unknown)
        {
            var (conflicts, assignments) = FindConflicts(request, cancellationToken);
            if (assignments is not null)
            {
                SetRoster(result, request, assignments);
                result.IsFairnessSkipped = true;
            }
            else if (cancellationToken.IsCancellationRequested)
            {
                result.StoppedByUser = true;
                result.ErrorMessage = "스케줄을 하나도 찾기 전에 생성을 멈췄습니다.";
            }
            else
            {
                result.ErrorMessage =
                    $"시간 한도({MaxTimeInSeconds:0}초) 안에 근무표를 찾지 못했습니다. 조건이 매우 빠듯하거나 서로 부딪힐 수 있습니다.";
                result.DiagnosticBottlenecks = conflicts;
            }
        }
        else
        {
            result.ErrorMessage = $"근무표 모델을 만들지 못했습니다(솔버 상태: {status}). 개발자에게 알려 주세요.";
        }

        return result;
    }

    /// <summary>
    /// 취소할 수 있게 푼다. 풀이가 시작되기 전의 StopSearch는 효과가 없으므로, 이미 취소됐으면 풀지 않는다.
    /// </summary>
    private static CpSolverStatus Solve(CpSolver solver, CpModel model, SolutionProgressCallback? callback, CancellationToken cancellationToken)
    {
        using var stop = cancellationToken.Register(() => solver.StopSearch());
        return cancellationToken.IsCancellationRequested ? CpSolverStatus.Unknown : solver.Solve(model, callback);
    }

    private static void SetRoster(ScheduleResult result, ScheduleRequest request, Dictionary<uint, Dictionary<int, string>> assignments)
    {
        result.IsFeasible = true;
        result.Assignments = assignments;

        // 모델과 별개로 규칙 검사기로 한 번 더 확인한다(모델 누락을 잡는 안전망).
        result.Warnings = RosterValidator.ValidateRoster(
            request.Year,
            request.Month,
            request.StaffMembers,
            assignments,
            request.WantedRequests,
            request.LeaderNightDelegates,
            request.Carryover);
    }

    /// <summary>
    /// 사용자가 바꿀 수 있는 조건(희망 휴무, 추가 밤 근무자, 연속 근무 등)을 하나씩 켜고 끌 수 있게 만든 모델을 풀어,
    /// 함께 지킬 수 없는 조건 묶음을 찾는다. 모든 조건을 켠 채로 풀기 때문에, 도중에 근무표를 찾으면 그 근무표를 돌려준다.
    /// </summary>
    internal static (List<string> Messages, Dictionary<uint, Dictionary<int, string>>? Assignments) FindConflicts(
        ScheduleRequest request, CancellationToken cancellationToken)
    {
        var built = RosterModel.Build(request, diagnosticMode: true);
        built.Model.AddAssumptions(built.Groups.Keys.ToList());

        var solver = new CpSolver
        {
            StringParameters = $"max_time_in_seconds:{ConflictSearchSeconds} num_workers:1 random_seed:{request.RandomSeed}"
        };
        var status = Solve(solver, built.Model, callback: null, cancellationToken);

        if (status is CpSolverStatus.Feasible or CpSolverStatus.Optimal)
        {
            return ([], built.ExtractAssignments(v => solver.BooleanValue(v)));
        }

        if (status != CpSolverStatus.Infeasible)
        {
            return (cancellationToken.IsCancellationRequested
                ? ["부딪히는 조건을 찾기 전에 멈췄습니다."]
                : ["부딪히는 조건을 시간 안에 찾지 못했습니다. 희망 휴무를 줄이거나 추가 밤 근무자를 늘린 뒤 다시 시도해 주세요."], null);
        }

        var core = solver.SufficientAssumptionsForInfeasibility().ToHashSet();
        var labels = built.Groups
            .Where(g => core.Contains(g.Key.GetIndex()))
            .Select(g => $"- {g.Value}")
            .Order(StringComparer.Ordinal)
            .ToList();

        return (labels.Count == 0
            ? ["근무 인원 규칙(매일 팀별 낮·저녁·밤 1명, 월·금 M 1명)만으로도 근무표를 만들 수 없습니다. 팀별 인원과 역할을 확인해 주세요."]
            : ["다음 조건을 모두 함께 지킬 수는 없습니다. 이 중 일부(희망 휴무 날짜, 추가 밤 근무자 선택 등)를 조정해 주세요.", .. labels], null);
    }

    /// <summary>
    /// 공정성 목적: 같은 비교 그룹 안에서 근무 형태별 횟수를 고르게, 그다음 총 근무일 수를 고르게.
    /// 비교 그룹:
    /// - 일반·신규는 팀 안에서 함께 비교한다(리더가 하지 않는 근무를 함께 나눠 맡는 구조).
    /// - 리더는 두 팀의 리더끼리 비교한다.
    /// - 밤 근무는 리더가 4회로 고정이므로 팀 안의 추가 밤 근무자끼리만 비교한다.
    /// - M 근무는 두 팀 전체의 일반·신규끼리, 리더끼리 비교한다.
    /// 편차는 그룹의 실제 평균 대비로 잰다: |n·횟수_i − 그룹 합계|. 2명 미만인 그룹은 비교할 것이 없어 뺀다.
    /// </summary>
    internal static List<(string Shift, List<StaffMemberEntity> Members)> FairnessGroups(ScheduleRequest request)
    {
        var staff = request.StaffMembers;
        var leaders = staff.Where(s => s.Role == NurseRole.Leader).ToList();
        var groups = new List<(string, List<StaffMemberEntity>)>();

        foreach (var team in staff.Where(s => s.Role != NurseRole.Leader).GroupBy(s => s.Team))
        {
            groups.Add((ShiftCodes.Day, team.ToList()));
            groups.Add((ShiftCodes.Evening, team.ToList()));
        }

        groups.Add((ShiftCodes.Day, leaders));

        foreach (var team in staff
                     .Where(s => s.Role != NurseRole.Leader && request.LeaderNightDelegates.Contains(s.Id))
                     .GroupBy(s => s.Team))
        {
            groups.Add((ShiftCodes.Night, team.ToList()));
        }

        groups.Add((ShiftCodes.Mid, staff.Where(s => s.Role != NurseRole.Leader).ToList()));
        groups.Add((ShiftCodes.Mid, leaders));

        return groups.Where(g => g.Item2.Count >= 2).ToList();
    }

    private static void AddFairnessObjective(RosterModel built, ScheduleRequest request)
    {
        var model = built.Model;
        int days = built.DaysInMonth;
        var staff = request.StaffMembers;
        var shiftPenalties = new List<IntVar>();

        foreach (var (shift, group) in FairnessGroups(request))
        {
            var counts = group.ToDictionary(
                s => s.Id,
                s => LinearExpr.Sum(Enumerable.Range(1, days).Select(d => built.X[(s.Id, d, shift)])));
            var total = LinearExpr.Sum(counts.Values);
            int n = group.Count;
            foreach (var s in group)
            {
                var deviation = model.NewIntVar(0, (long)days * n, $"{shift}_fair_{s.Id}");
                model.Add(deviation >= counts[s.Id] * n - total);
                model.Add(deviation >= total - counts[s.Id] * n);
                shiftPenalties.Add(deviation);
            }
        }

        int average = RosterMath.TotalWorkingShifts(request.Year, request.Month) / Math.Max(1, staff.Count);
        var workPenalties = new List<IntVar>();
        foreach (var s in staff)
        {
            var dev = model.NewIntVar(0, days, $"work_dev_{s.Id}");
            model.Add(dev >= built.WorkCount[s.Id] - average);
            model.Add(dev >= average - built.WorkCount[s.Id]);
            workPenalties.Add(dev);
        }

        model.Minimize(
            LinearExpr.Sum(shiftPenalties) * CpSatSolverSettings.FairnessWeight(days) +
            LinearExpr.Sum(workPenalties));
    }
}

/// <summary>
/// 근무 규칙을 CP-SAT 모델로 옮긴다. 진단 모드에서는 사용자가 바꿀 수 있는 조건마다 켜고 끄는 변수를 붙여,
/// 불가능할 때 어떤 조건들이 부딪히는지 솔버가 알려 줄 수 있게 한다.
/// </summary>
internal sealed class RosterModel
{
    public required CpModel Model { get; init; }
    public required int DaysInMonth { get; init; }
    public required Dictionary<(uint StaffId, int Day, string Shift), BoolVar> X { get; init; }
    public required Dictionary<uint, IntVar> WorkCount { get; init; }

    /// <summary>진단 모드의 조건 묶음(켜고 끄는 변수 → 사용자에게 보여 줄 설명).</summary>
    public Dictionary<BoolVar, string> Groups { get; } = [];

    public required IReadOnlyList<StaffMemberEntity> StaffList { get; init; }
    public required HashSet<(uint StaffId, int Day)> WantedDays { get; init; }

    public Dictionary<uint, Dictionary<int, string>> ExtractAssignments(Func<BoolVar, bool> isAssigned)
    {
        var assignments = new Dictionary<uint, Dictionary<int, string>>(StaffList.Count);
        foreach (var staff in StaffList)
        {
            var dayMap = new Dictionary<int, string>(DaysInMonth);
            for (int d = 1; d <= DaysInMonth; d++)
            {
                string assigned = ShiftCodes.Off;
                foreach (var shift in ShiftCodes.AllShifts)
                {
                    if (isAssigned(X[(staff.Id, d, shift)]))
                    {
                        assigned = shift;
                        break;
                    }
                }

                if (assigned == ShiftCodes.Off && WantedDays.Contains((staff.Id, d)))
                {
                    assigned = ShiftCodes.WantedOff;
                }

                dayMap[d] = assigned;
            }

            assignments[staff.Id] = dayMap;
        }

        return assignments;
    }

    public static RosterModel Build(ScheduleRequest request, bool diagnosticMode)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var model = new CpModel();
        var staffList = request.StaffMembers;
        var shifts = ShiftCodes.AllShifts; // D, E, N, M, OFF

        var x = new Dictionary<(uint, int, string), BoolVar>();
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= days; d++)
            {
                foreach (var shift in shifts)
                {
                    x[(staff.Id, d, shift)] = model.NewBoolVar($"x_{staff.Id}_{d}_{shift}");
                }
            }
        }

        var wantedDays = request.WantedRequests
            .Where(w => w.Year == request.Year && w.Month == request.Month && w.Day >= 1 && w.Day <= days)
            .Select(w => (w.StaffMemberId, w.Day))
            .ToHashSet();

        var built = new RosterModel
        {
            Model = model,
            DaysInMonth = days,
            X = x,
            WorkCount = [],
            StaffList = staffList,
            WantedDays = wantedDays,
        };

        var groupVars = new Dictionary<string, BoolVar>();

        // 진단 모드에서만 조건 묶음 변수를 만든다. 일반 모드에서는 null(항상 적용).
        BoolVar? Group(string key, string label)
        {
            if (!diagnosticMode)
            {
                return null;
            }

            if (!groupVars.TryGetValue(key, out var v))
            {
                v = model.NewBoolVar($"grp_{key}");
                groupVars[key] = v;
                built.Groups[v] = label;
            }

            return v;
        }

        void Add(BoundedLinearExpression expression, BoolVar? group)
        {
            var constraint = model.Add(expression);
            if (group is not null)
            {
                constraint.OnlyEnforceIf(group);
            }
        }

        LinearExpr Work(uint id, int d) =>
            x[(id, d, ShiftCodes.Day)] + x[(id, d, ShiftCodes.Evening)] + x[(id, d, ShiftCodes.Night)] + x[(id, d, ShiftCodes.Mid)];

        // 1. 하루에 근무 하나
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= days; d++)
            {
                model.Add(LinearExpr.Sum(shifts.Select(s => x[(staff.Id, d, s)])) == 1);
            }

            var workCount = model.NewIntVar(0, days, $"work_count_{staff.Id}");
            model.Add(workCount == LinearExpr.Sum(Enumerable.Range(1, days).Select(d => Work(staff.Id, d))));
            built.WorkCount[staff.Id] = workCount;
        }

        // 2. 매일 팀별 낮·저녁·밤 1명씩(바꿀 수 없는 기본 규칙)
        foreach (var team in new[] { NurseTeam.Team1, NurseTeam.Team2 })
        {
            var members = staffList.Where(s => s.Team == team).ToList();
            for (int d = 1; d <= days; d++)
            {
                foreach (var shift in new[] { ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night })
                {
                    model.Add(LinearExpr.Sum(members.Select(s => x[(s.Id, d, shift)])) == 1);
                }
            }
        }

        // 3. M 근무: 월·금 정확히 1명, 다른 날 0명
        for (int d = 1; d <= days; d++)
        {
            var mids = LinearExpr.Sum(staffList.Select(s => x[(s.Id, d, ShiftCodes.Mid)]));
            model.Add(mids == (RosterMath.IsMidShiftDay(request.Year, request.Month, d) ? 1 : 0));
        }

        // 4. 역할: 리더는 저녁 근무 없음, 밤 근무 정확히 4회(2일 연속 2번). 추가 밤 근무자가 아닌 일반·신규는 밤 근무 없음.
        foreach (var staff in staffList)
        {
            if (staff.Role == NurseRole.Leader)
            {
                for (int d = 1; d <= days; d++)
                {
                    model.Add(x[(staff.Id, d, ShiftCodes.Evening)] == 0);
                }

                var g = Group($"leader_nights_{staff.Id}", $"리더 '{staff.Name}'의 밤 근무 4회(2일 연속 2번)");
                Add(LinearExpr.Sum(Enumerable.Range(1, days).Select(d => x[(staff.Id, d, ShiftCodes.Night)])) == 4, g);

                var pairs = new List<BoolVar>();
                for (int d = 1; d < days; d++)
                {
                    var pair = model.NewBoolVar($"leader_pair_{staff.Id}_{d}");
                    pairs.Add(pair);
                    model.Add(pair <= x[(staff.Id, d, ShiftCodes.Night)]);
                    model.Add(pair <= x[(staff.Id, d + 1, ShiftCodes.Night)]);
                    model.Add(pair >= x[(staff.Id, d, ShiftCodes.Night)] + x[(staff.Id, d + 1, ShiftCodes.Night)] - 1);
                }

                Add(LinearExpr.Sum(pairs) == 2, g);
                for (int i = 0; i + 1 < pairs.Count; i++)
                {
                    Add(pairs[i] + pairs[i + 1] <= 1, g);
                }
            }
            else if (!request.LeaderNightDelegates.Contains(staff.Id))
            {
                var g = Group($"no_night_{staff.Id}", $"'{staff.Name}'의 밤 근무 제외(추가 밤 근무자로 선택하지 않음)");
                for (int d = 1; d <= days; d++)
                {
                    Add(x[(staff.Id, d, ShiftCodes.Night)] == 0, g);
                }
            }
        }

        // 5. 희망 휴무: 반드시 휴무, 전날 밤 근무 금지(전월 마지막 날 포함)
        foreach (var staffGroup in wantedDays.GroupBy(w => w.StaffMemberId))
        {
            var staff = staffList.FirstOrDefault(s => s.Id == staffGroup.Key);
            if (staff is null)
            {
                continue;
            }

            var daysText = string.Join(", ", staffGroup.Select(w => w.Day).Order());
            var g = Group($"wanted_{staff.Id}", $"'{staff.Name}'의 희망 휴무({daysText}일)");
            foreach (var (_, day) in staffGroup)
            {
                Add(x[(staff.Id, day, ShiftCodes.Off)] == 1, g);
                if (day > 1)
                {
                    Add(x[(staff.Id, day - 1, ShiftCodes.Night)] == 0, g);
                }
                else if (request.Carryover.TryGetValue(staff.Id, out var carry) &&
                         carry.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
                {
                    // 전월 마지막 날 밤 근무 뒤 1일 희망 휴무는 지킬 수 없다.
                    Add(x[(staff.Id, day, ShiftCodes.Off)] == 0, g);
                }
            }
        }

        // 6. 월 휴무(OFF+W)를 전 직원에게 고르게
        var (minOff, maxOff) = RosterMath.OffDaysRange(request.Year, request.Month, staffList.Count);
        foreach (var staff in staffList)
        {
            var g = Group($"off_range_{staff.Id}", $"'{staff.Name}'의 이번 달 휴무 {minOff}~{maxOff}일(전 직원 고르게)");
            var offCount = LinearExpr.Sum(Enumerable.Range(1, days).Select(d => x[(staff.Id, d, ShiftCodes.Off)]));
            Add(offCount >= minOff, g);
            Add(offCount <= maxOff, g);
        }

        foreach (var staff in staffList)
        {
            request.Carryover.TryGetValue(staff.Id, out var carry);

            // 7. 연속 근무: 직원별 최대값까지(전월에서 이어진 날 포함). 길이 max+1인 모든 구간에 휴무가 하루 이상.
            int maxRun = staff.MaxConsecutiveDays;
            var gRun = Group($"max_run_{staff.Id}", $"'{staff.Name}'의 연속 근무 최대 {maxRun}일(전월에서 이어진 날 포함)");
            for (int d = 1; d + maxRun <= days; d++)
            {
                Add(LinearExpr.Sum(Enumerable.Range(d, maxRun + 1).Select(day => Work(staff.Id, day))) <= maxRun, gRun);
            }

            if (carry is { ConsecutiveWorkDaysAtMonthEnd: > 0 })
            {
                int cPrev = carry.ConsecutiveWorkDaysAtMonthEnd;
                int allowed = Math.Max(0, maxRun - cPrev);
                int window = Math.Min(days, Math.Max(1, maxRun + 1 - cPrev));
                Add(LinearExpr.Sum(Enumerable.Range(1, window).Select(day => Work(staff.Id, day))) <= allowed, gRun);
            }

            // 8. 밤 근무 3일 연속까지(전월에서 이어진 밤 포함)
            var gNight3 = Group($"night3_{staff.Id}", $"'{staff.Name}'의 밤 근무 3일 연속까지");
            for (int d = 1; d + 3 <= days; d++)
            {
                Add(LinearExpr.Sum(Enumerable.Range(d, 4).Select(day => x[(staff.Id, day, ShiftCodes.Night)])) <= 3, gNight3);
            }

            int nPrev = carry?.ConsecutiveNightsAtMonthEnd ?? 0;
            if (nPrev > 0)
            {
                int allowedNights = Math.Max(0, 3 - nPrev);
                int window = Math.Min(days, allowedNights + 1);
                Add(LinearExpr.Sum(Enumerable.Range(1, window).Select(day => x[(staff.Id, day, ShiftCodes.Night)])) <= allowedNights, gNight3);
            }

            // 9. 밤 근무가 끝나면 이틀 연속 휴무(전월 말 밤 근무 포함)
            var gRest = Group($"night_rest_{staff.Id}", $"'{staff.Name}'의 밤 근무 뒤 이틀 휴무");
            for (int d = 1; d < days; d++)
            {
                var endNight = model.NewBoolVar($"end_night_{staff.Id}_{d}");
                model.Add(endNight >= x[(staff.Id, d, ShiftCodes.Night)] - x[(staff.Id, d + 1, ShiftCodes.Night)]);
                Add(x[(staff.Id, d + 1, ShiftCodes.Off)] >= endNight, gRest);
                if (d + 2 <= days)
                {
                    Add(x[(staff.Id, d + 2, ShiftCodes.Off)] >= endNight, gRest);
                }
            }

            if (nPrev > 0)
            {
                // 전월이 밤 근무로 끝났다: 1일에 밤 근무를 이어 가지 않으면 1일·2일 휴무.
                var day1Night = x[(staff.Id, 1, ShiftCodes.Night)];
                Add(x[(staff.Id, 1, ShiftCodes.Off)] >= 1 - day1Night, gRest);
                if (days >= 2)
                {
                    Add(x[(staff.Id, 2, ShiftCodes.Off)] >= 1 - day1Night, gRest);
                }
            }
            else if (carry is { OffDaysAfterLastNightAtMonthEnd: 1 })
            {
                // 전월 말 밤 근무 뒤 하루만 쉬었다: 1일 휴무.
                Add(x[(staff.Id, 1, ShiftCodes.Off)] == 1, gRest);
            }

            // 10. 저녁 다음 날 낮 근무 금지(전월 마지막 날 포함)
            var gEd = Group($"e_to_d_{staff.Id}", $"'{staff.Name}'의 저녁 다음 날 낮 근무 금지");
            for (int d = 1; d < days; d++)
            {
                Add(x[(staff.Id, d, ShiftCodes.Evening)] + x[(staff.Id, d + 1, ShiftCodes.Day)] <= 1, gEd);
            }

            if (carry is { Last4DaysShifts.Count: > 0 } && carry.Last4DaysShifts[^1] == ShiftCodes.Evening)
            {
                Add(x[(staff.Id, 1, ShiftCodes.Day)] == 0, gEd);
            }
        }

        // 11. 1팀 신규와 2팀 신규는 같은 날 같은 근무 금지
        var t1Newbies = staffList.Where(s => s.Team == NurseTeam.Team1 && s.Role == NurseRole.Newbie).ToList();
        var t2Newbies = staffList.Where(s => s.Team == NurseTeam.Team2 && s.Role == NurseRole.Newbie).ToList();
        if (t1Newbies.Count > 0 && t2Newbies.Count > 0)
        {
            var g = Group("newbie_pairing", "1팀 신규와 2팀 신규가 같은 날 같은 근무를 하지 않기");
            for (int d = 1; d <= days; d++)
            {
                foreach (var shift in ShiftCodes.WorkingShifts)
                {
                    Add(LinearExpr.Sum(t1Newbies.Select(s => x[(s.Id, d, shift)])) +
                        LinearExpr.Sum(t2Newbies.Select(s => x[(s.Id, d, shift)])) <= 1, g);
                }
            }
        }

        return built;
    }
}

/// <summary>
/// 해를 찾을 때마다 위임을 호출하는 CP-SAT 콜백. 솔버 스레드에서 직렬로 호출된다.
/// </summary>
internal sealed class SolutionProgressCallback(Action<SolutionProgressCallback> onSolution) : CpSolverSolutionCallback
{
    public int SolutionCount { get; private set; }

    public override void OnSolutionCallback()
    {
        SolutionCount++;
        onSolution(this);
    }
}
