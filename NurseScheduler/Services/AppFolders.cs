using System;
using System.IO;

namespace NurseScheduler.Services;

/// <summary>앱이 파일을 두는 폴더.</summary>
public static class AppFolders
{
    /// <summary>
    /// 데이터베이스와 로그를 두는 폴더. Windows에서는 Velopack이 <c>%LOCALAPPDATA%\NurseScheduler</c>에 앱을 설치하고
    /// 제거하거나 덮어쓸 때 그 폴더를 통째로 지우므로, 데이터는 반드시 다른 곳(<c>%APPDATA%</c>)에 둔다.
    /// </summary>
    public static string Data { get; } = Resolve(OperatingSystem.IsWindows()
        ? Environment.SpecialFolder.ApplicationData
        : Environment.SpecialFolder.LocalApplicationData);

    // 상위 폴더가 아직 없으면 만든다. 기본 동작은 빈 문자열을 돌려줘서, 앱을 실행한 폴더에 데이터가 생길 수 있다.
    private static string Resolve(Environment.SpecialFolder folder)
    {
        string root = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.Create);
        return Path.IsPathRooted(root)
            ? Path.Combine(root, "NurseScheduler")
            : throw new InvalidOperationException($"사용자 데이터 폴더를 찾지 못했습니다({folder}).");
    }
}
