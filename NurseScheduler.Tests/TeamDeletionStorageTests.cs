using System;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>재직 중인 직원이 없는 팀을 지우는 규칙과, 지운 팀의 기록이 지난 근무표를 위해 남고 사라지는 때.</summary>
public class TeamDeletionStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_team_deletion_{Guid.NewGuid():N}.db");
    private readonly DatabaseService _db;

    public TeamDeletionStorageTests() => _db = TestRosters.OpenWithStaff(_path);

    public void Dispose()
    {
        _db.Dispose();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // 새 팀 "내과"를 만들고 직원 둘을 넣는다. 번호는 3이다.
    private TeamEntity AddTeamWithStaff(string name = "내과", int staffCount = 2)
    {
        Assert.Null(_db.AddTeam(name));
        var team = _db.GetTeams().Last();
        for (int i = 0; i < staffCount; i++)
        {
            Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = $"{name}직원{i}", Role = NurseRole.General, TeamId = team.Id }));
        }

        return team;
    }

    private void RetireAll(int teamId, int year = 2026, int month = 3)
    {
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == teamId))
        {
            Assert.Null(_db.RetireStaff(member.Id, year, month));
        }
    }

    private TeamEntity Team(int id) => _db.GetTeams().Single(t => t.Id == id);

    [Fact]
    public void DeleteTeam_WhereEveryoneRetired_KeepsTheRecordMarkedAsDeleted()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.True(_db.IsKeptWhenDeleted(team.Id));

        Assert.Null(_db.DeleteTeam(team.Id));

        Assert.True(Team(team.Id).IsDeleted);
        Assert.Equal("내과", Team(team.Id).Name);
        Assert.Equal(2, _db.GetAllStaff().Count(s => s.TeamId == team.Id && s.TeamDisplayName == "내과")); // 지난 근무표가 이름을 그대로 보여 준다.
        Assert.False(Team(1).IsDeleted);
    }

    [Fact]
    public void DeleteTeam_NobodyEverBelonged_RemovesTheRecord()
    {
        Assert.Null(_db.AddTeam("내과"));
        var team = _db.GetTeams().Last();
        Assert.False(_db.IsKeptWhenDeleted(team.Id));

        Assert.Null(_db.DeleteTeam(team.Id));

        Assert.DoesNotContain(_db.GetTeams(), t => t.Id == team.Id);
    }

    [Fact]
    public void DeleteTeam_WithOneActivePersonLeft_IsRefusedAndCountsOnlyTheActive()
    {
        var team = AddTeamWithStaff(staffCount: 3);
        var members = _db.GetAllStaff().Where(s => s.TeamId == team.Id).ToList();
        Assert.Null(_db.RetireStaff(members[0].Id, 2026, 3));

        var refused = _db.DeleteTeam(team.Id)!;

        Assert.Equal(TeamErrors.HasStaffCode, refused.Code);
        Assert.Equal(2, refused.Screen["staffCount"]);
        Assert.False(Team(team.Id).IsDeleted);

        Assert.Null(_db.RetireStaff(members[1].Id, 2026, 3));
        Assert.Equal(1, _db.DeleteTeam(team.Id)!.Screen["staffCount"]);
    }

    [Fact]
    public void DeleteTeam_TheLastRemainingTeamStaysEvenWhenOthersAreDeleted()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id)); // 1팀, 2팀, 지운 팀
        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == 2))
        {
            member.TeamId = 1;
            Assert.Null(_db.UpdateStaff(member));
        }

        Assert.Null(_db.DeleteTeam(2));

        var refused = _db.DeleteTeam(1)!; // 지운 팀은 세지 않으므로 1팀이 마지막 팀이다.
        Assert.Equal(TeamErrors.LastTeamCode, refused.Code);
        Assert.False(Team(1).IsDeleted);
    }

    [Fact]
    public void ADeletedTeam_CannotBeDeletedOrRenamedAgain()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));

        Assert.Equal(TeamErrors.NotFoundCode, _db.DeleteTeam(team.Id)!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, _db.RenameTeam(team.Id, "새이름")!.Code);
        Assert.Equal("내과", Team(team.Id).Name);
    }

    [Fact]
    public void NobodyCanBeAddedToOrMovedIntoADeletedTeam()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var active = _db.GetAllStaff().First(s => s.TeamId == 1);
        var retiredElsewhere = _db.GetAllStaff().First(s => s.TeamId == 2);
        Assert.Null(_db.RetireStaff(retiredElsewhere.Id, 2026, 3));
        int staffBefore = _db.GetAllStaff().Count;

        var added = _db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "새직원", Role = NurseRole.General, TeamId = team.Id });
        active.TeamId = team.Id;
        var movedActive = _db.UpdateStaff(active);
        retiredElsewhere.TeamId = team.Id;
        var movedRetired = _db.UpdateStaff(retiredElsewhere);

        Assert.Equal(TeamErrors.NotFoundCode, added!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, movedActive!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, movedRetired!.Code);
        Assert.Equal(staffBefore, _db.GetAllStaff().Count);
        Assert.Equal(1, _db.GetAllStaff().Single(s => s.Id == active.Id).TeamId);
        Assert.Equal(2, _db.GetAllStaff().Single(s => s.Id == retiredElsewhere.Id).TeamId);
    }

    [Fact]
    public void EditingARetiredPersonOfADeletedTeam_KeepsTheTeam()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var member = _db.GetAllStaff().First(s => s.TeamId == team.Id);

        member.Name = "고친이름";
        member.Role = NurseRole.Newbie;
        Assert.Null(_db.UpdateStaff(member));

        var stored = _db.GetAllStaff().Single(s => s.Id == member.Id);
        Assert.Equal(team.Id, stored.TeamId);
        Assert.Equal("고친이름", stored.Name);
        Assert.Equal(202603, stored.LastWorkMonth);
        Assert.True(Team(team.Id).IsDeleted);
    }

    [Fact]
    public void ANewTeamMayTakeTheNameOfADeletedTeam_AndBothKeepTheirOwnPeople()
    {
        var old = AddTeamWithStaff();
        RetireAll(old.Id);
        Assert.Null(_db.DeleteTeam(old.Id));

        Assert.Null(_db.AddTeam(" 내과 "));
        var fresh = _db.GetTeams().Last();
        Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "새내과직원", Role = NurseRole.General, TeamId = fresh.Id }));

        Assert.NotEqual(old.Id, fresh.Id);
        Assert.Equal(2, _db.GetTeams().Count(t => t.Name == "내과"));
        Assert.Equal("내과", _db.GetAllStaff().Single(s => s.Name == "새내과직원").TeamDisplayName);
        Assert.Equal(TeamErrors.NameTakenCode, _db.AddTeam("내과")!.Code); // 지우지 않은 팀과는 여전히 겹칠 수 없다.
        Assert.Equal(fresh.Id, _db.AddTeam("내과")!.Log["existingTeamId"]);
        Assert.Equal(TeamErrors.NameTakenCode, _db.RenameTeam(2, "내과")!.Code);
        Assert.Equal(fresh.Id, _db.RenameTeam(2, "내과")!.Log["existingTeamId"]);
    }

    [Fact]
    public void Reinstating_APersonOfADeletedTeam_BringsTheTeamBack()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var members = _db.GetAllStaff().Where(s => s.TeamId == team.Id).ToList();

        Assert.Null(_db.ReinstateStaff(members[0].Id));

        Assert.False(Team(team.Id).IsDeleted);
        Assert.Null(_db.GetAllStaff().Single(s => s.Id == members[0].Id).LastWorkMonth);
        Assert.Equal(202603, _db.GetAllStaff().Single(s => s.Id == members[1].Id).LastWorkMonth);
        Assert.NotNull(_db.DeleteTeam(team.Id)); // 다시 재직 중인 직원이 있다.
    }

    [Fact]
    public void Reinstating_WhenAnotherTeamTookTheName_IsRefusedAndChangesNothing_UntilThatTeamIsRenamed()
    {
        var old = AddTeamWithStaff();
        RetireAll(old.Id);
        Assert.Null(_db.DeleteTeam(old.Id));
        Assert.Null(_db.AddTeam("내과"));
        var fresh = _db.GetTeams().Last();
        var member = _db.GetAllStaff().First(s => s.TeamId == old.Id);

        var refused = _db.ReinstateStaff(member.Id)!;

        Assert.Equal(TeamErrors.RestoreNameTakenCode, refused.Code);
        Assert.Equal(old.Id, refused.Log["teamId"]);
        Assert.Equal(fresh.Id, refused.Log["existingTeamId"]);
        Assert.Equal(member.Id, refused.Log["staffId"]);
        Assert.True(Team(old.Id).IsDeleted);
        Assert.Equal(202603, _db.GetAllStaff().Single(s => s.Id == member.Id).LastWorkMonth);

        Assert.Null(_db.RenameTeam(fresh.Id, "외과"));
        Assert.Null(_db.ReinstateStaff(member.Id));
        Assert.False(Team(old.Id).IsDeleted);
        Assert.Null(_db.GetAllStaff().Single(s => s.Id == member.Id).LastWorkMonth);
    }

    // 같은 이름의 지운 팀이 둘이면 서로 막지 않는다. 지우지 않은 팀만 이름을 차지한다.
    [Fact]
    public void Reinstating_IsNotBlockedByAnotherDeletedTeamOfTheSameName()
    {
        var first = AddTeamWithStaff();
        RetireAll(first.Id);
        Assert.Null(_db.DeleteTeam(first.Id));
        var second = AddTeamWithStaff();
        RetireAll(second.Id);
        Assert.Null(_db.DeleteTeam(second.Id));

        Assert.Null(_db.ReinstateStaff(_db.GetAllStaff().First(s => s.TeamId == first.Id).Id));

        Assert.False(Team(first.Id).IsDeleted);
        Assert.True(Team(second.Id).IsDeleted);
        Assert.Equal(TeamErrors.RestoreNameTakenCode, _db.ReinstateStaff(_db.GetAllStaff().First(s => s.TeamId == second.Id).Id)!.Code);
    }

    [Fact]
    public void Reinstating_AnActivePerson_ChangesNothingAboutTeams()
    {
        var before = _db.GetTeams().Select(t => (t.Id, t.Name, t.IsDeleted)).ToList();

        Assert.Null(_db.ReinstateStaff(_db.GetAllStaff()[0].Id));

        Assert.Equal(before, _db.GetTeams().Select(t => (t.Id, t.Name, t.IsDeleted)));
    }

    [Fact]
    public void MovingTheLastWorkMonthOfARetiredPerson_KeepsTheTeamDeleted()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var member = _db.GetAllStaff().First(s => s.TeamId == team.Id);

        Assert.Null(_db.RetireStaff(member.Id, 2027, 6));

        Assert.True(Team(team.Id).IsDeleted);
        Assert.Equal(202706, _db.GetAllStaff().Single(s => s.Id == member.Id).LastWorkMonth);
    }

    [Fact]
    public void DeletingTheLastRetiredPersonOfADeletedTeam_RemovesTheMarkedRecordToo()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var members = _db.GetAllStaff().Where(s => s.TeamId == team.Id).ToList();

        Assert.Null(_db.DeleteStaff(members[0].Id));
        Assert.Contains(_db.GetTeams(), t => t.Id == team.Id); // 아직 한 명이 남았다.

        Assert.Null(_db.DeleteStaff(members[1].Id));
        Assert.DoesNotContain(_db.GetTeams(), t => t.Id == team.Id);
    }

    [Fact]
    public void DeletingARetiredPersonOfATeamThatIsNotDeleted_KeepsTheTeam()
    {
        var team = AddTeamWithStaff(staffCount: 1);
        var member = _db.GetAllStaff().Single(s => s.TeamId == team.Id);
        Assert.Null(_db.RetireStaff(member.Id, 2026, 3));

        Assert.Null(_db.DeleteStaff(member.Id));

        Assert.False(Team(team.Id).IsDeleted);
    }

    [Fact]
    public void DeletingAPersonThatDoesNotExist_ChangesNoTeam()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));

        Assert.Null(_db.DeleteStaff(9999));

        Assert.True(Team(team.Id).IsDeleted);
    }

    [Fact]
    public void MovingTheLastRetiredPersonOutOfADeletedTeam_RemovesTheMarkedRecord()
    {
        var team = AddTeamWithStaff(staffCount: 1);
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var member = _db.GetAllStaff().Single(s => s.TeamId == team.Id);

        member.TeamId = 1;
        Assert.Null(_db.UpdateStaff(member));

        Assert.DoesNotContain(_db.GetTeams(), t => t.Id == team.Id);
    }

    [Fact]
    public void TheNumberOfARemovedTeamIsNeverReused()
    {
        var team = AddTeamWithStaff(staffCount: 1);
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        Assert.Null(_db.DeleteStaff(_db.GetAllStaff().Single(s => s.TeamId == team.Id).Id));

        Assert.Null(_db.AddTeam("외과"));

        Assert.NotEqual(team.Id, _db.GetTeams().Last().Id);
    }

    [Fact]
    public void ANewDatabase_StartsWithNoDeletedTeam()
    {
        Assert.All(_db.GetTeams(), t => Assert.False(t.IsDeleted));
    }

    [Fact]
    public void DeleteStaff_ThatFailsWhileRemovingTheTeamRecord_KeepsThePerson()
    {
        var team = AddTeamWithStaff(staffCount: 1);
        RetireAll(team.Id);
        Assert.Null(_db.DeleteTeam(team.Id));
        var member = _db.GetAllStaff().Single(s => s.TeamId == team.Id);
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER refuse_remove BEFORE DELETE ON TeamEntity BEGIN SELECT RAISE(ABORT, 'refused'); END");
        }

        Assert.ThrowsAny<Exception>(() => _db.DeleteStaff(member.Id));

        Assert.Contains(_db.GetAllStaff(), s => s.Id == member.Id); // 직원도 지워지지 않는다(같은 트랜잭션).
        Assert.True(Team(team.Id).IsDeleted);
    }

    // 사전 점검이 지운 팀에 일하는 직원이 있을 때 알려 주는 세 가지 해결 방법이 저장소에서 실제로 되는지(InfeasibilityDiagnostics).
    private (TeamEntity Team, uint FirstId) DeletedTeamStillWorkingInMarch()
    {
        var team = AddTeamWithStaff();
        RetireAll(team.Id, 2026, 3);
        Assert.Null(_db.DeleteTeam(team.Id));
        Assert.Contains(StaffRoster.TeamsIn(_db.GetTeams(), _db.GetAllStaff(), 2026, 3), t => t.Id == team.Id);
        return (team, _db.GetAllStaff().First(s => s.TeamId == team.Id).Id);
    }

    [Fact]
    public void DeletedTeamAdvice_MovingTheirPeopleToAnotherTeamWorks_ButNotIntoTheDeletedOne()
    {
        var (team, firstId) = DeletedTeamStillWorkingInMarch();
        var member = _db.GetAllStaff().Single(s => s.Id == firstId);

        member.TeamId = 1;
        Assert.Null(_db.UpdateStaff(member));
        Assert.Equal(1, _db.GetAllStaff().Single(s => s.Id == firstId).TeamId);

        var other = _db.GetAllStaff().Single(s => s.TeamId == 2 && s.Role == NurseRole.Leader);
        other.TeamId = team.Id;
        Assert.NotNull(_db.UpdateStaff(other));
    }

    [Fact]
    public void DeletedTeamAdvice_AnEarlierLastMonthTakesTheTeamOutOfTheMonth()
    {
        var (team, _) = DeletedTeamStillWorkingInMarch();

        foreach (var member in _db.GetAllStaff().Where(s => s.TeamId == team.Id))
        {
            Assert.Null(_db.RetireStaff(member.Id, 2026, 2));
        }

        Assert.DoesNotContain(StaffRoster.TeamsIn(_db.GetTeams(), _db.GetAllStaff(), 2026, 3), t => t.Id == team.Id);
        Assert.True(Team(team.Id).IsDeleted);
    }

    [Fact]
    public void DeletedTeamAdvice_TakingTheRetirementBackRevivesTheTeam()
    {
        var (team, firstId) = DeletedTeamStillWorkingInMarch();

        Assert.Null(_db.ReinstateStaff(firstId));
        Assert.False(Team(team.Id).IsDeleted);
    }

    [Fact]
    public void DeletedTeamAdvice_TheNameMustBeFreeToTakeTheRetirementBack()
    {
        var (team, firstId) = DeletedTeamStillWorkingInMarch();
        Assert.Null(_db.AddTeam(team.Name));

        Assert.NotNull(_db.ReinstateStaff(firstId));
        Assert.True(Team(team.Id).IsDeleted);

        Assert.Null(_db.RenameTeam(_db.GetTeams().Last().Id, "내과2"));
        Assert.Null(_db.ReinstateStaff(firstId));
        Assert.False(Team(team.Id).IsDeleted);
    }
}
