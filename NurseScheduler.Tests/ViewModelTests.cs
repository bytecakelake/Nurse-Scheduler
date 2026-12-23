using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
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
        _dbService = new DatabaseService(_testDbPath);
    }

    [Fact]
    public void StaffManagementViewModel_AddEditDelete_UpdatesStateAndDatabase()
    {
        var vm = new StaffManagementViewModel(_dbService);
        int initialCount = vm.StaffList.Count;

        // Add
        vm.NameInput = "새로운간호사";
        vm.SelectedRole = NurseRole.General;
        vm.SelectedTeam = NurseTeam.Team2;
        vm.MaxConsecutiveDaysInput = 4;

        vm.SaveStaffCommand.Execute(null);

        Assert.Equal(initialCount + 1, vm.StaffList.Count);
        var added = vm.StaffList.First(s => s.Name == "새로운간호사");
        Assert.Equal(NurseRole.General, added.Role);
        Assert.Equal(NurseTeam.Team2, added.Team);

        // Edit
        vm.StartEditCommand.Execute(added);
        Assert.True(vm.IsEditing);
        Assert.Equal("새로운간호사", vm.NameInput);

        vm.NameInput = "변경된이름";
        vm.SaveStaffCommand.Execute(null);

        Assert.False(vm.IsEditing);
        Assert.Contains(vm.StaffList, s => s.Name == "변경된이름");

        // Delete
        var toDelete = vm.StaffList.First(s => s.Name == "변경된이름");
        vm.DeleteStaffCommand.Execute(toDelete);
        Assert.Equal(initialCount, vm.StaffList.Count);
    }

    [Fact]
    public async Task RosterViewModel_GenerateAndManualEdit_RejectsInvalidConfirmation()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 5,
            RandomSeed = 42
        };

        // Generate schedule
        await vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.HasCandidate);
        Assert.NotEmpty(vm.RosterRows);
        Assert.Empty(vm.ValidationWarnings);

        // Find a cell and manually change it to violate a rule:
        // Change a Leader cell to Evening (E)
        var leaderRow = vm.RosterRows.First(r => r.Staff.Role == NurseRole.Leader);
        var cell = leaderRow.Cells.First(c => c.Day == 1);

        vm.OnCellShiftChanged(cell, ShiftCodes.Evening);

        Assert.True(cell.IsManualEdit);
        Assert.NotEmpty(vm.ValidationWarnings);
        Assert.Contains(vm.ValidationWarnings, w => w.RuleName.Contains("저녁"));

        // Invalid manual edits must not be confirmed or persisted.
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.False(vm.HasConfirmedSchedule);
        Assert.Empty(_dbService.GetConfirmedSchedule(2026, 5));

        // Reload from DB
        var newVm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 5
        };
        newVm.CheckAndLoadConfirmedSchedule();

        Assert.False(newVm.HasConfirmedSchedule);
        Assert.Empty(newVm.RosterRows);
    }

    [Fact]
    public async Task RosterViewModel_RegenerateAfterConfirm_ShowsUnconfirmedCandidate()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 6,
            RandomSeed = 42
        };

        await vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.True(vm.HasConfirmedSchedule);

        await vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.HasCandidate);
        Assert.False(vm.HasConfirmedSchedule);
        Assert.True(vm.IsUnconfirmedCandidate);
        Assert.NotEmpty(_dbService.GetConfirmedSchedule(2026, 6));
    }

    [Fact]
    public async Task RosterViewModel_FailedRegenerate_RestoresConfirmedScheduleWithError()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 6,
            RandomSeed = 42
        };

        await vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.ConfirmScheduleCommand.Execute(null);

        // 모든 직원이 한 달 내내 쉬겠다고 하면 새 스케줄을 만들 수 없다.
        foreach (var staff in vm.StaffList)
        {
            for (int day = 1; day <= 30; day++)
            {
                _dbService.SetWantedOff(staff.Id, 2026, 6, day);
            }
        }

        await vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.True(vm.HasConfirmedSchedule);
        Assert.True(vm.HasCandidate);
        Assert.NotEmpty(vm.RosterRows);
        Assert.Contains("저장된 확정 스케줄을 그대로 보여 줍니다", vm.StatusMessage);
        Assert.NotEmpty(vm.DiagnosticBottlenecks);

        // 이어서 내보내기에 성공하면 지난 실패의 오류 표시는 남지 않는다.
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
        Assert.Empty(vm.DiagnosticBottlenecks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RosterViewModel_StaffChangedWhileGenerating_DiscardsResult(bool delete)
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 6 };
        var changed = vm.StaffList.First(s => s.Role == NurseRole.General);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        if (delete)
        {
            _dbService.DeleteStaff(changed.Id);
        }
        else
        {
            var edited = _dbService.GetAllStaff().First(s => s.Id == changed.Id);
            edited.MaxConsecutiveDays = 1;
            _dbService.UpdateStaff(edited);
        }

        await generation;

        Assert.False(vm.HasCandidate);
        Assert.Empty(vm.RosterRows);
        Assert.True(vm.HasError);
        Assert.Contains("직원 정보가 바뀌어", vm.StatusMessage);
        Assert.Equal(_dbService.GetAllStaff().Select(s => (s.Id, s.MaxConsecutiveDays)), vm.StaffList.Select(s => (s.Id, s.MaxConsecutiveDays)));
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.Empty(_dbService.GetConfirmedSchedule(2026, 6));
    }

    [Fact]
    public async Task RosterViewModel_WhileGenerating_DoesNotReloadConfirmedSchedule()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 6 };
        await vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.True(vm.HasConfirmedSchedule);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.True(vm.IsGenerating);
        Assert.False(vm.RefreshMonthCommand.CanExecute(null));
        vm.LoadStaffAndSetupMonth(); // 다른 탭에 다녀올 때 불린다
        Assert.False(vm.HasConfirmedSchedule);
        Assert.False(vm.HasCandidate);

        await generation;
        Assert.True(vm.IsUnconfirmedCandidate);
        Assert.True(vm.RefreshMonthCommand.CanExecute(null));
    }

    [Fact]
    public async Task RosterViewModel_ValidCandidate_CanBeConfirmed()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 6,
            RandomSeed = 42
        };

        await vm.GenerateScheduleCommand.ExecuteAsync(null);

        Assert.True(vm.HasCandidate);
        Assert.True(vm.IsUnconfirmedCandidate);
        Assert.Empty(vm.ValidationWarnings);

        vm.ConfirmScheduleCommand.Execute(null);

        Assert.True(vm.HasConfirmedSchedule);
        Assert.False(vm.IsUnconfirmedCandidate);
        Assert.NotEmpty(_dbService.GetConfirmedSchedule(2026, 6));
    }

    [Fact]
    public void RosterViewModel_CalculatesAdditionalNightStaffCount()
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = 5
        };

        vm.RefreshMonthCommand.Execute(null);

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
        var vm = new WantedOffViewModel(_dbService)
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

        await vm.GenerateScheduleCommand.ExecuteAsync(null);

        var row = vm.RosterRows.First(item => item.Staff.Id == staff.Id);
        var cell = row.Cells.First(item => item.Day == 10);

        Assert.True(vm.HasCandidate);
        Assert.Equal(ShiftCodes.WantedOff, cell.ShiftCode);
    }

    [Theory]
    [InlineData(ShiftCodes.Day, nameof(RosterCellViewModel.IsDay))]
    [InlineData(ShiftCodes.Evening, nameof(RosterCellViewModel.IsEvening))]
    [InlineData(ShiftCodes.Night, nameof(RosterCellViewModel.IsNight))]
    [InlineData(ShiftCodes.Mid, nameof(RosterCellViewModel.IsMid))]
    [InlineData(ShiftCodes.WantedOff, nameof(RosterCellViewModel.IsWantedOff))]
    public void RosterCellViewModel_ShiftCode_SelectsExactlyOneStyleFlag(string code, string expectedFlag)
    {
        var cell = new RosterCellViewModel(1, 1, ShiftCodes.Off);
        var changed = new List<string?>();
        cell.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        cell.ShiftCode = code;

        var flags = new[]
        {
            nameof(RosterCellViewModel.IsDay), nameof(RosterCellViewModel.IsEvening), nameof(RosterCellViewModel.IsNight),
            nameof(RosterCellViewModel.IsMid), nameof(RosterCellViewModel.IsWantedOff)
        };
        var active = flags.Where(flag => (bool)typeof(RosterCellViewModel).GetProperty(flag)!.GetValue(cell)!).ToList();

        Assert.Equal([expectedFlag], active);
        Assert.Contains(expectedFlag, changed);
    }

    [Fact]
    public void RosterViewModel_ExportFailure_ShowsMessageInsteadOfThrowing()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        string source = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        string blockedTarget = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}_dir");
        try
        {
            // 내보낸 파일을 불러와 화면에 근무표를 채운다.
            new Services.Excel.RosterExcelService().ExportScheduleToExcel(source, 2026, 5, vm.StaffList, new Dictionary<uint, Dictionary<int, string>>());
            vm.ImportFromExcelCommand.Execute(source);
            Assert.NotEmpty(vm.RosterRows);

            // 폴더가 이미 있는 경로로는 저장할 수 없다.
            Directory.CreateDirectory(blockedTarget);
            vm.ExportScheduleToExcel(blockedTarget);

            Assert.StartsWith("스케줄 파일을 저장하지 못했습니다.", vm.StatusMessage);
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

    [Fact]
    public void RosterCellViewModel_DisplaysOffAsSlashAndStoresOffCode()
    {
        var cell = new RosterCellViewModel(1, 1, ShiftCodes.Off);

        Assert.Equal("/", cell.DisplayShiftCode);

        cell.DisplayShiftCode = "/";

        Assert.Equal(ShiftCodes.Off, cell.ShiftCode);
    }

    public void Dispose()
    {
        _dbService.Dispose();
        if (File.Exists(_testDbPath))
        {
            try { File.Delete(_testDbPath); } catch { }
        }
    }
}

