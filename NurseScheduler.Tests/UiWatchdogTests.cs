using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace NurseScheduler.Tests;

/// <summary>
/// <see cref="UiThread"/> 감시자의 회귀 시험(계획 #60).
/// 멈춘 시험은 정상 종료와 같은 메시지 흐름으로 정확한 이름의 실패로 남고(콘솔·TRX), 같은 시험 모음의 다음 <c>[UiFact]</c>·<c>[UiTheory]</c> 시험은 멈춘 본문과 겹쳐 실행되지 않아야 한다.
/// 일반 <c>[Fact]</c> 시험과 클래스·모음의 정리는 붙잡지 않는다. 멈췄다가 한도 뒤에 끝나는 본문이 거짓 통과나 이름 없는 결과를 남기지 않는지도 본다.
/// 감시 한도를 줄여 일부러 멈추는 시험(<see cref="UiWatchdogProbe"/>)은 평소에는 건너뛰므로,
/// 이 시험이 <c>dotnet test</c>를 자식 프로세스로 실행하고 결과를 읽는다.
/// </summary>
public class UiWatchdogTests
{
    private const int StalledSeconds = 3;

    [Fact]
    public async Task AStuckUiFact_IsReportedByName_AndLaterTestsNeverOverlapIt()
    {
        string dir = Directory.CreateTempSubdirectory("ui-watchdog-").FullName;
        try
        {
            string marker = Path.Combine(dir, "marker.txt");
            File.WriteAllText(marker, ""); // 시험 본문이 덧붙이기 전에 파일이 있도록 먼저 만든다.
            var start = new ProcessStartInfo(DotnetPath())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = dir,
            };
            foreach (string arg in new[]
            {
                "test", typeof(UiWatchdogTests).Assembly.Location,
                "--filter", "FullyQualifiedName~NurseScheduler.Tests.UiWatchdogProbe",
                "--logger", "trx;LogFileName=probe.trx",
                "--logger", "console;verbosity=detailed",
                "--results-directory", dir,
            })
            {
                start.ArgumentList.Add(arg);
            }

            // 이 시험을 돌리는 테스트 호스트의 환경이 자식의 검색·실행을 바꾸지 않게 한다.
            foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("VSTEST_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("TESTINGPLATFORM_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                start.Environment.Remove(name);
            }

            start.Environment[UiWatchdogProbe.EnabledVariable] = "1";
            start.Environment[UiWatchdogProbe.MarkerVariable] = marker;
            start.Environment[TestRosters.StalledSecondsVariable] = StalledSeconds.ToString();
            start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail($"자식 dotnet test가 4분 안에 끝나지 않았습니다.\n{await stdout}\n{await stderr}");
            }

            string console = await stdout + await stderr;
            const string Stuck = "P1_Stuck";
            string[] failing = [Stuck, "P2_Follower", "P3_Follower", "L1_Late", "L2_Follower"];
            string[] classOf = ["UiWatchdogProbe", "UiWatchdogProbe", "UiWatchdogProbe", "UiWatchdogProbeLate", "UiWatchdogProbeLate"];
            string[] failingNames = failing.Zip(classOf, (m, c) => $"NurseScheduler.Tests.{c}.{m}").ToArray();
            string keepAlive = "NurseScheduler.Tests.UiWatchdogProbeKeepAlive.K1_WaitForLateBody";
            string stuckName = failingNames[0];
            string lateName = failingNames[3];

            // 콘솔: 실패는 이름이 붙어 한 번씩만 나오고, 이름 없는 결과와 늦게 끝난 본문의 거짓 통과가 없다.
            Assert.DoesNotContain("<unknown test", console);
            Assert.DoesNotContain("Passed <unknown", console);
            foreach (string name in failingNames)
            {
                Assert.Single(Regex.Matches(console, $@"^\s*Failed {Regex.Escape(name)} ", RegexOptions.Multiline));
                Assert.DoesNotContain($"Passed {name}", console);
            }

