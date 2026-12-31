using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class ObjectiveCoefficientTests
{
    [Fact]
    public void FairnessObjectiveIncludesEverySingletonAtUnitCostBelowPriorWorkCost()
    {
        var request = new ScheduleRequest
        {
            Year = 2026, Month = 5,
            StaffMembers =
            [
                new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
                new StaffMemberEntity { Id = 2, Name = "B", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
            ],
            LeaderNightDelegates = [1, 2],
        };
        var proto = CpSatSchedulerEngine.BuildPhaseModels(request, 0).Fairness.Model.Model;
        var variables = proto.Variables.Select((v, i) => (Variable: v, Index: i)).ToArray();
        var penalties = variables.Where(v => v.Variable.Name.StartsWith("single_night_")).ToArray();
        Assert.Equal(58, penalties.Length);
        var objective = proto.Objective;
        var coefficients = objective.Vars.Zip(objective.Coeffs, (index, coefficient) => (index, coefficient))
            .ToDictionary(x => x.index, x => x.coefficient);
        Assert.Equal(1, objective.ScalingFactor);
        foreach (var penalty in penalties)
        {
            Assert.True(coefficients.TryGetValue(penalty.Index, out long coefficient), $"Missing objective term: {penalty.Variable.Name}");
            Assert.Equal(1L, coefficient);
        }
        long maximumPenalty = penalties.Sum(p => p.Variable.Domain.Last());
        var work = variables.Where(v => v.Variable.Name.StartsWith("work_dev_")).ToArray();
        Assert.Equal(2, work.Length);
        foreach (var variable in work)
        {
            Assert.True(coefficients.TryGetValue(variable.Index, out long coefficient), $"Missing objective term: {variable.Variable.Name}");
            Assert.True(coefficient > maximumPenalty, $"{variable.Variable.Name}: {coefficient} <= {maximumPenalty}");
        }
    }
}
