using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>직원 목록의 검색 글 읽기, 걸러내기, 제안.</summary>
public class StaffSearchTests
{
    private static StaffMemberEntity Person(string name, NurseRole role, string teamLabel, int teamId = 1) =>
        new() { Name = name, Role = role, TeamId = teamId, TeamLabel = teamLabel, TeamDisplayName = teamLabel };

    private static readonly string[] Labels = ["1팀", "내과 병동", "A:B", "내과", "내과(삭제한 팀)"];

    private static StaffQuery Parse(string text) => StaffSearch.Parse(text, Labels);

    [Fact]
    public void Parse_SplitsWordsAndConditions()
    {
        var query = Parse("  김  팀:1팀 역할:신규 이  ");

        Assert.Equal(["김", "이"], query.Words);
        Assert.Equal([new StaffCondition("팀:", "1팀", true), new StaffCondition("역할:", "신규", true)], query.Conditions);
    }

    [Theory]
    [InlineData("팀:내과 병동 홍", "내과 병동", "홍")] // 공백이 든 팀 이름
    [InlineData("팀:A:B 홍", "A:B", "홍")] // 쌍점이 든 팀 이름
    [InlineData("팀:내과(삭제한 팀) 홍", "내과(삭제한 팀)", "홍")] // 지운 팀의 구별 이름
    [InlineData("팀:내과 홍", "내과", "홍")] // 더 짧은 팀 이름
    [InlineData("팀:내과 병동", "내과 병동", null)] // 같은 글자로 시작하는 두 팀은 더 긴 쪽
    [InlineData("팀:내과", "내과", null)]
    public void Parse_ReadsTheLongestTeamNameThatFits(string text, string team, string? word)
    {
        var query = Parse(text);

        Assert.Equal([new StaffCondition("팀:", team, true)], query.Conditions);
        Assert.Equal(word is null ? [] : [word], query.Words);
    }

    [Fact]
    public void Parse_AValueThatIsNoTeamOrRole_MatchesNobody_AndAnEmptyValueIsIgnored()
    {
        var query = Parse("팀:없는팀 역할:간호 팀: 역할:");

        Assert.Equal([new StaffCondition("팀:", "없는팀", false), new StaffCondition("역할:", "간호", false)], query.Conditions);
        Assert.Empty(query.Words);
        Assert.False(StaffSearch.Matches(Person("김", NurseRole.General, "1팀"), query));
    }

    [Fact]
    public void Parse_ATeamNameMustEndAtAWordEnd()
    {
        var query = Parse("팀:내과2");

        Assert.Equal([new StaffCondition("팀:", "내과2", false)], query.Conditions);
    }

    [Fact]
    public void Matches_ChecksNameCaseInsensitivelyAndEveryCondition()
    {
        var kim = Person("Kim 하은", NurseRole.Newbie, "내과 병동");
        var lee = Person("이서연", NurseRole.Newbie, "내과");

        Assert.True(StaffSearch.Matches(kim, Parse("kim")));
        Assert.True(StaffSearch.Matches(kim, Parse("하 은"))); // 낱말은 모두 이름에 들어 있어야 하고 순서는 상관없다.
        Assert.False(StaffSearch.Matches(kim, Parse("하 호")));
        Assert.True(StaffSearch.Matches(kim, Parse("팀:내과 병동 역할:신규")));
        Assert.False(StaffSearch.Matches(kim, Parse("팀:내과 역할:신규")));
        Assert.True(StaffSearch.Matches(lee, Parse("팀:내과 역할:신규")));
        Assert.False(StaffSearch.Matches(lee, Parse("팀:내과 역할:리더")));
        Assert.True(StaffSearch.Matches(lee, Parse(string.Empty)));
    }

    [Fact]
    public void Matches_TwoTeamsOfTheSameName_AreToldApartByTheLabel()
    {
        var live = Person("김", NurseRole.General, "내과", 4);
        var deleted = Person("이", NurseRole.General, "내과(삭제한 팀)", 3);

        Assert.True(StaffSearch.Matches(live, Parse("팀:내과")));
        Assert.False(StaffSearch.Matches(deleted, Parse("팀:내과")));
        Assert.True(StaffSearch.Matches(deleted, Parse("팀:내과(삭제한 팀)")));
        Assert.False(StaffSearch.Matches(live, Parse("팀:내과(삭제한 팀)")));
    }

    private static readonly (string Label, bool IsDeleted)[] Teams = [("1팀", false), ("내과 병동", false), ("내과(삭제한 팀)", true), ("외과", true)];

