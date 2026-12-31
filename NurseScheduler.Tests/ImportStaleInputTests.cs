using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 불러오기 대화상자가 떠 있는 동안 입력(직원, 팀, 희망 휴무)이 바뀌면 저장하지 않는지 본다.
/// W를 휴무로 정리할 때 희망 휴무를 읽으므로, 바뀐 희망 휴무로는 읽은 근무표가 맞지 않다.
/// </summary>
public class ImportStaleInputTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public ImportStaleInputTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"test_import_stale_{Guid.NewGuid():N}.db");
        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try
        {
            File.Delete(_dbPath);
        }
        catch (IOException)
        {
        }
    }

    private RosterViewModel NewVm(DatabaseService db) => new(db) { SelectedYear = 2026, SelectedMonth = 5 };

    // 20일에 희망 휴무가 있는 직원 1명만 쓴 파일. 다른 직원은 모두 OFF다.
    private string WriteRosterFile(int days, uint id, string name, string code)
    {
        string path = Path.Combine(Path.GetTempPath(), $"test_import_stale_{Guid.NewGuid():N}.xlsx");
        List<string?> header = ["ID", "이름", .. Enumerable.Range(1, days).Select(d => $"{d}일")];
        List<string?> row = [id.ToString(), name, .. Enumerable.Range(1, days).Select(d => d == 20 ? code : ShiftCodes.Off)];
        XlsxTestFile.WriteSimpleSheet(path, new IReadOnlyList<string?>[] { header, row });
        return path;
    }

    // 대화상자가 떴을 때 <paramref name="whileAsking"/>을 하고 나서 저장으로 대답한다. FinishImportAsync는 바로 대답하므로 본 파일에서만 쓴다.
    private static async Task ImportSavingAfterActionAsync(RosterViewModel vm, string path, Action whileAsking)
    {
        Task running = vm.ImportFromExcelCommand.ExecuteAsync(path);
        await TestRosters.WaitUntil(() => running.IsCompleted || vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        if (vm.Dialog.Current is ImportDialogViewModel dialog)
        {
            whileAsking();
            dialog.Save();
        }

        while (!running.IsCompleted)
        {
            if (vm.Dialog.Current is NoticeDialogViewModel notice)
            {
                notice.Cancel();
            }

            await Task.Delay(2);
        }

        await running;
        TestRosters.CloseNotice(vm);
    }

    // 같은 파일을 다른 연결로 여는 것: 앱이 묻는 동안 다른 인스턴스가 데이터를 바꾼 것과 같다.
    private DatabaseService OpenAgain() => new(_dbPath);

    [UiFact]
    public async Task Import_WantedOffRemovedWhileAsking_DoesNotSaveTheStaleRoster()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        var vm = NewVm(_db);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.WantedOff);
        var before = _db.GetRosterRevision(2026, 5);

        // 묻는 동안 다른 인스턴스가 그 희망 휴무를 지운 것과 같다.
        await ImportSavingAfterActionAsync(vm, path, () =>
        {
            using var other = OpenAgain();
            other.RemoveWantedOff(first.Id, 2026, 5, 20);
        });

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.Equal(before, _db.GetRosterRevision(2026, 5));
        Assert.False(_db.HasSavedSchedule(2026, 5)); // 짝이 없어진 W를 그대로 저장하지 않았다.
    }

    [UiFact]
    public async Task Import_WantedOffAddedWhileAsking_DoesNotSaveTheStaleRoster()
    {
        var first = _db.GetAllStaff().First();
        var vm = NewVm(_db);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.WantedOff);
        var before = _db.GetRosterRevision(2026, 5);

        // 묻는 동안 다른 인스턴스가 희망 휴무를 새로 넣은 것과 같다. 읽을 때는 신청이 없어 W를 휴무로 정리했다.
        await ImportSavingAfterActionAsync(vm, path, () =>
        {
            using var other = OpenAgain();
            other.SetWantedOff(first.Id, 2026, 5, 20);
        });

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.Equal(before, _db.GetRosterRevision(2026, 5));
        Assert.False(_db.HasSavedSchedule(2026, 5)); // 희망 휴무로 정리해 두지 않은 근무표를 저장하지 않았다.
    }

    /// <summary>저장의 잠금을 잡기 전에 희망 휴무를 바꾼 뒤 저장을 계속하는 데이터베이스. 대답과 저장 사이의 바뀜을 흉내 낸다.</summary>
    private sealed class ChangingBeforeSaveDatabase : DatabaseService
    {
        private readonly Action _change;

        public ChangingBeforeSaveDatabase(string path, Action change) : base(path) => _change = change;

        public override AppError? TryReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
            SavedRosterInfoEntity info, RosterRevision expected, Func<AppError?>? validate = null)
        {
            _change();
            return base.TryReplaceSavedSchedule(year, month, assignments, info, expected, validate);
        }
    }

    /// <summary>저장이 끝난 직후 <c>afterCommit</c>을 실행하고, <see cref="FailReads"/>가 켜지면 희망 휴무 읽기를 실패시키는 데이터베이스.</summary>
    private sealed class AfterCommitDatabase : DatabaseService
    {
        private readonly Action _afterCommit;

        public AfterCommitDatabase(string path, Action afterCommit) : base(path) => _afterCommit = afterCommit;

        public bool FailReads { get; set; }

        /// <summary>커밋 뒤 처음 이만큼의 읽기만 실패시킨다(잠깐의 실패). 0이면 <see cref="FailReads"/>를 따른다.</summary>
        public int FailNextReads { get; set; }

        public override AppError? TryReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
            SavedRosterInfoEntity info, RosterRevision expected, Func<AppError?>? validate = null)
        {
            var error = base.TryReplaceSavedSchedule(year, month, assignments, info, expected, validate);
            if (error is null)
            {
                _afterCommit();
            }

            return error;
        }

        public override List<WantedOffEntity> GetWantedOffs(int year, int month) =>
            FailReads || FailNextReads-- > 0 ? throw new InvalidOperationException("저장 직후 읽기 실패 시험") : base.GetWantedOffs(year, month);
    }

    [UiFact]
    public async Task Import_WantedOffAddedWhileReadingTheFile_NamesTheWantedOffs()
    {
        var first = _db.GetAllStaff().First();
        var excel = new HeldExcelService();
        var vm = new RosterViewModel(_db, new ControlledGenerator().Generate, excel) { SelectedYear = 2026, SelectedMonth = 5 };
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day);
        var import = vm.ImportFromExcelCommand.ExecuteAsync(path);

        using (var other = OpenAgain())
        {
            other.SetWantedOff(first.Id, 2026, 5, 20); // 파일을 읽는 동안 새로 신청했다.
        }

        excel.Let();
        await import;
        TestRosters.CloseNotice(vm);

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.False(_db.HasSavedSchedule(2026, 5));
    }

    [UiFact]
    public async Task Import_ClashAndRefreshFailureTogether_SavedButNotShownMessageStillCarriesTheWarning()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        AfterCommitDatabase? guarded = null;
        guarded = new AfterCommitDatabase(_dbPath, () => guarded!.FailReads = true);
        using var _ = guarded;
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day); // 신청한 날에 근무가 있다.

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.True(vm.HasError);
        Assert.StartsWith("5월 근무표는 저장했지만 화면에 보이지 못했습니다.", vm.StatusMessage);
        Assert.Contains("확인할 내용", vm.StatusMessage);
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {first.Name} 20일 D", vm.StatusMessage);
        Assert.Equal(ShiftCodes.Day, _db.GetSavedSchedule(2026, 5).Single(c => c.StaffMemberId == first.Id && c.Day == 20).ShiftCode);
    }

    [UiFact]
    public async Task Import_RefreshFailingExactlyTwice_LeavesTheGridClearAndLaterNavigationWorks()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        AfterCommitDatabase? guarded = null;
        // 화면을 채우는 두 시도만 실패한다. 그 뒤의 읽기는 모두 된다.
        guarded = new AfterCommitDatabase(_dbPath, () => guarded!.FailNextReads = 2);
        using var _ = guarded;
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day);

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.True(vm.HasError);
        Assert.StartsWith("5월 근무표는 저장했지만 화면에 보이지 못했습니다.", vm.StatusMessage);
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {first.Name} 20일 D", vm.StatusMessage);
        Assert.Empty(vm.RosterRows); // 안내와 같게 근무표를 보이지 않는다. 세 번째 읽기로 채우지 않았다.

        // 저장했지만 보이지 못한 달: '근무표 없음'이나 '아직 없습니다'가 아니고, 희망 휴무 건수와 만들기 버튼도 없다.
        Assert.True(vm.IsSavedNotShown);
        Assert.Equal("저장됨 · 표시 못 함", vm.StateText);
        Assert.True(vm.ShowsSavedNotShown);
        Assert.False(vm.ShowsEmptyMonth);
        Assert.Equal("5월 근무표는 저장했지만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.", vm.SavedNotShownText);
        Assert.True(vm.ShowsRosterActions);
        Assert.Equal("재생성하기", vm.GenerateLabel); // 저장된 근무표가 있으니 재생성이다. 덮어쓰기 전의 확인은 저장소의 근무표를 기준으로 한다.

        vm.StepMonthCommand.Execute(1); // 달을 옮겼다 돌아오면 평소대로 저장된 근무표가 보인다.
        Assert.False(vm.IsSavedNotShown);
        Assert.True(vm.ShowsEmptyMonth); // 다른 달은 근무표가 없는 달이다.
        vm.StepMonthCommand.Execute(-1);
        Assert.False(vm.IsSavedNotShown);
        Assert.False(vm.ShowsSavedNotShown);
        Assert.NotEmpty(vm.RosterRows);
        Assert.Equal(ShiftCodes.Day, vm.RosterRows.First(r => r.Staff.Id == first.Id).Cells[19].ShiftCode);
    }

    [UiFact]
    public async Task SavedNotShown_RosterDeletedMeanwhile_RegenerateStartEndsTheStateEvenWhenCancelled()
    {
        var first = _db.GetAllStaff().First();
        AfterCommitDatabase? guarded = null;
        guarded = new AfterCommitDatabase(_dbPath, () => guarded!.FailNextReads = 2);
        using var _ = guarded;
        var vm = NewVm(guarded);
        await ImportSavingAfterActionAsync(vm, WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day), () => { });
        Assert.True(vm.IsSavedNotShown);
        _db.ReplaceSavedSchedule(2026, 5, new()); // 다른 쪽에서 저장된 근무표를 지웠다.
        Assert.Equal(0, _db.GetRosterRevision(2026, 5).Count);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.False(setup.Replaces); // 저장소에는 근무표가 없다.
        setup.Cancel();
        await generation;

        Assert.False(vm.IsSavedNotShown); // 저장소가 알려 준 대로 평소의 '근무표 없음'이다.
        Assert.True(vm.ShowsEmptyMonth);
        Assert.Empty(vm.RosterRows);
    }

    [UiFact]
    public async Task Import_TransientRefreshFailureAfterTheCommit_IsRetriedAndReportsNormalSuccessWithTheWarning()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        AfterCommitDatabase? guarded = null;
        guarded = new AfterCommitDatabase(_dbPath, () => guarded!.FailNextReads = 1); // 한 번만 실패한다.
        using var _ = guarded;
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day);

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.False(vm.HasError);
        Assert.StartsWith("5월 근무표를 불러와 저장했습니다", vm.StatusMessage);
        Assert.DoesNotContain("보이지 못", vm.StatusMessage);
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {first.Name} 20일 D", vm.StatusMessage);
        Assert.NotEmpty(vm.RosterRows); // 화면에도 채워졌다.
    }

    [UiFact]
    public async Task Import_ScreenRefreshFailingAfterTheCommit_ReportsSavedButNotShown_NotASaveFailure()
    {
        var first = _db.GetAllStaff().First();
        AfterCommitDatabase? guarded = null;
        guarded = new AfterCommitDatabase(_dbPath, () => guarded!.FailReads = true); // 커밋 직후 저장소를 읽지 못하는 것과 같다.
        using var _ = guarded;
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day);

        await ImportSavingAfterActionAsync(vm, path, () => { }); // 던지면 시험이 실패한다.

        Assert.True(vm.HasError);
        Assert.StartsWith("5월 근무표는 저장했지만 화면에 보이지 못했습니다.", vm.StatusMessage);
        Assert.DoesNotContain("저장하지 못", vm.StatusMessage);
        Assert.Equal(ShiftCodes.Day, _db.GetSavedSchedule(2026, 5).Single(c => c.StaffMemberId == first.Id && c.Day == 20).ShiftCode);
    }

    [UiFact]
    public async Task Import_WantedOffRemovedRightAfterTheCommit_StillWarnsAboutTheClashThatWasCommitted()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        using var guarded = new AfterCommitDatabase(_dbPath, () =>
        {
            using var other = new DatabaseService(_dbPath);
            other.RemoveWantedOff(first.Id, 2026, 5, 20);
        });
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day); // 신청한 날에 근무가 있다.

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.False(vm.HasError);
        Assert.Equal(ShiftCodes.Day, _db.GetSavedSchedule(2026, 5).Single(c => c.StaffMemberId == first.Id && c.Day == 20).ShiftCode);
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {first.Name} 20일 D", vm.StatusMessage); // 저장한 근무표에 있던 어긋남이다.
    }

    // 생성하기 대화상자의 전월 불러오기(화면에 보이지 않는 4월)로 W가 있는 파일을 읽고, 미리보기가 떠 있는 동안 다른 인스턴스가
    // 4월 20일의 희망 휴무를 <paramref name="add"/>에 따라 넣거나 지운 뒤 저장을 누른다. 다시 열린 생성하기 대화상자는 취소한다.
    private async Task<RosterViewModel> ImportPreviousMonthChangingWantedOffAsync(uint staffId, string name, bool add)
    {
        var vm = NewVm(_db);
        vm.PickImportFile = () => Task.FromResult<string?>(WriteRosterFile(30, staffId, name, ShiftCodes.WantedOff));
        var flow = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.FixCommand.Execute(setup.Checks.Single(c => c.Fix == GenerateChoice.ImportPrevious));
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        using (var other = OpenAgain())
        {
            if (add)
            {
                other.SetWantedOff(staffId, 2026, 4, 20);
            }
            else
            {
                other.RemoveWantedOff(staffId, 2026, 4, 20);
            }
        }

        ((ImportDialogViewModel)vm.Dialog.Current!).Save();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is NoticeDialogViewModel or GenerateDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current); // 저장하지 않은 이유를 생성하기 대화상자보다 먼저 보인다.
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", notice.Message);
        notice.Cancel();
        (await TestRosters.SetupDialogAsync(vm)).Cancel();
        await TestRosters.Within(flow, vm);
        return vm;
    }

    [UiFact]
    public async Task ImportPreviousMonth_WantedOffCancelledWhilePreviewIsOpen_IsNotSavedAsW()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 4, 20);

        var vm = await ImportPreviousMonthChangingWantedOffAsync(first.Id, first.Name, add: false);

        Assert.False(_db.HasSavedSchedule(2026, 4)); // 신청이 없어진 날의 W를 그대로 저장하지 않았다.
        Assert.Equal((2026, 5), (vm.SelectedYear, vm.SelectedMonth));
    }

    [UiFact]
    public async Task ImportPreviousMonth_WantedOffAddedWhilePreviewIsOpen_IsNotSavedWithTheStaleOff()
    {
        var first = _db.GetAllStaff().First();

        var vm = await ImportPreviousMonthChangingWantedOffAsync(first.Id, first.Name, add: true);

        Assert.False(_db.HasSavedSchedule(2026, 4)); // 신청이 없을 때 휴무로 정리한 근무표를 저장하지 않았다.
        Assert.Equal((2026, 5), (vm.SelectedYear, vm.SelectedMonth));
    }

    // 5월에 이미 저장된 근무표: 모두 휴무인 가짜 근무표. 저장이 막히면 이 내용 그대로여야 한다.
    private List<(uint, int, string)> SeedExistingRoster()
    {
        var assignments = _db.GetAllStaff().ToDictionary(
            member => member.Id,
            member => Enumerable.Range(1, 31).ToDictionary(d => d, d => d == 3 ? ShiftCodes.Day : ShiftCodes.Off));
        _db.ReplaceSavedSchedule(2026, 5, assignments);
        return Saved(_db);
    }

    private static List<(uint, int, string)> Saved(DatabaseService db) =>
        [.. db.GetSavedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).Order()];

    [UiFact]
    public async Task Import_WantedOffRemovedAfterTheAnswer_SaveLockRefusesAndKeepsTheSavedRoster()
    {
        var first = _db.GetAllStaff().First();
        _db.SetWantedOff(first.Id, 2026, 5, 20);
        var existing = SeedExistingRoster();
        var before = _db.GetRosterRevision(2026, 5);
        using var guarded = new ChangingBeforeSaveDatabase(_dbPath, () =>
        {
            using var other = new DatabaseService(_dbPath);
            other.RemoveWantedOff(first.Id, 2026, 5, 20);
        });
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.WantedOff);

        // 대답할 때까지는 아무것도 바뀌지 않았다. 저장의 잠금을 잡는 순간 희망 휴무가 지워지므로 잠금 안의 검사가 거둔다.
        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.Equal(before, guarded.GetRosterRevision(2026, 5));
        Assert.Equal(existing, Saved(guarded)); // 저장된 근무표가 그대로다.
    }

    [UiFact]
    public async Task Import_WantedOffAddedAfterTheAnswer_SaveLockRefusesAndKeepsTheSavedRoster()
    {
        var first = _db.GetAllStaff().First();
        var existing = SeedExistingRoster();
        var before = _db.GetRosterRevision(2026, 5);
        using var guarded = new ChangingBeforeSaveDatabase(_dbPath, () =>
        {
            using var other = new DatabaseService(_dbPath);
            other.SetWantedOff(first.Id, 2026, 5, 20);
        });
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.WantedOff); // 읽을 때는 신청이 없어 휴무로 정리했다.

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.Equal(before, guarded.GetRosterRevision(2026, 5));
        Assert.Equal(existing, Saved(guarded));
    }

    [UiFact]
    public async Task Import_ARetiredPersonsIdentityChangedAfterTheAnswer_SaveLockRefusesAndKeepsTheSavedRoster()
    {
        // 이 달에 일하지 않는 직원의 ID와 이름도 행을 맞추는 데 쓴다. 저장 잠금이 그것까지 견주는지 본다.
        var all = _db.GetAllStaff();
        var first = all.First();
        var retired = all.Last();
        Assert.Null(_db.RetireStaff(retired.Id, 2026, 4));
        var existing = SeedExistingRoster();
        var before = _db.GetRosterRevision(2026, 5);
        using var guarded = new ChangingBeforeSaveDatabase(_dbPath, () =>
        {
            using var other = new DatabaseService(_dbPath);
            var renamed = other.GetAllStaff().First(s => s.Id == retired.Id);
            renamed.Name = "개명한 사람";
            Assert.Null(other.UpdateStaff(renamed));
        });
        var vm = NewVm(guarded);
        string path = WriteRosterFile(31, first.Id, first.Name, ShiftCodes.Day);

        await ImportSavingAfterActionAsync(vm, path, () => { });

        Assert.True(vm.HasError);
        Assert.StartsWith("불러오는 동안 직원 정보가 바뀌어 저장하지 않았습니다.", vm.StatusMessage);
        Assert.Equal(before, guarded.GetRosterRevision(2026, 5));
        Assert.Equal(existing, Saved(guarded));
    }
}
