using System.Collections.Concurrent;
using System.Text.Json;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>명령 시험이 쓰는 직원과 솔버. 같은 입력은 진짜 CP-SAT로 한 번만 풀어 시험을 빠르게 한다(앱 시험의 <c>TestRosters</c>와 같은 방식).</summary>
internal static class CliTestRosters
{
    private static readonly ConcurrentDictionary<string, Lazy<ScheduleResult>> Solved = new();

    /// <summary>테스트용 직원 10명(번호 1~10, 팀마다 리더 1·일반 3·신규 1)을 등록한다. 앱의 새 데이터베이스에는 직원이 없다.</summary>
    public static void AddStaffTo(DatabaseService db)
    {
        (string Name, NurseRole Role, int TeamId)[] people =
        [
            ("김수간 (L1)", NurseRole.Leader, 1),
            ("이간호 (G1)", NurseRole.General, 1),
            ("박간호 (G2)", NurseRole.General, 1),
            ("최간호 (G3)", NurseRole.General, 1),
            ("정신규 (N1)", NurseRole.Newbie, 1),
            ("한수간 (L2)", NurseRole.Leader, 2),
            ("윤간호 (G4)", NurseRole.General, 2),
            ("장간호 (G5)", NurseRole.General, 2),
            ("임간호 (G6)", NurseRole.General, 2),
            ("강신규 (N2)", NurseRole.Newbie, 2),
        ];
        foreach (var (name, role, teamId) in people)
        {
            Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = name, Role = role, TeamId = teamId, MaxConsecutiveDays = 4 }));
        }
    }

    /// <summary>
    /// 작업 하나와 정해진 계산량으로 풀어 PC 속도와 상관없이 같은 근무표가 나온다. 입력(달, 직원, 희망 휴무, 이월, 추가 밤 근무자)이 같으면
    /// 한 번만 풀고 복사본을 돌려준다.
    /// </summary>
    public static ScheduleResult Generate(ScheduleRequest request, Action<ScheduleProgress> onProgress, CancellationToken cancellationToken)
    {
        string key = JsonSerializer.Serialize(new
        {
            request.Year,
            request.Month,
            request.StaffMembers,
            request.Teams,
            request.WantedRequests,
            request.LeaderNightDelegates,
            request.Carryover,
            request.Options.Relaxation,
        });
        var solved = Solved.GetOrAdd(key, _ => new Lazy<ScheduleResult>(() => new CpSatSchedulerEngine().GenerateSchedule(
            new ScheduleRequest
            {
                Year = request.Year,
                Month = request.Month,
                StaffMembers = request.StaffMembers,
                Teams = request.Teams,
                WantedRequests = request.WantedRequests,
                LeaderNightDelegates = request.LeaderNightDelegates,
                Carryover = request.Carryover,
                RandomSeed = 42,
                Options = new GenerationOptions { Workers = 1, FairnessBudget = 1, Relaxation = request.Options.Relaxation },
            })));
        var result = solved.Value;
        Assert.True(result.IsFeasible, result.ErrorMessage);
        return new ScheduleResult
        {
            Year = result.Year,
            Month = result.Month,
            IsFeasible = true,
            Seed = result.Seed,
            StopReason = result.StopReason,
            IsOptimal = result.IsOptimal,
            NextMonthNotGuaranteed = result.NextMonthNotGuaranteed,
            Relaxation = result.Relaxation,
            Assignments = result.Assignments.ToDictionary(p => p.Key, p => new Dictionary<int, string>(p.Value)),
        };
    }
}
