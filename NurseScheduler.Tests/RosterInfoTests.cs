using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>저장된 근무표의 부가 정보, 직원 정보 지문, 확인 필요 목록의 계산을 확인한다. 화면과 솔버는 쓰지 않는다.</summary>
public class RosterInfoTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"roster_info_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public RosterInfoTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "info.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static StaffMemberEntity Nurse(uint id, string name, NurseRole role = NurseRole.General, int team = 1, int? last = null) =>
        new() { Id = id, Name = name, Role = role, TeamId = team, LastWorkMonth = last };

    private static readonly TeamEntity[] Teams = [new() { Id = 1, Name = "1팀" }, new() { Id = 2, Name = "2팀" }];

    private static Dictionary<int, string> Days(string code) => Enumerable.Range(1, 31).ToDictionary(d => d, _ => code);

    // ---- 저장 --------------------------------------------------------------------------------------------------

    [Fact]
    public void InfoIsWrittenWithTheRoster_AndReplacedWithIt()
    {
        var id = _db.GetAllStaff()[0].Id;
        var roster = new Dictionary<uint, Dictionary<int, string>> { [id] = Days(ShiftCodes.Day) };

        _db.ReplaceSavedSchedule(Year, Month, roster, new SavedRosterInfoEntity
        {
            MadeOn = "2026-12-25",
            Origin = RosterOrigin.Generated,
            StopReason = ScheduleStopReason.Balanced,
            Fingerprint = "abc",
        });
        var first = _db.GetSavedRosterInfo(Year, Month);
        Assert.NotNull(first);
        Assert.Equal((Year, Month, "2026-12-25", RosterOrigin.Generated, ScheduleStopReason.Balanced, "abc"),
            (first.Year, first.Month, first.MadeOn, first.Origin, first.StopReason, first.Fingerprint));

        _db.ReplaceSavedSchedule(Year, Month, roster, new SavedRosterInfoEntity { MadeOn = "2026-12-26", Origin = RosterOrigin.Imported, Fingerprint = "def" });
        var second = _db.GetSavedRosterInfo(Year, Month);
        Assert.Equal((RosterOrigin.Imported, ScheduleStopReason.None, "def"), (second!.Origin, second.StopReason, second.Fingerprint));
        Assert.Null(_db.GetSavedRosterInfo(Year, Month + 1));
    }

    [Fact]
    public void ARosterSavedWithoutInfo_HasNoInfoAndTheOldRecordIsNotKept()
    {
        var id = _db.GetAllStaff()[0].Id;
        var roster = new Dictionary<uint, Dictionary<int, string>> { [id] = Days(ShiftCodes.Day) };
        _db.ReplaceSavedSchedule(Year, Month, roster, new SavedRosterInfoEntity { MadeOn = "2026-12-25", Fingerprint = "abc" });

        _db.ReplaceSavedSchedule(Year, Month, roster);

        Assert.True(_db.HasSavedSchedule(Year, Month));
        Assert.Null(_db.GetSavedRosterInfo(Year, Month));
    }

    [Fact]
    public void WhenSavingFails_NeitherTheRosterNorItsInfoChanges()
    {
        var id = _db.GetAllStaff()[0].Id;
        var roster = new Dictionary<uint, Dictionary<int, string>> { [id] = Days(ShiftCodes.Day) };
        _db.ReplaceSavedSchedule(Year, Month, roster, new SavedRosterInfoEntity { MadeOn = "2026-12-25", Fingerprint = "old" });

        // 같은 직원·날짜 칸을 널 값으로 넣어 도중에 실패하게 한다.
        var broken = new Dictionary<uint, Dictionary<int, string>> { [id] = new() { [1] = null! } };
        Assert.ThrowsAny<Exception>(() => _db.ReplaceSavedSchedule(Year, Month, broken, new SavedRosterInfoEntity { MadeOn = "2026-12-26", Fingerprint = "new" }));

        Assert.Equal("old", _db.GetSavedRosterInfo(Year, Month)!.Fingerprint);
        Assert.Equal(31, _db.GetSavedSchedule(Year, Month).Count);
    }

    // ---- 지문 --------------------------------------------------------------------------------------------------

    [Fact]
    public void Fingerprint_ChangesWithRulesRelevantFields_NotWithNames()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "가", NurseRole.Leader), Nurse(2, "나") };
        string before = RosterFingerprint.Compute(Year, Month, staff, Teams);

        Assert.StartsWith("v2:", before);
        Assert.Equal(3 + 16, before.Length);
        Assert.Equal(before, RosterFingerprint.Compute(Year, Month, [Nurse(2, "나"), Nurse(1, "가", NurseRole.Leader)], Teams)); // 순서와 상관없다
        Assert.Equal(before, RosterFingerprint.Compute(Year, Month, [Nurse(1, "다른 이름", NurseRole.Leader), Nurse(2, "나")], [new() { Id = 1, Name = "새 이름" }, Teams[1]]));
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, [Nurse(1, "가", NurseRole.General), Nurse(2, "나")], Teams));
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, [Nurse(1, "가", NurseRole.Leader, team: 2), Nurse(2, "나")], Teams));
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, [Nurse(1, "가", NurseRole.Leader), Nurse(2, "나"), Nurse(3, "다")], Teams));
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, staff, [Teams[0]]));
        var shorter = Nurse(2, "나");
        shorter.MaxConsecutiveDays = 3;
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, [staff[0], shorter], Teams));
        var tenured = Nurse(2, "나");
        tenured.TenureMonths = 12;
        string withTenure = RosterFingerprint.Compute(Year, Month, [staff[0], tenured], Teams);
        Assert.NotEqual(before, withTenure); // 근속 월수가 있는지는 순위에 들어간다.
    }

    private static StaffMemberEntity WithTenure(uint id, int? tenure, int team = 1)
    {
        var member = Nurse(id, $"직원{id}", team: team);
        member.TenureMonths = tenure;
        return member;
    }

    [Fact]
    public void Fingerprint_FollowsTheTenureOrderInATeam_NotTheRawMonths()
    {
        var leader = Nurse(1, "가", NurseRole.Leader);
        string Fingerprint(params StaffMemberEntity[] members) => RosterFingerprint.Compute(Year, Month, [leader, .. members], Teams);
        string before = Fingerprint(WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, 20));

        Assert.Equal(before, Fingerprint(WithTenure(2, 11), WithTenure(3, 21), WithTenure(4, 21))); // 모두 한 달씩 늘었다.
        Assert.Equal(before, Fingerprint(WithTenure(2, 1), WithTenure(3, 90), WithTenure(4, 90))); // 순서가 같으면 값이 달라도 같다.
        Assert.NotEqual(before, Fingerprint(WithTenure(2, 25), WithTenure(3, 20), WithTenure(4, 20))); // 순서가 뒤집혔다.
        Assert.NotEqual(before, Fingerprint(WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, 21))); // 같던 둘이 갈렸다.
        Assert.NotEqual(before, Fingerprint(WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, null))); // 근속 월수가 없어졌다.

        // 다른 팀의 근속과는 견주지 않는다.
        string twoTeams = Fingerprint(WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, 5, team: 2));
        Assert.Equal(twoTeams, Fingerprint(WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, 500, team: 2)));

        // 리더의 근속은 순서에 들어가지 않는다.
        var tenuredLeader = Nurse(1, "가", NurseRole.Leader);
        tenuredLeader.TenureMonths = 300;
        Assert.Equal(before, RosterFingerprint.Compute(Year, Month, [tenuredLeader, WithTenure(2, 10), WithTenure(3, 20), WithTenure(4, 20)], Teams));
    }

    [Fact]
    public void Matches_AfterEveryoneGainsAMonthOfTenure_StillMatches()
    {
        var members = new List<StaffMemberEntity> { Nurse(1, "가", NurseRole.Leader), WithTenure(2, 10), WithTenure(3, 20) };
        string saved = RosterFingerprint.Compute(Year, Month, members, Teams);
        foreach (var m in members) m.TenureMonths = m.TenureMonths is { } t ? t + 1 : null;
        Assert.True(RosterFingerprint.Matches(saved, Year, Month, members, Teams));
        members[1].TenureMonths = 40; // 순서가 뒤집혔다.
        Assert.False(RosterFingerprint.Matches(saved, Year, Month, members, Teams));
    }

    // 2.0.0이 쓰던 지문 식(접두사와 근속 월수 없음). 업그레이드한 앱이 저장된 근무표를 바뀐 것으로 보지 않는지 이 식으로 만든 지문으로 확인한다.
    private static string FingerprintOf200(IEnumerable<StaffMemberEntity> staff, IEnumerable<TeamEntity> teams)
    {
        var text = new System.Text.StringBuilder();
        foreach (var s in StaffRoster.WorkingIn(staff, Year, Month).OrderBy(s => s.Id))
        {
            text.Append('s').Append(s.Id).Append(':').Append((int)s.Role).Append(':').Append(s.TeamId).Append(':').Append(s.MaxConsecutiveDays).Append(';');
        }

        foreach (var t in teams.OrderBy(t => t.Id))
        {
            text.Append('t').Append(t.Id).Append(';');
        }

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())), 0, 8);
    }

    [Fact]
    public void Fingerprint200_StillMatches_AlsoAfterTenureWasEntered_ButNotAfterOtherChanges()
    {
        var (staff, roster) = Base();
        var old = new SavedRosterInfoEntity { Fingerprint = FingerprintOf200(staff, Teams) };
        Assert.Equal(16, old.Fingerprint.Length);

        // 업그레이드만 한 상태: 저장된 달은 정보가 바뀐 것으로 보이지 않는다.
        Assert.True(RosterFingerprint.Matches(old.Fingerprint, Year, Month, staff, Teams));
        Assert.Empty(Find(staff, roster, info: old));

        // 그 뒤 근속 월수를 입력해도, 근속 월수 없이 만든 근무표라 바뀐 것으로 보이지 않는다.
        staff[0].TenureMonths = 36;
        staff[1].TenureMonths = 12;
        Assert.Empty(Find(staff, roster, info: old));

        // 그 밖의 정보가 바뀌면 옛 지문으로도 알아챈다.
        staff[1].Role = NurseRole.Newbie;
        Assert.Equal(RosterIssueFinder.InfoChangedText, Assert.Single(Find(staff, roster, info: old)).Text);
    }

    [Fact]
    public void Fingerprint2_ReportsAChangedTenureOrder_ButNotAMonthlyIncrease()
    {
        var (staff, roster) = Base();
        staff[0].TenureMonths = 36;
        staff[1].TenureMonths = 12;
        var info = InfoFor(staff);
        Assert.Empty(Find(staff, roster, info: info));

        staff[0].TenureMonths = 37; // 달마다 모두 한 달씩 늘어난다.
        staff[1].TenureMonths = 13;
        Assert.Empty(Find(staff, roster, info: info));

        staff[1].TenureMonths = 40; // 순서가 뒤집혔다.
        Assert.Equal(RosterIssueFinder.InfoChangedText, Assert.Single(Find(staff, roster, info: info)).Text);

        staff[1].TenureMonths = null; // 입력을 지운 것도 바뀐 것이다.
        Assert.Equal(RosterIssueFinder.InfoChangedText, Assert.Single(Find(staff, roster, info: info)).Text);
    }

    [Fact]
    public void Fingerprint_IgnoresStaffWhoDoNotWorkThatMonth()
    {
        var working = new List<StaffMemberEntity> { Nurse(1, "가") };
        string before = RosterFingerprint.Compute(Year, Month, working, Teams);

        Assert.Equal(before, RosterFingerprint.Compute(Year, Month, [.. working, Nurse(9, "퇴사", last: 202604)], Teams));
        Assert.NotEqual(before, RosterFingerprint.Compute(Year, Month, [Nurse(1, "가", last: 202604)], Teams));
    }

    // ---- 확인 필요 목록 ----------------------------------------------------------------------------------------

    private static (List<StaffMemberEntity> Staff, Dictionary<uint, Dictionary<int, string>> Roster) Base()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "가"), Nurse(2, "나") };
        return (staff, staff.ToDictionary(s => s.Id, _ => Days(ShiftCodes.Off)));
    }

    private static SavedRosterInfoEntity InfoFor(List<StaffMemberEntity> staff) => new() { Fingerprint = RosterFingerprint.Compute(Year, Month, staff, Teams) };

    private static List<RosterIssue> Find(List<StaffMemberEntity> staff, Dictionary<uint, Dictionary<int, string>> roster,
        IEnumerable<WantedOffEntity>? wanted = null, IEnumerable<ValidationWarning>? warnings = null, SavedRosterInfoEntity? info = null) =>
        RosterIssueFinder.Find(Year, Month, staff, Teams, roster, wanted?.ToList() ?? [], warnings?.ToList() ?? [], info);

    [Fact]
    public void ACleanRoster_HasNoIssues()
    {
        var (staff, roster) = Base();
        Assert.Empty(Find(staff, roster, info: InfoFor(staff)));
    }

    [Fact]
    public void WantedOffOnAWorkingDay_IsOneIssue_AlsoWhenTheValidatorReportsIt()
    {
        var (staff, roster) = Base();
        roster[1][8] = ShiftCodes.Evening;
        var wanted = new[] { new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = Month, Day = 8 } };
        var warning = Assert.Single(RosterValidator.ValidateRoster(Year, Month, staff, roster, RosterRuleSet.Current, wanted, teamList: Teams), w => w.RuleName == RosterValidator.WantedOffRule);
        Assert.True(warning.IsHardViolation);

        Assert.Single(Find(staff, roster, wanted, [warning], InfoFor(staff)));
    }

    [Fact]
    public void WantedOffEnteredAfterwards_IsListedWhenTheRosterWorksThatDay_AndNotWhenItRests()
    {
        var (staff, roster) = Base();
        roster[1][8] = ShiftCodes.Evening;
        var wanted = new[] { new WantedOffEntity { StaffMemberId = 1, Year = Year, Month = Month, Day = 8 }, new WantedOffEntity { StaffMemberId = 2, Year = Year, Month = Month, Day = 9 } };

        var issue = Assert.Single(Find(staff, roster, wanted, info: InfoFor(staff)));

        Assert.Equal((1u, "가", 8, "희망 휴무인데 E 근무"), (issue.StaffId!.Value, issue.Name, issue.Day, issue.Text));
    }

    [Fact]
    public void ValidatorHardViolationsAreCarried_AndSoftOnesAreNot()
    {
        var (staff, roster) = Base();
        var warnings = new[]
        {
            new ValidationWarning { StaffMemberId = 1, StaffName = "가", Day = 3, RuleName = "r", Message = "하드", IsHardViolation = true },
            new ValidationWarning { StaffMemberId = 2, StaffName = "나", Day = 4, RuleName = "r", Message = "소프트", IsHardViolation = false },
            new ValidationWarning { RuleName = "r", Day = 5, Message = "날짜만", IsHardViolation = true },
        };

        var issues = Find(staff, roster, warnings: warnings, info: InfoFor(staff));

        Assert.Equal(["하드", "날짜만"], issues.Select(i => i.Text));
        Assert.Equal("근무표", issues[1].Name);
        Assert.Null(issues[1].StaffId);
    }

    [Fact]
    public void AStaffMemberAddedAfterwards_HasNoRow_AndIsListedAsAPersonWithoutADay()
    {
        var (staff, roster) = Base();
        var info = InfoFor(staff);
        staff.Add(Nurse(3, "새 직원"));

        var issue = Assert.Single(Find(staff, roster, info: info)); // 지문이 달라졌어도 이름으로 알렸으므로 "정보가 바뀌었습니다"는 더하지 않는다.

        Assert.Equal((3u, null, RosterIssueFinder.AddedLaterText), (issue.StaffId!.Value, issue.Day, issue.Text));
    }

    [Fact]
    public void AStaffMemberWhoRetiredBeforeTheMonth_IsCarriedFromTheValidator_NotListedTwice()
    {
        var (staff, roster) = Base();
        var info = InfoFor(staff);
        staff[1].LastWorkMonth = 202604;
        var warnings = new[] { new ValidationWarning { StaffMemberId = 2, StaffName = "나", RuleName = RosterValidator.RetiredStaffRule, Message = "퇴사", IsHardViolation = true } };

        var issue = Assert.Single(Find(staff, roster, warnings: warnings, info: info));

        Assert.Equal("퇴사", issue.Text);
    }

    [Fact]
    public void ChangedStaffData_IsDecidedFromTheStoredFingerprint_AndOnlyWhenNothingElseExplainsIt()
    {
        var (staff, roster) = Base();
        var info = InfoFor(staff);
        staff[1].Role = NurseRole.Newbie;

        var issue = Assert.Single(Find(staff, roster, info: info));
        Assert.Equal((null, "직원 정보", RosterIssueFinder.InfoChangedText), (issue.StaffId, issue.Name, issue.Text));

        // 같은 직원 정보로 지문을 새로 쓰면 사라진다.
        Assert.Empty(Find(staff, roster, info: InfoFor(staff)));
        // 이름만 바뀐 것은 알리지 않는다.
        staff[1].Role = NurseRole.General;
        staff[1].Name = "바뀐 이름";
        Assert.Empty(Find(staff, roster, info: info));
    }

    [Fact]
    public void WithoutAStoredRecord_NothingIsClaimedAboutChangedData()
    {
        var (staff, roster) = Base();
        staff[1].Role = NurseRole.Newbie;

        Assert.Empty(Find(staff, roster, info: null));
    }

    [Fact]
    public void AChangedTeamList_IsReportedAsChangedInformation()
    {
        var (staff, roster) = Base();
        var info = InfoFor(staff);

        var issues = RosterIssueFinder.Find(Year, Month, staff, [Teams[0]], roster, [], [], info);

        Assert.Equal(RosterIssueFinder.InfoChangedText, Assert.Single(issues).Text);
    }

    // ---- 근무 횟수 차이 ----------------------------------------------------------------------------------------

    [Fact]
    public void MaxSpread_IsTheLargestDifferenceInsideAComparisonGroup()
    {
        var staff = new List<StaffMemberEntity> { Nurse(1, "가"), Nurse(2, "나"), Nurse(3, "다", NurseRole.Leader) };
        var roster = new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = Days(ShiftCodes.Off),
            [2] = Days(ShiftCodes.Off),
            [3] = Days(ShiftCodes.Off),
        };
        Assert.Equal(0, RosterIssueFinder.MaxSpread(Year, Month, staff, Teams, roster));

        for (int d = 1; d <= 6; d++)
        {
            roster[1][d] = ShiftCodes.Day; // 같은 팀의 일반 직원끼리 낮 근무가 6회 차이
        }

        for (int d = 1; d <= 9; d++)
        {
            roster[3][d] = ShiftCodes.Day; // 리더는 혼자라 비교 대상이 아니다
        }

        Assert.Equal(6, RosterIssueFinder.MaxSpread(Year, Month, staff, Teams, roster));
    }
}
