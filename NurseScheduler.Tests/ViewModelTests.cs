using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

public class ViewModelTests : IDisposable
{
    private readonly string _testDbPath;
    private readonly DatabaseService _dbService;

    public ViewModelTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid()}.db");
        _dbService = TestRosters.OpenWithStaff(_testDbPath);
    }

    [Fact]
    public void StaffManagementViewModel_InvalidInput_ShowsTheExactErrorAndSavesNothing()
    {
        var vm = new StaffManagementViewModel(_dbService, new PromptViewModel());
        int count = vm.StaffList.Count;

        vm.NameInput = "  ";
        vm.SaveStaffCommand.Execute(null);
        Assert.Equal("간호사 이름을 입력해 주세요.", vm.StatusMessage);

        vm.NameInput = "새로운간호사";
        vm.MaxConsecutiveDaysInput = 0;
        vm.SaveStaffCommand.Execute(null);
        Assert.Equal($"최대 연속 근무일은 1~{StaffMemberEntity.ConsecutiveDaysLimit}일 사이여야 합니다.", vm.StatusMessage);

        vm.MaxConsecutiveDaysInput = StaffMemberEntity.ConsecutiveDaysLimit + 1;
        vm.SaveStaffCommand.Execute(null);
        Assert.Equal("최대 연속 근무일은 1~4일 사이여야 합니다.", vm.StatusMessage);
        Assert.Equal(count, vm.StaffList.Count);
    }

    [Fact]
    public async Task StaffManagementViewModel_AddEditDelete_UpdatesStateAndDatabase()
    {
        var prompt = new PromptViewModel();
        var vm = new StaffManagementViewModel(_dbService, prompt);
        int initialCount = vm.StaffList.Count;

        // Add
        vm.NameInput = "새로운간호사";
        vm.SelectedRole = NurseRole.General;
        vm.SelectedTeam = vm.AvailableTeams.Single(team => team.Id == 2);
        vm.MaxConsecutiveDaysInput = 4;

        vm.SaveStaffCommand.Execute(null);

        Assert.Equal(initialCount + 1, vm.StaffList.Count);
        var added = vm.StaffList.First(s => s.Name == "새로운간호사");
        Assert.Equal(NurseRole.General, added.Role);
        Assert.Equal(2, added.TeamId);
        Assert.Equal("2팀", added.TeamDisplayName);

        // Edit
        vm.StartEditCommand.Execute(added);
        Assert.True(vm.IsEditing);
        Assert.Equal("새로운간호사", vm.NameInput);

        vm.NameInput = "변경된이름";
        vm.SaveStaffCommand.Execute(null);

        Assert.False(vm.IsEditing);
        Assert.Contains(vm.StaffList, s => s.Name == "변경된이름");

        // Delete: 재직 중인 직원은 바로 지울 수 없으므로 퇴사 처리한 뒤 지운다.
        Assert.True(vm.RetireStaff(vm.StaffList.First(s => s.Name == "변경된이름"), 2026, 5));
        vm.ShowRetired = true;
        var toDelete = vm.StaffList.First(s => s.Name == "변경된이름");
        var deleting = vm.DeleteStaffCommand.ExecuteAsync(toDelete);
        Assert.True(prompt.IsOpen);
        prompt.AcceptCommand.Execute(null);
        await deleting;
        Assert.Equal(initialCount, vm.StaffList.Count);
    }

    // 지우기 시험의 직원: 2026년 5월까지 근무하고 퇴사 처리했으며, 4월과 5월 근무표와 희망 휴무가 있다.
    private (StaffManagementViewModel Vm, PromptViewModel Prompt, StaffMemberEntity Target) StaffWithHistory()
    {
        var prompt = new PromptViewModel();
        var vm = new StaffManagementViewModel(_dbService, prompt);
        var target = vm.StaffList.First(s => s.Role == NurseRole.General);
        var other = vm.StaffList.First(s => s.Role == NurseRole.Newbie);
        foreach (int month in new[] { 4, 5 })
        {
            _dbService.SetWantedOff(target.Id, 2026, month, 3);
            _dbService.SetWantedOff(other.Id, 2026, month, 3);
            _dbService.ReplaceSavedSchedule(2026, month, new()
            {
                [target.Id] = new() { [1] = ShiftCodes.Day },
                [other.Id] = new() { [1] = ShiftCodes.Day },
            });
        }

        Assert.True(vm.RetireStaff(target, 2026, 5));
        vm.ShowRetired = true;
        target = vm.StaffList.First(s => s.Id == target.Id);
        return (vm, prompt, target);
    }

    [Fact]
    public async Task DeleteStaff_AsksFirstNamingThePersonAndWhatDisappears_AndCancelDeletesNothing()
    {
        var (vm, prompt, target) = StaffWithHistory();
        int count = vm.StaffList.Count;

        var deleting = vm.DeleteStaffCommand.ExecuteAsync(target);

        Assert.True(prompt.IsOpen);
        Assert.Equal("직원을 삭제할까요?", prompt.Title);
        Assert.Equal($"'{target.Name}'의 희망 휴무와\n저장된 2개 달의 근무 기록도 함께 삭제됩니다.\n삭제하면 되돌릴 수 없습니다.\n계속할까요?", prompt.Message);
        Assert.Equal("삭제", prompt.AcceptLabel);
        Assert.Equal(count, _dbService.GetAllStaff().Count); // 묻는 동안에는 아무것도 지우지 않았다.

        prompt.CancelCommand.Execute(null);
        await deleting;

        Assert.False(prompt.IsOpen);
        Assert.Equal(count, _dbService.GetAllStaff().Count);
        Assert.Equal(count, vm.StaffList.Count);
        Assert.Equal(2, _dbService.GetWantedOffs(2026, 4).Count);
        Assert.Equal(2, _dbService.GetWantedOffs(2026, 5).Count);
        Assert.Contains(_dbService.GetSavedSchedule(2026, 4), c => c.StaffMemberId == target.Id);
        Assert.Contains(_dbService.GetSavedSchedule(2026, 5), c => c.StaffMemberId == target.Id);
        Assert.DoesNotContain("삭제되었습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task DeleteStaff_Accepted_RemovesThePersonWantedOffsAndEveryMonthsRecords_ButNobodyElses()
    {
        var (vm, prompt, target) = StaffWithHistory();
        int count = vm.StaffList.Count;

        var deleting = vm.DeleteStaffCommand.ExecuteAsync(target);
        prompt.AcceptCommand.Execute(null);
        await deleting;

        Assert.Equal(count - 1, vm.StaffList.Count);
        Assert.DoesNotContain(_dbService.GetAllStaff(), s => s.Id == target.Id);
        foreach (int month in new[] { 4, 5 })
        {
            Assert.DoesNotContain(_dbService.GetWantedOffs(2026, month), w => w.StaffMemberId == target.Id);
            Assert.DoesNotContain(_dbService.GetSavedSchedule(2026, month), c => c.StaffMemberId == target.Id);
            Assert.Single(_dbService.GetWantedOffs(2026, month)); // 다른 직원의 것은 남는다.
            Assert.Single(_dbService.GetSavedSchedule(2026, month));
        }

        Assert.Contains("삭제되었습니다", vm.StatusMessage);
    }

    [Fact]
    public void DeleteStaff_IsOneTransaction_ARefusalPartwayLeavesEverythingInPlace()
    {
        var (_, _, target) = StaffWithHistory();
        using (var raw = new SQLite.Framework.SQLiteDatabase(new SQLite.Framework.SQLiteOptionsBuilder(_testDbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER RefuseStaffDelete BEFORE DELETE ON StaffMemberEntity BEGIN SELECT RAISE(ABORT, '직원 삭제 거부 시험'); END");
        }

        Assert.ThrowsAny<Exception>(() => _dbService.DeleteStaff(target.Id));

        Assert.Contains(_dbService.GetAllStaff(), s => s.Id == target.Id);
        Assert.Equal(2, _dbService.GetWantedOffs(2026, 4).Count);
        Assert.Equal(2, _dbService.GetWantedOffs(2026, 5).Count);
        Assert.Equal(2, _dbService.GetSavedSchedule(2026, 4).Count);
        Assert.Equal(2, _dbService.GetSavedSchedule(2026, 5).Count);
    }

    [Fact]
    public async Task DeleteStaff_WhenTheDatabaseRefuses_SaysNothingWasDeletedAndDoesNotCrash()
    {
        var (vm, prompt, target) = StaffWithHistory();
        using (var raw = new SQLite.Framework.SQLiteDatabase(new SQLite.Framework.SQLiteOptionsBuilder(_testDbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER RefuseStaffDelete BEFORE DELETE ON StaffMemberEntity BEGIN SELECT RAISE(ABORT, '직원 삭제 거부 시험'); END");
        }

        var deleting = vm.DeleteStaffCommand.ExecuteAsync(target);
        prompt.AcceptCommand.Execute(null);
        await deleting;

        Assert.Equal($"'{target.Name}'을(를) 삭제하지 못했습니다. 아무것도 지우지 않았습니다. (원인: 직원 삭제 거부 시험)", vm.StatusMessage);
        Assert.Contains(vm.StaffList, s => s.Id == target.Id);
        Assert.Equal(2, _dbService.GetSavedSchedule(2026, 5).Count);
    }

    [Fact]
    public void DeleteStaff_UsesTheSameDialogAsTheRoster_SoTheRosterWaitsForTheAnswer()
    {
        var main = new MainViewModel(() => { }, _dbService);
        Assert.True(main.StaffManagementVm.RetireStaff(main.StaffManagementVm.StaffList[0], 2026, 5));
        main.StaffManagementVm.ShowRetired = true;
        var target = main.StaffManagementVm.StaffList.First(s => s.IsRetired);
        Assert.False(main.RosterVm.IsBusy);

        _ = main.StaffManagementVm.DeleteStaffCommand.ExecuteAsync(target);

        Assert.True(main.Prompt.IsOpen);
        Assert.True(main.RosterVm.IsBusy);
        Assert.False(main.RosterVm.CanImport);
        Assert.False(main.RosterVm.StepMonthCommand.CanExecute(1));
        main.Prompt.CancelCommand.Execute(null);
        Assert.False(main.RosterVm.IsBusy);
        Assert.True(main.RosterVm.StepMonthCommand.CanExecute(1));
    }

    [Fact]
    public void RosterViewModel_AdditionalNightShiftsFollowTheNumberOfTeams()
    {
        Assert.Null(_dbService.AddTeam("3팀"));
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };

        vm.LoadStaffAndSetupMonth();

        // 팀마다 매일 밤 근무 1명: 31일 × 3팀 − 리더 2명 × 4회.
        Assert.Equal(85, vm.AdditionalNightShiftCount);
        Assert.Equal(6, vm.RequiredAdditionalStaffCount);
    }

    [Fact]
    public void StaffManagementViewModel_ListsTheStoredTeamsAndSavesStaffIntoANewTeam()
    {
        var vm = new StaffManagementViewModel(_dbService, new PromptViewModel());
        Assert.Equal(["1팀", "2팀"], vm.AvailableTeams.Select(t => t.Name));

        Assert.Null(_dbService.AddTeam("내과"));
        var added = _dbService.GetTeams().Single(t => t.Name == "내과");
        vm.LoadStaffList();
        Assert.Equal(["1팀", "2팀", "내과"], vm.AvailableTeams.Select(t => t.Name));

        vm.NameInput = "내과간호사";
        vm.SelectedTeam = vm.AvailableTeams.Single(t => t.Id == added.Id);
        vm.SaveStaffCommand.Execute(null);

        var saved = vm.StaffList.Single(s => s.Name == "내과간호사");
        Assert.Equal(added.Id, saved.TeamId);
        Assert.Equal("내과", saved.TeamDisplayName);

        // 이름을 바꾸면 목록의 직원도 바뀐 이름을 보인다. 선택한 팀은 같은 번호의 팀으로 남는다.
        vm.SelectedTeam = vm.AvailableTeams.Single(t => t.Id == added.Id);
        _dbService.RenameTeam(added.Id, "순환기내과");
        vm.LoadStaffList();
        Assert.Equal("순환기내과", vm.StaffList.Single(s => s.Name == "내과간호사").TeamDisplayName);
        Assert.Equal("순환기내과", vm.SelectedTeam!.Name);
    }

    [Fact]
    public void StaffManagementViewModel_EditedStaffMovedToATeamDeletedBehindItsBack_ShowsTheErrorAndKeepsTheOldTeam()
    {
        Assert.Null(_dbService.AddTeam("내과"));
        var extra = _dbService.GetTeams().Single(t => t.Name == "내과");
        var vm = new StaffManagementViewModel(_dbService, new PromptViewModel());
        var member = vm.StaffList.First(s => s.TeamId == 1);
        vm.StartEditCommand.Execute(member);
        vm.SelectedTeam = vm.AvailableTeams.Single(t => t.Id == extra.Id);
        Assert.Null(_dbService.DeleteTeam(extra.Id)); // 다른 화면에서 지웠다.

        vm.SaveStaffCommand.Execute(null);

        Assert.Equal("팀을 찾을 수 없습니다. 다른 곳에서 지워졌는지 확인해 주세요.", vm.StatusMessage);
        Assert.Equal(1, _dbService.GetAllStaff().Single(s => s.Id == member.Id).TeamId);
        Assert.Equal(["1팀", "2팀"], vm.AvailableTeams.Select(t => t.Name));
    }

    [Fact]
    public void StaffManagementViewModel_TeamDeletedBehindItsBack_SavesNothingAndSaysSo()
    {
        Assert.Null(_dbService.AddTeam("내과"));
        var added = _dbService.GetTeams().Single(t => t.Name == "내과");
        var vm = new StaffManagementViewModel(_dbService, new PromptViewModel());
        vm.NameInput = "내과간호사";
        vm.SelectedTeam = vm.AvailableTeams.Single(t => t.Id == added.Id);
        int count = vm.StaffList.Count;
        Assert.Null(_dbService.DeleteTeam(added.Id)); // 다른 화면에서 지웠다.

        vm.SaveStaffCommand.Execute(null);

        Assert.Equal("팀을 찾을 수 없습니다. 다른 곳에서 지워졌는지 확인해 주세요.", vm.StatusMessage);
        Assert.Equal(count, vm.StaffList.Count);
        Assert.DoesNotContain(_dbService.GetAllStaff(), s => s.Name == "내과간호사");
        Assert.Equal(["1팀", "2팀"], vm.AvailableTeams.Select(t => t.Name)); // 지워진 팀은 선택지에서 사라진다.
    }

    [Fact]
    public void RosterViewModel_CalculatesAdditionalNightStaffCount()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 5
        };

        vm.LoadStaffAndSetupMonth();

        Assert.Equal(54, vm.AdditionalNightShiftCount);
        Assert.Equal(4, vm.RequiredAdditionalStaffCount);
        Assert.Equal(8, vm.SelectedNightDelegateCount);

        vm.NightDelegateList[0].IsSelected = false;

        Assert.Equal(7, vm.SelectedNightDelegateCount);
        Assert.Contains("필요 인원 4명", vm.AdditionalStaffMessage);
    }

    [Fact]
    public void WantedOffViewModel_SavesMonthlySelection()
    {
        var vm = new WantedOffViewModel(_dbService, new ShiftColorsViewModel(_dbService), new SettingsViewModel(_dbService))
        {
            SelectedYear = 2026,
            SelectedMonth = 7
        };
        vm.LoadMonth();

        var firstCell = vm.WantedOffRows[0].Cells.First(cell => cell.Day == 10);
        firstCell.ToggleCommand.Execute(null);

        var saved = _dbService.GetWantedOffs(2026, 7);

        Assert.Single(saved);
        Assert.Equal(firstCell.StaffId, saved[0].StaffMemberId);
        Assert.Equal(10, saved[0].Day);
        Assert.Equal(ShiftCodes.Off, saved[0].ShiftCode);

        firstCell.ToggleCommand.Execute(null);

        Assert.Empty(_dbService.GetWantedOffs(2026, 7));
    }

    [Fact]
    public async Task RosterViewModel_GenerationDisplaysWantedOffAsW()
    {
        var staff = _dbService.GetAllStaff().First();
        _dbService.SetWantedOff(staff.Id, 2026, 5, 10);

        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 5,
            RandomSeed = 42
        };

        await TestRosters.GenerateAsync(vm);

        var row = vm.RosterRows.First(item => item.Staff.Id == staff.Id);
        var cell = row.Cells.First(item => item.Day == 10);

        Assert.True(vm.HasRoster);
        Assert.Equal(ShiftCodes.WantedOff, cell.ShiftCode);
    }

    [Theory]
    [InlineData(ShiftCodes.Off, "휴무")]
    [InlineData(ShiftCodes.Day, "낮")]
    [InlineData(ShiftCodes.Mid, "월·금 근무")]
    [InlineData(ShiftCodes.WantedOff, "희망 휴무")]
    public void RosterCellViewModel_IsAReadOnlyDisplayWithAnAccessibleName(string code, string meaning)
    {
        var cell = new RosterCellViewModel(1, "김수간", 5, code);
        var changed = new List<string?>();
        cell.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal($"김수간 5일 {meaning}", cell.AccessibleName);
        Assert.False(typeof(RosterCellViewModel).GetProperty(nameof(RosterCellViewModel.ShiftCode))!.CanWrite);

        cell.HasWarning = true;

        Assert.Equal($"김수간 5일 {meaning}, 규칙 위반", cell.AccessibleName);
        Assert.Contains(nameof(RosterCellViewModel.AccessibleName), changed);
    }

    // 솔버를 거치지 않고 정해 둔 규칙 만족 근무표를 돌려주는 뷰모델. 만들기와 저장 흐름은 실제 코드를 탄다.
    private async Task<RosterViewModel> GenerateAsync(int month, ControlledGenerator? generator = null)
    {
        var vm = new RosterViewModel(_dbService, (generator ?? new ControlledGenerator()).Generate) { SelectedYear = 2026, SelectedMonth = month };
        await TestRosters.GenerateAsync(vm);
        Assert.True(vm.HasRoster);
        Assert.True(_dbService.HasSavedSchedule(2026, month));
        return vm;
    }

    private static RosterCellViewModel CellOf(RosterViewModel vm, Func<StaffMemberEntity, bool> staff, int day) =>
        vm.RosterRows.First(row => staff(row.Staff)).Cells.First(cell => cell.Day == day);

    [Fact]
    public async Task RosterViewModel_GenerationStart_ClearsError()
    {
        var gen = new ControlledGenerator();
        var vm = await GenerateAsync(6, gen);
        vm.HasError = true;
        gen.Hold();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.AnswerPromptAsync(vm, accept: true);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        bool errorAtStart = vm.HasError;
        gen.Let();
        await generation;

        Assert.False(errorAtStart);
    }

    [Fact]
    public async Task RosterViewModel_GenerationSuccess_ClearsError()
    {
        var gen = new ControlledGenerator();
        var vm = await GenerateAsync(6, gen);
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.AnswerPromptAsync(vm, accept: true);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        vm.HasError = true;
        gen.Let();

        await generation;

        Assert.True(vm.HasRoster);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_Stop_ClearsError()
    {
        var gen = new ControlledGenerator();
        var vm = await GenerateAsync(6, gen);
        gen.HoldUntilStopped();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.AnswerPromptAsync(vm, accept: true);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        vm.HasError = true;

        vm.StopGenerationCommand.Execute(null);
        bool errorAfterStop = vm.HasError;
        await generation;

        Assert.False(errorAfterStop);
    }

    [Fact]
    public async Task RosterViewModel_ExportSuccess_ClearsError()
    {
        var vm = await GenerateAsync(6);
        vm.HasError = true;
        string target = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        try
        {
            vm.ExportScheduleToExcel(target);
        }
        finally
        {
            File.Delete(target);
        }

        Assert.StartsWith("스케줄 파일을 저장했습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_ImportSuccess_ClearsError()
    {
        var vm = await GenerateAsync(6);
        string source = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        try
        {
            vm.ExportScheduleToExcel(source);
            vm.HasError = true;
            await TestRosters.ImportAsync(vm, source, accept: true);
        }
        finally
        {
            File.Delete(source);
        }

        Assert.StartsWith("스케줄 파일을 불러와 저장했습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task StepMonth_ShowsTheSavedRosterOfThatMonthAtOnce()
    {
        await GenerateAsync(6); // 같은 저장소의 6월 근무표
        var vm = await GenerateAsync(5);
        Assert.Equal("2026년 5월 근무표", vm.RosterTitle);
        var may = vm.RosterRows;

        vm.StepMonthCommand.Execute(1);

        Assert.Equal((2026, 6), (vm.SelectedYear, vm.SelectedMonth));
        Assert.Equal((2026, 6), (vm.ShownYear, vm.ShownMonth));
        Assert.Equal("2026년 6월 근무표", vm.RosterTitle);
        Assert.NotSame(may, vm.RosterRows);
        Assert.Equal(30, vm.RosterRows[0].Cells.Count);
        Assert.Equal(30, vm.Grid.DayCount);
        Assert.StartsWith("2026년 6월 저장된 근무표를 불러왔습니다", vm.StatusMessage);

        vm.StepMonthCommand.Execute(-1);

        Assert.Equal("2026년 5월 근무표", vm.RosterTitle);
        Assert.Equal(31, vm.RosterRows[0].Cells.Count);
    }

    [Fact]
    public async Task StepMonth_ToAMonthWithoutARoster_ShowsTheEmptyMonth()
    {
        var vm = await GenerateAsync(5);

        vm.StepMonthCommand.Execute(1);

        Assert.False(vm.HasRoster);
        Assert.Empty(vm.RosterRows);
        Assert.Empty(vm.ValidationWarnings);
        Assert.True(vm.IsStateNone);
        Assert.Equal("생성하기", vm.GenerateLabel);
        Assert.Equal("2026년 6월 근무표", vm.RosterTitle);
        Assert.Contains("6월 근무표가 없습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task StepMonth_ClosesTheSidePanelAndRecomputesTheExtraNightStaff()
    {
        var vm = await GenerateAsync(5);
        Assert.Equal(54, vm.AdditionalNightShiftCount); // 31일 × 2팀 − 리더 2명 × 4회
        vm.IsStatePanelOpen = true;

        vm.StepMonthCommand.Execute(1);

        Assert.False(vm.IsStatePanelOpen);
        Assert.Equal(30 * 2 - 8, vm.AdditionalNightShiftCount); // 6월은 30일
        Assert.Equal(4, vm.RequiredAdditionalStaffCount);
        Assert.Contains("추가 밤 근무자 필요 인원 4명", vm.AdditionalStaffMessage);
    }

    [Fact]
    public async Task StepMonth_CrossesTheYearAndStopsAtTheLastAvailableYear()
    {
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 12;

        vm.StepMonthCommand.Execute(1);
        Assert.Equal((2027, 1), (vm.SelectedYear, vm.SelectedMonth));
        Assert.Equal((2027, 1), (vm.ShownYear, vm.ShownMonth));

        vm.SelectedYear = vm.AvailableYears[^1];
        vm.SelectedMonth = 12;
        vm.StepMonthCommand.Execute(1);
        Assert.Equal((vm.AvailableYears[^1], 12), (vm.SelectedYear, vm.SelectedMonth));
    }

    [Fact]
    public async Task StepMonth_CannotRunWhileGeneratingOrAsking_AndTheCommandSaysSo()
    {
        var gen = new ControlledGenerator();
        var vm = await GenerateAsync(5, gen);
        var changes = new List<bool>();
        vm.StepMonthCommand.CanExecuteChanged += (_, _) => changes.Add(vm.StepMonthCommand.CanExecute(1));
        Assert.True(vm.StepMonthCommand.CanExecute(1));
        gen.HoldUntilStopped();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);
        Assert.False(vm.StepMonthCommand.CanExecute(1)); // 기존 근무표를 지울지 묻는 중이다.
        vm.Prompt.AcceptCommand.Execute(null);

        await TestRosters.WaitUntil(() => vm.IsGenerating);
        Assert.False(vm.StepMonthCommand.CanExecute(-1));

        vm.StopGenerationCommand.Execute(null);
        await generation;

        Assert.True(vm.StepMonthCommand.CanExecute(1));
        Assert.Contains(false, changes);
        Assert.True(changes[^1]);
    }

    [Fact]
    public async Task StepMonth_BringsBackTheFailureOfThatMonthWhenItIsShownAgain()
    {
        var generator = new ControlledGenerator { Result = new ScheduleResult { Year = 2026, Month = 5, ErrorMessage = "만들 수 없습니다.", DiagnosticBottlenecks = ["- 원인"] } };
        var vm = new RosterViewModel(_dbService, generator.Generate) { SelectedYear = 2026, SelectedMonth = 5 };
        await TestRosters.GenerateAsync(vm);
        string message = vm.StatusMessage;
        Assert.True(vm.HasError);

        vm.StepMonthCommand.Execute(1);
        Assert.False(vm.HasError);
        Assert.Empty(vm.DiagnosticBottlenecks);
        Assert.NotEqual(message, vm.StatusMessage);

        vm.StepMonthCommand.Execute(-1);

        Assert.True(vm.HasError);
        Assert.Equal(message, vm.StatusMessage);
        Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);
        Assert.False(vm.IsStatePanelOpen); // 달을 옮기면 옆 창은 닫힌 채로 있다.
    }

    [Fact]
    public async Task RosterViewModel_ExportAfterPickerChange_WritesTheShownMonth()
    {
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;
        var last = vm.RosterRows.SelectMany(row => row.Cells).First(c => c.Day == 31 && c.ShiftCode != ShiftCodes.Off);
        string target = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        try
        {
            vm.ExportScheduleToExcel(target);
            var imported = new Services.Excel.RosterExcelService().ImportScheduleFromExcel(target, 2026, 5, vm.StaffList).Assignments;

            Assert.Equal(last.ShiftCode, imported[last.StaffId][31]);
        }
        finally
        {
            File.Delete(target);
        }
    }

    [Fact]
    public async Task RosterViewModel_ExportFailure_ShowsMessageInsteadOfThrowing()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        string source = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        string blockedTarget = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}_dir");
        try
        {
            // 내보낸 파일을 불러와 화면에 근무표를 채운다.
            new Services.Excel.RosterExcelService().ExportScheduleToExcel(source, 2026, 5, vm.StaffList, new Dictionary<uint, Dictionary<int, string>>());
            await vm.ImportFromExcelCommand.ExecuteAsync(source);
            Assert.NotEmpty(vm.RosterRows);

            // 폴더가 이미 있는 경로로는 저장할 수 없다.
            Directory.CreateDirectory(blockedTarget);
            vm.ExportScheduleToExcel(blockedTarget);

            Assert.Equal(
                $"스케줄 파일을 저장하지 못했습니다. 다른 프로그램에서 파일을 열어 두었거나 저장 권한이 없는지 확인해 주세요: {blockedTarget}",
                vm.StatusMessage);
            Assert.Empty(Directory.GetFileSystemEntries(blockedTarget));
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), $".{Path.GetFileName(blockedTarget)}.*.tmp"));
        }
        finally
        {
            File.Delete(source);
            if (Directory.Exists(blockedTarget))
            {
                Directory.Delete(blockedTarget);
            }
        }
    }

    private readonly List<string> _files = [];

    private string NewXlsx()
    {
        string path = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        _files.Add(path);
        return path;
    }

    // 직원 행(ID, 이름, 1일~N일)을 담은 엑셀 파일을 만든다. 근무를 따로 적지 않은 날은 OFF다.
    private string WriteRosterFile(int days, params (string Id, string Name, string[] Shifts)[] rows)
    {
        string path = NewXlsx();
        List<string?> header = ["ID", "이름", .. Enumerable.Range(1, days).Select(d => $"{d}일")];
        var lines = new List<IReadOnlyList<string?>> { header };
        lines.AddRange(rows.Select(row => (IReadOnlyList<string?>)(List<string?>)
            [row.Id, row.Name, .. Enumerable.Range(1, days).Select(d => d <= row.Shifts.Length ? row.Shifts[d - 1] : ShiftCodes.Off)]));
        XlsxTestFile.WriteSimpleSheet(path, lines);
        return path;
    }

    private static List<(uint StaffId, int Day, string Code)> Snapshot(RosterViewModel vm) =>
        vm.RosterRows.SelectMany(row => row.Cells.Select(c => (c.StaffId, c.Day, c.ShiftCode))).ToList();

    private List<string> StaffSnapshot() =>
        _dbService.GetAllStaff().Select(s => $"{s.Id}|{s.Name}|{s.Role}|{s.TeamId}|{s.MaxConsecutiveDays}").ToList();

    [Fact]
    public async Task Import_SavesTheFileAtOnce_EvenWhenItBreaksRules_AndRefreshesWarningsTotalsAndSummary()
    {
        var vm = await GenerateAsync(5);
        Assert.Empty(vm.ValidationWarnings);
        var first = vm.StaffList[0];
        string[] shifts = ["D", "D", "N"];

        await TestRosters.ImportAsync(vm, WriteRosterFile(31, (first.Id.ToString(), first.Name, shifts)), accept: true);

        Assert.True(vm.HasRoster);
        Assert.NotEmpty(vm.ValidationWarnings); // 거의 모두 OFF인 근무표라 일별 인원 위반이 나온다.
        var row = vm.RosterRows.First(r => r.Staff.Id == first.Id);
        Assert.Equal((2, 1, 3), (row.DCount, row.NCount, row.TotalWorkCount));
        Assert.Equal([1, 1, 1], new[] { vm.Grid.Footer(1), vm.Grid.Footer(2), vm.Grid.Footer(3) }); // 1·2일 D, 3일 N
        Assert.Contains($"확인할 내용 {vm.ValidationWarnings.Count}건", vm.StatusMessage);
        // 규칙을 어긴 파일도 이월에 쓸 수 있게 그대로 저장한다.
        Assert.Equal(
            Snapshot(vm).OrderBy(c => c.StaffId).ThenBy(c => c.Day).ToList(),
            _dbService.GetSavedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c.StaffMemberId).ThenBy(c => c.Day).ToList());
    }

    [Fact]
    public async Task Import_ClearsEarlierDiagnosticsAndError()
    {
        var vm = await GenerateAsync(5);
        vm.DiagnosticBottlenecks.Add("이전 진단");
        vm.HasError = true;
        // 모든 직원이 파일에 있어야 건너뛴 내용이 없어 오류 표시가 남지 않는다.
        string path = WriteRosterFile(31, vm.StaffList.Select(s => (s.Id.ToString(), s.Name, new[] { "D" })).ToArray());

        await TestRosters.ImportAsync(vm, path, accept: true);

        Assert.Empty(vm.DiagnosticBottlenecks);
        Assert.False(vm.HasError);
        Assert.Contains("불러와 저장했습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_AfterPickerChange_AppliesToChosenMonthAndBecomesShownRoster()
    {
        var june = await GenerateAsync(6);
        string path = NewXlsx();
        june.ExportScheduleToExcel(path);
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;

        await TestRosters.ImportAsync(vm, path, accept: true);

        Assert.Equal((2026, 6), (vm.ShownYear, vm.ShownMonth));
        Assert.Equal("2026년 6월 근무표", vm.RosterTitle);
        Assert.Equal(30, vm.Grid.DayCount);
        Assert.Equal(30, vm.RosterRows[0].Cells.Count);
        // 5월이 아니라 불러온 6월에 저장되고 5월은 그대로다.
        Assert.Equal(vm.StaffList.Count * 31, _dbService.GetSavedSchedule(2026, 5).Count);
        Assert.Equal(vm.StaffList.Count * 30, _dbService.GetSavedSchedule(2026, 6).Count);
    }

    [Fact]
    public async Task Import_IsDisabledWhileFileIsBeingRead()
    {
        var excel = new HeldExcelService();
        var vm = new RosterViewModel(_dbService, new ControlledGenerator().Generate, excel) { SelectedYear = 2026, SelectedMonth = 5 };
        var a = vm.StaffList[0];
        string path = WriteRosterFile(31, (a.Id.ToString(), a.Name, ["D"]));

        var running = vm.ImportFromExcelCommand.ExecuteAsync(path);
        bool duringImport = vm.IsImporting;
        bool canImportDuring = vm.CanImport;
        bool canExecuteDuring = vm.ImportFromExcelCommand.CanExecute(path);
        excel.Let();
        await running;

        Assert.True(duringImport);
        Assert.False(canImportDuring);
        Assert.False(canExecuteDuring);
        Assert.False(vm.IsImporting);
        Assert.True(vm.CanImport);
    }

    [Fact]
    public async Task Import_IsRefusedWhileGenerating_AndKeepsRoster()
    {
        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);
        var first = vm.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D"]));

        vm.IsGenerating = true;
        vm.DiagnosticBottlenecks.Add("- 이전 실패의 원인");
        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Contains("계산하는 중", vm.StatusMessage);
        Assert.Empty(vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task Import_UnreadableFile_NamesTheWholePathAndKeepsRoster()
    {
        var generated = await GenerateAsync(5);
        var first = generated.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D"]));
        var vm = new RosterViewModel(_dbService, new ControlledGenerator().Generate, new LockedExcelService()) { SelectedYear = 2026, SelectedMonth = 5 };
        vm.LoadStaffAndSetupMonth();
        var before = Snapshot(vm);

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Equal(
            $"스케줄 파일을 읽지 못했습니다. 다른 프로그램에서 파일을 잠가 두었거나 읽기 권한이 없는지 확인해 주세요: {path} 화면의 스케줄은 그대로 두었습니다.",
            vm.StatusMessage);
    }

    [Fact]
    public async Task Import_FileOfAnotherMonth_SaysHowManyDaysEachHas()
    {
        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);
        var first = vm.StaffList[0];
        string path = WriteRosterFile(30, (first.Id.ToString(), first.Name, ["D"]));

        await TestRosters.ImportAsync(vm, path, accept: null);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Equal(
            "파일은 30일까지 있는데 선택한 달은 31일까지여서 다른 달의 파일로 보고 불러오지 않았습니다. 화면의 스케줄은 그대로 두었습니다.",
            vm.StatusMessage);
    }

    [Fact]
    public async Task Import_MissingFile_KeepsRosterAndShowsError()
    {
        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);

        await TestRosters.ImportAsync(vm, NewXlsx(), accept: null);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Contains("존재하지 않습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_LockedFile_KeepsRosterAndShowsError()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // 유닉스는 공유 모드로 읽기를 막지 않는다.
        }

        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);
        var first = vm.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D"]));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await TestRosters.ImportAsync(vm, path, accept: null);
        }

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Contains("읽지 못했습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_ReadOnlyOrUnreadableFile_KeepsRosterAndShowsError()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // 권한 비트는 유닉스에서만 쓴다.
        }

        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);
        var first = vm.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D"]));
        File.SetUnixFileMode(path, UnixFileMode.None);
        if (Environment.UserName == "root")
        {
            return; // 루트는 권한과 관계없이 읽을 수 있다.
        }

        await TestRosters.ImportAsync(vm, path, accept: null);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Contains("읽지 못했습니다", vm.StatusMessage);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("truncated")]
    [InlineData("columns")]
    [InlineData("otherMonth")]
    [InlineData("noStaff")]
    public async Task Import_UnusableFile_KeepsRosterAndShowsReasonInKorean(string kind)
    {
        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);
        var first = vm.StaffList[0];
        string path = NewXlsx();
        switch (kind)
        {
            case "text":
                File.WriteAllText(path, "이름,ID\n");
                break;
            case "truncated":
                new RosterExcelService().ExportScheduleToExcel(path, 2026, 5, vm.StaffList, new Dictionary<uint, Dictionary<int, string>>());
                byte[] bytes = File.ReadAllBytes(path);
                File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
                break;
            case "columns":
                XlsxTestFile.WriteSimpleSheet(path, [["직원", "메모"], ["김수간", "x"]]);
                break;
            case "otherMonth":
                path = WriteRosterFile(30, (first.Id.ToString(), first.Name, ["D"]));
                break;
            default:
                path = WriteRosterFile(31, ("9999", "모르는사람", ["D"]));
                break;
        }

        // 읽을 수 없는 파일은 저장된 근무표가 있어도 묻지 않는다.
        await TestRosters.ImportAsync(vm, path, accept: null);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.True(vm.HasRoster);
        Assert.EndsWith("화면의 스케줄은 그대로 두었습니다.", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_UnusableFile_KeepsTheSavedRoster()
    {
        var vm = await GenerateAsync(5);
        var saved = _dbService.GetSavedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).ToList();

        await TestRosters.ImportAsync(vm, WriteRosterFile(30), accept: null);

        Assert.True(vm.HasRoster);
        Assert.Equal(saved, _dbService.GetSavedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).ToList());
    }

    [Fact]
    public async Task Import_WithoutRoster_AndUnusableFile_LeavesScreenEmpty()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        vm.LoadSavedSchedule();

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(30));

        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task Import_PartialFile_ImportsAndTellsWhatWasSkipped()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        var (a, b) = (vm.StaffList[0], vm.StaffList[1]);
        string path = WriteRosterFile(31,
            (a.Id.ToString(), a.Name, ["D", "X"]),
            ("9999", "모르는사람", ["N"]),
            (a.Id.ToString(), a.Name, ["E"]));

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.True(vm.HasRoster);
        Assert.Equal([ShiftCodes.Day, ShiftCodes.Off], vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells.Take(2).Select(c => c.ShiftCode));
        Assert.Contains("일치하는 직원이 없어 건너뛴 행: 엑셀 3행 모르는사람", vm.StatusMessage);
        Assert.Contains("같은 직원이 또 나와 건너뛴 행: 엑셀 4행 " + a.Name, vm.StatusMessage);
        Assert.Contains($"알 수 없는 근무 코드라 휴무로 읽은 칸: {a.Name} 2일 'X'", vm.StatusMessage);
        Assert.Contains("파일에 없어 휴무로 채운 직원: ", vm.StatusMessage);
        Assert.Contains(b.Name, vm.StatusMessage);
        Assert.True(vm.HasError); // 일부를 건너뛰었다는 알림도 오류 색으로 눈에 띄게 한다.
        Assert.All(vm.RosterRows.First(r => r.Staff.Id == b.Id).Cells, c => Assert.Equal(ShiftCodes.Off, c.ShiftCode));
    }

    [Fact]
    public async Task Import_ManyMissingStaff_ListsFirstThreeAndCount()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        var a = vm.StaffList[0];

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(31, (a.Id.ToString(), a.Name, ["D"])));

        Assert.Contains($"외 {vm.StaffList.Count - 1 - 3}건", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_W_IsKeptOnRequestedDayAndReadAsOffOtherwise()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        var a = vm.StaffList[0];
        _dbService.SetWantedOff(a.Id, 2026, 5, 2);
        string path = WriteRosterFile(31, (a.Id.ToString(), a.Name, ["D", "W", "W"]));

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        var cells = vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells;
        Assert.Equal([ShiftCodes.Day, ShiftCodes.WantedOff, ShiftCodes.Off], cells.Take(3).Select(c => c.ShiftCode));
        Assert.Contains($"희망 휴무로 신청하지 않아 휴무로 읽은 W: {a.Name} 3일", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_OffOnRequestedDay_IsShownAsW()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        var a = vm.StaffList[0];
        _dbService.SetWantedOff(a.Id, 2026, 5, 2);

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(31, (a.Id.ToString(), a.Name, ["D", "OFF"])));

        Assert.Equal(ShiftCodes.WantedOff, vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells[1].ShiftCode);
    }

    [Fact]
    public async Task Import_NeverCreatesOrChangesStaff()
    {
        var vm = await GenerateAsync(5);
        var before = StaffSnapshot();
        var (a, b) = (vm.StaffList[0], vm.StaffList[1]);

        await TestRosters.ImportAsync(vm, WriteRosterFile(31,
            (a.Id.ToString(), "다른이름", ["D"]),
            ("9999", "새직원", ["N"]),
            ("", "또새직원", ["E"])), accept: true);
        await TestRosters.ImportAsync(new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 }, WriteRosterFile(30), accept: null);

        Assert.Equal(before, StaffSnapshot());
        Assert.Equal(before.Count, vm.StaffList.Count);
        Assert.Equal(before.Count, vm.RosterRows.Count);
        Assert.Equal(a.Name, vm.RosterRows.First(r => r.Staff.Id == a.Id).Staff.Name);
        // 이름만 바뀐 행은 ID의 직원이 받는다.
        Assert.Equal(ShiftCodes.Day, vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells[0].ShiftCode);
        Assert.Contains($"이름이 달라도 ID가 같아 그 직원으로 읽은 행: 엑셀 2행 다른이름→{a.Name}", vm.StatusMessage);

        // 이름이 다른 직원을 가리키는 행은 아무에게도 주지 않는다.
        await TestRosters.ImportAsync(vm, WriteRosterFile(31,
            (vm.StaffList[2].Id.ToString(), vm.StaffList[2].Name, ["D"]),
            (b.Id.ToString(), a.Name, ["E"])), accept: true);

        Assert.Equal(before, StaffSnapshot());
        Assert.NotEqual(ShiftCodes.Evening, vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells[0].ShiftCode);
        Assert.NotEqual(ShiftCodes.Evening, vm.RosterRows.First(r => r.Staff.Id == b.Id).Cells[0].ShiftCode);
        Assert.Contains("다른 직원의 근무일 수 있어 건너뛴 행", vm.StatusMessage);
    }

    [Fact]
    public async Task ExportThenImport_RoundTripsShiftsIncludingWAndOff()
    {
        _dbService.SetWantedOff(_dbService.GetAllStaff()[0].Id, 2026, 5, 10);
        // 희망 휴무를 지키는 근무표여야 하므로 실제 솔버로 만든다.
        var source = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5, RandomSeed = 42 };
        await TestRosters.GenerateAsync(source);
        Assert.True(source.HasRoster);
        var expected = Snapshot(source);
        Assert.Contains(expected, c => c.Code == ShiftCodes.WantedOff);
        Assert.Contains(expected, c => c.Code == ShiftCodes.Off);
        string path = NewXlsx();

        source.ExportScheduleToExcel(path);
        var target = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        await TestRosters.ImportAsync(target, path, accept: true);

        Assert.Equal(expected, Snapshot(target));
        Assert.True(target.HasRoster);
        Assert.Equal(source.ValidationWarnings.Select(w => (w.StaffMemberId, w.Day, w.IsHardViolation)), target.ValidationWarnings.Select(w => (w.StaffMemberId, w.Day, w.IsHardViolation)));
        Assert.Equal(Enumerable.Range(1, 31).Select(source.Grid.Footer), Enumerable.Range(1, 31).Select(target.Grid.Footer));
        Assert.Equal(source.RosterRows.Select(r => (r.DCount, r.ECount, r.NCount, r.MCount, r.OffCount)), target.RosterRows.Select(r => (r.DCount, r.ECount, r.NCount, r.MCount, r.OffCount)));
        Assert.DoesNotContain("건너뛴", target.StatusMessage);
        Assert.False(target.HasError);
    }

    [Fact]
    public async Task ImportedRoster_IsSavedAtOnceAndShownAgainAfterRestart()
    {
        // 원본은 5월이고 가져오는 곳은 아직 근무표가 없는 7월(31일)이라, 저장된 것은 가져온 것뿐이다.
        var source = await GenerateAsync(5);
        string path = NewXlsx();
        source.ExportScheduleToExcel(path);
        var target = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 7 };
        Assert.False(_dbService.HasSavedSchedule(2026, 7));

        await TestRosters.ImportAsync(target, path, accept: null);

        Assert.Equal(source.StaffList.Count * 31, _dbService.GetSavedSchedule(2026, 7).Count);
        var restarted = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 7 };
        restarted.LoadSavedSchedule();
        Assert.Equal(Snapshot(target), Snapshot(restarted));
        Assert.Equal(
            Snapshot(source).OrderBy(c => c.StaffId).ThenBy(c => c.Day),
            _dbService.GetSavedSchedule(2026, 7).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c.StaffMemberId).ThenBy(c => c.Day));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_WhenMonthOrStaffChangesWhileReading_IsDiscarded(bool changeMonth)
    {
        var excel = new HeldExcelService();
        var vm = new RosterViewModel(_dbService, new ControlledGenerator().Generate, excel) { SelectedYear = 2026, SelectedMonth = 5 };
        string path = WriteRosterFile(31, (vm.StaffList[0].Id.ToString(), vm.StaffList[0].Name, ["D"]));
        var previous = System.Threading.SynchronizationContext.Current;
        var ui = new QueuedContext();
        var refreshEnabled = new List<bool>();
        vm.StepMonthCommand.CanExecuteChanged += (_, _) => refreshEnabled.Add(vm.StepMonthCommand.CanExecute(1));
        System.Threading.SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var running = vm.ImportFromExcelCommand.ExecuteAsync(path);
            Assert.True(vm.IsBusy);
            Assert.Equal([false], refreshEnabled);
            vm.GenerateScheduleCommand.Execute(null);
            Assert.False(vm.IsGenerating);

            if (changeMonth)
            {
                vm.SelectedMonth = 7;
            }
            else
            {
                _dbService.RemoveStaff(vm.StaffList[^1].Id);
                vm.LoadStaffAndSetupMonth(); // 직원 탭에서 지우고 돌아온 경우
            }

            excel.Let();
            ui.RunUntil(running);
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal([false, true], refreshEnabled);
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
        Assert.Contains("불러오지 않았습니다", vm.StatusMessage);
        Assert.Equal(_dbService.GetAllStaff().Select(s => s.Id), vm.StaffList.Select(s => s.Id)); // 읽는 동안 미룬 다시 불러오기가 끝난 뒤 이루어졌다.
    }

    [Fact]
    public async Task Import_QuestionNamesWhatTheFileWillNotBring_WhenTheMonthHasARoster()
    {
        var vm = await GenerateAsync(5);
        var first = vm.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D", "X"]), ("999", "아무개", ["D"]));

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);

        var lines = vm.Prompt.Message.Split('\n');
        Assert.Equal("2026년 5월 근무표가 이미 있습니다.", lines[0]);
        Assert.Equal("파일의 근무표를 불러오면 지금 근무표는 삭제됩니다.", lines[1]);
        Assert.Contains("· 건너뛰는 행 1건", lines);
        Assert.Contains(lines, line => line.StartsWith($"· 파일에 없어 휴무로 채울 직원 {vm.StaffList.Count - 1}명: ") && line.Contains(" 외 "));
        Assert.Contains("· 알 수 없는 근무 코드라 휴무로 읽는 칸 1칸", lines);
        Assert.Equal("계속할까요?", lines[^1]);
        vm.Prompt.CancelCommand.Execute(null);
        await importing;
    }

    [Fact]
    public async Task Import_QuestionHasNoNotes_WhenTheFileIsReadAsIs()
    {
        var vm = await GenerateAsync(5);
        string path = WriteRosterFile(31, vm.StaffList.Select(s => (s.Id.ToString(), s.Name, new[] { "D" })).ToArray());

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);

        Assert.Equal("2026년 5월 근무표가 이미 있습니다.\n파일의 근무표를 불러오면 지금 근무표는 삭제됩니다.\n계속할까요?", vm.Prompt.Message);
        vm.Prompt.CancelCommand.Execute(null);
        await importing;
    }

    [Fact]
    public void NurseNames_AreKoreanOnScreenExcelAndDropdowns()
    {
        var staff = new StaffMemberEntity { Name = "가", Role = NurseRole.Newbie, TeamId = 2, TeamDisplayName = "2팀" };
        var convert = Views.NurseNameConverter.Instance;
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        Assert.Equal("신규", staff.RoleDisplayName);
        Assert.Equal("2팀", staff.TeamDisplayName);
        Assert.Equal(["리더", "일반", "신규"], new StaffManagementViewModel(_dbService).AvailableRoles.Select(role => convert.Convert(role, typeof(string), null, culture)));
        Assert.Equal(["1팀", "2팀"], new StaffManagementViewModel(_dbService).AvailableTeams.Select(team => team.Name));
    }

    public void Dispose()
    {
        _dbService.Dispose();
        foreach (var file in _files)
        {
            File.Delete(file);
        }

        if (File.Exists(_testDbPath))
        {
            try { File.Delete(_testDbPath); } catch { }
        }
    }
}

