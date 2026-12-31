using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NurseScheduler.Cli;
using NurseScheduler.Models;
using NurseScheduler.Services;

// #55 탐침. 인자 없이 실행하면 실제 하위 프로세스를 띄워 두 가지 시나리오를 검증하고 PASS/FAIL을 한 줄씩 알린다.
//   1) interrupt-drain: 표준 오류를 소비자가 읽지 않는 파이프로 가득 채운 상태에서 SIGINT 한 번 → 계산 취소가
//      바로 전달되고(계산이 멈춘다), 표준 오류를 읽기 시작하면 그 뒤의 안내를 남기고 종료 코드 3으로 끝난다.
//      이때 아직 쓰지 못한 진행 줄은 결과 뒤에 이어서 남으면 안 된다.
//   2) interrupt-exit: 같은 막힌 상태에서 SIGINT 두 번 → 표준 오류를 읽지 않고도 바로 종료 코드 130으로 끝난다.
//   3) cleanup-exit: 계산이 스스로 끝난 뒤 남은 진행 출력을 버리느라 막힌 쓰기를 기다릴 때, 그 기다림 동안의
//      첫 SIGINT는 조용히 지나가고(끝나지 않는다), 두 번째는 표준 오류를 읽지 않고도 종료 코드 130으로 끝낸다.
//      Ctrl+C 처리가 정리가 끝나기 전에 닫히면 첫 SIGINT가 과정을 그대로 끝내므로 이 시나리오로 잡는다.
// 하위 프로세스 모드는 `generate-child <데이터베이스 경로> <시나리오>`다. 계산만 정해 둔 동작으로 바꿔 끼우고
// 나머지(터미널, Ctrl+C 처리, 진행 줄 출력, 명령 흐름, 종료 코드)는 명령줄의 실제 코드다.
// Linux와 macOS에서 동작한다(FIONREAD 값이 운영체제마다 다르다). Windows에서는 실행하지 않는다.
//
// 표시 줄(마커)은 표준 오류가 막혀도 흐를 수 있어야 하므로 표준 출력에 libc write로 직접 쓴다. .NET의
// Console/OpenStandard 출력·오류 스트림은 서로 잠금을 공유하는 듯하여, 표준 오류 쓰기가 막히면 표준 출력 쓰기도
// 함께 막힌다(실제로 확인됨). 마커가 막히면 "계산이 멈췄다"는 증거를 읽을 수 없으므로 직접 쓴다.

if (args.Length == 2 && args[0] == "make-db")
{
    using var db = new DatabaseService(args[1]);
    foreach (var (name, role, teamId) in Staff())
    {
        if (db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = name, Role = role, TeamId = teamId, MaxConsecutiveDays = 4 }) is { } error)
        {
            Console.Error.WriteLine($"FAIL: 직원을 등록하지 못했습니다: {error.Code}");
            return 1;
        }
    }

    return 0;
}

if (args.Length == 3 && args[0] == "generate-child")
{
    return RunChild(args[1], args[2]);
}

return RunParent();

