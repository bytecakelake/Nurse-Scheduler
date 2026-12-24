using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.Services.Logging;

/// <summary>
/// 버그를 추적하려고 일정량만 보관하는 진단 로그. 데이터 폴더 옆 <c>logs</c> 폴더의 <c>diagnostic.log</c>에 한 줄씩 덧붙이고,
/// 정한 크기를 넘으면 지금 파일을 <c>diagnostic-시각-프로세스-번호.log</c>로 바꾼 뒤 전체가 한도를 넘지 않을 때까지 오래된 파일부터 지운다.
/// 직원 이름, 파일 경로, 예외 메시지, 화면 문구, 근무표 내용은 남기지 않는다. 직원은 ID로만 나타낸다.
/// 로그는 앱을 막거나 느리게 하면 안 되므로, 쓰기 실패(디스크 가득, 읽기 전용 폴더, 다른 실행이 잡은 파일)는 몇 번 다시 해 보고 버리며
/// 밖으로 예외를 내지 않는다. 쓰기는 별도 스레드가 맡고, 앱이 끝나거나 죽기 전에는 <see cref="Flush"/>로 디스크까지 보낸다.
/// </summary>
public sealed class DiagnosticLog : IDisposable
{
    /// <summary>지금 파일이 이 크기를 넘기기 전에 새 파일로 넘어간다.</summary>
    public const int DefaultMaxFileBytes = 512 * 1024;

    /// <summary>로그 파일 전체의 한도. 넘으면 오래된 파일부터 지운다.</summary>
    public const int DefaultMaxTotalBytes = 3 * 1024 * 1024;

    private const string ActiveName = "diagnostic.log";
    private const string ArchivePrefix = "diagnostic-";
    private const string Extension = ".log";

    /// <summary>쓰기 스레드가 막혀 있어도 메모리가 늘지 않게 쌓아 두는 줄 수의 한도. 넘으면 새 줄을 버린다.</summary>
    private const int MaxPendingLines = 2000;

    // 다시 시도하기 전에 기다리는 시간(밀리초). 합쳐 약 1초이고 Flush의 기본 3초 안이다.
    private static readonly int[] RetryDelaysMs = [25, 50, 100, 200, 300, 300];

    /// <summary>아무것도 쓰지 않는 로그. 테스트와 화면 미리 보기가 쓴다.</summary>
    public static DiagnosticLog Off { get; } = new();

    private readonly string? _folder;
    private readonly int _maxFileBytes;
    private readonly int _maxTotalBytes;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<int> _sleep;
    private readonly int _processId = Environment.ProcessId;

    private readonly object _gate = new();
    private readonly Queue<string> _pending = new();
    private Thread? _thread;
    private bool _writing;
    private bool _disposed;
    private int _archiveCount;
    private bool _pruned;
    private Exception? _lastFatal;

    private DiagnosticLog()
    {
        _now = static () => DateTimeOffset.Now;
        _sleep = Thread.Sleep;
    }

    /// <summary>기본 폴더(<c>데이터 폴더/logs</c>)에 쓰는 로그. 폴더는 처음 쓸 때 만든다.</summary>
    public static DiagnosticLog OpenDefault()
    {
        try
        {
            return new DiagnosticLog(DefaultFolder());
        }
        catch (Exception)
        {
            return Off; // 로그 때문에 앱이 시작하지 못하면 안 된다.
        }
    }

    /// <summary><see cref="DatabaseService"/>가 데이터베이스를 두는 폴더(<c>LocalApplicationData/NurseScheduler</c>) 아래 <c>logs</c>.</summary>
    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NurseScheduler", "logs");

    internal DiagnosticLog(
        string folder,
        int maxFileBytes = DefaultMaxFileBytes,
        int maxTotalBytes = DefaultMaxTotalBytes,
        Func<DateTimeOffset>? now = null,
        Action<int>? sleep = null)
    {
        _sleep = sleep ?? Thread.Sleep;
        _folder = folder;
        _maxFileBytes = maxFileBytes;
        _maxTotalBytes = maxTotalBytes;
        _now = now ?? (static () => DateTimeOffset.Now);
    }

