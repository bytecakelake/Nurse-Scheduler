using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>팀의 저장(예전 파일 열기 포함)과 추가·이름 바꾸기·순서·삭제 규칙.</summary>
public class TeamStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_teams_{Guid.NewGuid():N}.db");

    // v1.1.0-beta.2 태그의 코드가 새 파일에 만든 표 정의 그대로다(같은 코드로 만든 파일의 sqlite_master 값). 팀은 열거형 값이 직원의 Team 열에 정수로 들어 있다.
    private const string OldStaffTable =
        "CREATE TABLE \"StaffMemberEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL, \"Role\" INTEGER NOT NULL, \"Team\" INTEGER NOT NULL, \"MaxConsecutiveDays\" INTEGER NOT NULL)";

    private const string OldWantedTable =
        "CREATE TABLE \"WantedOffEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"StaffMemberId\" INTEGER NOT NULL, \"Year\" INTEGER NOT NULL, \"Month\" INTEGER NOT NULL, \"Day\" INTEGER NOT NULL, \"ShiftCode\" TEXT NOT NULL)";

    private const string OldConfirmedTable =
        "CREATE TABLE \"ConfirmedScheduleEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Year\" INTEGER NOT NULL, \"Month\" INTEGER NOT NULL, \"StaffMemberId\" INTEGER NOT NULL, \"Day\" INTEGER NOT NULL, \"ShiftCode\" TEXT NOT NULL, \"IsManualEdit\" INTEGER NOT NULL, \"Note\" TEXT NULL)";

    private const string OldShiftColorTable =
        "CREATE TABLE \"ShiftColorEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Code\" TEXT NOT NULL, \"Color\" TEXT NOT NULL)";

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

    // 예전 버전이 만든 파일: 직원 10명(1팀 5, 2팀 5), 희망 휴무와 저장된 근무표가 있고 팀 표는 없다.
    private void CreateOldDatabase(bool withShiftColors = true)
    {
        var statements = new List<string>
        {
            OldStaffTable,
            OldWantedTable,
            "CREATE INDEX \"Idx_WantedOff_Staff\" ON \"WantedOffEntity\" (\"StaffMemberId\")",
            OldConfirmedTable,
            "CREATE INDEX \"Idx_Schedule_YearMonthStaff\" ON \"ConfirmedScheduleEntity\" (\"Year\")",
        };
        if (withShiftColors)
        {
            statements.Add(OldShiftColorTable);
            statements.Add("CREATE UNIQUE INDEX \"idx_ShiftColorEntity_Code\" ON \"ShiftColorEntity\" (\"Code\")");
        }

        for (int i = 0; i < 10; i++)
        {
            int role = i % 5 == 0 ? 1 : i % 5 == 4 ? 3 : 2;
            statements.Add($"INSERT INTO StaffMemberEntity (Name, Role, Team, MaxConsecutiveDays) VALUES ('직원{i + 1}', {role}, {i / 5 + 1}, 4)");
        }

        statements.Add("INSERT INTO WantedOffEntity (StaffMemberId, Year, Month, Day, ShiftCode) VALUES (2, 2026, 5, 7, 'OFF')");
        statements.Add("INSERT INTO ConfirmedScheduleEntity (Year, Month, StaffMemberId, Day, ShiftCode, IsManualEdit) VALUES (2026, 4, 1, 30, 'N', 0)");
        Raw([.. statements]);
    }

    private static List<(int Id, string Name, int SortOrder)> Summary(IEnumerable<TeamEntity> teams) =>
        [.. teams.Select(t => (t.Id, t.Name, t.SortOrder))];

    [Fact]
    public void DatabaseFromTheOldSchema_OpensWithTeams1And2AndNothingLost()
    {
        CreateOldDatabase();
        var staffBefore = Query<string>("SELECT Id || '|' || Name || '|' || Role || '|' || Team || '|' || MaxConsecutiveDays FROM StaffMemberEntity ORDER BY Id");

        using (var db = new DatabaseService(_path))
        {
            Assert.Equal([(1, "1팀", 1), (2, "2팀", 2)], Summary(db.GetTeams()));

            var staff = db.GetAllStaff();
            Assert.Equal(10, staff.Count);
            Assert.Equal(["1팀", "2팀"], staff.Select(s => s.TeamDisplayName).Distinct());
            Assert.All(staff, s => Assert.Equal(s.Id <= 5 ? 1 : 2, s.TeamId));
            Assert.Equal(7, db.GetWantedOffs(2026, 5).Single().Day);
            Assert.True(db.HasSavedSchedule(2026, 4));
        }

        // 직원 표는 열 이름과 값 모두 그대로라 이전 버전도 같은 파일을 연다.
        Assert.Equal(staffBefore, Query<string>("SELECT Id || '|' || Name || '|' || Role || '|' || Team || '|' || MaxConsecutiveDays FROM StaffMemberEntity ORDER BY Id"));
        Assert.Equal(OldStaffTable, Query<string>("SELECT sql FROM sqlite_master WHERE name = 'StaffMemberEntity'").Single());
    }

    [Fact]
    public void ReopeningAMigratedDatabase_ChangesNothingAndKeepsRenamesAndOrder()
    {
        CreateOldDatabase();
        using (var first = new DatabaseService(_path))
        {
            Assert.True(first.RenameTeam(1, "내과").IsSuccess);
            Assert.True(first.AddTeam("외과").IsSuccess);
            Assert.Null(first.MoveTeam(3, 0));
        }

        var afterFirst = Query<string>("SELECT Id || '|' || Name || '|' || SortOrder FROM TeamEntity ORDER BY Id");
        using (var second = new DatabaseService(_path))
        {
            Assert.Equal([(3, "외과", 1), (1, "내과", 2), (2, "2팀", 3)], Summary(second.GetTeams()));
            Assert.Equal(10, second.GetAllStaff().Count);
        }

        Assert.Equal(afterFirst, Query<string>("SELECT Id || '|' || Name || '|' || SortOrder FROM TeamEntity ORDER BY Id"));
        Assert.Equal(0, Query<int>("SELECT COUNT(*) FROM TeamEntity WHERE Name = '1팀'").Single()); // 이름을 바꾼 팀을 다시 1팀으로 만들지 않는다.
    }

    [Fact]
    public void OpeningFailsHalfway_NothingFromThatOpenStays_AndTheNextOpenSucceeds()
    {
        CreateOldDatabase(withShiftColors: false);
        // 팀 1은 들어가고 팀 2에서 실패하게 해서, 표를 만들고 팀을 넣던 도중에 실패한 상태를 만든다.
        Raw("CREATE TABLE \"TeamEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL, \"SortOrder\" INTEGER NOT NULL, CHECK (\"Id\" < 2))");

        Assert.ThrowsAny<Exception>(() => new DatabaseService(_path));

        Assert.Empty(Query<string>("SELECT name FROM sqlite_master WHERE name = 'ShiftColorEntity'")); // 같은 열기에서 만든 표도 취소됐다.
        Assert.Equal(0, Query<int>("SELECT COUNT(*) FROM TeamEntity").Single());
        Assert.Equal(10, Query<int>("SELECT COUNT(*) FROM StaffMemberEntity").Single());

        // 파일을 놓았으므로 지우고 다시 열 수 있고, 고친 뒤에는 열린다.
        Raw("DROP TABLE TeamEntity");
        using var db = new DatabaseService(_path);
        Assert.Equal([(1, "1팀", 1), (2, "2팀", 2)], Summary(db.GetTeams()));
    }

    [Fact]
    public void StaffPointingToAnUnknownTeam_GetsATeamSoNobodyIsLost()
    {
        CreateOldDatabase();
        Raw("INSERT INTO StaffMemberEntity (Name, Role, Team, MaxConsecutiveDays) VALUES ('셋째팀직원', 2, 3, 4)");

        using var db = new DatabaseService(_path);

        Assert.Equal([(1, "1팀", 1), (2, "2팀", 2), (3, "3팀", 3)], Summary(db.GetTeams()));
        Assert.Equal("3팀", db.GetAllStaff().Single(s => s.Name == "셋째팀직원").TeamDisplayName);
        Assert.Equal(11, db.GetAllStaff().Count);
    }

    [Fact]
    public void UnknownTeamWhoseNameIsAlreadyTaken_GetsADifferentName()
    {
        CreateOldDatabase();
        Raw(
            "CREATE TABLE \"TeamEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL, \"SortOrder\" INTEGER NOT NULL)",
            "CREATE UNIQUE INDEX \"idx_TeamEntity_Name\" ON \"TeamEntity\" (\"Name\")",
            "INSERT INTO TeamEntity (Id, Name, SortOrder) VALUES (1, '1팀', 1)",
            "INSERT INTO TeamEntity (Id, Name, SortOrder) VALUES (2, '3팀', 2)",
            "INSERT INTO StaffMemberEntity (Name, Role, Team, MaxConsecutiveDays) VALUES ('셋째팀직원', 2, 3, 4)");

        using var db = new DatabaseService(_path);

        var teams = db.GetTeams();
        Assert.Equal(3, teams.Count);
        Assert.Equal(3, teams.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(teams, t => t.Id == 3);
        Assert.Contains(db.GetAllStaff(), s => s.Name == "셋째팀직원" && s.TeamDisplayName.Length > 0);
    }

    [Fact]
    public void NewDatabase_HasTeams1And2AndTheDefaultStaffInThem()
    {
        using var db = new DatabaseService(_path);

        Assert.Equal([(1, "1팀", 1), (2, "2팀", 2)], Summary(db.GetTeams()));
        var staff = db.GetAllStaff();
        Assert.Equal([1, 1, 1, 1, 1, 2, 2, 2, 2, 2], staff.Select(s => s.TeamId));
        Assert.Equal(["1팀", "2팀"], staff.Select(s => s.TeamDisplayName).Distinct());
    }

    [Fact]
    public void AddTeam_TrimsTheNameAppendsItAndNeverReusesADeletedId()
    {
        using var db = new DatabaseService(_path);

        var third = db.AddTeam("  내과  ");

        Assert.True(third.IsSuccess);
        Assert.Equal("내과", third.Team!.Name);
        Assert.Equal(3, third.Team.Id);
        Assert.Equal(["1팀", "2팀", "내과"], db.GetTeams().Select(t => t.Name));

        Assert.Null(db.DeleteTeam(3));
        var again = db.AddTeam("외과");
        Assert.Equal(4, again.Team!.Id); // 지운 팀의 번호는 다시 쓰지 않는다.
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
        using var db = new DatabaseService(_path);

        var result = db.AddTeam(name);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Team);
        Assert.Equal(code, result.Error!.Code);
        Assert.Equal(["1팀", "2팀"], db.GetTeams().Select(t => t.Name));
    }

    [Fact]
    public void TeamNames_AreUniqueIgnoringCaseAndSurroundingSpaces_AndTheLimitIs30Characters()
    {
        using var db = new DatabaseService(_path);
        Assert.True(db.AddTeam("ICU").IsSuccess);

        Assert.Equal(TeamErrors.NameTakenCode, db.AddTeam("icu").Error!.Code);
        Assert.Equal(TeamErrors.NameTakenCode, db.RenameTeam(1, " Icu ").Error!.Code);
        Assert.True(db.AddTeam(new string('가', TeamEntity.MaxNameLength)).IsSuccess);
        Assert.Equal(TeamErrors.NameTooLongCode, db.AddTeam(new string('나', TeamEntity.MaxNameLength + 1)).Error!.Code);
        Assert.Equal("1팀", db.GetTeams()[0].Name);
    }

    [Fact]
    public void RenameTeam_KeepsTheIdSoStaffFollow_AndAllowsChangingOnlyTheCase()
    {
        using var db = new DatabaseService(_path);
        Assert.True(db.AddTeam("icu").IsSuccess);
        var staffIds = db.GetAllStaff().Where(s => s.TeamId == 1).Select(s => s.Id).ToList();

        var renamed = db.RenameTeam(1, " 내과 ");
        var sameOwnName = db.RenameTeam(3, "ICU");

        Assert.Equal(1, renamed.Team!.Id);
        Assert.Equal("내과", renamed.Team.Name);
        Assert.True(sameOwnName.IsSuccess);
        var staff = db.GetAllStaff();
        Assert.Equal(staffIds, staff.Where(s => s.TeamDisplayName == "내과").Select(s => s.Id));
        Assert.All(staff.Where(s => s.TeamId == 1), s => Assert.Equal(1, s.TeamId));
        Assert.Equal(["내과", "2팀", "ICU"], db.GetTeams().Select(t => t.Name));
    }

    [Fact]
    public void RenameAndMove_OfAnUnknownTeam_ReportTeamNotFound()
    {
        using var db = new DatabaseService(_path);

        Assert.Equal(TeamErrors.NotFoundCode, db.RenameTeam(99, "내과").Error!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, db.MoveTeam(99, 0)!.Code);
        Assert.Equal(TeamErrors.NotFoundCode, db.DeleteTeam(99)!.Code);
    }

    [Fact]
    public void MoveTeam_ChangesTheOrderOfTeamsAndOfStaff_AndClampsTheIndex()
    {
        using var db = new DatabaseService(_path);
        db.AddTeam("내과");
        Assert.Null(db.AddStaff(new StaffMemberEntity { Name = "내과직원", Role = NurseRole.General, TeamId = 3 }));

        Assert.Null(db.MoveTeam(3, 0));
        Assert.Equal(["내과", "1팀", "2팀"], db.GetTeams().Select(t => t.Name));
        Assert.Equal([3, 1, 2], db.GetAllStaff().Select(s => s.TeamId).Distinct());

        Assert.Null(db.MoveTeam(3, 99));
        Assert.Equal(["1팀", "2팀", "내과"], db.GetTeams().Select(t => t.Name));
        Assert.Null(db.MoveTeam(2, -5));
        Assert.Equal(["2팀", "1팀", "내과"], db.GetTeams().Select(t => t.Name));
        Assert.Equal([2, 1, 3], db.GetAllStaff().Select(s => s.TeamId).Distinct());
    }

    [Fact]
    public void DeleteTeam_WithStaffIsRefused_UntilTheStaffAreMoved()
    {
        using var db = new DatabaseService(_path);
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
        using var db = new DatabaseService(_path);
        var team = db.AddTeam("내과").Team!;
        Assert.Null(db.AddStaff(new StaffMemberEntity { Name = "내과직원", Role = NurseRole.General, TeamId = team.Id }));

        var refused = db.DeleteTeam(team.Id)!;

        Assert.Equal(TeamErrors.HasStaffCode, refused.Code);
        Assert.Equal(1, refused.Screen["staffCount"]);
        Assert.Contains(db.GetTeams(), t => t.Id == team.Id);
    }

    [Fact]
    public void DeleteTeam_TheLastTeamIsRefusedEvenWhenEmpty()
    {
        using var db = new DatabaseService(_path);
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
        using var db = new DatabaseService(_path);

        var added = db.AddStaff(new StaffMemberEntity { Name = "새직원", Role = NurseRole.General, TeamId = 9 });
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
        using var db = new DatabaseService(_path);

        var taken = db.AddTeam("1팀").Error!;
        var hasStaff = db.DeleteTeam(1)!;

        Assert.Equal(1, taken.Log["existingTeamId"]);
        Assert.DoesNotContain(taken.Log.Values.Concat(hasStaff.Log.Values), v => v.ToString()!.Contains("팀"));
    }
}
