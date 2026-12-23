using System;
using System.Collections.Generic;

namespace NurseScheduler.Services.Errors;

/// <summary>오류의 무게. 규칙 위반 경고와 "만들 수 없음" 결과는 프로그램 오류가 아니므로 여기에 담지 않는다. 확인이 필요한 정도는 처음 쓰는 곳이 생길 때 더한다.</summary>
public enum ErrorSeverity
{
    /// <summary>하려던 일을 하지 못했다.</summary>
    Error,
}

/// <summary>
/// 예상한 실패 하나. 서비스는 코드와 값만 정하고, 사용자에게 보이는 문구는 화면 쪽(<c>ViewModels/Errors/</c>)이 만든다.
/// 코드는 한번 정하면 뜻을 바꾸지 않는다. 예상하지 못한 예외는 이 형식으로 바꾸지 않고 그대로 둔다.
/// </summary>
public sealed class AppError
{
    private static readonly IReadOnlyDictionary<string, object> None = new Dictionary<string, object>();

    /// <summary>"기능.이름" 꼴의 고정 문자열.</summary>
    public string Code { get; }

    public ErrorSeverity Severity { get; }

    /// <summary>화면에 보일 값(직원 이름, 날짜, 건수, 경로).</summary>
    public IReadOnlyDictionary<string, object> Screen { get; }

    /// <summary>로그에 남길 값. 직원은 이름 대신 ID만 담고, 파일 경로는 담지 않는다.</summary>
    public IReadOnlyDictionary<string, object> Log { get; }

    /// <summary>원인이 된 예외 원본. 메시지에는 파일 경로처럼 사용자를 알 수 있는 값이 들어갈 수 있으므로, 로그에는 메시지를 빼고 종류와 HResult, 호출 위치만 남긴다.</summary>
    public Exception? Cause { get; }

    /// <summary>값 목록을 만드는 짧은 길. 오류를 만드는 곳에서 쓴다.</summary>
    public static IReadOnlyDictionary<string, object> Values(params (string Key, object Value)[] values)
    {
        var result = new Dictionary<string, object>();
        foreach (var (key, value) in values)
        {
            result[key] = value;
        }

        return result;
    }

    public AppError(
        string code,
        IReadOnlyDictionary<string, object>? screen = null,
        IReadOnlyDictionary<string, object>? log = null,
        Exception? cause = null,
        ErrorSeverity severity = ErrorSeverity.Error)
    {
        Code = code;
        Severity = severity;
        Screen = screen ?? None;
        Log = log ?? None;
        Cause = cause;
    }
}
