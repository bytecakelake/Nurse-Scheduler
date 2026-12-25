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
using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>지운 팀이 화면(근무표, 직원 화면)과 엑셀에서 어떻게 다뤄지는지: 지난 근무표는 그 팀의 이름과 직원을 그대로 보이고, 새 근무표와 선택에서는 빠진다.</summary>
public class TeamDeletionRosterTests : IDisposable
{
    private const int Year = 2026;
    private const int February = 2;
    private const int March = 3;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"team_deletion_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public TeamDeletionRosterTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "teams.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Task Within(Task task, RosterViewModel? vm = null) => TestRosters.Within(task, vm);

    private string NewPath() => Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");

    private RosterViewModel NewVm(ControlledGenerator gen, int month) =>
        new(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = month };

    // 팀 3 "내과"를 만들고 직원 다섯(리더, 신규, 일반 셋)을 넣는다. 직원 번호는 11~15다.
    private TeamEntity AddThirdTeam(string name = "내과")
    {
        Assert.Null(_db.AddTeam(name));
        var team = _db.GetTeams().Last();
        for (int k = 0; k < 5; k++)
        {
            var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
            Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = $"{name}직원{k}", Role = role, TeamId = team.Id }));
        }

        return team;
    }

    // 2월에 세 팀이 모두 일한 근무표를 저장한다. 풀이 경로에 기대지 않고 규칙을 지키는지만 본다.
    private void SaveFebruaryRoster()
    {
        var staff = _db.GetStaffWorkingIn(Year, February);
        var result = new CpSatSchedulerEngine().GenerateSchedule(new ScheduleRequest
        {
            Year = Year,
            Month = February,
            StaffMembers = staff,
            Teams = _db.GetTeams(),
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Carryover = _db.GetCarryover(Year, February, staff),
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05 },
        });
        Assert.True(result.IsFeasible, result.ErrorMessage);
        _db.ReplaceSavedSchedule(Year, February, result.Assignments);
    }

    // 2월까지 일하고 그만둔 팀 3의 직원을 모두 퇴사 처리한 뒤 팀을 지운다.
    private void RetireThirdTeamAfterFebruaryAndDeleteIt(TeamEntity team)
    {
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == team.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, February));
        }

        Assert.Null(_db.DeleteTeam(team.Id));
    }

    // ── 지난 근무표 ────────────────────────────────────────────────────────

    [Fact]
    public void PastRoster_OfADeletedTeam_ShowsItsNameAndPeopleOnScreenAndInExcel_AndIsValidatedAsBefore()
    {
        var team = AddThirdTeam();
        SaveFebruaryRoster();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var vm = NewVm(new ControlledGenerator(), February);

        vm.LoadSavedSchedule();

        Assert.Equal(15, vm.RosterRows.Count);
        Assert.Equal(5, vm.RosterRows.Count(r => r.Staff.TeamId == team.Id && r.Staff.TeamDisplayName == "내과"));
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.IsHardViolation);

        string path = NewPath();
        vm.ExportScheduleToExcel(path);
        var rows = XlsxTestFile.ReadFirstSheet(path);
        Assert.Equal(5, rows.Count(r => r.Count > 2 && r[2] == "내과")); // 팀 열
    }

    [Fact]
    public void PastRoster_StillBreaksARuleOfTheDeletedTeam_WhenOneDayIsMissing()
    {
        var team = AddThirdTeam();
        SaveFebruaryRoster();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var saved = _db.GetSavedSchedule(Year, February).Where(c => c.Day == 5 && c.ShiftCode == ShiftCodes.Night)
            .Single(c => _db.GetAllStaff().Single(s => s.Id == c.StaffMemberId).TeamId == team.Id);
        var roster = _db.GetSavedSchedule(Year, February).GroupBy(c => c.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.StaffMemberId == saved.StaffMemberId && c.Day == 5 ? ShiftCodes.Off : c.ShiftCode));
        _db.ReplaceSavedSchedule(Year, February, roster);
        var vm = NewVm(new ControlledGenerator(), February);

        vm.LoadSavedSchedule();

        var warning = Assert.Single(vm.ValidationWarnings, w => w.RuleName == "팀 일일 근무 인원");
        Assert.Contains("5일 내과 근무 인원이 맞지 않습니다", warning.Message);
    }

    [Fact]
    public void ExcelExport_OfTwoTeamsWithTheSameName_KeepsEachPersonOnTheirOwnRow()
    {
        var old = AddThirdTeam();
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == old.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, February));
        }

        Assert.Null(_db.DeleteTeam(old.Id));
        Assert.Null(_db.AddTeam("내과"));
        var fresh = _db.GetTeams().Last();
        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "새내과직원", Role = NurseRole.General, TeamId = fresh.Id }));
        var staff = _db.GetAllStaff();
        var roster = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, d => s.TeamId == fresh.Id ? ShiftCodes.Day : s.TeamId == old.Id ? ShiftCodes.Night : ShiftCodes.Off));
        var service = new RosterExcelService();
        string file = NewPath();

        service.ExportScheduleToExcel(file, Year, February, staff, roster);
        var imported = service.ImportScheduleFromExcel(file, Year, February, staff);

        Assert.Equal(6, XlsxTestFile.ReadFirstSheet(file).Count(r => r.Count > 2 && r[2] == "내과"));
        Assert.Equal(staff.Count, imported.Assignments.Count);
        Assert.All(staff.Where(s => s.TeamId == fresh.Id), s => Assert.All(imported.Assignments[s.Id].Values, code => Assert.Equal(ShiftCodes.Day, code)));
        Assert.All(staff.Where(s => s.TeamId == old.Id), s => Assert.All(imported.Assignments[s.Id].Values, code => Assert.Equal(ShiftCodes.Night, code)));
    }

    // ── 새 근무표 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Generate_AfterTheDeletedTeamEnded_SendsOnlyTheTeamsOfThatMonthToTheEngine()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = March, ErrorMessage = "만들 수 없습니다." } };
        var vm = NewVm(gen, March);

        await Within(TestRosters.GenerateAsync(vm), vm);

        var request = gen.LastRequest!;
        Assert.Equal([1, 2], request.MonthTeams.Select(t => t.Id));
        Assert.Equal(10, request.StaffMembers.Count);
        Assert.Contains(request.Teams, t => t.Id == team.Id && t.IsDeleted); // 지운 팀도 이름을 위해 요청에 담긴다.
    }

    [Fact]
    public async Task Generate_InAMonthTheDeletedTeamStillWorks_SendsTheTeamToo()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        TestRosters.SavePreviousMonthAllOff(_db, Year, February);
        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = February, ErrorMessage = "만들 수 없습니다." } };
        var vm = NewVm(gen, February);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Equal([1, 2, team.Id], gen.LastRequest!.MonthTeams.Select(t => t.Id));
        Assert.Equal(15, gen.LastRequest.StaffMembers.Count);
    }

    [Fact]
    public async System.Threading.Tasks.Task NightStaffGroups_UseTheTeamsOfTheSelectedMonth()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var vm = NewVm(new ControlledGenerator(), February);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(3, setup.NightGroups.Count); // 2월에는 세 팀
        setup.Cancel();
        await Within(generation, vm);

        vm.SelectedMonth = March;
        generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(2, setup.NightGroups.Count); // 3월에는 두 팀
        setup.Cancel();
        await Within(generation, vm);
    }

    // 생성하기 대화상자가 시작을 막으며 알리는 "직원이 모자랍니다"의 설명.
    private async Task<string> TooFewStaffDetailAsync(RosterViewModel vm)
    {
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.False(setup.CanStart);
        string detail = setup.Checks.Single(c => c.IsBlocking && c.Title == "직원이 모자랍니다").Detail;
        setup.Cancel();
        await Within(running, vm);
        return detail;
    }

    [Fact]
    public async Task Generate_MinimumStaffFollowsTheTeamsOfTheMonth()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        foreach (uint id in new uint[] { 2, 3, 4, 5, 7, 8, 9 }) // 기본 직원 열 명 중 일곱이 1월까지 일했다.
        {
            Assert.Null(_db.RetireStaff(id, Year, 1));
        }

        var gen = new ControlledGenerator();
        var february = NewVm(gen, February);
        var march = NewVm(gen, March);

        Assert.Equal("최소 9명 이상의 간호사가 필요합니다.", await TooFewStaffDetailAsync(february)); // 2월은 세 팀, 일하는 직원 8명
        Assert.Equal("최소 6명 이상의 간호사가 필요합니다.", await TooFewStaffDetailAsync(march)); // 3월은 두 팀, 일하는 직원 3명
        Assert.Equal(0, gen.Calls);
    }

    // 쓰지 않는 팀(직원이 모두 이미 퇴사한 지우지 않은 팀)은 건너뛰지 않고 막는다. 계산하는 동안 그 팀을 지우면 그 달의 팀이 달라지므로 결과를 쓰지 않는다.
    [Fact]
    public async Task Generate_WhoseUnusedTeamIsDeletedWhileCalculating_IsDiscarded()
    {
        var team = AddThirdTeam();
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == team.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, 1));
        }

        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = March, ErrorMessage = "만들 수 없습니다." } };
        gen.Hold();
        var vm = NewVm(gen, March);
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Contains(setup.Checks, c => c.IsBlocking && c.Title.Contains(team.Name)); // 쓰지 않는 팀은 건너뛰지 않고 시작을 막는다.
        Assert.False(setup.CanStart);
        Assert.Null(_db.DeleteTeam(team.Id));
        setup.Cancel();
        await Within(running, vm);
        Assert.Equal(0, gen.Calls);
        Assert.False(_db.HasSavedSchedule(Year, March));
    }

    // 막는 항목이 없으면(그 팀에 사람을 두고) 시작한 뒤 계산하는 동안 팀을 지워도 결과를 쓰지 않는다.
    [Fact]
    public async Task Generate_WhoseTeamIsDeletedWhileCalculating_IsDiscarded()
    {
        var team = AddThirdTeam();
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = March, ErrorMessage = "만들 수 없습니다." } };
        gen.Hold();
        var vm = NewVm(gen, March);
        vm.LoadStaffAndSetupMonth();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var started = await TestRosters.SetupDialogAsync(vm);
        started.Start();
        await TestRosters.WaitUntil(() => gen.Calls == 1);
        Assert.Equal([1, 2, team.Id], gen.LastRequest!.MonthTeams.Select(t => t.Id));

        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == team.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, 1)); // 계산하는 동안 직원이 퇴사해 팀이 3월에는 쓰이지 않는다.
        }

        Assert.Null(_db.DeleteTeam(team.Id));
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.True(vm.HasError);
        Assert.Contains("바뀌어", vm.StatusMessage);
        Assert.False(_db.HasSavedSchedule(Year, March));
    }

    // 계산하는 동안 팀을 지워 표시만 바뀌어도(그 달의 팀은 그대로) 화면의 팀 목록은 새로 불러온다.
    [Fact]
    public async Task Generate_WhoseTeamIsDeletedWhileCalculatingButStillWorksThatMonth_ReloadsTheTeamList()
    {
        var team = AddThirdTeam();
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == team.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, February));
        }

        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = February, ErrorMessage = "만들 수 없습니다." } };
        gen.Hold();
        var vm = NewVm(gen, February);
        vm.LoadStaffAndSetupMonth();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => gen.Calls == 1);
        Assert.False(vm.Teams.Single(t => t.Id == team.Id).IsDeleted);

        Assert.Null(_db.DeleteTeam(team.Id)); // 2월까지 일하므로 2월의 팀은 그대로다.
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.True(vm.Teams.Single(t => t.Id == team.Id).IsDeleted);
    }

    // ── 직원 화면 ──────────────────────────────────────────────────────────

    [Fact]
    public void StaffPage_OffersOnlyTeamsThatAreNotDeleted_AndKeepsTheTeamOfARetiredPersonBeingEdited()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var vm = new StaffManagementViewModel(_db, new PromptViewModel()) { ShowRetired = true };
        Assert.Equal([1, 2], vm.AvailableTeams.Select(t => t.Id));

        var member = vm.StaffList.First(s => s.TeamId == team.Id);
        vm.StartEditCommand.Execute(member);

        Assert.Equal([1, 2, team.Id], vm.AvailableTeams.Select(t => t.Id));
        Assert.Equal(team.Id, vm.SelectedTeam!.Id);

        vm.NameInput = "고친이름";
        vm.SaveStaffCommand.Execute(null);

        var stored = _db.GetAllStaff().Single(s => s.Id == member.Id);
        Assert.Equal("고친이름", stored.Name);
        Assert.Equal(team.Id, stored.TeamId);
        Assert.True(_db.GetTeams().Single(t => t.Id == team.Id).IsDeleted);
        Assert.Equal([1, 2], vm.AvailableTeams.Select(t => t.Id)); // 폼을 비우면 지운 팀은 다시 빠진다.
        Assert.Equal(1, vm.SelectedTeam!.Id);
    }

    [Fact]
    public void StaffPage_CancellingTheEditOfARetiredPersonOfADeletedTeam_TakesTheTeamOutOfTheChoices()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var vm = new StaffManagementViewModel(_db, new PromptViewModel()) { ShowRetired = true };
        vm.StartEditCommand.Execute(vm.StaffList.First(s => s.TeamId == team.Id));
        Assert.Contains(vm.AvailableTeams, t => t.Id == team.Id);

        vm.ResetFormCommand.Execute(null);

        Assert.Equal([1, 2], vm.AvailableTeams.Select(t => t.Id));
        Assert.Equal(1, vm.SelectedTeam!.Id);
    }

    [Fact]
    public void StaffPage_ANewPersonCanNotBeGivenADeletedTeam()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        var vm = new StaffManagementViewModel(_db, new PromptViewModel());

        vm.NameInput = "새직원";
        vm.SelectedTeam = new TeamEntity { Id = team.Id, Name = "내과", IsDeleted = true };
        vm.SaveStaffCommand.Execute(null);

        Assert.DoesNotContain(_db.GetAllStaff(), s => s.Name == "새직원");
        Assert.Contains("팀을 찾을 수 없습니다", vm.StatusMessage);
        Assert.Equal([1, 2], vm.AvailableTeams.Select(t => t.Id));
    }

    [Fact]
    public void StaffPage_ReinstatingAPersonOfADeletedTeam_OffersTheTeamAgain_OrExplainsWhatToDo()
    {
        var team = AddThirdTeam();
        RetireThirdTeamAfterFebruaryAndDeleteIt(team);
        Assert.Null(_db.AddTeam("내과"));
        var vm = new StaffManagementViewModel(_db, new PromptViewModel()) { ShowRetired = true };
        var member = vm.StaffList.First(s => s.TeamId == team.Id);

        Assert.False(vm.ReinstateStaff(member));

        Assert.Contains("('내과')을 다른 팀이 쓰고 있습니다", vm.StatusMessage);
        Assert.Contains("이름을 바꾼 뒤 다시 되돌려 주세요", vm.StatusMessage);
        Assert.Contains(member.Name, vm.StatusMessage);
        Assert.True(_db.GetTeams().Single(t => t.Id == team.Id).IsDeleted);

        var other = _db.GetTeams().Last();
        Assert.Null(_db.RenameTeam(other.Id, "외과"));
        Assert.True(vm.ReinstateStaff(member));
        Assert.Contains(vm.AvailableTeams, t => t.Id == team.Id);
    }

    // ── 지운 팀이 빠진 달의 근무표 화면 ───────────────────────────────────────
    // 3월에는 지운 팀(내과)이 없다. 화면은 그 달의 팀과 비교해야 하고, 지운 팀까지 모든 팀과 비교하면 늘 달라졌다고 본다.

    [Fact]
    public async Task Generate_InAMonthWithoutTheDeletedTeam_IsSaved()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var vm = NewVm(new ControlledGenerator(), March);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.True(_db.HasSavedSchedule(Year, March));
        Assert.Equal(10, vm.RosterRows.Count);
    }

    [Fact]
    public async Task Generate_FailingInAMonthWithoutTheDeletedTeam_ShowsTheReasonAndNotThatTeamsChanged()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var gen = new ControlledGenerator { Result = new ScheduleResult { Year = Year, Month = March, ErrorMessage = "만들 수 없습니다. 이유는 이렇습니다." } };
        var vm = NewVm(gen, March);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.True(vm.Panel.HasFailure); // 만들지 못한 이유가 남는다.
        Assert.Contains("이유는 이렇습니다", vm.Panel.FailureMessage);
        Assert.False(vm.HasError); // 입력이 바뀌었다는 오류가 아니다.
        Assert.False(_db.HasSavedSchedule(Year, March));
    }

    [Fact]
    public async Task Import_InAMonthWithoutTheDeletedTeam_IsSaved()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var source = NewVm(new ControlledGenerator(), March);
        await Within(TestRosters.GenerateAsync(source));
        string path = NewPath();
        source.ExportScheduleToExcel(path);
        int cells = _db.GetSavedSchedule(Year, March).Count;
        var vm = NewVm(new ControlledGenerator(), March);

        await Within(TestRosters.ImportAsync(vm, path, accept: true), vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(cells, _db.GetSavedSchedule(Year, March).Count);
        Assert.Equal(10, vm.RosterRows.Count);
    }

    // 전월 근무표가 없어 만들기 전에 묻는다. 묻는 동안 그 달의 팀이 바뀌면 팀이 바뀌었다고 알린다.
    [Fact]
    public async Task Generate_TeamAddedWhileAskingInAMonthWithoutTheDeletedTeam_SaysTheTeamsChanged()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        var gen = new ControlledGenerator();
        var vm = NewVm(gen, March);
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.Null(_db.AddTeam("셋째팀"));
        setup.Start();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.StartsWith("묻는 동안 달이나 직원 정보, 팀이 바뀌어", vm.StatusMessage);
        Assert.Equal(0, gen.Calls);
    }

    // 지운 팀의 기록이 사라져 모든 팀의 목록은 달라져도 그 달의 팀은 그대로이면, 직원이 바뀐 것만 알린다.
    [Fact]
    public async Task Generate_StaffChangedWhileAskingAndOnlyTheDeletedTeamRecordVanished_DoesNotMentionTeams()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        var gen = new ControlledGenerator();
        var vm = NewVm(gen, March);
        Assert.Contains(vm.Teams, t => t.IsDeleted);
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == 3))
        {
            Assert.Null(_db.DeleteStaff(member.Id)); // 마지막 직원이 떠나면 지운 팀의 기록도 사라진다.
        }

        Assert.Equal(2, _db.GetTeams().Count);
        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "묻는중직원", Role = NurseRole.General, TeamId = 1 }));
        setup.Start();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.StartsWith("묻는 동안 달이나 직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(0, gen.Calls);
    }

    // 지운 팀의 기록이 남아 있으면 모든 팀의 목록에는 그 팀이 있지만 3월의 팀에는 없다. 직원만 바뀐 것을 팀이 바뀐 것으로 알리면 안 된다.
    [Fact]
    public async Task Generate_StaffChangedWhileAskingInAMonthWithoutTheDeletedTeam_DoesNotMentionTeams()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        var gen = new ControlledGenerator();
        var vm = NewVm(gen, March);
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "묻는중직원", Role = NurseRole.General, TeamId = 1 }));
        setup.Start();
        await Within(TestRosters.FinishAsync(vm, running), vm);

        Assert.StartsWith("묻는 동안 달이나 직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(3, vm.Teams.Count);
    }

    // ── 일별 인원과 팀 칸 ──────────────────────────────────────────────────

    [Fact]
    public async Task ScheduleGrid_DailyHeadcountRowIsNotLowInAMonthWithoutTheDeletedTeam()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        TestRosters.SavePreviousMonthAllOff(_db, Year, March);
        var vm = NewVm(new ControlledGenerator(), March);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Equal(2, vm.ShownTeamCount);
        Assert.All(Enumerable.Range(1, 31), day => Assert.False(vm.Grid.FooterLow(day), $"{day}일"));
        Assert.Equal(7, vm.Grid.Footer(2)); // 3월 2일은 월요일: 두 팀 × 3명 + M 1명
    }

    [Fact]
    public void ScheduleGrid_DailyHeadcountRowStillCountsTheDeletedTeamInTheMonthItWorks()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        SaveFebruaryRoster();
        var vm = NewVm(new ControlledGenerator(), February);

        vm.LoadSavedSchedule();

        Assert.Equal(3, vm.ShownTeamCount);
        Assert.All(Enumerable.Range(1, 28), day => Assert.False(vm.Grid.FooterLow(day), $"{day}일"));

        var saved = _db.GetSavedSchedule(Year, February);
        var dayOnThird = saved.First(c => c.Day == 3 && c.ShiftCode == ShiftCodes.Day);
        var roster = saved.GroupBy(c => c.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c == dayOnThird ? ShiftCodes.Off : c.ShiftCode));
        _db.ReplaceSavedSchedule(Year, February, roster);
        vm.LoadSavedSchedule();
        Assert.True(vm.Grid.FooterLow(3)); // 세 팀 × 3명이 필요한데 한 명이 모자란다.
        Assert.False(vm.Grid.FooterLow(4));
    }

    // 지운 팀의 이름을 새 팀이 다시 쓰면 같은 이름의 팀 둘이 이웃한 줄에 놓인다.
    private void SaveFebruaryWithTwoTeamsOfTheSameName()
    {
        RetireThirdTeamAfterFebruaryAndDeleteIt(AddThirdTeam());
        AddThirdTeam(); // 새 팀 4 "내과"
        Assert.Equal(["내과", "내과"], _db.GetTeams().Skip(2).Select(t => t.Name));
        SaveFebruaryRoster();
    }

    [Fact]
    public void ScheduleGrid_TwoTeamsOfTheSameName_AreGroupedByTeamAndTellTheDeletedOneApart()
    {
        SaveFebruaryWithTwoTeamsOfTheSameName();
        var vm = NewVm(new ControlledGenerator(), February);

        vm.LoadSavedSchedule();

        var grid = vm.Grid;
        Assert.Equal(20, grid.RowCount);
        var deletedRows = Enumerable.Range(0, grid.RowCount).Where(i => grid.Row(i).TeamId == 3).ToList();
        var liveRows = Enumerable.Range(0, grid.RowCount).Where(i => grid.Row(i).TeamId == 4).ToList();
        Assert.All(deletedRows, i => Assert.Equal("내과(삭제한 팀)", grid.Row(i).Team));
        Assert.All(liveRows, i => Assert.Equal("내과", grid.Row(i).Team));
        Func<int, int> teamIdOf = i => grid.Row(i).TeamId;
        Assert.Equal((deletedRows[0], deletedRows[^1]), RosterGridLayout.TeamGroup(teamIdOf, grid.RowCount, deletedRows[2]));
        Assert.Equal((liveRows[0], liveRows[^1]), RosterGridLayout.TeamGroup(teamIdOf, grid.RowCount, liveRows[0]));
        Assert.Equal(5, deletedRows.Count);
        Assert.Equal(5, liveRows.Count);
    }

    // 저장한 뒤 지운 팀의 퇴사를 앞당기면 그 달에는 없는 팀이 된다. 남은 줄은 저장될 때의 모습대로 세어, 퇴사한 직원이라는 것만 알려야 한다.
    [Fact]
    public void SavedRoster_AfterTheRetirementOfADeletedTeamWasMovedEarlier_OnlyReportsTheRetiredPeople()
    {
        SaveFebruaryWithTwoTeamsOfTheSameName();
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == 3))
        {
            Assert.Null(_db.RetireStaff(member.Id, Year, 1));
        }

        var vm = NewVm(new ControlledGenerator(), February);

        vm.LoadSavedSchedule();

        var hard = vm.ValidationWarnings.Where(w => w.IsHardViolation).ToList();
        Assert.Equal(5, hard.Count);
        Assert.All(hard, w => Assert.Equal("퇴사한 직원", w.RuleName));

        var grid = vm.Grid;
        Assert.Equal(4, vm.ShownTeamCount);
        Assert.Equal(5, Enumerable.Range(0, grid.RowCount).Count(i => grid.Row(i).TeamId == 3 && grid.Row(i).Team == "내과(삭제한 팀)"));
        Assert.All(Enumerable.Range(1, 28), day => Assert.False(grid.FooterLow(day), $"{day}일"));
    }

    [Fact]
    public void WantedOffGrid_TwoTeamsOfTheSameName_AreGroupedByTeamAndTellTheDeletedOneApart()
    {
        SaveFebruaryWithTwoTeamsOfTheSameName();
        var vm = new WantedOffViewModel(_db, new ShiftColorsViewModel(_db), new SettingsViewModel(_db));
        vm.ShowMonth(Year, February);

        var grid = vm.Grid;

        Assert.Equal(20, grid.RowCount);
        Assert.Equal(5, Enumerable.Range(0, grid.RowCount).Count(i => grid.Row(i).TeamId == 3 && grid.Row(i).Team == "내과(삭제한 팀)"));
        Assert.Equal(5, Enumerable.Range(0, grid.RowCount).Count(i => grid.Row(i).TeamId == 4 && grid.Row(i).Team == "내과"));
        Func<int, int> teamIdOf = i => grid.Row(i).TeamId;
        int firstLive = Enumerable.Range(0, grid.RowCount).First(i => grid.Row(i).TeamId == 4);
        Assert.Equal(firstLive, RosterGridLayout.TeamGroup(teamIdOf, grid.RowCount, firstLive).Start);
        Assert.Equal(firstLive - 1, RosterGridLayout.TeamGroup(teamIdOf, grid.RowCount, firstLive - 1).End);
    }

    [Fact]
    public void StaffPage_TwoTeamsOfTheSameName_TellTheDeletedOneApart_AndExcelKeepsThePlainName()
    {
        SaveFebruaryWithTwoTeamsOfTheSameName();
        var staffPage = new StaffManagementViewModel(_db, new PromptViewModel()) { ShowRetired = true };

        Assert.Equal(5, staffPage.StaffList.Count(s => s.TeamId == 3 && s.TeamLabel == "내과(삭제한 팀)"));
        Assert.Equal(5, staffPage.StaffList.Count(s => s.TeamId == 4 && s.TeamLabel == "내과"));
        Assert.All(staffPage.StaffList.Where(s => s.TeamId <= 2), s => Assert.Equal(s.TeamDisplayName, s.TeamLabel));

        var vm = NewVm(new ControlledGenerator(), February);
        vm.LoadSavedSchedule();
        string path = NewPath();
        vm.ExportScheduleToExcel(path);
        Assert.Equal(10, XlsxTestFile.ReadFirstSheet(path).Count(r => r.Count > 2 && r[2] == "내과"));
        Assert.DoesNotContain(XlsxTestFile.ReadFirstSheet(path).SelectMany(r => r), cell => cell.Contains("삭제한 팀"));
    }
}
