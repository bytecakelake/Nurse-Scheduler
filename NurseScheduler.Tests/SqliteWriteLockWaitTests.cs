using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
/// 읽기 후 쓰기를 하는 메서드 전부를 검증한다. 대기 여부는 고정 시간과 비교하지 않고 홀더가 잠금을 놓기
/// 직전 시각(<see cref="SqliteWriteLockWaitTests.LockHolder.ReleaseStamp"/>)과 비교한다: 잠금이 잡힌 뒤에
/// 부르고, 잠금이 풀리기 전에 끝나면 기다리지 않은 것이다.
/// </summary>
public class SqliteWriteLockWaitTests : IDisposable
{
    // 성공 경로에서 잠금을 잡고 있을 시간. 열 장이 넘는 테스트가 기다리는 길이이므로 짧게 유지한다.
    private const int HoldMilliseconds = 500;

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

    /// <summary>잠금을 잡은 뒤에 부른 쓰기가 잠금이 풀린 뒤에 끝났는지 본다. 그 전에 끝났으면 기다리지 않은 것이다.</summary>
    private static void AssertWaitedForLock(long ended, LockHolder holder)
    {
        double millisecondsBeforeRelease = (holder.ReleaseStamp - ended) * 1000.0 / Stopwatch.Frequency;
        Assert.True(ended >= holder.ReleaseStamp, $"잠금이 풀리기 {millisecondsBeforeRelease:F1}ms 전에 끝났다");
    }

    [Fact]
    public void SetSetting_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.SetSetting("relax-mode", "mid");
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Equal("mid", _db.GetSettings()["relax-mode"]);
    }

    [Fact]
    public void UpdateStaff_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var staff = _db.GetAllStaff().First(s => s.Id == 1);
        staff.Name = "잠금대기";
        var error = _db.UpdateStaff(staff);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Equal("잠금대기", _db.GetAllStaff().First(s => s.Id == 1).Name);
    }

    [Fact]
    public void RetireStaff_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.RetireStaff(1, 2026, 5);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.True(_db.GetAllStaff().First(s => s.Id == 1).IsRetired);
    }

    [Fact]
    public void ReinstateStaff_WaitsForOtherConnectionsWriteLock()
    {
        _db.RetireStaff(1, 2026, 5);
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.ReinstateStaff(1);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.False(_db.GetAllStaff().First(s => s.Id == 1).IsRetired);
    }

    [Fact]
    public void AddTeam_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.AddTeam("3팀");
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Contains(_db.GetTeams(), t => !t.IsDeleted && t.Name == "3팀");
    }

    [Fact]
    public void RenameTeam_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.RenameTeam(1, "제1팀");
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Contains(_db.GetTeams(), t => t.Id == 1 && t.Name == "제1팀");
    }

    [Fact]
    public void DeleteTeam_WaitsForOtherConnectionsWriteLock()
    {
        Assert.Null(_db.AddTeam("임시팀"));
        int teamId = _db.GetTeams().First(t => t.Name == "임시팀").Id;
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.DeleteTeam(teamId);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.DoesNotContain(_db.GetTeams(), t => t.Id == teamId);
    }

    [Fact]
    public void SaveTeams_WaitsForOtherConnectionsWriteLock()
    {
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        List<TeamEdit> edits = [new(1, "제1팀"), new(2, "2팀"), new(null, "3팀")];
        var error = _db.SaveTeams(edits);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Equal(new[] { "제1팀", "2팀", "3팀" },
            _db.GetTeams().Where(t => !t.IsDeleted).Select(t => t.Name).ToList());
    }

    [Fact]
    public void DeleteStaff_WaitsForOtherConnectionsWriteLock()
    {
        Assert.Null(_db.RetireStaff(10, 2026, 4));
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.DeleteStaff(10);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.Equal(9, _db.GetAllStaff().Count);
        Assert.DoesNotContain(_db.GetAllStaff(), s => s.Id == 10);
    }

    [Fact]
    public void ResetSettings_WaitsForOtherConnectionsWriteLock()
    {
        _db.SetSetting("relax-mode", "mid");
        using var holder = LockHolder.HoldFor(_dbPath, HoldMilliseconds);

        var error = _db.ResetSettings("테스트", ["relax-mode"]);
        long ended = Stopwatch.GetTimestamp();

        Assert.Null(error);
        AssertWaitedForLock(ended, holder);
        Assert.False(_db.GetSettings().ContainsKey("relax-mode"));
    }

    /// <summary>
    /// 별도 연결이 쓰기 잠금을 잡고 있는 홀더. 생성자가 잠금을 잡은 뒤에 돌아오므로 잠금이 잡혔는지 따로
    /// 기다릴 필요가 없다. 유한 시간 뒤에 풀거나 Dispose에서 푼다. <see cref="ReleaseStamp"/>는 잠금을
    /// 놓기 직전 시각이라, 잠금을 기다린 작업은 이 시각 이후에 끝난다.
    /// </summary>
    private sealed class LockHolder : IDisposable
    {
        private readonly SQLiteDatabase _blocker;
        private readonly CancellationTokenSource _release = new();
        private readonly Task _releaser;

        private LockHolder(string dbPath, int? holdMilliseconds)
        {
            _blocker = new SQLiteDatabase(new SQLiteOptionsBuilder(dbPath).Build());
            _blocker.OpenConnection();
            _blocker.Pragmas.BusyTimeout = 10_000;
            _blocker.Execute("BEGIN IMMEDIATE");
            _blocker.Execute("UPDATE StaffMemberEntity SET MaxConsecutiveDays = MaxConsecutiveDays");
            _releaser = Task.Run(() =>
            {
                _release.Token.WaitHandle.WaitOne(holdMilliseconds ?? Timeout.Infinite);
                ReleaseStamp = Stopwatch.GetTimestamp();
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

        /// <summary><paramref name="milliseconds"/> 동안 쓰기 잠금을 잡고 있는 홀더.</summary>
        public static LockHolder HoldFor(string dbPath, int milliseconds) => new(dbPath, milliseconds);

        /// <summary>Dispose할 때까지 쓰기 잠금을 잡고 있는 홀더(시간 초과 검증용).</summary>
        public static LockHolder HoldUntilDisposed(string dbPath) => new(dbPath, null);

        /// <summary>잠금을 놓기 직전의 <see cref="Stopwatch"/> 시각.</summary>
        public long ReleaseStamp { get; private set; }

        public void Dispose()
        {
            _release.Cancel();
            _releaser.Wait(TimeSpan.FromSeconds(5));
            _release.Dispose();
        }
    }

    [Fact]
    public void ResetSettings_Timeout_ReturnsErrorAndWritesNothing()
    {
        _db.SetSetting("relax-mode", "mid");
        _db.SetSetting("solver-effort", "high");
        using var holder = LockHolder.HoldUntilDisposed(_dbPath);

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
        using var holder = LockHolder.HoldUntilDisposed(_dbPath);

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
