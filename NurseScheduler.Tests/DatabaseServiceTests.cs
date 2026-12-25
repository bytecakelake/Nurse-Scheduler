using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

public class DatabaseServiceTests : IDisposable
{
    private readonly string _testDbPath;
    private readonly DatabaseService _dbService;

    public DatabaseServiceTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"test_nurse_scheduler_{Guid.NewGuid()}.db");
        _dbService = new DatabaseService(_testDbPath);
    }

    [Fact]
    public void GetAllStaff_LimitsConsecutiveDaysSavedByOlderVersions()
    {
        // 예전 화면은 7일까지 저장할 수 있었다.
        using (var db = new SQLiteDatabase(new SQLiteOptionsBuilder(_testDbPath).Build()))
        {
            db.OpenConnection();
            db.Execute("UPDATE StaffMemberEntity SET MaxConsecutiveDays = 7");
            Assert.Equal(7, db.ExecuteScalar<int>("SELECT MIN(MaxConsecutiveDays) FROM StaffMemberEntity"));
        }

        Assert.All(_dbService.GetAllStaff(), s => Assert.Equal(4, s.MaxConsecutiveDays));
    }

    [Fact]
    public void ConcurrentReads_DoNotCrash()
    {
        // 직렬화 모드가 아니면 macOS에서 테스트 프로세스가 강제 종료된다.
        for (int day = 1; day <= 30; day++)
        {
            _dbService.SetWantedOff(1, 2026, 5, day);
        }

        Parallel.For(0, 4000, _ =>
        {
            Assert.Equal(30, _dbService.GetWantedOffs(2026, 5).Count);
            Assert.NotEmpty(_dbService.GetAllStaff());
        });
    }

    [Fact]
    public void StaffCrud_WorksCorrectly()
    {
        // Initial seed check
        var initialStaff = _dbService.GetAllStaff();
        Assert.NotEmpty(initialStaff);

        // Add
        var newStaff = new StaffMemberEntity
        {
            Name = "테스트간호사",
            Role = NurseRole.General,
            TeamId = 1,
            MaxConsecutiveDays = 3
        };
        _dbService.AddStaff(newStaff);

        var staffList = _dbService.GetAllStaff();
        var added = staffList.FirstOrDefault(s => s.Name == "테스트간호사");
        Assert.NotNull(added);
        Assert.Equal(NurseRole.General, added.Role);
        Assert.Equal(1, added.TeamId);
        Assert.Equal("1팀", added.TeamDisplayName);
        Assert.Equal(3, added.MaxConsecutiveDays);

        // Update
        added.Name = "수정간호사";
        added.Role = NurseRole.Leader;
        _dbService.UpdateStaff(added);

        var updated = _dbService.GetAllStaff().FirstOrDefault(s => s.Id == added.Id);
        Assert.NotNull(updated);
        Assert.Equal("수정간호사", updated.Name);
        Assert.Equal(NurseRole.Leader, updated.Role);

        // Delete
        _dbService.DeleteStaff(added.Id);
        var deleted = _dbService.GetAllStaff().FirstOrDefault(s => s.Id == added.Id);
        Assert.Null(deleted);
    }

    [Fact]
    public void WantedOff_AddUpdateAndClear_WorksCorrectly()
    {
        var staff = _dbService.GetAllStaff().First();

        _dbService.SetWantedOff(staff.Id, 2026, 7, 10, ShiftCodes.Off);
        _dbService.SetWantedOff(staff.Id, 2026, 7, 15, ShiftCodes.Off);

        var list = _dbService.GetWantedOffs(2026, 7);
        Assert.Equal(2, list.Count);

        _dbService.RemoveWantedOff(staff.Id, 2026, 7, 10);
        list = _dbService.GetWantedOffs(2026, 7);
        Assert.Single(list);
        Assert.Equal(15, list[0].Day);

        _dbService.ClearWantedOffs(2026, 7);
        list = _dbService.GetWantedOffs(2026, 7);
        Assert.Empty(list);
    }

    [Fact]
    public void SavedScheduleAndCarryover_WorksCorrectly()
    {
        var staff = _dbService.GetAllStaff();
        var staff1 = staff[0];

        var assignments = new Dictionary<uint, Dictionary<int, string>>
        {
            [staff1.Id] = new()
            {
                [28] = ShiftCodes.Day,
                [29] = ShiftCodes.Day,
                [30] = ShiftCodes.Night,
                [31] = ShiftCodes.Night
            }
        };

        _dbService.ReplaceSavedSchedule(2026, 5, assignments);

        var loaded = _dbService.GetSavedSchedule(2026, 5);
        Assert.Equal(4, loaded.Count);

        // Calculate carryover for June 2026
        var carryover = _dbService.GetCarryover(2026, 6, [staff1]);
        Assert.True(carryover.ContainsKey(staff1.Id));

        var c1 = carryover[staff1.Id];
        Assert.Equal(4, c1.ConsecutiveWorkDaysAtMonthEnd);
        Assert.Equal(2, c1.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(0, c1.OffDaysAfterLastNightAtMonthEnd);
    }

    private static Dictionary<uint, Dictionary<int, string>> MonthOf(string shift, int days = 30) => new()
    {
        [1] = Enumerable.Range(1, days).ToDictionary(d => d, _ => shift),
        [2] = Enumerable.Range(1, days).ToDictionary(d => d, _ => ShiftCodes.Off),
    };

    private static List<(uint StaffMemberId, int Day, string ShiftCode)> Cells(List<ConfirmedScheduleEntity> rows) =>
        rows.Select(r => (r.StaffMemberId, r.Day, r.ShiftCode)).ToList();

    private void Raw(params string[] statements)
    {
        using var db = new SQLiteDatabase(new SQLiteOptionsBuilder(_testDbPath).Build());
        db.OpenConnection();
        foreach (var statement in statements)
        {
            db.Execute(statement);
        }
    }

    [Fact]
    public void HasSavedSchedule_IsPerMonth()
    {
        Assert.False(_dbService.HasSavedSchedule(2026, 5));

        _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Day, 31));

        Assert.True(_dbService.HasSavedSchedule(2026, 5));
        Assert.False(_dbService.HasSavedSchedule(2026, 6));
        Assert.False(_dbService.HasSavedSchedule(2025, 5));
    }

    [Fact]
    public void ReplaceSavedSchedule_ReplacesOnlyThatMonthAndStoresNoManualMark()
    {
        _dbService.ReplaceSavedSchedule(2026, 4, MonthOf(ShiftCodes.Night));
        _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Day, 31));

        _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Evening, 31));

        var may = _dbService.GetSavedSchedule(2026, 5);
        Assert.Equal(62, may.Count);
        Assert.Equal(31, may.Count(r => r.ShiftCode == ShiftCodes.Evening));
        Assert.DoesNotContain(may, r => r.ShiftCode == ShiftCodes.Day);
        Assert.All(may, r => Assert.False(r.IsManualEdit));
        Assert.Equal(30, _dbService.GetSavedSchedule(2026, 4).Count(r => r.ShiftCode == ShiftCodes.Night));
    }

    [Fact]
    public void ReplaceSavedSchedule_FailureHalfway_KeepsTheOldRosterAndRaises()
    {
        _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Day, 31));
        var before = Cells(_dbService.GetSavedSchedule(2026, 5));
        // 20일 칸을 넣는 순간 실패시켜, 이전 근무표를 지운 뒤 일부만 넣은 상태를 만든다.
        Raw("CREATE TRIGGER FailOnDay20 BEFORE INSERT ON ConfirmedScheduleEntity WHEN NEW.Day = 20 BEGIN SELECT RAISE(ABORT, '저장 실패 시험'); END");

        Assert.ThrowsAny<Exception>(() => _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Night, 31)));

        Assert.Equal(before, Cells(_dbService.GetSavedSchedule(2026, 5)));
        Assert.True(_dbService.HasSavedSchedule(2026, 5));

        // 실패한 트랜잭션이 남아 있지 않아 다음 저장이 된다.
        Raw("DROP TRIGGER FailOnDay20");
        _dbService.ReplaceSavedSchedule(2026, 5, MonthOf(ShiftCodes.Night, 31));
        Assert.Equal(31, _dbService.GetSavedSchedule(2026, 5).Count(r => r.ShiftCode == ShiftCodes.Night));
    }

    // beta.1과 1.0.0이 만든 파일. 확정 단계가 있던 버전의 표 정의 그대로다(IsManualEdit은 NOT NULL, 기본값 없음).
    private const string OldConfirmedTable =
        "CREATE TABLE \"ConfirmedScheduleEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Year\" INTEGER NOT NULL, \"Month\" INTEGER NOT NULL, \"StaffMemberId\" INTEGER NOT NULL, \"Day\" INTEGER NOT NULL, \"ShiftCode\" TEXT NOT NULL, \"IsManualEdit\" INTEGER NOT NULL, \"Note\" TEXT NULL)";

    [Fact]
    public void DatabaseCreatedByEarlierVersions_ShowsItsConfirmedRosterAsSavedAndStaysOpenableByThem()
    {
        _dbService.Dispose();
        File.Delete(_testDbPath);
        Raw(
            "CREATE TABLE \"StaffMemberEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL, \"Role\" INTEGER NOT NULL, \"TeamId\" INTEGER NOT NULL, \"MaxConsecutiveDays\" INTEGER NOT NULL)",
            "INSERT INTO StaffMemberEntity (Name, Role, TeamId, MaxConsecutiveDays) VALUES ('김수간', 0, 0, 4)",
            OldConfirmedTable,
            "CREATE INDEX \"Idx_Schedule_YearMonthStaff\" ON \"ConfirmedScheduleEntity\" (\"Year\")",
            "INSERT INTO ConfirmedScheduleEntity (Year, Month, StaffMemberId, Day, ShiftCode, IsManualEdit) VALUES (2026, 4, 1, 29, 'N', 0)",
            "INSERT INTO ConfirmedScheduleEntity (Year, Month, StaffMemberId, Day, ShiftCode, IsManualEdit) VALUES (2026, 4, 1, 30, 'N', 1)");

        using (var reopened = new DatabaseService(_testDbPath))
        {
            Assert.True(reopened.HasSavedSchedule(2026, 4));
            Assert.Equal([(1u, 29, "N"), (1u, 30, "N")], Cells(reopened.GetSavedSchedule(2026, 4)));
            Assert.Equal(2, reopened.GetCarryover(2026, 5, reopened.GetAllStaff())[1].ConsecutiveNightsAtMonthEnd);

            reopened.ReplaceSavedSchedule(2026, 4, new() { [1] = new() { [30] = ShiftCodes.Day } });
            Assert.Equal([(1u, 30, "D")], Cells(reopened.GetSavedSchedule(2026, 4)));
        }

        // 표 정의가 그대로라 이전 버전이 같은 파일을 열고 쓸 수 있다.
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_testDbPath).Build());
        raw.OpenConnection();
        Assert.Equal(OldConfirmedTable, raw.Query<string>("SELECT sql FROM sqlite_master WHERE name = 'ConfirmedScheduleEntity'").Single());
        raw.Execute("INSERT INTO ConfirmedScheduleEntity (Year, Month, StaffMemberId, Day, ShiftCode, IsManualEdit) VALUES (2026, 6, 1, 1, 'D', 0)");
    }

    [Fact]
    public void NewDatabase_CreatesTheSameConfirmedTableEarlierVersionsUse()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_testDbPath).Build());
        raw.OpenConnection();

        Assert.Equal(OldConfirmedTable, raw.Query<string>("SELECT sql FROM sqlite_master WHERE name = 'ConfirmedScheduleEntity'").Single());
    }

    public void Dispose()
    {
        _dbService.Dispose();
        if (File.Exists(_testDbPath))
        {
            try { File.Delete(_testDbPath); } catch { }
        }
    }
}

