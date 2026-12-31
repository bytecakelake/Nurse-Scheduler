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

/// <summary>퇴사한 직원이 화면(근무표, 희망 휴무, 직원 목록)과 엑셀 입출력, 이월에서 어떻게 다뤄지는지.</summary>
public class StaffRetirementRosterTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"retire_roster_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public StaffRetirementRosterTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "retire.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Task Within(Task task, RosterViewModel? vm = null) => TestRosters.Within(task, vm);

    private static ScheduleResult Failed() => new() { Year = Year, Month = Month, ErrorMessage = "만들 수 없습니다." };

    private RosterViewModel NewVm(ControlledGenerator gen, int month = Month) =>
        new(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = month };

    private string NewPath() => Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");

    private StaffMemberEntity Staff(uint id) => _db.GetAllStaff().Single(s => s.Id == id);

    // ── 근무표 만들기 ───────────────────────────────────────────────────────

    [UiFact]
    public async Task Generate_SendsOnlyWhoWorksThatMonth_ToTheEngineWithCarryoverAndNightWorkers()
    {
        Assert.Null(_db.RetireStaff(3, Year, Month - 1)); // 4월까지 일했다.
        Assert.Null(_db.RetireStaff(4, Year, Month)); // 5월까지 일한다.
        Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "보충", Role = NurseRole.General, TeamId = 1 })); // 1팀이 넷이면 근무 횟수가 모자라 대화상자가 막는다.
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        var gen = new ControlledGenerator { Result = Failed() };
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm), vm);

        var request = gen.LastRequest!;
        Assert.DoesNotContain(request.StaffMembers, s => s.Id == 3);
        Assert.Contains(request.StaffMembers, s => s.Id == 4);
        Assert.Equal(10, request.StaffMembers.Count);
        Assert.DoesNotContain(3u, request.Carryover.Keys);
        Assert.Contains(4u, request.Carryover.Keys);
        Assert.DoesNotContain(3u, request.LeaderNightDelegates);
        Assert.Contains(4u, request.LeaderNightDelegates);
    }

    [UiFact]
    public async Task Generate_WithSomeoneWhoLeftInAnEarlierMonth_ReturnsAResultAndSavesIt()
    {
        var left = new StaffMemberEntity { TenureMonths = 24, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1 };
        Assert.Null(_db.AddStaff(left));
        Assert.Null(_db.RetireStaff(left.Id, Year, Month - 1));
        var vm = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.True(_db.HasSavedSchedule(Year, Month));
        Assert.DoesNotContain(_db.GetSavedSchedule(Year, Month), c => c.StaffMemberId == left.Id);
    }

    [UiFact]
    public async Task Generate_MinimumStaffCountsOnlyWhoWorks()
    {
        foreach (uint id in new uint[] { 2, 3, 4, 5, 7 }) // 열 명 중 다섯이 4월까지 일했다: 5명 < 팀 둘 × 3명
        {
            Assert.Null(_db.RetireStaff(id, Year, Month - 1));
        }

        var gen = new ControlledGenerator { Result = Failed() };
        var vm = NewVm(gen);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.False(setup.CanStart);
        Assert.Contains(setup.Checks, c => c.IsBlocking && c.Title == "직원이 모자랍니다" && c.Detail == "최소 6명 이상의 간호사가 필요합니다.");
        setup.Cancel();
        await Within(generation, vm);
        Assert.Equal(0, gen.Calls);
    }

    // 생성하기 대화상자가 보이는 팀별 필요 인원과 고를 사람.
    private static async Task<(GenerateDialogViewModel Setup, Task Generation)> OpenSetupAsync(RosterViewModel vm)
    {
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        return (await TestRosters.SetupDialogAsync(vm), generation);
    }

    [UiFact]
    public async Task ExtraNightStaffNeed_UsesTheLeadersOfTheSelectedMonth()
    {
        // 필요한 수는 팀의 리더가 아닌 직원 수까지만 센다. 1팀에 한 명을 더해 리더가 빠진 필요 수(5명)를 채울 수 있게 한다.
        Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "보충", Role = NurseRole.General, TeamId = 1 }));
        var vm = NewVm(new ControlledGenerator());
        var (setup, generation) = await OpenSetupAsync(vm);
        Assert.Equal([RosterMath.AdditionalNightStaffNeeded(31, 1), RosterMath.AdditionalNightStaffNeeded(31, 1)], setup.NightGroups.Select(g => g.Needed));
        setup.Cancel();
        await Within(generation, vm);

        Assert.Null(_db.RetireStaff(1, Year, Month - 1)); // 1팀 리더가 4월까지 일했다.
        vm.LoadStaffAndSetupMonth();
        (setup, generation) = await OpenSetupAsync(vm);
        Assert.Equal(RosterMath.AdditionalNightStaffNeeded(31, 0), setup.NightGroups[0].Needed);
        setup.Cancel();
        await Within(generation, vm);
    }

    [UiFact]
    public async Task ExtraNightStaffNeed_NeverAsksForMoreThanTheTeamHas()
    {
        // 1팀에서 리더가 아닌 두 명이 4월까지만 일하면 5월에는 리더 1명과 2명뿐이다. 필요한 수는 4명이지만 있는 2명보다 많이 고르라고 하지 않는다.
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        Assert.Null(_db.RetireStaff(4, Year, Month - 1));
        var vm = NewVm(new ControlledGenerator());
        var (setup, generation) = await OpenSetupAsync(vm);

        Assert.Equal(2, setup.NightGroups[0].Needed);
        setup.Cancel();
        await Within(generation, vm);
    }

    [UiFact]
    public async Task NightStaffChoices_FollowTheSelectedMonth_AndAreRemembered()
    {
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        var vm = NewVm(new ControlledGenerator());
        var (setup, generation) = await OpenSetupAsync(vm);
        Assert.DoesNotContain(setup.NightGroups.SelectMany(g => g.Members), m => m.StaffId == 3);
        setup.Cancel();
        await Within(generation, vm);

        vm.StepMonthCommand.Execute(-1);
        (setup, generation) = await OpenSetupAsync(vm);
        setup.NightGroups.SelectMany(g => g.Members).Single(m => m.StaffId == 3).IsSelected = false;
        setup.Cancel();
        await Within(generation, vm);

        vm.StepMonthCommand.Execute(1);
        vm.StepMonthCommand.Execute(-1);
        (setup, generation) = await OpenSetupAsync(vm);
        Assert.False(setup.NightGroups.SelectMany(g => g.Members).Single(m => m.StaffId == 3).IsSelected); // 달을 오가도 선택이 남는다.
        setup.Cancel();
        await Within(generation, vm);
    }

    [Fact]
    public void SavedRosterRowOfSomeoneWhoRetiredLater_StaysInTheGridWithItsWarning()
    {
        SaveMay();
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        var vm = NewVm(new ControlledGenerator());

        vm.LoadSavedSchedule();

        int row = Enumerable.Range(0, vm.Grid.RowCount).Single(i => vm.Grid.Row(i).Name == Staff(3).Name);
        Assert.All(Enumerable.Range(1, vm.Grid.DayCount), day => Assert.NotEmpty(vm.Grid.Code(row, day)));
        Assert.Contains(vm.ValidationWarnings, w => w.StaffMemberId == 3 && w.Message.Contains("퇴사한 직원"));
    }

    [UiFact]
    public async Task Generate_ThatMeetsARetirementEnteredWhileCalculating_IsDiscardedAndKeepsTheSavedRoster()
    {
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        var gen = new ControlledGenerator();
        gen.Hold();
        var vm = NewVm(gen);
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);

        Assert.Null(_db.RetireStaff(3, Year, Month)); // 5월에는 그대로 일하지만, 6월부터 빠지므로 다음 달 이어 가기 확인이 달라진다.
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.True(vm.HasError);
        Assert.Contains("직원 정보", vm.StatusMessage);
        Assert.False(_db.HasSavedSchedule(Year, Month));
    }

    // ── 저장된 근무표 ───────────────────────────────────────────────────────

    private void SaveMay() => _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);

    [Fact]
    public void SavedRoster_OfAMonthBeforeTheRetirement_ShowsAndExportsThePersonAsBefore()
    {
        SaveMay();
        Assert.Null(_db.RetireStaff(3, Year, Month)); // 5월까지 일했다.
        var vm = NewVm(new ControlledGenerator());

        vm.LoadSavedSchedule();

        Assert.Contains(vm.RosterRows, r => r.Staff.Id == 3);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == "퇴사한 직원");
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.IsHardViolation);

        string path = NewPath();
        vm.ExportScheduleToExcel(path);
        Assert.Contains(XlsxTestFile.ReadFirstSheet(path), row => row.Contains(Staff(3).Name));
    }

    [Fact]
    public void SavedRoster_OfAMonthAfterTheRetirement_KeepsTheRowAndWarnsByName()
    {
        SaveMay();
        Assert.Null(_db.RetireStaff(3, Year, Month - 1)); // 퇴사를 나중에 입력했다.
        var vm = NewVm(new ControlledGenerator());

        vm.LoadSavedSchedule();

        string name = Staff(3).Name;
        Assert.Contains(vm.RosterRows, r => r.Staff.Id == 3);
        var warning = Assert.Single(vm.ValidationWarnings, w => w.IsHardViolation);
        Assert.Equal(3u, warning.StaffMemberId);
        Assert.Contains(name, warning.Message);
        Assert.Contains("퇴사한 직원", warning.Message);
        Assert.Equal(1, vm.Panel.Count);
        Assert.Equal(3u, vm.Panel.Issues[0].Issue.StaffId);
        Assert.False(vm.HasError);

        string path = NewPath();
        vm.ExportScheduleToExcel(path);
        Assert.Contains(XlsxTestFile.ReadFirstSheet(path), row => row.Contains(name)); // 줄을 조용히 빼지 않는다.
    }

    [Fact]
    public void SavedRoster_OfAMonthAfterTheRetirement_DoesNotCrashWhenThePersonHasNoRowAtAll()
    {
        SaveMay();
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments.Where(p => p.Key != 3).ToDictionary(p => p.Key, p => p.Value));
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        var vm = NewVm(new ControlledGenerator());

        vm.LoadSavedSchedule();

        Assert.DoesNotContain(vm.RosterRows, r => r.Staff.Id == 3);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == "퇴사한 직원");
    }

    // ── 엑셀 ────────────────────────────────────────────────────────────────

    private static StaffMemberEntity Nurse(uint id, string name, int team = 1, int? last = null) =>
        new() { TenureMonths = 24, Id = id, Name = name, Role = NurseRole.General, TeamId = team, TeamDisplayName = $"{team}팀", LastWorkMonth = last };

    private static Dictionary<uint, Dictionary<int, string>> Roster(params uint[] ids) =>
        ids.ToDictionary(id => id, id => Enumerable.Range(1, 30).ToDictionary(d => d, d => d % 2 == 0 ? ShiftCodes.Day : ShiftCodes.Off));

    [Fact]
    public void Export_IncludesWhoWorksThatMonth_AndWhoHasARowInTheRoster_ButNobodyElse()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "가"), Nurse(2, "나", last: 202606), Nurse(3, "다", last: 202604) };
        var service = new RosterExcelService();

        string withRow = NewPath();
        service.ExportScheduleToExcel(withRow, 2026, 6, staff, Roster(1, 2, 3));
        var names = XlsxTestFile.ReadFirstSheet(withRow).Select(r => r[1]).ToList();
        Assert.Contains("가", names);
        Assert.Contains("나", names);
        Assert.Contains("다", names); // 6월 근무표에 줄이 남아 있다.

        string withoutRow = NewPath();
        service.ExportScheduleToExcel(withoutRow, 2026, 6, staff, Roster(1, 2));
        names = XlsxTestFile.ReadFirstSheet(withoutRow).Select(r => r[1]).ToList();
        Assert.DoesNotContain("다", names);
    }

    [Fact]
    public void Import_OfAnOldMonth_StillMatchesWhoRetiredSince_ButNotForLaterMonths()
    {
        var before = new List<StaffMemberEntity> { Nurse(1, "가"), Nurse(2, "나"), Nurse(3, "다") };
        var service = new RosterExcelService();
        string file = NewPath();
        service.ExportScheduleToExcel(file, 2026, 6, before, Roster(1, 2, 3));
        var now = new List<StaffMemberEntity> { Nurse(1, "가"), Nurse(2, "나"), Nurse(3, "다", last: 202606) }; // 그 뒤에 6월까지로 퇴사 처리

        var june = service.ImportScheduleFromExcel(file, 2026, 6, now);
        Assert.Equal([1u, 2u, 3u], june.Assignments.Keys.Order());
        Assert.Empty(june.UnmatchedRows);

        var laterFile = NewPath();
        service.ExportScheduleToExcel(laterFile, 2026, 9, before, Roster(1, 2, 3).ToDictionary(p => p.Key, p => p.Value.Take(30).ToDictionary(x => x.Key, x => x.Value)));
        var september = service.ImportScheduleFromExcel(laterFile, 2026, 9, now);
        Assert.Equal([1u, 2u], september.Assignments.Keys.Order());
        var unmatched = Assert.Single(september.UnmatchedRows);
        Assert.Contains("다", unmatched);
        Assert.Empty(september.MissingStaff);
    }

    [Fact]
    public void Import_WithTwoPeopleOfTheSameName_NeverGivesTheRetiredOnesRowToTheOther()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "김간호", last: 202605), Nurse(2, "나"), Nurse(3, "김간호") };
        var service = new RosterExcelService();
        string file = NewPath();
        var roster = new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = Enumerable.Range(1, 30).ToDictionary(d => d, _ => ShiftCodes.Night),
            [2] = Enumerable.Range(1, 30).ToDictionary(d => d, _ => ShiftCodes.Off),
            [3] = Enumerable.Range(1, 30).ToDictionary(d => d, _ => ShiftCodes.Day),
        };
        service.ExportScheduleToExcel(file, 2026, 6, staff.Select(s => { s.LastWorkMonth = null; return s; }).ToList(), roster);
        staff[0].LastWorkMonth = 202605; // 6월 파일을 읽을 때는 이미 퇴사한 달이다.

        var result = service.ImportScheduleFromExcel(file, 2026, 6, staff);

        Assert.Equal([2u, 3u], result.Assignments.Keys.Order());
        Assert.All(result.Assignments[3].Values, code => Assert.Equal(ShiftCodes.Day, code)); // 3번은 자기 행의 근무를 받는다.
        Assert.Empty(result.DuplicateRows);
        Assert.Single(result.UnmatchedRows);
    }

    [Fact]
    public void Import_OfARetiredOnesRowWithTheOldName_NeverGoesToTheActivePersonWithThatName()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "김간호"), Nurse(2, "나"), Nurse(3, "김간호") };
        var service = new RosterExcelService();
        string file = NewPath();
        var roster = new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Night),
            [2] = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Day),
            [3] = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off),
        };
        service.ExportScheduleToExcel(file, 2026, 7, staff, roster);
        staff[0].Name = "박간호";
        staff[0].LastWorkMonth = 202607; // 7월까지 일하고 퇴사한 뒤에 이름을 고쳤다. 파일에는 옛 이름이 남아 있다.

        var august = service.ImportScheduleFromExcel(file, 2026, 8, staff); // 7월과 8월은 모두 31일이다.

        Assert.Equal([2u, 3u], august.Assignments.Keys.Order());
        Assert.All(august.Assignments[2].Values, code => Assert.Equal(ShiftCodes.Day, code));
        Assert.All(august.Assignments[3].Values, code => Assert.Equal(ShiftCodes.Off, code)); // 3번은 자기 행의 근무를 받는다.
        Assert.Empty(august.DuplicateRows);
        Assert.Empty(august.UnmatchedRows);
        var conflict = Assert.Single(august.ConflictRows); // ID는 퇴사한 직원을, 이름은 일하는 다른 직원을 가리키므로 둘 다 알린다.
        Assert.Contains("김간호", conflict);
        Assert.Contains("ID 1: 박간호", conflict);
    }

    [Fact]
    public void Import_RetiredIdWithTheNameOfAnActivePerson_IsAConflictAndDistrustsIdOnlyRows()
    {
        // 1번은 이 달 전에 퇴사했고, 2번은 일한다. 파일의 첫 행은 1번의 ID에 2번의 이름을 쓰고, 이름 없는 행은 4번의 ID만 쓴다(4번의 이름은 파일에 없다).
        var staff = new List<StaffMemberEntity> { Nurse(1, "옛직원", last: 202606), Nurse(2, "나"), Nurse(3, "다"), Nurse(4, "라") };
        string file = NewPath();
        List<string?> Row(string id, string name, string code) =>
            [id, name, .. Enumerable.Range(1, 31).Select(_ => code)];
        XlsxTestFile.WriteSimpleSheet(file,
        [
            ["ID", "이름", .. Enumerable.Range(1, 31).Select(d => $"{d}일")],
            Row("1", "나", ShiftCodes.Day),
            Row("4", "", ShiftCodes.Night),
            Row("", "다", ShiftCodes.Evening),
        ]);

        var result = new RosterExcelService().ImportScheduleFromExcel(file, 2026, 7, staff);

        Assert.Equal([3u], result.Assignments.Keys); // 4번의 이름 없는 행은 믿을 수 없는 ID라 받지 않는다.
        Assert.All(result.Assignments[3].Values, code => Assert.Equal(ShiftCodes.Evening, code));
        Assert.Equal(2, result.ConflictRows.Count);
        Assert.Contains(result.ConflictRows, row => row.Contains("엑셀 2행") && row.Contains("나") && row.Contains("ID 1: 옛직원"));
        Assert.Contains(result.ConflictRows, row => row.Contains("엑셀 3행") && row.Contains("ID 4: 라"));
        Assert.Empty(result.UnmatchedRows);
    }

    [Fact]
    public void Import_OfAWorkbookWithOnlyAnIdNameConflict_RefusesAndShowsBothNames()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "옛직원", last: 202606), Nurse(2, "나") };
        string file = NewPath();
        XlsxTestFile.WriteSimpleSheet(file,
        [
            ["ID", "이름", .. Enumerable.Range(1, 31).Select(d => $"{d}일")],
            ["1", "나", .. Enumerable.Range(1, 31).Select(_ => ShiftCodes.Day)],
        ]);

        var error = Assert.Throws<RosterImportException>(() => new RosterExcelService().ImportScheduleFromExcel(file, 2026, 7, staff)).Error;

        Assert.Equal(NurseScheduler.Services.Errors.FileErrors.ImportNoMatchingStaffCode, error.Code);
        string text = NurseScheduler.ViewModels.Errors.FileErrorTexts.Describe(error)!;
        Assert.Contains("나(ID 1: 옛직원", text); // 파일의 이름과 ID가 가리키는 이름을 모두 알린다.
        Assert.DoesNotContain("옛직원", string.Join(' ', error.Log.Values)); // 로그에는 이름을 남기지 않는다.
    }

    [UiFact]
    public async Task Import_OfAnOldMonthThroughTheScreen_SavesTheRetiredPersonsRow()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen, Month - 1);
        var all = _db.GetAllStaff();
        string file = NewPath();
        var roster = all.ToDictionary(s => s.Id, s => Enumerable.Range(1, 30).ToDictionary(d => d, _ => ShiftCodes.Off));
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month - 1, all, roster);
        Assert.Null(_db.RetireStaff(3, Year, Month - 1)); // 4월까지 일하고 그만둔 직원
        vm.LoadStaffAndSetupMonth();

        await Within(TestRosters.ImportAsync(vm, file, accept: true), vm);

        Assert.Contains(_db.GetSavedSchedule(Year, Month - 1), c => c.StaffMemberId == 3);
        Assert.Contains(vm.RosterRows, r => r.Staff.Id == 3);
    }

    [UiFact]
    public async Task Import_ThroughTheScreen_GivesTheRetiredPersonsRowToNobodyWithTheSameName()
    {
        var successor = new StaffMemberEntity { TenureMonths = 24, Name = _db.GetAllStaff().Single(s => s.Id == 2).Name, Role = NurseRole.General, TeamId = 1 };
        Assert.Null(_db.AddStaff(successor));
        var all = _db.GetAllStaff();
        string file = NewPath();
        var roster = all.ToDictionary(s => s.Id, s => Enumerable.Range(1, 30).ToDictionary(d => d, _ => s.Id == 2 ? ShiftCodes.Night : ShiftCodes.Day));
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month + 1, all, roster);
        Assert.Null(_db.RetireStaff(2, Year, Month)); // 5월까지 일하고 그만둔 직원. 파일에서는 이 직원의 줄이 먼저 나온다.
        var vm = NewVm(new ControlledGenerator(), Month + 1);

        await Within(TestRosters.ImportAsync(vm, file, accept: true), vm);

        var saved = _db.GetSavedSchedule(Year, Month + 1);
        Assert.DoesNotContain(saved, c => c.StaffMemberId == 2);
        Assert.All(saved.Where(c => c.StaffMemberId == successor.Id), c => Assert.Equal(ShiftCodes.Day, c.ShiftCode));
        Assert.Equal(all.Count - 1, saved.Select(c => c.StaffMemberId).Distinct().Count());
    }

    // 이미 퇴사한 직원이 있어도 가져오기 도중 직원이 바뀐 것으로 보지 않는다.
    [UiFact]
    public async Task Import_WithSomeoneWhoAlreadyLeft_IsNotTakenForAChangeOfStaff()
    {
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        var vm = NewVm(new ControlledGenerator());
        string file = NewPath();
        var working = _db.GetStaffWorkingIn(Year, Month);
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month, working, working.ToDictionary(s => s.Id, s => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off)));

        await Within(TestRosters.ImportAsync(vm, file, accept: true), vm);

        Assert.True(_db.HasSavedSchedule(Year, Month));
        Assert.DoesNotContain(vm.RosterRows, r => r.Staff.Id == 3);
        Assert.False(vm.HasError);
    }

    // ── 이월 ────────────────────────────────────────────────────────────────

    [Fact]
    public void Carryover_IsComputedForTheStaffGiven_SoSomeoneWhoLeftIsNotCarried()
    {
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        var working = _db.GetStaffWorkingIn(Year, Month);
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));

        var carry = _db.GetCarryover(Year, Month, _db.GetStaffWorkingIn(Year, Month));

        Assert.Equal(working.Count - 1, carry.Count);
        Assert.DoesNotContain(3u, carry.Keys);
    }

    // ── 희망 휴무 화면 ──────────────────────────────────────────────────────

    [Fact]
    public void WantedOffPage_ListsOnlyWhoWorksThatMonth_AndKeepsTheRetiredPersonsRequests()
    {
        _db.SetWantedOff(3, Year, Month, 4);
        _db.SetWantedOff(2, Year, Month, 5);
        Assert.Null(_db.RetireStaff(3, Year, Month - 1));
        var vm = new WantedOffViewModel(_db, new ShiftColorsViewModel(_db), new SettingsViewModel(_db)) { SelectedYear = Year, SelectedMonth = Month };

        vm.LoadMonth();

        Assert.DoesNotContain(vm.WantedOffRows, r => r.Staff.Id == 3);
        Assert.Equal(9, vm.WantedOffRows.Count);
        Assert.Equal(1, vm.Grid.Footer(5)); // 보이지 않는 직원의 희망 휴무는 세지 않는다.
        Assert.Equal(0, vm.Grid.Footer(4));
        Assert.Equal(2, _db.GetWantedOffs(Year, Month).Count); // 지우지 않고 남긴다.

        vm.SelectedMonth = Month - 1;
        Assert.Contains(vm.WantedOffRows, r => r.Staff.Id == 3);
    }

    // ── 직원 관리 화면 ──────────────────────────────────────────────────────

    [UiFact]
    public async Task StaffPage_RetireUndoAndList_WorkTogether()
    {
        var prompt = new PromptViewModel();
        var vm = new StaffManagementViewModel(_db, prompt);
        var target = vm.Rows.Select(r => r.Staff).First(s => s.Role == NurseRole.General);
        int active = vm.Rows.Count;

        Assert.True(vm.RetireStaff(target, 2027, 3));
        Assert.Equal(active - 1, vm.Rows.Count); // 기본은 재직 중인 직원만 보인다.
        vm.ShowRetired = true;
        var retired = Assert.Single(vm.Rows, r => r.IsRetired);
        Assert.Equal("2027년 3월", retired.Staff.LastWorkMonthLabel);
        Assert.Equal("퇴사 · 2027년 3월까지", retired.LastColumn);
        Assert.Equal(active, vm.Rows.Count);
        Assert.True(vm.Rows.Last().IsRetired); // 퇴사한 직원은 재직 중인 직원 뒤에 나온다.

        Assert.True(vm.ReinstateStaff(retired.Staff));
        Assert.DoesNotContain(vm.Rows, r => r.IsRetired);

        // 재직 중인 직원은 묻지도 않고 삭제하지 못한다.
        await Within(vm.DeleteStaffCommand.ExecuteAsync(vm.Rows.First().Staff));
        Assert.IsNotType<DeleteStaffDialogViewModel>(prompt.Host.Current);
        Assert.Contains("재직 중이라 삭제할 수 없습니다", Assert.IsType<NoticeDialogViewModel>(prompt.Host.Current).Message);
        Assert.Equal(active, _db.GetAllStaff().Count);
    }

    [UiFact]
    public async Task StaffPage_SavingTheEditFormAfterRetiring_KeepsTheRetirement()
    {
        var vm = new StaffManagementViewModel(_db, new PromptViewModel());
        var target = vm.Rows.Select(r => r.Staff).First(s => s.Id == 3);
        await vm.PickCommand.ExecuteAsync(vm.Rows.First(r => r.Staff.Id == 3));

        Assert.True(vm.RetireStaff(target, 2026, 12));
        Assert.True(vm.IsFormOpen); // 퇴사 처리가 입력 중인 양식을 닫지는 않는다.
        vm.NameInput = "고친이름";
        vm.SaveStaffCommand.Execute(null);

        var stored = Staff(3);
        Assert.Equal("고친이름", stored.Name);
        Assert.Equal(202612, stored.LastWorkMonth);
    }

    [UiFact]
    public async Task StaffPage_SavingTheEditFormAfterReinstating_KeepsThePersonWorking()
    {
        Assert.Null(_db.RetireStaff(3, Year, Month));
        var vm = new StaffManagementViewModel(_db, new PromptViewModel()) { ShowRetired = true };
        var target = vm.Rows.Select(r => r.Staff).First(s => s.Id == 3);

        Assert.True(vm.ReinstateStaff(target));
        await vm.PickCommand.ExecuteAsync(vm.Rows.First(r => r.Staff.Id == 3));
        vm.NameInput = "고친이름";
        vm.SaveStaffCommand.Execute(null);

        var stored = Staff(3);
        Assert.Equal("고친이름", stored.Name);
        Assert.Null(stored.LastWorkMonth);
    }

    [UiFact]
    public async Task StaffPage_DeleteQuestion_SaysHowManySavedMonthsLoseThePerson()
    {
        var prompt = new PromptViewModel();
        var vm = new StaffManagementViewModel(_db, prompt) { ShowRetired = true };
        Assert.Null(_db.RetireStaff(3, Year, Month));
        Assert.Null(_db.RetireStaff(4, Year, Month));
        _db.ReplaceSavedSchedule(Year, Month, new() { [3] = new() { [1] = ShiftCodes.Day } });
        vm.LoadStaffList();

        var withRecords = vm.DeleteStaffCommand.ExecuteAsync(vm.Rows.First(r => r.Staff.Id == 3).Staff);
        Assert.Contains("저장된 근무표 1개에서", ((DeleteStaffDialogViewModel)prompt.Host.Current!).Warning);
        prompt.Host.Current!.Cancel();
        await Within(withRecords);

        var without = vm.DeleteStaffCommand.ExecuteAsync(vm.Rows.First(r => r.Staff.Id == 4).Staff);
        Assert.Contains("저장된 근무표에는 이 직원이 없습니다", ((DeleteStaffDialogViewModel)prompt.Host.Current!).Warning);
        Assert.DoesNotContain("개에서", ((DeleteStaffDialogViewModel)prompt.Host.Current!).Warning);
        prompt.Host.Current!.Cancel();
        await Within(without);
    }

    [Fact]
    public void StaffPage_RetireWithAnInvalidMonth_ShowsTheErrorAndChangesNothing()
    {
        var prompt = new PromptViewModel();
        var vm = new StaffManagementViewModel(_db, prompt);
        var target = vm.Rows.First().Staff;

        Assert.False(vm.RetireStaff(target, 2026, 13));

        Assert.Contains("마지막 근무 달로 정할 수 없습니다", Assert.IsType<NoticeDialogViewModel>(prompt.Host.Current).Message);
        Assert.Null(Staff(target.Id).LastWorkMonth);
    }

    [Fact]
    public void StaffPage_RetireDialog_WarnsHowManySavedRostersStillHoldThePersonAfterTheChosenMonth()
    {
        SaveMay();
        var vm = new StaffManagementViewModel(_db, new PromptViewModel());
        var target = vm.Rows.First(r => r.Staff.Id == 3).Staff;
        var dialog = new RetireDialogViewModel(target.Name, Year, Month, _db.GetSavedMonthsOf(target.Id));

        Assert.False(dialog.HasLaterText); // 5월까지 근무하면 5월 근무표는 맞다.

        dialog.Selected = dialog.Months.First(m => m.Year == Year && m.Month == 1);

        Assert.Equal("1개 달의 저장된 근무표에는 이 직원이 남아 있어, 그 근무표를 열면 확인할 내용으로 알려 줍니다.", dialog.LaterText);
    }

    [Fact]
    public void StaffPage_TwoPeopleWithTheSameName_AreRetiredAndDeletedIndependently()
    {
        _db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "동명이인", Role = NurseRole.General, TeamId = 1 });
        _db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "동명이인", Role = NurseRole.General, TeamId = 1 });
        var vm = new StaffManagementViewModel(_db, new PromptViewModel());
        var twins = vm.Rows.Select(r => r.Staff).Where(s => s.Name == "동명이인").ToList();

        Assert.True(vm.RetireStaff(twins[0], 2026, 1));

        Assert.Null(Staff(twins[1].Id).LastWorkMonth);
        Assert.Equal(202601, Staff(twins[0].Id).LastWorkMonth);
        Assert.Equal("staff.delete-active", StaffErrorsCode(_db.DeleteStaff(twins[1].Id)));
        Assert.Null(_db.DeleteStaff(twins[0].Id));
        Assert.Single(_db.GetAllStaff(), s => s.Name == "동명이인");
    }

    private static string? StaffErrorsCode(NurseScheduler.Services.Errors.AppError? error) => error?.Code;
}
