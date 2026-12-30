using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>팀 추가, 이름 바꾸기, 지우기를 한 번에 저장하는 <c>DatabaseService.SaveTeams</c>와 직원 화면의 팀 인원 점검.</summary>
public class TeamSaveTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_team_save_{Guid.NewGuid():N}.db");
    private readonly DatabaseService _db;

    public TeamSaveTests()
    {
        _db = new DatabaseService(_path);
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private List<(int Id, string Name, bool Deleted)> Teams() => [.. _db.GetTeams().Select(t => (t.Id, t.Name, t.IsDeleted))];

    private void AddPeople(int teamId, int count, bool retired = false)
    {
        for (int i = 0; i < count; i++)
        {
            var member = new StaffMemberEntity { Name = $"직원{teamId}-{i}", TeamId = teamId };
            Assert.Null(_db.AddStaff(member));
            if (retired)
            {
                Assert.Null(_db.RetireStaff(member.Id, 2026, 3));
            }
        }
    }

    [Fact]
    public void SavingTheSameTeams_ChangesNothing()
    {
        Assert.Null(_db.SaveTeams([new(1, "1팀"), new(2, "2팀")]));

        Assert.Equal([(1, "1팀", false), (2, "2팀", false)], Teams());
    }

    [Fact]
    public void AddingRenamingAndDeletingTogether_AreAllSaved()
    {
        Assert.Null(_db.SaveTeams([new(2, "외과"), new(null, "내과")]));

        var teams = Teams();
        Assert.Equal(["외과", "내과"], teams.Where(t => !t.Deleted).Select(t => t.Name));
        Assert.DoesNotContain(teams, t => t.Id == 1); // 아무도 속한 적 없는 팀은 기록까지 지운다.
    }

    [Fact]
    public void TwoTeamsCanSwapNamesInOneSave()
    {
        AddPeople(1, 2);

        Assert.Null(_db.SaveTeams([new(1, "2팀"), new(2, "1팀")]));

        Assert.Equal([(1, "2팀", false), (2, "1팀", false)], Teams());
        Assert.All(_db.GetAllStaff(), s => Assert.Equal("2팀", s.TeamDisplayName)); // 직원은 번호로 따라간다.
    }

    [Fact]
    public void ANewTeamCanTakeTheNameOfATeamDeletedInTheSameSave()
    {
        Assert.Null(_db.SaveTeams([new(2, "2팀"), new(null, "1팀")]));

        Assert.Equal(["2팀", "1팀"], Teams().Where(t => !t.Deleted).Select(t => t.Name));
    }

    [Fact]
    public void ANewTeamCanTakeTheNameOfATeamKeptForRetiredPeople()
    {
        AddPeople(1, 1, retired: true);
        var retired = Assert.Single(_db.GetAllStaff());
        _db.ReplaceSavedSchedule(2026, 3, new() { [retired.Id] = new() { [2] = ShiftCodes.Day } });
        _db.SetWantedOff(retired.Id, 2026, 3, 3);

        Assert.Null(_db.SaveTeams([new(2, "2팀"), new(null, "1팀")]));

        var teams = Teams();
        Assert.Contains((1, "1팀", true), teams);
        Assert.Equal(2, teams.Count(t => t.Name == "1팀"));
        Assert.True(_db.IsKeptWhenDeleted(1));
        Assert.Equal(1, Assert.Single(_db.GetAllStaff()).TeamId);
        Assert.Equal(retired.Id, Assert.Single(_db.GetSavedSchedule(2026, 3)).StaffMemberId);
        Assert.Equal(retired.Id, Assert.Single(_db.GetWantedOffs(2026, 3)).StaffMemberId);
    }

    [Fact]
    public void ATeamWithOnlyRetiredPeopleIsKeptAsDeleted_AndOneWithNobodyIsRemoved()
    {
        AddPeople(1, 2, retired: true);
        Assert.Null(_db.SaveTeams([new(null, "3팀")])); // 1팀과 2팀을 모두 지운다.

        var teams = Teams();
        Assert.Contains((1, "1팀", true), teams);
        Assert.DoesNotContain(teams, t => t.Id == 2);
        Assert.Contains((3, "3팀", false), teams);
    }

    [Fact]
    public void ATeamWithActivePeopleCannotBeDeleted_AndNothingElseIsSaved()
    {
        AddPeople(1, 1);
        var before = Teams();

        var error = _db.SaveTeams([new(2, "고친 이름"), new(null, "새 팀")]); // 재직 직원이 있는 1팀이 목록에 없다.

        Assert.Equal(TeamErrors.HasStaffCode, error?.Code);
        Assert.Equal(before, Teams());
    }

    [Fact]
    public void TheLastTeamCannotBeDeleted()
    {
        var error = _db.SaveTeams([]);

        Assert.Equal(TeamErrors.LastTeamCode, error?.Code);
        Assert.Equal([(1, "1팀", false), (2, "2팀", false)], Teams());
    }

    [Fact]
    public void ABadNameAnywhereSavesNothing()
    {
        string tooLong = new('가', TeamEntity.MaxNameLength + 1);
        foreach (var (name, code) in new[] { ("  ", TeamErrors.NameMissingCode), (tooLong, TeamErrors.NameTooLongCode), ("줄\n바꿈", TeamErrors.NameInvalidCode) })
        {
            var error = _db.SaveTeams([new(1, "고친 이름"), new(null, name)]);

            Assert.Equal(code, error?.Code);
            Assert.Equal([(1, "1팀", false), (2, "2팀", false)], Teams());
        }
    }

    [Theory]
    [InlineData("내과", "내과")]
    [InlineData("내과", " 내과 ")]
    [InlineData("Ward", "ward")]
    public void TwoTeamsWithTheSameNameAfterTheSaveAreRefused(string first, string second)
    {
        var error = _db.SaveTeams([new(1, first), new(2, second)]);

        Assert.Equal(TeamErrors.NameTakenCode, error?.Code);
        Assert.Equal([(1, "1팀", false), (2, "2팀", false)], Teams());
    }

    [Fact]
    public void AnUnknownOrRepeatedOrDeletedTeamNumberIsRefused()
    {
        AddPeople(1, 1, retired: true);
        Assert.Null(_db.SaveTeams([new(2, "2팀"), new(null, "3팀")])); // 1팀은 지운 팀으로 남는다.
        var before = Teams();

        foreach (var edits in new List<TeamEdit>[]
        {
            [new(9, "없는 팀"), new(2, "2팀")],
            [new(2, "2팀"), new(2, "또 2팀")],
            [new(1, "지운 팀"), new(2, "2팀")],
        })
        {
            Assert.Equal(TeamErrors.NotFoundCode, _db.SaveTeams(edits)?.Code);
            Assert.Equal(before, Teams());
        }
    }

    [Fact]
    public void WhenTheStoreRefusesInTheMiddle_NothingChanges()
    {
        AddPeople(1, 1, retired: true);
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER refuse_new_team BEFORE INSERT ON TeamEntity WHEN NEW.Name = '거부' BEGIN SELECT RAISE(ABORT, 'refused'); END");
        }

        var before = Teams();
        var error = _db.SaveTeams([new(2, "고친 이름"), new(null, "거부")]); // 1팀 지우기와 2팀 이름 바꾸기가 먼저 쓰인 뒤 새 팀에서 거부된다.

        Assert.Equal(TeamErrors.SaveFailedCode, error?.Code);
        Assert.NotNull(error!.Cause);
        Assert.Equal(before, Teams());
    }

    // ---- 직원 화면의 팀 인원 점검 ----

    private static ScheduleRequest Request(IEnumerable<StaffMemberEntity> staff, IEnumerable<TeamEntity> teams) =>
        new() { Year = 2026, Month = 5, StaffMembers = [.. staff], Teams = [.. teams] };

    private static List<StaffMemberEntity> People(int teamId, int leaders, int others) =>
        [.. Enumerable.Range(0, leaders + others).Select(i => new StaffMemberEntity
        {
            Id = (uint)(teamId * 100 + i), Name = $"직원{teamId}-{i}", TeamId = teamId, Role = i < leaders ? NurseRole.Leader : NurseRole.General,
        })];

    [Fact]
    public void TeamStaffing_NamesTheTeamsThatHaveTooFewPeople()
    {
        var teams = new[] { new TeamEntity { Id = 1, Name = "내과" }, new TeamEntity { Id = 2, Name = "외과" }, new TeamEntity { Id = 3, Name = "소아과" } };
        var staff = People(1, 1, 5).Concat(People(2, 1, 1));

        var issues = InfeasibilityDiagnostics.TeamStaffing(Request(staff, teams));

        Assert.Equal([(2, "인력 부족"), (3, "인력 부족")], issues.Select(i => (i.TeamId, i.Title)));
        Assert.Contains("[외과 인력 부족]", issues[0].Text);
    }

    [Fact]
    public void TeamStaffing_ATeamOfOnlyLeadersHasNoOneForTheEveningShift()
    {
        var teams = new[] { new TeamEntity { Id = 1, Name = "내과" } };

        var issues = InfeasibilityDiagnostics.TeamStaffing(Request(People(1, 4, 0), teams));

        Assert.Contains(issues, i => i.Title == "역할 구성");
    }

    [Fact]
    public void TeamStaffing_ATeamWithTooFewNonLeadersForTheNightCapIsFlagged_AndOnlyBelowTheNeededCount()
    {
        var teams = new[] { new TeamEntity { Id = 1, Name = "내과" }, new TeamEntity { Id = 2, Name = "외과" }, new TeamEntity { Id = 3, Name = "소아과" } };

        // 5월(31일): 리더 1명이 4회, 남은 27회는 한 사람이 7회까지라 리더가 아닌 직원이 4명 필요하다. 리더 둘이면 23회라 마찬가지로 4명이다.
        var staff = People(1, 1, 3).Concat(People(2, 1, 4)).Concat(People(3, 2, 3));
        var issues = InfeasibilityDiagnostics.TeamStaffing(Request(staff, teams));

        Assert.Equal([1, 3], issues.Where(i => i.Title == InfeasibilityDiagnostics.NightStaffShortTitle).Select(i => i.TeamId));
        var first = issues.Single(i => i.TeamId == 1 && i.Title == "밤 근무 인원 부족");
        Assert.StartsWith("[내과 밤 근무 인원 부족]", first.Text);
        Assert.Contains("4명 이상", first.Text);
        Assert.Contains("현재 3명", first.Text);
        Assert.DoesNotContain(issues, i => i.TeamId == 2 && i.Title == "밤 근무 인원 부족");

        // 사전 점검도 같은 문장을 쓴다.
        var request = Request(People(1, 1, 3), teams.Take(1));
        request.LeaderNightDelegates = request.StaffMembers.Where(m => m.Role != NurseRole.Leader).Select(m => m.Id).ToHashSet();
        var (valid, texts) = InfeasibilityDiagnostics.PreValidate(request);
        Assert.False(valid);
        Assert.Contains(first.Text, texts);
    }

    [Fact]
    public void PreValidate_StillReportsTheSameTeamSentencesAsTeamStaffing()
    {
        var teams = new[] { new TeamEntity { Id = 1, Name = "내과" }, new TeamEntity { Id = 2, Name = "외과" } };
        var request = Request(People(1, 1, 5).Concat(People(2, 0, 2)), teams);

        var (valid, texts) = InfeasibilityDiagnostics.PreValidate(request);

        Assert.False(valid);
        foreach (var issue in InfeasibilityDiagnostics.TeamStaffing(request))
        {
            Assert.Contains(issue.Text, texts);
        }
    }
}
