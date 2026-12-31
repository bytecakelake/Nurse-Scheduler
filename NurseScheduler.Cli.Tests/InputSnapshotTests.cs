using NurseScheduler.Cli;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using Xunit;

namespace NurseScheduler.Cli.Tests;

public class InputSnapshotTests
{
    private static ScheduleRequest Request(PreviousMonthCarryover carryover, NurseRole role = NurseRole.General, bool selected = true) => new()
    {
        Year = 2026,
        Month = 5,
        StaffMembers = [new StaffMemberEntity { Id = 1, Name = "직원", TeamId = 1, Role = role }],
        Carryover = new() { [1] = carryover },
        LeaderNightDelegates = selected ? [1] : [],
    };

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public void Differences_OnlyPreviousMonthLastDayKnownChanges_ReportsCarryoverOnlyForSelectedStaff(bool feasible, bool selected, int expected)
    {
        var carryover = new PreviousMonthCarryover { StaffMemberId = 1 };
        var request = Request(carryover);
        var started = InputSnapshot.FromRequest(request);
        var staff = selected ? new HashSet<uint> { 1 } : [];
        Assert.Equal((GenerationErrors.ChangedInput)0, started.Differences(InputSnapshot.FromRequest(request), feasible, staff));

        carryover.HasKnownPreviousMonthLastDay = true;

        Assert.Equal(expected == 1 ? GenerationErrors.ChangedInput.Carryover : 0, started.Differences(InputSnapshot.FromRequest(request), feasible, staff));
        Assert.Equal((GenerationErrors.ChangedInput)0, started.Differences(InputSnapshot.FromRequest(request), feasible)); // 고르지 않으면 그 값은 보지 않는다.
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Differences_HardCarryoverChange_IsAlwaysReported(bool feasible)
    {
        var carryover = new PreviousMonthCarryover { StaffMemberId = 1 };
        var request = Request(carryover);
        var started = InputSnapshot.FromRequest(request);
        carryover.ConsecutiveWorkDaysAtMonthEnd = 2;
        Assert.Equal(GenerationErrors.ChangedInput.Carryover, started.Differences(InputSnapshot.FromRequest(request), feasible));
    }

    [Theory]
    [InlineData(NurseRole.Leader, true, false)]
    [InlineData(NurseRole.General, false, false)]
    [InlineData(NurseRole.General, true, true)]
    public void ExtraNightWorkers_AreSelectedNonLeaders(NurseRole role, bool selected, bool included) =>
        Assert.Equal(included, InputSnapshot.ExtraNightWorkers(Request(new PreviousMonthCarryover { StaffMemberId = 1 }, role, selected)).Contains(1));
}
