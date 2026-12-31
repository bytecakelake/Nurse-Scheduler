using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>
/// 휴무 기준 완화를 쓴 근무표를 알리는 문장. 저장 안내와 옆 창 `이 달의 상태`가 같은 말을 쓴다.
/// 이름은 따옴표로 묶어 이름의 받침에 따라 달라지는 조사를 쓰지 않는다.
/// </summary>
public static class RelaxationTexts
{
    /// <summary>생성하기 대화상자의 완화 선택 줄 이름. 사전 점검 권고가 켜라고 알릴 때 같은 이름을 쓴다.</summary>
    public const string RowName = "'휴무 기준과 연속 근무 한도 완화'";

    /// <summary>쓴 완화의 내용: 휴무가 줄어든 직원과 일수, M을 없앴는지, 5일 이상 연속 근무하는 직원과 가장 긴 연속 근무일. 완화가 없으면 빈 글이다.</summary>
    public static string Summary(int month, RosterRelaxation relaxation, Func<uint, string> nameOf) =>
        string.Join(", ", OffDayParts(month, relaxation, nameOf).Concat(RunParts(relaxation, nameOf)));

    /// <summary>쓴 휴무 기준 완화의 내용(휴무가 줄어든 직원, M을 없앴는지)만. 없으면 빈 글이다.</summary>
    public static string OffDaySummary(int month, RosterRelaxation relaxation, Func<uint, string> nameOf) =>
        string.Join(", ", OffDayParts(month, relaxation, nameOf));

    /// <summary>쓴 연속 근무일 늘리기의 내용(5일 이상 연속 근무하는 직원과 가장 긴 연속 근무일)만. 없으면 빈 글이다.</summary>
    public static string RunSummary(RosterRelaxation relaxation, Func<uint, string> nameOf) =>
        string.Join(", ", RunParts(relaxation, nameOf));

    private static List<string> OffDayParts(int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        var parts = new List<string>();
        foreach (var (id, days) in relaxation.OffDayReductions.OrderBy(pair => pair.Key))
        {
            parts.Add($"'{nameOf(id)}' 휴무 {days}일 줄임");
        }

        if (relaxation.MidRemoved)
        {
            parts.Add($"{month}월 M 근무 없앰");
        }

        return parts;
    }

    private static List<string> RunParts(RosterRelaxation relaxation, Func<uint, string> nameOf) =>
        [.. relaxation.RunLengths.OrderBy(pair => pair.Key).Select(pair => $"'{nameOf(pair.Key)}' {pair.Value}일 연속 근무")];

    /// <summary>저장 안내에 덧붙이는 말(앞에 쉼표나 마침표는 붙이지 않는다). 완화가 없으면 빈 글이다.</summary>
    public static string SaveNote(int year, int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        var sentences = new List<string>();
        if (relaxation.HasOffDayRelaxation)
        {
            int weekends = RosterMath.WeekendDays(year, month);
            sentences.Add($"휴무 기준(토·일 {weekends}일 + 1일 = {weekends + 1}일)을 완화했습니다: {string.Join(", ", OffDayParts(month, relaxation, nameOf))}");
        }

        if (relaxation.RunLengths.Count > 0)
        {
            sentences.Add($"연속 근무 한도({RelaxationOptions.StandardConsecutiveDays}일)를 늘렸습니다: {string.Join(", ", RunParts(relaxation, nameOf))}");
        }

        return string.Join(". ", sentences);
    }

