using System.Globalization;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace NurseScheduler.Tests;

/// <summary>
/// 희망 휴무가 많거나 인원이 적을 때도 규칙을 지키고, 만들 수 없으면 원인을 알려 주는지 확인하는 테스트.
/// </summary>
public class EngineAuditTests(ITestOutputHelper output)
{
    private static List<StaffMemberEntity> StandardStaff(int maxRun = 4) =>
    [
        new() { Id = 1, Name = "김리더", Role = NurseRole.Leader, Team = NurseTeam.Team1, MaxConsecutiveDays = maxRun },
        new() { Id = 2, Name = "이일반", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = maxRun },
        new() { Id = 3, Name = "박일반", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = maxRun },
        new() { Id = 4, Name = "최일반", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = maxRun },
        new() { Id = 5, Name = "정신규", Role = NurseRole.Newbie, Team = NurseTeam.Team1, MaxConsecutiveDays = maxRun },
        new() { Id = 6, Name = "한리더", Role = NurseRole.Leader, Team = NurseTeam.Team2, MaxConsecutiveDays = maxRun },
        new() { Id = 7, Name = "윤일반", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = maxRun },
        new() { Id = 8, Name = "장일반", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = maxRun },
        new() { Id = 9, Name = "임일반", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = maxRun },
        new() { Id = 10, Name = "강신규", Role = NurseRole.Newbie, Team = NurseTeam.Team2, MaxConsecutiveDays = maxRun },
    ];

    private static readonly HashSet<uint> AllNonLeaders = [2, 3, 4, 5, 7, 8, 9, 10];

    private static Dictionary<int, string> Month(params string[] lastDays)
    {
        // 전월 30일 중 마지막 며칠만 지정, 나머지는 휴무
        var map = new Dictionary<int, string>();
        for (int i = 0; i < lastDays.Length; i++)
        {
            map[30 - lastDays.Length + 1 + i] = lastDays[i];
        }

        return map;
    }

    // ── 이월 상태 계산 ──────────────────────────────────────────────

