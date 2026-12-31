using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NLog;
using NLog.Config;
using NLog.Layouts;
using NLog.Targets;
using NLog.Targets.Wrappers;

namespace NurseScheduler.Services.Logging;

/// <summary>NLog에 쓰기, 롤링, 재시도를 맡기고 새 파일과 2.0.0 파일을 하나의 보관 한도로 정리합니다.</summary>
internal sealed partial class DiagnosticFileStore(
    string folder, int maxFileBytes, int maxTotalBytes, Func<int>? retryDelay, Action<string>? delete)
{
    internal const string ActiveName = "diagnostic-v2.log";
    private const int RetentionDays = 365;
    private readonly string _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    private long _pruneFailures;

    public void Write(
        List<string> lines,
        Action saved,
        Func<LogLevel, string, IEnumerable<(string Key, object? Value)>, string> format,
        long queueDropped,
        long writeDropped,
        Action reportedDrops,
        DateTimeOffset now)
    {
        // 원자적 덧붙이기만으로는 크기 확인과 삭제까지 원자적이지 않습니다. 한 묶음의 쓰기와 정리를 함께 잠급니다.
        string path = OperatingSystem.IsWindows() ? _folder.ToUpperInvariant() : _folder;
        string key = "NurseScheduler.DiagnosticLog." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        using var mutex = new Mutex(false, key, new NamedWaitHandleOptions { CurrentUserOnly = OperatingSystem.IsWindows(), CurrentSessionOnly = false });
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(1)))
                return;
        }
        catch (AbandonedMutexException)
        {
            // 먼저 쓰던 프로세스가 끝났지만 잠금은 얻었습니다. 디스크에 있는 파일부터 다시 봅니다.
        }

        try
        {
            if (lines.Count == 0 && !Directory.Exists(_folder) && queueDropped == 0 && writeDropped == 0 && _pruneFailures == 0)
                return;

            if (Directory.Exists(_folder))
                _pruneFailures += Prune(now, byAge: true);
            try
            {
                if (lines.Count > 0 || queueDropped > 0 || writeDropped > 0)
                {
                    using var factory = Open(out var sink);
                    foreach (string line in lines)
                    {
                        WriteLine(sink, line);
                        saved();
                    }

                    if (queueDropped > 0 || writeDropped > 0)
                    {
                        WriteLine(sink, format(LogLevel.Warn, "log.dropped", [("queue", queueDropped), ("write", writeDropped)]));
                        reportedDrops();
                    }
                }
            }
            finally
            {
                if (Directory.Exists(_folder))
                    _pruneFailures += Prune(now, byAge: false);
            }

            if (_pruneFailures > 0)
            {
                using (var factory = Open(out var sink))
                    WriteLine(sink, format(LogLevel.Warn, "log.prune-failed", [("count", _pruneFailures)]));
                _pruneFailures = Prune(now, byAge: false);
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private LogFactory Open(out RetryingTargetWrapper sink)
    {
        string file = Path.Combine(_folder, ActiveName);
        var target = new CappedAtomicFileTarget(maxFileBytes)
        {
            Name = "diagnostic-file",
            FileName = Layout.FromMethod(_ => file),
            Layout = Layout.FromMethod(e => e.Message),
            LineEnding = LineEndingMode.None, // LogLine이 LF를 붙입니다.
            ArchiveAboveSize = maxFileBytes,
            ArchiveSuffixFormat = "_{0:00000000}",
            KeepFileOpen = true,
        };
        var config = new LoggingConfiguration();
        sink = new RetryingTargetWrapper(target, retryCount: 4, retryDelayMilliseconds: 200);
        if (retryDelay is not null)
            sink.RetryDelayMilliseconds = Layout<int>.FromMethod(_ => retryDelay());
        // AOT에서는 래퍼의 하위 대상을 리플렉션으로 찾지 못할 수 있으므로 두 대상을 모두 등록합니다.
        config.AddTarget(target);
        config.AddRuleForAllLevels(sink);
        return new LogFactory { AutoShutdown = false, ThrowConfigExceptions = true, Configuration = config };
    }

    private static void WriteLine(RetryingTargetWrapper sink, string line)
    {
        // 동기 대상의 완료 콜백에서 확인합니다. Logger.Info는 대상 안에서 난 실패를 그대로 돌려주지 않을 수 있습니다.
        bool completed = false;
        Exception? failure = null;
        sink.WriteAsyncLogEvent(new LogEventInfo(NLog.LogLevel.Info, "diagnostic", line).WithContinuation(error =>
        {
            completed = true;
            failure = error;
        }));
        if (!completed || failure is not null)
            throw new IOException("Diagnostic log write failed.", failure);
    }

    // NLog 6.2.2가 롤링 중 IOException을 만나 기존 파일을 다시 열어도, 가득 찬 파일에는 덧붙이지 않습니다.
    // 파일 열기와 다음 파일명 선택, 쓰기 재시도는 NLog가 맡습니다.
    private sealed class CappedAtomicFileTarget(long limit) : AtomicFileTarget
    {
        protected override Stream CreateFileStream(string filePath, int bufferSize) =>
            new CappedStream(base.CreateFileStream(filePath, bufferSize), limit);
    }

    private sealed class CappedStream(Stream stream, long limit) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => stream.CanSeek;
        public override bool CanWrite => stream.CanWrite;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => stream.Position = value; }
        public override void Flush() => stream.Flush();
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void SetLength(long value) => stream.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length >= limit)
                throw new IOException("Diagnostic log file is full.");
            stream.Write(buffer, offset, count);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                stream.Dispose();
            base.Dispose(disposing);
        }
    }

    private long Prune(DateTimeOffset now, bool byAge)
    {
        var failed = 0L;
        try
        {
            var files = new DirectoryInfo(_folder).EnumerateFiles("diagnostic*.log", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            }).Where(file => LogFileName().IsMatch(file.Name))
                .OrderBy(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.Ordinal)
                .ToList();
            long total = byAge ? 0 : files.Sum(file => file.Length);
            var cutoff = now.UtcDateTime.AddDays(-RetentionDays);
            foreach (var file in files)
            {
                if (byAge ? file.LastWriteTimeUtc > cutoff : total <= maxTotalBytes)
                    break;

                try
                {
                    long length = byAge ? 0 : file.Length;
                    if (delete is null)
                        file.Delete();
                    else
                        delete(file.FullName);
                    total -= length;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
        }
        catch (Exception)
        {
            failed++;
        }

        return failed;
    }

    [GeneratedRegex(@"^diagnostic(?:-v2(?:_[0-9]+)?|-[0-9]{8}T[0-9]{9}-[0-9]+-[0-9]+)?\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex LogFileName();
}