using System.Text.RegularExpressions;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 근무 인원 부족 권고가 연속 근무일 늘리기(#48)를 허락했는지에 따라 맞는 하한인지: 권고만큼 적용하면 점검이 풀리고 하나 덜 하면 여전히 막힌다.
/// 달, 팀 인원, 한 팀의 앞 두 직원의 최대 연속 근무일, 완화 허락 여부, 설정의 휴무 줄이기 한도를 두루 돌려 본다.
/// </summary>
public class CapacityAdviceRelaxationTests
{
    private const string Title = "1팀 근무 인원 부족";

    private static ScheduleRequest Request(int month, int members1, int members2, int run, bool allowed, int limit, int extraTeam1 = 0)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        foreach (var (team, count) in new[] { (1, members1 + extraTeam1), (2, members2) })
        {
            for (int i = 0; i < count; i++, id++)
            {
                bool added = team == 1 && i >= members1;
                staff.Add(new StaffMemberEntity
                {
                    Id = added ? 1000 + id : id,
                    Name = $"직원{(added ? 1000 + id : id)}",
                    Role = i == 0 ? NurseRole.Leader : NurseRole.General,
                    TeamId = team,
                    MaxConsecutiveDays = i < 2 && !added ? run : 4,
                    TenureMonths = 12,
                });
            }
        }

        return new ScheduleRequest
        {
            Year = 2026, Month = month, StaffMembers = staff,
            Teams = [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }],
            LeaderNightDelegates = [.. staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id)],
            Options = new GenerationOptions { Relaxation = new RelaxationOptions { Allowed = allowed, OffDayLimit = limit } },
        };
    }

    private static PreValidateIssue? Capacity(ScheduleRequest request) =>
        InfeasibilityDiagnostics.PreValidateDetailed(request).Issues.FirstOrDefault(i => i.Text.Contains(Title));

    private static bool Blocked(ScheduleRequest request) => Capacity(request) is not null;

    public static TheoryData<int, int, int, int, bool, int> Grid()
    {
        var data = new TheoryData<int, int, int, int, bool, int>();
        foreach (int month in new[] { 2, 5, 6 })
        foreach (int t1 in new[] { 3, 4, 5 })
        foreach (int t2 in Enumerable.Range(3, 9))
        foreach (int run in new[] { 4, 3, 2 })
        foreach (bool allowed in new[] { false, true })
        foreach (int limit in new[] { 1, 2, 3 })
        {
            data.Add(month, t1, t2, run, allowed, limit);
        }

        return data;
    }

    [Fact]
    public void ApplyingTheAdvice_ClearsTheCheck_AndOneLessStaysBlocked_WithRelaxationAllowedOrNot()
    {
        var seen = new Dictionary<string, int>();
        foreach (var args in Grid())
        {
            int month = (int)args[0], t1 = (int)args[1], t2 = (int)args[2], run = (int)args[3], limit = (int)args[5];
            bool allowed = (bool)args[4];
            var request = Request(month, t1, t2, run, allowed, limit);
            if (Capacity(request) is not { } issue)
            {
                continue;
            }

            string where = $"월{month} 팀1={t1} 팀2={t2} 연속={run} 허락={allowed} 한도={limit}";
            foreach (var advice in issue.Advice)
            {
                seen[advice.Kind] = seen.GetValueOrDefault(advice.Kind) + 1;
                switch (advice.Kind)
                {
                    case PreValidateAdviceKind.TeamMembers:
                        Assert.False(Blocked(Request(month, t1, t2, run, allowed, limit, advice.Amount)), $"{where}: {advice.Amount}명을 더 두어도 막힘");
                        if (advice.Amount > 1)
                        {
                            Assert.True(Blocked(Request(month, t1, t2, run, allowed, limit, advice.Amount - 1)), $"{where}: {advice.Amount - 1}명으로도 풀림");
                        }

                        break;
                    case PreValidateAdviceKind.EnableRelaxation:
                        Assert.False(allowed, where);
                        Assert.False(Blocked(Request(month, t1, t2, run, true, advice.Amount)), $"{where}: 완화(한도 {advice.Amount}일)를 켜도 막힘");
                        if (advice.Amount > 1)
                        {
                            Assert.True(Blocked(Request(month, t1, t2, run, true, advice.Amount - 1)), $"{where}: 한도 {advice.Amount - 1}일로도 풀림");
                        }

                        break;
                    case PreValidateAdviceKind.RaiseMaxConsecutive:
                        var names = Regex.Matches(advice.Text, "'([^']+)'").Select(m => m.Groups[1].Value).ToHashSet();
                        var raised = Request(month, t1, t2, run, allowed, limit);
                        foreach (var s in raised.StaffMembers.Where(s => names.Contains(s.Name)))
                        {
                            s.MaxConsecutiveDays = 4;
                        }

                        Assert.False(Blocked(raised), $"{where}: 연속 근무일을 올려도 막힘");
                        var lessRaised = Request(month, t1, t2, run, allowed, limit);
                        foreach (var s in lessRaised.StaffMembers.Where(s => names.Contains(s.Name)).Skip(1))
                        {
                            s.MaxConsecutiveDays = 4;
                        }

                        Assert.True(Blocked(lessRaised), $"{where}: 한 명 덜 올려도 풀림");
                        break;
                }
            }
        }

        Assert.True(seen.GetValueOrDefault(PreValidateAdviceKind.TeamMembers) > 50, "직원 늘리기 권고가 너무 적습니다");
        Assert.True(seen.GetValueOrDefault(PreValidateAdviceKind.EnableRelaxation) > 5, "완화 켜기 권고가 너무 적습니다");
        Assert.True(seen.GetValueOrDefault(PreValidateAdviceKind.RaiseMaxConsecutive) > 5, "연속 근무일 올리기 권고가 너무 적습니다");
    }

    [Fact]
    public void NotAllowed_RelaxationClearsIt_AdvisesTurningItOnFirst_NamingTheDialogRow_AndTheLimitWhenItMustBeRaised()
    {
        // 2월, 1팀 4명(연속 4일) + 2팀 5명: 완화 없이는 근무 인원이 모자라고, 설정의 한도 1일로는 모자라 2일이어야 풀린다(탐색으로 확인한 값).
        var issue = Capacity(Request(2, 4, 5, 4, allowed: false, limit: 1))!;

        Assert.Equal([PreValidateAdviceKind.EnableRelaxation, PreValidateAdviceKind.TeamMembers], issue.Advice.Select(a => a.Kind));
        Assert.Equal(2, issue.Advice[0].Amount);
        Assert.StartsWith($"{RelaxationTexts.RowName}를 켜세요(1팀의 근무 인원 부족이", issue.Advice[0].Text);
        Assert.EndsWith("설정의 휴무 줄이기 한도도 1일에서 2일 이상으로 늘려야 합니다.", issue.Advice[0].Text);
        Assert.Equal("'휴무 기준과 연속 근무 한도 완화'", RelaxationTexts.RowName);
    }

    [Fact]
    public void Allowed_TheAdviceNoLongerAsksToTurnItOn_AndHiringUsesTheRelaxedCapacity()
    {
        var issue = Capacity(Request(6, 4, 4, 2, allowed: true, limit: 1))!;

        Assert.DoesNotContain(issue.Advice, a => a.Kind == PreValidateAdviceKind.EnableRelaxation);
        Assert.Contains(issue.Advice, a => a.Kind == PreValidateAdviceKind.TeamMembers);
    }

    [Theory]
    [InlineData(30, 6, false, 24)]
    [InlineData(30, 6, true, 24)]  // 한도 30일이어도 30 − 최소 휴무 6일이 24일이다
    [InlineData(30, 3, true, 27)]  // 최소 휴무가 3일이면 한도 4일은 24회, 늘린 한도는 27회
    [InlineData(30, 3, false, 24)]
    public void MostWorkPerMember_CountsTheRelaxedRunLimit_SoTheHireCountStaysALowerBound(int days, int minOff, bool relaxRun, int expected) =>
        Assert.Equal(expected, PreValidateAdvisor.MostWorkPerMember(days, minOff, relaxRun));

    [Fact]
    public void RaiseRunAdvice_IsNotOffered_WhenRaisingNeedsMoreMembersThanHiring()
    {
        // 1팀 4명 가운데 세 명이 연속 1일 한도: 올려도 모자란 근무를 메우려면 세 명을 모두 올려야 하는데 직원은 한 명이면 된다.
        var request = Request(6, 4, 4, run: 1, allowed: false, limit: 1);
        request.StaffMembers.First(s => s.TeamId == 1 && s.MaxConsecutiveDays == 4 && s.Id != 1).MaxConsecutiveDays = 1;
        var issue = Capacity(request)!;
        var hire = Assert.Single(issue.Advice, a => a.Kind == PreValidateAdviceKind.TeamMembers);

        Assert.True(hire.Amount < 3, $"직원 {hire.Amount}명");
        Assert.DoesNotContain(issue.Advice, a => a.Kind == PreValidateAdviceKind.RaiseMaxConsecutive);
    }

    [Fact]
    public void RaiseRunAdvice_IsOnlyOfferedWhenItIsNotAMoreChangesThanHiring_AndNamesTheMembers()
    {
        var issue = Capacity(Request(6, 4, 4, 2, allowed: false, limit: 1))!;

        var raise = Assert.Single(issue.Advice, a => a.Kind == PreValidateAdviceKind.RaiseMaxConsecutive);
        Assert.Equal((1, 4), (raise.Target, raise.Amount));
        Assert.Matches("^또는 1팀의 '직원[0-9]+'(, '직원[0-9]+')? 최대 연속 근무일을 4일로 올리면 직원을 더 두지 않아도 됩니다", raise.Text);
        var hire = Assert.Single(issue.Advice, a => a.Kind == PreValidateAdviceKind.TeamMembers);
        Assert.True(Regex.Matches(raise.Text, "'직원").Count <= hire.Amount);
    }
}

public class RunLimitHintTests
{
    private static readonly string[] Causes = ["김간호 연속 근무 최대 4일 한도와 부딪힙니다"];

    [Fact]
    public void WhenRelaxationIsNotAllowed_TheHintTellsHowToTurnItOn_ForTheAppAndForTheCommand()
    {
        Assert.Contains("생성하기 대화상자에서 완화를 켜거나", RelaxationTexts.RunLimitHint(Causes, relaxAllowed: false, command: false));
        Assert.Contains("--relax를 붙이거나", RelaxationTexts.RunLimitHint(Causes, relaxAllowed: false, command: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenRelaxationIsAlreadyAllowed_NoHintIsShown(bool command) =>
        Assert.Equal(string.Empty, RelaxationTexts.RunLimitHint(Causes, relaxAllowed: true, command));

    [Fact]
    public void WithoutTheRunLimitCause_NoHintIsShown() =>
        Assert.Equal(string.Empty, RelaxationTexts.RunLimitHint(["김간호 5일 희망 휴무와 부딪힙니다"], relaxAllowed: false, command: true));
}