    public void Info(string name, params (string Key, object? Value)[] values) => Write(LogLevel.Info, name, () => values);

    public void Warn(string name, params (string Key, object? Value)[] values) => Write(LogLevel.Warn, name, () => values);

    public void Error(string name, params (string Key, object? Value)[] values) => Write(LogLevel.Error, name, () => values);

    /// <summary>처리한 예외를 남긴다. 종류, HResult, 호출 위치만 남기고 메시지는 남기지 않는다.</summary>
    public void Warn(string name, Exception exception, params (string Key, object? Value)[] values) =>
        Write(LogLevel.Warn, name, () => values.Concat(LogLine.ExceptionValues(exception)));

    public void Error(string name, Exception exception, params (string Key, object? Value)[] values) =>
        Write(LogLevel.Error, name, () => values.Concat(LogLine.ExceptionValues(exception)));

    /// <summary>
    /// 앱을 끝내거나 잃어버릴 예외를 남기고 디스크까지 보낸다. 예외를 다시 던지지도 삼키지도 않는다.
    /// 앞서 남긴 것과 같은 예외 객체(화면 스레드 예외가 곧이어 AppDomain에도 닿는 경우)는 다시 남기지 않는다.
    /// </summary>
    public void Fatal(string name, Exception exception)
    {
        try
        {
            lock (_gate)
            {
                if (ReferenceEquals(_lastFatal, exception))
                {
                    return;
                }

                _lastFatal = exception;
            }

            Write(LogLevel.Fatal, name, () => LogLine.ExceptionValues(exception));
            Flush();
        }
        catch (Exception)
        {
            // 로그 때문에 앱이 멈추면 안 된다.
        }
    }

    /// <summary>화면에 보인 오류 하나를 남긴다. 코드, 심각도, 로그용 값과 원인 예외(메시지 제외).</summary>
    public void Error(AppError error) =>
        Write(LogLevel.Error, error.Code, () =>
        {
            var values = new List<(string Key, object? Value)> { ("severity", error.Severity) };
            values.AddRange(error.Log.Select(pair => (pair.Key, (object?)pair.Value)));
            if (error.Cause is { } cause)
            {
                values.AddRange(LogLine.ExceptionValues(cause));
            }

            return values;
        });

    private void Write(LogLevel level, string name, Func<IEnumerable<(string Key, object? Value)>> values)
    {
        if (_folder is null)
        {
            return;
        }

        try
        {
            string line = LogLine.Format(_now(), level, name, values().Prepend(("pid", _processId)));
            lock (_gate)
            {
                if (_disposed || _pending.Count >= MaxPendingLines)
                {
                    return;
                }

                _pending.Enqueue(line);
                if (_thread is null)
                {
                    _thread = new Thread(WriteLoop) { IsBackground = true, Name = "DiagnosticLog" };
                    _thread.Start();
                }

                Monitor.PulseAll(_gate);
            }
        }
        catch (Exception)
        {
            // 로그 때문에 앱이 멈추면 안 된다.
        }
    }

    /// <summary>쌓인 줄이 모두 디스크에 쓰일 때까지 기다린다. 쓰기가 막혀 있으면 <paramref name="timeout"/>(기본 3초) 뒤에 포기하고 false를 돌려준다.</summary>
    public bool Flush(TimeSpan? timeout = null)
    {
        try
        {
            long start = Environment.TickCount64;
            long limit = (long)(timeout ?? TimeSpan.FromSeconds(3)).TotalMilliseconds;
            lock (_gate)
            {
                while (_pending.Count > 0 || _writing)
                {
                    long left = limit - (Environment.TickCount64 - start);
                    if (left <= 0 || !Monitor.Wait(_gate, (int)Math.Min(left, int.MaxValue)))
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        Flush();
        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate);
        }
    }

    private void WriteLoop()
    {
        while (true)
        {
            List<string> batch;
            lock (_gate)
            {
                while (_pending.Count == 0)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    Monitor.Wait(_gate);
                }

                batch = [.. _pending];
                _pending.Clear();
                _writing = true;
            }

            try
            {
                WriteBatch(batch);
            }
            catch (Exception)
            {
                // 쓰기 실패는 버린다.
            }

            lock (_gate)
            {
                _writing = false;
                Monitor.PulseAll(_gate);
            }
        }
    }