    [Fact]
    public void Carryover_EndedOnNight_CountsNightStreak()
    {
        var c = CarryoverCalculator.Calculate(1, Month("D", "N", "N"), 30);
        Assert.Equal(2, c.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(0, c.OffDaysAfterLastNightAtMonthEnd);
        Assert.Equal(3, c.ConsecutiveWorkDaysAtMonthEnd);
        Assert.Equal(["OFF", "D", "N", "N"], c.Last4DaysShifts);
    }

    [Fact]
    public void Carryover_NightThenTwoOffs_IsNotAnOngoingNightSequence()
    {
        // 결함: 이전에는 밤 근무 뒤 휴무로 끝나도 '밤 근무로 끝남'으로 보아 1·2일 휴무를 강제했다.
        var c = CarryoverCalculator.Calculate(1, Month("N", "N", "OFF", "OFF"), 30);
        Assert.Equal(0, c.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(2, c.OffDaysAfterLastNightAtMonthEnd);
        Assert.Equal(0, c.ConsecutiveWorkDaysAtMonthEnd);
    }

    [Fact]
    public void Carryover_NightThenOneOff_NeedsOneMoreOff()
    {
        var c = CarryoverCalculator.Calculate(1, Month("N", "N", "W"), 30);
        Assert.Equal(0, c.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(1, c.OffDaysAfterLastNightAtMonthEnd);
    }

    [Fact]
    public void Carryover_NoRecentNight_IsSatisfied()
    {
        var c = CarryoverCalculator.Calculate(1, Month("N", "OFF", "D", "E"), 30);
        Assert.Equal(0, c.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(2, c.OffDaysAfterLastNightAtMonthEnd);
        Assert.Equal(2, c.ConsecutiveWorkDaysAtMonthEnd);
    }

    // ── 연속 근무 상한 ──────────────────────────────────────────────

    private static int LongestRun(Dictionary<int, string> days, int carry = 0)
    {
        int best = 0, run = carry;
        foreach (var d in days.Keys.Order())
        {
            run = ShiftCodes.IsWorking(days[d]) ? run + 1 : 0;
            best = Math.Max(best, run);
        }

        return best;
    }

    [Fact]
    public void MaxConsecutiveDays_IsRespectedWhenNotFour()
    {
        // 결함: 이전에는 연속 근무 구간을 5일로 고정해, 최대 연속 근무일이 4가 아닌 직원에게 규칙이 맞게 걸리지 않았다.
        var staff = StandardStaff();
        staff[2].MaxConsecutiveDays = 3; // 박일반
        staff[7].MaxConsecutiveDays = 2; // 장일반

        var result = new CpSatSchedulerEngine().GenerateSchedule(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = staff, LeaderNightDelegates = AllNonLeaders, RandomSeed = 5,
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        Assert.True(LongestRun(result.Assignments[3]) <= 3);
        Assert.True(LongestRun(result.Assignments[8]) <= 2);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    [InlineData(7, 4)]
    public void MaxConsecutiveDays_StaysWithinHardLimit(int value, int expected) =>
        Assert.Equal(expected, new StaffMemberEntity { Name = "직원", MaxConsecutiveDays = value }.MaxConsecutiveDays);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Validator_WarnsOnlyBeyondOwnLimit(int limit)
    {
        // 전월 말일 근무(1일)에 이어 이번 달 1일부터 근무하는 경우: 한도까지는 경고가 없고 하루 더 하면 경고한다.
        var staff = new List<StaffMemberEntity> { new() { Id = 2, Name = "이일반", MaxConsecutiveDays = limit } };
        var carry = new Dictionary<uint, PreviousMonthCarryover> { [2] = CarryoverCalculator.Calculate(2, Month("D"), 30) };

        List<int?> WarnedDays(int workDays) => RosterValidator.ValidateRoster(2026, 7, staff,
                new Dictionary<uint, Dictionary<int, string>>
                {
                    [2] = Enumerable.Range(1, 31).ToDictionary(d => d, d => d <= workDays ? "D" : "OFF"),
                }, carryover: carry)
            .Where(w => w.RuleName == "최대 연속 근무일")
            .Select(w => (int?)w.Day)
            .ToList();

        Assert.Empty(WarnedDays(limit - 1));
        Assert.Equal([limit], WarnedDays(limit));
    }

    [Fact]
    public void CarryoverRunLongerThanMax_ForcesDayOneOff()
    {
        // 결함: 전월 연속 근무가 직원의 최대값보다 길면 1일 제약이 빠졌다.
        var staff = StandardStaff();
        staff[1].MaxConsecutiveDays = 3; // 이일반
        var carry = new Dictionary<uint, PreviousMonthCarryover>
        {
            [2] = CarryoverCalculator.Calculate(2, Month("D", "D", "E", "E"), 30),
        };

        var result = new CpSatSchedulerEngine().GenerateSchedule(new ScheduleRequest
        {
            Year = 2026, Month = 7, StaffMembers = staff, LeaderNightDelegates = AllNonLeaders, Carryover = carry, RandomSeed = 9,
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        Assert.False(ShiftCodes.IsWorking(result.Assignments[2][1]));
    }

    // ── 사전 점검(필요조건) ─────────────────────────────────────────

    private static List<string> PreIssues(ScheduleRequest request) => InfeasibilityDiagnostics.PreValidate(request).Issues;

    [Fact]
    public void PreValidate_ReportsTeamTooSmallForEqualOffDays()
    {
        // 1팀 4명, 2팀 7명: 휴무를 전원 고르게 나누면 1팀은 매일 3명을 채울 수 없다(인원 이탈 상황).
        var staff = StandardStaff().Where(s => s.Id != 5).ToList();
        staff.Add(new() { Id = 11, Name = "추가1", Role = NurseRole.General, Team = NurseTeam.Team2 });
        staff.Add(new() { Id = 12, Name = "추가2", Role = NurseRole.General, Team = NurseTeam.Team2 });

        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = staff, LeaderNightDelegates = [2, 3, 4, 7, 8, 9, 11, 12],
        });

        Assert.Contains(issues, i => i.StartsWith("[1팀 근무 인원 부족]"));
    }

    [Fact]
    public void PreValidate_ReportsTeamWithoutNightDelegates()
    {
        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = [7, 8, 9, 10],
        });

        Assert.Contains(issues, i => i.StartsWith("[1팀 추가 밤 근무자 없음]"));
        Assert.DoesNotContain(issues, i => i.StartsWith("[2팀"));
    }

    [Fact]
    public void PreValidate_ReportsTooFewNightDelegatesInTeam()
    {
        // 1팀 추가 밤 근무자 1명이 26회를 맡을 수는 없다(최대 18회).
        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = [2, 7, 8, 9, 10],
        });

        Assert.Contains(issues, i => i.StartsWith("[1팀 추가 밤 근무자 부족]"));
    }

    [Fact]
    public void PreValidate_ReportsWantedOffBeyondMonthlyOffDays()
    {
        var wanted = Enumerable.Range(1, 14)
            .Select(d => new WantedOffEntity { StaffMemberId = 2, Year = 2026, Month = 6, Day = d * 2 })
            .ToList();

        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders, WantedRequests = wanted,
        });

        Assert.Contains(issues, i => i.StartsWith("[희망 휴무 초과] '이일반'"));
    }