            Assert.Single(Regex.Matches(console, $@"^\s*Passed {Regex.Escape(keepAlive)} ", RegexOptions.Multiline));
            Assert.Contains("Total tests: 6", console);
            Assert.Matches(@"Failed:\s+5\b", console);
            Assert.Matches(@"Passed:\s+1\b", console);

            // TRX: 시험마다 결과가 하나씩, 같은 이름으로 기록되고 합계도 같다.
            var trx = XDocument.Load(Path.Combine(dir, "probe.trx"));
            XNamespace ns = trx.Root!.Name.Namespace;
            var all = trx.Descendants(ns + "UnitTestResult").ToList();
            Assert.Equal(6, all.Count);
            var results = all.ToDictionary(r => (string)r.Attribute("testName")!);
            Assert.Equal(failingNames.Append(keepAlive).Order(StringComparer.Ordinal), results.Keys.Order(StringComparer.Ordinal));
            Assert.All(failingNames, name => Assert.Equal("Failed", (string?)results[name].Attribute("outcome")));
            Assert.Equal("Passed", (string?)results[keepAlive].Attribute("outcome"));
            string Message(string name) => results[name].Descendants(ns + "Message").Single().Value;
            Assert.Contains("막혀 있습니다", Message(stuckName));
            Assert.Contains("막혀 있습니다", Message(lateName));
            string Refused(string name) => $"앞선 시험이 아직 끝나지 않아 실행하지 않았습니다: {name}";
            Assert.Contains(Refused(stuckName), Message(failingNames[1]));
            Assert.Contains(Refused(stuckName), Message(failingNames[2]));
            Assert.Contains(Refused(lateName), Message(failingNames[4]));
            var counters = trx.Descendants(ns + "Counters").Single();
            Assert.Equal("6", (string?)counters.Attribute("total"));
            Assert.Equal("6", (string?)counters.Attribute("executed"));
            Assert.Equal("1", (string?)counters.Attribute("passed"));
            Assert.Equal("5", (string?)counters.Attribute("failed"));

            // 겹침: 영영 멈춘 본문 뒤의 시험 본문은 한 번도 시작하지 않았고, 한도 뒤에 끝난 본문(L1)은 끝까지 돌았다.
            Assert.Equal(["L1_Late end", "L1_Late start", "P1_Stuck start"], (await File.ReadAllLinesAsync(marker)).Order(StringComparer.Ordinal));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void AStuckBody_BlocksOnlyItsOwnCollection_UntilItEnds()
    {
        var stuck = new UiThread.StuckBodies();
        var collection = Guid.NewGuid();
        var other = Guid.NewGuid();
        var body = new TaskCompletionSource();

        Assert.False(stuck.TryGetStuck(collection, out _));
        stuck.Register(collection, "A.Stuck", body.Task);

        Assert.True(stuck.TryGetStuck(collection, out string name));
        Assert.Equal("A.Stuck", name);
        Assert.False(stuck.TryGetStuck(other, out _));

        body.SetResult();
        Assert.False(stuck.TryGetStuck(collection, out _));
    }

    /// <summary>자식 프로세스를 띄울 <c>dotnet</c> 실행 파일.</summary>
    private static string DotnetPath()
    {
        string? host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(host) && File.Exists(host))
        {
            return host;
        }

        string? current = Environment.ProcessPath;
        return current is not null && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? current : "dotnet";
    }
}

/// <summary>probe를 환경 변수가 있을 때만 실행하는 <c>[UiFact]</c>.</summary>
[XunitTestCaseDiscoverer("NurseScheduler.Tests.UiFactDiscoverer", "NurseScheduler.Tests")]
public sealed class UiProbeFactAttribute : FactAttribute
{
    public override string? Skip
    {
        get => UiWatchdogProbe.SkipReason;
        set { }
    }
}

/// <summary>probe를 환경 변수가 있을 때만 실행하는 일반 <c>[Fact]</c>. 멈춘 본문에 붙잡히지 않는 시험이다.</summary>
public sealed class ProbeFactAttribute : FactAttribute
{
    public override string? Skip
    {
        get => UiWatchdogProbe.SkipReason;
        set { }
    }
}

