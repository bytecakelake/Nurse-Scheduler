using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.Services.Update;
using NurseScheduler.ViewModels;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Enums;
using SQLite.Framework.Exceptions;
using Velopack;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 진단 로그. 모든 시험은 임시 폴더에만 쓰고 사용자 폴더(<see cref="DiagnosticLog.DefaultFolder"/>)는 건드리지 않는다.
/// 쓰기는 별도 스레드가 하므로 읽기 전에 <see cref="DiagnosticLog.Flush"/>로 기다린다. 시간에 기대지 않는다.
/// </summary>
public sealed class DiagnosticLogTests : IDisposable
{
    private static readonly DateTimeOffset Moment = new(2026, 12, 24, 10, 15, 30, 123, TimeSpan.FromHours(9));

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"diag_{Guid.NewGuid()}", "logs");

    public void Dispose()
    {
        string root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private DiagnosticLog Open(
        int maxFileBytes = DiagnosticLog.DefaultMaxFileBytes,
        int maxTotalBytes = DiagnosticLog.DefaultMaxTotalBytes,
        Func<int>? retryDelay = null, Action<string>? delete = null, int maintenanceMs = 60_000) =>
        new(_folder, maxFileBytes, maxTotalBytes, () => Moment, retryDelay ?? (() => 0), delete, maintenanceMs);

    private static string ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    // 오래된 파일부터, 지금 파일이 마지막.
    private List<string> Files() =>
        Directory.Exists(_folder)
            ? Directory.GetFiles(_folder, "*.log").OrderBy(path => Path.GetFileName(path).Replace(".log", "", StringComparison.Ordinal), StringComparer.Ordinal).ToList()
            : [];

    private List<string> Lines() =>
        Files().SelectMany(path => ReadShared(path).Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToList();

    private string AllText() => string.Concat(Files().Select(ReadShared));

    private long TotalBytes() => Files().Sum(path => new FileInfo(path).Length);

    [Fact]
    public void OneEventIsOneReadableLine()
    {
        using var log = Open();
        log.Info("generation.test", ("staff", 12), ("ok", true), ("ratio", 1.5), ("text", "a b"));
        log.Warn("update.test");
        Assert.True(log.Flush());

        string pid = Environment.ProcessId.ToString();
        Assert.Equal(
            [
                $"2026-12-24T10:15:30.123+09:00 INFO generation.test pid={pid} staff=12 ok=true ratio=1.5 text=\"a b\"",
                $"2026-12-24T10:15:30.123+09:00 WARN update.test pid={pid}",
            ],
            Lines());
    }

    [Fact]
    public void ValuesCannotBreakTheLineFormat()
    {
        using var log = Open();
        log.Info("bad name\nx=1", ("key with space=\n", "line1\nline2\r\nline3\u2028line4\u2029\u0085\t\"quoted\" \\ back"), ("empty", ""), ("nothing", null));
        log.Info("long", ("value", new string('x', 5000)));
        Assert.True(log.Flush());

        var lines = Lines();
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("2026-12-24T10:15:30.123+09:00 INFO bad_name_x_1 pid=", lines[0]);
        Assert.Contains(" key_with_space__=\"line1\\nline2\\r\\nline3\\u2028line4\\u2029\\u0085\\t\\\"quoted\\\" \\\\ back\" empty=\"\" nothing=null", lines[0]);
        Assert.InRange(lines[1].Length, 1000, LogLine.MaxValueLength + 200);
        Assert.EndsWith("...", lines[1]);
        Assert.DoesNotContain('\r', AllText());
        Assert.DoesNotContain('\u2028', AllText());
    }

    [Fact]
    public void KeepsOnlyTheLimitedTotal_OldestRemovedFirst()
    {
        using var log = Open(maxFileBytes: 1000, maxTotalBytes: 4000);
        for (int i = 0; i < 400; i++)
        {
            log.Info("seq", ("n", i));
        }

        Assert.True(log.Flush());

        Assert.InRange(TotalBytes(), 1, 4000);
        Assert.All(Files(), path => Assert.InRange(new FileInfo(path).Length, 1, 1060));
        Assert.True(Files().Count > 1);
        var numbers = Lines().Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(399, numbers[^1]);
        Assert.True(numbers[0] > 0);
        Assert.Equal(Enumerable.Range(numbers[0], numbers.Count), numbers);
    }

    [Fact]
    public void DefaultLimitsKeepNormalLogVolume()
    {
        Assert.Equal(100 * 1024 * 1024, DiagnosticLog.DefaultMaxTotalBytes);
        Assert.Equal(10 * 1024 * 1024, DiagnosticLog.DefaultMaxFileBytes);
        using var log = Open();
        string filler = new('x', 1000);
        for (int i = 0; i < 6000; i++)
        {
            log.Info("seq", ("n", i), ("filler", filler));
            if (i % 1000 == 999)
            {
                Assert.True(log.Flush(TimeSpan.FromSeconds(60))); // 쌓인 줄 수 한도에 걸리지 않게 기다린다.
            }
        }

        Assert.InRange(TotalBytes(), 6_000_000, DiagnosticLog.DefaultMaxFileBytes);
        Assert.Contains("n=5999 ", Lines()[^1]);
    }

    [Fact]
    public void ContentSurvivesARestart_AndTheLimitStillHolds()
    {
        using (var first = Open(maxFileBytes: 1000, maxTotalBytes: 4000))
        {
            first.Info("before.restart");
        }

        using (var second = Open(maxFileBytes: 1000, maxTotalBytes: 4000))
        {
            second.Info("after.restart");
            Assert.True(second.Flush());
        }

        Assert.Equal(["before.restart", "after.restart"], Lines().Select(l => l.Split(' ')[2]));

        using var third = Open(maxFileBytes: 1000, maxTotalBytes: 4000);
        for (int i = 0; i < 300; i++)
        {
            third.Info("more", ("n", i));
        }

        Assert.True(third.Flush());
        Assert.InRange(TotalBytes(), 1, 4000);
    }

    [Fact]
    public void AnOversizedFolderFromAnOlderRunIsTrimmedOnTheFirstWrite()
    {
        Directory.CreateDirectory(_folder);
        for (int i = 1; i <= 6; i++)
        {
            string archive = Path.Combine(_folder, $"diagnostic-2026010{i}T000000000-1-0000.log");
            File.WriteAllText(archive, new string('a', 900));
            File.SetLastWriteTimeUtc(archive, Moment.UtcDateTime.AddDays(-365 + i));
        }

        using var log = Open(maxFileBytes: 1000, maxTotalBytes: 4000);
        log.Info("now");
        Assert.True(log.Flush());

        Assert.InRange(TotalBytes(), 1, 4000);
        var names = Files().Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("diagnostic-20260101T000000000-1-0000.log", names);
        Assert.Contains("diagnostic-20260106T000000000-1-0000.log", names);
        Assert.Contains(DiagnosticFileStore.ActiveName, names);
    }

    [UiFact]
    public async Task TwoWritersOnOneFolderLoseNothingAndNeverMixLines()
    {
        using var a = Open();
        using var b = Open();
        async Task Write(DiagnosticLog log, string who) => await Task.Run(() =>
        {
            for (int i = 0; i < 300; i++)
            {
                log.Info("two", ("who", who), ("n", i));
            }
        });

        await Task.WhenAll(Write(a, "a"), Write(b, "b"));
        Assert.True(a.Flush());
        Assert.True(b.Flush());

        var lines = Lines();
        Assert.Equal(600, lines.Count);
        Assert.All(lines, line => Assert.Matches(@"^\S+ INFO two pid=\d+ who=[ab] n=\d+$", line));
        foreach (string who in new[] { "a", "b" })
        {
            Assert.Equal(300, lines.Count(line => line.Contains($" who={who} ")));
        }
    }

    [UiFact]
    public async Task TwoWritersWithRollingLoseNothingBeforeRetention()
    {
        using var a = Open(maxFileBytes: 1500, maxTotalBytes: 1_000_000);
        using var b = Open(maxFileBytes: 1500, maxTotalBytes: 1_000_000);
        await Task.WhenAll(
            Task.Run(() => { for (int i = 0; i < 300; i++) { a.Info("two", ("who", "a"), ("n", i)); } }),
            Task.Run(() => { for (int i = 0; i < 300; i++) { b.Info("two", ("who", "b"), ("n", i)); } }));
        Assert.True(a.Flush());
        Assert.True(b.Flush());

        var lines = Lines();
        Assert.True(Files().Count > 1);
        Assert.All(Files(), path => Assert.InRange(new FileInfo(path).Length, 1, 1565));
        Assert.Equal(600, lines.Count);
        Assert.Equal(600, lines.Distinct().Count());
        Assert.All(lines, line => Assert.Matches(@"^\S+ INFO two pid=\d+ who=[ab] n=\d+$", line));
    }

    [Fact]
    public void AFolderThatCannotBeCreatedIsIgnored()
    {
        string root = Path.GetDirectoryName(_folder)!;
        Directory.CreateDirectory(root);
        string blocker = Path.Combine(root, "blocker");
        File.WriteAllText(blocker, "a file where the folder should be");

        using var log = new DiagnosticLog(Path.Combine(blocker, "logs"), now: () => Moment, retryDelay: () => 0);
        log.Info("lost");
        log.Error(new AppError("x.y"));
        log.Fatal("lost.too", new InvalidOperationException());

        Assert.True(log.Flush());
        Assert.Equal("a file where the folder should be", File.ReadAllText(blocker));
    }

    [Fact]
    public void HeldFolderLockPreventsWritingAndReportsDroppedLineAfterRelease()
    {
        Directory.CreateDirectory(_folder);
        using var log = Open();
        using (var held = new FileStream(Path.Combine(_folder, "diagnostic.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None))
        {
            log.Info("blocked");
            Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
            Assert.Empty(Files());
        }

        log.Info("resumed");
        Assert.True(log.Flush());
        Assert.Contains(" INFO resumed ", AllText());
        Assert.Contains(" WARN log.dropped ", AllText());
        Assert.Contains(" queue=0 write=1", AllText());
        Assert.DoesNotContain(" INFO blocked ", AllText());
    }

    [Fact]
    public void ABlockedFileDropsTheBatchAndReportsItOnceWritingResumes()
    {
        string active = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(active);
        using var log = Open();
        log.Info("lost");
        Assert.True(log.Flush());
        Assert.Empty(Lines());

        Directory.Delete(active);
        log.Info("kept");
        Assert.True(log.Flush());

        Assert.Equal(["kept", "log.dropped"], Lines().Select(line => line.Split(' ')[2]));
        Assert.Contains(" queue=0 write=1", AllText());
    }

    [Fact]
    public void AFolderOpenedLateStillGetsLaterEntries()
    {
        using var log = Open();
        log.Info("first");
        Assert.True(log.Flush());
        Directory.Delete(_folder, recursive: true);

        log.Info("second");
        Assert.True(log.Flush());

        Assert.Equal(["second"], Lines().Select(line => line.Split(' ')[2]));
    }

    [Fact]
    public void OffWritesNothingAndCreatesNothing()
    {
        DiagnosticLog.Off.Info("x");
        DiagnosticLog.Off.Error(new AppError("x.y"));
        DiagnosticLog.Off.Fatal("x", new Exception());

        Assert.True(DiagnosticLog.Off.Flush());
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void AfterDispose_NothingIsWrittenAndNothingThrows()
    {
        var log = Open();
        log.Info("kept");
        log.Dispose();

        log.Info("dropped");
        log.Dispose();

        Assert.Equal(["kept"], Lines().Select(line => line.Split(' ')[2]));
    }

    [Fact]
    public void FatalIsOnTheDiskWhenItReturns()
    {
        using var log = Open();
        log.Info("first");

        log.Fatal("app.crash", new InvalidOperationException("secret message"));

        // Flush를 부르지 않고 읽는다: 앱이 곧 죽어도 마지막 줄까지 디스크에 있어야 한다.
        var lines = Lines();
        Assert.Equal(2, lines.Count);
        Assert.Contains(" FATAL app.crash ", lines[1]);
        Assert.Contains("ex0.type=System.InvalidOperationException", lines[1]);
    }

    [Fact]
    public void StartRecordsVersionOsArchitectureAndProcessors()
    {
        using var log = Open();
        log.LogStart();
        log.LogExit(0);
        Assert.True(log.Flush());

        var lines = Lines();
        Assert.Matches(@" INFO app\.start pid=\d+ version=\S+ os=.+ arch=\w+ cpus=\d+$", lines[0]);
        Assert.EndsWith($" cpus={Environment.ProcessorCount}", lines[0]);
        Assert.EndsWith(" INFO app.exit pid=" + Environment.ProcessId + " code=0", lines[1]);
    }

    // ---- 예외와 오류 ----

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    [Fact]
    public void Exceptions_KeepTypeHResultAndStackOfEveryInnerException_ButNeverAMessage()
    {
        var inner = Thrown(new FileNotFoundException("C:\\Users\\김철수\\secret.db 없음"));
        var middle = Thrown(new IOException("middle 김철수 message", inner));
        var outer = Thrown(new InvalidOperationException("outer /home/chulsoo/x.xlsx", middle));

        using var log = Open();
        log.Error("failure", outer);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines());
        Assert.Contains("ex0.type=System.InvalidOperationException ex0.hresult=0x" + outer.HResult.ToString("X8") + " ex0.stack=", line);
        Assert.Contains("ex1.type=System.IO.IOException ex1.hresult=0x" + middle.HResult.ToString("X8"), line);
        Assert.Contains("ex2.type=System.IO.FileNotFoundException ex2.hresult=0x" + inner.HResult.ToString("X8"), line);
        Assert.Contains("DiagnosticLogTests.Thrown(", line); // 호출 위치가 있다.
        foreach (string secret in new[] { "김철수", "secret", "chulsoo", "outer", "middle", "없음", ".xlsx", "C:\\" })
        {
            Assert.DoesNotContain(secret, line);
        }
    }

    private sealed class WithHResult : Exception
    {
        public WithHResult(int hresult) => HResult = hresult;
    }

    [Fact]
    public void HResultIsAlwaysEightHexDigits()
    {
        using var log = Open();
        log.Error("failure", new WithHResult(0x2A));
        Assert.True(log.Flush());

        Assert.Contains(" ex0.hresult=0x0000002A ", Assert.Single(Lines()));
    }

    [Fact]
    public void AggregateExceptions_ListEveryInnerException()
    {
        var aggregate = new AggregateException("agg 김철수", Thrown(new TimeoutException("t")), Thrown(new ArgumentException("a")));

        using var log = Open();
        log.Error("failure", aggregate);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines());
        Assert.Contains("ex0.type=System.AggregateException", line);
        Assert.Contains("ex1.type=System.TimeoutException", line);
        Assert.Contains("ex2.type=System.ArgumentException", line);
        Assert.DoesNotContain("김철수", line);
    }

    [Fact]
    public void LongExceptionChains_AreCapped()
    {
        Exception chain = new InvalidOperationException();
        for (int i = 0; i < 20; i++)
        {
            chain = new InvalidOperationException("x", chain);
        }

        using var log = Open();
        log.Error("failure", chain);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines());
        Assert.Contains($"ex{LogLine.MaxExceptions - 1}.type=", line);
        Assert.DoesNotContain($"ex{LogLine.MaxExceptions}.type=", line);
        Assert.Contains(" ex.more=", line);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [Fact]
    public void StackTraces_DoNotContainSourcePaths()
    {
        string thisFile = ThisFile();
        var exception = Thrown(new InvalidOperationException());
        string stack = LogLine.Stack(exception);
        Assert.DoesNotContain(Path.GetDirectoryName(thisFile)!, stack);

        // 빌드에 따라 소스 위치가 붙지 않을 수 있으므로 붙는 모양은 직접 만든 줄로 확인한다.
        Assert.Equal("A.B(String p) in X.cs:12", LogLine.StripPath(@"at A.B(String p) in C:\Users\홍 길동\src in\X.cs:line 12"));
        Assert.Equal("A.B(String p) in X.cs:12", LogLine.StripPath("   at A.B(String p) in /home/hong/src/X.cs:line 12".Trim()));
        Assert.Equal("A.B() in X.cs", LogLine.StripPath("at A.B() in /home/hong/src/X.cs"));
        Assert.Equal("A.B() + 0x1f", LogLine.StripPath("at A.B() + 0x1f"));
        Assert.Equal("--- End of stack trace from previous location ---", LogLine.StripPath("--- End of stack trace from previous location ---"));
    }

    [Fact]
    public void StackTraces_AreCappedToTwelveFrames()
    {
        static void Recurse(int depth)
        {
            if (depth == 0)
            {
                throw new InvalidOperationException();
            }

            Recurse(depth - 1);
            GC.KeepAlive(depth);
        }

        var exception = Assert.ThrowsAny<Exception>(() => Recurse(40));

        string stack = LogLine.Stack(exception);
        Assert.Equal(LogLine.MaxFrames + 1, stack.Split(" | ").Length);
        Assert.EndsWith(" | ...", stack);
    }

    public static TheoryData<string, AppError, string> AllErrors() => ErrorObjectTests.AllErrors();

    [Theory]
    [MemberData(nameof(AllErrors))]
    public void EveryError_IsRecordedWithItsCodeAndLogValues_ButNothingTheUserSees(string code, AppError error, string screenText)
    {
        using var log = Open();
        log.Error(error);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines());
        Assert.Contains($" ERROR {code} pid=", line);
        Assert.Contains(" severity=Error", line);
        foreach (var (key, value) in error.Log)
        {
            Assert.Contains($" {key}=", line);
            Assert.Contains(LogLine.Value(value), line);
        }

        // 화면에 보이는 값 가운데 로그용 값에 없는 문자열(직원 이름, 경로, 첫 위반 메시지)과 화면 문구, 원인 메시지는 한 글자도 없어야 한다.
        var logged = error.Log.Values.Select(v => v.ToString()).ToHashSet();
        var forbidden = error.Screen.Values.OfType<string>().Where(text => !logged.Contains(text)).ToList();
        forbidden.Add(screenText);
        forbidden.Add(ErrorTexts.Describe(error));
        if (error.Cause is not null)
        {
            forbidden.Add(error.Cause.Message);
        }

        foreach (string text in forbidden.Where(text => text.Length > 0))
        {
            Assert.DoesNotContain(text, line);
        }

        Assert.Equal(error.Cause is not null, line.Contains(" ex0.type="));
    }

    [Fact]
    public void ErrorsWithNamesAndPathsInTheirValues_LeaveNoneOfThemInTheWholeFile()
    {
        var cause = Thrown(new IOException("C:\\근무표\\김수간_5월.xlsx 사용 중", Thrown(new UnauthorizedAccessException("/home/수간/근무표.xlsx"))));
        var violations = new List<ValidationWarning>
        {
            new() { StaffMemberId = 7, StaffName = "김수간", Day = 3, RuleName = "NightRest", Message = "김수간 3일 밤 근무 뒤 휴무 없음", IsHardViolation = true },
            new() { StaffMemberId = 9, StaffName = "이간호", Day = 4, RuleName = "WantedOff", Message = "이간호 4일 희망 휴무 무시", IsHardViolation = true },
        };
        AppError[] errors =
        [
            StorageErrors.DeleteStaffFailed(7, "김수간", cause),
            StaffErrors.DeleteActive(7, "김수간"),
            StaffErrors.LastWorkMonthInvalid(7, 2026, 13),
            StaffErrors.NotFound(7),
            FileErrors.ExportWriteFailed(@"C:\근무표\김수간_5월.xlsx", cause),
            FileErrors.ImportReadFailed("/home/수간/근무표.xlsx", cause),
            GenerationErrors.ResultBreaksRules(violations, 2026, 5, savedRosterKept: true),
            GenerationErrors.RuleCheckFailed(violations, 2026, 5),
        ];

        using var log = Open();
        foreach (var error in errors)
        {
            log.Error(error);
        }

        Assert.True(log.Flush());

        string text = AllText();
        Assert.Equal(errors.Length, Lines().Count);
        foreach (string secret in new[] { "김수간", "이간호", "근무표", "xlsx", "C:", "/home", "사용 중", "무시", "희망 휴무" })
        {
            Assert.DoesNotContain(secret, text);
        }

        Assert.Contains("staffId=7", text);
        Assert.Contains("staffIds=7,9", text);
    }

    // ---- 근무표 만들기 요약 ----

    private static ScheduleRequest Request(int staff = 10, int wantedOffThisMonth = 2, int extraNight = 3, int? seed = 77, int? workers = 2)
    {
        // 짝수 번호는 1팀, 홀수 번호는 2팀. `Id = (uint)id`와 `TeamId = 1 + id % 2`를 한 초기화에 함께 쓰면 .NET 10.0.16의 arm64 JIT가
        // 최적화한 코드에서 홀수 id의 팀을 0으로 계산한다(Windows·Linux arm64에서 확인). 그러면 0팀이 생겨 팀 수가 틀어지므로 삼항으로 쓴다.
        var members = Enumerable.Range(1, staff).Select(id => new StaffMemberEntity { TenureMonths = 24, Id = (uint)id, Name = $"직원이름{id}", Role = NurseRole.General, TeamId = id % 2 == 0 ? 1 : 2 }).ToList();
        return new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = members,
            Teams = [new TeamEntity { Id = 1, Name = "팀이름가" }, new TeamEntity { Id = 2, Name = "팀이름나" }],
            WantedRequests =
            [
                .. Enumerable.Range(1, wantedOffThisMonth).Select(day => new WantedOffEntity { StaffMemberId = 1, Year = 2026, Month = 5, Day = day }),
                new WantedOffEntity { StaffMemberId = 1, Year = 2026, Month = 6, Day = 1 },
            ],
            LeaderNightDelegates = Enumerable.Range(1, extraNight).Select(id => (uint)id).ToHashSet(),
            Options = new GenerationOptions { FixedSeed = seed, Workers = workers, FairnessEffort = FairnessEffort.Thorough },
        };
    }

    private string GenerationLine(ScheduleResult result, TimeSpan? duration = null, ScheduleRequest? request = null)
    {
        using var log = Open();
        log.Write(request ?? Request(), result, duration ?? TimeSpan.FromMilliseconds(2345.9));
        Assert.True(log.Flush());
        return Lines().First();
    }

    [Fact]
    public void Generation_Created_RecordsTheWholeSummary()
    {
        var result = new ScheduleResult
        {
            Year = 2026, Month = 5, IsFeasible = true, StopReason = ScheduleStopReason.Balanced,
            NextMonthNotGuaranteed = true, IsFairnessSkipped = false, Warnings = [new ValidationWarning(), new ValidationWarning()],
        };

        string line = GenerationLine(result);

        Assert.Matches(
            @" INFO generation\.done pid=\d+ outcome=created year=2026 month=5 staff=10 teams=2 wantedOff=2 extraNight=3 fairness=Thorough workers=2 seed=77 durationMs=2345 stop=Balanced nextMonthNotGuaranteed=true fairnessSkipped=false warnings=2$",
            line);
    }

    [Fact]
    public void Generation_RecordsTheNumberOfTeamsAndNeverTheirNames()
    {
        var request = Request();
        request.Teams.Add(new TeamEntity { Id = 3, Name = "팀이름다" });
        request.StaffMembers[0].TeamId = 3;

        string line = GenerationLine(new ScheduleResult { Year = 2026, Month = 5, IsFeasible = true }, request: request);

        Assert.Contains(" staff=10 teams=3 ", line);
        Assert.DoesNotContain("팀이름", AllText());
    }

    // 지운 팀은 그 팀 직원이 그 달에 일할 때만 팀 수에 센다.
    [Theory]
    [InlineData(202604, 2)] // 4월까지 일하고 그만둔 직원뿐이라 5월에는 팀이 없다.
    [InlineData(202605, 3)] // 5월까지 일하므로 5월에는 팀이 있다.
    public void Generation_CountsADeletedTeamOnlyWhileItsPeopleWork(int lastWorkMonth, int teams)
    {
        var request = Request();
        request.Teams.Add(new TeamEntity { Id = 3, Name = "팀이름다", IsDeleted = true });
        request.StaffMembers.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "직원이름11", Role = NurseRole.General, TeamId = 3, LastWorkMonth = lastWorkMonth });

        string line = GenerationLine(new ScheduleResult { Year = 2026, Month = 5, IsFeasible = true }, request: request);

        Assert.Contains($" teams={teams} ", line);
    }

    // 그 달에 일하지 않는 직원은 직원 수, 팀 수, 희망 휴무 수, 추가 밤 근무자 수에 세지 않는다.
    [Fact]
    public void Generation_CountsOnlyWhoWorksThatMonth()
    {
        var request = Request(); // 직원 1~10(희망 휴무 2건은 1번 직원, 추가 밤 근무자 1~3번)
        request.StaffMembers.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔이름", Role = NurseRole.General, TeamId = 3, LastWorkMonth = 202604 });
        request.StaffMembers[0].LastWorkMonth = 202604; // 1번 직원도 4월까지만 일했다.
        request.WantedRequests.Add(new WantedOffEntity { StaffMemberId = 11, Year = 2026, Month = 5, Day = 9 });
        request.LeaderNightDelegates.Add(11);

        string line = GenerationLine(new ScheduleResult { Year = 2026, Month = 5, IsFeasible = true }, request: request);

        Assert.Contains(" staff=9 teams=2 wantedOff=0 extraNight=2 ", line);
        Assert.DoesNotContain("그만둔이름", AllText());
    }

    [Theory]
    [InlineData("created")]
    [InlineData("pre-check-failed")]
    [InlineData("infeasible")]
    [InlineData("stopped")]
    [InlineData("error")]
    public void Generation_EveryOutcomeIsRecorded(string outcome)
    {
        var result = outcome switch
        {
            "created" => new ScheduleResult { IsFeasible = true, StopReason = ScheduleStopReason.EffortLimit, IsFairnessSkipped = true },
            "pre-check-failed" => new ScheduleResult { PreCheckFailed = true, ErrorMessage = "x", DiagnosticBottlenecks = ["김수간 4일"] },
            "infeasible" => new ScheduleResult { ErrorMessage = "y", DiagnosticBottlenecks = ["이간호 5일"] },
            "stopped" => new ScheduleResult { StoppedByUser = true, ErrorMessage = "z" },
            _ => new ScheduleResult { Error = GenerationErrors.ModelFailed("ModelInvalid", "first", 2026, 5) },
        };

        using var log = Open();
        log.Write(Request(), result, TimeSpan.FromSeconds(1));
        Assert.True(log.Flush());

        var lines = Lines();
        Assert.Contains($" outcome={outcome} ", lines[0]);
        Assert.Contains(outcome == "error" ? " ERROR generation.done " : " INFO generation.done ", lines[0]);
        Assert.Contains(" durationMs=1000 ", lines[0]);
        if (outcome == "error")
        {
            Assert.Contains(" ERROR generation.model-failed ", lines[1]);
            Assert.Contains("solverStatus=ModelInvalid", lines[1]);
        }
        else
        {
            Assert.Single(lines);
        }

        Assert.Equal(outcome == "created" ? "EffortLimit" : "None", Regex.Match(lines[0], @" stop=(\w+)").Groups[1].Value);
        Assert.Equal(outcome == "created" ? "true" : "false", Regex.Match(lines[0], @" fairnessSkipped=(\w+)").Groups[1].Value);
        foreach (string secret in new[] { "김수간", "이간호", "직원이름", "팀이름" })
        {
            Assert.DoesNotContain(secret, AllText());
        }
    }

    [Fact]
    public void Generation_RealEnginePreCheckFailure_IsRecordedAsPreCheckFailed()
    {
        var request = Request(staff: 3, wantedOffThisMonth: 0, extraNight: 0, workers: null); // 직원 3명으로는 어느 날도 채울 수 없다.
        var result = new CpSatSchedulerEngine().GenerateSchedule(request, null, CancellationToken.None);

        string line = GenerationLine(result, request: request);

        Assert.Contains(" outcome=pre-check-failed ", line);
        Assert.Contains(" staff=3 ", line);
    }

    [UiFact]
    public async Task Generation_ViewModelRecordsTheSummaryAndShownErrors()
    {
        string dbPath = Path.Combine(Path.GetDirectoryName(_folder)!, "vm.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using var db = TestRosters.OpenWithStaff(dbPath);
        using var log = Open();
        var generator = new ControlledGenerator();
        var vm = new RosterViewModel(db, generator.Generate, log: log) { SelectedYear = 2026, SelectedMonth = 5 };

        await TestRosters.GenerateAsync(vm);
        await TestRosters.ImportAsync(vm, Path.Combine(Path.GetDirectoryName(dbPath)!, "없는파일.xlsx")); // 파일이 없어 오류를 보인다.
        Assert.True(log.Flush());

        var lines = Lines();
        Assert.Contains(lines, line => line.Contains(" INFO generation.done ") && line.Contains(" outcome=created ") && line.Contains(" staff=10 "));
        Assert.Contains(lines, line => line.Contains(" ERROR file.import-not-found "));
        foreach (string name in db.GetAllStaff().Select(staff => staff.Name))
        {
            Assert.DoesNotContain(name, AllText());
        }

        Assert.DoesNotContain(vm.StatusMessage, AllText());
    }

    [UiFact]
    public async Task StaffScreen_ShownErrorsAreRecordedToo()
    {
        string dbPath = Path.Combine(Path.GetDirectoryName(_folder)!, "staff.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using var db = TestRosters.OpenWithStaff(dbPath);
        using var log = Open();
        var vm = new StaffManagementViewModel(db, new PromptViewModel(), log);
        await vm.AddCommand.ExecuteAsync(null);
        vm.NameInput = "새 직원";
        using (var raw = new SQLite.Framework.SQLiteDatabase(new SQLite.Framework.SQLiteOptionsBuilder(dbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER RefuseStaffAdd BEFORE INSERT ON StaffMemberEntity BEGIN SELECT RAISE(ABORT, '저장 거부 시험'); END");
        }

        vm.SaveStaffCommand.Execute(null);

        Assert.True(log.Flush());
        Assert.Contains(" ERROR staff.save-failed ", Assert.Single(Lines()));
        Assert.NotEmpty(vm.SaveError);
    }

    // ---- 업데이트 ----

    private sealed class FailingUpdater(Exception error) : IAppUpdater
    {
        public bool IsInstalled => true;

        public string? CurrentVersion => "1.0.0";

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken) => throw error;

        public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) => throw error;

        public void ApplyAfterExit(UpdateInfo update) => throw error;
    }

    [UiFact]
    public async Task UpdateCheckFailure_IsRecordedWithoutItsMessage_AndStaysQuiet()
    {
        using var log = Open();
        var vm = new UpdateViewModel(new FailingUpdater(new HttpRequestExceptionForTest("https://example.invalid/secret-path")), () => { }, log);

        await vm.CheckAsync();

        Assert.True(log.Flush());
        string line = Assert.Single(Lines());
        Assert.Contains(" WARN update.check-failed ", line);
        Assert.Contains("ex0.type=NurseScheduler.Tests.DiagnosticLogTests+HttpRequestExceptionForTest", line);
        Assert.DoesNotContain("secret-path", line);
        Assert.False(vm.IsVisible);
    }

    private sealed class HttpRequestExceptionForTest(string message) : Exception(message);

    [Fact]
    public void ABlockedRollNeverAppendsToTheFullFile()
    {
        Directory.CreateDirectory(_folder);
        string legacy = Path.Combine(_folder, "diagnostic.log");
        string active = Path.Combine(_folder, "diagnostic-v2.log");
        File.WriteAllText(legacy, new string('x', 500));
        File.WriteAllText(active, new string('x', 500));
        Directory.CreateDirectory(Path.Combine(_folder, "diagnostic-v2_00000001.log"));
        for (int i = 0; i < 20; i++)
            Directory.CreateDirectory(Path.Combine(_folder, $"diagnostic-{Moment.UtcDateTime:yyyyMMdd'T'HHmmssfff}-{Environment.ProcessId}-{i:D4}.log"));

        using var log = Open(maxFileBytes: 500, maxTotalBytes: 1_000_000);
        for (int i = 0; i < 20; i++)
            log.Info("seq", ("n", i));
        Assert.True(log.Flush());

        Assert.Equal(500, new FileInfo(legacy).Length);
        Assert.Equal(500, new FileInfo(active).Length);
    }

    [Fact]
    public void FailedNextFileCreationCannotGrowFullFileAndReportsTheDroppedLine()
    {
        Directory.CreateDirectory(_folder);
        string active = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        string next = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        File.WriteAllText(active, new string('x', 500));
        bool failCreation = true;
        using var log = new DiagnosticLog(_folder, maxFileBytes: 500, now: () => Moment, retryDelay: () => 0,
            beforeFileOpen: path =>
            {
                if (path == next && failCreation)
                    throw new IOException("다음 파일을 만들 수 없습니다.");
            });

        log.Info("blocked");
        Assert.True(log.Flush());
        Assert.Equal(500, new FileInfo(active).Length);
        Assert.False(File.Exists(next));

        failCreation = false;
        log.Info("resumed");
        Assert.True(log.Flush());
        Assert.Equal(500, new FileInfo(active).Length);
        string recovered = File.ReadAllText(next);
        Assert.Contains(" INFO resumed ", recovered);
        Assert.Contains(" WARN log.dropped ", recovered);
        Assert.Contains(" queue=0 write=1", recovered);
    }

    [Fact]
    public void RecoveredWriteRetainsTheFailedBatchExactlyOnce()
    {
        Directory.CreateDirectory(_folder);
        string active = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        string next = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        File.WriteAllText(active, new string('x', 500));
        bool failCreation = true;
        int delays = 0;
        using var log = new DiagnosticLog(_folder, maxFileBytes: 500, now: () => Moment, retryDelay: () =>
        {
            delays++;
            if (delays >= 5)
                failCreation = false; // 첫 묶음이 실패로 끝난 뒤, 남긴 묶음을 다시 쓰기 전에 복구한다.
            return 0;
        }, beforeFileOpen: path =>
        {
            if (path == next && failCreation)
                throw new IOException("다음 파일을 만들 수 없습니다.");
        });

        log.Info("blocked");
        Assert.True(log.Flush());

        Assert.Single(Regex.Matches(ReadShared(next), " INFO blocked "));
        Assert.DoesNotContain("log.dropped", AllText());
    }

    [Fact]
    public void RecoveredWriteDoesNotDuplicateLinesAlreadyWritten()
    {
        Directory.CreateDirectory(_folder);
        string next = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        string after = Path.Combine(_folder, "diagnostic-v2_00000002.log");
        File.WriteAllText(Path.Combine(_folder, DiagnosticFileStore.ActiveName), new string('x', 500));
        File.WriteAllText(next, new string('x', 450));
        bool failCreation = true;
        int delays = 0;
        using var log = new DiagnosticLog(_folder, maxFileBytes: 500, now: () => Moment, retryDelay: () =>
        {
            delays++;
            if (delays >= 6)
                failCreation = false; // 첫 묶음이 실패로 끝난 뒤, 남긴 묶음을 다시 쓰기 전에 복구한다.
            return 0;
        }, beforeFileOpen: path =>
        {
            if (path == after && failCreation)
                throw new IOException("다음 파일을 만들 수 없습니다.");
        });

        log.Info("first");
        log.Info("second");
        Assert.True(log.Flush());

        Assert.Single(Regex.Matches(ReadShared(next), " INFO first "));
        Assert.Single(Regex.Matches(ReadShared(after), " INFO second "));
        Assert.DoesNotContain(" INFO first ", ReadShared(after));
        Assert.DoesNotContain("log.dropped", AllText());
    }

    // 남겨진 줄이 든 묶음이 그 줄에서 다시 실패하면 그 줄은 버려지고, 아직 재시도하지 않은 새 줄만
    // 남겨진다. 남긴 범위가 saved에서 시작하면(GetRange(saved, ...) 변이) 두 번 실패한 줄이 세 번째
    // 시도에서 되살아나고 새 줄이 대신 버려진다.
    [Fact]
    public void AFailingMixedBatchDropsTheRetriedLineAndKeepsTheNewOne()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var mixedEntered = new ManualResetEventSlim();
        using var releaseMixed = new ManualResetEventSlim();
        int delays = 0;
        using var log = Open(retryDelay: () =>
        {
            int n = Interlocked.Increment(ref delays);
            if (n == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30)); // 첫 묶음 [lost]의 재시도를 붙잡아 둔다.
                return 0;
            }

            // 묶음 [lost, kept]의 네 번째 실패, 곧 재시도를 포기하는 지점에서 기다린다. 포기 뒤에는
            // 다시 쓰는 시도가 없으므로 이때 파일을 복구해도 실패한 묶음이 되살아나지 않는다.
            if (n == 8)
            {
                mixedEntered.Set();
                releaseMixed.Wait(TimeSpan.FromSeconds(30));
            }
            return 0;
        });
        try
        {
            log.Info("lost"); // [lost]가 실패해 남겨진다.
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            log.Info("kept"); // 남겨진 lost와 새 줄 kept가 한 묶음이 된다.
            release.Set();
            Assert.True(mixedEntered.Wait(TimeSpan.FromSeconds(30)));
            Directory.Delete(blocked); // lost의 두 번째 실패가 확정된 뒤에 복구한다.
        }
        finally
        {
            release.Set();
            releaseMixed.Set();
        }

        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        Assert.Equal(["kept", "log.dropped"], Lines().Select(line => line.Split(' ')[2]).ToList());
        Assert.DoesNotContain(" INFO lost ", AllText()); // 두 번 실패한 줄은 버려진다.
        Assert.Contains(" queue=0 write=1", AllText());
    }

    // 남기는 한도는 대기 줄과 남긴 줄을 합쳐서 센다. 쓰기가 막힌 동안 대기 줄을 1,999줄까지 채워 두면,
    // 실패한 묶음의 새 줄 둘 가운데 앞의 하나만 남기고 뒤의 것(가장 새로운 줄)은 버려진다.
    [Fact]
    public void RestoredLinesCountTowardThePendingLineCap()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var mixedEntered = new ManualResetEventSlim();
        using var releaseMixed = new ManualResetEventSlim();
        int delays = 0;
        using var log = Open(retryDelay: () =>
        {
            int n = Interlocked.Increment(ref delays);
            if (n == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30)); // 첫 묶음 [a]의 재시도를 붙잡아 둔다.
                return 0;
            }

            // 묶음 [a, b, c]의 네 번째 실패, 곧 재시도를 포기하는 지점에서 기다린다. 그동안 대기 줄을 채운다.
            if (n == 8)
            {
                mixedEntered.Set();
                releaseMixed.Wait(TimeSpan.FromSeconds(30));
            }
            return 0;
        });
        try
        {
            log.Info("a"); // [a]가 실패해 남겨진다.
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            log.Info("b"); // 남겨진 a와 새 줄 b, c가 한 묶음이 된다.
            log.Info("c");
            release.Set();
            Assert.True(mixedEntered.Wait(TimeSpan.FromSeconds(30)));
            for (int i = 0; i < 1999; i++) // 쓰기 동안 대기 줄이 1,999줄에 이르게 채운다.
                log.Info("queued", ("n", i));
            Directory.Delete(blocked); // a의 두 번째 실패가 확정된 뒤에 복구한다.
        }
        finally
        {
            release.Set();
            releaseMixed.Set();
        }

        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        var numbers = Lines().Where(line => line.Contains(" queued ")).Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(Enumerable.Range(0, 1999), numbers);
        Assert.Contains(" INFO b ", AllText()); // 한도에 남은 자리 하나에는 앞의 새 줄이 들어간다.
        Assert.DoesNotContain(" INFO c ", AllText()); // 한도를 넘는 가장 새로운 줄은 버려진다.
        Assert.DoesNotContain(" INFO a ", AllText()); // 두 번 실패한 줄은 버려진다.
        Assert.Contains(" WARN log.dropped ", AllText());
        Assert.Contains(" queue=0 write=2", AllText());
    }

    [Fact]
    public void MixedBatchRetriesOnlyTheLinesNotYetRetried()
    {
        Directory.CreateDirectory(_folder);
        string next = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        string after = Path.Combine(_folder, "diagnostic-v2_00000002.log");
        File.WriteAllText(Path.Combine(_folder, DiagnosticFileStore.ActiveName), new string('x', 500));
        File.WriteAllText(next, new string('y', 490)); // first를 쓰면 한도에 닿고, second는 굴림하게 만든다.
        bool nextOk = false;
        bool afterOk = false;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        int delays = 0;
        using var log = new DiagnosticLog(_folder, maxFileBytes: 500, now: () => Moment, retryDelay: () =>
        {
            int n = Interlocked.Increment(ref delays);
            if (n == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30)); // 첫 묶음의 재시도를 붙잡아 둔다.
                return 0;
            }

            // 남긴 [second]의 재시도를 붙잡아 둔다(앞의 실패한 줄이 재시도를 몇 번 소모한다).
            if (nextOk && n >= 6 && !secondEntered.IsSet)
            {
                secondEntered.Set();
                releaseSecond.Wait(TimeSpan.FromSeconds(30));
            }
            return 0;
        }, beforeFileOpen: path =>
        {
            if (path == next && !nextOk)
                throw new IOException("다음 파일을 만들 수 없습니다.");
            if (path == after && !afterOk)
                throw new IOException("그다음 파일을 만들 수 없습니다.");
        });

        log.Info("first"); // 묶음 [first]가 실패해 남겨진다.
        Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
        log.Info("second"); // 같은 묶음에 새 줄을 끼워 넣는다.
        nextOk = true; // 남긴 first는 쓰고, second는 굴림에 실패하게 만든다.
        release.Set();

        // 남겨진 [second]의 재시도가 시작되면 그때 복구한다.
        Assert.True(secondEntered.Wait(TimeSpan.FromSeconds(30)));
        afterOk = true;
        releaseSecond.Set();

        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        Assert.Single(Regex.Matches(ReadShared(next), " INFO first "));
        Assert.Single(Regex.Matches(ReadShared(after), " INFO second "));
        Assert.DoesNotContain("log.dropped", AllText()); // 새 줄도 한 번의 재시도로 살아난다.
    }

    [Fact]
    public void WhenPendingIsFullTheRestoredLineIsDroppedNotStackedOnTop()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        int delays = 0;
        using var log = Open(retryDelay: () =>
        {
            int n = Interlocked.Increment(ref delays);
            if (n == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30));
                return 0;
            }

            // 붙잡아 둔 쓰기가 실패로 끝나고(첫 묶음의 재시도 4번) 남긴 줄 처리가 끝난 뒤,
            // 다음 묶음의 첫 재시도에서 대기한다. 재시도 횟수에 여유를 두고 첫 번째에만 건넨다.
            if (n == 6)
            {
                secondEntered.Set();
                releaseSecond.Wait(TimeSpan.FromSeconds(30));
            }
            return 0;
        });
        try
        {
            log.Info("blocked");
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            for (int i = 0; i < 2000; i++) // MaxPendingLines와 같은 수다.
                log.Info("queued", ("n", i));
            log.Info("extra"); // 대기 줄이 가득 찬 뒤의 줄은 처음부터 버려진다.
            release.Set(); // 붙잡아 둔 쓰기가 실패로 끝나게 한다(복구하지 않음).
            Assert.True(secondEntered.Wait(TimeSpan.FromSeconds(30))); // 남긴 줄 처리가 끝난 뒤 다음 묶음의 첫 재시도
            Directory.Delete(blocked); // 이제 대기 줄을 비울 수 있다.
        }
        finally
        {
            release.Set();
            releaseSecond.Set();
        }

        Assert.True(log.Flush(TimeSpan.FromSeconds(60)));

        var numbers = Lines().Where(line => line.Contains(" queued ")).Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(Enumerable.Range(0, 2000), numbers);
        Assert.DoesNotContain(" INFO blocked ", AllText()); // 한도를 넘은 남긴 줄은 버려진다.
        Assert.DoesNotContain(" INFO extra ", AllText());
        Assert.Contains(" WARN log.dropped ", AllText());
        Assert.Contains(" queue=1 write=1", AllText());
    }

    [Fact]
    public void RetriedLinesAreDroppedAfterTheirSecondFailure()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        using var log = Open();

        log.Info("lost"); // 첫 실패로 남겨진다.
        Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
        log.Info("again"); // 남긴 줄과 새 줄이 같은 묶음으로 또 실패한다.
        Assert.True(log.Flush(TimeSpan.FromSeconds(10)));

        Directory.Delete(blocked);
        log.Info("back");
        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        Assert.Contains(" INFO back ", AllText());
        Assert.DoesNotContain(" INFO lost ", AllText());
        Assert.DoesNotContain(" INFO again ", AllText());
        Assert.Contains(" WARN log.dropped ", AllText());
        Assert.Contains(" queue=0 write=2", AllText());
    }

    [Fact]
    public void ASharingViolationDuringRollingNeverAppendsToTheFullFile()
    {
        Directory.CreateDirectory(_folder);
        string active = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        string next = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        var store = new DiagnosticFileStore(_folder, 500, 1_000_000, () => 0, delete: null);
        FileStream? held = null;
        try
        {
            // 같은 묶음에서 첫 줄이 한도를 채운 직후 다음 번호의 파일을 잡습니다.
            Assert.Throws<IOException>(() => store.Write([new string('x', 499) + "\n", "must not append\n"],
                () => held = new FileStream(next, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None),
                (_, _, _) => throw new InvalidOperationException(), 0, 0, () => { }, Moment));
            Assert.NotNull(held);
            Assert.Equal(0, held.Length);
            Assert.Equal(500, new FileInfo(active).Length);
        }
        finally
        {
            held?.Dispose();
        }
    }

    [Fact]
    public void FloodKeepsFirstRecordAndSummarizesTheSameCodeWithoutDetails()
    {
        using var log = Open(maxFileBytes: 1000, maxTotalBytes: 4000);
        log.Info("marker");
        log.Error("test.flood", ("n", 0));
        for (int i = 1; i <= 1000; i++)
            log.Error("test.flood", ("n", i));
        log.Error("test.other");
        Assert.True(log.Flush());

        Assert.Contains(" INFO marker ", AllText());
        var repeated = Lines().Where(line => line.Contains(" ERROR test.flood ")).ToArray();
        Assert.Equal(2, repeated.Length);
        Assert.EndsWith(" n=0", repeated[0]);
        Assert.EndsWith(" summary=\"1000회 반복\"", repeated[1]);
        Assert.Contains(" ERROR test.other ", AllText());
    }

    [Fact]
    public void RunningWriterPrunesExpiredLegacyLogsWithoutRolling()
    {
        using var log = Open();
        log.Info("first");
        Assert.True(log.Flush());
        string archive = Path.Combine(_folder, "diagnostic-20250101T000000000-1-0000.log");
        string current = Path.Combine(_folder, "diagnostic.log");
        File.WriteAllText(archive, "old archive");
        File.WriteAllText(current, "old active");
        File.SetLastWriteTimeUtc(archive, Moment.UtcDateTime.AddDays(-366));
        File.SetLastWriteTimeUtc(current, Moment.UtcDateTime.AddDays(-366));
        string recent = Path.Combine(_folder, "diagnostic-20261201T000000000-1-0000.log");
        File.WriteAllText(recent, "recent archive");
        File.SetLastWriteTimeUtc(recent, Moment.UtcDateTime.AddDays(-23));
        string other = Path.Combine(_folder, "diagnostic-not-ours.log");
        File.WriteAllText(other, "unrelated");
        File.SetLastWriteTimeUtc(other, Moment.UtcDateTime.AddDays(-366));

        log.Info("second");
        Assert.True(log.Flush());

        Assert.False(File.Exists(archive));
        Assert.False(File.Exists(current));
        Assert.Equal("recent archive", File.ReadAllText(recent));
        Assert.Equal("unrelated", File.ReadAllText(other));
        Assert.Contains(" INFO second ", AllText());
    }

    [Fact]
    public void WhenTheWriterIsStuck_OnlyTheNewestLinesBeyondTheCapAreDropped()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var log = Open(retryDelay: () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return 0;
        });
        try
        {
            log.Info("stuck");
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            for (int i = 0; i < 2500; i++)
                log.Info("queued", ("n", i));
        }
        finally
        {
            Directory.Delete(blocked);
            release.Set();
        }

        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        var numbers = Lines().Where(line => line.Contains(" queued ")).Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(Enumerable.Range(0, 2000), numbers);
        Assert.Contains(" WARN log.dropped ", AllText());
        Assert.Contains(" queue=500 ", AllText());
    }

    [Fact]
    public void RetryWritesEachLineOnceAfterTheFileBecomesAvailable()
    {
        string blocked = Path.Combine(_folder, DiagnosticFileStore.ActiveName);
        Directory.CreateDirectory(blocked);
        int failures = 0;
        using var log = Open(retryDelay: () =>
        {
            if (++failures == 3)
                Directory.Delete(blocked);
            return 0;
        });

        for (int i = 0; i < 5; i++)
            log.Info("seq", ("n", i));
        Assert.True(log.Flush());

        Assert.Equal(3, failures);
        Assert.Equal(["0", "1", "2", "3", "4"], Lines().Select(line => Regex.Match(line, @" n=(\d+)").Groups[1].Value));
    }

    [Fact]
    public void FailedDeleteIsReportedWithoutAPathAndRetried()
    {
        Directory.CreateDirectory(_folder);
        string archive = Path.Combine(_folder, "diagnostic-20250101T000000000-1-0000.log");
        File.WriteAllText(archive, "old archive");
        File.SetLastWriteTimeUtc(archive, Moment.UtcDateTime.AddDays(-366));
        using var log = Open(delete: path =>
        {
            if (File.Exists(Path.Combine(_folder, "locked")))
                throw new UnauthorizedAccessException(path);
            File.Delete(path);
        });
        string blocker = Path.Combine(_folder, "locked");
        File.WriteAllText(blocker, "");

        log.Info("first");
        Assert.True(log.Flush());
        Assert.True(File.Exists(archive));
        Assert.Contains(" WARN log.prune-failed ", AllText());
        Assert.Contains(" count=1", AllText());
        Assert.DoesNotContain(_folder, AllText());

        File.Delete(blocker);
        log.Info("second");
        Assert.True(log.Flush());
        Assert.False(File.Exists(archive));
    }

    [Fact]
    public void SizePruningKeepsTheActiveFileEvenWhenItsTimestampIsOldest()
    {
        Directory.CreateDirectory(_folder);
        string active = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        string newer = Path.Combine(_folder, "diagnostic-20261202T000000000-1-0000.log");
        File.WriteAllText(active, new string('x', 900));
        File.WriteAllText(newer, new string('y', 400));
        File.SetLastWriteTimeUtc(active, Moment.UtcDateTime.AddDays(-2));
        File.SetLastWriteTimeUtc(newer, Moment.UtcDateTime.AddDays(-1));
        var store = new DiagnosticFileStore(_folder, 1000, 1000, () => 0, delete: null);

        store.Write([], () => { }, (_, _, _) => throw new InvalidOperationException(), 0, 0, () => { }, Moment);

        Assert.Equal(900, new FileInfo(active).Length);
        Assert.False(File.Exists(newer));
    }

    [Fact]
    public void UndeletableFileOverBudgetDoesNotEraseNewerLogs()
    {
        Directory.CreateDirectory(_folder);
        string blocked = Path.Combine(_folder, "diagnostic-20261201T000000000-1-0000.log");
        string newer = Path.Combine(_folder, "diagnostic-20261202T000000000-1-0000.log");
        string current = Path.Combine(_folder, "diagnostic-v2_00000001.log");
        File.WriteAllText(blocked, new string('x', 5000));
        File.WriteAllText(newer, "recent history");
        File.WriteAllText(current, "current history\n");
        File.SetLastWriteTimeUtc(blocked, Moment.UtcDateTime.AddDays(-2));
        File.SetLastWriteTimeUtc(newer, Moment.UtcDateTime.AddDays(-1));
        using var log = Open(maxFileBytes: 1000, maxTotalBytes: 4000, delete: path =>
        {
            if (path == blocked)
                throw new UnauthorizedAccessException();
            File.Delete(path);
        });

        log.Info("preserved");
        Assert.True(log.Flush());

        Assert.Equal("recent history", File.ReadAllText(newer));
        Assert.Contains("current history\n", File.ReadAllText(current));
        Assert.Contains(" INFO preserved ", AllText());
        Assert.Contains(" WARN log.prune-failed ", AllText());
    }

    [Fact]
    public void PermanentDeleteFailureDoesNotWriteAgainDuringIdleMaintenance()
    {
        Directory.CreateDirectory(_folder);
        string archive = Path.Combine(_folder, "diagnostic-20250101T000000000-1-0000.log");
        File.WriteAllText(archive, "old archive");
        File.SetLastWriteTimeUtc(archive, Moment.UtcDateTime.AddDays(-366));
        int attempts = 0;
        using var log = Open(delete: _ =>
        {
            Interlocked.Increment(ref attempts);
            throw new UnauthorizedAccessException();
        }, maintenanceMs: 20);
        log.Info("first");
        Assert.True(log.Flush());
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref attempts) >= 5, TimeSpan.FromSeconds(5)));
        Assert.True(log.Flush());
        Assert.Single(Lines(), line => line.Contains(" WARN log.prune-failed "));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public void IdleWriterPrunesLogsEvenWithoutNewEvents()
    {
        using var log = Open(maintenanceMs: 20);
        log.Info("first");
        Assert.True(log.Flush());
        string archive = Path.Combine(_folder, "diagnostic-20250101T000000000-1-0000.log");
        File.WriteAllText(archive, "old archive");
        File.SetLastWriteTimeUtc(archive, Moment.UtcDateTime.AddDays(-366));
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(archive), TimeSpan.FromSeconds(5)));
        Assert.Single(Lines());
    }

    [Theory]
    [InlineData(SQLiteResult.Busy)]
    [InlineData(SQLiteResult.Full)]
    [InlineData(SQLiteResult.Corrupt)]
    [InlineData(SQLiteResult.ReadOnly)]
    public void SqliteExceptions_RecordTheirResultCodeAnywhereInTheChain_ButNotMessageOrSql(SQLiteResult result)
    {
        var inner = Thrown(new SQLiteException(result, "database is locked: C:\\Users\\김수간\\x.db", "INSERT INTO Staff VALUES ('김수간')"));
        var outer = Thrown(new InvalidOperationException("save", inner));

        using var log = Open();
        log.Error("failure", outer);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines());
        Assert.Contains($" ex1.type=SQLite.Framework.Exceptions.SQLiteException ex1.hresult=0x80131500 ex1.sqlite={result} ", line);
        Assert.DoesNotContain("ex0.sqlite", line);
        Assert.DoesNotContain("김수간", line);
        Assert.DoesNotContain("INSERT", line);
        Assert.DoesNotContain("locked", line);
    }

    [Fact]
    public void ARealDatabaseError_RecordsItsResultCode()
    {
        string root = Path.GetDirectoryName(_folder)!;
        Directory.CreateDirectory(root);
        string notADatabase = Path.Combine(root, "garbage.db");
        File.WriteAllText(notADatabase, new string('x', 4096));
        Exception? error = null;
        try
        {
            using var db = new DatabaseService(notADatabase);
            db.GetAllStaff();
        }
        catch (SQLiteException e)
        {
            error = e;
        }

        Assert.NotNull(error);
        using (new FileStream(notADatabase, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // 여는 데 실패한 데이터베이스가 파일을 잡고 있지 않다(Windows에서는 잡고 있으면 여기서 실패한다).
        }

        using var log = Open();
        log.Error("failure", error!);
        Assert.True(log.Flush());

        Assert.Matches(@" ex0\.sqlite=\w+ ", Assert.Single(Lines()));
    }

    [Fact]
    public void TheSameUiExceptionReachingTheAppDomainIsRecordedOnce_ButADifferentOneIsRecorded()
    {
        var exception = Thrown(new InvalidOperationException());
        using var log = Open();

        log.Fatal("app.ui-exception", exception);
        log.Fatal("app.crash", exception);
        log.Fatal("app.crash", Thrown(new InvalidOperationException()));

        Assert.Equal(["app.ui-exception", "app.crash"], Lines().Select(line => line.Split(' ')[2]));
    }

    [Fact]
    public void NoPublicMethodThrows_EvenForAnErrorWithABrokenCause()
    {
        using var log = Open();
        var broken = new ThrowingStackException();

        log.Error(new AppError("x.y", cause: broken));
        log.Error("failure", broken);
        log.Fatal("crash", broken);
        log.Info("late");

        Assert.True(log.Flush());
    }

    private sealed class ThrowingStackException : Exception
    {
        public override string? StackTrace => throw new InvalidOperationException("boom");
    }

    // 건너뛴 행이 여러 종류로 있는 것처럼 돌려준다.
    private sealed class SkippingExcelService : RosterExcelService
    {
        public override RosterImportResult ImportScheduleFromExcel(string filePath, int year, int month, IReadOnlyList<StaffMemberEntity> staffMembers) =>
            base.ImportScheduleFromExcel(filePath, year, month, staffMembers) with
            {
                UnmatchedRows = ["a", "b"],
                ConflictRows = ["c"],
                AmbiguousRows = ["d"],
                DuplicateRows = ["e"],
            };
    }

    [Fact]
    public void GenerationSummary_NeverThrows_EvenForARequestThatCannotBeSummarised()
    {
        using var log = Open();
        var request = Request();
        request.Options = null!;

        log.Write(request, new ScheduleResult { IsFeasible = true }, TimeSpan.Zero);

        Assert.True(log.Flush());
    }

    [UiFact]
    public async Task ImportedRoster_IsRecordedWithCountsOnly()
    {
        string root = Path.GetDirectoryName(_folder)!;
        Directory.CreateDirectory(root);
        using var db = TestRosters.OpenWithStaff(Path.Combine(root, "import.db"));
        using var log = Open();
        var generator = new ControlledGenerator();
        var vm = new RosterViewModel(db, generator.Generate, new SkippingExcelService(), log: log) { SelectedYear = 2026, SelectedMonth = 5 };
        await TestRosters.GenerateAsync(vm);
        string file = Path.Combine(root, "김수간_근무표.xlsx");
        vm.ExportScheduleToExcel(file);

        await TestRosters.ImportAsync(vm, file, accept: true);
        Assert.True(log.Flush());

        string line = Assert.Single(Lines(), l => l.Contains(" roster.imported "));
        Assert.Matches(@" INFO roster\.imported pid=\d+ year=2026 month=5 matchedStaff=10 skippedRows=5$", line);
        Assert.DoesNotContain("근무표.xlsx", AllText());
    }
}
