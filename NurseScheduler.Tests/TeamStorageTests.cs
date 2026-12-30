using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>팀의 저장(새 파일 열기 포함)과 추가·이름 바꾸기·삭제 규칙.</summary>
public class TeamStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_teams_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void Raw(params string[] statements)
    {
        using var db = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build());
        db.OpenConnection();
        foreach (var statement in statements)
        {
            db.Execute(statement);
        }
    }

    private List<T> Query<T>(string sql)
    {
        using var db = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build());
        db.OpenConnection();
        return db.Query<T>(sql);
    }

    private static List<(int Id, string Name)> Summary(IEnumerable<TeamEntity> teams) =>
        [.. teams.Select(t => (t.Id, t.Name))];

    [Fact]
    public void ReopeningADatabase_ChangesNothingAndKeepsRenames()
    {
        using (var first = TestRosters.OpenWithStaff(_path))
        {
            Assert.Null(first.RenameTeam(1, "내과"));
            Assert.Null(first.AddTeam("외과"));
        }

        var teamsAfterFirst = Query<string>("SELECT Id || '|' || Name FROM TeamEntity ORDER BY Id");
        var staffAfterFirst = Query<string>("SELECT Id || '|' || Name || '|' || TeamId FROM StaffMemberEntity ORDER BY Id");
        using (var second = new DatabaseService(_path))
        {
            Assert.Equal([(1, "내과"), (2, "2팀"), (3, "외과")], Summary(second.GetTeams()));
            Assert.Equal(10, second.GetAllStaff().Count);
        }

        Assert.Equal(teamsAfterFirst, Query<string>("SELECT Id || '|' || Name FROM TeamEntity ORDER BY Id"));
        Assert.Equal(staffAfterFirst, Query<string>("SELECT Id || '|' || Name || '|' || TeamId FROM StaffMemberEntity ORDER BY Id"));
        Assert.Equal(0, Query<int>("SELECT COUNT(*) FROM TeamEntity WHERE Name = '1팀'").Single()); // 이름을 바꾼 팀을 다시 1팀으로 만들지 않는다.
    }

    [Fact]
    public void OpeningFailsHalfway_NothingFromThatOpenStays_AndTheNextOpenSucceeds()
    {
        // 팀 1은 들어가고 팀 2에서 실패하게 해서, 표를 만들고 팀을 넣던 도중에 실패한 상태를 만든다.
        Raw("CREATE TABLE \"TeamEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL, CHECK (\"Id\" < 2))");

        Assert.ThrowsAny<Exception>(() => new DatabaseService(_path));

        Assert.Empty(Query<string>("SELECT name FROM sqlite_master WHERE name <> 'TeamEntity' AND name <> 'sqlite_sequence'")); // 같은 열기에서 만든 표도 취소됐다.
        Assert.Equal(0, Query<int>("SELECT COUNT(*) FROM TeamEntity").Single());

        // 파일을 놓았으므로 고친 뒤에는 열린다.
        Raw("DROP TABLE TeamEntity");
        using var db = new DatabaseService(_path);
        Assert.Equal([(1, "1팀"), (2, "2팀")], Summary(db.GetTeams()));
        Assert.Empty(db.GetAllStaff());
    }

    // 앱을 두 번 실행하면 파일을 같은 순간에 열 수 있다. 나중에 온 쪽은 먼저 온 쪽이 끝나기를 기다려 열려야 하고,
    // 'database is locked'로 실패하면 안 된다. 열기가 끝난 뒤의 내용만 보므로 실행 순서나 속도에 기대지 않는다.
    // 표는 있는데 팀이 비어 있는 파일은 읽다가 쓰기로 올라가야 해서, 쓰기 잠금을 처음부터 잡지 않으면 기다리지 못하고 실패한다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpeningAFileFromSeveralConnectionsAtTheSameMoment_NeverFailsAndSeedsOnce(bool tablesExistButTeamsAreEmpty)
    {
        const int Openers = 6;
        for (int round = 0; round < 5; round++)
        {
            if (tablesExistButTeamsAreEmpty)
            {
                new DatabaseService(_path).Dispose();
                Raw("DELETE FROM TeamEntity");
            }

            using var barrier = new Barrier(Openers);
            var results = new (Exception? Error, int Teams, int Staff)[Openers];
            var threads = Enumerable.Range(0, Openers).Select(i => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    using var db = new DatabaseService(_path);
                    results[i] = (null, db.GetTeams().Count, db.GetAllStaff().Count);
                }
                catch (Exception e)
                {
                    results[i] = (e, 0, 0);
                }
            })).ToList();

            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            Assert.All(results, r => Assert.True(r.Error is null, r.Error?.ToString()));
            Assert.All(results, r => Assert.Equal((2, 0), (r.Teams, r.Staff)));
            Dispose(); // 다음 판은 새 파일에서 시작한다.
        }
    }

    [Fact]
    public void NewDatabase_HasTeams1And2AndNoStaff_AlsoWhenOpenedAgain()
    {
        using (var db = new DatabaseService(_path))
        {
            Assert.Equal([(1, "1팀"), (2, "2팀")], Summary(db.GetTeams()));
            Assert.Empty(db.GetAllStaff());
        }

        // 직원이 한 명도 없는 파일을 다시 열어도 직원을 만들어 넣지 않는다.
        using var reopened = new DatabaseService(_path);
        Assert.Empty(reopened.GetAllStaff());
    }

    [Fact]
    public void AddTeam_TrimsTheNameAndNeverReusesADeletedId()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        Assert.Null(db.AddTeam("  내과  "));

        Assert.Equal([(1, "1팀"), (2, "2팀"), (3, "내과")], Summary(db.GetTeams()));

        Assert.Null(db.DeleteTeam(3));
        Assert.Null(db.AddTeam("외과"));
        Assert.Equal([(1, "1팀"), (2, "2팀"), (4, "외과")], Summary(db.GetTeams())); // 지운 팀의 번호는 다시 쓰지 않는다.
    }

    [Theory]
    [InlineData("", TeamErrors.NameMissingCode)]
    [InlineData("   ", TeamErrors.NameMissingCode)]
    [InlineData("내\n과", TeamErrors.NameInvalidCode)]
    [InlineData("내\u0000과", TeamErrors.NameInvalidCode)]
    [InlineData("내\u007F과", TeamErrors.NameInvalidCode)]
    [InlineData("내\uD800과", TeamErrors.NameInvalidCode)] // 짝이 없는 대리 글자는 엑셀 XML에 쓸 수 없다.
    [InlineData("내\uFFFF과", TeamErrors.NameInvalidCode)]
    [InlineData("1팀", TeamErrors.NameTakenCode)]
    [InlineData("  2팀 ", TeamErrors.NameTakenCode)]
    public void AddTeam_RejectsBadNamesWithoutChangingAnything(string name, string code)
    {
        using var db = TestRosters.OpenWithStaff(_path);

        var error = db.AddTeam(name);

        Assert.Equal(code, error!.Code);
        Assert.Equal(["1팀", "2팀"], db.GetTeams().Select(t => t.Name));
    }

    [Fact]
    public void TeamNames_AreUniqueIgnoringCaseAndSurroundingSpaces_AndTheLimitIs30Characters()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        Assert.Null(db.AddTeam("ICU"));

        Assert.Equal(TeamErrors.NameTakenCode, db.AddTeam("icu")!.Code);
        Assert.Equal(TeamErrors.NameTakenCode, db.RenameTeam(1, " Icu ")!.Code);
        Assert.Null(db.AddTeam(new string('가', TeamEntity.MaxNameLength)));
        Assert.Equal(TeamErrors.NameTooLongCode, db.AddTeam(new string('나', TeamEntity.MaxNameLength + 1))!.Code);
        Assert.Equal("1팀", db.GetTeams()[0].Name);
    }

    [Fact]
    public void RenameTeam_KeepsTheIdSoStaffFollow_AndAllowsChangingOnlyTheCase()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        Assert.Null(db.AddTeam("icu"));
        var staffIds = db.GetAllStaff().Where(s => s.TeamId == 1).Select(s => s.Id).ToList();

        Assert.Null(db.RenameTeam(1, " 내과 "));
        Assert.Null(db.RenameTeam(3, "ICU")); // 자기 이름과 대소문자만 다른 이름은 된다.
        var staff = db.GetAllStaff();
        Assert.Equal(staffIds, staff.Where(s => s.TeamDisplayName == "내과").Select(s => s.Id));
        Assert.All(staff.Where(s => s.TeamId == 1), s => Assert.Equal(1, s.TeamId));
        Assert.Equal([(1, "내과"), (2, "2팀"), (3, "ICU")], Summary(db.GetTeams()));
    }

    [Fact]
    public void RenameAndDelete_OfAnUnknownTeam_ReportTeamNotFound()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        Assert.Equal(TeamErrors.NotFoundCode, db.RenameTeam(99, "내과")!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, db.DeleteTeam(99)!.Code);
    }

    [Fact]
    public void DeleteTeam_WithStaffIsRefused_UntilTheStaffAreMoved()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var staffInSecond = db.GetAllStaff().Where(s => s.TeamId == 2).ToList();

        var refused = db.DeleteTeam(2)!;

        Assert.Equal(TeamErrors.HasStaffCode, refused.Code);
        Assert.Equal(5, refused.Screen["staffCount"]);
        Assert.Equal("2팀", refused.Screen["teamName"]);
        Assert.Equal(2, refused.Log["teamId"]);
        Assert.Equal(["1팀", "2팀"], db.GetTeams().Select(t => t.Name));
        Assert.Equal(10, db.GetAllStaff().Count);

        foreach (var member in staffInSecond)
        {
            member.TeamId = 1;
            Assert.Null(db.UpdateStaff(member));
        }

        Assert.Null(db.DeleteTeam(2));
        Assert.Equal(["1팀"], db.GetTeams().Select(t => t.Name));
        Assert.Equal(10, db.GetAllStaff().Count);
    }

    [Fact]
    public void DeleteTeam_WithASingleStaffMemberIsStillRefused()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        Assert.Null(db.AddTeam("내과"));
        var team = db.GetTeams().Single(t => t.Name == "내과");
        Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "내과직원", Role = NurseRole.General, TeamId = team.Id }));

        var refused = db.DeleteTeam(team.Id)!;

        Assert.Equal(TeamErrors.HasStaffCode, refused.Code);
        Assert.Equal(1, refused.Screen["staffCount"]);
        Assert.Contains(db.GetTeams(), t => t.Id == team.Id);
    }

    [Fact]
    public void DeleteTeam_TheLastTeamIsRefusedEvenWhenEmpty()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        foreach (var member in db.GetAllStaff().Where(s => s.TeamId == 2))
        {
            member.TeamId = 1;
            db.UpdateStaff(member);
        }

        Assert.Null(db.DeleteTeam(2));

        var refused = db.DeleteTeam(1)!;
        Assert.Equal(TeamErrors.LastTeamCode, refused.Code);
        Assert.Equal(["1팀"], db.GetTeams().Select(t => t.Name));
    }

    [Fact]
    public void AddAndUpdateStaff_RefuseATeamThatDoesNotExist_AndWriteNothing()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        var added = db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "새직원", Role = NurseRole.General, TeamId = 9 });
        var member = db.GetAllStaff()[0];
        member.TeamId = 9;
        var updated = db.UpdateStaff(member);

        Assert.Equal(TeamErrors.NotFoundCode, added!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, updated!.Code);
        Assert.DoesNotContain(db.GetAllStaff(), s => s.Name == "새직원");
        Assert.All(db.GetAllStaff(), s => Assert.True(s.TeamId is 1 or 2));
    }

    [Fact]
    public void TeamNameFailuresCarryNoNameInTheirLogValues()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        var taken = db.AddTeam("1팀")!;
        var hasStaff = db.DeleteTeam(1)!;

        Assert.Equal(1, taken.Log["existingTeamId"]);
        Assert.DoesNotContain(taken.Log.Values.Concat(hasStaff.Log.Values), v => v.ToString()!.Contains("팀"));
    }
}