/// <summary>시험 이름 순으로 실행하게 해 멈춘 시험이 뒤 시험보다 먼저 돌게 한다.</summary>
public sealed class DisplayNameOrderer : ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases) where TTestCase : ITestCase
        => testCases.OrderBy(t => t.DisplayName, StringComparer.Ordinal);
}

/// <summary>
/// 일부러 화면 스레드를 영영 막는 시험과 그 뒤에 도는 시험. 평소에는 건너뛰고,
/// <see cref="UiWatchdogTests"/>가 감시 한도를 줄인 자식 프로세스에서만 실행한다. 직접 실행해도 실패가 정상이다.
/// </summary>
[TestCaseOrderer("NurseScheduler.Tests.DisplayNameOrderer", "NurseScheduler.Tests")]
public class UiWatchdogProbe
{
    internal const string EnabledVariable = "NURSE_SCHEDULER_UI_WATCHDOG_PROBE";
    internal const string MarkerVariable = "NURSE_SCHEDULER_UI_WATCHDOG_MARKER";

    internal static string? SkipReason => Environment.GetEnvironmentVariable(EnabledVariable) == "1"
        ? null
        : $"{EnabledVariable}=1일 때만 실행합니다. UiWatchdogTests가 자식 프로세스에서 실행합니다.";

    [UiProbeFact]
    public void P1_Stuck()
    {
        Mark("P1_Stuck start");
        new ManualResetEventSlim().Wait(); // 화면 스레드를 .Wait()로 영영 막는다.
    }

    [UiProbeFact]
    public void P2_Follower() => Mark("P2_Follower start");

    [UiProbeFact]
    public void P3_Follower() => Mark("P3_Follower start");

    private static readonly object MarkGate = new();

    /// <summary>probe들이 나란히 돌아도 줄이 섞이지 않게 한 줄씩 덧붙인다.</summary>
    internal static void Mark(string line)
    {
        lock (MarkGate)
        {
            File.AppendAllText(Environment.GetEnvironmentVariable(MarkerVariable)!, line + "\n");
        }
    }
}

/// <summary>
/// 감시 한도의 두 배 동안 막혔다가 끝나는 시험(계획 #60의 본문처럼). 한도를 넘긴 뒤 뒤늦게 끝나도
/// 거짓 통과나 이름 없는 결과를 남기지 않아야 한다. 따로 모음이어서 <see cref="UiWatchdogProbe"/>와 나란히 돈다.
/// </summary>
[TestCaseOrderer("NurseScheduler.Tests.DisplayNameOrderer", "NurseScheduler.Tests")]
public class UiWatchdogProbeLate
{
    [UiProbeFact]
    public void L1_Late()
    {
        UiWatchdogProbe.Mark("L1_Late start");
        Thread.Sleep(TestRosters.Stalled * 2);
        UiWatchdogProbe.Mark("L1_Late end");
    }

    [UiProbeFact]
    public void L2_Follower() => UiWatchdogProbe.Mark("L2_Follower start");
}

/// <summary>
/// 늦게 끝나는 본문(L1)이 끝나고 그 뒤 메시지가 흐를 시간까지 테스트 호스트를 붙잡아 둔다. 일반 <c>[Fact]</c>라서 멈춘 본문에 붙잡히지 않는다.
/// </summary>
public class UiWatchdogProbeKeepAlive
{
    [ProbeFact]
    public void K1_WaitForLateBody()
    {
        string marker = Environment.GetEnvironmentVariable(UiWatchdogProbe.MarkerVariable)!;
        var timer = Stopwatch.StartNew();
        while (!ReadMarker(marker).Contains("L1_Late end"))
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(60), "L1_Late 본문이 끝나지 않았습니다.");
            Thread.Sleep(50);
        }

        Thread.Sleep(2000); // 늦은 메시지가 있다면 흘러 나올 시간.
    }

    // 다른 시험이 덧붙이는 중에도 읽을 수 있게 쓰기를 허용해 연다.
    private static string[] ReadMarker(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
