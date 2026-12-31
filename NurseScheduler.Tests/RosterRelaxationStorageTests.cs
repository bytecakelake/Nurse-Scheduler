using NurseScheduler.Models;
using NurseScheduler.Services;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>저장된 근무표 정보의 완화 기록: 왕복, 교체할 때의 갱신, 완화 기록 열이 없는 이전 파일 열기.</summary>
public class RosterRelaxationStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_relax_info_{Guid.NewGuid():N}.db");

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

    private static Dictionary<uint, Dictionary<int, string>> Roster() => new() { [1] = new() { [1] = ShiftCodes.Day } };

    [Fact]
    public void TheRecord_IsSavedWithTheRosterAndReadBack()
    {
        using var db = new DatabaseService(_path);
        db.ReplaceSavedSchedule(2026, 5, Roster(), new SavedRosterInfoEntity { MadeOn = "2026-12-31", Fingerprint = "v2:abc", Relaxations = "m;off=3:1" });

        var info = db.GetSavedRosterInfo(2026, 5)!;

        Assert.Equal("m;off=3:1", info.Relaxations);
        Assert.True(info.Relaxation.MidRemoved);
        Assert.Equal(1, info.Relaxation.OffDayReductions[3]);
    }

    [Fact]
    public void ReplacingTheRoster_ReplacesTheRecord_SoTheOldRelaxationNeverSticks()
    {
        using var db = new DatabaseService(_path);
        db.ReplaceSavedSchedule(2026, 5, Roster(), new SavedRosterInfoEntity { MadeOn = "2026-12-31", Fingerprint = "v2:abc", Relaxations = "m" });
        db.ReplaceSavedSchedule(2026, 5, Roster(), new SavedRosterInfoEntity { MadeOn = "2026-12-31", Fingerprint = "v2:abc" });

        Assert.True(db.GetSavedRosterInfo(2026, 5)!.Relaxation.IsNone);
        db.ReplaceSavedSchedule(2026, 5, Roster()); // 정보 없이 바꾸면 이전 기록도 지운다.
        Assert.Null(db.GetSavedRosterInfo(2026, 5));
    }

    // 열이 NOT NULL인지와 기본값(없으면 null). 새 파일과 이전 파일에 더한 열이 같은 모양이어야 한다.
    private (int NotNull, string? Default) RelaxationsColumn() =>
        (Query<int>("SELECT \"notnull\" FROM pragma_table_info('SavedRosterInfoEntity') WHERE name = 'Relaxations'").Single(),
         Query<string?>("SELECT dflt_value FROM pragma_table_info('SavedRosterInfoEntity') WHERE name = 'Relaxations'").Single());

    [Fact]
    public void ANewDatabase_HasTheSameColumnAsTheMigration()
    {
        using (new DatabaseService(_path)) { }
        var fresh = RelaxationsColumn();
        Assert.Equal((1, "''"), fresh);

        File.Delete(_path);
        CreateVersion200File();
        using (new DatabaseService(_path)) { }
        Assert.Equal(fresh, RelaxationsColumn());
    }

    // 2.0.0이 만든 근무표 정보 표(완화 기록 열이 없다)와 그 위의 기록 한 줄.
    private void CreateVersion200File()
    {
        Raw(
            "CREATE TABLE \"SavedRosterInfoEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, \"Year\" INTEGER NOT NULL, \"Month\" INTEGER NOT NULL, \"MadeOn\" TEXT NOT NULL, \"Origin\" INTEGER NOT NULL, \"StopReason\" INTEGER NOT NULL, \"Fingerprint\" TEXT NOT NULL)",
            "INSERT INTO SavedRosterInfoEntity (Year, Month, MadeOn, Origin, StopReason, Fingerprint) VALUES (2026, 4, '2026-03-30', 1, 2, 'abcdef0123456789')");
    }

    [Fact]
    public void ADatabaseMadeByVersion200_Opens_ReadsNoRelaxation_AndKeepsItsInfo()
    {
        CreateVersion200File();
        Assert.DoesNotContain("Relaxations", Query<string>("SELECT name FROM pragma_table_info('SavedRosterInfoEntity')"));

        using (var db = new DatabaseService(_path))
        {
            var old = db.GetSavedRosterInfo(2026, 4)!;
            Assert.Equal(("2026-03-30", RosterOrigin.Generated, ScheduleStopReason.Balanced, "abcdef0123456789"), (old.MadeOn, old.Origin, old.StopReason, old.Fingerprint));
            Assert.Equal(string.Empty, old.Relaxations);
            Assert.True(old.Relaxation.IsNone);
            Assert.Equal(RosterRuleSet.Legacy, RosterRuleSets.For(old)); // 옛 규칙으로만 검사한다.

            db.ReplaceSavedSchedule(2026, 5, Roster(), new SavedRosterInfoEntity { MadeOn = "2026-12-31", Fingerprint = "v2:abc", Relaxations = "off=7:2" });
        }

        Assert.Contains("Relaxations", Query<string>("SELECT name FROM pragma_table_info('SavedRosterInfoEntity')"));
        using var reopened = new DatabaseService(_path); // 열을 이미 더한 파일을 다시 열어도 아무것도 바뀌지 않는다.
        Assert.Equal(2, reopened.GetSavedRosterInfo(2026, 5)!.Relaxation.OffDayReductions[7]);
        Assert.True(reopened.GetSavedRosterInfo(2026, 4)!.Relaxation.IsNone);
    }
}
