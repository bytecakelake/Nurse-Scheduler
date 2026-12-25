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
    public static string Data => Path.Combine(
        Environment.GetFolderPath(OperatingSystem.IsWindows()
            ? Environment.SpecialFolder.ApplicationData
            : Environment.SpecialFolder.LocalApplicationData),
        "NurseScheduler");
}
