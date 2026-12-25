using System;
using System.ComponentModel;
using System.Diagnostics;

namespace NurseScheduler.Services;

/// <summary>폴더를 운영체제의 파일 관리 프로그램으로 연다. 화면 로직이 운영체제에 묶이지 않고, 테스트에서 가짜로 바꿀 수 있게 나눈다.</summary>
public interface IFolderOpener
{
    /// <summary>폴더를 연다. 열지 못하면 예외를 던진다.</summary>
    void Open(string folder);
}

/// <summary>Windows는 탐색기, macOS는 <c>open</c>, 그 밖의 운영체제는 <c>xdg-open</c>으로 연다.</summary>
public sealed class SystemFolderOpener : IFolderOpener
{
    public void Open(string folder)
    {
        string program = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        info.ArgumentList.Add(folder);

        // 열린 창은 기다리지 않는다. 프로그램을 시작하지 못하면 예외가 나고, 시작하면 그 뒤는 파일 관리 프로그램의 몫이다.
        using var process = Process.Start(info) ?? throw new Win32Exception($"{program}을(를) 시작하지 못했습니다.");
    }
}
