using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace NurseScheduler.Services.Logging;

/// <summary>앱 시작과 종료 사건.</summary>
public static class AppLog
{
    /// <summary>버전, 운영체제, 아키텍처, 프로세서 수를 남긴다. 컴퓨터 이름과 사용자 이름은 남기지 않는다.</summary>
    public static void LogStart(this DiagnosticLog log)
    {
        try
        {
            log.Info(
                "app.start",
                ("version", Version()),
                ("os", RuntimeInformation.OSDescription),
                ("arch", RuntimeInformation.ProcessArchitecture),
                ("cpus", Environment.ProcessorCount));
        }
        catch (Exception)
        {
            // 로그 때문에 앱이 멈추면 안 된다.
        }
    }

    public static void LogExit(this DiagnosticLog log, int exitCode) => log.Info("app.exit", ("code", exitCode));

    // 버전 뒤의 빌드 정보(+커밋)는 뺀다.
    private static string Version()
    {
        string? version = typeof(AppLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version?.Split('+')[0] ?? "unknown";
    }
}
