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
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>만들기와 가져오기가 끝나면 바로 저장하고, 기존 근무표는 묻고 나서 새 근무표가 생긴 뒤에만 바꾸는 흐름.</summary>
public class AutoSaveTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;
    private const string GenerateQuestion = "2026년 5월 근무표가 이미 있습니다. 새로 만들면 지금 근무표는 삭제됩니다. 계속할까요?";
    private const string ImportQuestion = "2026년 5월 근무표가 이미 있습니다. 파일의 근무표를 불러오면 지금 근무표는 삭제됩니다. 계속할까요?";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auto_save_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public AutoSaveTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "autosave.db");
        _db = new DatabaseService(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private RosterViewModel NewVm(ControlledGenerator generator, int month = Month) =>
        new(_db, generator.Generate) { SelectedYear = Year, SelectedMonth = month };

    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromSeconds(60));

    private List<(uint Staff, int Day, string Code)> Saved(int month = Month) =>
        _db.GetSavedSchedule(Year, month).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c.StaffMemberId).ThenBy(c => c.Day).ToList();

    private static List<(uint Staff, int Day, string Code)> Shown(RosterViewModel vm) =>
        vm.RosterRows.SelectMany(r => r.Cells.Select(c => (c.StaffId, c.Day, c.ShiftCode))).OrderBy(c => c.StaffId).ThenBy(c => c.Day).ToList();

    private static List<(uint Staff, int Day, string Code)> Cells(ScheduleResult result) =>
        result.Assignments.SelectMany(a => a.Value.Select(d => (Staff: a.Key, Day: d.Key, Code: d.Value))).OrderBy(c => c.Staff).ThenBy(c => c.Day).ToList();

    // 저장된 근무표가 있는 달에서 처음 만들기까지 마친 뒤의 화면.
    private async Task<(RosterViewModel Vm, ControlledGenerator Gen, List<(uint Staff, int Day, string Code)> Old)> WithSavedRosterAsync(int month = Month)
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen, month);
        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));
        Assert.True(vm.HasRoster);
        return (vm, gen, Saved(month));
    }

    private static ScheduleResult Infeasible(string message = "모든 규칙을 지키는 근무표가 없습니다.") => new()
    {
        Year = Year,
        Month = Month,
        IsFeasible = false,
        ErrorMessage = message,
        DiagnosticBottlenecks = ["5월 3일에는 저녁 근무자를 채울 수 없습니다."],
    };

    private static ScheduleResult Alternative() => TestRosters.Solved(Month, seed: 7);

    // 확인할 저장 실패를 만든다. 20일 칸을 넣는 순간 실패하므로 지우기와 일부 넣기가 끝난 뒤에 실패한다.
    private void MakeSavingFailAtDay20()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("CREATE TRIGGER FailOnDay20 BEFORE INSERT ON ConfirmedScheduleEntity WHEN NEW.Day = 20 BEGIN SELECT RAISE(ABORT, '저장 실패 시험'); END");
    }

    [Fact]
    public void Solved_RostersWithDifferentSeedsDiffer()
    {
        Assert.NotEqual(Cells(TestRosters.Solved(Month)), Cells(Alternative()));
    }

    [Fact]
    public async Task Generate_SavesAtOnce_WithoutAskingWhenTheMonthHasNoRoster()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);

        // 묻는 창이 뜨면 끝나지 않으므로 시간 안에 끝난다는 것이 묻지 않았다는 증거다.
        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.False(vm.IsPromptOpen);
        Assert.Equal(1, gen.Calls);
        Assert.True(vm.HasRoster);
        Assert.Equal(Cells(TestRosters.Solved(Month)), Saved());
        Assert.Equal(Shown(vm), Saved());
        Assert.Contains("저장했습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Generate_AsksBeforeTheSolverStarts_AndCancelChangesNothing()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        string status = vm.StatusMessage;
        var rows = vm.RosterRows;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.IsPromptOpen);
        Assert.Equal(GenerateQuestion, vm.PromptMessage);
        Assert.Equal("삭제하고 새로 만들기", vm.PromptAcceptLabel);
        Assert.Equal(1, gen.Calls); // 솔버는 아직 시작하지 않았다.
        Assert.False(vm.IsGenerating);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanImport);
        Assert.False(vm.RefreshMonthCommand.CanExecute(null));

        vm.CancelPromptCommand.Execute(null);
        await Within(generation);

        Assert.False(vm.IsPromptOpen);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, gen.Calls);
        Assert.Equal(old, Saved());
        Assert.Same(rows, vm.RosterRows);
        Assert.Equal(status, vm.StatusMessage);
        Assert.True(vm.HasRoster);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Generate_Accepted_DeletesTheOldRosterOnlyWhenTheNewOneExists()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        gen.Hold();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);

        Assert.False(vm.IsPromptOpen);
        Assert.False(vm.HasRoster); // 계산 중에는 저장된 근무표로 보이지 않는다.
        Assert.Equal(old, Saved()); // 새 근무표가 나오기 전에는 기존 근무표가 그대로 있다.

        gen.Let();
        await Within(generation);

        Assert.Equal(2, gen.Calls);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
        Assert.True(vm.HasRoster);
        Assert.Contains("저장했습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_DoesNotAskForAMonthWithoutARoster_EvenIfAnotherMonthHasOne()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        vm.SelectedMonth = 8;

        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.False(vm.IsPromptOpen);
        Assert.Equal(2, gen.Calls);
        Assert.Equal(old, Saved(5));
        Assert.NotEmpty(Saved(8));
    }

    [Fact]
    public async Task Generate_Failure_KeepsTheSavedRosterAndShowsItAgain()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Infeasible();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasRoster);
        Assert.True(vm.HasError);
        Assert.Contains("저장된 근무표를 그대로 보여 줍니다", vm.StatusMessage);
        Assert.NotEmpty(vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task Generate_Failure_WithoutASavedRoster_SavesNothing()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);

        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task Generate_StoppedBeforeAnyResult_KeepsTheSavedRoster()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = new ScheduleResult { Year = Year, Month = Month, StoppedByUser = true, ErrorMessage = "스케줄을 하나도 찾기 전에 생성을 멈췄습니다." };
        gen.HoldUntilStopped();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        vm.StopGenerationCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("멈췄습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_StoppedAfterAResult_SavesThatResult()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        gen.Result.IsOptimal = false; // 끝까지 풀지 않고 멈춘 결과
        gen.HoldUntilStopped();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        Assert.Equal(old, Saved());
        vm.StopGenerationCommand.Execute(null);
        await Within(generation);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Contains("멈췄", vm.StatusMessage);
        Assert.Contains("저장했습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_IntermediateResults_AreShownButNeverSaved(bool hadSavedRoster)
    {
        var gen = new ControlledGenerator { Result = Infeasible(), Intermediate = Alternative().Assignments };
        var vm = NewVm(gen);
        List<(uint Staff, int Day, string Code)> old = [];
        if (hadSavedRoster)
        {
            _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
            vm.LoadSavedSchedule();
            old = Saved();
        }

        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        if (hadSavedRoster)
        {
            vm.AcceptPromptCommand.Execute(null);
        }

        await TestRosters.WaitUntil(() => vm.IsGenerating && vm.StatusMessage.Contains("더 공정한"));
        Assert.Equal(Cells(Alternative()), Shown(vm));
        Assert.Equal(old, Saved()); // 화면에는 중간 결과가 보여도 저장하지 않는다.

        gen.Let();
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_StaffChangedWhileRunning_DiscardsTheResultAndShowsTheSavedRosterAgain(bool delete)
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        var changed = vm.StaffList.First(s => s.Role == NurseRole.General);
        gen.Result = Alternative();
        gen.Hold();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        if (delete)
        {
            _db.DeleteStaff(changed.Id); // 그 직원의 저장된 칸도 함께 지워진다.
        }
        else
        {
            var edited = _db.GetAllStaff().First(s => s.Id == changed.Id);
            edited.MaxConsecutiveDays = 1;
            _db.UpdateStaff(edited);
        }

        var savedWhileRunning = Saved();
        gen.Let();
        await Within(generation);

        Assert.True(vm.HasError);
        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(savedWhileRunning, Saved()); // 새 근무표를 저장하지 않았다.
        Assert.NotEmpty(Saved());
        Assert.Equal(savedWhileRunning, Shown(vm));
        Assert.True(vm.HasRoster);
        Assert.Equal(_db.GetAllStaff().Select(s => (s.Id, s.MaxConsecutiveDays)), vm.StaffList.Select(s => (s.Id, s.MaxConsecutiveDays)));
    }

    [Fact]
    public async Task Generate_ResultBreakingAHardRule_IsNotSavedAndKeepsTheSavedRoster()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        var broken = Alternative();
        var leader = vm.StaffList.First(s => s.Role == NurseRole.Leader);
        broken.Assignments[leader.Id][1] = ShiftCodes.Evening; // 리더에게 저녁 근무
        gen.Result = broken;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 않았습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_ResultBreakingAHardRule_WithoutASavedRoster_SavesNothing()
    {
        var broken = Alternative();
        var gen = new ControlledGenerator { Result = broken };
        var vm = NewVm(gen);
        broken.Assignments[vm.StaffList.First(s => s.Role == NurseRole.Leader).Id][1] = ShiftCodes.Evening;

        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task Generate_SaveError_IsShownAndTheOldRosterStays()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.AcceptPromptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
        Assert.Contains("저장 실패 시험", vm.StatusMessage);
        Assert.DoesNotContain("저장했습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_SaveError_WithoutASavedRoster_DoesNotClaimItWasSaved()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        var vm = NewVm(gen);
        MakeSavingFailAtDay20();

        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
        Assert.DoesNotContain("저장했습니다", vm.StatusMessage);
    }

    private string ExportedAlternative()
    {
        string path = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), Alternative().Assignments);
        return path;
    }

    [Fact]
    public async Task Import_AsksAfterTheFileWasRead_AndCancelChangesNothing()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        string status = vm.StatusMessage;
        var rows = vm.RosterRows;

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.IsPromptOpen);

        Assert.Equal(ImportQuestion, vm.PromptMessage);
        Assert.Equal("삭제하고 불러오기", vm.PromptAcceptLabel);
        Assert.False(vm.IsImporting); // 파일은 이미 읽었다.
        Assert.True(vm.IsBusy);
        Assert.Equal(old, Saved());

        vm.CancelPromptCommand.Execute(null);
        await Within(importing);

        Assert.Equal(old, Saved());
        Assert.Same(rows, vm.RosterRows);
        Assert.Equal(status, vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Import_Accepted_ReplacesTheSavedRoster()
    {
        var (vm, _, old) = await WithSavedRosterAsync();

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.AnswerPromptAsync(vm, accept: true);
        await Within(importing);

        Assert.NotEqual(old, Saved());
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
        Assert.Contains("불러와 저장했습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_WithoutASavedRoster_SavesWithoutAsking()
    {
        var vm = NewVm(new ControlledGenerator());

        await Within(vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative()));

        Assert.False(vm.IsPromptOpen);
        Assert.Equal(Cells(Alternative()), Saved());
    }

    [Fact]
    public async Task Import_SaveError_IsShownAndTheOldRosterStays()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        MakeSavingFailAtDay20();

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.AnswerPromptAsync(vm, accept: true);
        await Within(importing);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
        Assert.DoesNotContain("불러와 저장했습니다", vm.StatusMessage);
    }

    [Fact]
    public void Restart_ShowsTheSavedRosterOfTheCurrentMonth()
    {
        var today = DateTime.Today;
        var staff = _db.GetAllStaff();
        _db.ReplaceSavedSchedule(today.Year, today.Month, staff.ToDictionary(s => s.Id, s => new Dictionary<int, string> { [1] = ShiftCodes.Day }));

        var restarted = new RosterViewModel(_db);

        Assert.True(restarted.HasRoster);
        Assert.Equal($"{today.Year}년 {today.Month}월 근무표", restarted.RosterTitle);
        Assert.Equal(staff.Count, restarted.RosterRows.Count);
        Assert.All(restarted.RosterRows, row => Assert.Equal(ShiftCodes.Day, row.Cells[0].ShiftCode));
        Assert.Contains("저장된 근무표를 불러왔습니다", restarted.StatusMessage);
    }

    [Fact]
    public void TabChangesAndRefresh_ShowTheSavedRosterOfTheMonth()
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.RefreshMonthCommand.Execute(null);
        var expected = Shown(main.RosterVm);
        Assert.NotEmpty(expected);

        foreach (var leave in new[] { main.SwitchToStaffTabCommand, main.SwitchToWantedOffTabCommand, main.SwitchToColorsTabCommand })
        {
            leave.Execute(null);
            main.SwitchToRosterTabCommand.Execute(null);

            Assert.True(main.IsRosterTab);
            Assert.True(main.RosterVm.HasRoster);
            Assert.Equal(expected, Shown(main.RosterVm));
        }

        main.RosterVm.RefreshMonthCommand.Execute(null);
        Assert.Equal(expected, Shown(main.RosterVm));
    }

    [Fact]
    public void SavedRosterThatNoLongerFits_ShowsWarningsAndSuggestsGeneratingAgain()
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db);
        var roster = main.RosterVm;
        roster.SelectedYear = Year;
        roster.SelectedMonth = Month;
        roster.RefreshMonthCommand.Execute(null);
        Assert.Empty(roster.ValidationWarnings);
        var saved = Saved();

        // 직원 화면이나 희망 휴무 화면에서 근무하는 날을 희망 휴무로 바꾼 경우.
        var worker = roster.RosterRows.SelectMany(r => r.Cells).First(c => ShiftCodes.IsWorking(c.ShiftCode));
        main.SwitchToWantedOffTabCommand.Execute(null);
        _db.SetWantedOff(worker.StaffId, Year, Month, worker.Day);
        main.SwitchToRosterTabCommand.Execute(null);

        Assert.NotEmpty(roster.ValidationWarnings);
        Assert.Contains(roster.ValidationWarnings, w => w.StaffMemberId == worker.StaffId && w.Day == worker.Day);
        Assert.Contains("새로 만들어", roster.StatusMessage);
        Assert.Contains($"확인할 내용 {roster.ValidationWarnings.Count}건", roster.StatusMessage);
        Assert.True(roster.RosterRows.SelectMany(r => r.Cells).First(c => c.StaffId == worker.StaffId && c.Day == worker.Day).HasWarning);
        Assert.Equal(saved, Saved());
    }

    [Fact]
    public void NightDelegateChoices_SurviveReloadsForStaffWhoStillExist()
    {
        var vm = new RosterViewModel(_db) { SelectedYear = Year, SelectedMonth = Month };
        var unchecked1 = vm.NightDelegateList[0].Staff.Id;
        var removed = vm.NightDelegateList[1].Staff.Id;
        vm.NightDelegateList[0].IsSelected = false;
        vm.NightDelegateList[1].IsSelected = false;
        _db.DeleteStaff(removed);
        _db.AddStaff(new StaffMemberEntity { Name = "새직원", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 });

        vm.LoadStaffAndSetupMonth();

        Assert.False(vm.NightDelegateList.First(d => d.Staff.Id == unchecked1).IsSelected);
        Assert.DoesNotContain(vm.NightDelegateList, d => d.Staff.Id == removed);
        Assert.True(vm.NightDelegateList.First(d => d.Staff.Name == "새직원").IsSelected);
        Assert.Equal(vm.NightDelegateList.Count - 1, vm.SelectedNightDelegateCount);
        Assert.Single(vm.NightDelegateList, d => !d.IsSelected);
    }

    private static (string, int, int, int) Describe(PreviousMonthCarryover c) =>
        (string.Join(",", c.Last4DaysShifts), c.ConsecutiveWorkDaysAtMonthEnd, c.ConsecutiveNightsAtMonthEnd, c.OffDaysAfterLastNightAtMonthEnd);

    [Fact]
    public async Task Carryover_UsesAMonthThatWasSavedAutomatically()
    {
        var april = new RosterViewModel(_db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = 4 };
        await Within(april.GenerateScheduleCommand.ExecuteAsync(null));
        var staff = _db.GetAllStaff();
        var carryover = _db.GetCarryover(Year, Month, staff);

        foreach (var member in staff)
        {
            var expected = CarryoverCalculator.Calculate(member.Id, april.RosterRows.First(r => r.Staff.Id == member.Id).Cells.ToDictionary(c => c.Day, c => c.ShiftCode), 30);
            Assert.Equal(Describe(expected), Describe(carryover[member.Id]));
        }

        Assert.Contains(carryover.Values, c => c.ConsecutiveWorkDaysAtMonthEnd > 0 || c.OffDaysAfterLastNightAtMonthEnd > 0);

        // 실제 솔버가 4월 저장본을 이어받아 5월을 만든다. 규칙 검사기도 같은 이월로 위반이 없다고 본다.
        var may = new RosterViewModel(_db) { SelectedYear = Year, SelectedMonth = Month, RandomSeed = 42 };
        await Within(may.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.True(may.HasRoster);
        Assert.False(may.HasError);
        Assert.Empty(may.ValidationWarnings);
        Assert.Empty(RosterValidator.ValidateRoster(
            Year, Month, staff, may.RosterRows.ToDictionary(r => r.Staff.Id, r => r.Cells.ToDictionary(c => c.Day, c => c.ShiftCode)),
            [], staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(), carryover));
    }

    [Fact]
    public void ThereIsNoConfirmStepOrCellEditingLeft()
    {
        var names = typeof(RosterViewModel).GetMembers().Select(m => m.Name)
            .Concat(typeof(RosterCellViewModel).GetMembers().Select(m => m.Name))
            .Concat(typeof(MainViewModel).GetMembers().Select(m => m.Name))
            .ToList();

        Assert.DoesNotContain(names, n => n.Contains("Confirm", StringComparison.OrdinalIgnoreCase) && n != "ConfirmedScheduleEntity");
        Assert.DoesNotContain(names, n => n is "TryEditCell" or "IsManualEdit" or "HasCandidate" or "IsUnconfirmedCandidate");
    }
}