int RunChild(string dbPath, string scenario)
{
    // 부모 탐침이 죽으면(시험 한도 초과로 강제 종료 등) 이 자식도 함께 끝나게 한다. 표준 오류가 막힌 채
    // 남은 자식은 과정이 끝나도 살아 있으므로, 같은 컨테이너를 쓰는 다른 작업을 막지 않게 하는 최소 안전장치다.
    if (OperatingSystem.IsLinux())
    {
        _ = Native.SetParentDeathSignal();
    }

    var term = Terminal.ForConsole();
    var goSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    // 부모의 명령을 읽는 스레드. `fill`은 표준 오류 파이프를 가득 채우는 쓰기를 시작하고, `go`는 계산이
    // 스스로 끝난 흉내(정리가 막힌 쓰기를 기다리는 상태를 만드는 통과 신호)다.
    var commands = new Thread(() =>
    {
        try
        {
            while (Console.In.ReadLine() is { } line)
            {
                if (line == "fill")
                {
                    StartFiller();
                }
                else if (line == "go")
                {
                    goSignal.TrySetResult();
                }
            }
        }
        catch (Exception)
        {
            // 부모가 먼저 닫으면 조용히 끝낸다.
        }
    })
    { IsBackground = true, Name = "probe-commands" };
    commands.Start();

    return CliApp.Run(["generate", "2026-05"], term, () => new CliContext(new DatabaseService(dbPath), term)
    {
        Generate = (request, progress, token) =>
        {
            Mark("RUNNING");
            var assignments = request.WorkingStaff.ToDictionary(
                s => s.Id, s => new Dictionary<int, string> { [1] = ShiftCodes.Day });
            if (scenario == "cleanup-exit")
            {
                // 계산이 스스로 끝난 흉내: 부모의 통과 신호까지는 계속 진행 줄을 알린다(막힌 표준 오류 뒤에 쌓인다).
                // 그 뒤의 진행 출력 정리는 남은 줄을 버리느라 막힌 쓰기를 기다리게 된다.
                while (!goSignal.Task.IsCompleted)
                {
                    progress(new ScheduleProgress { Assignments = assignments, SolutionCount = 1 });
                    Thread.Sleep(250);
                }

                return new ScheduleResult { IsFeasible = true, Assignments = assignments, Seed = 1 };
            }

            // 진행 줄은 제품의 진행 콜백 경로를 그대로 쓴다(취소를 듣기 전까지 계속 알린다).
            while (!token.IsCancellationRequested)
            {
                progress(new ScheduleProgress { Assignments = assignments, SolutionCount = 1 });
                Thread.Sleep(250);
            }

            Mark("SOLVER_CANCELLED");
            if (scenario == "exit")
            {
                // 첫 Ctrl+C 뒤에도 계산은 돌아가는 중이라 Ctrl+C 처리가 살아 있다. 두 번째 Ctrl+C는 바로 끝내야
                // 하므로 여기서 부모의 통과 신호를 기다리는 동안 끝난다(기다리지 못하고 돌아오면 시험이 실패한다).
                goSignal.Task.Wait(TimeSpan.FromSeconds(30));
            }

            return new ScheduleResult { IsFeasible = false, StoppedByUser = true };
        },
    });

    static void StartFiller()
    {
        // 표준 오류(fd 2)에 아주 큰 덩어리를 직접 쓴다. 소비자가 읽지 않으면 파이프가 가득 차고 이 쓰기는
        // 멈춘 채로 둔다. .NET Console의 공용 잠금을 쓰지 않도록 libc write로 직접 쓰는데, 그래야 막힌 쓰기가
        // 다른 스레드의 표시 줄까지 막아 놓지 않는다. 제품(Terminal)의 표준 오류 쓰기끼리의 차례는 출력 잠금이
        // 지키고, 이 덩어리는 줄 경계를 해치지 않는 크기의 끼어듦만 남긴다.
        var filler = new Thread(() =>
        {
            byte[] chunk = new byte[1_000_000];
            Array.Fill(chunk, (byte)'#');
            Native.WriteAll(2, chunk);
        })
        { IsBackground = true, Name = "probe-filler" };
        filler.Start();

        // 파이프가 가득 찼는지는 자기 표준 오류(fd 2)의 FIONREAD로 센다. 두 번 폴링해도 늘지 않으면 가득 찬
        // 것이므로 부모에게 알린다. 뒤의 검증이 이 신호에 기대므로 시간 안에 오지 않으면 부모가 실패로 처리한다.
        var watcher = new Thread(() =>
        {
            int previous = -1;
            for (int i = 0; i < 400; i++)
            {
                Thread.Sleep(50);
                _ = Native.IoctlFionRead(2, out int pending);
                if (pending >= 15_000 && pending == previous)
                {
                    Mark("FILLED");
                    return;
                }

                previous = pending;
            }
        })
        { IsBackground = true, Name = "probe-watcher" };
        watcher.Start();
    }
}

