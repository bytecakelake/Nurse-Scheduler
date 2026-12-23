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

        cell.DisplayShiftCode = ShiftCodes.Evening;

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

    private async Task<RosterViewModel> GenerateAsync(int month)
    {
        var vm = new RosterViewModel(_dbService)
        {
            SelectedYear = 2026,
            SelectedMonth = month,
            RandomSeed = 42
        };
        await vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.True(vm.HasCandidate);
        return vm;
    }

    private static RosterCellViewModel CellOf(RosterViewModel vm, Func<StaffMemberEntity, bool> staff, int day) =>
        vm.RosterRows.First(row => staff(row.Staff)).Cells.First(cell => cell.Day == day);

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
    public async Task RosterCell_TypedEdit_UpdatesMarkTotalsSummaryAndWarnings()
    {
        var vm = await GenerateAsync(5);
        Assert.Empty(vm.ValidationWarnings);
        Assert.All(vm.RosterRows.SelectMany(row => row.Cells), cell => Assert.False(cell.IsManualEdit));

        var row = vm.RosterRows.First(item => item.Staff.Role == NurseRole.Leader);
        var cell = row.Cells.First(item => item.Day == 1);
        string before = cell.ShiftCode;
        int eBefore = row.ECount;
        int eSummaryBefore = vm.SummaryRows[1].DailyCounts[0];

        cell.DisplayShiftCode = "e";

        Assert.Equal(ShiftCodes.Evening, cell.ShiftCode);
        Assert.Equal("E", cell.DisplayShiftCode);
        Assert.True(cell.IsManualEdit);
        Assert.True(cell.HasWarning);
        Assert.Equal(eBefore + 1, row.ECount);
        Assert.Equal(eSummaryBefore + 1, vm.SummaryRows[1].DailyCounts[0]);
        Assert.Contains(vm.ValidationWarnings, w => w.RuleName.Contains("저녁"));
        Assert.Equal(1, vm.RosterRows.SelectMany(r => r.Cells).Count(c => c.IsManualEdit));

        cell.DisplayShiftCode = before == ShiftCodes.Off ? "/" : before.ToLowerInvariant();

        Assert.Equal(before, cell.ShiftCode);
        Assert.True(cell.IsManualEdit);
        Assert.Equal(eBefore, row.ECount);
        Assert.Empty(vm.ValidationWarnings);
    }

    [Fact]
    public async Task RosterCell_SlashMeansOff()
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.SelectMany(row => row.Cells).First(c => c.ShiftCode == ShiftCodes.Day);
        var row = vm.RosterRows.First(item => item.Staff.Id == cell.StaffId);
        int offBefore = row.OffCount;

        cell.DisplayShiftCode = " / ";

        Assert.Equal(ShiftCodes.Off, cell.ShiftCode);
        Assert.Equal("/", cell.DisplayShiftCode);
        Assert.Equal(offBefore + 1, row.OffCount);
    }

    [Theory]
    [InlineData("X")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("O")]
    [InlineData("OF")]
    [InlineData("DD")]
    public async Task RosterCell_InvalidOrPartialText_IsNotAccepted(string text)
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        string before = cell.ShiftCode;
        cell.DisplayShiftCode = text;

        Assert.Equal(before, cell.ShiftCode);
        Assert.False(cell.IsManualEdit);
        Assert.Empty(vm.ValidationWarnings);
        Assert.Contains("고치지 않았습니다", vm.StatusMessage);
        Assert.True(vm.HasError);

        cell.DisplayShiftCode = before == ShiftCodes.Night ? "/" : "N";
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterCell_SameValueInOtherCase_IsNotAManualEdit()
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.SelectMany(row => row.Cells).First(c => c.ShiftCode == ShiftCodes.Night);

        cell.DisplayShiftCode = "n";

        Assert.False(cell.IsManualEdit);
        Assert.Equal("N", cell.DisplayShiftCode);
    }

    [Fact]
    public async Task RosterCell_RequestedOffDay_StaysWAndReportsWork()
    {
        var staff = _dbService.GetAllStaff().First();
        _dbService.SetWantedOff(staff.Id, 2026, 5, 10);
        var vm = await GenerateAsync(5);
        var cell = CellOf(vm, s => s.Id == staff.Id, 10);
        Assert.Equal(ShiftCodes.WantedOff, cell.ShiftCode);
        Assert.Empty(vm.ValidationWarnings);

        cell.DisplayShiftCode = "d";

        Assert.Equal(ShiftCodes.Day, cell.ShiftCode);
        Assert.Contains(vm.ValidationWarnings, w => w.RuleName == "희망 휴무일 근무 금지" && w.StaffMemberId == staff.Id && w.Day == 10);

        cell.DisplayShiftCode = "/";

        Assert.Equal(ShiftCodes.WantedOff, cell.ShiftCode);
        Assert.Equal("W", cell.DisplayShiftCode);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == "희망 휴무일 근무 금지");

        cell.DisplayShiftCode = "w";
        Assert.Equal(ShiftCodes.WantedOff, cell.ShiftCode);
    }

    [Fact]
    public async Task RosterCell_W_IsRejectedOnDayNotRequestedOff()
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        string before = cell.ShiftCode;

        cell.DisplayShiftCode = "W";

        Assert.Equal(before, cell.ShiftCode);
        Assert.False(cell.IsManualEdit);
        Assert.Contains("희망 휴무로 신청하지 않아", vm.StatusMessage);
    }

    [Fact]
    public async Task RosterCell_EditingConfirmedRoster_IsNoLongerShownAsConfirmed()
    {
        var vm = await GenerateAsync(6);
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.True(vm.HasConfirmedSchedule);
        var saved = _dbService.GetConfirmedSchedule(2026, 6);

        var cell = vm.RosterRows.SelectMany(row => row.Cells).First(c => c.ShiftCode == ShiftCodes.Day);
        cell.DisplayShiftCode = "/";

        Assert.False(vm.HasConfirmedSchedule);
        Assert.True(vm.IsUnconfirmedCandidate);
        Assert.Equal(saved.Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)), _dbService.GetConfirmedSchedule(2026, 6).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)));
    }

    [Fact]
    public async Task RosterCell_ManualEdit_IsSavedAsManualAndLoadedBack()
    {
        var vm = await GenerateAsync(6);
        var cell = vm.RosterRows.First(row => row.Staff.Role == NurseRole.Leader).Cells.First(item => item.Day == 1);
        string before = cell.ShiftCode;

        cell.DisplayShiftCode = "e";
        cell.DisplayShiftCode = before == ShiftCodes.Off ? "/" : before;
        vm.ConfirmScheduleCommand.Execute(null);

        Assert.True(vm.HasConfirmedSchedule);
        var manual = _dbService.GetConfirmedSchedule(2026, 6).Where(item => item.IsManualEdit).ToList();
        Assert.Equal([(cell.StaffId, 1)], manual.Select(item => (item.StaffMemberId, item.Day)));

        var reloaded = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 6 };
        reloaded.CheckAndLoadConfirmedSchedule();
        Assert.True(reloaded.HasConfirmedSchedule);
        Assert.Equal(1, reloaded.RosterRows.SelectMany(row => row.Cells).Count(c => c.IsManualEdit));
        Assert.True(CellOf(reloaded, s => s.Id == cell.StaffId, 1).IsManualEdit);
    }

    [Theory]
    [InlineData("ㅇ", ShiftCodes.Day)]
    [InlineData("ㄷ", ShiftCodes.Evening)]
    [InlineData("ㄸ", ShiftCodes.Evening)]
    [InlineData("ㅜ", ShiftCodes.Night)]
    [InlineData("ㅡ", ShiftCodes.Mid)]
    [InlineData("ㅐㄹㄹ", ShiftCodes.Off)]
    [InlineData("ㅒㄹㄹ", ShiftCodes.Off)]
    [InlineData("ㅈ", ShiftCodes.WantedOff)]
    [InlineData("ㅉ", ShiftCodes.WantedOff)]
    public async Task RosterCell_KoreanTwoSetJamo_AreMappedToTheirKeys(string typed, string expected)
    {
        var staff = _dbService.GetAllStaff().First();
        _dbService.SetWantedOff(staff.Id, 2026, 5, 10);
        var vm = await GenerateAsync(5);
        var cell = CellOf(vm, s => s.Id == staff.Id, expected == ShiftCodes.WantedOff ? 10 : 3);
        cell.DisplayShiftCode = expected == ShiftCodes.Day ? "N" : "D";
        Assert.NotEqual(expected, cell.ShiftCode);

        cell.DisplayShiftCode = typed;

        Assert.Equal(expected, cell.ShiftCode);
        Assert.True(cell.IsManualEdit);
    }

    [Theory]
    [InlineData("드")]
    [InlineData("ㅇㅇ")]
    [InlineData("ㄷㅡ")]
    [InlineData("ㅁ")]
    [InlineData("한")]
    public async Task RosterCell_ComposedSyllableOrUnmappedJamo_IsRefused(string typed)
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        string before = cell.ShiftCode;

        cell.DisplayShiftCode = typed;

        Assert.Equal(before, cell.ShiftCode);
        Assert.False(cell.IsManualEdit);
        Assert.True(vm.HasError);
        Assert.Contains($"'{typed}'은(는) 근무 코드가 아니어서", vm.StatusMessage);
    }

    [Fact]
    public async Task RosterCell_EmptyText_HasItsOwnMessage()
    {
        var vm = await GenerateAsync(5);
        var cell = vm.RosterRows.First().Cells.First(item => item.Day == 3);

        cell.DisplayShiftCode = "  ";

        Assert.True(vm.HasError);
        Assert.StartsWith("빈 칸은 근무 코드가 아니어서 고치지 않았습니다", vm.StatusMessage);
        Assert.DoesNotContain("''", vm.StatusMessage);
    }

    private static string OtherCode(RosterCellViewModel cell) => cell.ShiftCode == ShiftCodes.Night ? "D" : "N";

    [Fact]
    public async Task RosterCell_OldCellAfterRowsAreReplaced_DoesNothing()
    {
        var vm = await GenerateAsync(6);
        vm.ConfirmScheduleCommand.Execute(null);
        var oldCell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        vm.RefreshMonthCommand.Execute(null);
        Assert.DoesNotContain(oldCell, vm.RosterRows.SelectMany(row => row.Cells));
        string status = vm.StatusMessage;
        var newCell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        string before = oldCell.ShiftCode;

        oldCell.DisplayShiftCode = OtherCode(oldCell);

        Assert.Equal(before, oldCell.ShiftCode);
        Assert.False(oldCell.IsManualEdit);
        Assert.False(newCell.IsManualEdit);
        Assert.Equal(before, newCell.ShiftCode);
        Assert.True(vm.HasConfirmedSchedule);
        Assert.Equal(status, vm.StatusMessage);
    }

    [Fact]
    public async Task RosterCell_WhileGenerating_IsRefusedWithoutError()
    {
        var vm = await GenerateAsync(6);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.True(vm.IsGenerating);
        // 첫 후보가 화면에 오르기 전의 칸이므로 계산 중이 아니었다면 고쳐졌을 칸이다.
        var cell = vm.RosterRows.First().Cells.First(item => item.Day == 3);
        string before = cell.ShiftCode;
        cell.DisplayShiftCode = OtherCode(cell);
        bool errorWhileGenerating = vm.HasError;
        string codeWhileGenerating = cell.ShiftCode;
        bool manualWhileGenerating = cell.IsManualEdit;
        string statusWhileGenerating = vm.StatusMessage;
        await generation;

        Assert.Equal(before, codeWhileGenerating);
        Assert.False(manualWhileGenerating);
        Assert.False(errorWhileGenerating);
        Assert.DoesNotContain("고치", statusWhileGenerating);
    }

    private void MakeError(RosterViewModel vm)
    {
        vm.RosterRows.First().Cells.First(item => item.Day == 3).DisplayShiftCode = "X";
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_ConfirmSuccess_ClearsError()
    {
        var vm = await GenerateAsync(6);
        MakeError(vm);

        vm.ConfirmScheduleCommand.Execute(null);

        Assert.True(vm.HasConfirmedSchedule);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_ConfirmWithHardViolation_ShowsError()
    {
        var vm = await GenerateAsync(6);
        var leader = vm.RosterRows.First(row => row.Staff.Role == NurseRole.Leader);
        foreach (var cell in leader.Cells.Take(6))
        {
            cell.DisplayShiftCode = "D";
        }

        vm.ConfirmScheduleCommand.Execute(null);

        Assert.False(vm.HasConfirmedSchedule);
        Assert.True(vm.HasError);
        Assert.Contains("확정 저장할 수 없습니다", vm.StatusMessage);
    }

    [Fact]
    public void RosterViewModel_ConfirmWithNothingToSave_ShowsError()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 7 };

        vm.ConfirmScheduleCommand.Execute(null);

        Assert.True(vm.HasError);
        Assert.Equal("저장할 스케줄이 없습니다.", vm.StatusMessage);
    }

    [Fact]
    public async Task RosterViewModel_GenerationStart_ClearsError()
    {
        var vm = await GenerateAsync(6);
        MakeError(vm);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        bool errorAtStart = vm.HasError;
        await generation;

        Assert.False(errorAtStart);
    }

    [Fact]
    public async Task RosterViewModel_GenerationSuccess_ClearsError()
    {
        var vm = await GenerateAsync(6);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        vm.HasError = true;

        await generation;

        Assert.True(vm.HasCandidate);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_Stop_ClearsError()
    {
        var vm = await GenerateAsync(6);
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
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
        MakeError(vm);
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
        MakeError(vm);
        string source = Path.Combine(Path.GetTempPath(), $"test_vm_{Guid.NewGuid():N}.xlsx");
        try
        {
            vm.ExportScheduleToExcel(source);
            MakeError(vm);
            vm.ImportFromExcelCommand.Execute(source);
        }
        finally
        {
            File.Delete(source);
        }

        Assert.StartsWith("스케줄 파일을 불러왔습니다", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task RosterViewModel_PickerChanged_KeepsShownRosterUntilRefreshed()
    {
        var vm = await GenerateAsync(5);
        Assert.False(vm.IsMonthMismatch);
        Assert.Equal("2026년 5월 근무표", vm.RosterTitle);
        var rows = vm.RosterRows;

        vm.SelectedMonth = 6;

        Assert.Same(rows, vm.RosterRows);
        Assert.True(vm.IsMonthMismatch);
        Assert.Equal("2026년 5월 근무표", vm.RosterTitle);
        Assert.Contains("새로고침", vm.MonthMismatchHint);
        Assert.Contains("5월", vm.MonthMismatchHint);

        vm.RefreshMonthCommand.Execute(null);

        Assert.False(vm.IsMonthMismatch);
        Assert.Equal("2026년 6월 근무표", vm.RosterTitle);
        Assert.Equal(30, vm.DaysHeader.Count);
    }

    [Fact]
    public async Task RosterViewModel_ConfirmAfterPickerChange_SavesTheShownMonth()
    {
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;

        vm.ConfirmScheduleCommand.Execute(null);

        Assert.NotEmpty(_dbService.GetConfirmedSchedule(2026, 5));
        Assert.Empty(_dbService.GetConfirmedSchedule(2026, 6));
        Assert.Contains("5월", vm.StatusMessage);
    }

    [Fact]
    public async Task RosterViewModel_EditAfterPickerChange_UsesTheShownMonth()
    {
        var staff = _dbService.GetAllStaff().First();
        _dbService.SetWantedOff(staff.Id, 2026, 5, 10);
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;
        var wantedCell = CellOf(vm, s => s.Id == staff.Id, 10);
        var lastDay = CellOf(vm, s => s.Id == staff.Id, 31);

        wantedCell.DisplayShiftCode = "d";
        lastDay.DisplayShiftCode = OtherCode(lastDay);

        Assert.Contains(vm.ValidationWarnings, w => w.RuleName == "희망 휴무일 근무 금지" && w.Day == 10);
        Assert.True(lastDay.IsManualEdit);
        Assert.Equal(31, vm.SummaryRows[0].DailyCounts.Count);
        Assert.Equal(31, vm.DaysHeader.Count);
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
            var imported = new Services.Excel.RosterExcelService().ImportScheduleFromExcel(target, 2026, 5, vm.StaffList);

            Assert.Equal(last.ShiftCode, imported[last.StaffId][31]);
        }
        finally
        {
            File.Delete(target);
        }
    }

    [Fact]
    public void RosterCell_WithoutRoster_DoesNotChangeShift()
    {
        var cell = new RosterCellViewModel(1, 1, ShiftCodes.Off);

        Assert.Equal("/", cell.DisplayShiftCode);

        cell.DisplayShiftCode = "D";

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

