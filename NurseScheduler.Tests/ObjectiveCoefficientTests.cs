using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class ObjectiveCoefficientTests
{
    private static ScheduleRequest TwoDelegates() => new()
    {
        Year = 2026, Month = 5,
        StaffMembers =
        [
            new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
            new StaffMemberEntity { Id = 2, Name = "B", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
        ],
        LeaderNightDelegates = [1, 2],
    };

    private static Dictionary<string, long> Terms(Google.OrTools.Sat.CpModelProto proto, IEnumerable<int> vars, IEnumerable<long> coefficients) =>
        vars.Zip(coefficients, (index, coefficient) => (Name: proto.Variables[index].Name, coefficient))
            .ToDictionary(x => x.Name, x => x.coefficient);

    [Fact]
    public void FairnessObjectiveHasOnlyTheShiftAndWorkDeviationsWithTheirOriginalWeights()
    {
        // 하루짜리 밤 묶음은 공정성 목적에 섞지 않는다. 목적은 근무별 편차 × (일수 + 1)과 총 근무일 편차 × 1뿐이고 배율도 없다.
        var request = TwoDelegates();
        var proto = CpSatSchedulerEngine.BuildPhaseModels(request, 0).Fairness.Model.Model;
        var objective = proto.Objective;
        var terms = Terms(proto, objective.Vars, objective.Coeffs);

        Assert.Equal(1, objective.ScalingFactor);
        Assert.Equal(0, objective.Offset);
        Assert.DoesNotContain(proto.Variables, v => v.Name.StartsWith("single_night_"));
        long weight = CpSatSolverSettings.FairnessWeight(31);
        Assert.Equal(32, weight);
        var shift = terms.Where(t => t.Key.Contains("_fair_")).ToList();
        var work = terms.Where(t => t.Key.StartsWith("work_dev_")).ToList();
        Assert.Equal(terms.Count, shift.Count + work.Count);
        // 일반 둘인 팀: D, E, N(근속 같음), M 비교 그룹마다 2명.
        Assert.Equal(8, shift.Count);
        Assert.All(shift, t => Assert.Equal(weight, t.Value));
        Assert.Equal(["work_dev_1", "work_dev_2"], work.Select(t => t.Key).Order());
        Assert.All(work, t => Assert.Equal(1L, t.Value));
    }

    [Fact]
    public void RefinementModelLimitsTheSameFairnessExpressionAndMinimizesOnlySingletonNights()
    {
        // 마지막 다듬기는 공정성 목적식을 같은 가중치 그대로 고른 근무표의 값 이하로 묶고, 비교 그룹 차이를 묶고, 하루짜리 묶음 수만 줄인다.
        const long limit = 987_654;
        const int spread = 3;
        var request = TwoDelegates();
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, 0).Fairness.Model.Model;
        var proto = CpSatSchedulerEngine.BuildRefinementModel(request, 0, RelaxationStage.None, limit, spread).Model.Model;

        var objective = proto.Objective;
        var objectiveTerms = Terms(proto, objective.Vars, objective.Coeffs);
        Assert.Equal(1, objective.ScalingFactor);
        Assert.Equal(0, objective.Offset);
        var singletons = proto.Variables.Where(v => v.Name.StartsWith("single_night_")).Select(v => v.Name).ToList();
        Assert.Equal(58, singletons.Count); // 추가 밤 근무자 2명 × 2~30일
        Assert.Equal(singletons.Order(), objectiveTerms.Keys.Order());
        Assert.All(objectiveTerms, t => Assert.Equal(1L, t.Value));

        var limited = Assert.Single(proto.Constraints, c => c.Linear is { } l && l.Domain.Count == 2 && l.Domain[1] == limit);
        Assert.Equal(long.MinValue, limited.Linear.Domain[0]);
        Assert.Equal(
            Terms(fairness, fairness.Objective.Vars, fairness.Objective.Coeffs).OrderBy(t => t.Key),
            Terms(proto, limited.Linear.Vars, limited.Linear.Coeffs).OrderBy(t => t.Key));

        var groups = CpSatSchedulerEngine.FairnessGroups(request);
        for (int i = 0; i < groups.Count; i++)
        {
            int low = proto.Variables.Select((v, index) => (v.Name, index)).Single(v => v.Name == $"spread_low_{i}").index;
            var bounds = proto.Constraints.Where(c => c.Linear is { } l && l.Vars.Contains(low)).ToList();
            Assert.Equal(2 * groups[i].Members.Count, bounds.Count);
            Assert.Equal(groups[i].Members.Count, bounds.Count(c => c.Linear.Domain[1] == spread));
            Assert.Equal(groups[i].Members.Count, bounds.Count(c => c.Linear.Domain[0] == 0));
        }
    }
}
