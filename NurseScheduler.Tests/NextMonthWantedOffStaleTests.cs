using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>다음 달 희망 휴무(미리 보는 날)의 바뀜 검사는 근무표를 찾은 경우에만 한다. 실패·불가능 결과는 어차피 버려지므로 이유를 가리면 안 된다.</summary>
public class NextMonthWantedOffStaleTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"next_month_wanted_off_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public NextMonthWantedOffStaleTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "next_month.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static ScheduleResult Infeasible() => new()
    {
        Year = Year,
        Month = Month,
        IsFeasible = false,
        ErrorMessage = "모든 규칙을 지키는 근무표가 없습니다.",
        DiagnosticBottlenecks = ["5월 3일에는 저녁 근무자를 채울 수 없습니다."],
    };

    private static ScheduleResult Alternative() => TestRosters.Solved(Month, seed: 7);

    private uint NextMonthWorker() => Alternative().Assignments.Keys.First(id =>
        StaffRoster.WorksIn(_db.GetAllStaff().Single(s => s.Id == id), Year, Month + 1));

    private List<(uint Staff, int Day, string Code)> Saved() =>
        _db.GetSavedSchedule(Year, Month).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c.StaffMemberId).ThenBy(c => c.Day).ToList();

    // 저장된 근무표 위에서 실패로 끝날 만들기를 계산 중인 상태까지 보낸다.
    private async Task<(RosterViewModel Vm, ControlledGenerator Gen, List<(uint Staff, int Day, string Code)> Old, Task Generation)> RunningFailureOverSavedRosterAsync()
    {
        var gen = new ControlledGenerator();
        var vm = new RosterViewModel(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = Month };
        await TestRosters.Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.HasRoster);
        var old = Saved();

        gen.Result = Infeasible();
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);
        return (vm, gen, old, generation);
    }

    [UiFact]
    public async Task Failure_NextMonthWantedOffChangedWhileRunning_StillShowsTheFailureReason()
    {
        var (vm, gen, old, generation) = await RunningFailureOverSavedRosterAsync();
        _db.SetWantedOff(NextMonthWorker(), Year, Month + 1, CpSatSolverSettings.LookaheadDays);

        gen.Let();
        await TestRosters.Within(TestRosters.FinishAsync(vm, generation), vm);

        // 실패 이유가 그대로 보이고, 다음 달 희망 휴무가 바뀌었다는 알림으로 가려지지 않는다.
        Assert.False(vm.HasError);
        Assert.DoesNotContain("다음 달 희망 휴무", vm.StatusMessage);
        Assert.Equal(old, Saved());
        Assert.True(vm.Panel.HasFailure);
        Assert.Equal("모든 규칙을 지키는 근무표가 없습니다.", vm.Panel.FailureMessage);
    }

    [UiFact]
    public async Task SaveFailure_RetryStillRefusesChangedNextMonthWantedOffs()
    {
        // 저장하지 못한 결과는 남아 있으므로(근무표를 찾은 경우) 재저장 전에는 여전히 다음 달 희망 휴무를 견준다.
        var gen = new ControlledGenerator { Result = Alternative() };
        var vm = new RosterViewModel(_db, gen.Generate) { SelectedYear = Year, SelectedMonth = Month };
        await TestRosters.Within(TestRosters.GenerateAsync(vm), vm);
        var old = Saved();

        gen.Result = Alternative();
        gen.Hold();
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.Start();
        await TestRosters.WaitUntil(() => vm.IsGenerating, vm.Dialog);

        _db.SetWantedOff(NextMonthWorker(), Year, Month + 1, CpSatSolverSettings.LookaheadDays);
        gen.Let();
        await TestRosters.Within(TestRosters.FinishAsync(vm, generation), vm);

        Assert.True(vm.HasError);
        Assert.Contains("다음 달 희망 휴무가 바뀌어", vm.StatusMessage);
        Assert.Equal(old, Saved());
    }
}
