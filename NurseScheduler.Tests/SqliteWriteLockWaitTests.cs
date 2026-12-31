using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 다른 연결이 쓰기 잠금을 잡고 있는 동안 읽기 후 쓰기 트랜잭션은 잠금이 풀릴 때까지 기다렸다 성공해야 한다(#54).
/// 지연 SAVEPOINT가 읽기를 먼저 하고 쓰기 잠금으로 승격하면 busy handler를 기다리지 않고 바로 실패한다.
/// </summary>
public class SqliteWriteLockWaitTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"test_ns_lock_{Guid.NewGuid():N}.db");
    private readonly DatabaseService _db;

    public SqliteWriteLockWaitTests()
    {
        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        TryDelete(_dbPath);
        TryDelete(_dbPath + "-journal");
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>별도 연결이 쓰기 잠금을 잡고 <paramref name="milliseconds"/> 동안 유지한 뒤 풀고 닫는다.</summary>
    private static void HoldWriteLock(string dbPath, int milliseconds)
    {
        var blocker = new SQLiteDatabase(new SQLiteOptionsBuilder(dbPath).Build());
        blocker.OpenConnection();
        blocker.Pragmas.BusyTimeout = 10_000;
        blocker.Execute("BEGIN IMMEDIATE");
        blocker.Execute("UPDATE StaffMemberEntity SET MaxConsecutiveDays = MaxConsecutiveDays");
        _ = Task.Run(() =>
        {
            Thread.Sleep(milliseconds);
            try
            {
                blocker.Execute("COMMIT");
            }
            finally
            {
                blocker.Dispose();
            }
        });
    }

    [Fact]
    public void SetSetting_WaitsForOtherConnectionsWriteLock()
    {
        HoldWriteLock(_dbPath, 500);
        Thread.Sleep(150); // 잠금이 잡혔는지 확인할 시간

        var stopwatch = Stopwatch.StartNew();
        var error = _db.SetSetting("relax-mode", "mid");

        Assert.Null(error);
        Assert.True(stopwatch.ElapsedMilliseconds >= 300, $"기다리지 않고 {stopwatch.ElapsedMilliseconds}ms에 실패했거나 돌아왔다");
        Assert.Equal("mid", _db.GetSettings()["relax-mode"]);
    }

    [Fact]
    public void UpdateStaff_WaitsForOtherConnectionsWriteLock()
    {
        HoldWriteLock(_dbPath, 500);
        Thread.Sleep(150);

        var staff = _db.GetAllStaff().First(s => s.Id == 1);
        staff.Name = "잠금대기";
        var stopwatch = Stopwatch.StartNew();

        var error = _db.UpdateStaff(staff);

        Assert.Null(error);
        Assert.True(stopwatch.ElapsedMilliseconds >= 300, $"기다리지 않고 {stopwatch.ElapsedMilliseconds}ms에 실패했거나 돌아왔다");
        Assert.Equal("잠금대기", _db.GetAllStaff().First(s => s.Id == 1).Name);
    }

    [Fact]
    public void RetireStaff_WaitsForOtherConnectionsWriteLock()
    {
        HoldWriteLock(_dbPath, 500);
        Thread.Sleep(150);

        var stopwatch = Stopwatch.StartNew();
        var error = _db.RetireStaff(1, 2026, 5);

        Assert.Null(error);
        Assert.True(stopwatch.ElapsedMilliseconds >= 300, $"기다리지 않고 {stopwatch.ElapsedMilliseconds}ms에 실패했거나 돌아왔다");
    }

    [Fact]
    public void ReinstateStaff_WaitsForOtherConnectionsWriteLock()
    {
        _db.RetireStaff(1, 2026, 5);
        HoldWriteLock(_dbPath, 500);
        Thread.Sleep(150);

        var stopwatch = Stopwatch.StartNew();
        var error = _db.ReinstateStaff(1);

        Assert.Null(error);
        Assert.True(stopwatch.ElapsedMilliseconds >= 300, $"기다리지 않고 {stopwatch.ElapsedMilliseconds}ms에 실패했거나 돌아왔다");
    }

    /// <summary>busy handler 대기 시간(10초)보다 오래 쓰기 잠금을 잡고 있는 다른 연결. 쓰면 Dispose에서 푼다.</summary>
    private sealed class LockHolder : IDisposable
    {
        private readonly SQLiteDatabase _blocker;
        private readonly ManualResetEventSlim _release = new(false);

        public LockHolder(string dbPath)
        {
            _blocker = new SQLiteDatabase(new SQLiteOptionsBuilder(dbPath).Build());
            _blocker.OpenConnection();
            _blocker.Pragmas.BusyTimeout = 10_000;
            _blocker.Execute("BEGIN IMMEDIATE");
            _blocker.Execute("UPDATE StaffMemberEntity SET MaxConsecutiveDays = MaxConsecutiveDays");
            _ = Task.Run(() =>
            {
                _release.Wait();
                try
                {
                    _blocker.Execute("COMMIT");
                }
                finally
                {
                    _blocker.Dispose();
                }
            });
        }

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    [Fact]
    public void ResetSettings_Timeout_ReturnsErrorAndWritesNothing()
    {
        _db.SetSetting("relax-mode", "mid");
        _db.SetSetting("solver-effort", "high");
        using var holder = new LockHolder(_dbPath);

        var stopwatch = Stopwatch.StartNew();
        var error = _db.ResetSettings("테스트", ["relax-mode", "solver-effort"]);

        Assert.True(stopwatch.ElapsedMilliseconds >= 9_000, $"초과를 {stopwatch.ElapsedMilliseconds}ms에 알았다");
        Assert.NotNull(error);
        Assert.Equal(SettingsErrors.SaveFailedCode, error.Code);
        // 부분 쓰기가 없다: 두 설정 모두 원래 값이 남는다.
        var settings = _db.GetSettings();
        Assert.Equal("mid", settings["relax-mode"]);
        Assert.Equal("high", settings["solver-effort"]);
    }

    [Fact]
    public void UpdateStaff_Timeout_ReturnsErrorAndWritesNothing()
    {
        using var holder = new LockHolder(_dbPath);

        var staff = _db.GetAllStaff().First(s => s.Id == 1);
        string originalName = staff.Name;
        staff.Name = "초과시도";
        var stopwatch = Stopwatch.StartNew();
        var error = _db.UpdateStaff(staff);

        Assert.True(stopwatch.ElapsedMilliseconds >= 9_000, $"초과를 {stopwatch.ElapsedMilliseconds}ms에 알았다");
        Assert.NotNull(error);
        Assert.Equal(StaffErrors.SaveFailedCode, error.Code);
        Assert.Equal(originalName, _db.GetAllStaff().First(s => s.Id == 1).Name);
    }
}
