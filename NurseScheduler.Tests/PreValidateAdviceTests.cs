using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 사전 점검이 막는 항목마다 붙는 권고(<see cref="PreValidateAdvice"/>)의 양과 문구. 양은 손으로 센 값으로 고정하고,
/// 점검 결과에 그 양을 적용해 보는 시험(적게 하면 여전히 막고, 그만큼 하면 그 점검이 풀린다)으로 필요조건의 최소값임을 확인한다.
/// 2026년 6월은 30일, 토·일 8일(휴무 기준 9일), 월·금 9일이다. 5월은 31일, 휴무 기준 11일, 월·금 9일이다.
/// </summary>
public class PreValidateAdviceTests
{
    private static TeamEntity Team(int id, bool deleted = false) => new() { Id = id, Name = $"{id}팀", IsDeleted = deleted };

    /// <summary>팀별로 리더와 그 밖의 직원을 만든다. 번호는 1부터 차례로 붙는다.</summary>
    private sealed class Staff
    {
        public List<StaffMemberEntity> All { get; } = [];

        public Staff Add(int team, int leaders, int others, int run = 4)
        {
            for (int i = 0; i < leaders + others; i++)
            {
                uint id = (uint)All.Count + 1;
                All.Add(new StaffMemberEntity
                {
                    Id = id,
                    Name = i < leaders ? $"리더{id}" : $"간호{id}",
                    Role = i < leaders ? NurseRole.Leader : NurseRole.General,
                    TeamId = team,
                    MaxConsecutiveDays = run,
                    TenureMonths = 24,
                });
            }

            return this;
        }

        public uint[] OfTeam(int team, bool leaders = false) =>
            [.. All.Where(s => s.TeamId == team && (s.Role == NurseRole.Leader) == leaders).Select(s => s.Id)];
    }

