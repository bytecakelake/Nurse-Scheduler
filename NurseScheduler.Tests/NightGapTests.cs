using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 밤 근무 묶음 사이에는 낮·저녁·M 근무가 하루 이상 있어야 한다는 규칙(휴무만으로는 두 묶음을 떼어 놓을 수 없다).
/// 모델은 금지된 배치를 고정해 불가능을 증명하고, 검사기는 손으로 만든 근무표로, 이월은 전월 근무표에서 계산해 확인한다.
/// </summary>
public class NightGapTests
{
    private const int Year = 2026;

    // ── 검사기 ────────────────────────────────────────────────────

    // 7월(31일) 10일부터 패턴을 놓는다. N, D, E, M, O(OFF), W(희망 휴무). 나머지 날은 휴무다.
    private static List<ValidationWarning> Validate(string pattern, PreviousMonthCarryover? carry = null, IEnumerable<int>? wantedDays = null)
    {
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        var codes = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < codes.Length; i++)
        {
            days[10 + i] = Code(codes[i]);
        }

        var wanted = (wantedDays ?? []).Select(d => new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = 7, Day = d }).ToList();
        return RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current, wanted,
                new HashSet<uint> { 1 }, carry is null ? null : new Dictionary<uint, PreviousMonthCarryover> { [1] = carry })
            .Where(w => w.RuleName is RosterValidator.NightGapRule or RosterValidator.CarryoverNightGapRule)
            .ToList();
    }

    private static string Code(string token) => token switch
    {
        "O" => ShiftCodes.Off,
        _ => token,
    };

    [Theory]
    [InlineData("N N O O N", 14)]
    [InlineData("N N O O O O N", 16)]
    [InlineData("N N O O W O N", 16)]
    [InlineData("N O O N", 13)]
    [InlineData("N N N O O O N", 16)]
    public void Validator_RejectsNightBlocksSeparatedOnlyByOffDays(string pattern, int warnedDay)
    {
        var warning = Assert.Single(Validate(pattern));
        Assert.Equal(RosterValidator.NightGapRule, warning.RuleName);
        Assert.True(warning.IsHardViolation);
        Assert.Equal(warnedDay, warning.Day);
        Assert.Contains("이일반", warning.Message);
        Assert.Contains($"{warnedDay}일", warning.Message);
    }

    [Theory]
    [InlineData("N N O O D")]
    [InlineData("N N O O D N")]
    [InlineData("N N O O E N")]
    [InlineData("N N O O M N")]
    [InlineData("N N O O D O O N")] // 근무일이 사이에 있으면 그 뒤 휴무가 며칠이어도 새 밤 근무 묶음이다
    [InlineData("N N N")]
    [InlineData("N N O O O O")]
    [InlineData("D O O N N O O D")]
    public void Validator_AcceptsNightBlocksWithAWorkDayBetween(string pattern)
    {
        Assert.Empty(Validate(pattern));
    }

    [Fact]
    public void Validator_NamesBothBlocksInTheMessageForSeveralViolations()
    {
        var warnings = Validate("N N O O N O O N");

        // 14일의 N은 11일에 끝난 묶음 뒤, 17일의 N은 14일에 끝난 묶음 뒤다.
        Assert.Equal([14, 17], warnings.Select(w => w.Day!.Value).Order());
        Assert.Contains("11일", warnings.Single(w => w.Day == 14).Message);
        Assert.Contains("14일", warnings.Single(w => w.Day == 17).Message);
    }

    // 6월은 30일이다. 전월 근무표를 이월 계산기에 그대로 넣어 검사기에 넘긴다.
    private static PreviousMonthCarryover Carry(params (int Day, string Shift)[] june)
    {
        var map = june.ToDictionary(p => p.Day, p => p.Shift);
        return CarryoverCalculator.Calculate(1, map, 30);
    }

    [Fact]
    public void Validator_RejectsNightOnDayTwoAfterANightBlockThatEndedBeforeMonthEnd()
    {
        // 6월: ... N(26) N(27) 휴무 휴무 휴무(28~30). 7월 1일은 휴무이고 2일에 밤 근무.
        var carry = Carry((26, "N"), (27, "N"));
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        days[2] = ShiftCodes.Night;
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };

        var warnings = RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current,
            null, new HashSet<uint> { 1 }, new Dictionary<uint, PreviousMonthCarryover> { [1] = carry });

        var warning = Assert.Single(warnings, w => w.RuleName == RosterValidator.CarryoverNightGapRule);
        Assert.Equal(2, warning.Day);
        Assert.True(warning.IsHardViolation);
        Assert.Contains("전월 말", warning.Message);
    }

    [Fact]
    public void Validator_AcceptsNightAfterAWorkDayEvenWhenCarryoverIsOffOnly()
    {
        var carry = Carry((26, "N"), (27, "N"));

        // 1일에 근무하고 2일에 밤 근무.
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        days[1] = ShiftCodes.Day;
        days[2] = ShiftCodes.Night;
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };
        var warnings = RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current,
            null, new HashSet<uint> { 1 }, new Dictionary<uint, PreviousMonthCarryover> { [1] = carry });
        Assert.DoesNotContain(warnings, w => w.RuleName is RosterValidator.CarryoverNightGapRule or RosterValidator.NightGapRule);
    }

    [Fact]
    public void Validator_RejectsNightAfterTwoOffsWhenMonthEndedOnANight()
    {
        // 6월 마지막 날 밤 근무, 7월 1·2일 휴무, 3일 밤 근무: 묶음이 전월 마지막 날에 끝났다.
        var carry = Carry((29, "N"), (30, "N"));
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        days[3] = ShiftCodes.Night;
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };

        var warnings = RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current,
            null, new HashSet<uint> { 1 }, new Dictionary<uint, PreviousMonthCarryover> { [1] = carry });

        Assert.Equal(3, Assert.Single(warnings, w => w.RuleName == RosterValidator.CarryoverNightGapRule).Day);
    }

    [Fact]
    public void Validator_AllowsTheNightBlockToContinueIntoTheMonth()
    {
        var carry = Carry((29, "N"), (30, "N"));
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        days[1] = ShiftCodes.Night; // 3일 연속 중 마지막
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };

        var warnings = RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current,
            null, new HashSet<uint> { 1 }, new Dictionary<uint, PreviousMonthCarryover> { [1] = carry });

        Assert.DoesNotContain(warnings, w => w.RuleName is RosterValidator.CarryoverNightGapRule or RosterValidator.NightGapRule);
    }

    // ── 이월 계산 ─────────────────────────────────────────────────

    [Theory]
    [InlineData("N N O O O O", true)] // 휴무가 월말까지 이어졌다
    [InlineData("N O", true)]
    [InlineData("N W", true)]
    [InlineData("N N", false)] // 밤 근무로 끝나 묶음이 이어진다
    [InlineData("N N O O D", false)]
    [InlineData("N O D O O", false)] // 밤 근무 뒤 근무일이 있었다
    [InlineData("D O O", false)] // 밤 근무가 없었다
    [InlineData("E O D", false)]
    [InlineData("O O O O", false)]
    public void Carryover_FlagsOffOnlyDaysAfterTheLastNightBlock(string lastDays, bool expected)
    {
        var codes = lastDays.Split(' ').Select(Code).ToArray();
        var map = new Dictionary<int, string>();
        for (int i = 0; i < codes.Length; i++)
        {
            map[30 - codes.Length + 1 + i] = codes[i];
        }

        Assert.Equal(expected, CarryoverCalculator.Calculate(1, map, 30).OffOnlySinceLastNightAtMonthEnd);
    }

    [Fact]
    public void Carryover_SeesTheLastNightBlockEvenWhenItIsFarBeyondTheLastFourDays()
    {
        // 마지막 4일(27~30일)은 모두 휴무라 Last4DaysShifts만으로는 밤 근무를 볼 수 없다.
        var map = new Dictionary<int, string> { [10] = "N", [11] = "N" };
        var carry = CarryoverCalculator.Calculate(1, map, 30);

        Assert.Equal(["OFF", "OFF", "OFF", "OFF"], carry.Last4DaysShifts);
        Assert.True(carry.OffOnlySinceLastNightAtMonthEnd);
        Assert.Equal(0, carry.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(2, carry.OffDaysAfterLastNightAtMonthEnd);
    }

    [Fact]
    public void Carryover_FlagStaysOffWhenThereIsNoSavedRoster()
    {
        Assert.False(CarryoverCalculator.Calculate(1, new Dictionary<int, string>(), 30).OffOnlySinceLastNightAtMonthEnd);
    }

    [Fact]
    public void Carryover_OneOffAfterNightKeepsTheOneMoreOffRuleAndSetsTheFlag()
    {
        var carry = CarryoverCalculator.Calculate(1, new Dictionary<int, string> { [29] = "N", [30] = "W" }, 30);

        Assert.Equal(1, carry.OffDaysAfterLastNightAtMonthEnd);
        Assert.True(carry.OffOnlySinceLastNightAtMonthEnd);
    }

    // ── 모델 ──────────────────────────────────────────────────────

    private static readonly string[] TeamNames = ["내과", "외과", "소아과"];

    // 팀마다 리더 1명(k=0), 신규 1명(k=1), 나머지 일반. 번호는 팀 순서대로 이어진다.
    private static ScheduleRequest Request(int teamCount, int perTeam, int month, int seed = 11)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        for (int team = 1; team <= teamCount; team++)
        {
            for (int k = 0; k < perTeam; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = id++, Name = $"{TeamNames[team - 1]}직원{k}", Role = role, TeamId = team, TeamDisplayName = TeamNames[team - 1], MaxConsecutiveDays = 4 });
            }
        }

        return new()
        {
            Year = Year,
            Month = month,
            StaffMembers = staff,
            Teams = [.. Enumerable.Range(1, teamCount).Select(i => new TeamEntity { Id = i, Name = TeamNames[i - 1] })],
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Options = new GenerationOptions { Workers = 1, FixedSeed = seed, FairnessBudget = 0.05 },
        };
    }

    // 직원 한 명의 근무를 startDay부터 고정한다. N, D, E, M, O. 날이 모델 밖이면 실패한다.
    private static void Pin(RosterModel built, uint id, int startDay, string pattern)
    {
        var codes = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < codes.Length; i++)
        {
            built.Model.Add(built.X[(id, startDay + i, Code(codes[i]))] == 1);
        }
    }

    private static CpSolverStatus Solve(ScheduleRequest request, int lookaheadDays, uint id, int startDay, string pattern)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays);
        Pin(built, id, startDay, pattern);
        var solver = new CpSolver { StringParameters = "num_workers:1 random_seed:7 max_deterministic_time:60" };
        return solver.Solve(built.Model);
    }

    private static void AssertFeasible(CpSolverStatus status) => Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal, status.ToString());

    private const uint General = 3; // 1팀의 일반 직원
    private const uint Leader = 1; // 1팀의 리더

    [Theory]
    [InlineData("N N O O N")]
    [InlineData("N N O O O N")]
    [InlineData("N N O O O O N")]
    public void Model_ForbidsNightBlocksSeparatedOnlyByOffDays(string pattern)
    {
        var request = Request(2, 5, month: 2);

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, General, 10, pattern));
    }

    // 2월 2일과 6일이 월요일과 금요일이다(M은 월·금에만 배정된다). 패턴을 시작일부터 놓는다.
    [Theory]
    [InlineData("N N O O D N", 10)]
    [InlineData("N N O O E N", 10)]
    [InlineData("N N O O M N", 9)] // M이 13일(금)에 놓인다
    [InlineData("N N O O O D N", 10)]
    public void Model_AcceptsTheSameBlocksWhenAWorkDayIsBetween(string pattern, int startDay)
    {
        AssertFeasible(Solve(Request(2, 5, month: 2), 0, General, startDay, pattern));
    }

    [Fact]
    public void Model_ForbidsAWishedOffDayFromSeparatingNightBlocks()
    {
        var request = Request(2, 5, month: 2);
        request.WantedRequests = [new WantedOffEntity { StaffMemberId = General, Year = Year, Month = 2, Day = 14 }];

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, General, 10, "N N O O O O N"));
    }

    [Fact]
    public void Model_AppliesToLeadersBetweenTheirTwoNightPairs()
    {
        var request = Request(2, 5, month: 2);

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, Leader, 5, "N N O O N N"));
        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, Leader, 5, "N N O O O O N N"));
        // 두 묶음 사이에 낮 근무가 하루 있으면 된다.
        AssertFeasible(Solve(request, 0, Leader, 5, "N N O O D N N"));
    }

    // 1월(31일) 전월 근무표를 이월 계산기에 넣어 2월 요청에 붙인다. 26·27일 밤 근무 뒤 28~31일 휴무.
    private static ScheduleRequest RequestWithPreviousNights(params (int Day, string Shift)[] january)
    {
        var request = Request(2, 5, month: 2);
        request.Carryover = new() { [General] = CarryoverCalculator.Calculate(General, january.ToDictionary(p => p.Day, p => p.Shift), 31) };
        return request;
    }

    [Theory]
    [InlineData("O N")] // 1일 휴무, 2일 밤 근무
    [InlineData("N")] // 1일부터 밤 근무
    [InlineData("O O N")]
    public void Model_ForbidsANightRightAfterOffDaysThatFollowAnEarlierMonthsNightBlock(string pattern)
    {
        var request = RequestWithPreviousNights((26, "N"), (27, "N"));
        Assert.True(request.Carryover[General].OffOnlySinceLastNightAtMonthEnd);

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, General, 1, pattern));
    }

    [Fact]
    public void Model_AcceptsANightAfterAWorkDayEvenWhenTheEarlierMonthEndedOffOnly()
    {
        var request = RequestWithPreviousNights((26, "N"), (27, "N"));

        AssertFeasible(Solve(request, 0, General, 1, "D N"));
    }

    [Fact]
    public void Model_ForbidsANightAfterTwoOffsWhenTheEarlierMonthEndedOnANight()
    {
        var request = RequestWithPreviousNights((30, "N"), (31, "N"));
        Assert.Equal(2, request.Carryover[General].ConsecutiveNightsAtMonthEnd);

        // 묶음이 이어져 1일에 밤 근무를 하는 것은 3일째라 괜찮다.
        AssertFeasible(Solve(request, 0, General, 1, "N O O D"));
        // 1일을 쉬면 묶음이 31일에 끝난 것이고, 휴무만 지나 3일에 밤 근무를 하면 규칙을 어긴다.
        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, General, 1, "O O N"));
        AssertFeasible(Solve(request, 0, General, 1, "O O D N"));
    }

    [Fact]
    public void Model_AppliesOverTheNextMonthLookaheadDays()
    {
        // 2월은 28일이다. 27·28일 밤 근무, 3월 1·2일(29·30) 휴무, 3월 3일(31)에 밤 근무는 미리 보는 날 안에서 규칙을 어긴다.
        var request = Request(2, 5, month: 2);

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 5, General, 27, "N N O O N"));
        AssertFeasible(Solve(request, 5, General, 27, "N N O O D N"));
    }

    [Fact]
    public void Model_WithoutLookaheadSeesOnlyTheMonthItself()
    {
        // 미리 보는 날이 없으면 모델은 이번 달까지만 본다: 이번 달 안의 두 묶음만 막고, 달 밖은 모델에 없다.
        var request = Request(2, 5, month: 2);

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, General, 22, "N N O O N"));
        AssertFeasible(Solve(request, 0, General, 25, "N N O O"));
    }

    // 모델 크기: 일반 모드의 밤 근무를 맡을 수 없는 직원은 이 규칙의 변수를 만들지 않는다.
    [Fact]
    public void Model_SkipsStaffWhoCannotWorkNightsInNormalModeButKeepsThemInDiagnosticMode()
    {
        var allDelegates = Request(2, 5, month: 2);
        var fewDelegates = Request(2, 5, month: 2);
        fewDelegates.LeaderNightDelegates = [3, 8];

        int Vars(ScheduleRequest r, bool diagnostic) => RosterModel.Build(r, diagnostic).Model.Model.Variables.Count;

        // 일반 모드: 위임자가 적으면 변수도 적다(밤 근무가 0으로 고정된 직원은 규칙이 비어 있다).
        Assert.True(Vars(fewDelegates, false) < Vars(allDelegates, false));
        // 진단 모드: 밤 근무 제외 조건을 끌 수 있으므로 모든 직원에게 규칙이 있다.
        var diagnostic = RosterModel.Build(fewDelegates, diagnosticMode: true);
        Assert.Contains(diagnostic.Groups.Values, label => label.Contains("'외과직원4'의 밤 근무 묶음 사이"));
    }

    // ── 엔진: 푼 근무표가 규칙을 지킨다 ─────────────────────────────

    // 전월(1월 31일) 근무표와 이번 달 근무를 이어 붙인 글자(휴무는 O)에 `N O+ N`이 없는지 본다. 검사기와 모델 코드를 쓰지 않는다.
    private static void AssertNoOffOnlyGap(ScheduleRequest request, ScheduleResult result, IReadOnlyDictionary<uint, string> previousMonth)
    {
        foreach (var s in request.StaffMembers)
        {
            string current = string.Concat(Enumerable.Range(1, result.DaysInMonth)
                .Select(d => result.Assignments[s.Id][d] is "OFF" or "W" ? "O" : result.Assignments[s.Id][d]));
            string full = previousMonth.GetValueOrDefault(s.Id, "") + current;
            Assert.False(Regex.IsMatch(full, "NO+N"), $"{s.Name}: {full}");
        }
    }

    [Theory]
    [InlineData(2, 5, 11)]
    [InlineData(2, 5, 12)]
    [InlineData(2, 6, 13)]
    [InlineData(3, 5, 14)]
    public void Engine_OrdinaryInputsStaySolvableAndNeverLeaveAnOffOnlyGapBetweenNightBlocks(int teams, int perTeam, int seed)
    {
        var request = Request(teams, perTeam, month: 2, seed: seed);
        // 1월 말 이월: 일반 직원 몇 명은 밤 근무 뒤 월말까지 휴무만 이어졌고, 한 명은 월말에 밤 근무가 이어진다.
        var january = new Dictionary<uint, Dictionary<int, string>>();
        foreach (var s in request.StaffMembers.Where(s => s.Role == NurseRole.General).Take(3))
        {
            january[s.Id] = new Dictionary<int, string> { [26] = "N", [27] = "N" };
        }

        var lastNight = request.StaffMembers.First(s => s.Role == NurseRole.General && !january.ContainsKey(s.Id));
        january[lastNight.Id] = new Dictionary<int, string> { [30] = "N", [31] = "N" };
        request.Carryover = january.ToDictionary(p => p.Key, p => CarryoverCalculator.Calculate(p.Key, p.Value, 31));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, onProgress: null, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage ?? result.Error?.ToString());
        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);
        var previous = january.ToDictionary(p => p.Key, p => string.Concat(Enumerable.Range(1, 31)
            .Select(d => p.Value.GetValueOrDefault(d, "O"))));
        AssertNoOffOnlyGap(request, result, previous);
    }

    // ── 사전 점검과 불가능 진단 ─────────────────────────────────────

    [Fact]
    public void LeaderNightRoom_TheWorkDayBetweenTheBlocksCannotBeAWishedOffDay()
    {
        // 두 묶음이 1·2일과 6·7일이면 근무일은 5일뿐인데 희망 휴무다.
        HashSet<int> wanted = [4, 5, .. Enumerable.Range(9, 22)];

        Assert.False(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wanted));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)] // 첫 묶음이 2일 이후여야 하면 5일 시작과 6일 시작만 남아 간격이 모자란다
    public void LeaderNightRoom_CarryoverPushesTheFirstBlockLater(int firstStart, bool expected)
    {
        HashSet<int> wanted = [4, .. Enumerable.Range(9, 22)];

        Assert.Equal(expected, InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wanted, firstStart));
    }

    [Theory]
    [InlineData("N N O O O O", 2)] // 휴무를 이미 이틀 넘게 쉬었다: 1일에 근무하고 2일부터
    [InlineData("N N W", 3)] // 하루만 쉬었다: 1일도 쉬므로 2일에 근무하고 3일부터
    [InlineData("N", 1)] // 밤 근무가 이어진다: 1일에 N N 묶음을 이어 갈 수 있다
    [InlineData("N N", 4)] // 이미 2일 이어졌다: 1일에 이으면 연속 4일, 1·2일 휴무, 3일 근무, 4일부터
    [InlineData("D N N", 4)]
    [InlineData("D D", 1)]
    public void FirstLeaderNightDay_FollowsTheCarryover(string lastDays, int expected)
    {
        var codes = lastDays.Split(' ').Select(Code).ToArray();
        var map = new Dictionary<int, string>();
        for (int i = 0; i < codes.Length; i++)
        {
            map[30 - codes.Length + 1 + i] = codes[i];
        }

        Assert.Equal(expected, InfeasibilityDiagnostics.FirstLeaderNightDay(CarryoverCalculator.Calculate(1, map, 30)));
        Assert.Equal(1, InfeasibilityDiagnostics.FirstLeaderNightDay(null));
    }

    // 한 팀 14명(리더 1명): 휴무를 고르게 나누면 한 사람당 21~22일이라 리더가 희망 휴무 20일을 낼 수 있다.
    // 희망 휴무 4일, 8~19일, 22~28일이면 쉬지 않는 날이 1·2·3·5·6·7·20·21일뿐이라 리더의 밤 근무 묶음은 1·2일과 5·6일만 들어가고(사이에 근무일이 없다),
    // 이 규칙이 없으면 근무표가 나온다.
    private static ScheduleRequest LeaderTrapRequest()
    {
        var staff = Enumerable.Range(1, 14).Select(i => new StaffMemberEntity
        {
            TenureMonths = 24, Id = (uint)i, Name = i == 1 ? "김리더" : $"일반{i}", Role = i == 1 ? NurseRole.Leader : NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4,
        }).ToList();
        int[] wantedDays = [4, .. Enumerable.Range(8, 12), .. Enumerable.Range(22, 7)];
        return new ScheduleRequest
        {
            Year = Year,
            Month = 2,
            StaffMembers = staff,
            Teams = [new TeamEntity { Id = 1, Name = "내과" }],
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            WantedRequests = [.. wantedDays.Select(d => new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = 2, Day = d })],
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05 },
        };
    }

    [Fact]
    public void PreValidate_ReportsALeaderWhoseWishedOffDaysLeaveNoWorkDayBetweenTheNightBlocks()
    {
        var (valid, issues) = InfeasibilityDiagnostics.PreValidate(LeaderTrapRequest());

        Assert.False(valid);
        var issue = Assert.Single(issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));
        Assert.Contains("김리더", issue);
        Assert.Contains("낮(D)", issue);
    }

    [Fact]
    public void FindConflicts_ExplainsAConflictThatNeedsTheNightGapRule()
    {
        var labels = CpSatSchedulerEngine.FindConflicts(LeaderTrapRequest(), CancellationToken.None, budget: 20);

        Assert.Contains(labels, l => l.Contains("'김리더'의 밤 근무 묶음 사이 낮·저녁·M 근무 하루 이상"));
        Assert.Contains(labels, l => l.Contains("'김리더'의 희망 휴무"));
        Assert.Contains(labels, l => l.Contains("'김리더'의 밤 근무 4회"));
    }

    [Fact]
    public void LeaderTrap_BecomesSolvableWhenAWorkDayBetweenTheBlocksIsFree()
    {
        // 희망 휴무를 4일, 9~20일, 22~28일로 바꾸면 쉬지 않는 날이 1·2·3·5·6·7·8·21일이라 1·2일, 사이 5일 근무, 6·7일이 들어간다.
        var request = LeaderTrapRequest();
        request.WantedRequests = [.. new[] { 4 }.Concat(Enumerable.Range(9, 12)).Concat(Enumerable.Range(22, 7))
            .Select(d => new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = 2, Day = d })];

        Assert.True(InfeasibilityDiagnostics.PreValidate(request).IsValid);
        var built = RosterModel.Build(request, diagnosticMode: false);
        var solver = new CpSolver { StringParameters = "num_workers:1 max_deterministic_time:60" };
        AssertFeasible(solver.Solve(built.Model));
    }

    // ── 팀 밤 근무 사전 점검: 한 사람의 밤 근무 상한 ──────────────────

    // 한 달 근무를 N(밤), W(낮·저녁·M), O(휴무)로 모두 늘어놓고 규칙을 지키는 배치만 남겨, 근무일 수별 최대 밤 근무 횟수를 센다.
    private static int[] BestNightsByWorkDays(int days, int maxRun)
    {
        int block = Math.Min(3, maxRun);
        var best = new int[days + 1];
        Array.Fill(best, -1);
        var chars = new char[days];

        void Fill(int i)
        {
            if (i == days)
            {
                var layout = new string(chars);
                if (FollowsTheNightRules(layout, block))
                {
                    int work = layout.Count(c => c != 'O');
                    best[work] = Math.Max(best[work], layout.Count(c => c == 'N'));
                }

                return;
            }

            foreach (char c in "NWO")
            {
                chars[i] = c;
                Fill(i + 1);
            }
        }

        Fill(0);
        return best;
    }

    // 밤 묶음은 block일까지, 달 안에서 끝나는 묶음 뒤에는 이틀 휴무(달이 끝나면 남은 날만), 묶음 사이에는 W 하루 이상.
    private static bool FollowsTheNightRules(string layout, int block)
    {
        var runs = Regex.Matches(layout, "N+");
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.Length > block)
            {
                return false;
            }

            string after = layout.Substring(run.Index + run.Length, Math.Min(2, layout.Length - run.Index - run.Length));
            if (after.Any(c => c != 'O'))
            {
                return false;
            }

            if (i + 1 < runs.Count && !layout.Substring(run.Index + run.Length, runs[i + 1].Index - run.Index - run.Length).Contains('W'))
            {
                return false;
            }
        }

        return true;
    }

    [Fact]
    public void MaxNightsWithGapRule_EqualsTheBruteForceMaximumOfEveryLayout()
    {
        // 상한은 필요조건이라 어떤 배치도 넘을 수 없고(건전성), 배치로 실제 도달하므로 같다(빈틈 없음).
        for (int days = 1; days <= 11; days++)
        {
            foreach (int maxRun in new[] { 1, 2, 3, 4 })
            {
                var best = BestNightsByWorkDays(days, maxRun);
                for (int offDays = 0; offDays <= days; offDays++)
                {
                    int expected = Enumerable.Range(0, days - offDays + 1).Max(w => Math.Max(0, best[w]));
                    Assert.True(expected == RosterMath.MaxNightsWithGapRule(days, maxRun, offDays), $"days {days}, maxRun {maxRun}, offDays {offDays}: 배치 {expected}, 상한 {RosterMath.MaxNightsWithGapRule(days, maxRun, offDays)}");
                }
            }
        }
    }

    // 한 팀(리더, 신규, 일반들)의 1월. 추가 밤 근무자는 일반 앞에서부터 delegates명.
    private static ScheduleRequest OneTeamJanuary(int size, int delegates)
    {
        var request = Request(1, size, month: 1);
        request.LeaderNightDelegates = request.StaffMembers.Where(s => s.Role == NurseRole.General).Take(delegates).Select(s => s.Id).ToHashSet();
        // 설정 검사는 작업자 수를 CPU 수 이하로만 받는다. 4코어 CI에서도 돌도록 CPU 수에 맞춘다.
        request.Options = new GenerationOptions { Workers = Math.Min(8, Environment.ProcessorCount), FixedSeed = 1, FairnessBudget = 0.05 };
        return request;
    }

    [Theory]
    [InlineData(6, 14)] // 간격 규칙으로는 한 사람 13회지만 월 7회가 먼저 걸린다
    [InlineData(7, 14)] // 간격 규칙 12회, 월 7회
    [InlineData(8, 14)] // 간격 규칙 10회, 월 7회
    public void PreValidate_BlocksATeamWhoseNightHelpersCannotCoverTheNights_OneIssueNamingBothLimits(int size, int capacity)
    {
        var (valid, issues) = InfeasibilityDiagnostics.PreValidate(OneTeamJanuary(size, 2));

        Assert.False(valid);
        var issue = Assert.Single(issues);
        Assert.StartsWith($"[{TeamNames[0]} 추가 밤 근무자 부족]", issue);
        Assert.Contains("27회가 남는데", issue);
        Assert.Contains($"최대 {capacity}회만 맡습니다", issue);
        Assert.Contains("7회까지만", issue);
        Assert.Contains("낮·저녁·M 근무 하루", issue);
    }

    [Fact]
    public void PreValidate_TheGapRuleLowersTheNumberBelowTheMonthlyCap_AndTheMessageSaysWhy()
    {
        // 9명 한 팀의 1월: 휴무를 고르게 나누면 한 사람 19일 이상이라 근무일 12일뿐이다. 연속 근무 1일이면 밤 근무 N 사이에 휴무가 끼어 6회까지(2n − 1 ≤ 12).
        var request = OneTeamJanuary(9, 2);
        foreach (var s in request.StaffMembers.Where(s => request.LeaderNightDelegates.Contains(s.Id)))
        {
            s.MaxConsecutiveDays = 1;
        }

        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(request).Issues);
        Assert.Contains("최대 12회만 맡습니다", issue);
        Assert.Contains("연속 근무 상한이 3일보다 짧은", issue);
    }

    [Theory]
    [InlineData(6, 4)]
    [InlineData(7, 4)]
    [InlineData(8, 4)]
    [InlineData(9, 4)]
    public void PreValidate_PassesTheTeamSizesTheSolverCanSolve_AndNoDelegateExceedsTheBound(int size, int delegates)
    {
        var request = OneTeamJanuary(size, delegates);
        Assert.True(InfeasibilityDiagnostics.PreValidate(request).IsValid);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, onProgress: null, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage ?? result.Error?.ToString());
        var (minOff, _) = RosterMath.OffDaysRange(2026, 1, size, 1);
        foreach (uint id in request.LeaderNightDelegates)
        {
            int nights = Enumerable.Range(1, 31).Count(d => result.Assignments[id][d] == ShiftCodes.Night);
            Assert.True(nights <= RosterMath.MaxNightsPerPerson(31, 4, minOff), $"직원 {id}: 밤 {nights}회");
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void TheBlockedTeamSizesAreReallyInfeasibleForTheSolver(int size)
    {
        var built = RosterModel.Build(OneTeamJanuary(size, 2), diagnosticMode: false);
        var solver = new CpSolver { StringParameters = "num_workers:8 max_time_in_seconds:120" };

        Assert.Equal(CpSolverStatus.Infeasible, solver.Solve(built.Model));
    }

    [Fact]
    public void GenerateDialogNeed_CountsTheMinimumOffDaysAndTheGapRule()
    {
        // 한 사람의 상한은 월 7회와 간격 규칙 중 작은 쪽이다. 6명 한 팀의 1월은 간격 규칙으로 13회까지라 7회가 먼저 걸려 (31 − 4) / 7 올림으로 4명이다.
        int minOff = RosterMath.OffDaysRange(2026, 1, 6, 1).Min;
        Assert.Equal(4, RosterMath.AdditionalNightStaffNeeded(31, 1, minOff));
        // 최소 휴무가 26일이면 근무일 5일 안에 묶음 사이 근무까지 넣어 한 사람 4회뿐이라 7명이 필요하다. 최소 휴무를 빼면 4명이라 숫자가 달라진다.
        Assert.Equal(7, RosterMath.AdditionalNightStaffNeeded(31, 1, minOffDays: 26));
        Assert.Equal(4, RosterMath.AdditionalNightStaffNeeded(31, 1, minOffDays: 0));
    }

    // 2월(28일) 14명 한 팀. 리더 김리더의 희망 휴무가 4일과 9~28일이면 쉬지 않는 날은 1·2·3·5·6·7·8일뿐이다.
    // 첫 묶음을 1일부터 둘 수 있으면 1·2일, 사이 5일 근무, 6·7일이 들어가지만, 2일 이후부터면 5·6일 시작과 6·7일 시작뿐이라 사이 근무일이 없다.
    private static ScheduleRequest CarryoverLeaderRequest(params (int Day, string Shift)[] january)
    {
        var request = LeaderTrapRequest();
        request.WantedRequests = [.. new[] { 4 }.Concat(Enumerable.Range(9, 20))
            .Select(d => new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = 2, Day = d })];
        if (january.Length > 0)
        {
            request.Carryover = new() { [1] = CarryoverCalculator.Calculate(1, january.ToDictionary(p => p.Day, p => p.Shift), 31) };
        }

        return request;
    }

    [Fact]
    public void PreValidate_LeaderRoomMessage_HasNoCarryoverClauseWithoutACarryoverDelay()
    {
        var request = LeaderTrapRequest();
        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(request).Issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));

        Assert.Contains("희망 휴무(4, 8, 9", issue);
        Assert.DoesNotContain("전월", issue);
    }

    [Fact]
    public void PreValidate_LeaderRoomMessage_NamesTheCarryoverDayWhenOffDaysAfterANightDelayTheFirstBlock()
    {
        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(CarryoverLeaderRequest()).Issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));

        // 1월 26·27일 밤 근무 뒤 휴무가 이어졌으므로 근무일을 하루 한 뒤인 2일부터 밤 근무를 시작할 수 있다.
        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(CarryoverLeaderRequest((26, "N"), (27, "N"))).Issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));

        Assert.Contains("김리더", issue);
        Assert.Contains("희망 휴무(4, 9, 10", issue);
        Assert.Contains("전월 말 밤 근무 뒤 휴무만 이어져 2일부터", issue);
    }

    [Fact]
    public void PreValidate_LeaderRoomMessage_NamesDayFourWhenTheMonthEndedOnTwoLeaderNights()
    {
        // 같은 입력에서 월말이 밤 근무 2일이면 4일부터다. 이전 코드는 1일부터라고 보아 이 점검을 통과시켰다.
        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(CarryoverLeaderRequest((30, "N"), (31, "N"))).Issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));

        Assert.Contains("전월 말 밤 근무 2일 연속", issue);
        Assert.Contains("4일부터", issue);
    }

    [Fact]
    public void PreValidate_LeaderRoomMessage_NamesThePreviousMonthOnlyWhenItIsReallyTheCause()
    {
        // 희망 휴무만으로도 1일부터 시작해도 자리가 없으면(전월이 없어도 같다) 전월 이월 때문이라고 말하지 않는다.
        var request = LeaderTrapRequest();
        request.Carryover = new() { [1] = CarryoverCalculator.Calculate(1, new Dictionary<int, string> { [26] = "N", [27] = "N" }, 31) };
        Assert.False(InfeasibilityDiagnostics.HasRoomForLeaderNights(28, request.WantedRequests.Select(w => w.Day).ToHashSet(), 1));

        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(request).Issues, i => i.StartsWith("[리더 밤 근무 자리 부족]"));

        Assert.Contains("희망 휴무(", issue);
        Assert.DoesNotContain("전월", issue);
    }

    // 8명 한 팀의 1월: 최소 휴무 18일, 최대 19일. 연속 근무 1일인 추가 밤 근무자는 근무일 13일 안에 2n − 1 ≤ 13이라 7회까지이고, 희망 휴무가 19일이면 근무일 12일이라 6회까지다.
    private static ScheduleRequest WishedOffTeam(int delegatesWithWishes)
    {
        var request = OneTeamJanuary(8, 4);
        var delegates = request.StaffMembers.Where(s => request.LeaderNightDelegates.Contains(s.Id)).ToList();
        foreach (var s in delegates)
        {
            s.MaxConsecutiveDays = 1;
        }

        // 희망 휴무는 겹치지 않게 흩어 놓아(날짜마다 1명) 다른 사전 점검이 걸리지 않게 한다.
        request.WantedRequests = [.. delegates.Take(delegatesWithWishes)
            .SelectMany((s, i) => Enumerable.Range(1, 31).Where(d => d % 3 != i % 3).Take(19)
                .Select(d => new WantedOffEntity { StaffMemberId = s.Id, Year = Year, Month = 1, Day = d }))];
        return request;
    }

    [Fact]
    public void PreValidate_TheTeamNightLimitCountsTheDelegatesWishedOffDays()
    {
        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(WishedOffTeam(0)).Issues, i => i.Contains("추가 밤 근무자 부족"));

        // 희망 휴무 19일인 두 사람은 6회씩이라 4명이 26회만 맡는다(27회 필요).
        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(WishedOffTeam(2)).Issues, i => i.Contains("추가 밤 근무자 부족"));
        Assert.Contains("최대 26회만 맡습니다", issue);
    }

    [Fact]
    public void PreValidate_TheTeamNightLimitUsesEachDelegatesOwnConsecutiveDayLimit()
    {
        // 희망 휴무 19일인 두 사람 중 한 사람만 연속 근무 4일(밤 묶음 3일)이면 그 사람은 7회, 다른 사람은 6회라 27회를 맡을 수 있어 막지 않는다.
        // 두 사람 모두 연속 1일이면 26회라 막는다(위 시험). 모두에게 같은 값을 쓰면 둘 중 하나가 틀린다.
        var request = WishedOffTeam(2);
        var wished = request.WantedRequests.Select(w => w.StaffMemberId).Distinct().OrderBy(id => id).ToList();
        request.StaffMembers.Single(s => s.Id == wished[0]).MaxConsecutiveDays = 4;

        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(request).Issues, i => i.Contains("추가 밤 근무자 부족"));
    }

    [Fact]
    public void PreValidate_ATeamTooSmallForTheNightsAsksOnlyForTheTeamCheck_NotForMoreDelegatesThanItHas()
    {
        // 4명 팀(리더 1명)의 1월: 리더가 아닌 사람이 3명인데 4명이 필요하다. 팀 점검이 이미 알리므로 더 선택하라는 안내는 하지 않는다.
        var request = OneTeamJanuary(4, 3);
        var issues = InfeasibilityDiagnostics.PreValidate(request).Issues;

        var team = Assert.Single(issues, i => i.StartsWith($"[{TeamNames[0]} {InfeasibilityDiagnostics.NightStaffShortTitle}]"));
        Assert.Contains("4명 이상", team);
        Assert.DoesNotContain(issues, i => i.StartsWith($"[{TeamNames[0]} 추가 밤 근무자 부족]"));
    }

    [Fact]
    public void PreValidate_TeamNightShortage_OmitsTheLeaderClauseWhenTheTeamHasNoLeader()
    {
        var request = OneTeamJanuary(4, 3);
        request.StaffMembers.Single(s => s.Role == NurseRole.Leader).Role = NurseRole.General;
        var team = Assert.Single(InfeasibilityDiagnostics.PreValidate(request).Issues, i => i.StartsWith($"[{TeamNames[0]} {InfeasibilityDiagnostics.NightStaffShortTitle}]"));

        Assert.DoesNotContain("리더 0명", team);
        Assert.Contains("31회를 모두 리더가 아닌 간호사가", team);
    }

    [Fact]
    public void Model_LeaderCannotContinueANightPairAfterTwoNightsAtMonthEnd()
    {
        // FirstLeaderNightDay가 4를 돌려주는 근거: 월말에 밤 근무가 2일 이어졌으면 1일 밤 근무(리더는 2일 묶음)는 연속 4일이라 불가능하고,
        // 1·2일 휴무 뒤 3일의 밤 근무는 사이에 근무일이 없어 불가능하다. 4일부터는 가능하다.
        var request = Request(2, 5, month: 2);
        request.Carryover = new() { [Leader] = CarryoverCalculator.Calculate(Leader, new Dictionary<int, string> { [30] = "N", [31] = "N" }, 31) };

        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, Leader, 1, "N N"));
        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, Leader, 3, "N N"));
        Assert.Equal(CpSolverStatus.Infeasible, Solve(request, 0, Leader, 3, "N"));
        AssertFeasible(Solve(request, 0, Leader, 1, "O O D N N"));
    }
}
