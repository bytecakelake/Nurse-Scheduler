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

/// <summary>
/// 생성하기 대화상자의 전월 불러오기가 파일 선택이나 읽기에서 멈춰 있는 동안(대화상자가 없다) 희망 휴무 화면에서 달을 바꾸거나
/// 희망 휴무를 넣고 돌아온 경우. 작업 중에는 근무표의 달을 옮기지 않고, 작업이 끝나면 화면과 옆 창이 저장소와 맞아야 한다.
/// </summary>
public class PendingFlowReloadTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"test_pending_reload_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public PendingFlowReloadTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "roster.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // 5월 근무표를 저장해 둔 채 희망 휴무 화면에서 생성하기를 열고, 전월 파일 불러오기를 눌러 파일 선택에서 멈춘다.
    private async Task<(MainViewModel Main, TaskCompletionSource<string?> Picker)> PickerPendingAsync(RosterExcelService? excel = null)
    {
        _db.ReplaceSavedSchedule(Year, Month, TestRosters.Solved(Month).Assignments);
        var main = new MainViewModel(() => { }, _db, generate: new ControlledGenerator().Generate, excelService: excel);

        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.ShowRosterCommand.Execute(null);
        var picker = new TaskCompletionSource<string?>();
        main.RosterVm.PickImportFile = () => picker.Task;
        main.ShowWantedOffCommand.Execute(null);
        main.WantedOffVm.GenerateCommand.Execute(null);
        var setup = await TestRosters.SetupDialogAsync(main.RosterVm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => !main.Dialog.IsOpen, main.Dialog);
        Assert.True(main.RosterVm.IsBusy); // 파일을 고르는 동안에도 흐름은 이어진다.
        return (main, picker);
    }

    // 파일 선택을 취소하고, 다시 열린 생성하기 대화상자도 취소한 뒤 흐름이 끝나기를 기다린다. 다시 열린 대화상자의 달을 돌려준다.
    private static async Task<string> CancelPickerAndSetupAsync(MainViewModel main, TaskCompletionSource<string?> picker)
    {
        picker.SetResult(null);
        var again = await TestRosters.SetupDialogAsync(main.RosterVm);
        string title = again.Title;
        again.Cancel();
        await TestRosters.WaitUntil(() => !main.RosterVm.IsBusy, main.Dialog);
        return title;
    }

    // 같은 저장소를 새로 연 화면. 작업이 끝난 화면은 이것과 같아야 한다.
    private RosterViewModel Reopened(int year, int month)
    {
        var fresh = new RosterViewModel(_db, new ControlledGenerator().Generate) { SelectedYear = year, SelectedMonth = month };
        fresh.LoadStaffAndSetupMonth();
        return fresh;
    }

    private static void AssertShowsTheSelectedMonth(RosterViewModel roster, int month)
    {
        Assert.Equal((Year, month), (roster.SelectedYear, roster.SelectedMonth));
        Assert.Equal((Year, month), (roster.ShownYear, roster.ShownMonth));
    }

    [UiFact]
    public async Task PickerPending_MonthChangedOnTheWantedOffPage_DoesNotMoveTheRosterAndSelectedAndShownMonthsAgree()
    {
        var (main, picker) = await PickerPendingAsync();

        main.WantedOffVm.StepMonthCommand.Execute(1); // 희망 휴무 화면은 6월을 본다.
        main.ShowRosterCommand.Execute(null); // 이전으로
        Assert.Equal(AppPage.Roster, main.Page);
        AssertShowsTheSelectedMonth(main.RosterVm, Month); // 작업 중에는 근무표의 달을 옮기지 않는다.

        string title = await CancelPickerAndSetupAsync(main, picker);

        Assert.Contains($"{Month}월", title); // 다시 열린 대화상자도 처음의 달이다.
        AssertShowsTheSelectedMonth(main.RosterVm, Month);
        Assert.NotEmpty(main.RosterVm.RosterRows);
        main.ShowWantedOffCommand.Execute(null);
        Assert.Equal((Year, Month), (main.WantedOffVm.SelectedYear, main.WantedOffVm.SelectedMonth)); // 다시 들어가면 근무표의 달이다.
    }

    [UiFact]
    public async Task PickerPending_GenerateOnTheWantedOffPageOfAnotherMonth_IsRefusedWithoutMovingTheTarget()
    {
        var (main, picker) = await PickerPendingAsync();

        main.WantedOffVm.StepMonthCommand.Execute(1);
        main.WantedOffVm.GenerateCommand.Execute(null); // 작업 중에는 생성하기가 시작되지 않으므로 달도 옮기지 않는다.
        AssertShowsTheSelectedMonth(main.RosterVm, Month);

        string title = await CancelPickerAndSetupAsync(main, picker);

        Assert.Contains($"{Month}월", title);
        AssertShowsTheSelectedMonth(main.RosterVm, Month);
    }

    [UiFact]
    public async Task PickerPending_WantedOffAddedOnAWorkDay_IsShownInTheStatePanelOnceTheFlowEnds()
    {
        var (main, picker) = await PickerPendingAsync();
        int before = main.RosterVm.Panel.Count;

        // 저장된 근무표에서 근무가 있는 칸 하나(어느 칸인지는 근무표를 보고 정한다)에 희망 휴무를 넣고 돌아온다.
        var saved = _db.GetSavedSchedule(Year, Month);
        var work = saved.First(c => ShiftCodes.IsWorking(c.ShiftCode));
        var row = main.WantedOffVm.WantedOffRows.Single(r => r.Staff.Id == work.StaffMemberId);
        row.Cells[work.Day - 1].ToggleCommand.Execute(null);
        Assert.Single(_db.GetWantedOffs(Year, Month));
        main.ShowRosterCommand.Execute(null);

        await CancelPickerAndSetupAsync(main, picker);

        var reopened = Reopened(Year, Month);
        Assert.True(reopened.Panel.Count > before); // 희망 휴무인데 근무가 있는 칸이 생겼다.
        Assert.Equal(reopened.Panel.Count, main.RosterVm.Panel.Count);
        Assert.Equal(reopened.StateText, main.RosterVm.StateText);
        AssertShowsTheSelectedMonth(main.RosterVm, Month);
    }

    [UiFact]
    public async Task ImportPickerPending_MonthStepIsBlocked_AndTheFileIsSavedToTheMonthThePickerOpenedFor()
    {
        _db.ReplaceSavedSchedule(Year, Month, new() { [_db.GetAllStaff()[0].Id] = new() { [1] = ShiftCodes.Day } });
        var before = _db.GetRosterRevision(Year, Month);
        var vm = new RosterViewModel(_db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        vm.LoadStaffAndSetupMonth();
        var picker = new TaskCompletionSource<string?>();
        vm.PickImportFile = () => picker.Task;
        string path = Path.Combine(_directory, "may.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), TestRosters.Solved(Month).Assignments);

        var flow = vm.ShowImportCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy); // 파일 선택 창이 떠 있는 동안에도 작업 중이다.
        Assert.False(vm.StepMonthCommand.CanExecute(1));
        Assert.False(vm.TrySelectMonth(Year, Month + 1));
        Assert.Equal((Year, Month), (vm.SelectedYear, vm.SelectedMonth));

        picker.SetResult(path);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        var import = (ImportDialogViewModel)vm.Dialog.Current!;
        Assert.Equal($"{Month}월 근무표를 파일에서 불러오기", import.Title);
        import.Save();
        await TestRosters.Within(flow, vm);

        Assert.False(_db.HasSavedSchedule(Year, Month + 1));
        Assert.NotEqual(before, _db.GetRosterRevision(Year, Month)); // 파일 선택 창을 연 달에 저장했다.
        AssertShowsTheSelectedMonth(vm, Month);
        Assert.False(vm.IsBusy);
    }

    /// <summary>그 달의 희망 휴무를 처음 읽은 직후에 한 번, 정해 둔 변경(다른 앱이 신청한 것과 같다)을 끼워 넣는 저장소.</summary>
    private sealed class ChangingDatabase(string path) : DatabaseService(path)
    {
        public Action? AfterFirstWantedOffRead { get; set; }

        public override List<WantedOffEntity> GetWantedOffs(int year, int month)
        {
            var read = base.GetWantedOffs(year, month);
            var change = AfterFirstWantedOffRead;
            AfterFirstWantedOffRead = null;
            change?.Invoke();
            return read;
        }
    }

    [UiFact]
    public void WantedOffAddedWhileTheMonthIsBeingRead_TheGridCountAndDeferredReloadUseOneSnapshot()
    {
        using var db = new ChangingDatabase(Path.Combine(_directory, "changing.db"));
        TestRosters.AddStaffTo(db);
        var first = db.GetAllStaff()[0];
        db.ReplaceSavedSchedule(Year, Month, new() { [first.Id] = new() { [1] = ShiftCodes.Day } }); // 5일은 휴무다.
        var vm = new RosterViewModel(db, new ControlledGenerator().Generate) { SelectedYear = Year, SelectedMonth = Month };
        db.AfterFirstWantedOffRead = () => db.SetWantedOff(first.Id, Year, Month, 5);

        vm.LoadStaffAndSetupMonth();

        // 한 번 읽은 희망 휴무로 칸과 건수를 채운다. 칸이 휴무인데 건수만 1건이면 안 된다.
        string shown = vm.RosterRows.Single(r => r.Staff.Id == first.Id).Cells[4].ShiftCode;
        Assert.Equal(vm.WantedOffCount, vm.RosterRows.SelectMany(r => r.Cells).Count(c => c.ShiftCode == ShiftCodes.WantedOff));

        // 대화상자가 떠 있는 동안 미룬 다시 불러오기는, 화면을 채운 뒤 바뀐 희망 휴무를 알아차리고 다시 불러온다.
        var notice = new NoticeDialogViewModel("확인해 주세요", "시험");
        vm.Dialog.Show(notice);
        vm.LoadStaffAndSetupMonth();
        Assert.Equal(shown, vm.RosterRows.Single(r => r.Staff.Id == first.Id).Cells[4].ShiftCode);
        vm.Dialog.Close(notice);

        Assert.Equal(ShiftCodes.WantedOff, vm.RosterRows.Single(r => r.Staff.Id == first.Id).Cells[4].ShiftCode);
        Assert.Equal(1, vm.WantedOffCount);
    }

    [UiFact]
    public async Task FileReadPending_MonthChangedOnTheWantedOffPage_StillImportsThePreviousMonthOfTheFlow()
    {
        var excel = new HeldExcelService();
        var (main, picker) = await PickerPendingAsync(excel);
        string path = Path.Combine(_directory, "april.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, 4, _db.GetAllStaff(), TestRosters.Solved(4).Assignments);
        picker.SetResult(path);
        await TestRosters.WaitUntil(() => main.RosterVm.IsImporting, main.Dialog);

        main.WantedOffVm.StepMonthCommand.Execute(1); // 파일을 읽는 동안 희망 휴무 화면에서 6월로 갔다가 돌아온다.
        main.ShowRosterCommand.Execute(null);
        excel.Let();

        await TestRosters.WaitUntil(() => main.Dialog.Current is ImportDialogViewModel, main.Dialog);
        var import = (ImportDialogViewModel)main.Dialog.Current!;
        Assert.Equal("4월 근무표를 파일에서 불러오기", import.Title); // 저장할 달은 그대로 4월이다.
        import.Save();
        var again = await TestRosters.SetupDialogAsync(main.RosterVm);
        again.Cancel();
        await TestRosters.WaitUntil(() => !main.RosterVm.IsBusy, main.Dialog);

        Assert.True(_db.HasSavedSchedule(Year, 4));
        AssertShowsTheSelectedMonth(main.RosterVm, Month);
    }
}
