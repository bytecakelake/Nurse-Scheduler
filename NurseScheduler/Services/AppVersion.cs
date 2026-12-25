using System.Reflection;

namespace NurseScheduler.Services;

/// <summary>실행 중인 프로그램의 버전.</summary>
public static class AppVersion
{
    public const string Unknown = "unknown";

    /// <summary>어셈블리의 버전. 뒤의 빌드 정보(+커밋)는 뺀다. 읽지 못하면 <see cref="Unknown"/>이다.</summary>
    public static string Current { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? Unknown;
}
