using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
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
    private const string ReplaceQuestion = "2026년 5월 근무표가 이미 있습니다.\n새로 만들면 지금 근무표는 삭제됩니다.\n계속할까요?";
    private const string MissingPreviousFacts = "2026년 4월 근무표가 저장되어 있지 않습니다.\n전월 근무를 몰라 모두 쉬었다고 보고 만듭니다.\n월초의 연속 근무 일수와 밤 근무 뒤 휴무가\n실제와 어긋날 수 있습니다.\n전월을 고른 뒤 '파일에서 불러오기'로\n엑셀 파일의 근무표를 가져올 수 있습니다.";

    // 5월 근무표가 있고 4월 근무표는 없는 흔한 경우: 두 가지를 한 번에 묻는다.
    private const string GenerateQuestion = "2026년 5월 근무표가 이미 있습니다.\n새로 만들면 지금 근무표는 삭제됩니다.\n\n" + MissingPreviousFacts + "\n계속할까요?";
    private const string ImportQuestion = "2026년 5월 근무표가 이미 있습니다.\n파일의 근무표를 불러오면 지금 근무표는 삭제됩니다.\n계속할까요?";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auto_save_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public AutoSaveTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "autosave.db");
        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private RosterViewModel NewVm(ControlledGenerator generator, int month = Month) =>
        new(_db, generator.Generate) { SelectedYear = Year, SelectedMonth = month };

    // 끝나지 않는 테스트를 막는 한도일 뿐이다. 실제 솔버를 쓰는 테스트는 느린 환경에서 1분을 넘길 수 있다.
    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromMinutes(5));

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
        await Within(TestRosters.GenerateAsync(vm));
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
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);

        // 묻는 창이 뜨면 끝나지 않으므로 시간 안에 끝난다는 것이 묻지 않았다는 증거다.
        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.False(vm.Prompt.IsOpen);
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

        Assert.True(vm.Prompt.IsOpen);
        Assert.Equal(GenerateQuestion, vm.Prompt.Message);
        Assert.Equal("삭제하고 새로 만들기", vm.Prompt.AcceptLabel);
        Assert.Equal(1, gen.Calls); // 솔버는 아직 시작하지 않았다.
        Assert.False(vm.IsGenerating);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanImport);
        Assert.False(vm.StepMonthCommand.CanExecute(1));

        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);

        Assert.False(vm.Prompt.IsOpen);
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
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);

        Assert.False(vm.Prompt.IsOpen);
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
        TestRosters.SavePreviousMonthAllOff(_db, Year, 8);

        await Within(vm.GenerateScheduleCommand.ExecuteAsync(null));

        Assert.False(vm.Prompt.IsOpen);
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
        vm.Prompt.AcceptCommand.Execute(null);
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

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
        Assert.DoesNotContain("저장된 근무표", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_StoppedBeforeAnyResult_KeepsTheSavedRoster()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = new ScheduleResult { Year = Year, Month = Month, StoppedByUser = true, ErrorMessage = "스케줄을 하나도 찾기 전에 생성을 멈췄습니다." };
        gen.HoldUntilStopped();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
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
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        Assert.Equal(old, Saved());
        vm.StopGenerationCommand.Execute(null);
        await Within(generation);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Contains("생성을 멈추고 지금까지 찾은", vm.StatusMessage);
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
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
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
            vm.Prompt.AcceptCommand.Execute(null);
        }

        await TestRosters.WaitUntil(() => vm.IsGenerating && vm.StatusMessage.Contains("더 공정한"));
        Assert.DoesNotContain("후보", vm.StatusMessage);
        Assert.Contains("지금 멈추면 화면의 스케줄을 저장합니다", vm.StatusMessage);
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
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        if (delete)
        {
            _db.RemoveStaff(changed.Id); // 그 직원의 저장된 칸도 함께 지워진다.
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
        vm.Prompt.AcceptCommand.Execute(null);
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

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.True(vm.HasError);
        Assert.DoesNotContain("저장된 근무표", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_SaveError_IsShownAndTheOldRosterStays()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.StartsWith("근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 이전에 저장된 근무표를 그대로 보여 줍니다. (원인: ", vm.StatusMessage);
        Assert.Contains("저장 실패 시험", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_SaveError_WithoutASavedRoster_DoesNotClaimItWasSaved()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        var vm = NewVm(gen);
        MakeSavingFailAtDay20();

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasRoster);
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
        Assert.DoesNotContain("저장했습니다", vm.StatusMessage);
        Assert.DoesNotContain("저장된 근무표", vm.StatusMessage);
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
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);

        Assert.Equal(ImportQuestion, vm.Prompt.Message);
        Assert.Equal("삭제하고 불러오기", vm.Prompt.AcceptLabel);
        Assert.False(vm.IsImporting); // 파일은 이미 읽었다.
        Assert.True(vm.IsBusy);
        Assert.Equal(old, Saved());

        vm.Prompt.CancelCommand.Execute(null);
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

        Assert.False(vm.Prompt.IsOpen);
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

    // 전월 근무표 ------------------------------------------------------------------

    [Fact]
    public async Task Generate_AsksOnceWithBothFacts_WhenReplacingAndThePreviousMonthIsMissing()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.Equal("기존 근무표를 삭제할까요?", vm.Prompt.Title);
        Assert.Equal(GenerateQuestion, vm.Prompt.Message);
        Assert.Equal("삭제하고 새로 만들기", vm.Prompt.AcceptLabel);
        Assert.Equal(1, gen.Calls);
        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);
        Assert.Equal(1, gen.Calls); // 질문은 한 번뿐이다. 취소하면 두 번째 질문도 없다.
        Assert.False(vm.Prompt.IsOpen);
    }

    [Fact]
    public async Task Generate_AsksOnlyAboutReplacing_WhenThePreviousMonthIsSaved()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.Equal(ReplaceQuestion, vm.Prompt.Message);
        Assert.DoesNotContain("전월", vm.Prompt.Message);
        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);
    }

    [Fact]
    public async Task Generate_WarnsBeforeStarting_WhenThePreviousMonthHasNoRoster_AndCancelChangesNothing()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        string status = vm.StatusMessage;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.Prompt.IsOpen);
        Assert.Equal("전월 근무표가 없습니다", vm.Prompt.Title);
        Assert.Equal(MissingPreviousFacts + "\n그대로 만들까요?", vm.Prompt.Message);
        Assert.Equal("그대로 만들기", vm.Prompt.AcceptLabel);
        Assert.Contains("연속 근무", vm.Prompt.Message);
        Assert.Contains("밤 근무 뒤 휴무", vm.Prompt.Message);
        Assert.Contains("엑셀", vm.Prompt.Message);
        Assert.Equal(0, gen.Calls); // 솔버는 아직 시작하지 않았다.
        Assert.False(vm.IsGenerating);

        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);

        Assert.Equal(0, gen.Calls);
        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.Equal(status, vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Generate_WithoutAPreviousMonth_RunsAfterTheUserChoosesToContinue()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(1, gen.Calls);
        Assert.Equal(Cells(TestRosters.Solved(Month)), Saved());
    }

    [Fact]
    public void Generate_JanuaryNamesDecemberOfThePreviousYear()
    {
        var vm = NewVm(new ControlledGenerator(), month: 1);

        _ = vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.StartsWith("2025년 12월 근무표가 저장되어 있지 않습니다.", vm.Prompt.Message);
        vm.Prompt.CancelCommand.Execute(null);
    }

    // 계산하는 동안 바뀐 입력 ---------------------------------------------------

    // 저장된 근무표가 있는 달에서 계산을 시작해 붙잡아 둔 상태. 계산이 끝나기 전에 입력을 바꾸는 시험이 쓴다.
    private async Task<(RosterViewModel Vm, ControlledGenerator Gen, List<(uint Staff, int Day, string Code)> Old, Task Generation)> RunningOverSavedRosterAsync()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        return (vm, gen, old, generation);
    }

    private void AssertDiscarded(RosterViewModel vm, List<(uint Staff, int Day, string Code)> old, string reason)
    {
        Assert.True(vm.HasError);
        Assert.Contains(reason, vm.StatusMessage);
        Assert.Contains("결과를 쓰지 않았습니다", vm.StatusMessage);
        Assert.Contains("저장된 근무표를 그대로 보여 줍니다", vm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm).Select(c => c.Code == ShiftCodes.WantedOff ? (c.Staff, c.Day, ShiftCodes.Off) : c)); // 희망 휴무인 휴무 칸은 W로 보인다.
        Assert.True(vm.HasRoster);
    }

    [Fact]
    public async Task Generate_WantedOffChangedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day); // 다른 탭에서 새 결과가 일하는 날을 쉬는 날로 바꾼다.

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "희망 휴무가 바뀌어");
    }

    [Fact]
    public async Task Generate_TeamAddedWhileRunning_DiscardsTheResult()
    {
        // 새 팀에는 근무자가 없어 결과가 지금 규칙을 어긴다.
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        Assert.Equal(["1팀", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.Null(_db.AddTeam("셋째팀"));

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "팀이 바뀌어");
        Assert.Equal(["1팀", "2팀", "셋째팀"], vm.Teams.Select(t => t.Name)); // 화면도 지금 팀으로 다시 불러온다.
    }

    [Fact]
    public async Task Generate_TeamDeletedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        Assert.Null(_db.AddTeam("빈팀"));
        vm.LoadStaffAndSetupMonth();
        Assert.Equal(3, vm.Teams.Count);
        gen.Result = Alternative();
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        Assert.Null(_db.DeleteTeam(3));

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "팀이 바뀌어");
        Assert.Equal(["1팀", "2팀"], vm.Teams.Select(t => t.Name));
    }

    [Fact]
    public async Task Generate_TeamRenamedWhileRunning_KeepsTheResultAndShowsTheNewName()
    {
        // 모델도 규칙도 팀 이름과 무관하므로 계산한 결과를 그대로 저장한다.
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        Assert.Null(_db.RenameTeam(1, "내과"));

        gen.Let();
        await Within(generation);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.NotEqual(old, Saved());
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 1 && s.TeamDisplayName == "내과");
    }

    [Fact]
    public async Task Generate_TeamRenamedAndWantedOffChangedWhileRunning_DiscardsForTheWantedOffAndShowsTheNewName()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day);
        Assert.Null(_db.RenameTeam(1, "내과"));

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "희망 휴무가 바뀌어");
        Assert.DoesNotContain("팀이 바뀌어", vm.StatusMessage); // 이름만 바뀐 것은 바뀐 입력이 아니다.
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 1 && s.TeamDisplayName == "내과");
    }

    [Fact]
    public async Task Generate_TeamRenamedWhileAsking_StillGeneratesAndShowsTheNewName()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        int calls = gen.Calls;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.True(vm.Prompt.IsOpen);
        Assert.Null(_db.RenameTeam(2, "외과"));

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(calls + 1, gen.Calls);
        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(["1팀", "외과"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 2 && s.TeamDisplayName == "외과");
    }

    [Fact]
    public async Task Generate_TeamRenamedWhileAsking_SendsTheNewNameToTheEngine()
    {
        // 만들지 못한 이유는 엔진이 받은 팀 이름으로 쓰인다.
        var (vm, gen, _) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.Null(_db.RenameTeam(2, "외과"));

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(["1팀", "외과"], gen.LastRequest!.Teams.Select(t => t.Name));
    }

    [Fact]
    public async Task Generate_TeamRenamedWhileRunningAndNoRosterFound_DoesNotShowReasonsWithTheOldName()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        gen.Result = new ScheduleResult { IsFeasible = false, ErrorMessage = "만들 수 없음", DiagnosticBottlenecks = ["[2팀 인력 부족]"] };
        Assert.Null(_db.RenameTeam(2, "외과"));

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "팀이 바뀌어");
        Assert.DoesNotContain(vm.DiagnosticBottlenecks, b => b.Contains("2팀"));
        Assert.Equal(["1팀", "외과"], vm.Teams.Select(t => t.Name));
    }

    [Fact]
    public async Task Import_TeamRenamedWhileAsking_StillImportsAndShowsTheNewName()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);
        Assert.Null(_db.RenameTeam(1, "내과"));

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(importing);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
    }

    [Fact]
    public async Task Import_TeamAddedWhileAsking_DoesNotImport()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);
        Assert.Null(_db.AddTeam("셋째팀"));

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(importing);

        Assert.True(vm.HasError);
        Assert.Equal(old, Saved());
    }

    [Theory]
    [InlineData(1, 2, 3)]
    [InlineData(3, 8, 9)]
    [InlineData(4, 11, 12)]
    public async Task Generate_MinimumStaffFollowsTheNumberOfTeams(int teams, int staffCount, int required)
    {
        // 팀 수에 맞춰 팀을 늘리거나(직원이 없는 팀) 줄이고(직원을 1팀으로 옮김), 직원을 모자라게 줄인다.
        for (int i = _db.GetTeams().Count; i < teams; i++)
        {
            Assert.Null(_db.AddTeam($"추가{i}"));
        }

        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == 2 && teams < 2))
        {
            member.TeamId = 1;
            _db.UpdateStaff(member);
        }

        if (teams < 2)
        {
            Assert.Null(_db.DeleteTeam(2));
        }

        foreach (var member in _db.GetAllStaff().Skip(staffCount))
        {
            _db.RemoveStaff(member.Id);
        }

        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Equal(0, gen.Calls);
        Assert.Equal($"최소 {required}명 이상의 간호사가 필요합니다.", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_WantedOffOfAnotherMonthChangedWhileRunning_StillSaves()
    {
        var (vm, gen, _, generation) = await RunningOverSavedRosterAsync();
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month + 1, 3);

        gen.Let();
        await Within(generation);

        Assert.False(vm.HasError);
        Assert.Equal(Cells(Alternative()), Saved());
    }

    [Fact]
    public async Task Generate_ErrorObjectFromTheEngine_ShowsItsTextThenTheSavedRosterNoteAndKeepsTheCauses()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = new ScheduleResult
        {
            Year = Year,
            Month = Month,
            Error = GenerationErrors.ModelFailed("ModelInvalid", "first", Year, Month),
            DiagnosticBottlenecks = ["- 원인"],
        };

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.True(vm.HasError);
        Assert.Equal("근무표 모델을 만들지 못했습니다(솔버 상태: ModelInvalid). 개발자에게 알려 주세요. 저장된 근무표를 그대로 보여 줍니다.", vm.StatusMessage);
        Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);
        Assert.Equal(old, Saved());

        // 다른 탭에 다녀와도 같은 문장과 원인이 남는다.
        vm.LoadStaffAndSetupMonth();
        Assert.Equal("근무표 모델을 만들지 못했습니다(솔버 상태: ModelInvalid). 개발자에게 알려 주세요. 저장된 근무표를 그대로 보여 줍니다.", vm.StatusMessage);
        Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task Generate_TooFewStaff_SaysSoAndReplacesTheCausesOfAnEarlierFailure()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);
        await Within(TestRosters.GenerateAsync(vm));
        Assert.NotEmpty(vm.DiagnosticBottlenecks);
        foreach (var staff in vm.StaffList.Skip(5).ToList())
        {
            _db.RemoveStaff(staff.Id);
        }

        vm.LoadStaffAndSetupMonth();
        int calls = gen.Calls;
        await Within(TestRosters.GenerateAsync(vm));

        Assert.Equal(calls, gen.Calls);
        Assert.True(vm.HasError);
        Assert.Equal("최소 6명 이상의 간호사가 필요합니다.", vm.StatusMessage);
        Assert.Empty(vm.DiagnosticBottlenecks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_StaffChanged_ReplacesTheCausesOfAnEarlierFailure(bool whileCalculating)
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        gen.Result = Infeasible();
        await Within(TestRosters.GenerateAsync(vm));
        Assert.NotEmpty(vm.DiagnosticBottlenecks);
        int calls = gen.Calls;

        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        if (whileCalculating)
        {
            vm.Prompt.AcceptCommand.Execute(null);
            await TestRosters.WaitUntil(() => gen.Calls == calls + 1);
        }

        _db.AddStaff(new StaffMemberEntity { Name = "새직원", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });
        if (!whileCalculating)
        {
            vm.Prompt.AcceptCommand.Execute(null);
        }

        gen.Let();
        await Within(generation);

        Assert.True(vm.HasError);
        Assert.StartsWith(whileCalculating ? "스케줄을 계산하는 동안 직원 정보가 바뀌어" : "묻는 동안 달이나 직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Empty(vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task Failure_IsForgottenAfterALaterSuccess()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        gen.Result = new ScheduleResult { Year = Year, Month = Month, ErrorMessage = "만들 수 없습니다.", DiagnosticBottlenecks = ["- 원인"] };
        await Within(TestRosters.GenerateAsync(vm));
        Assert.True(vm.HasError);

        gen.Result = Alternative();
        await Within(TestRosters.GenerateAsync(vm));
        Assert.False(vm.HasError);
        vm.LoadStaffAndSetupMonth();

        Assert.False(vm.HasError);
        Assert.Empty(vm.DiagnosticBottlenecks);
        Assert.Contains("불러왔습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_DiscardedWhileAnotherQuestionIsOpen_ShowsTheSavedRosterAndReloadsAfterTheAnswer()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        await TestRosters.WaitUntil(() => gen.Calls == 2); // 계산이 시작되기 전의 알림은 지난 계산의 것이라 버려진다.
        gen.LastProgress!(new ScheduleProgress { SolutionCount = 1, Assignments = Alternative().Assignments });
        await TestRosters.WaitUntil(() => Shown(vm).SequenceEqual(Cells(Alternative())));
        var edited = _db.GetAllStaff().First(s => s.Role == NurseRole.General);
        edited.MaxConsecutiveDays = 1;
        _db.UpdateStaff(edited);
        var question = vm.Prompt.AskAsync("직원 삭제", "삭제할까요?", "삭제"); // 직원 탭의 질문

        gen.Let();
        await Within(generation);

        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(old, Shown(vm)); // 저장하지 않은 중간 결과가 남지 않는다.
        Assert.Equal(old, Saved());

        vm.Prompt.CancelCommand.Execute(null);
        await Within(question);

        Assert.Equal(1, vm.StaffList.First(s => s.Id == edited.Id).MaxConsecutiveDays);
        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_FinishedWhileAnotherQuestionIsOpen_TellsTheUserAndKeepsTheRoster()
    {
        var (saved, _, old) = await WithSavedRosterAsync();
        string path = Path.Combine(Path.GetTempPath(), $"test_nested_{Guid.NewGuid():N}.xlsx");
        try
        {
            saved.ExportScheduleToExcel(path);
            var excel = new HeldExcelService();
            var vm = new RosterViewModel(_db, new ControlledGenerator().Generate, excel) { SelectedYear = Year, SelectedMonth = Month };
            vm.LoadStaffAndSetupMonth();
            var import = vm.ImportFromExcelCommand.ExecuteAsync(path);
            var question = vm.Prompt.AskAsync("직원 삭제", "삭제할까요?", "삭제");

            excel.Let();
            await Within(import);

            Assert.True(vm.HasError);
            Assert.Contains("질문에 답한 뒤 다시 불러와 주세요", vm.StatusMessage);
            Assert.True(vm.Prompt.IsOpen);
            Assert.Equal("직원 삭제", vm.Prompt.Title);
            Assert.Equal(old, Saved());
            vm.Prompt.CancelCommand.Execute(null);
            await Within(question);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Failure_IsStillShownAfterReturningFromAnotherTab_AndWhenItsMonthIsShownAgain()
    {
        var generator = new ControlledGenerator
        {
            Result = new ScheduleResult { Year = Year, Month = Month, ErrorMessage = "만들 수 없습니다.", DiagnosticBottlenecks = ["- 원인"] },
        };
        var vm = new RosterViewModel(_db, generator.Generate) { SelectedYear = Year, SelectedMonth = Month };
        await Within(TestRosters.GenerateAsync(vm));
        string message = vm.StatusMessage;
        Assert.StartsWith("만들 수 없습니다.", message);

        for (int visit = 0; visit < 2; visit++)
        {
            _db.SetWantedOff(vm.StaffList[0].Id, Year, Month, 10 + visit); // 희망 휴무 탭에서 고치고
            vm.LoadStaffAndSetupMonth(); // 근무표 탭으로 돌아온 경우

            Assert.Equal(message, vm.StatusMessage);
            Assert.True(vm.HasError);
            Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);
        }

        // 다른 달에는 보이지 않고, 그 달을 다시 보면 돌아온다. 다시 만들면 바뀐다.
        vm.StepMonthCommand.Execute(1);
        Assert.False(vm.HasError);
        Assert.Empty(vm.DiagnosticBottlenecks);
        vm.StepMonthCommand.Execute(-1);
        Assert.True(vm.HasError);
        Assert.Equal(message, vm.StatusMessage);
        Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task FileError_ReplacesTheCausesOfAnEarlierFailure()
    {
        var generator = new ControlledGenerator
        {
            Result = new ScheduleResult { Year = Year, Month = Month, ErrorMessage = "만들 수 없습니다.", DiagnosticBottlenecks = ["- 원인"] },
        };
        var vm = new RosterViewModel(_db, generator.Generate) { SelectedYear = Year, SelectedMonth = Month };
        await Within(TestRosters.GenerateAsync(vm));
        Assert.Equal(["- 원인"], vm.DiagnosticBottlenecks);

        await Within(TestRosters.ImportAsync(vm, Path.Combine(_directory, "없는 파일.xlsx"), accept: null));

        Assert.True(vm.HasError);
        Assert.Equal("지정한 파일이 존재하지 않습니다.", vm.StatusMessage);
        Assert.Empty(vm.DiagnosticBottlenecks);
    }

    [Fact]
    public async Task Generate_NightWorkersChangedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        Assert.False(vm.CanChooseNightDelegates); // 화면에서는 못 바꾸지만 값이 바뀐 경우도 막는다.
        vm.NightDelegateList[0].IsSelected = false;

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "추가 밤 근무자 선택이 바뀌어");
    }

    [Fact]
    public async Task Generate_EverythingChangedWhileRunning_NamesEachChange()
    {
        var (vm, gen, old, generation) = await RunningOverSavedRosterAsync();
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month, 3);
        vm.NightDelegateList[0].IsSelected = false;

        gen.Let();
        await Within(generation);

        AssertDiscarded(vm, old, "희망 휴무, 추가 밤 근무자 선택이 바뀌어");
    }

    [Fact]
    public async Task Generate_ChangeWhileRunning_WithoutASavedRoster_SavesNothingAndDoesNotMentionOne()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month, 3);

        gen.Let();
        await Within(generation);

        Assert.True(vm.HasError);
        Assert.Contains("희망 휴무가 바뀌어", vm.StatusMessage);
        Assert.DoesNotContain("저장된 근무표", vm.StatusMessage);
        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
    }

    [Fact]
    public async Task Generate_ResultThatWorksAWantedOffDay_IsNotSaved()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day); // 시작하기 전에 정한 희망 휴무를 솔버가 어긴 경우

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(old, Saved());
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 않았습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_ResultWithNightsForSomeoneNotChosen_IsNotSaved()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        var vm = NewVm(gen);
        var nightWorker = Cells(Alternative()).First(c => c.Code == ShiftCodes.Night && vm.StaffList.First(s => s.Id == c.Staff).Role != NurseRole.Leader).Staff;
        vm.NightDelegateList.First(d => d.Staff.Id == nightWorker).IsSelected = false;

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Empty(Saved());
        Assert.True(vm.HasError);
        Assert.Contains("추가 밤 근무자로 선택하지 않은", vm.StatusMessage);
    }

    [Fact]
    public async Task NightWorkerList_IsDisabledWhileBusy()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        Assert.True(vm.CanChooseNightDelegates);

        var asking = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.False(vm.CanChooseNightDelegates); // 묻는 동안
        gen.Hold();
        vm.Prompt.AcceptCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.IsGenerating);
        Assert.False(vm.CanChooseNightDelegates); // 계산하는 동안
        gen.Let();
        await Within(asking);

        Assert.True(vm.CanChooseNightDelegates);
    }

    [Fact]
    public async Task Generate_SavesWithoutWarnings_AndSaysHowItWasMade()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Empty(vm.ValidationWarnings);
        Assert.DoesNotContain("확인할 내용", vm.StatusMessage);
        Assert.All(vm.RosterRows.SelectMany(r => r.Cells), cell => Assert.False(cell.HasWarning));
        Assert.StartsWith("2026년 5월: ", vm.StatusMessage);
        Assert.EndsWith("저장했습니다.", vm.StatusMessage);
    }

    [Theory]
    [InlineData(ScheduleStopReason.ProvenFairest, "가장 공정한 스케줄을 만들어 저장했습니다.")]
    [InlineData(ScheduleStopReason.StoppedByUser, "생성을 멈추고 지금까지 찾은 가장 공정한 스케줄을 저장했습니다.")]
    [InlineData(ScheduleStopReason.EffortLimit, "정해진 계산량 안에서 찾은 가장 공정한 스케줄을 저장했습니다.")]
    [InlineData(ScheduleStopReason.Balanced, "모든 비교 그룹에서 근무 횟수 차이가 1회 이하인 스케줄을 만들어 저장했습니다.")]
    [InlineData(ScheduleStopReason.EffortLimit, "규칙은 모두 지키지만 근무 횟수는 고르게 맞추지 못한 스케줄을 만들어 저장했습니다. 다시 만들면 더 고른 스케줄이 나올 수 있습니다.", true)]
    [InlineData(ScheduleStopReason.StoppedByUser, "생성을 멈추고 규칙을 모두 지키는 스케줄을 저장했습니다. 근무 횟수는 아직 고르게 맞추지 못했으니, 다시 만들면 더 고른 스케줄이 나올 수 있습니다.", true)]
    public void DescribeOutcome_SaysWhatWasSaved(ScheduleStopReason reason, string expected, bool fairnessSkipped = false)
    {
        var result = new ScheduleResult
        {
            IsFeasible = true,
            StopReason = reason,
            IsFairnessSkipped = fairnessSkipped,
            StoppedByUser = reason == ScheduleStopReason.StoppedByUser,
            IsOptimal = reason == ScheduleStopReason.ProvenFairest,
        };

        Assert.Equal(expected, RosterViewModel.DescribeOutcome(result));
    }

    [Fact]
    public void DescribeOutcome_WhenNextMonthIsNotGuaranteed_SaysWhatToCheck()
    {
        var result = new ScheduleResult { Year = 2026, Month = 12, IsFeasible = true, StopReason = ScheduleStopReason.EffortLimit, NextMonthNotGuaranteed = true };

        Assert.Equal(
            "정해진 계산량 안에서 찾은 가장 공정한 스케줄을 저장했습니다. 다만 1월 1~5일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다. " +
            "이대로면 1월 근무표를 만들지 못할 수 있으니, 1월 희망 휴무와 추가 밤 근무자를 확인하고 다시 만들어 보세요.",
            RosterViewModel.DescribeOutcome(result));
    }

    [Fact]
    public async Task Generate_WhenNextMonthIsNotGuaranteed_SavesAndTellsTheUser()
    {
        var gen = new ControlledGenerator { Result = TestRosters.Solved(Month) };
        gen.Result.NextMonthNotGuaranteed = true;
        var vm = NewVm(gen);
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);

        await Within(TestRosters.GenerateAsync(vm));

        Assert.False(vm.HasError);
        Assert.NotEmpty(Saved());
        Assert.Contains("6월 1~5일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다.", vm.StatusMessage);
    }

    [Fact]
    public async Task Generate_GivesTheSolverTheWantedOffsOfTheNextMonthToo()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        uint worker = vm.StaffList[0].Id;
        var shifts = TestRosters.Solved(Month).Assignments[worker]; // 정해 둔 결과가 이미 쉬는 날을 희망 휴무로 정한다.
        int off = Enumerable.Range(2, 29).First(d => shifts[d] == ShiftCodes.Off && shifts[d - 1] != ShiftCodes.Night);
        _db.SetWantedOff(worker, Year, Month, off);
        _db.SetWantedOff(worker, Year, Month + 1, 2);

        await Within(TestRosters.GenerateAsync(vm));

        Assert.Equal([(Month, off), (Month + 1, 2)], gen.LastRequest!.WantedRequests.Select(w => (w.Month, w.Day)).Order());
        Assert.False(vm.HasError, vm.StatusMessage); // 다음 달 희망 휴무가 섞여도 이번 달 변경 감지는 이번 달 것만 본다.
        Assert.NotEmpty(Saved());
    }

    [Fact]
    public async Task Generate_ProgressThatArrivesAfterTheEnd_IsIgnored()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        TestRosters.SavePreviousMonthAllOff(_db, Year, Month);
        var previous = SynchronizationContext.Current;
        var ui = new QueuedContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            ui.RunUntil(vm.GenerateScheduleCommand.ExecuteAsync(null));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        var saved = Saved();
        var shown = Shown(vm);
        string status = vm.StatusMessage;
        Assert.NotEmpty(saved);

        // 솔버 스레드가 끝난 뒤에 알린 중간 결과가 화면 스레드에 뒤늦게 도착한다.
        gen.LastProgress!(new ScheduleProgress { SolutionCount = 9, ElapsedSeconds = 3, Assignments = Alternative().Assignments });
        ui.RunPending();

        Assert.Equal(shown, Shown(vm));
        Assert.Equal(status, vm.StatusMessage);
        Assert.Equal(saved, Saved());
        await Task.CompletedTask;
    }

    // 묻는 동안 바뀐 입력 --------------------------------------------------------

    [Fact]
    public async Task Generate_StaffChangedWhileAsking_DoesNotGenerateAndShowsTheNewStaff()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.True(vm.Prompt.IsOpen);
        _db.AddStaff(new StaffMemberEntity { Name = "묻는중직원", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });
        vm.LoadStaffAndSetupMonth(); // 묻는 동안에는 미룬다.
        Assert.DoesNotContain(vm.StaffList, s => s.Name == "묻는중직원");

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(1, gen.Calls);
        Assert.True(vm.HasError);
        Assert.Contains("묻는 동안", vm.StatusMessage);
        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Contains(vm.StaffList, s => s.Name == "묻는중직원");
        Assert.Equal(old, Saved());
    }

    [Fact]
    public async Task Generate_MonthChangedWhileAsking_DoesNotGenerate()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.SelectedMonth = 8;

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(1, gen.Calls);
        Assert.True(vm.HasError);
        Assert.Contains("달이나 직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(old, Saved(5));
        Assert.Empty(Saved(8));
    }

    [Fact]
    public async Task Import_ChangedWhileAsking_DoesNotImport()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Prompt.IsOpen);
        vm.SelectedMonth = 8;

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(importing);

        Assert.True(vm.HasError);
        Assert.Contains("불러오지 않았습니다", vm.StatusMessage);
        Assert.Equal(old, Saved(5));
        Assert.Empty(Saved(8));
    }

    [Fact]
    public async Task ReloadRequestedWhileAsking_IsDoneWhenTheQuestionIsAnswered()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var removed = _db.GetAllStaff().Last(s => s.Role == NurseRole.General);
        _db.RemoveStaff(removed.Id);
        vm.LoadStaffAndSetupMonth();
        Assert.Contains(vm.StaffList, s => s.Id == removed.Id); // 묻는 동안에는 화면을 바꾸지 않는다.

        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);

        Assert.DoesNotContain(vm.StaffList, s => s.Id == removed.Id);
        Assert.DoesNotContain(vm.NightDelegateList, d => d.Staff.Id == removed.Id);
        Assert.DoesNotContain(vm.RosterRows, r => r.Staff.Id == removed.Id);
        Assert.NotEqual(old, Saved()); // 지운 직원의 칸은 저장소에서도 사라졌다.
    }

    [Fact]
    public async Task ReloadRequestedWhileAsking_AfterOnlyATeamRename_ShowsTheNewNameWhenAnswered()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.Null(_db.RenameTeam(1, "내과"));
        vm.LoadStaffAndSetupMonth();
        Assert.Equal(["1팀", "2팀"], vm.Teams.Select(t => t.Name)); // 묻는 동안에는 화면을 바꾸지 않는다.

        vm.Prompt.CancelCommand.Execute(null);
        await Within(generation);

        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 1 && s.TeamDisplayName == "내과");
    }

    [Fact]
    public async Task Generate_TeamAddedWhileAsking_SaysTheInputChangedAndDoesNotStart()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        int calls = gen.Calls;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null); // 저장된 근무표가 있어 먼저 묻는다.
        Assert.True(vm.Prompt.IsOpen);
        Assert.Null(_db.AddTeam("셋째팀"));

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.Equal(calls, gen.Calls);
        Assert.StartsWith("묻는 동안 달이나 직원 정보, 팀이 바뀌어", vm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.Equal(["1팀", "2팀", "셋째팀"], vm.Teams.Select(t => t.Name));
    }

    [Fact]
    public async Task Generate_StaffChangedWhileAsking_DoesNotMentionTeams()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        _db.AddStaff(new StaffMemberEntity { Name = "묻는중직원", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });

        vm.Prompt.AcceptCommand.Execute(null);
        await Within(generation);

        Assert.StartsWith("묻는 동안 달이나 직원 정보가 바뀌어", vm.StatusMessage);
    }

    [Fact]
    public async Task ShownRoster_IsCheckedAgainstTheCurrentTeams_SoAnEmptyTeamShowsAsAWarning()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        Assert.Empty(vm.ValidationWarnings);

        Assert.Null(_db.AddTeam("빈팀"));
        vm.LoadStaffAndSetupMonth();

        Assert.Contains(vm.ValidationWarnings, w => w.IsHardViolation && w.Message.Contains("빈팀"));
    }

    // 저장된 근무표와 가져온 근무표의 검사 ---------------------------------------

    [Fact]
    public async Task SavedRoster_IsCheckedWithEveryNonLeaderAllowedToWorkNights_WhateverTheSelection()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        Assert.Empty(vm.ValidationWarnings);
        var nightWorkers = vm.RosterRows
            .Where(r => r.Staff.Role != NurseRole.Leader && r.NCount > 0)
            .Select(r => r.Staff.Id).ToList();
        Assert.NotEmpty(nightWorkers);

        foreach (var item in vm.NightDelegateList)
        {
            item.IsSelected = false;
        }

        vm.LoadStaffAndSetupMonth();
        Assert.Empty(vm.ValidationWarnings);
        vm.LoadStaffAndSetupMonth();
        Assert.Empty(vm.ValidationWarnings);
        Assert.DoesNotContain("확인할 내용", vm.StatusMessage);
        Assert.All(vm.RosterRows.SelectMany(r => r.Cells), cell => Assert.False(cell.HasWarning));
    }

    [Fact]
    public async Task ImportedRoster_IsCheckedWithEveryNonLeaderAllowedToWorkNights()
    {
        var vm = NewVm(new ControlledGenerator());
        string path = ExportedAlternative();
        foreach (var item in vm.NightDelegateList)
        {
            item.IsSelected = false;
        }

        await TestRosters.ImportAsync(vm, path, accept: null);

        Assert.True(vm.HasRoster);
        Assert.Empty(vm.ValidationWarnings);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == "추가 밤 근무자 외 밤 근무 금지");
    }

    // 저장 실패 -------------------------------------------------------------------

    /// <summary>저장이나 읽기를 정한 대로 실패시킨다.</summary>
    private sealed class FailingDatabase(string path) : DatabaseService(path)
    {
        public Exception? SaveFailure { get; set; }
        public bool FailReadingTargetMonth { get; set; }

        public override void ReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments, SavedRosterInfoEntity? info = null)
        {
            if (SaveFailure is not null)
            {
                throw SaveFailure;
            }

            base.ReplaceSavedSchedule(year, month, assignments, info);
        }

        public override List<ConfirmedScheduleEntity> GetSavedSchedule(int year, int month) =>
            FailReadingTargetMonth && month == Month ? throw new InvalidOperationException("읽기 실패 시험") : base.GetSavedSchedule(year, month);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveFailureOfAnyKind_IsReportedInKoreanAndNeverEscapesTheCommand(bool readingFailsToo)
    {
        string path = Path.Combine(_directory, "failing.db");
        using var db = new FailingDatabase(path);
        TestRosters.AddStaffTo(db);
        var vm = new RosterViewModel(db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        db.SaveFailure = new InvalidOperationException("disk quota exceeded");
        db.FailReadingTargetMonth = readingFailsToo;

        await Within(TestRosters.GenerateAsync(vm)); // 예외가 나오면 여기서 실패한다.

        Assert.True(vm.HasError);
        Assert.Equal(
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요."
            + (readingFailsToo ? " 저장된 근무표도 읽지 못해 화면을 비웠습니다." : string.Empty)
            + " (원인: disk quota exceeded)",
            vm.StatusMessage);
        Assert.False(vm.IsGenerating);
        Assert.False(vm.IsBusy);
        Assert.False(db.HasSavedSchedule(Year, Month)); // 저장은 일어나지 않았다.
        if (readingFailsToo)
        {
            Assert.Empty(vm.RosterRows); // 저장되지 않은 근무표를 저장됨으로 보이지 않는다.
            Assert.False(vm.HasRoster);
            Assert.Contains("화면을 비웠습니다", vm.StatusMessage);
        }
    }

    [Fact]
    public async Task ImportSaveFailureOfAnyKind_NeverEscapesTheCommand()
    {
        string path = Path.Combine(_directory, "failing_import.db");
        using var db = new FailingDatabase(path);
        TestRosters.AddStaffTo(db);
        var vm = new RosterViewModel(db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        string file = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month, db.GetAllStaff(), Alternative().Assignments);
        db.SaveFailure = new UnauthorizedAccessException("denied");

        await Within(vm.ImportFromExcelCommand.ExecuteAsync(file));

        Assert.True(vm.HasError);
        Assert.StartsWith("근무표를 저장하지 못했습니다. ", vm.StatusMessage);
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
    public void PageChangesAndReload_ShowTheSavedRosterOfTheMonth()
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.LoadSavedSchedule();
        var expected = Shown(main.RosterVm);
        Assert.NotEmpty(expected);

        foreach (var leave in new[] { main.ShowStaffCommand, main.ShowWantedOffCommand, main.ShowSettingsCommand })
        {
            leave.Execute(null);
            main.ShowRosterCommand.Execute(null);

            Assert.Equal(AppPage.Roster, main.Page);
            Assert.True(main.RosterVm.HasRoster);
            Assert.Equal(expected, Shown(main.RosterVm));
        }

        main.RosterVm.LoadSavedSchedule();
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
        roster.LoadSavedSchedule();
        Assert.Empty(roster.ValidationWarnings);
        var saved = Saved();

        // 직원 화면이나 희망 휴무 화면에서 근무하는 날을 희망 휴무로 바꾼 경우.
        var worker = roster.RosterRows.SelectMany(r => r.Cells).First(c => ShiftCodes.IsWorking(c.ShiftCode));
        main.ShowWantedOffCommand.Execute(null);
        _db.SetWantedOff(worker.StaffId, Year, Month, worker.Day);
        main.ShowRosterCommand.Execute(null);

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
        _db.RemoveStaff(removed);
        _db.AddStaff(new StaffMemberEntity { Name = "새직원", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });

        vm.LoadStaffAndSetupMonth();

        Assert.False(vm.NightDelegateList.First(d => d.Staff.Id == unchecked1).IsSelected);
        Assert.DoesNotContain(vm.NightDelegateList, d => d.Staff.Id == removed);
        Assert.True(vm.NightDelegateList.First(d => d.Staff.Name == "새직원").IsSelected);
        Assert.Equal(vm.NightDelegateList.Count - 1, vm.SelectedNightDelegateCount);
        Assert.Single(vm.NightDelegateList, d => !d.IsSelected);
    }

    private static (string, int, int, int) Describe(PreviousMonthCarryover c) =>
        (string.Join(",", c.Last4DaysShifts), c.ConsecutiveWorkDaysAtMonthEnd, c.ConsecutiveNightsAtMonthEnd, c.OffDaysAfterLastNightAtMonthEnd);

    // 4월 마지막 7일(직원 순서대로). 이 끝에서는 5월을 규칙대로 만들 수 있으므로 탐색 순서와 상관없이 같은 결과를 본다.
    private static readonly string[] AprilEndsThatMayContinues =
        ["ODOMDDD", "NNNOOEO", "OODDEOO", "DOENOOE", "EEOENNN", "DDDDODO", "MEOOENN", "OOEEOEE", "EONNNOO", "NNOODOD"];

    [Fact]
    public async Task Carryover_UsesAMonthThatWasSavedAutomatically()
    {
        var generator = new ControlledGenerator { Result = TestRosters.SolvedEndingWith(4, AprilEndsThatMayContinues) };
        var april = new RosterViewModel(_db, generator.Generate) { SelectedYear = Year, SelectedMonth = 4 };
        await Within(TestRosters.GenerateAsync(april));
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
        await Within(TestRosters.GenerateAsync(may));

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
