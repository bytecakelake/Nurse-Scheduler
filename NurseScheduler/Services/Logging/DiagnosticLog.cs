using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.Services.Logging;

/// <summary>
/// 버그를 추적하려고 일정량만 보관하는 진단 로그. 직원 이름, 파일 경로, 예외 메시지, 화면 문구, 근무표 내용은 남기지 않는다.
/// 쓰기는 별도 스레드가 맡고, 앱이 끝나거나 죽기 전에는 <see cref="Flush"/>로 기다린다. 로그 때문에 앱을 멈추지 않는다.
/// </summary>
public sealed class DiagnosticLog : IDisposable
{
    /// <summary>파일에 이 크기 이상 썼으면 다음 줄부터 새 파일로 넘어간다.</summary>
    public const int DefaultMaxFileBytes = 10 * 1024 * 1024;
    /// <summary>로그 파일 전체의 용량 한도. 넘으면 오래된 파일부터 지운다.</summary>
    public const int DefaultMaxTotalBytes = 100 * 1024 * 1024;
    private const int MaxPendingLines = 2000;
    private const int RepeatWindowMs = 10_000;
    private const int MaxRepeatKeys = 256;
    private const int BatchSize = 64;

    /// <summary>아무것도 쓰지 않는 로그. 테스트와 화면 미리 보기가 쓴다.</summary>
    public static DiagnosticLog Off { get; } = new();

    private readonly DiagnosticFileStore? _store;
    private readonly Func<DateTimeOffset> _now = static () => DateTimeOffset.Now;
    private readonly int _maintenanceMs;
    private readonly int _processId = Environment.ProcessId;
    private readonly object _gate = new();
    private readonly Queue<string> _pending = new();
    private readonly List<string> _retained = new(); // 쓰기에 실패한 묶음 중 아직 못 쓴 줄. 다음 묶음의 앞에서 다시 쓴다.
    private readonly Dictionary<(LogLevel Level, string Name), RepeatEntry> _repeats = new();
    private Thread? _thread;
    private bool _writing;
    private bool _flush;
    private bool _disposed;
    private long _queueDropped;
    private long _writeDropped; // 쓰기 스레드에서만 접근합니다.
    private Exception? _lastFatal;

    private sealed class RepeatEntry(long expires)
    {
        public long Expires { get; } = expires;
        public long Count { get; set; }
    }

    private DiagnosticLog() { }

    /// <summary>기본 폴더(<c>데이터 폴더/logs</c>)에 쓰는 로그. 폴더는 처음 쓸 때 만듭니다.</summary>
    public static DiagnosticLog OpenDefault()
    {
        try
        {
            return new DiagnosticLog(DefaultFolder());
        }
        catch (Exception)
        {
            return Off;
        }
    }

    /// <summary><see cref="DatabaseService"/>가 데이터베이스를 두는 폴더(<see cref="AppFolders.Data"/>) 아래 <c>logs</c>.</summary>
    public static string DefaultFolder() => Path.Combine(AppFolders.Data, "logs");

