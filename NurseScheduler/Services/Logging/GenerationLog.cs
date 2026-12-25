using System;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.Services.Logging;

/// <summary>근무표 한 번을 만든 결과의 요약. 직원과 팀은 수로만, 근무표 내용은 담지 않는다.</summary>
public static class GenerationLog
{
    public const string EventName = "generation.done";

    /// <summary>만들기 한 번에 사건 하나를 남긴다. 오류 객체가 있으면 그 오류는 따로 남긴다.</summary>
    public static void Write(this DiagnosticLog log, ScheduleRequest request, ScheduleResult result, TimeSpan duration)
    {
        try
        {
            WriteCore(log, request, result, duration);
        }
        catch (Exception)
        {
            // 로그 때문에 만들기 결과를 잃으면 안 된다.
        }
    }

    private static void WriteCore(DiagnosticLog log, ScheduleRequest request, ScheduleResult result, TimeSpan duration)
    {
        string outcome = Outcome(result);
        var working = request.WorkingStaff;
        var workingIds = working.Select(s => s.Id).ToHashSet();
        (string, object?)[] values =
        [
            ("outcome", outcome),
            ("year", request.Year),
            ("month", request.Month),
            ("staff", working.Count),
            ("teams", TeamRoster.Resolve(request.Teams, working).Count),
            ("wantedOff", request.WantedRequests.Count(w => w.Year == request.Year && w.Month == request.Month && workingIds.Contains(w.StaffMemberId))),
            ("extraNight", request.LeaderNightDelegates.Count(workingIds.Contains)),
            ("fairness", request.Options.FairnessEffort),
            ("workers", CpSatSolverSettings.ResolveWorkers(request.Options, Environment.ProcessorCount)),
            ("seed", CpSatSolverSettings.ResolveSeed(request)),
            ("durationMs", (long)duration.TotalMilliseconds),
            ("stop", result.StopReason),
            ("nextMonthNotGuaranteed", result.NextMonthNotGuaranteed),
            ("fairnessSkipped", result.IsFairnessSkipped),
            ("warnings", result.Warnings.Count),
        ];

        if (outcome == "error")
        {
            log.Error(EventName, values);
        }
        else
        {
            log.Info(EventName, values);
        }

        if (result.Error is { } error)
        {
            log.Error(error);
        }
    }

    /// <summary>
    /// 끝난 모양. <c>created</c> 근무표를 만듦, <c>stopped</c> 근무표를 찾기 전에 멈춤, <c>pre-check-failed</c> 사전 점검 실패,
    /// <c>infeasible</c> 모든 규칙을 지키는 근무표가 없음, <c>error</c> 설정이나 모델, 규칙 검사기의 오류.
    /// </summary>
    internal static string Outcome(ScheduleResult result) => result switch
    {
        { Error: not null } => "error",
        { IsFeasible: true } => "created",
        { StoppedByUser: true } => "stopped",
        { PreCheckFailed: true } => "pre-check-failed",
        _ => "infeasible",
    };
}