    private void WriteBatch(List<string> lines)
    {
        int next = 0; // 다시 시도할 때 이미 쓴 줄을 또 쓰지 않으려고 어디까지 썼는지 둔다.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Append(lines, ref next);
                return;
            }
            catch (IOException) when (attempt < RetryDelaysMs.Length)
            {
                // 다른 실행이나 백신이 잠시 파일을 잡고 있다.
                _sleep(RetryDelaysMs[attempt]);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private void Append(List<string> lines, ref int next)
    {
        Directory.CreateDirectory(_folder!);
        string active = Path.Combine(_folder!, ActiveName);
        if (!_pruned)
        {
            Prune();
            _pruned = true;
        }

        bool mayRoll = true;
        while (next < lines.Count)
        {
            if (!AppendUntilFull(active, lines, ref next, mayRoll))
            {
                // 지금 파일이 찼다. 이름을 바꾸지 못하면 이번 묶음은 그대로 이어서 쓴다(무한히 되풀이하지 않게).
                mayRoll = Roll(active);
            }
        }
    }

    // 파일을 혼자 쓰도록(FileShare.None) 열어 둔 채 끝에 덧붙인다. .NET의 덧붙이기는 열 때의 끝 위치를 기억해 그곳에 쓰므로,
    // 두 실행이 함께 열어 쓰면 서로의 줄을 덮어쓴다. 다른 실행이 쓰는 중이면 열기가 실패하고 WriteBatch가 잠시 뒤 다시 한다.
    // 줄 묶음은 한 번의 쓰기로 보내 줄이 반쪽만 남지 않게 한다. 한도가 차서 멈췄으면 false.
    private bool AppendUntilFull(string active, List<string> lines, ref int next, bool mayRoll)
    {
        using var file = new FileStream(active, FileMode.Append, FileAccess.Write, FileShare.None, bufferSize: 1);
        long size = file.Length;
        var buffer = new MemoryStream();
        bool full = false;
        while (next < lines.Count)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(lines[next]);
            if (mayRoll && size > 0 && size + bytes.Length > _maxFileBytes)
            {
                full = true;
                break;
            }

            buffer.Write(bytes);
            size += bytes.Length;
            next++;
        }

        file.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
        return !full;
    }

    // 이름을 바꾸지 못하면(다른 실행이 먼저 바꿨거나 파일이 잠겼다) 이번에는 그대로 두고 다음 쓰기에서 다시 본다.
    private bool Roll(string active)
    {
        string name = $"{ArchivePrefix}{_now().UtcDateTime:yyyyMMdd'T'HHmmssfff}-{_processId}-{_archiveCount++:D4}{Extension}";
        try
        {
            File.Move(active, Path.Combine(_folder!, name));
        }
        catch (Exception)
        {
            return false;
        }

        Prune();
        return true;
    }

    // 보관 파일의 합이 (전체 한도 - 지금 파일의 한도)를 넘는 동안 이름순(시각순)으로 가장 오래된 것을 지운다.
    // 지금 파일은 한도까지 자랄 수 있으므로 이렇게 해야 전체가 한도를 넘지 않는다. 지금 파일은 지우지 않는다.
    private void Prune()
    {
        var archives = Directory.EnumerateFiles(_folder!, $"{ArchivePrefix}*{Extension}")
            .Select(path => new FileInfo(path))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToList();
        long total = archives.Sum(file => file.Length);
        foreach (var file in archives)
        {
            if (total <= _maxTotalBytes - _maxFileBytes)
            {
                return;
            }

            try
            {
                long length = file.Length;
                file.Delete();
                total -= length;
            }
            catch (Exception)
            {
                // 다른 실행이 지웠거나 잠겨 있다. 다음에 다시 본다.
            }
        }
    }
}