    private static ScheduleRequest Request(Staff staff, int month = 6, int teams = 2, IEnumerable<uint>? delegates = null,
        List<WantedOffEntity>? wanted = null, bool relax = false, int limit = 1, Dictionary<uint, PreviousMonthCarryover>? carry = null) => new()
    {
        Year = 2026,
        Month = month,
        StaffMembers = staff.All,
        Teams = [.. Enumerable.Range(1, teams).Select(id => Team(id))],
        LeaderNightDelegates = delegates?.ToHashSet() ?? [.. staff.All.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id)],
        WantedRequests = wanted ?? [],
        Carryover = carry ?? [],
        Options = new GenerationOptions { Relaxation = new RelaxationOptions { Allowed = relax, OffDayLimit = limit } },
    };

    private static List<WantedOffEntity> Wish(uint id, params int[] days) =>
        [.. days.Select(d => new WantedOffEntity { StaffMemberId = id, Year = 2026, Month = 6, Day = d })];

    private static PreValidateIssue Find(ScheduleRequest request, string title) =>
        Assert.Single(InfeasibilityDiagnostics.PreValidateDetailed(request).Issues, i => i.Text.Contains(title));

    private static PreValidateAdvice Only(ScheduleRequest request, string title) => Assert.Single(Find(request, title).Advice);

    private static bool Has(ScheduleRequest request, string title) =>
        InfeasibilityDiagnostics.PreValidateDetailed(request).Issues.Any(i => i.Text.Contains(title));

    // ── 팀 인원 ───────────────────────────────────────────────────

    [Fact]
    public void TeamWithTwoMembers_NeedsOneMore_AndSaysCurrentAndRequired()
    {
        var advice = Only(Request(new Staff().Add(1, 1, 1).Add(2, 1, 4)), "1팀 인력 부족");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 1), (advice.Kind, advice.Target, advice.Amount));
        Assert.Equal("1팀에 간호사를 1명 더 두세요(지금 2명, 필요 3명 이상). 다른 팀에서 옮기면 사람이 빠지는 팀에도 3명 이상 남아야 합니다. 직원 화면에서 새로 등록해도 됩니다.", advice.Text);
    }

    [Fact]
    public void EmptyTeam_NeedsThree()
    {
        var advice = Only(Request(new Staff().Add(2, 1, 4)), "1팀 인력 부족");

        Assert.Equal(3, advice.Amount);
        Assert.Contains("지금 0명, 필요 3명 이상", advice.Text);
    }

    [Fact]
    public void TeamOfOnlyLeaders_NeedsOneNonLeader()
    {
        var advice = Only(Request(new Staff().Add(1, 3, 0).Add(2, 1, 4)), "1팀 역할 구성");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 1), (advice.Kind, advice.Target, advice.Amount));
        Assert.Contains("리더가 아닌 간호사를 1명 더 두세요(지금 0명, 필요 1명 이상)", advice.Text);
    }

    [Fact]
    public void DeletedTeam_GetsNoAddMembersAdvice_BecauseStaffCannotBeMovedIn()
    {
        var request = Request(new Staff().Add(1, 1, 1).Add(2, 1, 4));
        request.Teams[0].IsDeleted = true;

        Assert.Empty(Find(request, "1팀 인력 부족").Advice);
    }

    [Fact]
    public void WorkCapacity_ThreeMembersWithRunLimitOne_NeedThreeMore_BecauseEveryHireRaisesEveryonesMinimumOffDays()
    {
        // 6월은 30일, 필요 근무 189회. 팀 1의 세 명(연속 1일 한도)은 하루 걸러 쉬어 최대 15회씩 45회인데 90회가 필요하다.
        // 1명 등록(9명): 최소 휴무 9일 → 45 + 21 = 66. 2명(10명): 최소 휴무 11일 → 45 + 38 = 83. 3명(11명): 최소 휴무 12일 → 45 + 54 = 99 ≥ 90.
        // 지금 최소 휴무(6일)로 세면 24회씩이라 2명으로 보이지만 그 수로는 여전히 막힌다.
        var request = Request(new Staff().Add(1, 1, 2, run: 1).Add(2, 1, 4));
        var advice = Only(request, "1팀 근무 인원 부족");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 3), (advice.Kind, advice.Target, advice.Amount));
        Assert.Contains("지금 3명, 필요 6명 이상", advice.Text);
        Assert.Contains("사람이 빠지는 팀도 이 점검들", advice.Text);
        Assert.True(Has(WithNewMembers(request, 1, 2), "1팀 근무 인원 부족"));
        Assert.False(Has(WithNewMembers(request, 1, 3), "1팀 근무 인원 부족"));
    }

    [Fact]
    public void WorkCapacity_ThreeMembersWithFullRunLimit_NeedTwoMore()
    {
        // 3명 × 24회 = 72회. 1명 등록(9명): 최소 휴무 9일 → 63 + 21 = 84 < 90. 2명(10명): 최소 휴무 11일 → 57 + 38 = 95 ≥ 90.
        var request = Request(new Staff().Add(1, 1, 2).Add(2, 1, 4));
        var advice = Only(request, "1팀 근무 인원 부족");

        Assert.Equal(2, advice.Amount);
        Assert.True(Has(WithNewMembers(request, 1, 1), "1팀 근무 인원 부족"));
        Assert.False(Has(WithNewMembers(request, 1, 2), "1팀 근무 인원 부족"));
    }

    [Fact]
    public void WorkCapacity_ManyStaffLeaveEachNewMemberFewerWorkDays_SoMoreAreNeeded()
    {
        // 6월 두 팀 14명: 최소 휴무 16일. 1팀 3명은 3 × 14회 = 42회, 90회에 48회 모자란다. 등록할수록 최소 휴무가 늘어 모두의 근무 상한이 줄어든다.
        // 5명 등록(19명): 최소 휴무 20일 → 8명 × 10회 = 80회. 6명 등록(20명): 최소 휴무 20일 → 9명 × 10회 = 90회 ≥ 90.
        var request = Request(new Staff().Add(1, 1, 2).Add(2, 1, 10));
        var advice = Only(request, "1팀 근무 인원 부족");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 6), (advice.Kind, advice.Target, advice.Amount));
        Assert.Contains("지금 3명, 필요 9명 이상", advice.Text);
        Assert.True(Has(WithNewMembers(request, 1, 5), "1팀 근무 인원 부족"));
        Assert.False(Has(WithNewMembers(request, 1, 6), "1팀 근무 인원 부족"));
    }

    /// <summary>권고를 그대로 따른 모습: 팀에 일반 간호사를 새로 등록하고 추가 밤 근무자로도 고른다.</summary>
    private static ScheduleRequest WithNewMembers(ScheduleRequest request, int team, int count)
    {
        var staff = request.StaffMembers.ToList();
        var delegates = request.LeaderNightDelegates.ToHashSet();
        for (int i = 0; i < count; i++)
        {
            uint id = (uint)(1000 + i);
            staff.Add(new StaffMemberEntity { Id = id, Name = $"새{id}", Role = NurseRole.General, TeamId = team, MaxConsecutiveDays = 4, TenureMonths = 10 });
            delegates.Add(id);
        }

        return new ScheduleRequest
        {
            Year = request.Year, Month = request.Month, StaffMembers = staff, Teams = request.Teams, LeaderNightDelegates = delegates,
            WantedRequests = request.WantedRequests, Carryover = request.Carryover, Options = request.Options,
        };
    }

    [Fact]
    public void NightStaffShort_TwoNonLeaders_NeedTwoMore()
    {
        // 1팀 리더 1명이 4회, 남은 26회를 한 사람이 최대 7회씩 맡으므로 리더가 아닌 간호사가 ceil(26 / 7) = 4명 이상 있어야 한다.
        var advice = Only(Request(new Staff().Add(1, 1, 2).Add(2, 1, 4)), "1팀 밤 근무 인원 부족");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 2), (advice.Kind, advice.Target, advice.Amount));
        Assert.Contains("리더가 아닌 간호사를 2명 더 두세요(지금 2명, 필요 4명 이상)", advice.Text);
        Assert.Contains("사람이 빠지는 팀도 이 점검들", advice.Text);
        var request = Request(new Staff().Add(1, 1, 2).Add(2, 1, 4));
        Assert.True(Has(WithNewMembers(request, 1, 1), "1팀 밤 근무 인원 부족"));
        Assert.False(Has(WithNewMembers(request, 1, 2), "1팀 밤 근무 인원 부족"));
    }

    [Fact]
    public void NightStaffShort_WithManyStaff_NeedsThree_BecauseEveryHireRaisesTheMinimumOffDays()
    {
        // 6월 두 팀 22명: 최소 휴무 21일. 1팀(리더 1 + 일반 2)의 남은 밤 근무 26회를 한 사람이 최대 6회(21일 휴무 + 묶음 사이 근무일 때문에)까지 맡는다면 5명이 필요하다.
        // 한 명을 등록하면(23명) 최소 휴무가 22일이 되어 한 사람 상한이 줄어 필요한 수가 늘고, 이를 반영하면 3명을 더 두어야 한다(최소 휴무를 그대로 두고 세면 2명으로 보인다).
        var request = Request(new Staff().Add(1, 1, 2).Add(2, 1, 18));
        var advice = Only(request, "1팀 밤 근무 인원 부족");

        Assert.Equal((PreValidateAdviceKind.TeamMembers, 1, 3), (advice.Kind, advice.Target, advice.Amount));
        Assert.True(Has(WithNewMembers(request, 1, 2), "1팀 밤 근무 인원 부족"));
        Assert.False(Has(WithNewMembers(request, 1, 3), "1팀 밤 근무 인원 부족"));
    }

    // ── 추가 밤 근무자 ────────────────────────────────────────────

    [Fact]
    public void NoNightDelegates_NeedFour_OfTheSixSelectable()
    {
        // 6월 두 팀 12명: 1인당 휴무 최소 14일, 한 사람의 밤 근무 상한 7회. 남은 26회 → ceil(26 / 7) = 4명.
        var staff = new Staff().Add(1, 1, 6).Add(2, 1, 4);
        var advice = Only(Request(staff, delegates: staff.OfTeam(2)), "1팀 추가 밤 근무자 없음");

        Assert.Equal((PreValidateAdviceKind.SelectDelegate, 1, 4), (advice.Kind, advice.Target, advice.Amount));
        Assert.Equal("1팀 추가 밤 근무자를 4명 더 고르세요(남은 밤 근무 26회).", advice.Text);
    }

    [Fact]
    public void TooFewDelegates_TwoChosen_NeedTwoMore()
    {
        // 두 명이 14회, 남은 26회에서 12회가 모자라 ceil(12 / 7) = 2명(floor면 1명).
        var staff = new Staff().Add(1, 1, 6).Add(2, 1, 4);
        var two = staff.OfTeam(1).Take(2).Concat(staff.OfTeam(2));
        var advice = Only(Request(staff, delegates: two), "1팀 추가 밤 근무자 부족");

        Assert.Equal((PreValidateAdviceKind.SelectDelegate, 1, 2), (advice.Kind, advice.Target, advice.Amount));
        Assert.Equal("1팀 추가 밤 근무자를 2명 더 고르세요(지금 2명이 최대 14회, 남은 밤 근무 26회).", advice.Text);
    }

    [Fact]
    public void TooFewDelegates_FollowingTheAdviceClearsTheCheck_AndOneLessDoesNot()
    {
        var staff = new Staff().Add(1, 1, 6).Add(2, 1, 4);
        var team1 = staff.OfTeam(1);
        IEnumerable<uint> Chosen(int count) => team1.Take(count).Concat(staff.OfTeam(2));

        Assert.True(Has(Request(staff, delegates: Chosen(3)), "1팀 추가 밤 근무자 부족")); // 권고보다 한 명 적게
        Assert.False(Has(Request(staff, delegates: Chosen(4)), "1팀 추가 밤 근무자 부족")); // 권고대로
    }

    [Fact]
    public void TooFewDelegates_WithAWeakChosenPerson_StatesTheFacts_NamesTheWeakOne_AndSaysBothLinesAreNeeded()
    {
        // 1팀: 리더 1 + 일반 4(두 팀 10명이라 최소 휴무 11일, 한 사람 상한 7회). 두 명을 골랐는데 '간호2'는 희망 휴무 25일이라 밤 근무 4회, 다른 한 명은 7회로 합 11회, 남은 26회.
        // 이대로면 15회가 모자라 ceil(15 / 7) = 3명이 필요하지만 고를 수 있는 일반이 2명뿐이라 2명을 고르고 나머지는 팀에 두어야 한다: 11명(최소 휴무 12일)에서 4 + 7 + 3 × 7 = 32 ≥ 26이라 1명.
        // 고른 사람을 바꾸더라도 상한이 7회인 사람만 있으면 ceil(26 / 7) = 4명이 모두 필요하다(문장의 "4명 이상"과 같은 하한).
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var team1 = staff.OfTeam(1);
        var chosen = team1.Take(2).Concat(staff.OfTeam(2));
        var issue = Find(Request(staff, delegates: chosen, wanted: Wish(team1[0], [.. Enumerable.Range(1, 25)])), "1팀 추가 밤 근무자 부족");

        Assert.Equal(
            [(PreValidateAdviceKind.SelectDelegate, 1, 2), (PreValidateAdviceKind.TeamMembers, 1, 1), (PreValidateAdviceKind.ReduceWanted, 2, 1)],
            issue.Advice.Select(a => (a.Kind, a.Target, a.Amount)));
        // 간호2의 희망 휴무를 1일 지우면(24일) 상한이 4회에서 5회로 늘어 합이 26회가 되므로 직원을 더 두지 않아도 된다.
        Assert.Equal("또는 '간호2'의 희망 휴무 25일 중 1일을 지우면 직원을 더 두지 않아도 됩니다(다른 조건이 같을 때).", issue.Advice[2].Text);
        Assert.Equal("1팀 추가 밤 근무자로 고를 수 있는 2명을 모두 고르세요(지금 2명이 최대 11회, 남은 밤 근무 26회). 희망 휴무가 많은 '간호2'(최대 4회) 대신 다른 사람을 고르더라도 추가 밤 근무자는 모두 4명 이상 필요합니다.", issue.Advice[0].Text);
        Assert.StartsWith("위와 함께 1팀에 리더가 아닌 간호사를 1명 더 두세요(지금 4명, 필요 5명 이상). 둘 다 필요하고, 새로 둔 사람도 추가 밤 근무자로 골라야 합니다.", issue.Advice[1].Text);
    }

    [Fact]
    public void TooFewDelegates_EveryoneAlreadySelected_TheTeamLineStandsAlone_WithFactsAndTheWishAlternative()
    {
        // 6월, 1팀 리더 1 + 일반 4명을 모두 골랐다(대화상자의 처음 상태). '간호2'는 희망 휴무 25일이라 밤 근무 4회, 나머지 3명이 7회씩 21회로 합 25회, 남은 26회에 1회가 모자란다.
        // 고를 사람이 없으므로 팀에 1명을 더 두어야 하고(11명, 최소 휴무 12일: 4 + 3 × 7 + 7 = 32 ≥ 26), 위 줄과 함께라는 말이 없어야 한다.
        // '간호2'의 희망 휴무를 1일 지우면(24일) 상한이 5회 이상이 되어 합 26회로 충분하다.
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var issue = Find(Request(staff, wanted: Wish(2, [.. Enumerable.Range(1, 25)])), "1팀 추가 밤 근무자 부족");

        Assert.Equal(
            [(PreValidateAdviceKind.TeamMembers, 1, 1), (PreValidateAdviceKind.ReduceWanted, 2, 1)],
            issue.Advice.Select(a => (a.Kind, a.Target, a.Amount)));
        Assert.Equal($"1팀에 리더가 아닌 간호사를 1명 더 두세요(지금 4명, 필요 5명 이상). 지금 추가 밤 근무자 4명이 최대 25회, 남은 밤 근무 26회입니다. 새로 둔 사람도 추가 밤 근무자로 골라야 합니다. {PreValidateAdvisor.MoveNote}", issue.Advice[0].Text);
        Assert.DoesNotContain("위와 함께", issue.Advice[0].Text);
        Assert.DoesNotContain("둘 다 필요", issue.Advice[0].Text);
        Assert.Equal("또는 '간호2'의 희망 휴무 25일 중 1일을 지우면 직원을 더 두지 않아도 됩니다(다른 조건이 같을 때).", issue.Advice[1].Text);
    }

    [Fact]
    public void TooFewDelegates_TheWishAlternativeIsOfferedOnlyWhenItIsNotALargerChangeThanHiring()
    {
        // 희망 휴무가 아주 많아 상한이 1회인 사람을 고쳐 보았자 직원을 더 두는 것보다 많이 지워야 하면 보이지 않는다.
        // 1팀 리더 1 + 일반 4명을 모두 골랐고 '간호2'가 29일 희망 휴무(상한 1회)이면 합은 1 + 21 = 22회로 4회가 모자라 ceil(4 / 7) = 1명 등록이 필요한 반면,
        // 희망 휴무를 지워 상한 5회 이상(24일 이하)을 만들려면 5일을 지워야 한다.
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var issue = Find(Request(staff, wanted: Wish(2, [.. Enumerable.Range(1, 29)])), "1팀 추가 밤 근무자 부족");

        Assert.Equal([PreValidateAdviceKind.TeamMembers], issue.Advice.Select(a => a.Kind));
        Assert.Contains("지금 추가 밤 근무자 4명이 최대 22회", issue.Advice[0].Text);
    }

    [Fact]
    public void TooFewDelegates_DeletedTeam_SaysSelectingEveryoneIsNotEnough_AndOffersNoHiring()
    {
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var chosen = staff.OfTeam(1).Take(2).Concat(staff.OfTeam(2));
        var request = Request(staff, delegates: chosen, wanted: Wish(staff.OfTeam(1)[0], [.. Enumerable.Range(1, 25)]));
        request.Teams[0].IsDeleted = true;
        var issue = Find(request, "1팀 추가 밤 근무자 부족");

        Assert.DoesNotContain(issue.Advice, a => a.Kind == PreValidateAdviceKind.TeamMembers);
        Assert.EndsWith("삭제한 팀이라 직원을 더 둘 수 없어, 이 선택만으로는 모자랍니다.", issue.Advice[0].Text);
        Assert.Equal(PreValidateAdviceKind.SelectDelegate, issue.Advice[0].Kind);
    }

    [Fact]
    public void TooFewDelegates_WithAWeakChosenPerson_TheAmountIsConsistentWithTheSentence_WhenEnoughAreSelectable()
    {
        // 위와 같지만 일반이 6명이라 고를 사람이 충분하다: 두 명 중 하나가 약하면(4회) 합 11회, 15회가 모자라 3명을 더 골라야 한다(5명 이상).
        // 문장의 "4명 이상"은 모두 7회씩 맡는 경우의 하한이고, 권고는 약한 사람이 그대로일 때의 양과 그 하한을 함께 말한다.
        var staff = new Staff().Add(1, 1, 6).Add(2, 1, 4);
        var team1 = staff.OfTeam(1);
        var chosen = team1.Take(2).Concat(staff.OfTeam(2));
        var issue = Find(Request(staff, delegates: chosen, wanted: Wish(team1[0], [.. Enumerable.Range(1, 25)])), "1팀 추가 밤 근무자 부족");

        var advice = Assert.Single(issue.Advice);
        Assert.Equal((PreValidateAdviceKind.SelectDelegate, 1, 3), (advice.Kind, advice.Target, advice.Amount));
        Assert.Equal("1팀 추가 밤 근무자를 3명 더 고르세요(지금 2명이 최대 11회, 남은 밤 근무 26회). 희망 휴무가 많은 '간호2'(최대 4회) 대신 다른 사람을 고르더라도 추가 밤 근무자는 모두 4명 이상 필요합니다.", advice.Text);
        Assert.Contains("4명 이상 선택해 주세요", issue.Text);
    }

    [Fact]
    public void MissingTenure_PointsAtTheStaffScreenForEachNamedPerson()
    {
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        staff.All[1].TenureMonths = null;
        staff.All[3].TenureMonths = null;

        var issue = Find(Request(staff), "근속 월수 입력 필요");

        Assert.Equal(
            [(PreValidateAdviceKind.EnterTenure, 2, 0), (PreValidateAdviceKind.EnterTenure, 4, 0)],
            issue.Advice.Select(a => (a.Kind, a.Target!.Value, a.Amount)));
        Assert.Contains("'간호2'", issue.Advice[0].Text);
        Assert.Contains("'간호4'", issue.Advice[1].Text);
    }

    // ── 리더 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(8, 1, 7)]
    [InlineData(9, 2, 7)]
    public void TooManyLeaders_SaysHowManyToRemove(int leaders, int remove, int allowed)
    {
        // 6월은 밤 근무가 30회라 리더는 7명까지(7 × 4 = 28). 8명이면 1명, 9명이면 2명.
        var advice = Only(Request(new Staff().Add(1, leaders, 3).Add(2, 1, 4)), "1팀 리더 수");

        Assert.Equal((PreValidateAdviceKind.RemoveLeader, 1, remove), (advice.Kind, advice.Target, advice.Amount));
        Assert.Contains($"{remove}명 줄이세요(지금 {leaders}명, 최대 {allowed}명)", advice.Text);
    }

    [Fact]
    public void LeaderRunLimitOne_NeedsTwo()
    {
        var staff = new Staff().Add(1, 1, 4, run: 1).Add(2, 1, 4);
        staff.All[1].MaxConsecutiveDays = 4;
        var advice = Only(Request(staff), "리더 연속 근무일");

        Assert.Equal((PreValidateAdviceKind.RaiseMaxConsecutive, 1, 2), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Contains("'리더1'의 최대 연속 근무일을 1일에서 2일 이상으로", advice.Text);
    }

    // ── 희망 휴무 ─────────────────────────────────────────────────

    [Theory]
    [InlineData(4, 3, 2)] // 4명 중 3명이 쉬면 1명이 남아 3명이 되려면 2건
    [InlineData(5, 3, 1)] // 5명 중 3명이 쉬면 2명이 남아 1건
    [InlineData(5, 4, 2)]
    public void WantedOffClash_SaysHowManyOfTheDaysWishesToMove(int members, int off, int move)
    {
        var staff = new Staff().Add(1, 1, members - 1).Add(2, 1, 4);
        var wanted = Enumerable.Range(0, off).SelectMany(i => Wish(staff.All[i].Id, 10)).ToList();
        var advice = Only(Request(staff, wanted: wanted), "희망 휴무 겹침");

        Assert.Equal((PreValidateAdviceKind.ReduceWanted, 1, move), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Equal($"10일 1팀 희망 휴무 {off}건 중 {move}건을 다른 날로 옮기세요(지금 근무 가능 {members - off}명, 필요 3명).", advice.Text);
    }

    [Fact]
    public void WantedOffAboveTheMonthlyMaximum_SaysHowManyToClear_AndExactlyTheMaximumIsFine()
    {
        // 6월 두 팀 10명: 휴무 합계 111일 → 1인당 최대 12일.
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var fourteen = Wish(2, [.. Enumerable.Range(1, 14).Select(d => d * 2)]);
        var advice = Only(Request(staff, wanted: fourteen), "희망 휴무 초과");

        Assert.Equal((PreValidateAdviceKind.ReduceWanted, 2, 2), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Equal("'간호2'의 희망 휴무 14일 중 2일을 지우세요(최대 12일).", advice.Text);
        Assert.False(Has(Request(staff, wanted: Wish(2, [.. Enumerable.Range(1, 12).Select(d => d * 2)])), "희망 휴무 초과"));
    }

    [Fact]
    public void WantedOffRightAfterAPreviousMonthNight_SaysToMoveThatOne()
    {
        var staff = new Staff().Add(1, 1, 4).Add(2, 1, 4);
        var carry = new Dictionary<uint, PreviousMonthCarryover> { [2] = new() { StaffMemberId = 2, Last4DaysShifts = ["D", "D", "D", ShiftCodes.Night] } };
        var advice = Only(Request(staff, wanted: Wish(2, 1), carry: carry), "희망 휴무 전날 밤 근무");

        Assert.Equal((PreValidateAdviceKind.ReduceWanted, 2, 1), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Equal("'간호2'의 1일 희망 휴무 1건을 다른 날로 옮기세요.", advice.Text);
    }

    // ── 리더 밤 근무 자리(#41) ────────────────────────────────────

    // 희망 휴무가 아닌 날을 요일 순서와 상관없이 지정한다: 나머지는 모두 희망 휴무로 둔다. 리더(번호 1)의 희망 휴무가 30일 가운데 29일이면 휴무 초과도 함께 뜬다.
    private static ScheduleRequest LeaderWishing(IEnumerable<int> wantedDays, Dictionary<uint, PreviousMonthCarryover>? carry = null) =>
        Request(new Staff().Add(1, 1, 4).Add(2, 1, 4), wanted: Wish(1, [.. wantedDays]), carry: carry);

    private static IEnumerable<int> AllDaysExcept(params int[] free) => Enumerable.Range(1, 30).Except(free);

    [Fact]
    public void LeaderNightRoom_OneWishToMove_NamesTheDay()
    {
        // 첫 묶음 1~3일, 두 번째 묶음 6~8일은 비어 있는데 사이의 5일이 희망 휴무라 근무일이 없다. 5일 하나를 지우면 된다.
        var advice = Only(LeaderWishing(AllDaysExcept(1, 2, 3, 6, 7, 8)), "리더 밤 근무 자리 부족");

        Assert.Equal((PreValidateAdviceKind.ReduceWanted, 1, 1), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Contains("희망 휴무 24일 중 1일을 지우세요(예: 5일)", advice.Text);
    }

    [Fact]
    public void LeaderNightRoom_NeedsThreeWishesRemoved()
    {
        // 비어 있는 곳이 1~3일뿐이면 두 번째 묶음에 3일과 사이의 근무일 1일이 더 필요하다. 달 끝 묶음은 이틀 휴무를 달 밖으로 미룰 수 있어 29~30일(2일)과 사이의 근무일 1일, 3일이면 된다.
        // 그보다 적게는 안 되며, 가장 이른 날부터 센 조합을 예로 든다.
        var advice = Only(LeaderWishing(AllDaysExcept(1, 2, 3)), "리더 밤 근무 자리 부족");

        Assert.Equal(3, advice.Amount);
        Assert.Contains("희망 휴무 27일 중 3일을 지우세요(예: 5, 29, 30일)", advice.Text);
    }

    [Fact]
    public void LeaderNightRoom_CarryoverPushesTheFirstStart_AndTheAdviceCountsFromThatStart()
    {
        // 전월 말 밤 근무 2일 연속이면 4일부터 시작할 수 있다. 4~6일과 9~11일이 비었지만 사이의 8일이 희망 휴무라 근무일이 없다. 8일 하나(7일은 안 된다).
        var carry = new Dictionary<uint, PreviousMonthCarryover> { [1] = new() { StaffMemberId = 1, ConsecutiveNightsAtMonthEnd = 2, Last4DaysShifts = ["D", "D", "N", "N"] } };
        var request = LeaderWishing(AllDaysExcept(4, 5, 6, 9, 10, 11), carry);
        var advice = Only(request, "리더 밤 근무 자리 부족");

        Assert.Equal(1, advice.Amount);
        Assert.Contains("예: 8일", advice.Text);
    }

    private static StaffMemberEntity Leader() => new() { Id = 1, Name = "리더1", Role = NurseRole.Leader, TeamId = 1, MaxConsecutiveDays = 4 };

    [Theory]
    [InlineData(new[] { 1, 2 }, 4, "3, 5, 29, 30")]   // 28일이 희망 휴무: 3일 이하로는 자리가 없는 최소 4일(독립 검색으로 확인)
    [InlineData(new[] { 1, 4 }, 5, "2, 3, 5, 29, 30")] // 4일까지 지워서는 안 되는 경우도 정확한 값이 5일이다
    [InlineData(new int[0], 6, "1, 2, 3, 5, 29, 30")]  // 30일 모두 희망 휴무
    public void LeaderNightRoom_CountsTheExactMinimum_EvenWhenItIsFourOrMore(int[] free, int expected, string example)
    {
        var wished = AllDaysExcept(free).ToHashSet();
        Assert.False(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished));

        var advice = Assert.Single(PreValidateAdvisor.LeaderNightRoom(Leader(), 30, wished, 1));

        Assert.Equal((PreValidateAdviceKind.ReduceWanted, 1, expected), (advice.Kind, advice.Target!.Value, advice.Amount));
        Assert.Equal($"'리더1'의 희망 휴무 {wished.Count}일 중 {expected}일을 지우세요(예: {example}일). 이보다 적게 지우면 밤 근무 자리가 생기지 않습니다.", advice.Text);
        // 예로 든 날을 지우면 자리가 생기고, 하나라도 빼면 생기지 않는다.
        var days = example.Split(", ").Select(int.Parse).ToList();
        Assert.True(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished.Except(days).ToHashSet()));
        Assert.All(days, d => Assert.False(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished.Except(days.Where(x => x != d)).ToHashSet())));
    }

    [Fact]
    public void LeaderNightRoom_FirstStartFromCarryover_ExcludesEarlierBlocks()
    {
        // 1~3일과 6~8일이 비어 있으면 5일 하나만 지우면 되지만, 전월 말 밤 근무 때문에 4일부터만 시작할 수 있으면 그 자리를 쓸 수 없다: 10, 29, 30일 3일이다.
        var wished = AllDaysExcept(1, 2, 3, 6, 7, 8).ToHashSet();
        Assert.True(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished.Except([5]).ToHashSet(), 1));
        Assert.False(InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished, 4));

        var advice = Assert.Single(PreValidateAdvisor.LeaderNightRoom(Leader(), 30, wished, 4));

        Assert.Equal(3, advice.Amount);
        Assert.Contains("(예: 10, 29, 30일)", advice.Text);
    }

    [Fact]
    public void LeaderNightRoom_TheDirectCountEqualsAnIndependentSubsetSearch_OnRandomWishSetsAndCarryoverStarts()
    {
        var random = new Random(41);
        int blocked = 0;
        for (int round = 0; round < 40 && blocked < 14; round++)
        {
            int firstStart = new[] { 1, 2, 3, 4 }[random.Next(4)];
            var free = Enumerable.Range(1, 30).OrderBy(_ => random.Next()).Take(random.Next(2, 5)).ToArray();
            var wished = AllDaysExcept(free).ToHashSet();
            if (InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished, firstStart))
            {
                continue;
            }

            blocked++;
            var advice = Assert.Single(PreValidateAdvisor.LeaderNightRoom(Leader(), 30, wished, firstStart));

            // 독립 검색: 희망 휴무에서 k일을 빼는 모든 경우를 시험해 처음 자리가 생기는 k(5일까지).
            int found = 0;
            for (int k = 1; k <= 5 && found == 0; k++)
            {
                if (Subsets(wished.Order().ToList(), k).Any(removed => InfeasibilityDiagnostics.HasRoomForLeaderNights(30, wished.Except(removed).ToHashSet(), firstStart)))
                {
                    found = k;
                }
            }

            Assert.True(found > 0, $"free={string.Join(",", free)} firstStart={firstStart}");
            Assert.Equal(found, advice.Amount);
        }

        Assert.True(blocked >= 8, $"막힌 경우가 너무 적습니다: {blocked}");
    }

    private static IEnumerable<HashSet<int>> Subsets(List<int> items, int k)
    {
        if (k == 0)
        {
            yield return [];
            yield break;
        }

        for (int i = 0; i <= items.Count - k; i++)
        {
            foreach (var rest in Subsets(items[(i + 1)..], k - 1))
            {
                rest.Add(items[i]);
                yield return rest;
            }
        }
    }

    [Fact]
    public void LeaderNightRoom_ManyLeadersWithManyWishes_StaysExactAndCheap()
    {
        // 리더 8명이 모두 29일 희망 휴무: 조합을 시험하지 않으므로 리더마다 정확한 값이 나온다. 1일만 비면 최소 5일(2, 3, 5, 29, 30일)이다.
        var staff = new Staff().Add(1, 8, 3).Add(2, 1, 4);
        var wanted = Enumerable.Range(1, 8).SelectMany(id => Wish((uint)id, [.. AllDaysExcept(1)])).ToList();
        var issues = InfeasibilityDiagnostics.PreValidateDetailed(Request(staff, wanted: wanted)).Issues.Where(i => i.Text.Contains("리더 밤 근무 자리 부족")).ToList();

        Assert.Equal(8, issues.Count);
        Assert.All(issues, i => Assert.Equal(5, Assert.Single(i.Advice).Amount));
    }

    [Fact]
    public void PreValidate_ForTheEngine_ComputesNoAdvice_ButTheSameSentencesAsTheDetailedCheck()
    {
        var staff = new Staff().Add(1, 1, 2).Add(2, 1, 4);
        var request = Request(staff, wanted: Wish(2, [.. Enumerable.Range(1, 20)]));

        PreValidateAdvisor.Computed = 0;
        var plain = InfeasibilityDiagnostics.PreValidate(request);
        Assert.Equal(0, PreValidateAdvisor.Computed); // 엔진이 부르는 사전 점검은 권고를 계산하지 않는다.
        var withoutAdvice = InfeasibilityDiagnostics.PreValidateDetailed(request, withAdvice: false);
        Assert.Equal(0, PreValidateAdvisor.Computed);
        Assert.All(withoutAdvice.Issues, i => Assert.Empty(i.Advice));

        var detailed = InfeasibilityDiagnostics.PreValidateDetailed(request);
        Assert.True(PreValidateAdvisor.Computed > 0);
        Assert.Contains(detailed.Issues, i => i.Advice.Count > 0);
        Assert.Equal(detailed.Issues.Select(i => i.Text), plain.Issues);
        PreValidateAdvisor.Computed = 0;
        InfeasibilityDiagnostics.TeamStaffing(request); // 직원 화면의 팀 표시도 권고를 쓰지 않는다.
        Assert.Equal(0, PreValidateAdvisor.Computed);
    }

    // ── 휴무 기준 ─────────────────────────────────────────────────

    private static Staff BasisStaff(int teams, int total)
    {
        var staff = new Staff();
        if (teams == 1)
        {
            return staff.Add(1, 1, total - 1);
        }

        int first = total / 2;
        return staff.Add(1, 1, first - 1).Add(2, 1, total - first - 1);
    }

    private static List<(string Kind, int Amount)> BasisAdvice(int month, int teams, int total, bool relax, int limit) =>
        [.. Find(Request(BasisStaff(teams, total), month, teams, relax: relax, limit: limit), "[휴무 기준").Advice.Select(a => (a.Kind, a.Amount))];

    // 월, 팀 수, 직원 수, 완화 허락, 설정의 한도, 예상 권고. 손으로 센 값: 아래 각 줄의 주석.
    public static TheoryData<int, int, int, bool, int, string> BasisCases => new()
    {
        // 2월 한 팀 4명: 부족 16일, M 8회 → 한도 ceil(8 / 4) = 2일. 직원은 ceil(16 / 19) = 1명.
        { 2, 1, 4, false, 1, "enable-relaxation:2,add-staff:1" },
        { 2, 1, 4, false, 2, "enable-relaxation:2,add-staff:1" },
        // 5월 한 팀 5명: 부족 2일은 M 없애기 9회로 메워진다.
        { 5, 1, 5, false, 1, "enable-relaxation:0,add-staff:1" },
        // 5월 두 팀 9명: 부족 15일 → M 9회 뒤 6일, 한도 ceil(6 / 9) = 1일. 직원 ceil(15 / 20) = 1명.
        { 5, 2, 9, false, 1, "enable-relaxation:1,add-staff:1" },
        // 5월 두 팀 8명: 부족 35일 → 한도 ceil(26 / 8) = 4일은 최대(3일) 초과라 완화 권고 없음. 직원 ceil(35 / 20) = 2명.
        { 5, 2, 8, false, 3, "add-staff:2" },
        // 5월 두 팀 6명: 부족 75일 → 직원 ceil(75 / 20) = 4명(floor면 3명).
        { 5, 2, 6, false, 1, "add-staff:4" },
        // 10월 한 팀 4명: 부족 18일 → 한도 ceil(9 / 4) = 3일.
        { 10, 1, 4, false, 1, "enable-relaxation:3,add-staff:1" },
        // 완화를 허락했는데도 부족: 2월 한 팀 4명, 한도 1일이면 남는 4일 → 한도 1 + ceil(4 / 4) = 2일, 직원 ceil(4 / 20) = 1명.
        { 2, 1, 4, true, 1, "raise-off-limit:2,add-staff:1" },
        // 10월 두 팀 8명, 한도 1일: 남는 10일 → 한도 1 + ceil(10 / 8) = 3일, 직원 ceil(10 / 22) = 1명. 한도 2일이면 남는 2일 → 한도 2 + ceil(2 / 8) = 3일.
        { 10, 2, 8, true, 1, "raise-off-limit:3,add-staff:1" },
        { 10, 2, 8, true, 2, "raise-off-limit:3,add-staff:1" },
        // 2월 한 팀 3명, 한도 1일: 남는 24일 → 한도는 1 + 8 = 9일이라 권고 없음. 직원 ceil(24 / 20) = 2명. 한도 2일: 남는 21일 → 직원 ceil(21 / 21) = 1명(딱 맞음).
        { 2, 1, 3, true, 1, "add-staff:2" },
        { 2, 1, 3, true, 2, "add-staff:1" },
        // 한도가 이미 최대(3일)면 직원만: 남는 18일 → ceil(18 / 22) = 1명. 10월 한 팀 3명 한도 1일: 남는 27일 → ceil(27 / 22) = 2명.
        { 2, 1, 3, true, 3, "add-staff:1" },
        { 10, 1, 3, true, 1, "add-staff:2" },
    };

    [Theory]
    [MemberData(nameof(BasisCases))]
    public void OffDayBasis_AdvisesTheSmallestChangeFirst_WithExactAmounts(int month, int teams, int total, bool relax, int limit, string expected)
    {
        var advice = BasisAdvice(month, teams, total, relax, limit);

        Assert.Equal(expected, string.Join(",", advice.Select(a => $"{a.Kind}:{a.Amount}")));
    }

    [Theory]
    [MemberData(nameof(BasisCases))]
    public void OffDayBasis_ApplyingTheAdvice_ClearsTheCheck_AndOneLessDoesNot(int month, int teams, int total, bool relax, int limit, string expected)
    {
        _ = expected;
        const string Title = "[휴무 기준";
        var advice = BasisAdvice(month, teams, total, relax, limit);

        var added = advice.Single(a => a.Kind == PreValidateAdviceKind.AddStaff).Amount;
        Assert.False(Has(Request(BasisStaff(teams, total + added), month, teams, relax: relax, limit: limit), Title));
        Assert.True(Has(Request(BasisStaff(teams, total + added - 1), month, teams, relax: relax, limit: limit), Title));

        if (advice.Where(a => a.Kind == PreValidateAdviceKind.RaiseOffLimit).Select(a => (int?)a.Amount).SingleOrDefault() is { } raise)
        {
            Assert.False(Has(Request(BasisStaff(teams, total), month, teams, relax: true, limit: raise), Title));
            Assert.True(Has(Request(BasisStaff(teams, total), month, teams, relax: true, limit: raise - 1), Title));
        }

        if (advice.Where(a => a.Kind == PreValidateAdviceKind.EnableRelaxation).Select(a => (int?)a.Amount).SingleOrDefault() is { } enable)
        {
            // 켜기만 하면 되는 경우(한도 0 = M 없애기만)도, 한도를 더 늘려야 하는 경우도 그 한도로 켜면 풀린다. 한도를 하나 줄이면 다시 막힌다(M 없애기만으로 되는 경우는 제외).
            Assert.False(Has(Request(BasisStaff(teams, total), month, teams, relax: true, limit: Math.Max(limit, enable)), Title));
            if (enable > limit)
            {
                Assert.True(Has(Request(BasisStaff(teams, total), month, teams, relax: true, limit: enable - 1), Title));
            }
        }
    }

    [Fact]
    public void OffDayBasis_TextsNameCurrentAndRequiredStaff_AndHowToTurnRelaxationOn()
    {
        var advice = Find(Request(BasisStaff(1, 4), 2, 1), "[휴무 기준 미달]").Advice;

        Assert.Equal("'휴무 기준과 연속 근무 한도 완화'를 켜고 설정의 휴무 줄이기 한도를 1일에서 2일 이상으로 늘리세요.", advice[0].Text);
        Assert.Equal("직원을 1명 더 등록하세요(지금 4명, 필요 5명 이상).", advice[1].Text);
    }

    [Fact]
    public void OffDayBasis_RelaxationAllowedButStillShort_SaysItIsAlreadyTried_AndDoesNotAskToTurnItOn()
    {
        var issue = Find(Request(BasisStaff(1, 3), 2, 1, relax: true, limit: 3), "[휴무 기준 완화로도 부족]");

        Assert.Contains("이미 최대(3일)", issue.Text);
        Assert.DoesNotContain(issue.Advice, a => a.Kind is PreValidateAdviceKind.EnableRelaxation or PreValidateAdviceKind.RaiseOffLimit);
    }

    // ── 공통 ──────────────────────────────────────────────────────

    [Fact]
    public void PassingInput_HasNoIssuesAndNoAdvice()
    {
        var (valid, issues) = InfeasibilityDiagnostics.PreValidateDetailed(Request(new Staff().Add(1, 1, 4).Add(2, 1, 4).Add(2, 0, 1)));

        Assert.True(valid);
        Assert.Empty(issues);
    }

    [Fact]
    public void PreValidate_KeepsTheSameSentencesAsTheDetailedChecks()
    {
        var request = Request(new Staff().Add(1, 1, 2).Add(2, 1, 4));

        Assert.Equal(
            InfeasibilityDiagnostics.PreValidateDetailed(request).Issues.Select(i => i.Text),
            InfeasibilityDiagnostics.PreValidate(request).Issues);
    }

    [Fact]
    public void EveryAdviceTextHasNoParticleThatDependsOnTheTeamNameEnding()
    {
        // 팀 이름 뒤에 을/를, 은/는, 이/가, 으로/로를 붙이면 이름에 따라 틀린다. '에'와 '의'만 쓴다.
        var staff = new Staff().Add(1, 1, 2).Add(2, 1, 4);
        var request = Request(staff, wanted: Wish(2, 10));
        request.Teams[0].Name = "응급실";
        foreach (var advice in InfeasibilityDiagnostics.PreValidateDetailed(request).Issues.SelectMany(i => i.Advice))
        {
            Assert.DoesNotMatch("응급실(을|를|은|는|이|가|으로|로)[ ,.]", advice.Text);
        }
    }

    // ── 대화상자 확인 항목 ─────────────────────────────────────────

    [Fact]
    public void DialogCheck_RoutesByAdviceKind_NotByReadingTheTitle()
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[희망 휴무 어쩌고] 설명.", [new("직원을 더 두세요.", PreValidateAdviceKind.TeamMembers, 3, 1)]));

        Assert.Equal((GenerateChoice.GoStaff, "직원으로"), (check.Fix!.Value, check.FixLabel));
    }

    [Fact]
    public void DialogCheck_WantedOffAdvice_GoesToTheWantedOffScreen()
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[리더 밤 근무 자리 부족] 설명.", [new("희망 휴무를 줄이세요.", PreValidateAdviceKind.ReduceWanted, 1, 1)]));

        Assert.Equal((GenerateChoice.GoWantedOff, "희망 휴무로"), (check.Fix!.Value, check.FixLabel));
    }

    [Theory]
    [InlineData(PreValidateAdviceKind.AddStaff)]
    [InlineData(PreValidateAdviceKind.EnterTenure)]
    [InlineData(PreValidateAdviceKind.RaiseMaxConsecutive)]
    [InlineData(PreValidateAdviceKind.RemoveLeader)]
    public void DialogCheck_StaffScreenAdvice_GoesToTheStaffScreen(string kind)
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[무엇] 설명.", [new("직원 화면에서 고치세요.", kind, 1, 1)]));

        Assert.Equal(GenerateChoice.GoStaff, check.Fix);
    }

    [Theory]
    [InlineData(PreValidateAdviceKind.SelectDelegate)]
    [InlineData(PreValidateAdviceKind.EnableRelaxation)]
    [InlineData(PreValidateAdviceKind.RaiseOffLimit)]
    public void DialogCheck_AdviceFixedInTheSameDialogOrSettings_KeepsTheTitleRoutingAndAddsNoButton(string kind)
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[1팀 추가 밤 근무자 없음] 설명.", [new("고르세요.", kind, 1, 2)]));

        Assert.Null(check.Fix);
        Assert.Null(check.FixLabel);
    }

    [Fact]
    public void DialogCheck_CarriesEachAdviceLineSeparately_AndKeepsTheSentenceUntouched()
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[휴무 기준 미달] 설명.", [new("완화를 켜세요.", PreValidateAdviceKind.EnableRelaxation, null, 1), new("직원을 1명 더 등록하세요.", PreValidateAdviceKind.AddStaff, null, 1)]));

        Assert.Equal("설명.", check.Detail);
        Assert.Equal(["완화를 켜세요.", "직원을 1명 더 등록하세요."], check.Advice);
        Assert.Equal(GenerateChoice.GoStaff, check.Fix);
    }

    [Fact]
    public void DialogCheck_WithoutAdvice_KeepsTheExistingTextRouting()
    {
        var check = PreCheckIssue.Describe(new PreValidateIssue("[희망 휴무 겹침] 10일 1팀 희망 휴무가 겹칩니다.", []));

        Assert.Equal(GenerateChoice.GoWantedOff, check.Fix);
        Assert.Empty(check.Advice);
        Assert.False(check.HasAdvice);
    }

    // ── 명령줄 줄 ─────────────────────────────────────────────────

    [Fact]
    public void CliLines_ListEachIssueThenItsAdvice_AndTheDisclaimerOnce()
    {
        var issues = new List<PreValidateIssue>
        {
            new("[1팀 인력 부족] 1팀에는 간호사가 3명 이상 있어야 합니다(현재 2명).", [new("간호사를 1명 더 두세요.", PreValidateAdviceKind.TeamMembers, 1, 1)]),
            new("[희망 휴무 초과] 많습니다.", [new("2일을 지우세요.", PreValidateAdviceKind.ReduceWanted, 2, 2)]),
        };

        Assert.Equal([
            "  - [1팀 인력 부족] 1팀에는 간호사가 3명 이상 있어야 합니다(현재 2명).",
            "      권고: 간호사를 1명 더 두세요.",
            "  - [희망 휴무 초과] 많습니다.",
            "      권고: 2일을 지우세요.",
            PreCheckTexts.AdviceDisclaimer,
        ], PreCheckTexts.CliLines(issues));
    }

    [Fact]
    public void CliLines_WithoutAdvice_AddNoDisclaimer() =>
        Assert.Equal(["  - [희망 휴무 초과] 많습니다."], PreCheckTexts.CliLines([new("[희망 휴무 초과] 많습니다.", [])]));
}
