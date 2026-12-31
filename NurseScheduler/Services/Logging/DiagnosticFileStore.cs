using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    string folder, int maxFileBytes, int maxTotalBytes, Func<int>? retryDelay, Action<string>? delete,
    Action<string>? beforeFileOpen = null)
{
    internal const string ActiveName = "diagnostic-v2.log";
    private const int RetentionDays = 365;
    private readonly string _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    private HashSet<string> _reportedPruneFailures = new(StringComparer.Ordinal);

    public void Write(
        List<string> lines,
        Action saved,
        Func<LogLevel, string, IEnumerable<(string Key, object? Value)>, string> format,
        long queueDropped,
        long writeDropped,
        Action reportedDrops,
        DateTimeOffset now)
    {
        if (lines.Count == 0 && !Directory.Exists(_folder) && queueDropped == 0 && writeDropped == 0 && _reportedPruneFailures.Count == 0)
            return;

        // Unix NativeAOT의 이름 있는 Mutex는 프로세스 안에서만 동작합니다. 폴더 안 고정 파일의 OS 잠금을 씁니다.
        // 한 묶음의 쓰기, 롤링, 정리에 다른 실행이 끼어들지 않도록 함께 잠급니다.
        Directory.CreateDirectory(_folder);
        using var folderLock = LockFolder();
        var failures = new HashSet<string>(StringComparer.Ordinal);
        Prune(now, byAge: true, failures);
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
            Prune(now, byAge: false, failures);
        }

        if (failures.Count > 0 && !_reportedPruneFailures.SetEquals(failures))
        {
            using (var factory = Open(out var sink))
                WriteLine(sink, format(LogLevel.Warn, "log.prune-failed", [("count", failures.Count)]));
            Prune(now, byAge: false, failures);
        }
        _reportedPruneFailures = failures;
    }

    private FileStream LockFolder()
    {
        string path = Path.Combine(_folder, "diagnostic.lock");
        long deadline = Environment.TickCount64 + 1000;
        while (true)
        {
            try
            {
                // 다른 프로세스가 같은 파일을 열어 기다릴 수 있으므로 잠금 파일 자체는 지우지 않습니다.
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }

    private LogFactory Open(out RetryingTargetWrapper sink)
    {
        string file = Path.Combine(_folder, ActiveName);
        var target = new CappedFileTarget(maxFileBytes, beforeFileOpen)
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
    private sealed class CappedFileTarget(long limit, Action<string>? beforeFileOpen) : FileTarget
    {
        protected override Stream CreateFileStream(string filePath, int bufferSize)
        {
            beforeFileOpen?.Invoke(filePath);
            return new CappedStream(base.CreateFileStream(filePath, bufferSize), limit);
        }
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

    private void Prune(DateTimeOffset now, bool byAge, HashSet<string> failures)
    {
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
            // NLog는 가장 큰 번호의 파일에 이어 씁니다. 전체 용량을 맞추려고 이 파일을 지우지 않습니다.
            var active = byAge ? null : files.MaxBy(file => SequenceNumber(file.Name));
            if (active is not null && SequenceNumber(active.Name) < 0)
                active = null;
            long nonRemovableBytes = active?.Length ?? 0;
            var cutoff = now.UtcDateTime.AddDays(-RetentionDays);
            foreach (var file in files)
            {
                if (byAge ? file.LastWriteTimeUtc > cutoff : total <= maxTotalBytes || nonRemovableBytes >= maxTotalBytes)
                    break;
                if (ReferenceEquals(file, active))
                    continue;

                long length = byAge ? 0 : file.Length;
                try
                {
                    if (delete is null)
                        file.Delete();
                    else
                        delete(file.FullName);
                    total -= length;
                    failures.Remove(file.Name);
                }
                catch (Exception)
                {
                    failures.Add(file.Name);
                    nonRemovableBytes += length;
                }
            }
        }
        catch (Exception)
        {
            failures.Add(string.Empty); // 파일 하나가 아니라 폴더를 읽지 못한 경우입니다.
        }
    }

    private static int SequenceNumber(string name) =>
        name == ActiveName ? 0 : name.StartsWith("diagnostic-v2_", StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan("diagnostic-v2_".Length, name.Length - "diagnostic-v2_.log".Length), out int sequence)
            ? sequence : -1;

    [GeneratedRegex(@"^diagnostic(?:-v2(?:_[0-9]+)?|-[0-9]{8}T[0-9]{9}-[0-9]+-[0-9]+)?\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex LogFileName();
}
