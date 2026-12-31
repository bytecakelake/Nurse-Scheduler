using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NurseScheduler.Services.Logging;

const int perWriter = 4000;
const int fileCap = 10_000;
if (args.Length == 4 && args[0] == "blocked-writer")
{
    using var log = new DiagnosticLog(args[1]);
    log.Info("probe.blocked");
    return log.Flush(TimeSpan.FromSeconds(10)) ? 0 : 3;
}

if (args.Length == 4 && args[0] == "writer")
{
    var (folder, writer) = (args[1], args[2]);
    using var log = new DiagnosticLog(folder, fileCap, int.Parse(args[3], CultureInfo.InvariantCulture));
    File.WriteAllText(Path.Combine(folder, writer + ".ready"), "");
    if (!SpinWait.SpinUntil(() => File.Exists(Path.Combine(folder, "start")), TimeSpan.FromSeconds(30)))
        return 1;
    string filler = new('x', 100);
    for (int i = 0; i < perWriter; i++)
    {
        log.Info("probe.write", ("who", writer), ("n", i), ("data", filler));
        if (i % 100 == 99 && !log.Flush(TimeSpan.FromSeconds(15)))
            return 2;
    }
    return 0;
}

try
{
    await RunWhileLockIsHeld();
    await Run(totalCap: 10_000_000, retainAll: true);
    await Run(totalCap: 30_000, retainAll: false);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"FAIL: {error.Message}");
    return 1;
}

static async Task Run(int totalCap, bool retainAll)
{
    var dir = Directory.CreateTempSubdirectory("nurse-log-probe-");
    try
    {
        using var first = Start(dir.FullName, "a", totalCap);
        using var second = Start(dir.FullName, "b", totalCap);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(Path.Combine(dir.FullName, "a.ready")) || !File.Exists(Path.Combine(dir.FullName, "b.ready")))
                await Task.Delay(10, deadline.Token);
            File.WriteAllText(Path.Combine(dir.FullName, "start"), "");
            await Task.WhenAll(first.WaitForExitAsync(deadline.Token), second.WaitForExitAsync(deadline.Token));
            if (first.ExitCode != 0 || second.ExitCode != 0)
                throw new InvalidOperationException($"Writers exited with {first.ExitCode} and {second.ExitCode}.");
        }
        finally
        {
            Stop(first);
            Stop(second);
        }

        var files = dir.GetFiles("*.log");
        long bytes = files.Sum(file => file.Length);
        var keys = new HashSet<(string Writer, int Number)>();
        foreach (var file in files)
        {
            string[] lines = File.ReadAllLines(file.FullName);
            if (lines.Length == 0 || file.Length - (Encoding.UTF8.GetByteCount(lines[^1]) + 1) >= fileCap)
                throw new InvalidOperationException($"Roll limit exceeded before the last line: {file.Length} bytes.");
            foreach (string line in lines)
            {
                var match = Regex.Match(line, @"^\S+ INFO probe\.write pid=\d+ who=([ab]) n=(\d+) data=x{100}$");
                if (!match.Success || !int.TryParse(match.Groups[2].Value, out int number) || number >= perWriter ||
                    !keys.Add((match.Groups[1].Value, number)))
                    throw new InvalidOperationException("A line was damaged, duplicated, or dropped.");
            }
        }

        if (files.Length < 2 || bytes > totalCap || (retainAll ? keys.Count != 2 * perWriter : keys.Count >= 2 * perWriter))
            throw new InvalidOperationException($"Unexpected retention: {keys.Count} lines, {files.Length} files, {bytes} bytes.");
        Console.WriteLine($"PASS: {keys.Count}/{2 * perWriter} lines, {files.Length} files, {bytes} bytes, max file {files.Max(file => file.Length)} bytes.");
    }
    finally
    {
        dir.Delete(recursive: true);
    }
}

static async Task RunWhileLockIsHeld()
{
    var dir = Directory.CreateTempSubdirectory("nurse-log-lock-probe-");
    try
    {
        using var held = new FileStream(Path.Combine(dir.FullName, "diagnostic.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        using var child = Start(dir.FullName, "a", 0, mode: "blocked-writer");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await child.WaitForExitAsync(deadline.Token);
            if (child.ExitCode != 0 || dir.GetFiles("*.log").Length != 0)
                throw new InvalidOperationException("A second process did not honor the folder lock.");
        }
        finally
        {
            Stop(child);
        }
        Console.WriteLine("PASS: a separate process honors the held folder lock.");
    }
    finally
    {
        dir.Delete(recursive: true);
    }
}

static Process Start(string folder, string writer, int cap, string mode = "writer")
{
    var launch = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(launch.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        launch.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "NurseScheduler.DiagnosticLogProbe.dll"));
    foreach (string arg in new[] { mode, folder, writer, cap.ToString(CultureInfo.InvariantCulture) })
        launch.ArgumentList.Add(arg);
    return Process.Start(launch) ?? throw new InvalidOperationException("The log writer did not start.");
}

static void Stop(Process process)
{
    if (process.HasExited)
        return;
    process.Kill();
    process.WaitForExit();
}
