using System.Globalization;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 희망 휴무가 많거나 인원이 적을 때도 규칙을 지키고, 만들 수 없으면 원인을 알려 주는지 확인하는 테스트.
/// </summary>
public class EngineAuditTests
{
    private static List<StaffMemberEntity> StandardStaff(int maxRun = 4) =>
    [
        new() { TenureMonths = 24, Id = 1, Name = "김리더", Role = NurseRole.Leader, TeamId = 1, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 2, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 3, Name = "박일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 4, Name = "최일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 5, Name = "정신규", Role = NurseRole.Newbie, TeamId = 1, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 6, Name = "한리더", Role = NurseRole.Leader, TeamId = 2, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 7, Name = "윤일반", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 8, Name = "장일반", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 9, Name = "임일반", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = maxRun },
        new() { TenureMonths = 24, Id = 10, Name = "강신규", Role = NurseRole.Newbie, TeamId = 2, MaxConsecutiveDays = maxRun },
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
                },
                RosterRuleSet.Current, carryover: carry)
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
        staff.Add(new() { TenureMonths = 24, Id = 11, Name = "추가1", Role = NurseRole.General, TeamId = 2 });
        staff.Add(new() { TenureMonths = 24, Id = 12, Name = "추가2", Role = NurseRole.General, TeamId = 2 });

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
    [InlineData(30, 1, 0, 8)] // N 휴 휴 D 반복: 4일에 1회
    [InlineData(30, 2, 0, 12)] // N N 휴 휴 D 반복
    [InlineData(30, 3, 0, 15)]
    [InlineData(30, 4, 0, 15)] // 밤 근무는 3일 연속까지
    [InlineData(31, 3, 0, 16)]
    [InlineData(31, 3, 14, 13)] // 근무일이 17일뿐이면 근무일 사이 하루까지 17일 안에 들어야 한다
    public void MaxNightsWithGapRule_FollowsOwnLimit(int days, int maxRun, int offDays, int expected) =>
        Assert.Equal(expected, RosterMath.MaxNightsWithGapRule(days, maxRun, offDays));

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
        // 사전 점검은 통과하지만 불가능한 경우: 1팀 추가 밤 근무자 넷(이일반·박일반·최일반·정신규)이 모두 10~12일에 희망 휴무를 내면
        // 그 사흘의 1팀 밤 근무는 리더가 연속 3일 맡아야 하는데, 리더 밤 근무는 2일 연속 2번이어야 한다.
        var request = InfeasibleRequest();
        Assert.Empty(PreIssues(request));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.Equal(ScheduleStopReason.None, result.StopReason);
        Assert.Contains("- '이일반'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
        Assert.Contains("- '박일반'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
        Assert.Contains("- '최일반'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
        Assert.Contains("- '정신규'의 희망 휴무(10, 11, 12일)", result.DiagnosticBottlenecks);
    }

    /// <summary>사전 점검은 통과하지만 근무표가 없는 입력(1팀 추가 밤 근무자 넷이 10~12일에 모두 희망 휴무. 1팀에 추가 밤 근무자가 아닌 일반 둘이 더 있다).</summary>
    private static ScheduleRequest InfeasibleRequest()
    {
        var wanted = new List<WantedOffEntity>();
        foreach (uint id in new uint[] { 2, 3, 4, 5 })
        {
            foreach (int d in new[] { 10, 11, 12 })
            {
                wanted.Add(new WantedOffEntity { StaffMemberId = id, Year = 2026, Month = 6, Day = d });
            }
        }

        var staff = StandardStaff();
        staff.Add(new() { TenureMonths = 24, Id = 11, Name = "추가1", Role = NurseRole.General, TeamId = 1 });
        staff.Add(new() { TenureMonths = 24, Id = 12, Name = "추가2", Role = NurseRole.General, TeamId = 1 });
        staff.Add(new() { TenureMonths = 24, Id = 13, Name = "추가3", Role = NurseRole.General, TeamId = 2 });
        staff.Add(new() { TenureMonths = 24, Id = 14, Name = "추가4", Role = NurseRole.General, TeamId = 2 });
        return new ScheduleRequest
        {
            Year = 2026, Month = 6, StaffMembers = staff, LeaderNightDelegates = [2, 3, 4, 5, 7, 8, 9, 10],
            WantedRequests = wanted, RandomSeed = 3,
        };
    }

    [Fact]
    public void ConflictSearch_SaysHonestlyWhenBudgetRunsOut()
    {
        // 계산량을 다 쓰면 근무표가 없다는 결론은 그대로 두고, 조건을 좁히지 못했다고만 알린다.
        var messages = CpSatSchedulerEngine.FindConflicts(InfeasibleRequest(), CancellationToken.None, budget: 0);

        Assert.Equal(["부딪히는 조건을 정해진 계산량 안에서 좁히지 못했습니다. 희망 휴무를 줄이거나 추가 밤 근무자를 늘린 뒤 다시 시도해 주세요."], messages);
    }

    [Fact]
    public void Generate_WhenFairnessBudgetRunsOut_ReturnsFirstRosterAndSaysSo()
    {
        // 공정성 단계의 계산량이 아주 작아도 첫 근무표는 이미 있으므로 근무표를 돌려준다.
        var request = StandardRequest(6);
        request.Options = new GenerationOptions { FairnessBudget = CpSatSolverSettings.MinFairnessBudget };

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        Assert.Equal(ScheduleStopReason.EffortLimit, result.StopReason);
        Assert.True(result.IsFairnessSkipped);
        Assert.False(result.IsOptimal);
        Assert.False(result.StoppedByUser);
        Assert.Equal("정해진 계산량을 다 씀", StatePanelViewModel.EndReason(new SavedRosterInfoEntity { StopReason = result.StopReason }));
    }

    [Fact]
    public void Generate_RejectsInvalidOptionsBeforeSolving()
    {
        var request = StandardRequest(6);
        request.Options = new GenerationOptions { Workers = 0 };

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.Equal(GenerationErrors.InvalidSettingsCode, result.Error?.Code);
        Assert.Null(result.ErrorMessage);
        Assert.Single(result.DiagnosticBottlenecks);
    }

    [Fact]
    public void Generate_FixedSeedWithOneWorkerReproducesRoster()
    {
        // 작업 하나면 같은 입력과 고정 시드에서 같은 근무표가 나온다. 끝나는 조건이 계산량이라 PC 속도와도 상관없다.
        ScheduleResult Run(int randomSeed)
        {
            var request = StandardRequest(6);
            request.RandomSeed = randomSeed;
            request.Options = new GenerationOptions { FairnessEffort = FairnessEffort.Fast, Workers = 1, FixedSeed = 11 };
            return new CpSatSchedulerEngine().GenerateSchedule(request);
        }

        var first = Run(1);
        var second = Run(2);

        Assert.True(first.IsFeasible, first.ErrorMessage);
        Assert.Equal(11, first.Seed);
        Assert.Equal(11, second.Seed);
        Assert.Equal(
            first.Assignments.OrderBy(kv => kv.Key).SelectMany(kv => kv.Value.OrderBy(d => d.Key).Select(d => d.Value)),
            second.Assignments.OrderBy(kv => kv.Key).SelectMany(kv => kv.Value.OrderBy(d => d.Key).Select(d => d.Value)));
    }

    [Fact]
    public void ConflictSearch_WorksWithDecimalCommaCulture()
    {
        // 솔버 설정에 "10,0"처럼 쓰면 솔버가 프로세스를 끝낸다.
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Contains("- '이일반'의 희망 휴무(10, 11, 12일)", CpSatSchedulerEngine.FindConflicts(InfeasibleRequest(), CancellationToken.None));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ConflictSearch_DoesNotStartWhenAlreadyCancelled()
    {
        var messages = CpSatSchedulerEngine.FindConflicts(InfeasibleRequest(), new CancellationToken(canceled: true));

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

        List<int?> WarnedDays(params string[] lastDays) => RosterValidator.ValidateRoster(2026, 7, staff, assignments, RosterRuleSet.Current,
                carryover: new Dictionary<uint, PreviousMonthCarryover> { [2] = CarryoverCalculator.Calculate(2, Month(lastDays), 30) })
            .Where(w => w.RuleName == "밤 근무 3일 연속까지")
            .Select(w => w.Day)
            .ToList();

        Assert.Empty(WarnedDays("N"));
        Assert.Equal([2], WarnedDays("N", "N"));
    }

    [Theory]
    [InlineData(9, true)] // 1·2일, 휴무 3·4일, 낮 5일, 6·7일에 딱 들어간다
    [InlineData(8, false)] // 쉬지 않는 날은 1·2·3·5·6·7일뿐. 1·2일 다음 5·6일은 사이에 근무일이 없고(3·4일은 휴무, 4일은 희망 휴무),
                           // 6·7일은 8일이 희망 휴무라 밤 근무 다음 날이 희망 휴무가 된다. 그래서 두 번째 묶음 자리가 없다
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
        // 밤 근무는 같은 팀 추가 밤 근무자 중 근속이 같은 사람끼리만 비교한다(여기서는 모두 같은 근속). 추가 밤 근무자가 아닌 4, 5번과 리더는 넣지 않는다.
        Assert.Equal("2,3 | 7,8,9,10", Describe(ShiftCodes.Night));
        Assert.Equal("2,3,4,5,7,8,9,10 | 1,6", Describe(ShiftCodes.Mid));
    }

    [Fact]
    public void Thorough_ProvesFairestRosterAndBalancesSameGroupWithinOne()
    {
        // 이 입력은 꼼꼼하게 단계의 기본 계산량보다 훨씬 적은 계산으로 최적이 증명된다. 계산량으로 끝나므로 PC 속도와 상관없다.
        var result = new CpSatSchedulerEngine().GenerateSchedule(new ScheduleRequest
        {
            Year = 2026, Month = 5, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders, RandomSeed = 300,
            Options = new GenerationOptions { FairnessEffort = FairnessEffort.Thorough, FairnessBudget = 100 },
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(ScheduleStopReason.ProvenFairest, result.StopReason);
        Assert.True(result.IsOptimal);
        foreach (var team in new uint[][] { [2, 3, 4, 5], [7, 8, 9, 10] })
        {
            foreach (var shift in new[] { ShiftCodes.Day, ShiftCodes.Evening }) // 밤 근무는 공정성 목적이 아니다.
            {
                var counts = team.Select(id => result.Assignments[id].Values.Count(v => v == shift)).ToList();
                Assert.True(counts.Max() - counts.Min() <= 1, $"{shift}: {string.Join(", ", counts)}");
            }
        }
    }

    [Fact]
    public void FairnessSpread_CountsWeekendShiftsLikeWeekdays()
    {
        // 2026년 5월 2일은 토요일, 3일은 일요일, 4일은 월요일이다. 어느 요일의 근무든 똑같이 1회로 센다.
        var request = new ScheduleRequest
        {
            Year = 2026, Month = 5, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders,
        };
        var assignments = StandardStaff().ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off));

        assignments[2][2] = ShiftCodes.Day; // 이일반: 토요일 낮
        assignments[3][4] = ShiftCodes.Day; // 박일반: 월요일 낮
        assignments[4][3] = ShiftCodes.Day; // 최일반: 일요일 낮
        assignments[5][5] = ShiftCodes.Day; // 정신규: 화요일 낮
        Assert.Equal(0, CpSatSchedulerEngine.MaxFairnessSpread(request, assignments));

        assignments[2][3] = ShiftCodes.Day; // 이일반: 일요일 낮을 하나 더
        Assert.Equal(1, CpSatSchedulerEngine.MaxFairnessSpread(request, assignments));

        // 다른 팀, 다른 근무의 차이도 센다.
        for (int day = 10; day <= 12; day++)
        {
            assignments[7][day] = ShiftCodes.Evening;
        }

        Assert.Equal(3, CpSatSchedulerEngine.MaxFairnessSpread(request, assignments));

        // 밤 근무 횟수의 차이는 세지 않는다.
        for (int day = 20; day <= 22; day++)
        {
            assignments[8][day] = ShiftCodes.Night;
        }

        Assert.Equal(3, CpSatSchedulerEngine.MaxFairnessSpread(request, assignments));
    }

    [Theory]
    [InlineData(FairnessEffort.Normal, 1, true)]
    [InlineData(FairnessEffort.Normal, 2, false)]
    [InlineData(FairnessEffort.Fast, 0, false)]
    [InlineData(FairnessEffort.Thorough, 0, false)]
    public void StopsWhenBalanced_OnlyNormalAndOnlyWithinOne(FairnessEffort effort, int extraDays, bool expected)
    {
        // 이일반에게만 낮 근무를 더 주어 낮 근무 비교 그룹의 차이를 정한다.
        var request = new ScheduleRequest
        {
            Year = 2026, Month = 5, StaffMembers = StandardStaff(), LeaderNightDelegates = AllNonLeaders,
        };
        var assignments = StandardStaff().ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off));
        for (int d = 1; d <= extraDays; d++)
        {
            assignments[2][d] = ShiftCodes.Day;
        }

        Assert.Equal(expected, CpSatSchedulerEngine.StopsWhenBalanced(effort, assignments, request));
    }

    // ── 결과 검사 ──────────────────────────────────────────────────

    [Fact]
    public void Verify_ReplacesRosterWithHardViolationByInternalError()
    {
        // 모델에 결함이 있어 규칙을 어긴 근무표가 나와도 근무표로 돌려주지 않는다.
        var request = StandardRequest(6);
        var roster = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(roster.IsFeasible, roster.ErrorMessage);
        roster.Assignments[1][10] = ShiftCodes.Evening; // 리더에게 저녁 근무

        var result = CpSatSchedulerEngine.Verify(
            new ScheduleResult { Year = 2026, Month = 6, Assignments = roster.Assignments, StopReason = ScheduleStopReason.Balanced },
            request);

        Assert.False(result.IsFeasible);
        Assert.Empty(result.Assignments);
        Assert.Equal(ScheduleStopReason.None, result.StopReason);
        Assert.Equal(GenerationErrors.RuleCheckFailedCode, result.Error?.Code);
        Assert.Contains(result.DiagnosticBottlenecks, m => m.Contains("리더 '김리더'에게 10일 저녁(E) 근무"));
        Assert.Equal(result.DiagnosticBottlenecks.Count, result.Error!.Log["count"]);
        Assert.DoesNotContain(result.Error.Log.Values, v => v.ToString()!.Contains("김리더"));
    }

    [Fact]
    public void Generate_ChecksFinalRosterAgainstRulesAtTheEnd()
    {
        // 공정성 단계 도중 추가 밤 근무자를 모두 빼면, 솔버 모델은 옛 조건대로 풀었으므로 결과가 지금 조건을 어긴다.
        // 엔진이 마지막에 규칙 검사기를 거치면 이 근무표를 돌려주지 않는다.
        var request = StandardRequest(6);
        request.Options = new GenerationOptions { FairnessBudget = CpSatSolverSettings.MaxFairnessBudget };
        using var cts = new CancellationTokenSource();

        var result = new CpSatSchedulerEngine().GenerateSchedule(
            request,
            p =>
            {
                if (p.SolutionCount > 1)
                {
                    request.LeaderNightDelegates = [];
                    cts.Cancel();
                }
            },
            cts.Token);

        Assert.False(result.IsFeasible);
        Assert.Empty(result.Assignments);
        Assert.Equal(GenerationErrors.RuleCheckFailedCode, result.Error?.Code);
    }

    [Fact]
    public void Verify_KeepsValidRosterAndItsReason()
    {
        var request = StandardRequest(6);
        var roster = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(roster.IsFeasible, roster.ErrorMessage);

        var result = CpSatSchedulerEngine.Verify(
            new ScheduleResult { Year = 2026, Month = 6, Assignments = roster.Assignments, StopReason = ScheduleStopReason.EffortLimit },
            request);

        Assert.True(result.IsFeasible);
        Assert.Same(roster.Assignments, result.Assignments);
        Assert.Equal(ScheduleStopReason.EffortLimit, result.StopReason);
        Assert.Empty(result.Warnings);
    }
}
