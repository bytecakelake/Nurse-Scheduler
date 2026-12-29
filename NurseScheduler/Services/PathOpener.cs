using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace NurseScheduler.Services;

/// <summary>파일이나 폴더를 운영체제의 기본 프로그램으로 연다. 테스트가 바꿔 끼울 수 있게 나눠 둔다.</summary>
public interface IPathOpener
{
    /// <summary>열지 못하면 <see cref="IOException"/>을 던진다. 이유(경로 포함)는 호출하는 쪽이 오류 객체에 담는다.</summary>
    void Open(string path);
}

public sealed class SystemPathOpener : IPathOpener
{
    public void Open(string path)
    {
        try
        {
            var start = new ProcessStartInfo();
            if (OperatingSystem.IsWindows())
            {
                // 셸이 확장자에 연결된 프로그램(또는 탐색기)으로 연다.
                start.FileName = path;
                start.UseShellExecute = true;
            }
            else
            {
                start.FileName = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
                start.ArgumentList.Add(path);
                start.UseShellExecute = false;
            }

            using var process = Process.Start(start);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            throw new IOException("파일이나 폴더를 열지 못했습니다.", e);
        }
    }
}