    /// <summary>
    /// 생성하기 대화상자가 시작 전에 알리는 말: 이번 달은 휴무가 모자라 완화를 쓰게 된다는 것과 시도할 순서.
    /// 완화를 허락하지 않았거나, 휴무가 모자라지 않거나, 허락한 완화로도 메우지 못하면(사전 점검이 따로 막는다) 빈 글이다.
    /// </summary>
    public static string Preview(ScheduleRequest request)
    {
        var stages = RelaxationPlanner.FeasibleStages(request);
        var plan = RosterMath.PlanOffDays(request.Year, request.Month, request.WorkingStaff.Count, request.MonthTeams.Count, RelaxationStage.None);
        if (plan.Shortfall == 0 || stages.Count == 0)
        {
            return string.Empty;
        }

        int people = request.WorkingStaff.Count;
        int limit = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        int mids = RosterMath.MidShiftDays(request.Year, request.Month);
        string Name(RelaxationStage stage)
        {
            var parts = new List<string>();
            if (stage.OffDayDeviation > 0)
            {
                parts.Add($"휴무 줄이기(한 사람당 최대 {limit}일)");
            }

            if (stage.RemoveMid)
            {
                parts.Add($"M 없애기(월·금 M {mids}회)");
            }

            if (stage.RelaxRun)
            {
                parts.Add("연속 근무 한도 늘리기");
            }

            return string.Join("와 ", parts);
        }

        string runNote = stages.Any(stage => stage.RelaxRun) ? " 연속 근무 한도 늘리기가 든 것은 그것이 없는 앞의 시도가 모두 불가능으로 증명된 뒤에만 씁니다." : string.Empty;
        return $"{request.Month}월은 휴무가 {plan.Shortfall}일 모자라(휴무 기준 {plan.Basis}일 × {people}명) 휴무 기준을 완화해 만듭니다. " +
               $"완화 없이는 만들 수 없어 다음 순서로 시도합니다. 앞의 것으로 다음 달 1~{CpSatSolverSettings.LookaheadDays}일까지 이어 갈 수 있으면 뒤의 것은 쓰지 않고, " +
               $"다음 달을 이어 가는 것이 덜 많은 완화보다 앞서므로 앞의 것이 이어 가지 못하면 뒤의 것을 쓸 수 있습니다.{runNote} {string.Join(" → ", stages.Select(Name))}";
    }

    /// <summary>
    /// 생성하기 대화상자가 시작 전에 알리는 말: 연속 근무일 늘리기를 허락했다는 것. 규칙을 모두 지키는 근무표가 없다고 증명될 때만 쓴다.
    /// 완화를 허락하지 않았으면 빈 글이다.
    /// </summary>
    public static string RunPreview(ScheduleRequest request) =>
        request.Options.Relaxation.Allowed
            ? $"규칙을 모두 지키는 근무표가 없다고 증명되면 연속 근무 한도({RelaxationOptions.StandardConsecutiveDays}일)를 {RelaxationOptions.RelaxedConsecutiveDays}일까지 늘려 다시 시도합니다. " +
              $"한도를 {RelaxationOptions.StandardConsecutiveDays}일보다 짧게 정한 직원은 늘리지 않고, {RelaxationOptions.StandardConsecutiveDays + 1}일 이상 연속 근무는 가장 적게 합니다."
            : string.Empty;

    /// <summary>
    /// 만들 수 없을 때 부딪히는 조건에 연속 근무 4일 한도가 있고 완화를 허락하지 않았으면, 완화를 켜라는 안내. 아니면 빈 글이다.
    /// <paramref name="command"/>는 명령줄이면 true(<c>--relax</c>를 알린다).
    /// </summary>
    public static string RunLimitHint(IEnumerable<string> causes, bool relaxAllowed, bool command) =>
        !relaxAllowed && causes.Any(cause => cause.Contains($"연속 근무 최대 {RelaxationOptions.StandardConsecutiveDays}일"))
            ? $"연속 근무 한도({RelaxationOptions.StandardConsecutiveDays}일) 때문에 부딪힙니다. " +
              (command ? "--relax를 붙이거나 설정에서 휴무 기준 완화를 자동으로 하면" : "생성하기 대화상자에서 완화를 켜거나 설정에서 휴무 기준 완화를 자동으로 하면") +
              $" 규칙을 지키는 근무표가 없을 때 한도를 {RelaxationOptions.RelaxedConsecutiveDays}일까지 늘려 다시 시도합니다."
            : string.Empty;

    /// <summary>불러온 근무표가 완화한 것으로 설명되어 그렇게 기록했다는 불러오기 안내. 완화가 없으면 빈 글이다.</summary>
    public static string ImportNote(int year, int month, RosterRelaxation relaxation, Func<uint, string> nameOf)
    {
        var sentences = new List<string>();
        if (relaxation.HasOffDayRelaxation)
        {
            int weekends = RosterMath.WeekendDays(year, month);
            sentences.Add($"휴무가 모자란 달이라 휴무 기준(토·일 {weekends}일 + 1일 = {weekends + 1}일)을 완화한 근무표로 보고 기록했습니다: {string.Join(", ", OffDayParts(month, relaxation, nameOf))}");
        }

        if (relaxation.RunLengths.Count > 0)
        {
            sentences.Add($"연속 근무 한도({RelaxationOptions.StandardConsecutiveDays}일)를 늘린 근무표로 보고 기록했습니다: {string.Join(", ", RunParts(relaxation, nameOf))}");
        }

        return string.Join(". ", sentences);
    }
}
