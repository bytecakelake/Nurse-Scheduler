using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.ViewModels;
using SQLite.Framework.Enums;
using SQLite.Framework.Exceptions;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 저장소 읽기가 계속 실패할 때(다른 프로그램이 파일을 잠근 것과 같다) 달 이동, 다시 불러오기, 재생성이 예외를 던지지 않고,
/// 저장된 근무표가 있을 수 있는 달을 근무표가 없는 달로 보이지 않는지 본다.
/// </summary>
public class ReadFailureTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_read_failure_{Guid.NewGuid():N}.db");
    private readonly UnreadableDatabase _db;

    public ReadFailureTests()
    {
        _db = new UnreadableDatabase(_path);
        TestRosters.AddStaffTo(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>정한 달의 근무표나 희망 휴무를 읽으려 하면 잠긴 데이터베이스처럼 실패하는 저장소.</summary>
    private sealed class UnreadableDatabase(string path) : DatabaseService(path)
    {
        /// <summary>근무표를 읽지 못하는 달.</summary>
        public HashSet<int> UnreadableRosters { get; } = [];

        /// <summary>희망 휴무를 읽지 못하는 달.</summary>
        public HashSet<int> UnreadableWantedOffs { get; } = [];

        public bool StaffUnreadable { get; set; }

        /// <summary>켜면 근무표 표의 모든 읽기(근무표, 있는지, 판)가 실패한다.</summary>
        public bool RosterTableUnreadable { get; set; }

        public override bool HasSavedSchedule(int year, int month) => RosterTableUnreadable ? throw Locked() : base.HasSavedSchedule(year, month);

        public override RosterRevision GetRosterRevision(int year, int month) => RosterTableUnreadable ? throw Locked() : base.GetRosterRevision(year, month);

        /// <summary>있으면 저장이 이 예외로 실패한다.</summary>
        public Exception? SaveFailure { get; set; }

        /// <summary>저장이 끝난 직후에 한 번 하는 일. 저장한 뒤의 읽기 실패를 흉내 낸다.</summary>
        public Action? AfterSave { get; set; }

        public override AppError? TryReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
            SavedRosterInfoEntity info, RosterRevision expected, Func<AppError?>? validate = null)
        {
            if (SaveFailure is not null)
            {
                throw SaveFailure;
            }

            var error = base.TryReplaceSavedSchedule(year, month, assignments, info, expected, validate);
            var after = AfterSave;
            AfterSave = null;
            after?.Invoke();
            return error;
        }

        public override List<ConfirmedScheduleEntity> GetSavedSchedule(int year, int month) =>
            RosterTableUnreadable || UnreadableRosters.Contains(month) ? throw Locked() : base.GetSavedSchedule(year, month);

        public override List<WantedOffEntity> GetWantedOffs(int year, int month) =>
            UnreadableWantedOffs.Contains(month) ? throw Locked() : base.GetWantedOffs(year, month);

        public override List<StaffMemberEntity> GetAllStaff() => StaffUnreadable ? throw Locked() : base.GetAllStaff();

        private static SQLiteException Locked() => new(SQLiteResult.Busy, "database is locked", "SELECT");
    }

    // 손으로 만든 근무표. 규칙을 지키는지는 이 시험과 상관없다.
    private void SaveRoster(int month) => _db.ReplaceSavedSchedule(Year, month, new() { [_db.GetAllStaff()[0].Id] = new() { [1] = ShiftCodes.Day } });

    private RosterViewModel NewVm(ControlledGenerator? gen = null)
    {
        var vm = new RosterViewModel(_db, (gen ?? new ControlledGenerator()).Generate) { SelectedYear = Year, SelectedMonth = Month };
        vm.LoadStaffAndSetupMonth();
        return vm;
    }

    // 읽지 못한 달: 비어 있지만 '근무표가 아직 없다'가 아니고, 희망 휴무 건수와 생성하기·불러오기 버튼도 없다.
    private static void AssertUnread(RosterViewModel vm, int month)
    {
        Assert.Equal((Year, month), (vm.SelectedYear, vm.SelectedMonth));
        Assert.Equal((Year, month), (vm.ShownYear, vm.ShownMonth));
        Assert.Empty(vm.RosterRows);
        Assert.True(vm.IsUnread);
        Assert.False(vm.ShowsEmptyMonth);
        Assert.False(vm.ShowsSavedNotShown);
        Assert.True(vm.ShowsUnread);
        Assert.True(vm.ShowsRosterActions);
        Assert.Equal("읽지 못함", vm.StateText);
        Assert.Equal($"{month}월 근무표를 읽지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.", vm.UnreadText);
    }

    [UiFact]
    public void StepMonth_IntoAMonthWhoseRosterCannotBeRead_DoesNotThrowOrShowAnEmptyMonth()
    {
        SaveRoster(Month);
        SaveRoster(Month + 1);
        var vm = NewVm();
        Assert.NotEmpty(vm.RosterRows);
        _db.UnreadableRosters.Add(Month + 1);

        vm.StepMonthCommand.Execute(1);

        AssertUnread(vm, Month + 1);
        Assert.True(vm.HasError);
        Assert.StartsWith($"{Year}년 {Month + 1}월 근무표를 읽지 못했습니다. 아무것도 바꾸지 않았습니다.", vm.StatusMessage);
        Assert.Contains("database is locked", vm.StatusMessage);
        TestRosters.CloseNotice(vm);

        // 읽을 수 있게 되면 다른 달로 갔다가 돌아와 평소대로 보인다.
        _db.UnreadableRosters.Clear();
        vm.StepMonthCommand.Execute(-1);
        vm.StepMonthCommand.Execute(1);
        Assert.False(vm.IsUnread);
        Assert.False(vm.ShowsUnread);
        Assert.NotEmpty(vm.RosterRows);
    }

    [UiFact]
    public async Task StepMonth_IntoAnUnreadMonthThatFailedBefore_HidesTheOldReasonButKeepsItForLater()
    {
        var gen = new ControlledGenerator { Result = new ScheduleResult { IsFeasible = false, ErrorMessage = "만들 수 없음", DiagnosticBottlenecks = ["[2팀 인력 부족]"] } };
        var vm = NewVm(gen);
        await TestRosters.GenerateAsync(vm);
        Assert.True(vm.HasFailureShown);
        vm.IsStatePanelOpen = true;
        vm.StepMonthCommand.Execute(1);
        _db.UnreadableRosters.Add(Month);

        vm.StepMonthCommand.Execute(-1);
        TestRosters.CloseNotice(vm);

        AssertUnread(vm, Month);
        Assert.False(vm.HasFailureShown); // 그사이 저장되었을 수 있으니 만들지 못했다는 이유를 보이지 않는다.
        Assert.True(vm.IsStateNone);
        Assert.False(vm.CanOpenPanel);
        Assert.False(vm.IsStatePanelOpen);

        _db.UnreadableRosters.Clear(); // 다시 읽으면 이유가 그대로 보인다.
        await TestRosters.SettleAsync();
        vm.StepMonthCommand.Execute(1);
        vm.StepMonthCommand.Execute(-1);
        Assert.True(vm.HasFailureShown);
        Assert.Equal("⚠ 만들지 못함", vm.StateText);
    }

    [UiFact]
    public void StepMonth_IntoAMonthWhoseWantedOffsCannotBeRead_DoesNotThrowOrShowAnEmptyMonth()
    {
        SaveRoster(Month + 1);
        var vm = NewVm();
        _db.UnreadableWantedOffs.Add(Month + 1);

        vm.StepMonthCommand.Execute(1);

        AssertUnread(vm, Month + 1);
        Assert.Empty(vm.ValidationWarnings);
    }

    [UiFact]
    public void StepMonth_IntoAnEmptyMonthWhoseWantedOffsCannotBeRead_DoesNotShowAWrongWantedOffCount()
    {
        var vm = NewVm();
        _db.UnreadableWantedOffs.Add(Month + 1);

        vm.StepMonthCommand.Execute(1);

        AssertUnread(vm, Month + 1); // 희망 휴무 건수를 0건으로 보이지 않는다.
    }

    [UiFact]
    public void Reload_WhenTheStaffCannotBeRead_DoesNotThrowAndLeavesTheUnreadState()
    {
        SaveRoster(Month);
        var vm = NewVm();
        _db.StaffUnreadable = true;

        vm.LoadStaffAndSetupMonth(); // 다른 화면에서 돌아올 때 다시 불러오는 것과 같다.

        AssertUnread(vm, Month);
        Assert.True(vm.HasError);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못했습니다.", vm.StatusMessage);
    }

    [UiFact]
    public async Task Regenerate_WhenTheSavedRosterCannotBeRead_ReportsItWithoutOpeningTheDialog()
    {
        SaveRoster(Month);
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        _db.UnreadableRosters.Add(Month);

        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다. 아무것도 바꾸지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);

        Assert.Equal(0, gen.Calls);
        AssertUnread(vm, Month); // 저장된 근무표가 있을 수 있으니 근무표가 없는 달로 보이지 않는다.
        Assert.False(vm.IsBusy);
        Assert.NotEqual(0, _db.GetRosterRevision(Year, Month).Count); // 저장된 근무표는 그대로다.
    }

    // 생성하기를 누르고, 대화상자가 뜨거나 흐름이 끝나거나 알림이 뜰 때까지 기다린다.
    private static async Task<Task> StartGenerateAsync(RosterViewModel vm)
    {
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel or GenerateDialogViewModel, vm.Dialog);
        return flow;
    }

    [UiFact]
    public async Task Regenerate_WhenTheStaffCannotBeRead_DoesNotOpenTheDialogWithTheStaffOnScreen()
    {
        SaveRoster(Month);
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        Assert.NotEmpty(vm.RosterRows);
        _db.StaffUnreadable = true;

        var flow = await StartGenerateAsync(vm);

        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current); // 화면에 불러 둔 직원으로 대화상자를 열지 않는다.
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);
        Assert.Equal(0, gen.Calls);
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task Regenerate_AfterTheStaffBecameReadableAgain_OpensTheDialogWithTheSavedStaffAndAsReplacing()
    {
        SaveRoster(Month);
        _db.StaffUnreadable = true;
        var vm = NewVm(); // 처음부터 직원을 읽지 못해 화면의 직원 목록이 비었다.
        for (int i = 0; i < 3 && vm.Dialog.Current is NoticeDialogViewModel; i++)
        {
            TestRosters.CloseNotice(vm); // 만들 때 한 번, 미룬 다시 불러오기에서 한 번 알린다.
            await TestRosters.SettleAsync();
        }

        Assert.False(vm.Dialog.IsOpen);
        AssertUnread(vm, Month);
        Assert.Empty(vm.StaffList);
        _db.StaffUnreadable = false;

        var flow = await StartGenerateAsync(vm);

        var setup = Assert.IsType<GenerateDialogViewModel>(vm.Dialog.Current);
        Assert.DoesNotContain(setup.Checks, c => c.Title == "직원이 모자랍니다"); // 저장된 직원으로 연다.
        Assert.True(setup.Replaces); // 저장된 근무표를 바꾼다는 것은 저장소가 정한다.
        Assert.False(vm.IsUnread);
        Assert.NotEmpty(vm.RosterRows);
        setup.Cancel();
        await TestRosters.Within(flow, vm);
    }

    [UiFact]
    public async Task Result_WhenTheInputsCannotBeReadAfterSolving_IsNotSavedAndTheRunningDialogCloses()
    {
        SaveRoster(Month);
        var before = _db.GetRosterRevision(Year, Month);
        var gen = new ControlledGenerator();
        var vm = new RosterViewModel(_db, (request, progress, token) =>
        {
            var result = gen.Generate(request, progress, token);
            _db.UnreadableWantedOffs.Add(Month); // 계산이 끝난 뒤로 희망 휴무를 읽지 못한다.
            return result;
        }) { SelectedYear = Year, SelectedMonth = Month };
        vm.LoadStaffAndSetupMonth();

        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);

        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current); // 계산하는 중 대화상자는 닫혔다.
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 확인할 내용을 읽지 못해 만든 근무표를 저장하지 않았습니다. 아무것도 바꾸지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);
        Assert.False(vm.IsBusy);
        Assert.Equal(before, _db.GetRosterRevision(Year, Month)); // 저장된 근무표는 그대로다.
        AssertUnread(vm, Month); // 만든 결과를 저장본처럼 보이지 않는다. 저장본도 읽지 못한다.
    }

    [UiFact]
    public async Task RetriedSave_WhenTheScreenCannotBeRefilledAfterTheCommit_IsSavedButNotShown()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        int saved = 0;
        vm.Saved += () => saved++;
        _db.SaveFailure = new SQLiteException(SQLiteResult.Full, "database or disk is full", "INSERT");

        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is SaveFailedDialogViewModel, vm.Dialog);
        var failed = (SaveFailedDialogViewModel)vm.Dialog.Current!;
        _db.SaveFailure = null;
        _db.AfterSave = () => _db.UnreadableWantedOffs.Add(Month); // 다시 저장은 되지만 그 뒤로 화면을 채우지 못한다.
        failed.Buttons.Single(b => b.Text == "다시 저장").Invoke();
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);

        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Month}월 근무표를 만들어 저장했습니다", notice.Message);
        Assert.Contains("다만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);
        Assert.NotEqual(0, _db.GetRosterRevision(Year, Month).Count);
        Assert.Equal(1, saved);
        Assert.True(vm.ShowsSavedNotShown);
        Assert.False(vm.ShowsUnread);
        Assert.Equal("저장됨 · 표시 못 함", vm.StateText);
        Assert.False(vm.IsBusy);
    }

    private string WriteRosterFile()
    {
        string path = Path.ChangeExtension(_path, ".xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), TestRosters.Solved(Month).Assignments);
        return path;
    }

    [UiFact]
    public async Task Import_WhenTheWantedOffsCannotBeReadBeforeReading_ReportsItAndSavesNothing()
    {
        SaveRoster(Month);
        var before = _db.GetRosterRevision(Year, Month);
        var vm = NewVm();
        string file = WriteRosterFile();
        _db.UnreadableWantedOffs.Add(Month);

        await TestRosters.Within(vm.ImportFromExcelCommand.ExecuteAsync(file), vm);

        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 확인할 내용을 읽지 못해 파일을 불러오지 않았습니다. 아무것도 바꾸지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.SettleAsync();
        Assert.Equal(before, _db.GetRosterRevision(Year, Month));
        Assert.NotEmpty(vm.RosterRows); // 화면의 근무표는 그대로다.
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task Import_WhenTheInputsCannotBeReadAfterTheAnswer_ReportsItAndKeepsTheSavedRoster()
    {
        SaveRoster(Month);
        var before = _db.GetRosterRevision(Year, Month);
        var vm = NewVm();
        string file = WriteRosterFile();

        var import = vm.ImportFromExcelCommand.ExecuteAsync(file);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        _db.UnreadableWantedOffs.Add(Month);
        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await TestRosters.WaitUntil(() => import.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);

        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 확인할 내용을 읽지 못해 파일을 불러오지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(import, vm);
        Assert.Equal(before, _db.GetRosterRevision(Year, Month));
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task WantedOffPageDoesNotRepeatTheFailedRosterReadOutsideTheGuard()
    {
        SaveRoster(Month);
        var gen = new ControlledGenerator();
        var main = new MainViewModel(() => { }, _db, generate: gen.Generate);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.ShowWantedOffCommand.Execute(null);
        Assert.True(main.WantedOffVm.HasRoster);
        _db.RosterTableUnreadable = true; // 근무표 표를 계속 읽지 못한다.

        // 근무표 화면이 읽기 실패를 알리면 확인을 누른다. 그 뒤에 희망 휴무 화면이 근무표 표를 다시 읽다 던지면 작업이 실패로 끝난다.
        var generation = main.GenerateFromWantedOffAsync();
        var notices = new List<string>();
        while (!generation.IsCompleted || main.Dialog.Current is NoticeDialogViewModel)
        {
            await TestRosters.WaitUntil(() => generation.IsCompleted || main.Dialog.Current is NoticeDialogViewModel, main.Dialog);
            if (main.Dialog.Current is NoticeDialogViewModel notice)
            {
                notices.Add(notice.Message);
                notice.Cancel();
                await TestRosters.SettleAsync();
            }
        }

        await generation;
        Assert.NotEmpty(notices);
        Assert.All(notices, m => Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못", m));

        Assert.Equal(0, gen.Calls);
        Assert.Equal(AppPage.WantedOff, main.Page);
        Assert.True(main.WantedOffVm.HasRoster); // 읽지 못한 달을 근무표가 없는 달로 보이지 않는다.
        Assert.Equal("재생성하기", main.WantedOffVm.GenerateLabel);
        Assert.False(main.Toast.IsOpen); // 같은 실패를 두 번 알리지 않는다.
    }

    [UiFact]
    public void WantedOffPage_WhenTheMonthCannotBeRead_ClearsTheCellsAndKeepsTheRosterState()
    {
        SaveRoster(Month);
        var toast = new ToastViewModel();
        var vm = NewWantedOffPage(toast);
        Assert.NotEmpty(vm.WantedOffRows);
        Assert.True(vm.HasRoster);
        _db.UnreadableWantedOffs.Add(Month);
        _db.RosterTableUnreadable = true;

        vm.LoadMonth(); // 근무표 화면에서 희망 휴무 화면으로 들어오는 것과 같다.

        Assert.True(vm.IsUnread);
        Assert.Empty(vm.WantedOffRows); // 읽지 못한 칸을 저장된 값처럼 누르게 두지 않는다.
        Assert.True(vm.HasRoster); // 마지막으로 읽은 값을 둔다.
        Assert.Equal($"{Month}월 희망 휴무를 읽지 못했습니다. 다른 달로 갔다가 다시 열어 주세요", vm.Hint);
        Assert.True(toast.IsOpen);
        Assert.StartsWith($"{Year}년 {Month}월 희망 휴무를 읽지 못했습니다. 아무것도 바꾸지 않았습니다.", toast.Text);

        _db.UnreadableWantedOffs.Clear();
        _db.RosterTableUnreadable = false;
        vm.StepMonthCommand.Execute(1);
        vm.StepMonthCommand.Execute(-1);
        Assert.False(vm.IsUnread);
        Assert.NotEmpty(vm.WantedOffRows);
        Assert.Equal("칸을 누르면 바로 저장됩니다. 바꾸면 재생성해야 합니다", vm.Hint);
    }

    private WantedOffViewModel NewWantedOffPage(ToastViewModel? toast = null)
    {
        var vm = new WantedOffViewModel(_db, new ShiftColorsViewModel(_db), new SettingsViewModel(_db), toast);
        vm.ShowMonth(Year, Month);
        return vm;
    }

    [UiFact]
    public void WantedOffPage_SteppingBetweenUnreadMonths_TheBoundHintFollowsTheMonth()
    {
        var vm = NewWantedOffPage();
        _db.UnreadableWantedOffs.Add(Month);
        _db.UnreadableWantedOffs.Add(Month + 1);
        vm.LoadMonth();
        Assert.True(vm.IsUnread);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.StepMonthCommand.Execute(1); // 읽지 못한 5월에서 읽지 못한 6월로 간다. 읽지 못함 상태는 그대로다.

        Assert.True(vm.IsUnread);
        Assert.Contains(nameof(WantedOffViewModel.Hint), raised); // 화면의 안내가 다시 그려진다.
        Assert.Equal($"{Month + 1}월 희망 휴무를 읽지 못했습니다. 다른 달로 갔다가 다시 열어 주세요", vm.Hint);
    }

    [UiFact]
    public void WantedOffPage_ACellKeptFromBeforeTheFailedReload_DoesNotSaveWhileUnread()
    {
        var toast = new ToastViewModel();
        var vm = NewWantedOffPage(toast);
        var kept = vm.WantedOffRows[0].Cells[4]; // 읽기에 실패하기 전에 받아 둔 칸(예: 화면이 아직 들고 있는 명령).
        Assert.False(kept.IsWantedOff);
        _db.UnreadableWantedOffs.Add(Month);
        vm.LoadMonth();
        Assert.True(vm.IsUnread);
        _db.UnreadableWantedOffs.Clear();

        kept.ToggleCommand.Execute(null);

        Assert.False(kept.IsWantedOff);
        Assert.Empty(_db.GetWantedOffs(Year, Month)); // 읽지 못한 달에는 신청을 넣지 않는다.
    }

    [UiFact]
    public async Task Regenerate_WhenTheWantedOffsCannotBeRead_ReportsItWithoutOpeningTheDialog()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen); // 근무표가 없는 달이다.
        _db.UnreadableWantedOffs.Add(Month);

        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);

        Assert.Equal(0, gen.Calls);
        Assert.False(vm.IsBusy);
    }

    [UiFact]
    public async Task Start_WhenTheWantedOffsCannotBeReadAnyMore_ReportsItWithoutSolving()
    {
        var gen = new ControlledGenerator();
        var vm = NewVm(gen);
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        _db.UnreadableWantedOffs.Add(Month); // 대화상자를 연 뒤로 희망 휴무를 읽지 못한다.

        setup.NightGroups[0].Members[0].IsSelected = !setup.NightGroups[0].Members[0].IsSelected; // 고를 때마다 하는 사전 점검은 저장소를 읽지 않는다.
        setup.NightGroups[0].Members[0].IsSelected = !setup.NightGroups[0].Members[0].IsSelected;
        setup.Start();
        await TestRosters.WaitUntil(() => flow.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        Assert.StartsWith($"{Year}년 {Month}월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다.", notice.Message);
        notice.Cancel();
        await TestRosters.Within(flow, vm);

        Assert.Equal(0, gen.Calls);
        Assert.False(vm.IsGenerating);
        Assert.False(vm.IsBusy);
    }
}
