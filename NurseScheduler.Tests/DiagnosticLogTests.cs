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
        Action<int>? sleep = null) =>
        new(_folder, maxFileBytes, maxTotalBytes, () => Moment, sleep ?? (_ => { }));

    private static string ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    // 오래된 파일부터, 지금 파일이 마지막.
    private List<string> Files() =>
        Directory.Exists(_folder)
            ? Directory.GetFiles(_folder).OrderBy(path => Path.GetFileName(path) == "diagnostic.log" ? 1 : 0).ThenBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToList()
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
        Assert.All(Files(), path => Assert.InRange(new FileInfo(path).Length, 1, 1000));
        Assert.True(Files().Count > 1);
        var numbers = Lines().Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(399, numbers[^1]);
        Assert.True(numbers[0] > 0);
        Assert.Equal(Enumerable.Range(numbers[0], numbers.Count), numbers);
    }

    [Fact]
    public void RealLimitsKeepAFewMegabytes()
    {
        Assert.Equal(3 * 1024 * 1024, DiagnosticLog.DefaultMaxTotalBytes);
        Assert.Equal(512 * 1024, DiagnosticLog.DefaultMaxFileBytes);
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

        Assert.InRange(TotalBytes(), DiagnosticLog.DefaultMaxFileBytes, DiagnosticLog.DefaultMaxTotalBytes);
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
            File.WriteAllText(Path.Combine(_folder, $"diagnostic-2026010{i}T000000000-1-0000.log"), new string('a', 900));
        }

        using var log = Open(maxFileBytes: 1000, maxTotalBytes: 4000);
        log.Info("now");
        Assert.True(log.Flush());

        Assert.InRange(TotalBytes(), 1, 4000);
        var names = Files().Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("diagnostic-20260101T000000000-1-0000.log", names);
        Assert.Contains("diagnostic-20260106T000000000-1-0000.log", names);
        Assert.Contains("diagnostic.log", names);
    }

    [UiFact]
    public async Task TwoWritersOnOneFolderLoseNothingAndNeverMixLines()
    {
        // 상대가 파일을 잡고 있어 열지 못하면 정해진 횟수만 다시 시도하고 버리는 것이 로그의 약속이다.
        // 이 시험은 그 횟수를 PC 속도에 맡기지 않고, 기다리는 쪽이 상대가 파일을 잡지 않은 때에만 다시 시도하게 한다.
        // b는 a가 다 쓸 때까지 쉬고, a는 b가 쉬거나 다 쓸 때까지 쉰다. 서로를 기다리지 않으므로 멈추지 않는다.
        // 30초는 시험이 멈추지 않게 하는 안전장치일 뿐이고, 정상일 때는 조건이 맞는 순간 바로 돌아온다.
        var guard = TimeSpan.FromSeconds(30);
        using var allQueued = new ManualResetEventSlim();
        bool bResting = false;
        DiagnosticLog? b = null;
        using var a = Open(sleep: _ =>
        {
            allQueued.Wait(guard);
            SpinWait.SpinUntil(() => Volatile.Read(ref bResting) || b!.Flush(TimeSpan.Zero), guard);
        });
        b = Open(sleep: _ =>
        {
            Volatile.Write(ref bResting, true);
            allQueued.Wait(guard);
            a.Flush(guard);
            Volatile.Write(ref bResting, false);
        });
        using var disposeB = b;
        async Task Write(DiagnosticLog log, string who) => await Task.Run(() =>
        {
            for (int i = 0; i < 300; i++)
            {
                log.Info("two", ("who", who), ("n", i));
            }
        });

        await Task.WhenAll(Write(a, "a"), Write(b, "b"));
        allQueued.Set();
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
    public async Task TwoWritersWithRollingKeepIntactLinesOnly()
    {
        using var a = Open(maxFileBytes: 1500, maxTotalBytes: 6000);
        using var b = Open(maxFileBytes: 1500, maxTotalBytes: 6000);
        await Task.WhenAll(
            Task.Run(() => { for (int i = 0; i < 300; i++) { a.Info("two", ("n", i)); } }),
            Task.Run(() => { for (int i = 0; i < 300; i++) { b.Info("two", ("n", i)); } }));
        Assert.True(a.Flush());
        Assert.True(b.Flush());

        Assert.NotEmpty(Lines());
        Assert.All(Lines(), line => Assert.Matches(@"^\S+ INFO two pid=\d+ n=\d+$", line));
    }

    [Fact]
    public void AFolderThatCannotBeCreatedIsIgnored()
    {
        string root = Path.GetDirectoryName(_folder)!;
        Directory.CreateDirectory(root);
        string blocker = Path.Combine(root, "blocker");
        File.WriteAllText(blocker, "a file where the folder should be");

        using var log = new DiagnosticLog(Path.Combine(blocker, "logs"), now: () => Moment, sleep: _ => { });
        log.Info("lost");
        log.Error(new AppError("x.y"));
        log.Fatal("lost.too", new InvalidOperationException());

        Assert.True(log.Flush());
        Assert.Equal("a file where the folder should be", File.ReadAllText(blocker));
    }

    [Fact]
    public void ALogFileThatCannotBeOpenedIsIgnored()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "diagnostic.log")); // 같은 이름의 폴더라 파일로 열 수 없다.
        using var log = Open();

        log.Info("lost");

        Assert.True(log.Flush());
    }

    [Fact]
    public void AFileHeldByAnotherProgram_DropsTheBatchWithoutThrowing_AndWritesAgainOnceFree()
    {
        Directory.CreateDirectory(_folder);
        string active = Path.Combine(_folder, "diagnostic.log");
        using var log = Open();

        using (new FileStream(active, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            log.Info("lost");
            Assert.True(log.Flush(TimeSpan.FromSeconds(30)));
        }

        log.Info("kept");
        Assert.True(log.Flush());

        Assert.Equal(["kept"], Lines().Select(line => line.Split(' ')[2]));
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
    public void ARenameThatFails_KeepsWritingToTheCurrentFile_AndLosesNothing()
    {
        Directory.CreateDirectory(_folder);
        // 고정한 시계가 만들 보관 파일 이름(번호 0000~0099)을 미리 만들어 두면 이름 바꾸기가 실패한다.
        var taken = Enumerable.Range(0, 100)
            .Select(n => Path.Combine(_folder, $"diagnostic-{Moment.UtcDateTime:yyyyMMdd'T'HHmmssfff}-{Environment.ProcessId}-{n:D4}.log"))
            .ToList();
        taken.ForEach(path => File.WriteAllText(path, "taken\n"));
        using var log = Open(maxFileBytes: 500, maxTotalBytes: 1_000_000);

        for (int i = 0; i < 20; i++)
        {
            log.Info("seq", ("n", i));
        }

        Assert.True(log.Flush());

        Assert.All(taken, path => Assert.Equal("taken\n", File.ReadAllText(path)));
        Assert.Equal(101, Files().Count); // 이름이 겹쳐 바꾸지 못했으므로 새 보관 파일은 없다.
        var numbers = Lines().Where(line => line != "taken").Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(Enumerable.Range(0, 20), numbers.Order());
    }

    [Fact]
    public void WhenTheWriterIsStuck_OnlyTheNewestLinesBeyondTheCapAreDropped()
    {
        Directory.CreateDirectory(_folder);
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        using var log = Open(sleep: _ =>
        {
            entered.Set();
            release.Wait();
        });

        using (new FileStream(Path.Combine(_folder, "diagnostic.log"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            log.Info("stuck");
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30))); // 쓰기 스레드가 첫 줄을 쓰지 못해 기다리는 중
            for (int i = 0; i < 2500; i++)
            {
                log.Info("queued", ("n", i));
            }
        }

        release.Set(); // 파일을 놓은 뒤에 풀어야 한다. 먼저 풀면 기다림 없는 재시도가 파일을 놓기 전에 끝나 줄이 버려질 수 있다.
        Assert.True(log.Flush(TimeSpan.FromSeconds(30)));

        var numbers = Lines().Where(line => line.Contains(" queued ")).Select(line => int.Parse(Regex.Match(line, @" n=(\d+)").Groups[1].Value)).ToList();
        Assert.Equal(Enumerable.Range(0, 2000), numbers);
    }

    [Fact]
    public void ARetryThatSucceeds_WritesEachLineOnce()
    {
        Directory.CreateDirectory(_folder);
        var held = new FileStream(Path.Combine(_folder, "diagnostic.log"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        int sleeps = 0;
        using var log = Open(sleep: _ =>
        {
            if (sleeps++ == 2)
            {
                held.Dispose(); // 세 번 기다린 뒤 풀린다.
            }
        });

        for (int i = 0; i < 5; i++)
        {
            log.Info("seq", ("n", i));
        }

        Assert.True(log.Flush());

        Assert.Equal(3, sleeps);
        Assert.Equal(["0", "1", "2", "3", "4"], Lines().Select(line => Regex.Match(line, @" n=(\d+)").Groups[1].Value));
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