static int RunParent()
{
    if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
    {
        return Fail("이 탐침은 Linux와 macOS에서만 동작합니다.");
    }

    var dir = Directory.CreateTempSubdirectory("nurse-cli55-");
    try
    {
        // 이 탐침을 부른 과정(시험 주자)이 SIGINT를 무시하고 시작했을 수 있다. 무시 상태는 exec를 거쳐 자식에게도
        // 그대로 남는데, .NET은 시작할 때 SIGINT가 무시 상태면 그대로 두어 CancelKeyPress가 오지 않는다. 그래서
        // 자식을 띄우기 전에 이 과정의 SIGINT를 기본 동작으로 되돌린다(이 탐침 자체는 Ctrl+C 처리를 쓰지 않는다).
        if (Native.ResetSigintToDefault() != 0)
        {
            return Fail($"SIGINT 기본 동작으로 되돌리지 못했습니다(errno {Marshal.GetLastWin32Error()}).");
        }

        string dbPath = Path.Combine(dir.FullName, "roster.db");
        using (var db = new DatabaseService(dbPath))
        {
            foreach (var (name, role, teamId) in Staff())
            {
                if (db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = name, Role = role, TeamId = teamId, MaxConsecutiveDays = 4 }) is { } error)
                {
                    return Fail($"직원을 등록하지 못했습니다: {error.Code}");
                }
            }
        }

        InterruptAndDrain(dbPath);
        Console.WriteLine("PASS: 첫 SIGINT는 막힌 표준 오류와 무관하게 계산을 멈추고, 읽기를 시작하면 결과 뒤에 오래된 진행 줄 없이 종료 코드 3으로 끝난다.");
        InterruptAndExit(dbPath);
        Console.WriteLine("PASS: 두 번째 SIGINT는 표준 오류를 읽지 않고도 바로 종료 코드 130으로 끝난다.");
        InterruptDuringCleanupAndExit(dbPath);
        Console.WriteLine("PASS: 계산이 끝난 뒤 막힌 진행 출력 정리를 기다리는 동안에도 첫 SIGINT는 조용히 지나가고 두 번째는 종료 코드 130으로 바로 끝낸다.");
        return 0;
    }
    catch (Exception error)
    {
        return Fail(error.Message);
    }
    finally
    {
        dir.Delete(recursive: true);
    }

    static int Fail(string message)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        return 1;
    }
}

// 탐침이 쓰는 시험 직원(번호 1~10, 팀마다 리더 1·일반 3·신규 1). 명령줄 시험의 CliTestRosters와 같은 구성이다.
static (string Name, NurseRole Role, int TeamId)[] Staff() =>
[
    ("김수간 (L1)", NurseRole.Leader, 1),
    ("이간호 (G1)", NurseRole.General, 1),
    ("박간호 (G2)", NurseRole.General, 1),
    ("최간호 (G3)", NurseRole.General, 1),
    ("정신규 (N1)", NurseRole.Newbie, 1),
    ("한수간 (L2)", NurseRole.Leader, 2),
    ("윤간호 (G4)", NurseRole.General, 2),
    ("장간호 (G5)", NurseRole.General, 2),
    ("임간호 (G6)", NurseRole.General, 2),
    ("강신규 (N2)", NurseRole.Newbie, 2),
];

