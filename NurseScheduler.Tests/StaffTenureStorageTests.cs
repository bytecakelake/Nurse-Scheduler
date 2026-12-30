using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>근속 월수의 저장: 기본값은 입력하지 않음, 범위, 이전 버전(2.0.0) 파일 열기, 고칠 때 다른 값이 그대로인지.</summary>
public class StaffTenureStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_tenure_{Guid.NewGuid():N}.db");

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

    // 2.0.0이 만든 직원 표(근속 월수 열이 없다)와 그 위의 기록 한 줄.
    private void CreateVersion200File()
    {
        Raw(
            "CREATE TABLE \"StaffMemberEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, \"Name\" TEXT NOT NULL, \"Role\" INTEGER NOT NULL, \"TeamId\" INTEGER NOT NULL, \"MaxConsecutiveDays\" INTEGER NOT NULL, \"LastWorkMonth\" INTEGER)",
            "CREATE TABLE \"TeamEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, \"Name\" TEXT NOT NULL, \"IsDeleted\" INTEGER NOT NULL)",
            "INSERT INTO TeamEntity (Id, Name, IsDeleted) VALUES (1, '내과', 0)",
            "INSERT INTO StaffMemberEntity (Name, Role, TeamId, MaxConsecutiveDays, LastWorkMonth) VALUES ('옛 직원', 2, 1, 3, NULL)");
    }

    [Fact]
    public void ADatabaseMadeByVersion200_Opens_WithEveryTenureNotEntered_AndKeepsItsRows()
    {
        CreateVersion200File();
        Assert.DoesNotContain("TenureMonths", Query<string>("SELECT name FROM pragma_table_info('StaffMemberEntity')"));

        using (var db = new DatabaseService(_path))
        {
            var old = Assert.Single(db.GetAllStaff());
            Assert.Equal(("옛 직원", NurseRole.General, 1, 3, null), (old.Name, old.Role, old.TeamId, old.MaxConsecutiveDays, old.TenureMonths));

            old.TenureMonths = 38;
            Assert.Null(db.UpdateStaff(old));
            Assert.Null(db.AddStaff(new StaffMemberEntity { Name = "새 직원", TeamId = 1, TenureMonths = 5 }));
        }

        Assert.Contains("TenureMonths", Query<string>("SELECT name FROM pragma_table_info('StaffMemberEntity')"));
        using var reopened = new DatabaseService(_path);
        Assert.Equal([38, 5], reopened.GetAllStaff().Select(s => s.TenureMonths!.Value));
    }

    [Fact]
    public void TenureIsStoredAsEnteredAndNullMeansNotEntered()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var person = db.GetAllStaff().First(s => s.Id == 3);
        Assert.Equal(24, person.TenureMonths); // 시험용 직원의 근속 월수

        person.TenureMonths = 0;
        Assert.Null(db.UpdateStaff(person));
        Assert.Equal(0, db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);

        person.TenureMonths = StaffMemberEntity.MaxTenureMonths;
        Assert.Null(db.UpdateStaff(person));
        Assert.Equal(1200, Query<int>("SELECT TenureMonths FROM StaffMemberEntity WHERE Id = 3").Single());

        person.TenureMonths = null;
        Assert.Null(db.UpdateStaff(person));
        Assert.Null(db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1201)]
    [InlineData(int.MinValue)]
    public void OutOfRangeTenure_IsRefusedWithAnErrorAndNothingChanges(int months)
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var person = db.GetAllStaff().First(s => s.Id == 3);
        person.TenureMonths = months;
        person.Name = "바뀌면 안 되는 이름";

        var update = db.UpdateStaff(person);
        Assert.Equal(StaffErrors.TenureInvalidCode, update?.Code);
        Assert.Equal(3u, update!.Log["staffId"]);
        Assert.Equal("박간호 (G2)", db.GetAllStaff().Single(s => s.Id == 3).Name);

        int count = db.GetAllStaff().Count;
        var add = db.AddStaff(new StaffMemberEntity { Name = "새 직원", TeamId = 1, TenureMonths = months });
        Assert.Equal(StaffErrors.TenureInvalidCode, add?.Code);
        Assert.Equal(count, db.GetAllStaff().Count);
    }

    [Fact]
    public void RetiringAndReinstating_DoNotTouchTenure_AndEditingKeepsTheRetirement()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var person = db.GetAllStaff().First(s => s.Id == 3);
        person.TenureMonths = 24;
        Assert.Null(db.UpdateStaff(person));

        Assert.Null(db.RetireStaff(3, 2026, 12));
        Assert.Equal(24, db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
        Assert.Null(db.ReinstateStaff(3));
        Assert.Equal(24, db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
    }
}