    internal DiagnosticLog(
        string folder,
        int maxFileBytes = DefaultMaxFileBytes,
        int maxTotalBytes = DefaultMaxTotalBytes,
        Func<DateTimeOffset>? now = null,
        Func<int>? retryDelay = null,
        Action<string>? delete = null,
        int maintenanceMs = 60_000,
        Action<string>? beforeFileOpen = null)
    {
        _store = new DiagnosticFileStore(folder, maxFileBytes, maxTotalBytes, retryDelay, delete, beforeFileOpen);
        _now = now ?? _now;
        _maintenanceMs = maintenanceMs;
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
        Write(LogLevel.Error, error?.Code ?? "_", () =>
        {
            ArgumentNullException.ThrowIfNull(error);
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
        if (_store is null)
            return;

        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return;

                long tick = Environment.TickCount64;
                var key = (level, LogLine.Token(name));
                bool canSummarize = level is LogLevel.Warn or LogLevel.Error;
                if (canSummarize && _repeats.TryGetValue(key, out var entry))
                {
                    if (tick < entry.Expires)
                    {
                        entry.Count++;
                        Monitor.PulseAll(_gate);
                        return;
                    }

                    _repeats.Remove(key);
                    if (entry.Count > 0)
                        Enqueue(RepeatLine(key, entry.Count));
                }

                if (_pending.Count + _retained.Count >= MaxPendingLines)
                {
                    _queueDropped++;
                    return;
                }

                Enqueue(Line(level, name, values()));
                if (canSummarize && _repeats.Count < MaxRepeatKeys)
                    _repeats.Add(key, new RepeatEntry(tick + RepeatWindowMs));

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
            // 로그 때문에 앱이 멈추면 안 됩니다.
        }
    }

    private void Enqueue(string line)
    {
        if (_pending.Count + _retained.Count < MaxPendingLines)
            _pending.Enqueue(line);
        else
            _queueDropped++;
    }

    private string Line(LogLevel level, string name, IEnumerable<(string Key, object? Value)> values) =>
        LogLine.Format(_now(), level, name, values.Prepend(("pid", _processId)));

    private string RepeatLine((LogLevel Level, string Name) key, long count) =>
        Line(key.Level, key.Name, [("summary", count.ToString(CultureInfo.InvariantCulture) + "회 반복")]);

    /// <summary>대기열과 반복 요약을 디스크에 보내기를 기다립니다. 기본 제한 시간은 3초입니다.</summary>
    public bool Flush(TimeSpan? timeout = null)
    {
        try
        {
            long start = Environment.TickCount64;
            long limit = (long)(timeout ?? TimeSpan.FromSeconds(3)).TotalMilliseconds;
            lock (_gate)
            {
                if (_thread is null)
                    return true;

                if (_repeats.Values.Any(entry => entry.Count > 0))
                {
                    _flush = true;
                    Monitor.PulseAll(_gate);
                }

                while (_pending.Count > 0 || _retained.Count > 0 || _writing || _flush)
                {
                    long left = limit - (Environment.TickCount64 - start);
                    if (left <= 0 || !Monitor.Wait(_gate, (int)Math.Min(left, int.MaxValue)))
                        return false;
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
        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate);
        }
        Flush();
    }

    private void WriteLoop()
    {
        long maintenanceAt = Environment.TickCount64 + _maintenanceMs;
        while (true)
        {
            List<string> batch = [];
            int retainedInBatch;
            long queueDropped;
            lock (_gate)
            {
                while (true)
                {
                    long tick = Environment.TickCount64;
                    long wakeAt = maintenanceAt;
                    while (batch.Count < BatchSize && _retained.Count > 0)
                    {
                        batch.Add(_retained[0]);
                        _retained.RemoveAt(0);
                    }
                    retainedInBatch = batch.Count; // 이 가짓수만큼은 이미 한 번 재시도한 줄이다.
                    while (batch.Count < BatchSize && _pending.TryDequeue(out var line))
                        batch.Add(line);

                    foreach (var (key, entry) in _repeats)
                    {
                        if (tick >= entry.Expires || _disposed || _flush)
                        {
                            if (entry.Count > 0 && batch.Count < BatchSize)
                            {
                                batch.Add(RepeatLine(key, entry.Count));
                                entry.Count = 0;
                            }
                            if (entry.Count == 0 && (tick >= entry.Expires || _disposed))
                                _repeats.Remove(key);
                        }
                        else
                        {
                            wakeAt = Math.Min(wakeAt, entry.Expires);
                        }
                    }

                    _flush = _flush && _repeats.Values.Any(entry => entry.Count > 0);
                    if (batch.Count > 0 || (!_disposed && tick >= maintenanceAt))
                        break;
                    if (_disposed)
                        return;

                    Monitor.Wait(_gate, (int)Math.Clamp(wakeAt - tick, 1, int.MaxValue));
                }

                queueDropped = _queueDropped;
                _queueDropped = 0;
                _writing = true;
            }

            int saved = 0;
            bool reportedDrops = false;
            bool failed = false;
            try
            {
                _store!.Write(batch, () => saved++, Line, queueDropped, _writeDropped, () => reportedDrops = true, _now());
            }
            catch (Exception)
            {
                failed = true;
            }
            finally
            {
                lock (_gate)
                {
                    // 못 쓴 줄 가운데 아직 재시도하지 않은 것(새 줄)만 남겼다가 다음 쓰기의 앞에서 다시 쓴다.
                    // 이미 재시도한 줄이 또 실패하면 그때는 버리고 건수를 남긴다. 남기는 한도는 대기 줄과
                    // 남긴 줄을 합쳐서(쓰기 동안 새로 쌓인 _pending까지) 재고하므로, 한도를 넘치는 만큼은
                    // 가장 새로운 줄부터 버린다.
                    int unwritten = batch.Count - saved;
                    int alreadyRetried = Math.Clamp(retainedInBatch - saved, 0, unwritten);
                    int restored = failed ? unwritten - alreadyRetried : 0;
                    int overflow = _pending.Count + _retained.Count + restored - MaxPendingLines;
                    if (overflow > 0)
                        restored = Math.Max(0, restored - overflow);
                    if (restored > 0)
                        _retained.InsertRange(_retained.Count, batch.GetRange(saved + alreadyRetried, restored));
                    _writeDropped = (reportedDrops ? 0 : _writeDropped) + unwritten - restored;
                    if (!reportedDrops)
                        _queueDropped += queueDropped;
                    _writing = false;
                    maintenanceAt = Environment.TickCount64 + _maintenanceMs;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }
}
