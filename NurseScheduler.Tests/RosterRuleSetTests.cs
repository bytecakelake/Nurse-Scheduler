using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 2.1.0이 더한 하드 제약(밤 근무 묶음 사이 근무일, 밤 근무 월 7회, 근속 순서)은 2.1.0 이후에 만들거나 불러온 근무표에만 적용하고,
/// 2.0.0이 저장한 근무표(옛 지문이나 부가 정보 없음)는 2.0.0 규칙으로만 검사하는지.
/// </summary>
public class RosterRuleSetTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"rule_set_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public RosterRuleSetTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "rules.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // 직원 2의 N O O N 과 밤 8회: 1일 N, 4~6일 N, 9~11일 N, 14일 N(묶음 사이에 휴무만 있다). 나머지는 모두 휴무.
    private static Dictionary<uint, Dictionary<int, string>> BreakingRoster()
    {
        int[] nights = [1, 4, 5, 6, 9, 10, 11, 14];
        return Enumerable.Range(1, 10).ToDictionary(
            id => (uint)id,
            id => Enumerable.Range(1, 31).ToDictionary(d => d, d => id == 2 && nights.Contains(d) ? ShiftCodes.Night : ShiftCodes.Off));
    }

    private static readonly string[] NewRules = [RosterValidator.NightGapRule, RosterValidator.NightCapRule];

    private SavedRosterInfoEntity? Info(string kind) => kind switch
    {
        "none" => null,
        "legacy" => new SavedRosterInfoEntity { MadeOn = "2026-04-20", Fingerprint = "0123456789abcdef" },
        _ => new SavedRosterInfoEntity { MadeOn = "2026-04-20", Fingerprint = RosterFingerprint.Compute(Year, Month, _db.GetAllStaff(), _db.GetTeams()) },
    };

    [Theory]
    [InlineData("none")]
    [InlineData("legacy")]
    public void RuleSet_IsLegacyWithoutTheCurrentFingerprintPrefix(string kind) =>
        Assert.Equal(RosterRuleSet.Legacy, RosterRuleSets.For(Info(kind)));

    [Fact]
    public void RuleSet_IsCurrentWithTheCurrentFingerprintPrefix() =>
        Assert.Equal(RosterRuleSet.Current, RosterRuleSets.For(Info("v2")));

    [Fact]
    public void Validator_LegacyRules_SkipTheThreeNewRules_ButKeepTheOthers()
    {
        var staff = _db.GetAllStaff();
        var roster = BreakingRoster();
        // 근속 순서 위반도 함께 만든다: 직원 3(근속 24개월)이 밤을 하지 않고, 근속이 더 짧은 직원 4(10개월)가 밤 1회를 하면 직원 2(24개월, 밤 8회)가 더 짧은 사람보다 많다.
        staff.Single(s => s.Id == 4).TenureMonths = 10;
        roster[4][20] = ShiftCodes.Night;

        var current = RosterValidator.ValidateRoster(Year, Month, staff, roster, savedRoster: true, rules: RosterRuleSet.Current);
        var legacy = RosterValidator.ValidateRoster(Year, Month, staff, roster, savedRoster: true, rules: RosterRuleSet.Legacy);

        foreach (string rule in new[] { RosterValidator.NightGapRule, RosterValidator.NightCapRule, RosterValidator.TenureOrderRule })
        {
            Assert.Contains(current, w => w.RuleName == rule);
            Assert.DoesNotContain(legacy, w => w.RuleName == rule);
        }

        // 2.0.0에도 있던 규칙은 그대로 본다(휴무가 모자란 사람과 날마다 모자란 근무).
        Assert.Contains(legacy, w => w.IsHardViolation);
        Assert.Equal(
            current.Where(w => !(w.RuleName is RosterValidator.NightGapRule or RosterValidator.NightCapRule or RosterValidator.TenureOrderRule)).Select(w => w.Message),
            legacy.Select(w => w.Message));
    }

    private RosterViewModel ShowSaved(SavedRosterInfoEntity? info)
    {
        _db.ReplaceSavedSchedule(Year, Month, BreakingRoster(), info);
        var vm = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };
        vm.LoadSavedSchedule();
        Assert.True(vm.HasRoster);
        return vm;
    }

    [UiTheory]
    [InlineData("none", false)] // 2.0.0이 저장한 근무표(부가 정보 없음)
    [InlineData("legacy", false)] // 2.0.0이 저장한 근무표(접두사 없는 지문)
    [InlineData("v2", true)] // 2.1.0 이후에 만든 근무표
    public void SavedRoster_ShowsTheNewRuleWarningsOnlyForARosterMadeBy210OrLater(string kind, bool shown)
    {
        var vm = ShowSaved(Info(kind));

        foreach (string rule in NewRules)
        {
            Assert.Equal(shown, vm.ValidationWarnings.Any(w => w.RuleName == rule));
        }

        Assert.Equal(shown, vm.Panel.Issues.Any(i => i.Text.Contains("밤(N) 근무가 8회")));
    }

    [UiFact]
    public async Task ImportingTheSameRosterIn210_ChecksItWithTheNewRules()
    {
        // 2.0.0이 저장한 근무표를 엑셀로 내보낸 파일이라도 2.1.0에서 불러오면 새 근무표라 새 규칙으로 검사한다.
        _db.ReplaceSavedSchedule(Year, Month - 1, BreakingRoster().ToDictionary(p => p.Key, p => p.Value.Where(d => d.Key <= 30).ToDictionary(d => d.Key, d => d.Value)), Info("legacy"));
        var legacyShown = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month - 1 };
        legacyShown.LoadSavedSchedule();
        Assert.DoesNotContain(legacyShown.ValidationWarnings, w => NewRules.Contains(w.RuleName));
        string file = Path.Combine(_directory, "legacy.xlsx");
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month, _db.GetAllStaff(), BreakingRoster());

        var vm = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };
        await TestRosters.Within(TestRosters.ImportAsync(vm, file, accept: true), vm);

        Assert.Equal(RosterRuleSet.Current, RosterRuleSets.For(_db.GetSavedRosterInfo(Year, Month)));
        foreach (string rule in NewRules)
        {
            Assert.Contains(vm.ValidationWarnings, w => w.RuleName == rule);
        }
    }
}