// 시나리오 1: SIGINT 한 번 → 계산 취소 → 표준 오류를 읽은 뒤에만 종료.
static void InterruptAndDrain(string dbPath)
{
    using var child = StartChild(dbPath, "drain");
    try
    {
        var lines = ReadLines(child.StandardOutput);

        Expect(lines, "RUNNING", TimeSpan.FromSeconds(30), "계산이 시작되지 않았습니다.");
        Send(child.StandardInput, "fill");
        Expect(lines, "FILLED", TimeSpan.FromSeconds(30), "표준 오류 파이프가 가득 차지 않았습니다.");

        SendSignal(child);
        var stop = Stopwatch.StartNew();
        Expect(lines, "SOLVER_CANCELLED", TimeSpan.FromSeconds(10), "첫 SIGINT가 계산 취소를 전달하지 않았습니다.");
        if (stop.Elapsed > TimeSpan.FromSeconds(5))
        {
            throw new InvalidOperationException($"첫 SIGINT 뒤 취소가 늦었습니다: {stop.ElapsedMilliseconds}ms");
        }

        Thread.Sleep(1_000);
        if (child.HasExited)
        {
            // 파이프가 가득 찼다면 뒤늦은 안내를 쓰려다 막혀 아직 살아 있어야 한다. 이것이 막힌 파이프의 증거다.
            throw new InvalidOperationException($"표준 오류를 읽기 전에 끝났습니다(종료 코드 {child.ExitCode}).");
        }

        // 읽기를 시작하면 막힌 쓰기가 풀리고 남은 안내를 남기고 끝난다.
        string errors = ReadAll(child.StandardError, TimeSpan.FromSeconds(30));
        child.WaitForExit(TimeSpan.FromSeconds(10));
        if (child.ExitCode != 3)
        {
            throw new InvalidOperationException($"종료 코드가 3이 아닙니다: {child.ExitCode}");
        }

        if (!errors.Contains("생성을 취소했습니다", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("막힌 뒤의 안내(생성을 취소했습니다)가 표준 오류에 남지 않았습니다.");
        }

        // 결과 뒤에 오래된 진행 줄이 이어서 남지 않는다. 기다리는 동안 쌓였던 안내(멈추는 중)도 버려진다.
        string after = errors[(errors.LastIndexOf("생성을 취소했습니다", StringComparison.Ordinal) + "생성을 취소했습니다".Length)..];
        if (after.Contains("더 공정한 근무표를 찾는 중", StringComparison.Ordinal) || after.Contains("멈추는 중입니다", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("결과 뒤에 오래된 진행 줄이 남았습니다.");
        }
    }
    finally
    {
        Stop(child);
    }
}

// 시나리오 3: 계산이 스스로 끝난 뒤 막힌 진행 출력 정리를 기다리는 동안 SIGINT 두 번 → 읽지 않고 바로 종료.
static void InterruptDuringCleanupAndExit(string dbPath)
{
    using var child = StartChild(dbPath, "cleanup-exit");
    try
    {
        var lines = ReadLines(child.StandardOutput);

        Expect(lines, "RUNNING", TimeSpan.FromSeconds(30), "계산이 시작되지 않았습니다.");
        Send(child.StandardInput, "fill");
        Expect(lines, "FILLED", TimeSpan.FromSeconds(30), "표준 오류 파이프가 가득 차지 않았습니다.");
        Thread.Sleep(1_000); // 안내 스레드가 막힌 쓰기 속에 확실히 머물게 한다.

        Send(child.StandardInput, "go"); // 계산이 스스로 끝난다. 그 뒤의 정리는 막힌 쓰기를 기다린다.
        Thread.Sleep(1_000);
        if (child.HasExited)
        {
            throw new InvalidOperationException($"정리에서 기다리기 전에 끝났습니다(종료 코드 {child.ExitCode}).");
        }

        // 정리를 기다리는 동안의 첫 SIGINT는 조용히 지나간다(프로세스가 끝나지 않는다).
        SendSignal(child);
        Thread.Sleep(2_000);
        if (child.HasExited)
        {
            throw new InvalidOperationException($"정리 중의 첫 SIGINT로 끝났습니다(종료 코드 {child.ExitCode}).");
        }

        // 두 번째 SIGINT는 표준 오류를 읽지 않고도 바로 끝낸다.
        SendSignal(child);
        if (!child.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException("두 번째 SIGINT 뒤에도 끝나지 않았습니다.");
        }

        if (child.ExitCode != 130)
        {
            throw new InvalidOperationException($"두 번째 SIGINT의 종료 코드가 130이 아닙니다: {child.ExitCode}.");
        }
    }
    finally
    {
        Stop(child);
    }
}

// 시나리오 2: SIGINT 두 번 → 읽지 않고 바로 종료.
static void InterruptAndExit(string dbPath)
{
    using var child = StartChild(dbPath, "exit");
    try
    {
        var lines = ReadLines(child.StandardOutput);

        Expect(lines, "RUNNING", TimeSpan.FromSeconds(30), "계산이 시작되지 않았습니다.");
        Send(child.StandardInput, "fill");
        Expect(lines, "FILLED", TimeSpan.FromSeconds(30), "표준 오류 파이프가 가득 차지 않았습니다.");

        SendSignal(child);
        Expect(lines, "SOLVER_CANCELLED", TimeSpan.FromSeconds(10), "첫 SIGINT가 계산 취소를 전달하지 않았습니다.");
        SendSignal(child);
        if (!child.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException("두 번째 SIGINT 뒤에도 끝나지 않았습니다.");
        }

        if (child.ExitCode != 130)
        {
            throw new InvalidOperationException($"두 번째 SIGINT의 종료 코드가 130이 아닙니다: {child.ExitCode}");
        }
    }
    finally
    {
        Stop(child);
    }
}

static Process StartChild(string dbPath, string scenario)
{
    var launch = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true,
    };
    if (Path.GetFileNameWithoutExtension(launch.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
    {
        launch.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CliInterruptProbe.dll"));
    }

    launch.ArgumentList.Add("generate-child");
    launch.ArgumentList.Add(dbPath);
    launch.ArgumentList.Add(scenario);
    return Process.Start(launch) ?? throw new InvalidOperationException("탐침 프로세스를 시작하지 못했습니다.");
}

static void Stop(Process child)
{
    if (!child.HasExited)
    {
        child.Kill();
        child.WaitForExit();
    }
}

// 표준 출력을 줄마다 읽어 모은다. 시험 본문은 기다리는 줄만 골라 본다.
static WaitingLines ReadLines(StreamReader output)
{
    var lines = new WaitingLines();
    _ = Task.Run(async () =>
    {
        try
        {
            while (await output.ReadLineAsync() is { } line)
            {
                lines.Add(line);
            }
        }
        catch (Exception)
        {
            // 자식이 끝나면 조용히 끝낸다.
        }
    });
    return lines;
}

static void Expect(WaitingLines lines, string marker, TimeSpan limit, string message)
{
    if (!lines.Wait(marker, limit))
    {
        throw new TimeoutException($"{message} (기다린 줄: {marker}, 지금까지의 표준 출력: {lines.Brief()})");
    }
}

static void Send(StreamWriter input, string command)
{
    input.WriteLine(command);
    input.Flush();
}

static void SendSignal(Process child)
{
    if (Native.Kill(child.Id, Native.SignalInterrupt) != 0)
    {
        throw new InvalidOperationException($"SIGINT를 보내지 못했습니다(errno {Marshal.GetLastWin32Error()}).");
    }
}

static string ReadAll(StreamReader errors, TimeSpan limit)
{
    var read = errors.ReadToEndAsync();
    if (!read.Wait(limit))
    {
        throw new TimeoutException("표준 오류를 다 읽지 못했습니다.");
    }

    return read.Result;
}

// 표시 줄을 표준 출력(fd 1)에 libc write로 직접 쓴다.
static void Mark(string line)
{
    byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
    Native.WriteAll(1, bytes);
}
// 기다리는 줄이 나올 때까지 묶어 두는 작은 대기열.
file sealed class WaitingLines()
{
    private readonly object _gate = new();
    private readonly List<string> _items = [];

    public void Add(string line)
    {
        lock (_gate)
        {
            _items.Add(line);
        }
    }

    public bool Wait(string marker, TimeSpan limit)
    {
        for (var limitAt = DateTime.UtcNow + limit; DateTime.UtcNow < limitAt; Thread.Sleep(20))
        {
            lock (_gate)
            {
                if (_items.Contains(marker))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // 실패를 알릴 때 볼 수 있게 지금까지의 줄을 요약한다.
    public string Brief()
    {
        lock (_gate)
        {
            string[] shown = [.. _items.Take(3), .. _items.Skip(Math.Max(3, _items.Count - 3))];
            return string.Join(" | ", shown.Distinct().Select(line => line.Length > 60 ? line[..60] + "…" : line));
        }
    }
}

file static class Native
{
    public const int SignalInterrupt = 2;
    private const int SigDefault = 0;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    public static int Kill(int pid, int signal) => kill(pid, signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int signal(int signal, int handler);

    // signal은 성공해도 이전 핸들러(주소)를 돌려주므로 실패(SIG_ERR = -1)만 살핀다.
    public static int ResetSigintToDefault() => signal(SignalInterrupt, SigDefault) == -1 ? -1 : 0;

    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    // PR_SET_PDEATHSIG(1)에 SIGKILL(9): 부모가 끝나면 커널이 이 프로세스를 끝낸다.
    public static bool SetParentDeathSignal() => prctl(1, 9, 0, 0, 0) == 0;

    [DllImport("libc", SetLastError = true)]
    private static extern long write(int fd, byte[] buffer, long count);

    // 끊김 없이 전부 쓴다. 신호에 끊기면(EINTR) 다시 쓴다.
    public static void WriteAll(int fd, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            long written = write(fd, buffer.AsSpan(offset).ToArray(), buffer.Length - offset);
            if (written <= 0)
            {
                if (written < 0 && Marshal.GetLastWin32Error() == 4) // EINTR
                {
                    continue;
                }

                return; // 더는 쓸 수 없으면 남은 부분을 포기한다(시험 도구다).
            }

            offset += (int)written;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, ulong request, out int pending);

    // FIONREAD: Linux 0x541B, macOS 0x4004667F.
    public static bool IoctlFionRead(int fd, out int pending)
    {
        ulong request = OperatingSystem.IsMacOS() ? 0x4004667FuL : 0x541BuL;
        return ioctl(fd, request, out pending) == 0;
    }
}
