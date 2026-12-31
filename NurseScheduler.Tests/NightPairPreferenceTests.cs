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
    private static ScheduleRequest OneDelegate(PreviousMonthCarryover? carry = null)
    {
        var staff = new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 };
        var request = new ScheduleRequest { Year = 2026, Month = 5, StaffMembers = [staff], LeaderNightDelegates = [1] };
        if (carry is not null) request.Carryover[1] = carry;
        return request;
    }

    private static (CpModel Model, BoolVar[] Nights, List<IntVar> Penalties) MakeModel(PreviousMonthCarryover? carry = null, int days = 7)
    {
        var request = OneDelegate(carry);
        var model = new CpModel();
        var nights = Enumerable.Range(1, days).Select(d => model.NewBoolVar($"n{d}")).ToArray();
        var built = new RosterModel
        {
            Model = model, DaysInMonth = days, StaffList = request.StaffMembers, WantedDays = [], WorkCount = [],
            X = nights.Select((v, i) => (v, i)).ToDictionary(p => (1U, p.i + 1, ShiftCodes.Night), p => p.v),
        };
        var penalties = CpSatSchedulerEngine.AddSingletonNightPenalties(built, request);
        model.Minimize(LinearExpr.Sum(penalties));
        return (model, nights, penalties);
    }

    private static Google.OrTools.Sat.CpModelProto RefinementProto(ScheduleRequest request) =>
        CpSatSchedulerEngine.BuildRefinementModel(request, 0, RelaxationStage.None, fairnessLimit: 1_000_000, spreadLimit: 31).Model.Model;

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

    [Theory]
    [InlineData("0010000", "", false, 1)]
    [InlineData("0101000", "", false, 2)]
    [InlineData("0110100", "", false, 1)]
    [InlineData("1000000", "", false, 0)]
    [InlineData("1000000", "", true, 1)]
    [InlineData("1100000", "", true, 0)]
    [InlineData("", "01", false, 0)]
    [InlineData("", "010", false, 1)]
    [InlineData("", "0110", false, 0)]
    public void CountSingletonNightsCountsTheSameDaysAsTheModel(string head, string tail, bool knownOffCarry, int expected)
    {
        // 마지막 다듬기는 솔버의 보조 변수가 아니라 근무표에서 센 값으로 근무표를 바꿀지 정한다. 모델이 세는 날과 같아야 한다(31일, 1일과 31일 경계).
        string pattern = head.PadRight(31 - tail.Length, '0') + tail;
        var carry = knownOffCarry ? new PreviousMonthCarryover { HasKnownPreviousMonthLastDay = true } : null;
        var (model, nights, _) = MakeModel(carry, days: 31);
        for (int i = 0; i < nights.Length; i++) model.Add(nights[i] == (pattern[i] == '1' ? 1 : 0));
        var solver = new CpSolver { StringParameters = "num_workers:1" };
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(model));

        var roster = new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = Enumerable.Range(1, 31).ToDictionary(d => d, d => pattern[d - 1] == '1' ? ShiftCodes.Night : ShiftCodes.Off),
        };
        Assert.Equal(expected, solver.ObjectiveValue);
        Assert.Equal(expected, CpSatSchedulerEngine.CountSingletonNights(OneDelegate(carry), roster));
    }

    [Fact]
    public void OptimalChoicePairsNightsInsteadOfTwoSingles()
    {
        var (model, nights, _) = MakeModel();
        // Both alternatives have the same two nights (the same fairness count); the old objective is bounded at that value.
        model.Add(LinearExpr.Sum(nights) <= 2);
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
            var proto = RefinementProto(request);
            Assert.Equal(expectDayOnePenalty, proto.Variables.Any(v => v.Name == $"single_night_{staff.Id}_1"));
            if (previousLastDay == "N") Assert.Equal(1, carry.ConsecutiveNightsAtMonthEnd);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OnlyTheRefinementModelContainsSingletonNightPenalties()
    {
        var request = OneDelegate();
        var (first, fairness) = CpSatSchedulerEngine.BuildPhaseModels(request, 0);
        Assert.DoesNotContain(first.Model.Model.Variables, v => v.Name.StartsWith("single_night_"));
        Assert.DoesNotContain(fairness.Model.Model.Variables, v => v.Name.StartsWith("single_night_"));
        var refinement = RefinementProto(request);
        Assert.Contains(refinement.Variables, v => v.Name == "single_night_1_2");
        Assert.DoesNotContain(refinement.Variables, v => v.Name == "single_night_1_1" || v.Name == "single_night_1_31");
    }
}
