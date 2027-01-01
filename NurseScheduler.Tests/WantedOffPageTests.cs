using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>희망 휴무 화면: 안내와 버튼 이름, 칸마다 바로 저장하고 저장하지 못하면 칸을 되돌림, 근무표 화면의 생성하기로 이어짐.</summary>
public class WantedOffPageTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_wanted_off_{Guid.NewGuid():N}.db");
    private readonly DatabaseService _db;

    public WantedOffPageTests()
    {
        _db = TestRosters.OpenWithStaff(_path);
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private WantedOffViewModel New(ToastViewModel? toast = null)
    {
        var vm = new WantedOffViewModel(_db, new ShiftColorsViewModel(_db), new SettingsViewModel(_db), toast);
        vm.ShowMonth(Year, Month);
        return vm;
    }

    private void SaveRoster(int month) => _db.ReplaceSavedSchedule(Year, month, new() { [1] = new() { [1] = ShiftCodes.Day } });

    [Fact]
    public void WithoutARoster_TheButtonSaysGenerate_AndTheHintOnlySaysCellsSaveAtOnce()
    {
        var vm = New();

        Assert.False(vm.HasRoster);
        Assert.Equal("생성하기", vm.GenerateLabel);
        Assert.Equal("칸을 누르면 바로 저장됩니다", vm.Hint);
    }

    [Fact]
    public void WithARoster_TheButtonSaysRegenerate_AndTheHintSaysChangesNeedARegeneration()
    {
        SaveRoster(Month);
        var vm = New();

        Assert.True(vm.HasRoster);
        Assert.Equal("재생성하기", vm.GenerateLabel);
        Assert.Equal("칸을 누르면 바로 저장됩니다. 바꾸면 재생성해야 합니다", vm.Hint);

        vm.ShowMonth(Year, Month + 1); // 다른 달에는 근무표가 없다.
        Assert.Equal("생성하기", vm.GenerateLabel);
        vm.StepMonthCommand.Execute(-1);
        Assert.Equal("재생성하기", vm.GenerateLabel);
    }

    [Fact]
    public void TheGenerateButtonAsksForTheGenerationDialog()
    {
        var vm = New();
        int requested = 0;
        vm.GenerateRequested += () => requested++;

        vm.GenerateCommand.Execute(null);

        Assert.Equal(1, requested);
    }

    [Fact]
    public void ACellSavesAtOnce_AndTogglesBack()
    {
        var vm = New();
        var cell = vm.WantedOffRows[0].Cells[9];

        cell.ToggleCommand.Execute(null);
        Assert.True(cell.IsWantedOff);
        Assert.Single(_db.GetWantedOffs(Year, Month), w => w.StaffMemberId == cell.StaffId && w.Day == 10);

        cell.ToggleCommand.Execute(null);
        Assert.False(cell.IsWantedOff);
        Assert.Empty(_db.GetWantedOffs(Year, Month));
    }

    [Fact]
    public void SavingAWantedOffOverASavedRoster_SaysTheRosterIsUnchangedAndToRegenerate()
    {
        SaveRoster(Month);
        var toast = new ToastViewModel();
        var vm = New(toast);

        vm.Grid.Toggle(2, 7);

        Assert.Equal("희망 휴무를 저장했습니다. 이미 저장된 5월 근무표는 바뀌지 않았습니다. 새로 입력한 희망 휴무를 반영하려면 ‘재생성하기’를 눌러 주세요.", toast.Text);
        Assert.True(toast.IsOpen);
    }

    [Fact]
    public void TheRegenerateToast_ShowsOnlyForTheFirstAddOfAMonthPerVisit()
    {
        SaveRoster(Month);
        var toast = new ToastViewModel();
        var vm = New(toast);

        vm.Grid.Toggle(2, 7);
        Assert.True(toast.IsOpen);
        toast.Dismiss();
        vm.Grid.Toggle(2, 8); // 같은 방문의 두 번째 신청에는 다시 보이지 않는다.
        Assert.False(toast.IsOpen);

        vm.ShowMonth(Year, Month); // 화면에 다시 들어오면 다시 한 번 알린다.
        vm.Grid.Toggle(2, 9);
        Assert.True(toast.IsOpen);
    }

    [Fact]
    public void SavingAWantedOffWithoutASavedRoster_ShowsNoToast()
    {
        var toast = new ToastViewModel();
        var vm = New(toast);

        vm.Grid.Toggle(2, 7);

        Assert.Single(_db.GetWantedOffs(Year, Month));
        Assert.False(toast.IsOpen);
    }

    [Fact]
    public void WhenSavingFails_TheReasonShows_AndTheCellKeepsTheStoredValue()
    {
        var toast = new ToastViewModel();
        var vm = New(toast);
        var cell = vm.WantedOffRows[2].Cells[6];
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER RefuseWanted BEFORE INSERT ON WantedOffEntity BEGIN SELECT RAISE(ABORT, '희망 휴무 저장 거부 시험'); END");
        }

        cell.ToggleCommand.Execute(null);

        Assert.False(cell.IsWantedOff);
        Assert.Empty(_db.GetWantedOffs(Year, Month));
        Assert.True(toast.IsOpen);
        Assert.Equal($"'{vm.WantedOffRows[2].Staff.Name}'의 5월 7일 희망 휴무를 저장하지 못했습니다. 칸은 저장된 값 그대로입니다. (원인: 희망 휴무 저장 거부 시험)", toast.Text);
        Assert.Equal(string.Empty, vm.Grid.Code(2, 7));
        Assert.Equal(0, vm.Grid.Footer(7));
    }

    [Fact]
    public void WhenRemovingFails_TheCellStaysOn()
    {
        _db.SetWantedOff(1, Year, Month, 3);
        var toast = new ToastViewModel();
        var vm = New(toast);
        var cell = vm.WantedOffRows[0].Cells[2];
        Assert.True(cell.IsWantedOff);
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER RefuseUnwant BEFORE DELETE ON WantedOffEntity BEGIN SELECT RAISE(ABORT, '삭제 거부 시험'); END");
        }

        vm.Grid.Toggle(0, 3);

        Assert.True(cell.IsWantedOff);
        Assert.Equal(ShiftCodes.WantedOff, vm.Grid.Code(0, 3));
        Assert.Single(_db.GetWantedOffs(Year, Month));
        Assert.True(toast.IsOpen);
    }

    [Fact]
    public void ACellKeptFromAnotherMonth_SavesNothingIntoEitherMonth()
    {
        var vm = New();
        vm.ShowMonth(Year, Month - 1); // 4월
        var kept = vm.WantedOffRows[0].Cells[9]; // 4월 10일. 화면이 다시 그려지기 전에 받아 둔 칸과 같다.
        Assert.False(kept.IsWantedOff);

        vm.StepMonthCommand.Execute(1); // 5월로 간다.
        kept.ToggleCommand.Execute(null);

        Assert.Empty(_db.GetWantedOffs(Year, Month)); // 지금 보이는 5월에 넣지 않는다.
        Assert.Empty(_db.GetWantedOffs(Year, Month - 1)); // 4월에도 넣지 않는다(칸이 보이지 않는 달이다).
        Assert.False(kept.IsWantedOff);
        Assert.False(vm.WantedOffRows[0].Cells[9].IsWantedOff);
    }

    [Fact]
    public void ACellKeptFromTheSameMonthOfAnotherYear_DoesNotRemoveTheShownRequest()
    {
        uint staffId = _db.GetAllStaff().First().Id;
        _db.SetWantedOff(staffId, Year, 12, 10);
        _db.SetWantedOff(staffId, Year + 1, 12, 10);
        var vm = New();
        vm.ShowMonth(Year, 12);
        var kept = vm.WantedOffRows.Single(r => r.Staff.Id == staffId).Cells[9]; // 2026년 12월 10일, 신청함
        Assert.True(kept.IsWantedOff);

        vm.ShowMonth(Year + 1, 12); // 달은 같고 해만 다르다.
        kept.ToggleCommand.Execute(null);

        Assert.Single(_db.GetWantedOffs(Year + 1, 12)); // 지금 보이는 해의 신청을 지우지 않는다.
        Assert.Single(_db.GetWantedOffs(Year, 12));
        Assert.True(kept.IsWantedOff);
    }

    [Fact]
    public void TheMainViewModelShareItsToastWithThePage()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);

        Assert.Same(main.Toast, main.WantedOffVm.Toast);
        Assert.Same(main.Toast, main.StaffManagementVm.Toast);
    }

    [UiFact]
    public async Task Generate_OpensTheRosterPagesDialogOverThePage_AndCancelingStaysOnThePage()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.ShowWantedOffCommand.Execute(null);
        main.WantedOffVm.StepMonthCommand.Execute(1);

        main.WantedOffVm.GenerateCommand.Execute(null);

        var setup = await TestRosters.SetupDialogAsync(main.RosterVm);
        Assert.Equal(AppPage.WantedOff, main.Page);
        Assert.Equal((Year, Month + 1), (main.RosterVm.SelectedYear, main.RosterVm.SelectedMonth)); // 희망 휴무 화면의 달로 만든다.
        setup.Cancel();
        await TestRosters.WaitUntil(() => !main.Dialog.IsOpen, main.Dialog);

        Assert.Equal(AppPage.WantedOff, main.Page);
        Assert.False(main.WantedOffVm.HasRoster);
        Assert.False(_db.HasSavedSchedule(Year, Month + 1));
    }

    [UiFact]
    public async Task Generate_ThatSavesARoster_GoesToTheRosterPageWithThatRoster()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        main.ShowWantedOffCommand.Execute(null);
        main.WantedOffVm.ShowMonth(Year, Month);
        main.WantedOffVm.WantedOffRows[0].Cells[4].ToggleCommand.Execute(null);

        main.WantedOffVm.GenerateCommand.Execute(null);
        var setup = await TestRosters.SetupDialogAsync(main.RosterVm);
        setup.FairnessIndex = 0; // 빠르게
        setup.Start();
        await TestRosters.WaitUntil(() => main.Page == AppPage.Roster, main.RosterVm.Dialog);

        Assert.True(_db.HasSavedSchedule(Year, Month));
        Assert.True(main.RosterVm.HasRoster);
        Assert.Equal((Year, Month), (main.RosterVm.SelectedYear, main.RosterVm.SelectedMonth));
    }

    [UiFact]
    public async Task Generate_UsesTheGeneratorGivenToTheMainViewModel()
    {
        var gen = new ControlledGenerator();
        var main = new MainViewModel(() => { }, _db, generate: gen.Generate);
        main.ShowWantedOffCommand.Execute(null);
        main.WantedOffVm.ShowMonth(Year, Month);

        main.WantedOffVm.GenerateCommand.Execute(null);
        (await TestRosters.SetupDialogAsync(main.RosterVm)).Start();
        await TestRosters.WaitUntil(() => main.Page == AppPage.Roster, main.RosterVm.Dialog);

        Assert.Equal(1, gen.Calls);
        Assert.True(_db.HasSavedSchedule(Year, Month));
    }
}