    private static readonly List<StaffMemberEntity> Shown =
    [
        Person("가", NurseRole.Leader, "1팀"), Person("나", NurseRole.General, "1팀"), Person("다", NurseRole.General, "내과 병동"),
        Person("라", NurseRole.Newbie, "내과(삭제한 팀)"),
    ];

    [Fact]
    public void Suggest_AnEmptyOrKeyPrefixText_OffersTheConditionNames()
    {
        Assert.Equal(["팀:", "역할:"], StaffSearch.Suggest(string.Empty, Shown, Teams).Select(s => s.Label));
        Assert.Equal(["팀:", "역할:"], StaffSearch.Suggest("홍 ", Shown, Teams).Select(s => s.Label));
        Assert.Equal(["역할:"], StaffSearch.Suggest("홍 역", Shown, Teams).Select(s => s.Label));
        Assert.Empty(StaffSearch.Suggest("홍", Shown, Teams));
        Assert.Empty(StaffSearch.Suggest("팀:", Shown, [])); // 값이 없으면 `팀:` 자체는 제안하지 않는다.
    }

    [Fact]
    public void Suggest_AfterAKey_OffersTheValuesWithTheirCounts_AndHidesDeletedTeamsNobodyIsIn()
    {
        var all = StaffSearch.Suggest("팀:", Shown, Teams);

        Assert.Equal([("1팀", "2명"), ("내과 병동", "1명"), ("내과(삭제한 팀)", "1명")], all.Select(s => (s.Label, s.Detail)));
        Assert.DoesNotContain(all, s => s.Label == "외과"); // 지운 팀에 보이는 직원이 없다.
        Assert.Equal([("리더", "1명"), ("일반", "2명"), ("신규", "1명")], StaffSearch.Suggest("역할:", Shown, Teams).Select(s => (s.Label, s.Detail)));
    }

    [Fact]
    public void Suggest_ASpacedTeamName_IsCompletedAcrossTheSpace_AndAFinishedValueIsNotOffered()
    {
        Assert.Equal(["내과 병동"], StaffSearch.Suggest("홍 팀:내과 ", Shown, Teams).Select(s => s.Label));
        Assert.Empty(StaffSearch.Suggest("팀:내과 병동", Shown, Teams));
        Assert.Equal(["리더"], StaffSearch.Suggest("팀:1팀 역할:리", Shown, Teams).Select(s => s.Label)); // 앞의 팀 조건이 뒤의 조건을 가리지 않는다.
        Assert.Equal(["역할:"], StaffSearch.Suggest("팀:1팀 역", Shown, Teams).Select(s => s.Label));
    }

    [Fact]
    public void Suggest_AConditionKeyInsideATeamNameIsNotASeparateCondition()
    {
        (string Label, bool IsDeleted)[] teams = [("내과 역할:연구", false)];

        var partial = Assert.Single(StaffSearch.Suggest("홍 팀:내과 역할:", Shown, teams));
        Assert.Equal("홍 팀:내과 역할:연구 ", StaffSearch.Apply("홍 팀:내과 역할:", partial));
        Assert.Empty(StaffSearch.Suggest("팀:내과 역할:연구", Shown, teams));
        Assert.Equal(["리더"], StaffSearch.Suggest("팀:내과 역할:연구 역할:리", Shown, teams).Select(s => s.Label));
    }

    [Theory]
    [InlineData("팀:", "내과 병동", "팀:내과 병동 ")]
    [InlineData("홍 팀:내", "내과 병동", "홍 팀:내과 병동 ")]
    [InlineData("홍 역", "역할:", "홍 역할:")]
    [InlineData("", "팀:", "팀:")]
    public void Apply_ReplacesOnlyTheFragmentBeingTyped(string text, string label, string expected)
    {
        var suggestion = StaffSearch.Suggest(text, Shown, Teams).First(s => s.Label == label);

        Assert.Equal(expected, StaffSearch.Apply(text, suggestion));
    }

    [Fact]
    public void AppliedTeamSuggestion_RoundTripsThroughParse_ForEveryTeamName()
    {
        foreach (var team in Teams)
        {
            var suggestion = StaffSearch.Suggest("팀:", [.. Shown, Person("마", NurseRole.General, team.Label)], Teams).First(s => s.Label == team.Label);
            string text = StaffSearch.Apply("팀:", suggestion);

            var query = StaffSearch.Parse(text, Teams.Select(t => t.Label));

            Assert.Equal([new StaffCondition("팀:", team.Label, true)], query.Conditions);
            Assert.Empty(query.Words);
        }
    }
}
