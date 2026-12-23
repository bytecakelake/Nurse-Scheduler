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
            Team = NurseTeam.Team1,
            MaxConsecutiveDays = 3
        };
        _dbService.AddStaff(newStaff);

        var staffList = _dbService.GetAllStaff();
        var added = staffList.FirstOrDefault(s => s.Name == "테스트간호사");
        Assert.NotNull(added);
        Assert.Equal(NurseRole.General, added.Role);
        Assert.Equal(NurseTeam.Team1, added.Team);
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
    public void ConfirmedScheduleAndCarryover_WorksCorrectly()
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

        _dbService.SaveConfirmedSchedule(2026, 5, assignments);

        var loaded = _dbService.GetConfirmedSchedule(2026, 5);
        Assert.Equal(4, loaded.Count);

        // Calculate carryover for June 2026
        var carryover = _dbService.GetCarryover(2026, 6, [staff1]);
        Assert.True(carryover.ContainsKey(staff1.Id));

        var c1 = carryover[staff1.Id];
        Assert.Equal(4, c1.ConsecutiveWorkDaysAtMonthEnd);
        Assert.Equal(2, c1.ConsecutiveNightsAtMonthEnd);
        Assert.Equal(0, c1.OffDaysAfterLastNightAtMonthEnd);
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

