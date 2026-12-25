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

/// <summary>퇴사(마지막 근무 달)의 저장: 퇴사와 되돌리기, 재직 중인 직원 삭제 금지.</summary>
public class StaffRetirementStorageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_retire_{Guid.NewGuid():N}.db");

    private const string StaffRows =
        "SELECT Id || '|' || Name || '|' || Role || '|' || TeamId || '|' || MaxConsecutiveDays FROM StaffMemberEntity ORDER BY Id";

    public void Dispose()
    {
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private List<T> Query<T>(string sql)
    {
        using var db = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build());
        db.OpenConnection();
        return db.Query<T>(sql);
    }

    [Fact]
    public void ReopeningTheDatabase_KeepsWhoRetired()
    {
        using (var first = TestRosters.OpenWithStaff(_path))
        {
            Assert.Null(first.RetireStaff(3, 2026, 12));
        }

        using var second = TestRosters.OpenWithStaff(_path);
        Assert.Equal(202612, second.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.Equal(9, second.GetAllStaff().Count(s => s.LastWorkMonth is null));
        Assert.Equal(202612, Query<int>("SELECT LastWorkMonth FROM StaffMemberEntity WHERE Id = 3").Single());
    }

    [Fact]
    public void NewDatabase_HasEveryoneWorking()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        Assert.All(db.GetAllStaff(), s => Assert.Null(s.LastWorkMonth));
    }

    [Fact]
    public void Retire_StoresTheLastMonth_ChangesItOnRetiringAgain_AndReinstateUndoesIt()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var target = db.GetAllStaff().First(s => s.Role == NurseRole.General);

        Assert.Null(db.RetireStaff(target.Id, 2026, 12));
        Assert.Equal(202612, Query<int>($"SELECT LastWorkMonth FROM StaffMemberEntity WHERE Id = {target.Id}").Single());
        Assert.True(db.GetAllStaff().Single(s => s.Id == target.Id).IsRetired);

        Assert.Null(db.RetireStaff(target.Id, 2027, 3)); // 마지막 근무 달을 바꾼다.
        var again = db.GetAllStaff().Single(s => s.Id == target.Id);
        Assert.Equal(202703, again.LastWorkMonth);
        Assert.Equal("2027년 3월", again.LastWorkMonthLabel);

        Assert.Null(db.ReinstateStaff(target.Id));
        Assert.Null(db.GetAllStaff().Single(s => s.Id == target.Id).LastWorkMonth);
        Assert.Null(db.ReinstateStaff(target.Id)); // 재직 중인 직원에게는 아무 일도 하지 않는다.
        Assert.Null(db.GetAllStaff().Single(s => s.Id == target.Id).LastWorkMonth);
    }

    [Fact]
    public void Update_ChangesOnlyNameRoleTeamAndMaxDays_AndLeavesTheStoredLastMonthAlone()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var loaded = db.GetAllStaff().First(s => s.Role == NurseRole.General && s.TeamId == 1);
        Assert.Null(db.RetireStaff(loaded.Id, 2026, 12)); // 고치는 화면이 사람을 읽은 뒤에 퇴사 처리한다.

        loaded.Name = "고친이름";
        loaded.Role = NurseRole.Newbie;
        loaded.TeamId = 2;
        loaded.MaxConsecutiveDays = 3;
        Assert.Null(db.UpdateStaff(loaded));

        var stored = db.GetAllStaff().Single(s => s.Id == loaded.Id);
        Assert.Equal(("고친이름", NurseRole.Newbie, 2, 3), (stored.Name, stored.Role, stored.TeamId, stored.MaxConsecutiveDays));
        Assert.Equal(202612, stored.LastWorkMonth);
    }

    [Fact]
    public void Update_OfSomeoneReinstatedMeanwhile_DoesNotRetireThemAgain()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        Assert.Null(db.RetireStaff(3, 2026, 12));
        var loaded = db.GetAllStaff().Single(s => s.Id == 3); // 퇴사한 직원을 읽어 고치기 시작한다.
        Assert.Null(db.ReinstateStaff(3));

        loaded.Name = "고친이름";
        Assert.Null(db.UpdateStaff(loaded));

        var stored = db.GetAllStaff().Single(s => s.Id == 3);
        Assert.Equal("고친이름", stored.Name);
        Assert.Null(stored.LastWorkMonth);
    }

    [Fact]
    public void Update_OfAPersonWhoIsGone_SaysNotFoundAndRecreatesNobody()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var loaded = db.GetAllStaff().First();
        int count = db.GetAllStaff().Count;
        Assert.Null(db.RetireStaff(loaded.Id, 2026, 1));
        Assert.Null(db.DeleteStaff(loaded.Id));

        Assert.Equal(StaffErrors.NotFoundCode, db.UpdateStaff(loaded)?.Code);
        Assert.Equal(count - 1, db.GetAllStaff().Count);
    }

    [Fact]
    public void Add_AlwaysCreatesSomeoneWhoWorks_EvenIfTheGivenPersonHasALastMonth()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var added = new StaffMemberEntity { Name = "새사람", TeamId = 1, LastWorkMonth = 202601 };

        Assert.Null(db.AddStaff(added));

        Assert.Null(db.GetAllStaff().Single(s => s.Name == "새사람").LastWorkMonth);
    }

    [Fact]
    public void Retire_KeepsEverythingElseOfThePersonAndNobodyElse()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var all = db.GetAllStaff();
        var target = all.First(s => s.Role == NurseRole.Newbie);
        db.SetWantedOff(target.Id, 2026, 5, 3);
        db.ReplaceSavedSchedule(2026, 5, new() { [target.Id] = new() { [1] = ShiftCodes.Day } });
        string before = string.Join(";", Query<string>(StaffRows));

        Assert.Null(db.RetireStaff(target.Id, 2026, 4)); // 5월 근무표보다 앞선 달까지만 근무한 것으로 처리해도 기록은 지우지 않는다.

        Assert.Single(db.GetWantedOffs(2026, 5));
        Assert.Single(db.GetSavedSchedule(2026, 5));
        Assert.Equal(before, string.Join(";", Query<string>(StaffRows)));
        Assert.Equal(all.Count - 1, db.GetAllStaff().Count(s => s.LastWorkMonth is null));
        Assert.Equal(target.Name, db.GetAllStaff().Single(s => s.Id == target.Id).Name);
    }

    [Theory]
    [InlineData(2026, 0)]
    [InlineData(2026, 13)]
    [InlineData(2026, -1)]
    [InlineData(0, 5)]
    [InlineData(-3, 5)]
    [InlineData(10000, 5)]
    public void Retire_RejectsAMonthThatDoesNotExist_AndChangesNothing(int year, int month)
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var target = db.GetAllStaff().First();

        var error = db.RetireStaff(target.Id, year, month);

        Assert.Equal(StaffErrors.LastWorkMonthInvalidCode, error!.Code);
        Assert.Equal(target.Id, error.Log["staffId"]);
        Assert.Null(db.GetAllStaff().Single(s => s.Id == target.Id).LastWorkMonth);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2026, 1)]
    [InlineData(9999, 12)]
    public void Retire_AcceptsAnyRealMonth_FarInThePastOrTheFuture(int year, int month)
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var target = db.GetAllStaff().First();

        Assert.Null(db.RetireStaff(target.Id, year, month));

        Assert.Equal(StaffRoster.MonthKey(year, month), db.GetAllStaff().Single(s => s.Id == target.Id).LastWorkMonth);
    }

    [Fact]
    public void RetireAndReinstate_OfAPersonWhoIsGone_SayNotFound()
    {
        using var db = TestRosters.OpenWithStaff(_path);

        Assert.Equal(StaffErrors.NotFoundCode, db.RetireStaff(999, 2026, 5)!.Code);
        Assert.Equal(StaffErrors.NotFoundCode, db.ReinstateStaff(999)!.Code);
        Assert.All(db.GetAllStaff(), s => Assert.Null(s.LastWorkMonth));
    }

    [Fact]
    public void Delete_OfAnActivePerson_IsRefusedAndDeletesNothing()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var target = db.GetAllStaff().First(s => s.Role == NurseRole.General);
        db.SetWantedOff(target.Id, 2026, 5, 3);
        db.ReplaceSavedSchedule(2026, 5, new() { [target.Id] = new() { [1] = ShiftCodes.Day } });

        var error = db.DeleteStaff(target.Id);

        Assert.Equal(StaffErrors.DeleteActiveCode, error!.Code);
        Assert.Equal(target.Id, error.Log["staffId"]);
        Assert.DoesNotContain(target.Name, error.Log.Values.Select(v => v.ToString()));
        Assert.Contains(db.GetAllStaff(), s => s.Id == target.Id);
        Assert.Single(db.GetWantedOffs(2026, 5));
        Assert.Single(db.GetSavedSchedule(2026, 5));
    }

    [Fact]
    public void Delete_OfARetiredPerson_RemovesThePersonWantedOffsAndRecords_ButNobodyElses()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var staff = db.GetAllStaff();
        var target = staff[1];
        var other = staff[2];
        foreach (var member in new[] { target, other })
        {
            db.SetWantedOff(member.Id, 2026, 5, 3);
        }

        db.ReplaceSavedSchedule(2026, 5, new()
        {
            [target.Id] = new() { [1] = ShiftCodes.Day },
            [other.Id] = new() { [1] = ShiftCodes.Day },
        });
        Assert.Null(db.RetireStaff(target.Id, 2026, 5));

        Assert.Null(db.DeleteStaff(target.Id));

        Assert.DoesNotContain(db.GetAllStaff(), s => s.Id == target.Id);
        Assert.Equal(other.Id, db.GetWantedOffs(2026, 5).Single().StaffMemberId);
        Assert.Equal(other.Id, db.GetSavedSchedule(2026, 5).Single().StaffMemberId);
    }

    [Fact]
    public void Delete_AfterUndoingTheRetirement_IsRefusedAgain()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var target = db.GetAllStaff().First();
        Assert.Null(db.RetireStaff(target.Id, 2026, 5));
        Assert.Null(db.ReinstateStaff(target.Id));

        Assert.Equal(StaffErrors.DeleteActiveCode, db.DeleteStaff(target.Id)!.Code);

        Assert.Contains(db.GetAllStaff(), s => s.Id == target.Id);
    }

    [Fact]
    public void Delete_OfAPersonWhoIsAlreadyGone_ChangesNothing()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        int count = db.GetAllStaff().Count;

        Assert.Null(db.DeleteStaff(999));

        Assert.Equal(count, db.GetAllStaff().Count);
    }

    [Fact]
    public void SavedMonthsOf_ListsEveryMonthThePersonHasRecordsIn_InOrder()
    {
        using var db = TestRosters.OpenWithStaff(_path);
        var staff = db.GetAllStaff();
        db.ReplaceSavedSchedule(2026, 12, new() { [staff[0].Id] = new() { [1] = ShiftCodes.Day }, [staff[1].Id] = new() { [1] = ShiftCodes.Day } });
        db.ReplaceSavedSchedule(2026, 3, new() { [staff[0].Id] = new() { [1] = ShiftCodes.Day, [2] = ShiftCodes.Day } });
        db.ReplaceSavedSchedule(2027, 1, new() { [staff[1].Id] = new() { [1] = ShiftCodes.Day } });

        Assert.Equal([202603, 202612], db.GetSavedMonthsOf(staff[0].Id));
        Assert.Equal([202612, 202701], db.GetSavedMonthsOf(staff[1].Id));
        Assert.Empty(db.GetSavedMonthsOf(staff[2].Id));
    }
}
