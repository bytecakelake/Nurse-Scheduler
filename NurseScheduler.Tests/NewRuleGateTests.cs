using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 새로 만드는 근무표는 저장하기 전 검사(`Verify`, 앱의 만들기 결과 검사)가 언제나 새 규칙(Current)으로 본다.
/// 2.0.0 규칙(Legacy)으로는 통과하지만 새 규칙으로는 어기는 근무표를 만들어 두 검사가 모두 거절하는지 본다.
/// </summary>
public class NewRuleGateTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"rule_gate_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public NewRuleGateTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "gate.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static int Hard(int year, int month, IReadOnlyList<StaffMemberEntity> staff, Dictionary<uint, Dictionary<int, string>> a, RosterRuleSet rules) =>
        RosterValidator.ValidateRoster(year, month, staff, a, rules, [], staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            new Dictionary<uint, PreviousMonthCarryover>()).Count(w => w.IsHardViolation);

    /// <summary>규칙을 지키는 근무표에서 같은 팀 두 사람의 하루 근무를 맞바꿔, 2.0.0 규칙으로는 어기는 것이 없고 새 규칙으로만 어기는 근무표를 찾는다.</summary>
    internal static Dictionary<uint, Dictionary<int, string>> LegacyOnlyValid(int year, int month, IReadOnlyList<StaffMemberEntity> staff, Dictionary<uint, Dictionary<int, string>> solved)
    {
        int days = DateTime.DaysInMonth(year, month);
        foreach (var a in staff.Where(s => s.Role != NurseRole.Leader))
        {
            foreach (var b in staff.Where(s => s.Role != NurseRole.Leader && s.Id > a.Id && s.TeamId == a.TeamId))
            {
                for (int d = 1; d <= days; d++)
                {
                    var copy = solved.ToDictionary(p => p.Key, p => new Dictionary<int, string>(p.Value));
                    (copy[a.Id][d], copy[b.Id][d]) = (copy[b.Id][d], copy[a.Id][d]);
                    if (Hard(year, month, staff, copy, RosterRuleSet.Legacy) == 0 && Hard(year, month, staff, copy, RosterRuleSet.Current) > 0)
                    {
                        return copy;
                    }
                }
            }
        }

        throw new InvalidOperationException("2.0.0 규칙으로만 통과하는 근무표를 찾지 못했습니다.");
    }

    private ScheduleResult BreakingResult()
    {
        var solved = TestRosters.Solved(Month);
        return new ScheduleResult { Year = Year, Month = Month, IsFeasible = true, Assignments = LegacyOnlyValid(Year, Month, _db.GetAllStaff(), solved.Assignments) };
    }

    [Fact]
    public void Verify_RejectsARosterThatOnlyTheNewRulesBreak()
    {
        var staff = _db.GetAllStaff();
        var result = BreakingResult();
        var request = new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = staff,
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        };

        var verified = CpSatSchedulerEngine.Verify(result, request);

        Assert.False(verified.IsFeasible);
        Assert.NotNull(verified.Error);
    }

    [UiFact]
    public async Task AppGenerate_RefusesARosterThatOnlyTheNewRulesBreak_AndSavesNothing()
    {
        var gen = new ControlledGenerator { Result = BreakingResult() };
        var vm = new RosterViewModel(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = Month };

        await TestRosters.Within(TestRosters.GenerateAsync(vm), vm);

        Assert.True(vm.HasError);
        Assert.False(_db.HasSavedSchedule(Year, Month));
    }

    [UiFact]
    public async Task RunningDialog_SpreadUsesTheActualNightWorkerSelection_LikeTheEnginesStopCheck()
    {
        // 중간 결과: 같은 근속의 일반 직원 2번이 밤 7회, 3번은 0회. 선택한 추가 밤 근무자 기준으로 7회 차이다(저장된 근무표 기준이면 0회).
        var intermediate = TestRosters.Solved(Month).Assignments.ToDictionary(p => p.Key, p => p.Value.ToDictionary(d => d.Key, _ => ShiftCodes.Off));
        foreach (int d in new[] { 1, 2, 3, 6, 7, 8, 11 })
        {
            intermediate[2][d] = ShiftCodes.Night;
        }

        var gen = new ControlledGenerator { Result = TestRosters.Solved(Month), Intermediate = intermediate };
        gen.HoldUntilStopped();
        var vm = new RosterViewModel(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = Month };

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        var running = await TestRosters.RunningDialogAsync(vm);
        await TestRosters.WaitUntil(() => running.HasRoster, vm.Dialog);

        Assert.Contains("근무 횟수 차이 최대 7회", running.Best);
        Assert.Equal(0, RosterIssueFinder.MaxSpread(Year, Month, _db.GetAllStaff(), _db.GetTeams(), intermediate));

        running.Buttons[1].Invoke();
        await TestRosters.Within(TestRosters.FinishAsync(vm, generation), vm);
    }
}
