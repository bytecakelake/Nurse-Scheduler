using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SQLite.Framework.Exceptions;

namespace NurseScheduler.Services.Logging;

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Fatal,
}

/// <summary>
/// 로그 한 줄을 만든다. 한 사건은 한 줄이고, 값이 무엇이든 줄 구조를 깰 수 없다.
/// 형식: <c>시각(오프셋 포함) 수준 사건이름 키=값 키=값 ...</c>
/// </summary>
internal static class LogLine
{
    /// <summary>값 하나의 최대 글자 수. 넘으면 잘라 <c>...</c>을 붙인다. 호출 위치 목록이 가장 길다.</summary>
    internal const int MaxValueLength = 1200;

    /// <summary>예외 하나에서 남기는 호출 위치 수.</summary>
    internal const int MaxFrames = 12;

    /// <summary>원인 예외 사슬에서 남기는 예외 수.</summary>
    internal const int MaxExceptions = 6;

    public static string Format(DateTimeOffset time, LogLevel level, string name, IEnumerable<(string Key, object? Value)> values)
    {
        var line = new StringBuilder(160);
        line.Append(time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        line.Append(' ').Append(level.ToString().ToUpperInvariant());
        line.Append(' ').Append(Token(name));
        foreach (var (key, value) in values)
        {
            line.Append(' ').Append(Token(key)).Append('=').Append(Value(value));
        }

        return line.Append('\n').ToString();
    }

    /// <summary>사건 이름과 키. 영문, 숫자, 점, 줄표, 밑줄만 남기고 나머지는 밑줄로 바꾼다.</summary>
    internal static string Token(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "_";
        }

        var result = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            result.Append(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-' or '_' ? c : '_');
        }

        return result.ToString();
    }

    /// <summary>
    /// 값을 한 덩어리로 쓴다. 영문, 숫자와 몇 가지 기호만 있으면 그대로, 아니면 따옴표로 묶고 따옴표, 역슬래시, 제어 문자,
    /// 유니코드 줄 구분 문자를 이스케이프한다.
    /// </summary>
    internal static string Value(object? value)
    {
        string text = value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "null",
        };

        if (text.Length > MaxValueLength)
        {
            text = string.Concat(text.AsSpan(0, MaxValueLength), "...");
        }

        if (text.Length > 0 && IsPlain(text))
        {
            return text;
        }

        var quoted = new StringBuilder(text.Length + 2).Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"': quoted.Append("\\\""); break;
                case '\\': quoted.Append("\\\\"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                default:
                    if (char.IsControl(c) || c is '\u2028' or '\u2029')
                    {
                        quoted.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        quoted.Append(c);
                    }

                    break;
            }
        }

        return quoted.Append('"').ToString();
    }

    private static bool IsPlain(string text)
    {
        foreach (char c in text)
        {
            if (!(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-' or '_' or ',' or ':' or '+' or '/'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 예외 사슬을 <c>ex0.type</c>, <c>ex0.hresult</c>, <c>ex0.stack</c>, <c>ex1.type</c>... 값으로 풀어 쓴다.
    /// 메시지는 경로나 이름을 담을 수 있으므로 절대 남기지 않는다.
    /// </summary>
    public static IEnumerable<(string Key, object? Value)> ExceptionValues(Exception exception)
    {
        int index = 0;
        var queue = new Queue<Exception>();
        queue.Enqueue(exception);
        while (queue.Count > 0 && index < MaxExceptions)
        {
            var current = queue.Dequeue();
            yield return ($"ex{index}.type", current.GetType().FullName ?? current.GetType().Name);
            yield return ($"ex{index}.hresult", $"0x{current.HResult:X8}");
            if (current is SQLiteException sqlite)
            {
                // 모든 SQLiteException의 HResult가 같으므로 원인(잠김, 가득 참, 손상, 읽기 전용...)은 결과 코드 이름으로만 가른다. 메시지와 SQL은 남기지 않는다.
                yield return ($"ex{index}.sqlite", sqlite.Result);
            }

            yield return ($"ex{index}.stack", Stack(current));
            index++;

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    queue.Enqueue(inner);
                }
            }
            else if (current.InnerException is { } single)
            {
                queue.Enqueue(single);
            }
        }

        if (queue.Count > 0)
        {
            yield return ("ex.more", queue.Count);
        }
    }

    /// <summary>
    /// 호출 위치를 <c> | </c>로 이어 쓴다. 빌드한 곳의 소스 경로(<c>in 경로:line N</c>)는 파일 이름과 줄 번호만 남기고 경로를 뺀다.
    /// </summary>
    internal static string Stack(Exception exception)
    {
        string? trace = exception.StackTrace;
        if (string.IsNullOrWhiteSpace(trace))
        {
            return "-";
        }

        var frames = new List<string>();
        foreach (string raw in trace.Split('\n'))
        {
            string frame = StripPath(raw.Trim());
            if (frame.Length == 0)
            {
                continue;
            }

            if (frames.Count == MaxFrames)
            {
                frames.Add("...");
                break;
            }

            frames.Add(frame);
        }

        return string.Join(" | ", frames);
    }

    internal static string StripPath(string frame)
    {
        if (frame.StartsWith("at ", StringComparison.Ordinal))
        {
            frame = frame[3..];
        }

        // 메서드 쪽에는 " in "이 올 수 없다(in은 C# 예약어). 처음 나오는 것이 경로의 시작이다.
        int at = frame.IndexOf(" in ", StringComparison.Ordinal);
        if (at < 0)
        {
            return frame;
        }

        string method = frame[..at];
        string location = frame[(at + 4)..];
        int lineMark = location.LastIndexOf(":line ", StringComparison.Ordinal);
        string path = lineMark < 0 ? location : location[..lineMark];
        string line = lineMark < 0 ? string.Empty : location[(lineMark + 6)..].Trim();
        int separator = path.LastIndexOfAny(['/', '\\']);
        string file = separator < 0 ? path : path[(separator + 1)..];
        return line.Length == 0 ? $"{method} in {file}" : $"{method} in {file}:{line}";
    }
}
