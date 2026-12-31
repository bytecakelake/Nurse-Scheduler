using NurseScheduler.Cli;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using Xunit;

namespace NurseScheduler.Cli.Tests;

public class InputSnapshotTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Differences_OnlyPreviousMonthLastDayKnownChanges_ReportsCarryover(bool feasible)
    {
        var carryover = new PreviousMonthCarryover { StaffMemberId = 1 };
        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = [new StaffMemberEntity { Id = 1, Name = "직원", TeamId = 1 }],
            Carryover = new() { [1] = carryover },
        };
        var started = InputSnapshot.FromRequest(request);
        Assert.Equal((GenerationErrors.ChangedInput)0, started.Differences(InputSnapshot.FromRequest(request), feasible));

        carryover.HasKnownPreviousMonthLastDay = true;

        Assert.Equal(GenerationErrors.ChangedInput.Carryover, started.Differences(InputSnapshot.FromRequest(request), feasible));
    }
}
