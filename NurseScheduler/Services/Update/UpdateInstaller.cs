using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace NurseScheduler.Services.Update;

/// <summary>
/// 내려받은 배포 파일로 앱을 교체하고 다시 실행한다. 실행 중인 파일은 바꿀 수 없으므로
/// 별도 프로세스(설치 프로그램 또는 셸 스크립트)를 띄운 뒤 앱은 바로 종료해야 한다.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>
    /// 교체 프로세스를 시작한다. 성공하면 호출자는 즉시 앱을 종료해야 한다.
    /// </summary>
    /// <exception cref="InvalidOperationException">이 설치 형태에서는 자동 교체를 할 수 없을 때.</exception>
    public static void StartInstall(string packagePath, string rid)
    {
        if (rid.StartsWith("win-", StringComparison.Ordinal))
        {
            // Inno Setup 설치 프로그램이 기존 설치를 같은 AppId로 덮어쓰고, 끝나면 앱을 다시 실행한다
            // (NurseScheduler.iss의 [Run] 항목, WizardSilent 조건).
            Process.Start(new ProcessStartInfo(packagePath,
                "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
            {
                UseShellExecute = true,
            });
            return;
        }

        string scriptPath = Path.Combine(Path.GetDirectoryName(packagePath)!, "apply-update.sh");
        string script;
        if (rid.StartsWith("osx-", StringComparison.Ordinal))
        {
            string bundle = FindAppBundle(AppContext.BaseDirectory)
                ?? throw new InvalidOperationException("앱 번들(.app) 안에서 실행 중이 아니라 자동으로 교체할 수 없습니다.");
            EnsureWritable(Path.GetDirectoryName(bundle)!);
            script = BuildMacScript(Environment.ProcessId, packagePath, bundle);
        }
        else if (rid.StartsWith("linux-", StringComparison.Ordinal))
        {
            string installDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            EnsureWritable(installDir);
            string exe = Environment.ProcessPath ?? Path.Combine(installDir, "NurseScheduler");
            script = BuildLinuxScript(Environment.ProcessId, packagePath, installDir, exe);
        }
        else
        {
            throw new InvalidOperationException($"자동 업데이트를 지원하지 않는 플랫폼입니다({rid}).");
        }

        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
        File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Process.Start(new ProcessStartInfo("/bin/sh", [scriptPath])
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(scriptPath)!,
        });
    }

    internal static string? FindAppBundle(string baseDirectory)
    {
        var dir = new DirectoryInfo(baseDirectory);
        while (dir is not null)
        {
            if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static void EnsureWritable(string directory)
    {
        string probe = Path.Combine(directory, $".update-probe-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException($"설치 폴더에 쓸 수 없어 자동으로 교체할 수 없습니다: {directory}", ex);
        }
    }

    /// <summary>셸 인자로 안전하게 넣기 위해 작은따옴표로 감싼다.</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>
    /// 앱 종료를 기다린 뒤 tar.gz를 풀어 설치 폴더 내용을 바꾸고 다시 실행한다.
    /// 배포 파일은 최상위에 NurseScheduler-&lt;버전&gt;-&lt;rid&gt;/ 폴더 하나를 담는다(installer/package-linux.sh).
    /// 실패하면 백업에서 되돌린다.
    /// 소스 파일이 CRLF로 체크아웃돼도 셸이 읽도록 줄바꿈을 LF로 맞춘다.
    /// </summary>
    internal static string BuildLinuxScript(int pid, string package, string installDir, string exe) => $$"""
        #!/bin/sh
        set -u
        PID={{pid}}
        PKG={{Quote(package)}}
        DEST={{Quote(installDir)}}
        EXE={{Quote(exe)}}
        WORK="$(dirname "$PKG")/extract"
        BACKUP="$DEST.update-backup"
        i=0; while kill -0 "$PID" 2>/dev/null && [ $i -lt 300 ]; do sleep 0.2; i=$((i+1)); done
        rm -rf "$WORK" && mkdir -p "$WORK" && tar -xzf "$PKG" -C "$WORK" || exit 1
        SRC="$(find "$WORK" -mindepth 1 -maxdepth 1 -type d | head -n 1)"
        [ -n "$SRC" ] && [ -f "$SRC/NurseScheduler" ] || exit 1
        rm -rf "$BACKUP" && cp -a "$DEST" "$BACKUP" || exit 1
        if cp -a "$SRC/." "$DEST/"; then
          rm -rf "$BACKUP"
        else
          rm -rf "$DEST" && mv "$BACKUP" "$DEST"
        fi
        rm -rf "$WORK" "$PKG"
        nohup "$EXE" >/dev/null 2>&1 &
        rm -f "$0"
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// 앱 종료를 기다린 뒤 zip(ditto로 만든 .app 번들)을 풀어 기존 번들과 바꾸고 다시 연다.
    /// 실패하면 기존 번들을 되돌린다.
    /// 소스 파일이 CRLF로 체크아웃돼도 셸이 읽도록 줄바꿈을 LF로 맞춘다.
    /// </summary>
    internal static string BuildMacScript(int pid, string package, string bundle) => $$"""
        #!/bin/sh
        set -u
        PID={{pid}}
        PKG={{Quote(package)}}
        APP={{Quote(bundle)}}
        WORK="$(dirname "$PKG")/extract"
        OLD="$APP.update-backup"
        i=0; while kill -0 "$PID" 2>/dev/null && [ $i -lt 300 ]; do sleep 0.2; i=$((i+1)); done
        rm -rf "$WORK" && mkdir -p "$WORK" && /usr/bin/ditto -x -k "$PKG" "$WORK" || exit 1
        NEW="$(find "$WORK" -mindepth 1 -maxdepth 1 -name '*.app' -type d | head -n 1)"
        [ -n "$NEW" ] || exit 1
        rm -rf "$OLD" && mv "$APP" "$OLD" || exit 1
        if mv "$NEW" "$APP"; then
          rm -rf "$OLD"
        else
          mv "$OLD" "$APP"
        fi
        rm -rf "$WORK" "$PKG"
        /usr/bin/open "$APP"
        rm -f "$0"
        """.ReplaceLineEndings("\n");
}
