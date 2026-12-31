using System.Linq;
using System;
using System.IO;
using NurseScheduler.Services;
using System.Collections.Generic;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class NightPairPreferenceTests
{
    private static (CpModel Model, BoolVar[] Nights, List<IntVar> Penalties) MakeModel(PreviousMonthCarryover? carry = null)
    {
        var staff = new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 };
        var request = new ScheduleRequest { Year = 2026, Month = 5, StaffMembers = [staff], LeaderNightDelegates = [1] };
        if (carry is not null) request.Carryover[1] = carry;
        var model = new CpModel();
        var nights = Enumerable.Range(1, 7).Select(d => model.NewBoolVar($"n{d}")).ToArray();
        var built = new RosterModel
        {
            Model = model, DaysInMonth = 7, StaffList = [staff], WantedDays = [], WorkCount = [],
            X = nights.Select((v, i) => (v, i)).ToDictionary(p => (1U, p.i + 1, ShiftCodes.Night), p => p.v),
        };
        var penalties = CpSatSchedulerEngine.AddSingletonNightPenalties(built, request);
        model.Minimize(LinearExpr.Sum(penalties));
        return (model, nights, penalties);
    }

    [Theory]
    [InlineData("0010000", false, 0, 1)]
    [InlineData("0011000", false, 0, 0)]
    [InlineData("0011100", false, 0, 0)]
    [InlineData("1000000", false, 0, 0)]
    [InlineData("1000000", true, 0, 1)]
    [InlineData("1000000", true, 1, 0)]
    [InlineData("0000001", true, 0, 0)]
    public void SingletonPenaltyCountsOnlyKnownCompleteBlocks(string pattern, bool knownCarry, int priorNights, int expected)
    {
        var (model, nights, _) = MakeModel(knownCarry ? new PreviousMonthCarryover { HasKnownPreviousMonthLastDay = true, ConsecutiveNightsAtMonthEnd = priorNights } : null);
        for (int i = 0; i < nights.Length; i++) model.Add(nights[i] == (pattern[i] == '1' ? 1 : 0));
        var solver = new CpSolver { StringParameters = "num_workers:1" };
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(model));
        Assert.Equal(expected, solver.ObjectiveValue);
    }

    [Fact]
    public void OptimalChoicePairsNightsInsteadOfTwoSingles()
    {
        var (model, nights, _) = MakeModel();
        // Two nights: either days 2 and 3, or days 2 and 5. All other costs are equal.
        model.Add(nights[1] == 1);
        model.Add(nights[2] + nights[4] == 1);
        foreach (int i in new[] { 0, 3, 5, 6 }) model.Add(nights[i] == 0);
        var solver = new CpSolver { StringParameters = "num_workers:1" };
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(model));
        Assert.True(solver.BooleanValue(nights[2]));
        Assert.False(solver.BooleanValue(nights[4]));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("OFF", true)]
    [InlineData("N", false)]
    public void SavedPreviousMonthControlsDayOnePenalty(string? previousLastDay, bool expectDayOnePenalty)
    {
        string path = Path.Combine(Path.GetTempPath(), $"night-preference-{Guid.NewGuid()}.db");
        try
        {
            using var db = TestRosters.OpenWithStaff(path);
            var staff = db.GetAllStaff().First(s => s.Role == NurseRole.General);
            if (previousLastDay is not null)
                db.ReplaceSavedSchedule(2026, 4, new() { [staff.Id] = new() { [30] = previousLastDay } });
            var carry = db.GetCarryover(2026, 5, [staff])[staff.Id];
            var request = new ScheduleRequest { Year = 2026, Month = 5, StaffMembers = [staff], LeaderNightDelegates = [staff.Id], Carryover = new() { [staff.Id] = carry } };
            var proto = CpSatSchedulerEngine.BuildPhaseModels(request, 0).Fairness.Model.Model;
            Assert.Equal(expectDayOnePenalty, proto.Variables.Any(v => v.Name == $"single_night_{staff.Id}_1"));
            if (previousLastDay == "N") Assert.Equal(1, carry.ConsecutiveNightsAtMonthEnd);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RefinementButNotFirstRosterContainsSingletonNightPenalties()
    {
        var request = new ScheduleRequest
        {
            Year = 2026, Month = 5,
            StaffMembers = [new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 }],
            LeaderNightDelegates = [1],
        };
        var (first, fairness) = CpSatSchedulerEngine.BuildPhaseModels(request, 0);
        Assert.DoesNotContain(first.Model.Model.Variables, v => v.Name.StartsWith("single_night_"));
        Assert.Contains(fairness.Model.Model.Variables, v => v.Name == "single_night_1_2");
        Assert.DoesNotContain(fairness.Model.Model.Variables, v => v.Name == "single_night_1_1" || v.Name == "single_night_1_31");
    }
}
