using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 하루짜리 밤 근무 묶음(싱글턴 밤)은 선호 조건일 뿐이라 규칙 검사기가 오류로 세지 않는다는 시험.
/// 묶음 사이 근무일과 밤 근무 뒤 이틀 휴무 규칙은 하루짜리 묶음에도 그대로 적용되므로,
/// 그 두 규칙을 지키는 하루짜리 묶음은 어떤 밤 근무 경고도 내지 않아야 한다.
/// </summary>
public class SingletonNightValidatorTests
{
    private const int Year = 2026;

    // 밤 근무와 관련된 규칙 이름. 이 목록에 든 경고가 하나라도 있으면 하루짜리 묶음이 오류로 세진 것이다.
    private static readonly string[] NightRuleNames =
    [
        RosterValidator.NightGapRule,
        RosterValidator.CarryoverNightGapRule,
        "밤 근무 뒤 이틀 휴무",
        "전월 말 밤 근무 뒤 이틀 휴무",
        "전월 말 밤 근무 뒤 이틀째 휴무",
        "밤 근무 3일 연속까지",
    ];

    // 7월(31일) 10일부터 패턴을 놓는다. N, D, E, M, O(OFF), W(희망 휴무). 나머지 날은 휴무다.
    private static List<ValidationWarning> Validate(string pattern, PreviousMonthCarryover? carry = null)
    {
        var staff = new StaffMemberEntity { Id = 1, Name = "이일반", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 };
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off);
        var codes = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < codes.Length; i++)
        {
            days[10 + i] = codes[i] == "O" ? ShiftCodes.Off : codes[i];
        }

        return RosterValidator.ValidateRoster(Year, 7, [staff], new Dictionary<uint, Dictionary<int, string>> { [1] = days }, RosterRuleSet.Current,
                null, new HashSet<uint> { 1 }, carry is null ? null : new Dictionary<uint, PreviousMonthCarryover> { [1] = carry })
            .Where(w => NightRuleNames.Contains(w.RuleName) || w.RuleName.Contains("밤"))
            .ToList();
    }

    // 6월 30일이 30일·31일로 표현되는 전월 근무표를 이월 계산기에 그대로 넣는다.
    private static PreviousMonthCarryover Carry(params (int Day, string Shift)[] june)
    {
        var map = june.ToDictionary(p => p.Day, p => p.Shift);
        return CarryoverCalculator.Calculate(1, map, 30);
    }

    [Theory]
    [InlineData("N O O")] // 하루짜리 묶음 하나뿐인 달
    [InlineData("O N O O")] // 앞뒤 휴무 사이의 하루짜리 묶음
    [InlineData("D N O O D")] // 근무일 사이에 낀 하루짜리 묶음
    [InlineData("N O O W")] // 밤 근무 뒤 희망 휴무로 이틀을 쉰 하루짜리 묶음
    public void Validator_DoesNotCountASingletonNightBlockAsAnError(string pattern)
    {
        Assert.Empty(Validate(pattern));
    }

    [Fact]
    public void Validator_AcceptsTwoSingletonNightBlocksWithAWorkDayBetween()
    {
        // 10일 N, 13일 D, 16일 N: 둘 다 하루짜리 묶음이지만 사이에 근무일이 있다.
        var warnings = Validate("N O O D O O N");

        Assert.Empty(warnings);
    }

    [Fact]
    public void Validator_AcceptsAWorkDayAfterTheTwoRestDaysFollowingASingletonNightAtThePreviousMonthEnd()
    {
        // 6월 29일 하루짜리 밤 근무, 30일 휴무. 7월 1일 휴무로 이틀을 채우고 2일에 낮 근무.
        var carry = Carry((29, "N"));
        Assert.Equal(0, carry.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(1, carry.OffDaysAfterLastNightAtMonthEnd);
        Assert.True(carry.OffOnlySinceLastNightAtMonthEnd);

        Assert.Empty(Validate("D", carry));
    }

    [Fact]
    public void Validator_StillCountsAnOffOnlyGapBetweenTwoSingletonNightsAsAViolation()
    // 하루짜리 묶음이라도 휴무만으로 떼어 놓으면 묶음 사이 근무일 규칙을 어긴다. 이 시험은 위 시험들이
    // 경고를 걸러 내지 못해서 통과하는 것이 아님을 지켜 준다.
    {
        var warning = Assert.Single(Validate("N O O N"));

        Assert.Equal(RosterValidator.NightGapRule, warning.RuleName);
        Assert.True(warning.IsHardViolation);
        Assert.Equal(13, warning.Day);
    }
}
