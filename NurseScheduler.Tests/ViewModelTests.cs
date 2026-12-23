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
    public async Task RosterCellViewModel_ShiftCode_SelectsExactlyOneStyleFlag(string code, string expectedFlag)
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
            await vm.ImportFromExcelCommand.ExecuteAsync(source);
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
        Assert.Contains("다시 불러오기", vm.MonthMismatchHint);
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
            var imported = new Services.Excel.RosterExcelService().ImportScheduleFromExcel(target, 2026, 5, vm.StaffList).Assignments;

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

    private static List<(uint StaffId, int Day, string Code, bool Manual)> Snapshot(RosterViewModel vm) =>
        vm.RosterRows.SelectMany(row => row.Cells.Select(c => (c.StaffId, c.Day, c.ShiftCode, c.IsManualEdit))).ToList();

    private List<string> StaffSnapshot() =>
        _dbService.GetAllStaff().Select(s => $"{s.Id}|{s.Name}|{s.Role}|{s.Team}|{s.MaxConsecutiveDays}").ToList();

    [Fact]
    public async Task Import_ShowsFileAsUnconfirmedCandidate_AndRefreshesWarningsTotalsAndSummary()
    {
        var vm = await GenerateAsync(5);
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.True(vm.HasConfirmedSchedule);
        Assert.Empty(vm.ValidationWarnings);
        var confirmedInDb = _dbService.GetConfirmedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).ToList();
        var first = vm.StaffList[0];
        string[] shifts = ["D", "D", "N"];

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(31, (first.Id.ToString(), first.Name, shifts)));

        Assert.False(vm.HasConfirmedSchedule);
        Assert.True(vm.HasCandidate);
        Assert.True(vm.IsUnconfirmedCandidate);
        Assert.NotEmpty(vm.ValidationWarnings); // 거의 모두 OFF인 근무표라 일별 인원 위반이 나온다.
        var row = vm.RosterRows.First(r => r.Staff.Id == first.Id);
        Assert.Equal((2, 1, 3), (row.DCount, row.NCount, row.TotalWorkCount));
        Assert.Equal([1, 1, 0], vm.SummaryRows[0].DailyCounts.Take(3));
        Assert.Equal(1, vm.SummaryRows[2].DailyCounts[2]); // 3일 N
        Assert.Contains($"확인할 내용 {vm.ValidationWarnings.Count}건", vm.StatusMessage);
        // 저장된 확정본은 건드리지 않는다.
        Assert.Equal(confirmedInDb, _dbService.GetConfirmedSchedule(2026, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)));
    }

    [Fact]
    public async Task Import_ClearsEarlierDiagnosticsAndError()
    {
        var vm = await GenerateAsync(5);
        vm.DiagnosticBottlenecks.Add("이전 진단");
        vm.HasError = true;
        // 모든 직원이 파일에 있어야 건너뛴 내용이 없어 오류 표시가 남지 않는다.
        string path = WriteRosterFile(31, vm.StaffList.Select(s => (s.Id.ToString(), s.Name, new[] { "D" })).ToArray());

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Empty(vm.DiagnosticBottlenecks);
        Assert.False(vm.HasError);
        Assert.Contains("불러왔습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_AfterPickerChange_AppliesToChosenMonthAndBecomesShownRoster()
    {
        var june = await GenerateAsync(6);
        string path = NewXlsx();
        june.ExportScheduleToExcel(path);
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;
        Assert.True(vm.IsMonthMismatch);

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Equal((2026, 6), (vm.ShownYear, vm.ShownMonth));
        Assert.False(vm.IsMonthMismatch);
        Assert.Equal("2026년 6월 근무표", vm.RosterTitle);
        Assert.Equal(30, vm.DaysHeader.Count);
        Assert.Equal(30, vm.RosterRows[0].Cells.Count);
        Assert.Equal(30, vm.SummaryRows[0].DailyCounts.Count);
        // 확정하면 5월이 아니라 불러온 6월로 저장된다.
        vm.ConfirmScheduleCommand.Execute(null);
        Assert.Empty(_dbService.GetConfirmedSchedule(2026, 5));
        Assert.NotEmpty(_dbService.GetConfirmedSchedule(2026, 6));
    }

    [Fact]
    public async Task Import_IsDisabledWhileFileIsBeingRead()
    {
        var vm = await GenerateAsync(5);
        var a = vm.StaffList[0];
        string path = WriteRosterFile(31, (a.Id.ToString(), a.Name, ["D"]));

        var running = vm.ImportFromExcelCommand.ExecuteAsync(path);
        bool duringImport = vm.IsImporting;
        bool canImportDuring = vm.CanImport;
        bool canExecuteDuring = vm.ImportFromExcelCommand.CanExecute(path);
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
        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.Contains("계산하는 중", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_MissingFile_KeepsRosterAndShowsError()
    {
        var vm = await GenerateAsync(5);
        var before = Snapshot(vm);

        await vm.ImportFromExcelCommand.ExecuteAsync(NewXlsx());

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
            await vm.ImportFromExcelCommand.ExecuteAsync(path);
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

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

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

        await vm.ImportFromExcelCommand.ExecuteAsync(path);

        Assert.Equal(before, Snapshot(vm));
        Assert.True(vm.HasError);
        Assert.True(vm.HasCandidate);
        Assert.EndsWith("화면의 스케줄은 그대로 두었습니다.", vm.StatusMessage);
    }

    [Fact]
    public async Task Import_UnusableFile_KeepsConfirmedState()
    {
        var vm = await GenerateAsync(5);
        vm.ConfirmScheduleCommand.Execute(null);

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(30));

        Assert.True(vm.HasConfirmedSchedule);
    }

    [Fact]
    public async Task Import_WithoutRoster_AndUnusableFile_LeavesScreenEmpty()
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        vm.CheckAndLoadConfirmedSchedule();

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(30));

        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasCandidate);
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

        Assert.True(vm.HasCandidate);
        Assert.False(vm.HasConfirmedSchedule);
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

        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(31,
            (a.Id.ToString(), "다른이름", ["D"]),
            ("9999", "새직원", ["N"]),
            ("", "또새직원", ["E"])));
        await new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 }
            .ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(30));

        Assert.Equal(before, StaffSnapshot());
        Assert.Equal(before.Count, vm.StaffList.Count);
        Assert.Equal(before.Count, vm.RosterRows.Count);
        Assert.Equal(a.Name, vm.RosterRows.First(r => r.Staff.Id == a.Id).Staff.Name);
        // 이름만 바뀐 행은 ID의 직원이 받는다.
        Assert.Equal(ShiftCodes.Day, vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells[0].ShiftCode);
        Assert.Contains($"이름이 달라도 ID가 같아 그 직원으로 읽은 행: 엑셀 2행 다른이름→{a.Name}", vm.StatusMessage);

        // 이름이 다른 직원을 가리키는 행은 아무에게도 주지 않는다.
        await vm.ImportFromExcelCommand.ExecuteAsync(WriteRosterFile(31,
            (vm.StaffList[2].Id.ToString(), vm.StaffList[2].Name, ["D"]),
            (b.Id.ToString(), a.Name, ["E"])));

        Assert.Equal(before, StaffSnapshot());
        Assert.NotEqual(ShiftCodes.Evening, vm.RosterRows.First(r => r.Staff.Id == a.Id).Cells[0].ShiftCode);
        Assert.NotEqual(ShiftCodes.Evening, vm.RosterRows.First(r => r.Staff.Id == b.Id).Cells[0].ShiftCode);
        Assert.Contains("다른 직원의 근무일 수 있어 건너뛴 행", vm.StatusMessage);
    }

    [Fact]
    public async Task ExportThenImport_RoundTripsShiftsIncludingWOffAndManualEdits()
    {
        _dbService.SetWantedOff(_dbService.GetAllStaff()[0].Id, 2026, 5, 10);
        var source = await GenerateAsync(5);
        var leader = source.RosterRows.First(r => r.Staff.Role == NurseRole.Leader);
        // 직접 고친 칸은 값으로 파일에 담긴다(고쳤다는 표시는 파일에 담기지 않는다).
        var edited = leader.Cells.First(c => c.ShiftCode == ShiftCodes.Day);
        edited.DisplayShiftCode = "/";
        var other = source.RosterRows.First(r => r.Staff.Role == NurseRole.General).Cells.First(c => c.ShiftCode == ShiftCodes.Off);
        other.DisplayShiftCode = "m";
        var expected = Snapshot(source).Select(c => (c.StaffId, c.Day, c.Code)).ToList();
        Assert.Contains(expected, c => c.Code == ShiftCodes.WantedOff);
        Assert.Contains(expected, c => c.Code == ShiftCodes.Off);
        Assert.Equal(2, Snapshot(source).Count(c => c.Manual));
        string path = NewXlsx();

        source.ExportScheduleToExcel(path);
        var target = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        await target.ImportScheduleFromExcel(path);

        Assert.Equal(expected, Snapshot(target).Select(c => (c.StaffId, c.Day, c.Code)).ToList());
        Assert.False(target.HasConfirmedSchedule);
        Assert.True(target.IsUnconfirmedCandidate);
        Assert.Equal(source.ValidationWarnings.Select(w => (w.StaffMemberId, w.Day, w.IsHardViolation)), target.ValidationWarnings.Select(w => (w.StaffMemberId, w.Day, w.IsHardViolation)));
        Assert.Equal(source.SummaryRows.Select(r => r.DailyCounts.ToList()), target.SummaryRows.Select(r => r.DailyCounts.ToList()));
        Assert.Equal(source.RosterRows.Select(r => (r.DCount, r.ECount, r.NCount, r.MCount, r.OffCount)), target.RosterRows.Select(r => (r.DCount, r.ECount, r.NCount, r.MCount, r.OffCount)));
        Assert.DoesNotContain("건너뛴", target.StatusMessage);
        Assert.False(target.HasError);
    }

    [Fact]
    public async Task ImportedCandidate_CanBeConfirmedAfterwards()
    {
        var source = await GenerateAsync(5);
        string path = NewXlsx();
        source.ExportScheduleToExcel(path);
        var target = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };

        await target.ImportScheduleFromExcel(path);
        Assert.False(target.HasConfirmedSchedule);
        target.ConfirmScheduleCommand.Execute(null);

        Assert.True(target.HasConfirmedSchedule);
        Assert.Equal(source.StaffList.Count * 31, _dbService.GetConfirmedSchedule(2026, 5).Count);
    }

    [Fact]
    public async Task RosterCell_EditAfterPickerChange_UsesCarryoverOfTheShownMonth()
    {
        var staff = _dbService.GetAllStaff().First(s => s.Role == NurseRole.General);
        _dbService.SaveConfirmedSchedule(2026, 4, new() { [staff.Id] = new() { [30] = ShiftCodes.Evening } });
        var vm = await GenerateAsync(5);

        vm.SelectedMonth = 8;
        CellOf(vm, s => s.Id == staff.Id, 1).DisplayShiftCode = "D";

        Assert.Contains(vm.ValidationWarnings, w => w.RuleName == "전월 말 저녁 다음 날 낮 근무 금지" && w.StaffMemberId == staff.Id);
    }

    /// <summary>화면 스레드처럼 await 뒤의 코드를 모아 두었다가, 꺼내 실행할 때만 이어 간다.</summary>
    private sealed class QueuedContext : System.Threading.SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = [];

        public override void Post(System.Threading.SendOrPostCallback d, object? state) => _queue.Add(() => d(state));

        public void RunUntil(Task task)
        {
            while (!task.IsCompleted)
            {
                Assert.True(_queue.TryTake(out var next, TimeSpan.FromSeconds(30)));
                next!();
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_WhenMonthOrStaffChangesWhileReading_IsDiscarded(bool changeMonth)
    {
        var vm = new RosterViewModel(_dbService) { SelectedYear = 2026, SelectedMonth = 5 };
        string path = WriteRosterFile(31, (vm.StaffList[0].Id.ToString(), vm.StaffList[0].Name, ["D"]));
        var previous = System.Threading.SynchronizationContext.Current;
        var ui = new QueuedContext();
        var refreshEnabled = new List<bool>();
        vm.RefreshMonthCommand.CanExecuteChanged += (_, _) => refreshEnabled.Add(vm.RefreshMonthCommand.CanExecute(null));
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
                _dbService.DeleteStaff(vm.StaffList[^1].Id);
                vm.LoadStaffAndSetupMonth(); // 직원 탭에서 지우고 돌아온 경우
            }

            ui.RunUntil(running);
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal([false, true], refreshEnabled);
        Assert.Empty(vm.RosterRows);
        Assert.False(vm.HasCandidate);
        Assert.True(vm.HasError);
        Assert.Contains("불러오지 않았습니다", vm.StatusMessage);
    }

    [Fact]
    public async Task MonthMismatchHint_IsHiddenWhileGenerating()
    {
        var vm = await GenerateAsync(5);
        vm.SelectedMonth = 6;
        Assert.True(vm.IsMonthMismatch);

        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        Assert.False(vm.IsMonthMismatch);
        vm.StopGenerationCommand.Execute(null);
        await generation;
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

