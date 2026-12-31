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

/// <summary>만들기와 불러오기의 대화상자 흐름: 시작 전 확인, 계산 중 취소와 지금 저장, 결과 저장과 저장 실패, 입력이 바뀐 경우.</summary>
public class AutoSaveTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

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
    private static Task Within(Task task, RosterViewModel? vm = null) => TestRosters.Within(task, vm);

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
        await Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.HasRoster);
        return (vm, gen, Saved(month));
    }

    // 저장된 근무표 위에서 새로 만들기를 시작해 계산하는 중인 상태까지 보낸다.
    private async Task<(RosterViewModel Vm, ControlledGenerator Gen, List<(uint Staff, int Day, string Code)> Old, Task Generation, RunningDialogViewModel Running)> RunningOverSavedRosterAsync(int month = Month)
    {
        var (vm, gen, old) = await WithSavedRosterAsync(month);
        gen.Result = Alternative(month);
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        var running = await TestRosters.RunningDialogAsync(vm);
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);
        return (vm, gen, old, generation, running);
    }

    private static ScheduleResult Infeasible(string message = "모든 규칙을 지키는 근무표가 없습니다.") => new()
    {
        Year = Year,
        Month = Month,
        IsFeasible = false,
        ErrorMessage = message,
        DiagnosticBottlenecks = ["5월 3일에는 저녁 근무자를 채울 수 없습니다."],
    };

    private static ScheduleResult Alternative(int month = Month) => TestRosters.Solved(month, seed: 7);

    // 확인할 저장 실패를 만든다. 20일 칸을 넣는 순간 실패하므로 지우기와 일부 넣기가 끝난 뒤에 실패한다.
    private void MakeSavingFailAtDay20()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("CREATE TRIGGER FailOnDay20 BEFORE INSERT ON ConfirmedScheduleEntity WHEN NEW.Day = 20 BEGIN SELECT RAISE(ABORT, '저장 실패 시험'); END");
    }

    private void FixSaving()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("DROP TRIGGER FailOnDay20");
    }

    private string ExportedAlternative()
    {
        string path = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), Alternative().Assignments);
        return path;
    }

    private void AssertDiscarded(RosterViewModel vm, List<(uint Staff, int Day, string Code)> old, string reason,
        (uint Staff, int Day, string Code)? newlyWanted = null, int month = Month)
    {
        Assert.Equal(old, Saved(month));
        // 저장본은 그대로이고, 새 희망 휴무가 저장된 휴무와 겹칠 때만 화면에 W로 표시한다.
        var expectedShown = old.Select(c => newlyWanted is { } wanted && wanted.Staff == c.Staff && wanted.Day == c.Day && ShiftCodes.IsOff(c.Code)
            ? (c.Staff, c.Day, ShiftCodes.WantedOff) : c).ToList();
        Assert.Equal(expectedShown, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains(reason, vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    // ---- 생성하기 대화상자 ---------------------------------------------------------------------------------------

    // ---- 솔버 예외(planning#51) ----------------------------------------------------------------------------------

    [UiFact]
    public async Task SolverThrows_ClosesTheRunningDialog_ReportsTheCause_KeepsTheSavedRoster_AndAllowsRetry()
    {
        var (_, _, old) = await WithSavedRosterAsync();
        bool fail = true;
        var healthy = new ControlledGenerator { Result = Alternative() };
        var retryVm = new RosterViewModel(_db, (request, report, token) => fail
            ? throw new DllNotFoundException("ortools")
            : healthy.Generate(request, report, token)) { SelectedYear = Year, SelectedMonth = Month };

        var generation = retryVm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(retryVm)).Start();
        await TestRosters.WaitUntil(() => retryVm.Dialog.Current is NoticeDialogViewModel, retryVm.Dialog);

        Assert.False(retryVm.IsGenerating);
        Assert.IsNotType<RunningDialogViewModel>(retryVm.Dialog.Current);
        Assert.True(retryVm.HasError);
        Assert.Contains("프로그램 오류", retryVm.StatusMessage);
        Assert.Contains("저장된 근무표는 그대로입니다", retryVm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(retryVm));

        ((NoticeDialogViewModel)retryVm.Dialog.Current!).Cancel();
        await Within(generation, retryVm);
        Assert.False(retryVm.IsBusy);
        Assert.False(retryVm.Dialog.IsOpen);

        fail = false; // 다시 만들 수 있다.
        await Within(TestRosters.GenerateAsync(retryVm), retryVm);
        Assert.Equal(Cells(Alternative()), Saved());
    }

    [UiFact]
    public async Task SolverThrowsCancellation_AfterTheUserCancelled_IsACancel_NotAProgramError()
    {
        var (_, _, old) = await WithSavedRosterAsync();
        using var release = new System.Threading.ManualResetEventSlim();
        var vm = new RosterViewModel(_db, (request, report, token) =>
        {
            release.Wait();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("취소가 요청되지 않았습니다.");
        }) { SelectedYear = Year, SelectedMonth = Month };

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        var running = await TestRosters.RunningDialogAsync(vm);
        running.Buttons[0].Invoke(); // 생성 취소
        release.Set();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.HasError);
        Assert.DoesNotContain("프로그램 오류", vm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.False(vm.Dialog.IsOpen);
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task SolverThrows_FromTheWantedOffPage_ClosesTheDialog_AndLeavesTheWindowUsable()
    {
        var main = new MainViewModel(() => { }, _db, generate: (_, _, _) => throw new DllNotFoundException("ortools"));
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.ShowWantedOffCommand.Execute(null);

        main.WantedOffVm.GenerateCommand.Execute(null);
        var setup = await TestRosters.SetupDialogAsync(main.RosterVm);
        setup.Start();
        await TestRosters.WaitUntil(() => main.Dialog.Current is NoticeDialogViewModel, main.Dialog);

        Assert.False(main.RosterVm.IsGenerating);
        Assert.True(main.RosterVm.HasError);
        Assert.Equal(AppPage.WantedOff, main.Page);
        ((NoticeDialogViewModel)main.Dialog.Current!).Cancel();
        await TestRosters.WaitUntil(() => !main.RosterVm.IsBusy, main.Dialog);
        Assert.False(main.Dialog.IsOpen);
    }

    [UiFact]
    public async Task Generate_AlwaysShowsTheDialogFirst_AndNothingStartsBeforeStart()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.Equal(0, gen.Calls);
        Assert.False(vm.IsGenerating);
        Assert.True(vm.IsBusy);
        Assert.False(vm.StepMonthCommand.CanExecute(1));
        Assert.Equal("5월 근무표 생성하기", setup.Title);
        Assert.Equal("생성 시작", setup.Buttons.Last().Text);

        setup.Cancel();
        await Within(generation, vm);

        Assert.Equal(0, gen.Calls);
        Assert.False(vm.IsBusy);
        Assert.False(vm.Dialog.IsOpen);
        Assert.Empty(Saved());
    }

    [UiFact]
    public async Task Generate_SavesAtOnce_WithTheInfoOfHowItWasMade()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        gen.Result.StopReason = ScheduleStopReason.Balanced;
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Equal(1, gen.Calls);
        Assert.True(vm.HasRoster);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
        Assert.Contains("저장했습니다", vm.Toast.Text);
        Assert.True(vm.Toast.IsOpen);
        Assert.False(vm.HasError);
        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.Equal((RosterOrigin.Generated, ScheduleStopReason.Balanced, DateTime.Today.ToString("yyyy-MM-dd")), (info.Origin, info.StopReason, info.MadeOn));
        Assert.Equal(RosterFingerprint.Compute(Year, Month, _db.GetAllStaff(), _db.GetTeams()), info.Fingerprint);
        Assert.Equal("모든 비교 그룹에서 차이가 1회 이하", vm.Panel.EndReasonText);
    }

    [UiFact]
    public async Task Generate_OverASavedRoster_WarnsAndNamesTheButton_AndKeepsTheOldRosterUntilTheNewOneExists()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        gen.Hold();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.True(setup.Replaces);
        Assert.Equal("5월 근무표 재생성하기", setup.Title);
        Assert.Equal("삭제하고 재생성", setup.Buttons.Last().Text);
        Assert.Equal(old, Saved());
        setup.Start();
        await TestRosters.RunningDialogAsync(vm);
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);

        Assert.Equal(old, Saved()); // 새 근무표가 나오기 전에는 기존 근무표가 그대로 있다.
        Assert.Equal(old, Shown(vm)); // 계산하는 동안에도 화면은 저장된 근무표다.

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
    }

    [UiFact]
    public async Task Generate_ExportFirst_ReturnsToTheDialogAfterwards()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        vm.ExportFolder = _directory;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        setup.ExportFirstCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ExportDialogViewModel, vm.Dialog);
        ((ExportDialogViewModel)vm.Dialog.Current!).Buttons.Last().Invoke();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);

        Assert.True(File.Exists(Path.Combine(_directory, "근무표_2026-05.xlsx")));
        ((GenerateDialogViewModel)vm.Dialog.Current!).Cancel();
        await Within(generation, vm);
        Assert.Equal(old, Saved());
    }

    [UiFact]
    public async Task GenerateDialog_FairnessStartsFromTheStoredDefaultEveryTime_AndIsUsedOnlyOnce()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        Assert.True(vm.Settings.SetDefaultFairness(FairnessEffort.Thorough));

        var first = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(FairnessEffort.Thorough, setup.Fairness);
        setup.FairnessIndex = 0;
        setup.Start();
        await Within(TestRosters.FinishAsync(vm, first), vm);
        Assert.Equal(FairnessEffort.Fast, gen.LastRequest!.Options.FairnessEffort);

        var second = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var again = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(FairnessEffort.Thorough, again.Fairness);
        Assert.Equal(FairnessEffort.Thorough, vm.Settings.DefaultFairness); // 저장된 기본값은 바뀌지 않았다.
        again.Cancel();
        await Within(second, vm);
    }

    [UiFact]
    public async Task GenerateDialog_BlocksStartWhenPeopleAreMissing_AndLeadsToTheStaffPage()
    {
        foreach (var staff in _db.GetAllStaff())
        {
            _db.RemoveStaff(staff.Id);
        }

        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var requested = new List<RosterNavigation>();
        vm.NavigationRequested += requested.Add;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.False(setup.CanStart);
        Assert.False(setup.Buttons.Last().IsEnabled);
        Assert.Equal("5월 근무표를 생성할 수 없습니다", setup.Title);
        var blocking = setup.Checks.Where(c => c.IsBlocking).ToList();
        Assert.NotEmpty(blocking);
        Assert.All(blocking, c => Assert.Equal(GenerateChoice.GoStaff, c.Fix));
        setup.Start(); // 막혀 있으면 아무 일도 없다.
        Assert.Equal(0, gen.Calls);

        setup.FixCommand.Execute(blocking[0]);
        await Within(generation, vm);

        Assert.Equal([RosterNavigation.Staff], requested);
        Assert.False(vm.Dialog.IsOpen);
        Assert.True(vm.HasNoRoster);
        Assert.Equal(0, gen.Calls);
    }

    [UiFact]
    public async Task GenerateDialog_WarnsWhenThePreviousMonthIsMissing_AndStillStarts()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        var warning = Assert.Single(setup.Checks, c => c.IsWarning);
        Assert.Equal("전월 근무표 없음", warning.Title);
        Assert.Equal(GenerateChoice.ImportPrevious, warning.Fix);
        Assert.True(setup.CanStart);
        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);
        Assert.Equal(1, gen.Calls);
    }

    [UiFact]
    public async Task GenerateDialog_PreviousMonthFileCanBeImportedWithoutChangingTheShownMonth()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        string path = Path.Combine(_directory, "april.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, 4, _db.GetAllStaff(), TestRosters.Solved(4).Assignments);
        vm.PickImportFile = () => Task.FromResult<string?>(path);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var import = (ImportDialogViewModel)vm.Dialog.Current!;
        Assert.Equal("4월 근무표를 파일에서 불러오기", import.Title);
        Assert.False(_db.HasSavedSchedule(Year, 4)); // 저장은 불러와서 저장을 누른 뒤다.
        import.Save();
        var again = await TestRosters.SetupDialogAsync(vm);
        await TestRosters.WaitUntil(() => _db.HasSavedSchedule(Year, 4));

        Assert.DoesNotContain(again.Checks, c => c.IsWarning); // 전월이 생겼으므로 경고가 사라진다.
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));
        Assert.False(vm.HasRoster);
        again.Cancel();
        await Within(generation, vm);
        Assert.Equal(RosterOrigin.Imported, _db.GetSavedRosterInfo(Year, 4)!.Origin);
    }

    [UiFact]
    public async Task GenerateDialog_NightStaffChoicesAreCountedAgainstTheNeed_AndGenerationReadsThem()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        var team = setup.NightGroups[0];
        Assert.Equal(RosterMath.AdditionalNightStaffNeeded(31, 1), team.Needed);
        Assert.Equal(team.Members.Count, team.Chosen);

        foreach (var pick in team.Members)
        {
            pick.IsSelected = false;
        }

        Assert.True(team.IsShort);
        Assert.False(setup.CanStart); // 필요한 추가 밤 근무자가 모자라면 시작할 수 없다.
        team.Members[0].IsSelected = true;
        Assert.False(vm.IsNightChosen(team.Members[1].StaffId));
        Assert.True(vm.IsNightChosen(team.Members[0].StaffId));
        setup.Cancel();
        await Within(generation, vm);
    }

    // ---- 계산하는 중 ---------------------------------------------------------------------------------------------

    [UiFact]
    public async Task Running_CancelChangesNothing_AndTheGridReturnsToTheSavedRoster()
    {
        var (vm, gen, old, generation, running) = await RunningOverSavedRosterAsync();
        gen.Intermediate = null;

        Assert.False(running.CanEscape);
        running.Buttons[0].Invoke(); // 생성 취소
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasRoster);
        Assert.False(vm.HasError);
        Assert.False(vm.Dialog.IsOpen);
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task Running_SaveNowIsOnlyAvailableOnceAValidRosterExists_AndSavesThatResult()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        gen.Result.IsOptimal = false;
        gen.Intermediate = Alternative().Assignments;
        gen.HoldUntilStopped();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        var running = await TestRosters.RunningDialogAsync(vm);
        await TestRosters.WaitUntil(() => running.HasRoster, vm.Dialog);
        var saveNow = running.Buttons[1];
        Assert.True(saveNow.IsEnabled);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm)); // 중간 결과는 격자에 나오지 않는다.

        saveNow.Invoke();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(ScheduleStopReason.StoppedByUser, _db.GetSavedRosterInfo(Year, Month)!.StopReason);
        Assert.False(vm.HasError);
    }

    [UiFact]
    public async Task Running_SaveNowIsDisabledBeforeAnyRoster()
    {
        var (vm, gen, old, generation, running) = await RunningOverSavedRosterAsync();

        Assert.False(running.Buttons[1].IsEnabled);
        Assert.Equal("아직 찾은 근무표가 없습니다", running.Best);
        running.Buttons[0].Invoke();
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);
        Assert.Equal(old, Saved());
    }

    [UiFact]
    public async Task Running_ProgressThatArrivesAfterTheEnd_IsIgnored()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        await Within(TestRosters.GenerateAsync(vm), vm);
        var rows = vm.RosterRows;

        gen.LastProgress!(new ScheduleProgress { SolutionCount = 5, Assignments = TestRosters.Solved(Month, seed: 9).Assignments });
        await TestRosters.SettleAsync(); // 알림은 화면 스레드에 쌓였다가 차례로 실행된다.

        Assert.Same(rows, vm.RosterRows);
        Assert.Equal(Cells(Alternative()), Shown(vm));
    }

    // ---- 만들 수 없음 ------------------------------------------------------------------------------------------

    [UiFact]
    public async Task Failure_ShowsTheReasonsInTheDialog_KeepsTheSavedRoster_AndStaysAvailableThroughThePanel()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Infeasible();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        var failed = (GenerationFailedDialogViewModel)vm.Dialog.Current!;

        Assert.Equal("5월 근무표를 만들지 못했습니다", failed.Title);
        Assert.Equal(["5월 3일에는 저녁 근무자를 채울 수 없습니다."], failed.Causes);
        Assert.Equal(["직원으로", "희망 휴무로", "추가 밤 근무자 고르기", "닫기"], failed.Buttons.Select(b => b.Text));
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        failed.Cancel();
        await Within(generation, vm);

        Assert.True(vm.Panel.HasFailure);
        Assert.Equal("모든 규칙을 지키는 근무표가 없습니다.", vm.Panel.FailureMessage);
        Assert.Equal(["5월 3일에는 저녁 근무자를 채울 수 없습니다."], vm.Panel.FailureCauses);
        Assert.True(vm.CanOpenPanel);

        vm.StepMonthCommand.Execute(1);
        Assert.False(vm.Panel.HasFailure);
        vm.StepMonthCommand.Execute(-1);
        Assert.True(vm.Panel.HasFailure); // 그 달을 다시 보면 이유가 돌아온다.
        Assert.False(vm.IsStatePanelOpen);
    }

    [UiFact]
    public async Task Failure_WithoutASavedRoster_SavesNothing_AndTheStateButtonOffersTheReason()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Empty(Saved());
        Assert.False(vm.HasRoster);
        Assert.True(vm.IsStateBad);
        Assert.True(vm.CanOpenPanel);
        Assert.Equal("⚠ 만들지 못함", vm.StateText);
        Assert.False(vm.IsStateNone);
    }

    [UiTheory]
    [InlineData(FailureChoice.GoStaff, RosterNavigation.Staff)]
    [InlineData(FailureChoice.GoWantedOff, RosterNavigation.WantedOff)]
    public async Task Failure_ButtonsLeadToThePlacesWhereItCanBeFixed(FailureChoice choice, RosterNavigation expected)
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);
        var requested = new List<RosterNavigation>();
        vm.NavigationRequested += requested.Add;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        var failed = (GenerationFailedDialogViewModel)vm.Dialog.Current!;
        failed.Buttons[choice == FailureChoice.GoStaff ? 0 : 1].Invoke();
        await Within(generation, vm);

        Assert.Equal([expected], requested);
    }

    [UiFact]
    public async Task Failure_GoNightStaff_ReopensTheGenerateDialog()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        ((GenerationFailedDialogViewModel)vm.Dialog.Current!).Buttons[2].Invoke();
        var again = await TestRosters.SetupDialogAsync(vm);
        await TestRosters.WaitUntil(() => !ReferenceEquals(vm.Dialog.Current, null), vm.Dialog);

        Assert.NotNull(again);
        again.Cancel();
        await Within(generation, vm);
    }

    [UiFact]
    public async Task Failure_IsForgottenAfterALaterSuccess()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);
        await Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.Panel.HasFailure);

        gen.Result = Alternative();
        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.False(vm.Panel.HasFailure);
        Assert.True(vm.HasRoster);
    }

    [UiFact]
    public async Task Generate_ResultBreakingAHardRule_IsNotSavedAndKeepsTheSavedRoster()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        var broken = Alternative();
        var leader = vm.StaffList.First(s => s.Role == NurseRole.Leader);
        broken.Assignments[leader.Id][1] = ShiftCodes.Evening; // 리더에게 저녁 근무
        gen.Result = broken;

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 않았습니다", vm.StatusMessage);
    }

    // ---- 입력이 바뀐 경우 ----------------------------------------------------------------------------------------

    [UiTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_StaffChangedWhileRunning_DiscardsTheResultAndShowsTheSavedRosterAgain(bool delete)
    {
        var (vm, gen, _, generation, _) = await RunningOverSavedRosterAsync();
        var changed = vm.StaffList.First(s => s.Role == NurseRole.General);
        if (delete)
        {
            _db.RemoveStaff(changed.Id);
        }
        else
        {
            var edited = _db.GetAllStaff().First(s => s.Id == changed.Id);
            edited.MaxConsecutiveDays = 1;
            _db.UpdateStaff(edited);
        }

        var savedWhileRunning = Saved();
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.True(vm.HasError);
        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(savedWhileRunning, Saved());
        Assert.NotEmpty(Saved());
        Assert.Equal(savedWhileRunning, Shown(vm));
    }

    [UiFact]
    public async Task Generate_WantedOffChangedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "희망 휴무가 바뀌어", worker);
    }

    [UiFact]
    public async Task Generate_WantedOffOnSavedDayOffWhileRunning_ShowsWantedOffButKeepsSavedRoster()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        var worker = old.First(c => ShiftCodes.IsOff(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "희망 휴무가 바뀌어", worker);
        // 새 결과의 같은 칸이 근무여도 저장된 휴무는 화면에 W로 보여야 한다.
        AssertDiscarded(vm, old, "희망 휴무가 바뀌어", (worker.Staff, worker.Day, ShiftCodes.Day));
    }

    private uint NextMonthWorker() => Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code)).Staff;

    [UiFact]
    public async Task Generate_NextMonthWantedOffChangedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        _db.SetWantedOff(NextMonthWorker(), Year, Month + 1, CpSatSolverSettings.LookaheadDays);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "다음 달 희망 휴무가 바뀌어");
    }

    [UiFact]
    public async Task Generate_NextMonthDay1WantedOffChangedWhileRunningAcrossTheYearBoundary_DiscardsTheResult()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync(12);
        _db.SetWantedOff(vm.StaffList[0].Id, Year + 1, 1, 1); // 12월 만들기가 미리 보는 1월 1일

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "다음 달 희망 휴무가 바뀌어", month: 12);
    }

    [UiFact]
    public async Task Generate_NextMonthWantedOffOfAStaffNotWorkingNextMonth_IsNotAChange()
    {
        // 만들기를 시작하기 전에 5월까지만 일하는 직원으로 만든다. 다음 달 희망 휴무는 다음 달에 일하는 직원의 것만 견준다.
        var retiredId = _db.GetAllStaff().First(s => s.Role == NurseRole.General).Id;
        Assert.Null(_db.RetireStaff(retiredId, Year, Month));
        var (vm, gen, _, generation, _) = await RunningOverSavedRosterAsync();
        _db.SetWantedOff(retiredId, Year, Month + 1, 1);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.HasError);
        Assert.Equal(Cells(Alternative()), Saved());
    }

    [UiFact]
    public async Task SaveFailure_RetryRefusesChangedNextMonthWantedOffs_AndKeepsTheSavedRoster()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;
        _db.SetWantedOff(NextMonthWorker(), Year, Month + 1, 1);
        FixSaving();

        failed.Buttons[1].Invoke();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(old, Saved());
        Assert.False(vm.HasKeptResult);
        Assert.Contains("다음 달 희망 휴무가 바뀌어", vm.StatusMessage);
    }

    [UiFact]
    public async Task Generate_TeamAddedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        Assert.Null(_db.AddTeam("셋째팀"));

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "팀이 바뀌어");
        Assert.Equal(["1팀", "2팀", "셋째팀"], vm.Teams.Select(t => t.Name));
    }

    [UiFact]
    public async Task Generate_TeamRenamedWhileRunning_KeepsTheResultAndShowsTheNewName()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        Assert.Null(_db.RenameTeam(1, "내과"));

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
    }

    [UiFact]
    public async Task Generate_NoRosterFoundAfterATeamWasRenamed_DoesNotShowReasonsWithTheOldName()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        gen.Result = new ScheduleResult { IsFeasible = false, ErrorMessage = "만들 수 없음", DiagnosticBottlenecks = ["[2팀 인력 부족]"] };
        Assert.Null(_db.RenameTeam(2, "외과"));

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "팀이 바뀌어");
        Assert.DoesNotContain(vm.Panel.FailureCauses, b => b.Contains("2팀"));
    }

    [UiFact]
    public async Task Generate_NightStaffChangedWhileRunning_DiscardsTheResult()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        vm.SetNightChoice(vm.StaffList.First(s => s.Role == NurseRole.General).Id, false);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "추가 밤 근무자");
    }

    [UiFact]
    public async Task Generate_StaffChangedWhileTheDialogIsOpen_DoesNotStart()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        var edited = _db.GetAllStaff().First();
        edited.MaxConsecutiveDays = 2;
        Assert.Null(_db.UpdateStaff(edited));

        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(0, gen.Calls);
        Assert.True(vm.HasError);
        Assert.Equal(2, vm.StaffList.First(s => s.Id == edited.Id).MaxConsecutiveDays);
    }

    [UiFact]
    public async Task Generate_TeamRenamedWhileTheDialogIsOpen_StillGeneratesWithTheNewName()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Null(_db.RenameTeam(2, "외과"));

        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(1, gen.Calls);
        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(["1팀", "외과"], gen.LastRequest!.Teams.Select(t => t.Name));
    }

    [UiFact]
    public async Task Generate_GivesTheSolverTheWantedOffsOfTheNextMonthToo()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var member = _db.GetAllStaff()[0];
        _db.SetWantedOff(member.Id, Year, Month + 1, 2);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Contains(gen.LastRequest!.WantedRequests, w => w.StaffMemberId == member.Id && w.Month == Month + 1 && w.Day == 2);
    }

    // ---- 저장 실패 ------------------------------------------------------------------------------------------------

    [UiFact]
    public async Task UpdateDownloadFinishing_WithAKeptResult_AsksInsteadOfExiting_AndKeepsTheResult()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        var gate = new TaskCompletionSource();
        var updater = new UpdateViewModelTests.FakeUpdater(installed: true, latest: "9.0.0") { DownloadGate = gate };
        int exits = 0;
        var main = new MainViewModel(() => exits++, _db, generate: gen.Generate, updater: updater);
        var vm = main.RosterVm;
        vm.SelectedYear = Year;
        vm.SelectedMonth = Month;
        await main.UpdateVm.CheckAsync();
        main.UpdateVm.RequestInstallCommand.Execute(null);
        var download = main.UpdateVm.ConfirmInstallCommand.ExecuteAsync(null);

        // 내려받는 동안 만든 근무표를 저장하지 못한다.
        MakeSavingFailAtDay20();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;

        gate.SetResult();
        await Within(download, vm);

        Assert.Equal(0, exits);
        Assert.Equal(0, updater.Applies);
        Assert.True(vm.HasKeptResult);
        Assert.True(failed.IsClosing); // 종료 직전에 결과가 사라진다고 묻는다.
        Assert.False(main.UpdateVm.IsBusy);

        // 거절하고 돌아가면 다시 저장이 그대로 된다.
        failed.Buttons[0].Invoke();
        FixSaving();
        failed.Buttons[1].Invoke();
        await Within(TestRosters.FinishAsync(vm, generation), vm);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.False(vm.HasKeptResult);

        main.UpdateVm.RequestInstallCommand.Execute(null);
        await main.UpdateVm.ConfirmInstallCommand.ExecuteAsync(null);
        Assert.Equal(1, exits);
    }

    [UiFact]
    public async Task SaveFailure_KeepsTheResultInMemory_ShowsTheCause_AndLocksTheMonth()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;

        Assert.Contains("저장 실패 시험", failed.Cause);
        Assert.Equal(old, Saved()); // 지우기와 일부 넣기는 되돌려졌다.
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasKeptResult);
        Assert.False(vm.StepMonthCommand.CanExecute(1));
        Assert.False(vm.CanImport);
        Assert.False(failed.CanEscape);
        Assert.Equal(["결과 버리기", "다시 저장"], failed.Buttons.Select(b => b.Text));

        // 창을 닫으려 하면 결과가 사라진다고 한 번 더 묻는다.
        Assert.False(vm.TryCloseWindow());
        Assert.True(failed.IsClosing);
        Assert.Equal(["돌아가기", "버리고 닫기"], failed.Buttons.Select(b => b.Text));
        failed.Buttons[0].Invoke();
        Assert.False(failed.IsClosing);

        FixSaving();
        failed.Buttons[1].Invoke(); // 다시 저장
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
        Assert.False(vm.HasKeptResult);
        Assert.True(vm.TryCloseWindow());
        Assert.True(vm.StepMonthCommand.CanExecute(1));
        Assert.Equal(RosterOrigin.Generated, _db.GetSavedRosterInfo(Year, Month)!.Origin);
    }

    [UiFact]
    public async Task SaveFailure_RetryThatSucceeds_RaisesSavedLikeTheFirstSaveDoes()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();
        int saved = 0;
        vm.Saved += () => saved++;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;
        Assert.Equal(0, saved); // 저장하지 못했으므로 근무표 화면으로 옮기지 않는다.

        FixSaving();
        failed.Buttons[1].Invoke(); // 다시 저장
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(1, saved);
    }

    [UiFact]
    public async Task SaveFailure_DiscardKeepsTheOldRoster_AndRetryingAgainShowsTheNewCause()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;
        failed.Buttons[1].Invoke(); // 다시 저장: 아직 실패한다.
        await Task.Delay(50);
        Assert.Same(failed, vm.Dialog.Current);
        Assert.True(vm.HasKeptResult);

        failed.Buttons[0].Invoke(); // 결과 버리기
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(old, Saved());
        Assert.False(vm.HasKeptResult);
        Assert.False(vm.Dialog.IsOpen);
    }

    [UiFact]
    public async Task SaveFailure_RetryChecksThatTheInputsAreUnchanged()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day); // 그동안 다른 곳에서 희망 휴무가 바뀌었다.
        FixSaving();

        failed.Buttons[1].Invoke();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(old, Saved()); // 지금 입력으로는 맞지 않는 결과를 저장하지 않았다.
        Assert.False(vm.HasKeptResult);
        Assert.Contains("희망 휴무가 바뀌어", vm.StatusMessage);
    }

    [UiFact]
    public async Task SaveFailure_WithoutASavedRoster_DoesNotClaimItWasSaved()
    {
        var gen = new ControlledGenerator { Result = Alternative() };
        var vm = NewVm(gen);
        MakeSavingFailAtDay20();

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;

        Assert.Empty(Saved());
        Assert.False(vm.HasRoster);
        Assert.DoesNotContain("이전에 저장된", failed.Explanation);
        failed.Buttons[0].Invoke();
        await Within(TestRosters.FinishAsync(vm, generation), vm);
        Assert.DoesNotContain("저장했습니다", vm.Toast.Text);
    }

    private void WriteCompetingMay(DatabaseService other) => other.ReplaceSavedSchedule(Year, Month,
        other.GetAllStaff().ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Evening)),
        new SavedRosterInfoEntity { Origin = RosterOrigin.Imported, MadeOn = "other-instance" });

    private void AssertCompetingMaySurvived(RosterViewModel vm)
    {
        Assert.Equal("other-instance", _db.GetSavedRosterInfo(Year, Month)?.MadeOn);
        Assert.NotEmpty(Saved());
        Assert.All(Saved(), cell => Assert.Equal(ShiftCodes.Evening, cell.Code));
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));
    }

    [UiTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ConcurrentMonth_GenerationSetupDoesNotAuthorizeLaterSave(bool existing, bool cancel)
    {
        using var other = new DatabaseService(_dbPath);
        if (existing) _db.ReplaceSavedSchedule(Year, Month, Alternative().Assignments);
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(existing, setup.Replaces);
        WriteCompetingMay(other);
        if (cancel) setup.Cancel(); else setup.Start();
        await Within(flow, vm);
        AssertCompetingMaySurvived(vm);
        Assert.Equal(0, gen.Calls);
        if (!cancel) Assert.Contains("다른", vm.StatusMessage);
    }

    [UiTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConcurrentMonth_ImportPreviewDoesNotAuthorizeLaterSave(bool existing, bool cancel)
    {
        using var other = new DatabaseService(_dbPath);
        if (existing) _db.ReplaceSavedSchedule(Year, Month, Alternative().Assignments);
        var vm = NewVm(new ControlledGenerator());
        await Within(TestRosters.ImportAsync(vm, ExportedAlternative(), !cancel, dialog =>
        {
            Assert.Equal(existing, dialog.Replaces);
            WriteCompetingMay(other);
        }), vm);
        AssertCompetingMaySurvived(vm);
        if (!cancel)
        {
            Assert.Equal(Saved(), Shown(vm));
            Assert.Contains("다른", vm.StatusMessage);
        }
    }

    [UiTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentMonth_DuringGenerationOrBeforeRetryDoesNotReplaceOtherWriter(bool retry)
    {
        using var other = new DatabaseService(_dbPath);
        var (vm, gen, _, generation, _) = await RunningOverSavedRosterAsync();
        if (retry)
        {
            MakeSavingFailAtDay20();
            gen.Let();
            await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
            FixSaving();
        }
        WriteCompetingMay(other);
        if (retry) ((SaveFailedDialogViewModel)vm.Dialog.Current!).Buttons[1].Invoke(); else gen.Let();
        await Within(generation, vm);
        AssertCompetingMaySurvived(vm);
        Assert.Equal(Saved(), Shown(vm));
        Assert.Contains("다른", vm.StatusMessage);
        Assert.False(vm.HasKeptResult);
    }

    [UiTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentMonth_ChangedAprilCannotMakeAHardInvalidMayOnFirstSaveOrRetry(bool retry)
    {
        using var other = new DatabaseService(_dbPath);
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        if (retry)
        {
            MakeSavingFailAtDay20();
            gen.Let();
            await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
            FixSaving();
        }
        var candidate = gen.Result!;
        var worker = Cells(candidate).First(c => c.Day == 1 && ShiftCodes.IsWorking(c.Code)).Staff;
        other.ReplaceSavedSchedule(Year, Month - 1, new() { [worker] = Enumerable.Range(27, 4).ToDictionary(d => d, _ => ShiftCodes.Day) });
        var request = gen.LastRequest!;
        Assert.Contains(RosterValidator.ValidateRoster(Year, Month, request.StaffMembers, candidate.Assignments, RosterRuleSet.Current,
            request.WantedRequests, request.LeaderNightDelegates, other.GetCarryover(Year, Month, request.StaffMembers), request.Teams),
            w => w.IsHardViolation && w.StaffMemberId == worker);
        if (retry) ((SaveFailedDialogViewModel)vm.Dialog.Current!).Buttons[1].Invoke(); else gen.Let();
        await Within(generation, vm);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));
        Assert.True(vm.HasError);
        Assert.False(vm.HasKeptResult);
    }

    [UiFact]
    public async Task ConcurrentMonth_ExportFirstCannotAuthorizeANewerRosterOnReturn()
    {
        using var other = new DatabaseService(_dbPath);
        var (vm, gen, _) = await WithSavedRosterAsync();
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.ExportFirstCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ExportDialogViewModel, vm.Dialog);
        WriteCompetingMay(other);
        ((ExportDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is GenerateDialogViewModel or NoticeDialogViewModel, vm.Dialog);
        if (vm.Dialog.Current is GenerateDialogViewModel again) again.Start();
        await Within(flow, vm);
        AssertCompetingMaySurvived(vm);
        Assert.Equal(1, gen.Calls); // 처음 저장한 근무표만 만들었다.
        Assert.Contains("다른", vm.StatusMessage);
    }

    [UiFact]
    public async Task ConcurrentMonth_PreviousMonthImportConflictRemainsVisibleAndMayIsStillSelected()
    {
        using var other = new DatabaseService(_dbPath);
        var vm = NewVm(new ControlledGenerator());
        string path = Path.Combine(_directory, "april.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, 4, _db.GetAllStaff(), TestRosters.Solved(4).Assignments);
        vm.PickImportFile = () => Task.FromResult<string?>(path);
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        other.ReplaceSavedSchedule(Year, 4, new() { [1] = new() { [30] = ShiftCodes.Day } });
        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is NoticeDialogViewModel or GenerateDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.Contains("4월", notice.Message);
        await Task.Yield();
        Assert.Same(notice, vm.Dialog.Current);
        notice.Cancel();
        (await TestRosters.SetupDialogAsync(vm)).Cancel();
        await Within(flow, vm);
        Assert.Equal(ShiftCodes.Day, Assert.Single(_db.GetSavedSchedule(Year, 4)).ShiftCode);
        Assert.Empty(Saved());
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));
    }

    [UiFact]
    public async Task PreviousMonthImportFillsMissingStaffLikeTheShownMonthWould()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var solved = TestRosters.Solved(4);
        uint missingId = solved.Assignments.Keys.Min();
        var partial = solved.Assignments.Where(a => a.Key != missingId).ToDictionary(a => a.Key, a => a.Value);
        int days = DateTime.DaysInMonth(Year, 4);
        int missingWantedDay = 10;
        _db.SetWantedOff(missingId, Year, 4, missingWantedDay);
        uint presentId = partial.Keys.First();
        int presentWantedDay = Enumerable.Range(1, days).First(d => partial[presentId][d] == ShiftCodes.Off);
        _db.SetWantedOff(presentId, Year, 4, presentWantedDay);

        string path = Path.Combine(_directory, "april-partial.xlsx");
        new RosterExcelService().ExportScheduleToExcel(
            path, Year, 4, _db.GetAllStaff().Where(s => s.Id != missingId).ToList(), partial);

        vm.PickImportFile = () => Task.FromResult<string?>(path);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await TestRosters.WaitUntil(() => _db.HasSavedSchedule(Year, 4));
        (await TestRosters.SetupDialogAsync(vm)).Cancel();
        await Within(generation, vm);

        // 화면에 보이는 달과 같은 저장: 파일에 없는 직원은 모든 날이 휴무이고, 희망 휴무로 신청한 날의 휴무 칸은 W로 저장된다.
        var expected = new List<(uint Staff, int Day, string Code)>();
        foreach (var (id, dayMap) in solved.Assignments)
        {
            for (int d = 1; d <= days; d++)
            {
                string code = id == missingId || !dayMap.TryGetValue(d, out var read) ? ShiftCodes.Off : read;
                int wantedDay = id == missingId ? missingWantedDay : id == presentId ? presentWantedDay : 0;
                if (d == wantedDay && ShiftCodes.IsOff(code))
                {
                    code = ShiftCodes.WantedOff;
                }

                expected.Add((id, d, code));
            }
        }

        Assert.Equal(expected.OrderBy(c => c.Staff).ThenBy(c => c.Day), Saved(4));
        Assert.Equal(RosterOrigin.Imported, _db.GetSavedRosterInfo(Year, 4)!.Origin);
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));
    }

    [UiFact]
    public async Task PreviousMonthImportOfAWorkShiftOnAWantedOffDay_SavesItAndWarnsWithoutShowingTheMonth()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var solved = TestRosters.Solved(4);
        uint personId = solved.Assignments.Keys.First();
        int day = 10;
        var file = solved.Assignments.ToDictionary(a => a.Key, a => new Dictionary<int, string>(a.Value));
        file[personId][day] = ShiftCodes.Day;
        _db.SetWantedOff(personId, Year, 4, day); // 파일에는 그날 D가 있다.
        string name = _db.GetAllStaff().First(s => s.Id == personId).Name;

        string path = Path.Combine(_directory, "april-clash.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, 4, _db.GetAllStaff(), file);

        vm.PickImportFile = () => Task.FromResult<string?>(path);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await TestRosters.WaitUntil(() => _db.HasSavedSchedule(Year, 4));
        string message = vm.StatusMessage; // 생성하기 대화상자로 돌아가기 전에 알린 말.
        (await TestRosters.SetupDialogAsync(vm)).Cancel();
        await Within(generation, vm);

        Assert.Equal(ShiftCodes.Day, Saved(4).Single(c => c.Staff == personId && c.Day == day).Code); // 막지 않고 저장했다.
        Assert.Contains("4월 근무표를 불러와 저장했습니다", message);
        Assert.Contains("확인할 내용", message);
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {name} {day}일 D", message);
        Assert.Contains("4월 근무표를 열면", message);
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth)); // 화면의 달은 바뀌지 않는다.
    }

    [UiFact]
    public async Task ConcurrentMonth_RetryRefusesChangedCarryoverEvenWhenMayWouldStillBeValid()
    {
        using var other = new DatabaseService(_dbPath);
        var (vm, gen, old, flow, _) = await RunningOverSavedRosterAsync();
        MakeSavingFailAtDay20();
        gen.Let();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        FixSaving();
        var worker = Cells(gen.Result!).First(c => c.Day == 1 && ShiftCodes.IsOff(c.Code)).Staff;
        other.ReplaceSavedSchedule(Year, Month - 1, new() { [worker] = new() { [30] = ShiftCodes.Day } });
        ((SaveFailedDialogViewModel)vm.Dialog.Current!).Buttons[1].Invoke();
        await Within(flow, vm);
        Assert.Equal(old, Saved());
        Assert.Contains("전월", vm.StatusMessage);
        Assert.False(vm.HasKeptResult);
    }

    [UiFact]
    public async Task ConcurrentMonth_OnlyTheOffOnlyCarryoverFlagChanging_StillDiscardsTheResult()
    {
        using var other = new DatabaseService(_dbPath);
        // 만들어 주는 근무표(Solved)는 솔버가 플랫폼마다 다르게 풀 수 있다. 밤 근무 뒤 휴무만 이어진 직원이 5월에 낮·저녁·M 없이 N으로 시작하면
        // 처음 만들기부터 하드 제약 위반으로 저장되지 않으므로, 5월 첫 근무가 N이 아닌 직원을 골라 어느 근무표로도 처음 만들기가 저장되게 한다.
        uint worker = TestRosters.Solved(Month).Assignments.OrderBy(a => a.Key)
            .First(a => a.Value.OrderBy(d => d.Key).Select(d => d.Value).FirstOrDefault(code => !ShiftCodes.IsOff(code)) != ShiftCodes.Night).Key;
        // 4월 20·21일 밤 근무 뒤 월말까지 휴무만 이어졌다.
        other.ReplaceSavedSchedule(Year, Month - 1, new() { [worker] = new() { [20] = ShiftCodes.Night, [21] = ShiftCodes.Night } });
        var (vm, gen, old, flow, _) = await RunningOverSavedRosterAsync();

        // 계산하는 동안 25일에 낮 근무가 들어갔다. 연속 근무, 밤 근무, 휴무 일수, 마지막 4일은 그대로이고 휴무만 이어졌는지만 달라진다.
        other.ReplaceSavedSchedule(Year, Month - 1, new() { [worker] = new() { [20] = ShiftCodes.Night, [21] = ShiftCodes.Night, [25] = ShiftCodes.Day } });
        gen.Let();
        await Within(flow, vm);

        Assert.Equal(old, Saved());
        Assert.Contains("전월", vm.StatusMessage);
        Assert.False(vm.HasKeptResult);
    }

    // 4월 30일 휴무가 새로 저장되어 전월 마지막 날 근무를 알게 된다. 연속 근무, 밤 근무, 휴무 일수, 마지막 4일은 그대로다.
    private void LearnLastDayOfPreviousMonth(uint worker)
    {
        using var other = new DatabaseService(_dbPath);
        other.ReplaceSavedSchedule(Year, Month - 1, new() { [worker] = new() { [30] = ShiftCodes.Off } });
    }

    private uint SelectedExtraNightWorker() => _db.GetAllStaff().First(s => s.Role == NurseRole.General).Id;

    [UiFact]
    public async Task ConcurrentMonth_OnlyLastDayKnownChangingForAnExtraNightWorker_DiscardsGeneratedResult()
    {
        var (vm, gen, old, flow, _) = await RunningOverSavedRosterAsync();
        LearnLastDayOfPreviousMonth(SelectedExtraNightWorker());
        gen.Let();
        await Within(flow, vm);
        Assert.Equal(old, Saved());
        Assert.Contains("전월", vm.StatusMessage);
    }

    [UiFact]
    public async Task ConcurrentMonth_OnlyLastDayKnownChangingForALeader_StillSavesGeneratedResult()
    {
        var (vm, gen, _, flow, _) = await RunningOverSavedRosterAsync();
        var before = _db.GetRosterRevision(Year, Month);
        LearnLastDayOfPreviousMonth(_db.GetAllStaff().First(s => s.Role == NurseRole.Leader).Id);
        gen.Let();
        await Within(flow, vm);
        Assert.NotEqual(before, _db.GetRosterRevision(Year, Month));
        Assert.DoesNotContain("전월", vm.StatusMessage);
    }

    [UiFact]
    public async Task ConcurrentMonth_OnlyLastDayKnownChangingWhenGenerationFails_ShowsTheFailureReasons()
    {
        var (vm, gen, old, flow, _) = await RunningOverSavedRosterAsync();
        gen.Result = Infeasible();
        LearnLastDayOfPreviousMonth(SelectedExtraNightWorker());
        gen.Let();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        Assert.Equal(["5월 3일에는 저녁 근무자를 채울 수 없습니다."], ((GenerationFailedDialogViewModel)vm.Dialog.Current!).Causes);
        ((GenerationFailedDialogViewModel)vm.Dialog.Current!).Cancel();
        await Within(flow, vm);
        Assert.Equal(old, Saved());
    }

    [UiFact]
    public async Task Import_OnlyLastDayKnownChanging_StillSaves()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var before = _db.GetRosterRevision(Year, Month);
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        LearnLastDayOfPreviousMonth(SelectedExtraNightWorker());
        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await Within(importing, vm);
        Assert.NotEqual(before, _db.GetRosterRevision(Year, Month));
        Assert.DoesNotContain("전월", vm.StatusMessage);
    }

    // ---- 불러오기 ------------------------------------------------------------------------------------------------

    [UiFact]
    public async Task Import_ShowsWhatWasReadBeforeSaving_AndCancelChangesNothing()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        string path = ExportedAlternative();

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var dialog = (ImportDialogViewModel)vm.Dialog.Current!;

        Assert.True(dialog.Replaces);
        Assert.Contains("삭제되고", dialog.ReplaceText);
        Assert.Equal($"직원 {_db.GetAllStaff().Count}명의 근무를 읽었습니다", dialog.ReadText);
        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.False(vm.CanImport);

        dialog.Cancel();
        await Within(importing, vm);

        Assert.Equal(old, Saved());
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task Import_Accepted_ReplacesTheSavedRoster_AndRecordsThatItWasImported()
    {
        var (vm, _, old) = await WithSavedRosterAsync();

        await Within(TestRosters.ImportAsync(vm, ExportedAlternative(), accept: true), vm);

        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(Saved(), Shown(vm));
        Assert.Contains("불러와 저장했습니다", vm.Toast.Text);
        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.Equal((RosterOrigin.Imported, ScheduleStopReason.None), (info.Origin, info.StopReason));
        Assert.Equal("파일에서 불러온 근무표입니다", vm.Panel.EndReasonText);
    }

    [UiFact]
    public async Task Import_WithoutASavedRoster_DoesNotWarnAboutReplacing()
    {
        var vm = NewVm(new ControlledGenerator());
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var dialog = (ImportDialogViewModel)vm.Dialog.Current!;

        Assert.False(dialog.Replaces);
        dialog.Save();
        await Within(importing, vm);
        Assert.True(vm.HasRoster);
    }

    [UiFact]
    public async Task Import_SaveError_ShowsTheCause_AndTheOldRosterStays()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        MakeSavingFailAtDay20();

        await Within(TestRosters.ImportAsync(vm, ExportedAlternative(), accept: true), vm);

        Assert.Equal(old, Saved());
        Assert.Equal(old, Shown(vm));
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
    }

    [UiFact]
    public async Task Import_ChangedWhileTheDialogIsOpen_DoesNotImport()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var edited = _db.GetAllStaff().First();
        edited.MaxConsecutiveDays = 2;
        Assert.Null(_db.UpdateStaff(edited));

        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await Within(importing, vm);
        TestRosters.CloseNotice(vm);

        Assert.Equal(old, Saved());
        Assert.True(vm.HasError);
    }

    // ---- 저장된 근무표 보기 --------------------------------------------------------------------------------------

    [UiFact]
    public async Task SavedRoster_IsCheckedWithEveryNonLeaderAllowedToWorkNights_WhateverTheSelection()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        Assert.Empty(vm.ValidationWarnings);
        foreach (var member in vm.StaffList.Where(s => s.Role != NurseRole.Leader))
        {
            vm.SetNightChoice(member.Id, false);
        }

        vm.LoadStaffAndSetupMonth();

        Assert.Empty(vm.ValidationWarnings);
        Assert.Equal(0, vm.Panel.Count);
        Assert.All(vm.RosterRows.SelectMany(r => r.Cells), cell => Assert.False(cell.HasWarning));
    }

    [UiFact]
    public async Task ShownRoster_IsCheckedAgainstTheCurrentTeams_SoAnEmptyTeamShowsAsAnIssue()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        Assert.Equal(0, vm.Panel.Count);

        Assert.Null(_db.AddTeam("빈팀"));
        vm.LoadStaffAndSetupMonth();

        Assert.Contains(vm.Panel.Issues, i => i.Text.Contains("빈팀"));
        Assert.True(vm.IsStateBad);
    }

    [Fact]
    public void Restart_ShowsTheSavedRosterOfTheCurrentMonth()
    {
        var today = DateTime.Today;
        var staff = _db.GetAllStaff();
        _db.ReplaceSavedSchedule(today.Year, today.Month, staff.ToDictionary(s => s.Id, s => new Dictionary<int, string> { [1] = ShiftCodes.Day }));

        var restarted = new RosterViewModel(_db, TestRosters.Generate);

        Assert.True(restarted.HasRoster);
        Assert.Equal($"{today.Year}년 {today.Month}월 근무표", restarted.RosterTitle);
        Assert.Equal(staff.Count, restarted.RosterRows.Count);
        Assert.All(restarted.RosterRows, row => Assert.Equal(ShiftCodes.Day, row.Cells[0].ShiftCode));
        Assert.Equal("기록 없음", restarted.Panel.MadeOnText); // 기록 없이 저장된 달도 열린다.
    }

    [Fact]
    public void PageChangesAndReload_ShowTheSavedRosterOfTheMonth()
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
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
    }

    [Fact]
    public void WantedOffEnteredAfterwards_ContradictingTheSavedRoster_ShowsInThePanel()
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        var roster = main.RosterVm;
        roster.SelectedYear = Year;
        roster.SelectedMonth = Month;
        roster.LoadSavedSchedule();
        Assert.Equal(0, roster.Panel.Count);
        var saved = Saved();

        var worker = roster.RosterRows.SelectMany(r => r.Cells).First(c => ShiftCodes.IsWorking(c.ShiftCode));
        main.ShowWantedOffCommand.Execute(null);
        _db.SetWantedOff(worker.StaffId, Year, Month, worker.Day);
        main.ShowRosterCommand.Execute(null);

        Assert.Contains(roster.Panel.Issues, i => i.Issue.StaffId == worker.StaffId && i.Issue.Day == worker.Day);
        Assert.True(roster.RosterRows.SelectMany(r => r.Cells).First(c => c.StaffId == worker.StaffId && c.Day == worker.Day).HasWarning);
        Assert.Equal(saved, Saved());
        Assert.Equal($"⚠ 확인 필요 {roster.Panel.Count}건", roster.StateText);
    }

    [Fact]
    public void NightChoices_SurviveReloadsForStaffWhoStillExist()
    {
        var vm = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };
        var general = vm.StaffList.Where(s => s.Role != NurseRole.Leader).ToList();
        vm.SetNightChoice(general[0].Id, false);
        vm.SetNightChoice(general[1].Id, false);
        _db.RemoveStaff(general[1].Id);
        _db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "새직원", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });

        vm.LoadStaffAndSetupMonth();

        Assert.False(vm.IsNightChosen(general[0].Id));
        Assert.True(vm.IsNightChosen(vm.StaffList.First(s => s.Name == "새직원").Id));
    }

    private static (string, int, int, int) Describe(PreviousMonthCarryover c) =>
        (string.Join(",", c.Last4DaysShifts), c.ConsecutiveWorkDaysAtMonthEnd, c.ConsecutiveNightsAtMonthEnd, c.OffDaysAfterLastNightAtMonthEnd);

    // 4월 마지막 7일(직원 순서대로). 이 끝에서는 5월을 규칙대로 만들 수 있으므로 탐색 순서와 상관없이 같은 결과를 본다.
    private static readonly string[] AprilEndsThatMayContinues =
        ["ODOMDDD", "NNNOOEO", "OODDEOO", "DOENOOE", "EEOENNN", "DDDDODO", "MEOOENN", "OOEEOEE", "EONNNOO", "NNOODOD"];

    [UiFact]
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
        var may = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month, RandomSeed = 42 };
        await Within(TestRosters.GenerateAsync(may));

        Assert.True(may.HasRoster);
        Assert.False(may.HasError);
        Assert.Empty(may.ValidationWarnings);
    }

    // ---- 대화상자 흐름으로 옮긴 옛 시험 ------------------------------------------------------------------------

    /// <summary>저장이나 읽기를 정한 대로 실패시킨다.</summary>
    internal sealed class FailingDatabase(string path) : DatabaseService(path)
    {
        public Exception? SaveFailure { get; set; }
        public bool FailReadingTargetMonth { get; set; }

        public override AppError? TryReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
            SavedRosterInfoEntity info, RosterRevision expected, Func<AppError?>? validate = null)
        {
            if (SaveFailure is not null)
            {
                throw SaveFailure;
            }

            return base.TryReplaceSavedSchedule(year, month, assignments, info, expected, validate);
        }

        public override List<ConfirmedScheduleEntity> GetSavedSchedule(int year, int month) =>
            FailReadingTargetMonth && month == Month ? throw new InvalidOperationException("읽기 실패 시험") : base.GetSavedSchedule(year, month);
    }

    [UiTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveFailureOfAnyKind_IsReportedInKoreanAndNeverEscapesTheCommand(bool readingFailsToo)
    {
        using var db = TestRosters.OpenFailing(Path.Combine(_directory, "failing.db"), out var failing);
        var vm = new RosterViewModel(db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        failing.SaveFailure = new InvalidOperationException("disk quota exceeded");
        failing.FailReadingTargetMonth = readingFailsToo;

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var dialog = (SaveFailedDialogViewModel)vm.Dialog.Current!;

        Assert.Equal(
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요."
            + (readingFailsToo ? " 저장된 근무표도 읽지 못해 화면을 비웠습니다." : string.Empty)
            + " (원인: disk quota exceeded)",
            dialog.Cause);
        Assert.False(vm.IsGenerating);
        Assert.False(db.HasSavedSchedule(Year, Month)); // 저장은 일어나지 않았다.
        Assert.Empty(vm.RosterRows); // 저장되지 않은 근무표를 저장됨으로 보이지 않는다.
        dialog.Buttons[0].Invoke(); // 결과 버리기
        await Within(TestRosters.FinishAsync(vm, generation), vm);
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task ImportSaveFailureOfAnyKind_NeverEscapesTheCommand()
    {
        using var db = TestRosters.OpenFailing(Path.Combine(_directory, "failing_import.db"), out var failing);
        var vm = new RosterViewModel(db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        string file = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        new RosterExcelService().ExportScheduleToExcel(file, Year, Month, db.GetAllStaff(), Alternative().Assignments);
        failing.SaveFailure = new UnauthorizedAccessException("denied");

        await Within(TestRosters.ImportAsync(vm, file, accept: true), vm);

        Assert.True(vm.HasError);
        Assert.StartsWith("근무표를 저장하지 못했습니다. ", vm.StatusMessage);
        Assert.DoesNotContain("불러와 저장했습니다", vm.Toast.Text);
        Assert.False(db.HasSavedSchedule(Year, Month));
    }

    [UiFact]
    public async Task Generate_JanuaryNamesDecemberOfThePreviousYear()
    {
        var vm = NewVm(new ControlledGenerator(), month: 1);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.Contains(setup.Checks, c => c.IsWarning && c.Title == "전월 근무표 없음" && c.Detail.StartsWith("12월 말"));
        setup.Cancel();
        await Within(generation, vm);
    }

    [UiFact]
    public async Task Generate_DialogWarnsAboutReplacingOnlyForAMonthThatHasARoster()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        vm.StepMonthCommand.Execute(1);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.False(setup.Replaces); // 다른 달에 근무표가 있어도 이 달에는 없다.
        Assert.Equal("생성 시작", setup.Buttons.Last().Text);
        setup.Cancel();
        await Within(generation, vm);
    }

    [UiFact]
    public async Task Generate_WhenNextMonthIsNotGuaranteed_SavesAndTellsTheUser()
    {
        var gen = new ControlledGenerator { Result = TestRosters.Solved(Month) };
        gen.Result.NextMonthNotGuaranteed = true;
        var vm = NewVm(gen);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.False(vm.HasError);
        Assert.NotEmpty(Saved());
        Assert.Contains("6월 1~5일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다.", vm.Toast.Text);
    }

    [UiFact]
    public async Task Generate_ErrorObjectFromTheEngine_ShowsItsTextAndKeepsTheCausesAndTheSavedRoster()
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
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        var failed = (GenerationFailedDialogViewModel)vm.Dialog.Current!;

        Assert.StartsWith("근무표 모델을 만들지 못했습니다(솔버 상태: ModelInvalid). 개발자에게 알려 주세요.", failed.Message);
        Assert.Equal(["- 원인"], failed.Causes);
        failed.Cancel();
        await Within(generation, vm);
        Assert.Equal(old, Saved());

        // 다른 탭에 다녀와도 같은 문장과 원인이 남는다.
        vm.LoadStaffAndSetupMonth();
        Assert.StartsWith("근무표 모델을 만들지 못했습니다", vm.Panel.FailureMessage);
        Assert.Equal(["- 원인"], vm.Panel.FailureCauses);
    }

    [UiFact]
    public async Task Generate_EverythingChangedWhileRunning_NamesEachChange()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day);
        vm.SetNightChoice(vm.StaffList.First(s => s.Role == NurseRole.General).Id, false);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "희망 휴무, 추가 밤 근무자 선택이 바뀌어", worker);
    }

    [UiFact]
    public async Task Generate_ChangeWhileRunning_WithoutASavedRoster_SavesNothingAndDoesNotMentionOne()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month, 3);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.True(vm.HasError);
        Assert.Contains("희망 휴무가 바뀌어", vm.StatusMessage);
        Assert.DoesNotContain("저장된 근무표", vm.StatusMessage);
        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
    }

    [UiFact]
    public async Task Generate_ChangeWhileRunning_ForgetsAnEarlierFailure()
    {
        var gen = new ControlledGenerator { Result = Infeasible() };
        var vm = NewVm(gen);
        await Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.Panel.HasFailure);

        gen.Result = Alternative();
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month, 3);
        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.Panel.HasFailure); // 이전 실패의 이유가 새 만들기의 안내와 섞이지 않는다.
        Assert.True(vm.HasError);
    }

    [UiFact]
    public async Task Generate_TeamRenamedAndWantedOffChangedWhileRunning_DiscardsForTheWantedOffAndShowsTheNewName()
    {
        var (vm, gen, old, generation, _) = await RunningOverSavedRosterAsync();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day);
        Assert.Null(_db.RenameTeam(1, "내과"));

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        AssertDiscarded(vm, old, "희망 휴무가 바뀌어", worker);
        Assert.DoesNotContain("팀이 바뀌어", vm.StatusMessage); // 이름만 바뀐 것은 바뀐 입력이 아니다.
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 1 && s.TeamDisplayName == "내과");
    }

    [UiFact]
    public async Task Generate_WantedOffOfAnotherMonthBeyondTheLookaheadChangedWhileRunning_StillSaves()
    {
        var (vm, gen, _, generation, _) = await RunningOverSavedRosterAsync();
        _db.SetWantedOff(vm.StaffList[0].Id, Year, Month + 1, CpSatSolverSettings.LookaheadDays + 1);

        gen.Let();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.HasError);
        Assert.Equal(Cells(Alternative()), Saved());
    }

    [UiFact]
    public async Task Generate_ResultBreakingAHardRule_WithoutASavedRoster_SavesNothing()
    {
        var broken = Alternative();
        var gen = new ControlledGenerator { Result = broken };
        var vm = NewVm(gen);
        var leader = _db.GetAllStaff().First(s => s.Role == NurseRole.Leader);
        broken.Assignments[leader.Id][1] = ShiftCodes.Evening; // 리더에게 저녁 근무

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Empty(Saved());
        Assert.Empty(vm.RosterRows);
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 않았습니다", vm.StatusMessage);
    }

    [UiFact]
    public async Task Generate_ResultThatWorksAWantedOffDay_IsNotSaved()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        gen.Result = Alternative();
        var worker = Cells(Alternative()).First(c => ShiftCodes.IsWorking(c.Code));
        _db.SetWantedOff(worker.Staff, Year, Month, worker.Day); // 시작하기 전에 정한 희망 휴무를 솔버가 어긴 경우

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Equal(old, Saved());
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 않았습니다", vm.StatusMessage);
    }

    [UiFact]
    public async Task Generate_ResultWithNightsForSomeoneNotChosen_IsNotSaved()
    {
        // 팀마다 추가 밤 근무자가 4명 이상이어야 한 명을 뺄 수 있다(1인 월 7회). 팀마다 일반 한 명을 더 두고, 그 직원들까지 담은 근무표를 만든다.
        foreach (int team in new[] { 1, 2 })
        {
            Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = $"추가{team}", Role = NurseRole.General, TeamId = team }));
        }

        var all = _db.GetAllStaff();
        var made = TestRosters.SolveOnce(new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = all, Teams = _db.GetTeams(),
            LeaderNightDelegates = all.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Carryover = _db.GetCarryover(Year, Month, all), RandomSeed = 7, Options = TestRosters.Quick(),
        });
        Assert.True(made.IsFeasible, made.ErrorMessage);
        var gen = new ControlledGenerator { Result = made };
        var vm = NewVm(gen);
        var nightWorker = Cells(made).First(c => c.Code == ShiftCodes.Night && vm.StaffList.First(s => s.Id == c.Staff).Role != NurseRole.Leader).Staff;
        vm.SetNightChoice(nightWorker, false);

        await Within(TestRosters.GenerateAsync(vm), vm);

        Assert.Empty(Saved());
        Assert.True(vm.HasError);
        Assert.Contains("추가 밤 근무자로 선택하지 않은", vm.StatusMessage);
    }

    [UiFact]
    public async Task Generate_TeamAddedWhileTheDialogIsOpen_SaysTheInputChangedAndDoesNotStart()
    {
        var (vm, gen, old) = await WithSavedRosterAsync();
        int calls = gen.Calls;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Null(_db.AddTeam("셋째팀"));

        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.Equal(calls, gen.Calls);
        Assert.True(vm.HasError);
        Assert.StartsWith("묻는 동안 달이나 직원 정보, 팀이 바뀌어", vm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.Contains(vm.Teams, t => t.Name == "셋째팀");
    }

    [UiFact]
    public async Task Generate_StaffChangedWhileTheDialogIsOpen_DoesNotMentionTeams()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "묻는중직원", Role = NurseRole.General, TeamId = 1 }));

        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.StartsWith("묻는 동안 달이나 직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(0, gen.Calls);
    }

    [UiFact]
    public async Task Generate_TeamRenamedWhileTheDialogIsOpen_ShowsTheNewName()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Null(_db.RenameTeam(2, "외과"));

        setup.Start();
        await Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(["1팀", "외과"], vm.Teams.Select(t => t.Name));
        Assert.Contains(vm.StaffList, s => s.TeamId == 2 && s.TeamDisplayName == "외과");
    }

    [UiFact]
    public async Task ReloadRequestedWhileADialogIsOpen_IsDoneWhenItIsAnswered()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var question = new PromptViewModel(vm.Dialog).AskAsync("직원 삭제", "삭제할까요?", "삭제");
        var removed = _db.GetAllStaff().Last(s => s.Role == NurseRole.General);
        _db.RemoveStaff(removed.Id);
        Assert.Null(_db.RenameTeam(1, "내과"));
        vm.LoadStaffAndSetupMonth();
        Assert.Contains(vm.StaffList, s => s.Id == removed.Id); // 묻는 동안에는 화면을 바꾸지 않는다.
        Assert.Equal(["1팀", "2팀"], vm.Teams.Select(t => t.Name));

        vm.Dialog.Current!.Cancel();
        Assert.False(await question);

        Assert.DoesNotContain(vm.StaffList, s => s.Id == removed.Id);
        Assert.DoesNotContain(vm.RosterRows, r => r.Staff.Id == removed.Id);
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
        Assert.NotEqual(old, Saved()); // 지운 직원의 칸은 저장소에서도 사라졌다.
    }

    [UiFact]
    public async Task Import_FinishedWhileAnotherDialogIsOpen_TellsTheUserAndKeepsTheRoster()
    {
        var (saved, _, old) = await WithSavedRosterAsync();
        string path = ExportedAlternative();
        var excel = new HeldExcelService();
        var vm = new RosterViewModel(_db, new ControlledGenerator().Generate, excel) { SelectedYear = Year, SelectedMonth = Month };
        var import = vm.ImportFromExcelCommand.ExecuteAsync(path);
        var question = new PromptViewModel(vm.Dialog).AskAsync("직원 삭제", "삭제할까요?", "삭제");

        excel.Let();
        await Within(import);

        Assert.True(vm.HasError);
        Assert.Contains("질문에 답한 뒤 다시 불러와 주세요", vm.StatusMessage);
        Assert.IsType<PromptViewModel>(vm.Dialog.Current);
        Assert.Equal(old, Saved());
        vm.Dialog.Current!.Cancel();
        await question;
    }

    [UiFact]
    public async Task Import_Dialog_NamesWhatTheFileWillNotBring()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var first = vm.StaffList[0];
        string path = WriteRosterFile(31, (first.Id.ToString(), first.Name, ["D", "X"]), ("999", "아무개", ["D"]));

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var dialog = (ImportDialogViewModel)vm.Dialog.Current!;

        Assert.Equal($"직원 {1}명의 근무를 읽었습니다", dialog.ReadText);
        Assert.Contains(dialog.Notes, n => n.StartsWith("일치하는 직원이 없어 건너뛴 행: "));
        Assert.Contains(dialog.Notes, n => n.StartsWith("파일에 없어 휴무로 채운 직원: ") && n.Contains(" 외 "));
        Assert.Contains(dialog.Notes, n => n.StartsWith("알 수 없는 근무 코드라 휴무로 읽은 칸"));
        Assert.True(dialog.Replaces);
        dialog.Cancel();
        await Within(importing, vm);
    }

    [UiFact]
    public async Task Import_Dialog_HasNoNotesWhenTheFileIsReadAsIs()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        string path = WriteRosterFile(31, vm.StaffList.Select(s => (s.Id.ToString(), s.Name, new[] { "D" })).ToArray());

        var importing = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var dialog = (ImportDialogViewModel)vm.Dialog.Current!;

        Assert.False(dialog.HasNotes);
        Assert.Equal($"직원 {vm.StaffList.Count}명의 근무를 읽었습니다", dialog.ReadText);
        dialog.Cancel();
        await Within(importing, vm);
    }

    private string WriteRosterFile(int days, params (string Id, string Name, string[] Shifts)[] rows)
    {
        string path = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        List<string?> header = ["ID", "이름", .. Enumerable.Range(1, days).Select(d => $"{d}일")];
        var lines = new List<IReadOnlyList<string?>> { header };
        lines.AddRange(rows.Select(row => (IReadOnlyList<string?>)(List<string?>)
            [row.Id, row.Name, .. Enumerable.Range(1, days).Select(d => d <= row.Shifts.Length ? row.Shifts[d - 1] : ShiftCodes.Off)]));
        XlsxTestFile.WriteSimpleSheet(path, lines);
        return path;
    }

    [UiFact]
    public async Task Import_TeamAddedWhileTheDialogIsOpen_DoesNotImport()
    {
        var (vm, _, old) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        Assert.Null(_db.AddTeam("셋째팀"));

        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await Within(importing, vm);
        TestRosters.CloseNotice(vm);

        Assert.Equal(old, Saved());
        Assert.True(vm.HasError);
    }

    [UiFact]
    public async Task Import_TeamRenamedWhileTheDialogIsOpen_StillImportsAndShowsTheNewName()
    {
        var (vm, _, _) = await WithSavedRosterAsync();
        var importing = vm.ImportFromExcelCommand.ExecuteAsync(ExportedAlternative());
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        Assert.Null(_db.RenameTeam(1, "내과"));

        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await Within(importing, vm);

        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.Equal(Cells(Alternative()), Saved());
        Assert.Equal(["내과", "2팀"], vm.Teams.Select(t => t.Name));
    }

    [UiFact]
    public async Task ImportedRoster_IsCheckedWithEveryNonLeaderAllowedToWorkNights()
    {
        var vm = NewVm(new ControlledGenerator());
        string path = ExportedAlternative();
        foreach (var member in vm.StaffList.Where(s => s.Role != NurseRole.Leader))
        {
            vm.SetNightChoice(member.Id, false);
        }

        await Within(TestRosters.ImportAsync(vm, path, accept: true), vm);

        Assert.True(vm.HasRoster);
        Assert.Empty(vm.ValidationWarnings);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == "추가 밤 근무자 외 밤 근무 금지");
    }

    [UiFact]
    public async Task Failure_IsStillShownAfterReturningFromAnotherPage()
    {
        var (vm, gen, _) = await WithSavedRosterAsync();
        gen.Result = Infeasible();
        await Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.Panel.HasFailure);

        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.LoadSavedSchedule();
        Assert.False(main.RosterVm.Panel.HasFailure); // 다른 창에서는 이유가 없다.
        vm.LoadStaffAndSetupMonth(); // 다른 쪽에 다녀온 뒤 같은 화면
        Assert.True(vm.Panel.HasFailure);
        Assert.Equal("모든 규칙을 지키는 근무표가 없습니다.", vm.Panel.FailureMessage);
    }

    [Fact]
    public void ExtraNightStaffNeeded_FollowsTheDaysAndTheLeaders()
    {
        // 한 사람의 상한은 월 7회와 밤 근무 간격 규칙까지 본 MaxNightsWithGapRule 중 작은 쪽이다(31일·28일 모두 7회).
        Assert.Equal(4, RosterMath.AdditionalNightStaffNeeded(31, 1)); // (31 − 4) / 7 올림
        Assert.Equal(5, RosterMath.AdditionalNightStaffNeeded(31, 0)); // 31 / 7 올림
        Assert.Equal(4, RosterMath.AdditionalNightStaffNeeded(28, 1)); // 24 / 7 올림
        Assert.Equal(7, RosterMath.AdditionalNightStaffNeeded(31, 1, minOffDays: 26)); // 근무일이 5일뿐이면 한 사람이 최대 4회
        Assert.Equal(0, RosterMath.AdditionalNightStaffNeeded(28, 7)); // 리더가 모두 맡는다
    }

    [Fact]
    public void Solved_RostersWithDifferentSeedsDiffer()
    {
        Assert.NotEqual(Cells(TestRosters.Solved(Month, seed: 7)), Cells(TestRosters.Solved(Month, seed: 42)));
    }

    [Fact]
    public void ThereIsNoConfirmStepOrCellEditingLeft()
    {
        var names = typeof(RosterViewModel).GetMembers().Select(m => m.Name)
            .Concat(typeof(RosterCellViewModel).GetMembers().Select(m => m.Name))
            .Concat(typeof(MainViewModel).GetMembers().Select(m => m.Name))
            .ToList();

        Assert.DoesNotContain(names, n => n.Contains("Confirm", StringComparison.OrdinalIgnoreCase) && n != "ConfirmedScheduleEntity");
        Assert.DoesNotContain(names, n => n is "TryEditCell" or "IsManualEdit" or "HasCandidate" or "IsUnconfirmedCandidate" or "StopGenerationCommand");
    }
}