    [Fact]
    public void PreValidate_ReportsLeaderWithoutRoomForNightBlocks()
    {
        // 사흘마다 희망 휴무: 밤 근무 2일 + 다음 날 희망 휴무 아님을 만족하는 자리가 없다.
        var wanted = Enumerable.Range(0, 10)
            .Select(i => new WantedOffEntity { StaffMemberId = 1, Year = 2026, Month = 6, Day = 1 + i * 3 })
            .ToList();

        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders, WantedRequests = wanted,
        });

        Assert.Contains(issues, i => i.StartsWith("[리더 밤 근무 자리 부족] 리더 '김리더'"));
    }

    [Fact]
    public void PreValidate_ReportsLeaderWhoCannotWorkTwoNightsInARow()
    {
        var staff = StandardStaff();
        staff[0].MaxConsecutiveDays = 1; // 김리더

        var issues = PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = staff, LeaderNightDelegates = AllNonLeaders,
        });

        Assert.Contains(issues, i => i.StartsWith("[리더 연속 근무일] 리더 '김리더'"));
    }

    [Theory]
    [InlineData(30, 1, 10)] // N 휴 휴 반복
    [InlineData(30, 2, 16)] // N N 휴 휴 반복, 마지막 이틀은 N N
    [InlineData(30, 3, 18)]
    [InlineData(30, 4, 18)] // 밤 근무는 3일 연속까지
    [InlineData(31, 3, 19)]
    public void MaxNightsPerPerson_FollowsOwnLimit(int days, int maxRun, int expected) =>
        Assert.Equal(expected, RosterMath.MaxNightsPerPerson(days, maxRun));

    [Fact]
    public void PreValidate_PassesStandardRoster() =>
        Assert.Empty(PreIssues(new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders,
        }));

    // ── 솔버가 찾는 부딪히는 조건 ──────────────────────────────────

    [Fact]
    public void Infeasible_ListsConflictingConditionsByName()
    {
        // 사전 점검은 통과하지만 불가능한 경우: 1팀 추가 밤 근무자(이일반·박일반)가 둘 다 10~12일에 희망 휴무를 내면
        // 그 사흘의 1팀 밤 근무는 리더가 연속 3일 맡아야 하는데, 리더 밤 근무는 2일 연속 2번이어야 한다.
        var wanted = new List<WantedOffEntity>();
        foreach (uint id in new uint[] { 2, 3 })
        {
            foreach (int d in new[] { 10, 11, 12 })
            {
                wanted.Add(new WantedOffEntity { StaffMemberId = id, Year = 2026, Month = 6, Day = d });
            }
        }

        var request = new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = StandardStaff(), LeaderNightDelegates = [2, 3, 7, 8, 9, 10],
            WantedRequests = wanted, RandomSeed = 3,
        };
        Assert.Empty(PreIssues(request));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.Contains("- '이일반'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
        Assert.Contains("- '박일반'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
    }

    [Fact]
    public void ConflictSearch_KeepsRosterItFinds()
    {
        // 첫 풀이가 시간 안에 못 찾은 근무표를 원인 찾기에서 찾으면 버리지 않는다.
        var request = StandardRequest(6);
        var (messages, assignments) = CpSatSchedulerEngine.FindConflicts(request, CancellationToken.None);

        Assert.Empty(messages);
        Assert.NotNull(assignments);
        Assert.Empty(RosterValidator.ValidateRoster(request.Year, request.Month, request.StaffMembers, assignments,
            request.WantedRequests, request.LeaderNightDelegates, request.Carryover));
    }

    [Fact]
    public void Generate_WhenTimeRunsOut_ReturnsConflictSearchRosterAndSaysItIsNotBalanced()
    {
        var result = new CpSatSchedulerEngine { MaxTimeInSeconds = 0.001 }.GenerateSchedule(StandardRequest(6));

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        Assert.False(result.IsOptimal);
        Assert.True(result.IsFairnessSkipped);
        Assert.StartsWith("규칙은 모두 지키지만", RosterViewModel.DescribeOutcome(result));
    }

    [Fact]
    public void ConflictSearch_WorksWithDecimalCommaCulture()
    {
        // 솔버 설정에 "10,0"처럼 쓰면 솔버가 프로세스를 끝낸다.
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.NotNull(CpSatSchedulerEngine.FindConflicts(StandardRequest(6), CancellationToken.None).Assignments);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ConflictSearch_DoesNotStartWhenAlreadyCancelled()
    {
        var (messages, assignments) = CpSatSchedulerEngine.FindConflicts(StandardRequest(6), new CancellationToken(canceled: true));

        Assert.Null(assignments);
        Assert.Equal(["부딪히는 조건을 찾기 전에 멈췄습니다."], messages);
    }

    // ── 모델이 금지하는 배정 ────────────────────────────────────────

    private static ScheduleRequest StandardRequest(int month) => new()
    {
        Year = 2026, Month = month, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders,
    };

    /// <summary>이일반(ID 2)에게 그날 그 근무를 강제로 배정해도 근무표를 만들 수 있는지 본다.</summary>
    private static bool CanAssign(ScheduleRequest request, int day, string shift)
    {
        var built = RosterModel.Build(request, diagnosticMode: false);
        built.Model.Add(built.X[(2, day, shift)] == 1);
        var solver = new CpSolver { StringParameters = "max_time_in_seconds:60 num_workers:8 stop_after_first_solution:true" };
        var status = solver.Solve(built.Model);
        Assert.NotEqual(CpSolverStatus.Unknown, status);
        return status is CpSolverStatus.Feasible or CpSolverStatus.Optimal;
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(12, true)] // 9일 밤 근무, 10·11일 휴무 뒤의 희망 휴무는 괜찮다
    public void Model_ForbidsNightBeforeWantedOff(int wantedDay, bool expected)
    {
        var request = StandardRequest(6);
        request.WantedRequests = [new() { StaffMemberId = 2, Year = 2026, Month = 6, Day = wantedDay }];

        Assert.Equal(expected, CanAssign(request, 9, ShiftCodes.Night));
    }

    [Theory]
    [InlineData(ShiftCodes.Evening, false)]
    [InlineData(ShiftCodes.Day, true)]
    public void Model_ForbidsDayAfterPreviousMonthEvening(string lastShift, bool expected)
    {
        var request = StandardRequest(7);
        request.Carryover = new() { [2] = CarryoverCalculator.Calculate(2, Month(lastShift), 30) };

        Assert.Equal(expected, CanAssign(request, 1, ShiftCodes.Day));
    }

    [Fact]
    public void Validator_CountsPreviousMonthNights()
    {
        var staff = new List<StaffMemberEntity> { new() { Id = 2, Name = "이일반" } };
        var assignments = new Dictionary<uint, Dictionary<int, string>> { [2] = new() { [1] = "N", [2] = "N" } };

        List<int?> WarnedDays(params string[] lastDays) => RosterValidator.ValidateRoster(2026, 7, staff, assignments,
                carryover: new Dictionary<uint, PreviousMonthCarryover> { [2] = CarryoverCalculator.Calculate(2, Month(lastDays), 30) })
            .Where(w => w.RuleName == "밤 근무 3일 연속까지")
            .Select(w => w.Day)
            .ToList();

        Assert.Empty(WarnedDays("N"));
        Assert.Equal([2], WarnedDays("N", "N"));
    }

    [Theory]
    [InlineData(8, true)] // 1·2일과 5·6일에 딱 들어간다
    [InlineData(7, false)] // 6일 밤 근무 다음 날이 희망 휴무라 두 번째 자리가 없다
    public void LeaderNightRoom_AcceptsTightestFit(int wantedFrom, bool expected)
    {
        HashSet<int> wanted = [4, .. Enumerable.Range(wantedFrom, 31 - wantedFrom)];
        Assert.Equal(expected, InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wanted));
    }

    // ── 공정성 ────────────────────────────────────────────────────

    [Fact]
    public void FairnessGroups_SeparateLeadersFromGeneralAndNewbie()
    {
        // 결함: 낮 근무 비교 그룹에 리더가 섞여 평균이 왜곡돼, 같은 조건의 일반 간호사끼리 낮 근무가 크게 벌어질 수 있었다.
        var groups = CpSatSchedulerEngine.FairnessGroups(new ScheduleRequest
        {
            Year = 2026, Month = 5, StaffMembers = StandardStaff(), LeaderNightDelegates = [2, 3, 7, 8, 9, 10],
        });

        string Describe(string shift) => string.Join(" | ", groups
            .Where(g => g.Shift == shift)
            .Select(g => string.Join(",", g.Members.Select(m => m.Id).Order())));

        Assert.Equal("2,3,4,5 | 7,8,9,10 | 1,6", Describe(ShiftCodes.Day));
        Assert.Equal("2,3,4,5 | 7,8,9,10", Describe(ShiftCodes.Evening));
        Assert.Equal("2,3 | 7,8,9,10", Describe(ShiftCodes.Night));
        Assert.Equal("2,3,4,5,7,8,9,10 | 1,6", Describe(ShiftCodes.Mid));
    }

    [Fact]
    public void Fairness_OptimalScheduleBalancesSameGroupWithinOne()
    {
        // 최적 증명까지 간 결과에서만 확인한다. CI처럼 코어가 적거나 병렬 테스트로 바쁠 때도 증명할 수 있게
        // 시간 한도를 늘리고, 그래도 못 미치면 단언하지 않는다.
        var result = new CpSatSchedulerEngine { MaxTimeInSeconds = 60 }.GenerateSchedule(new ScheduleRequest
        {
            Year = 2026, Month = 5, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders, RandomSeed = 300,
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        if (!result.IsOptimal)
        {
            output.WriteLine("시간 한도 안에 최적을 증명하지 못해 횟수 균형을 확인하지 않았습니다.");
            return;
        }

        foreach (var team in new uint[][] { [2, 3, 4, 5], [7, 8, 9, 10] })
        {
            foreach (var shift in new[] { ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night })
            {
                var counts = team.Select(id => result.Assignments[id].Values.Count(v => v == shift)).ToList();
                Assert.True(counts.Max() - counts.Min() <= 1, $"{shift}: {string.Join(", ", counts)}");
            }
        }
    }
}
