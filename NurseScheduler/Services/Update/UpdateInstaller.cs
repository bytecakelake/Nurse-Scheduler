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
    /// <summary>앱 데이터 폴더(%LOCALAPPDATA%/NurseScheduler 등). 데이터베이스와 같은 곳이다.</summary>
    private static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NurseScheduler");

    /// <summary>교체 스크립트가 진행 기록을 남기는 파일.</summary>
    public static string LogPath => Path.Combine(AppDataDirectory, "update.log");

    /// <summary>교체에 실패하면 스크립트가 이유를 적는 파일. 다음 실행 때 앱이 읽어 알려 준다.</summary>
    public static string FailurePath => Path.Combine(AppDataDirectory, "update-failed.txt");

    /// <summary>
    /// 지난 업데이트가 실패해 남긴 이유를 읽고 지운다. 없으면 null.
    /// </summary>
    public static string? TakeFailureMessage(string? path = null)
    {
        path ??= FailurePath;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string message = File.ReadAllText(path).Trim();
            File.Delete(path);
            return message.Length > 0 ? message : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 교체 프로세스를 시작한다. 성공하면 호출자는 즉시 앱을 종료해야 한다.
    /// <paramref name="packagePath"/>는 이 사용자만 쓸 수 있는 전용 임시 폴더 안에 있어야 한다
    /// (<see cref="Directory.CreateTempSubdirectory(string?)"/>). 스크립트도 그 폴더에 만들고, 끝나면 폴더째 지운다.
    /// </summary>
    /// <exception cref="InvalidOperationException">이 설치 형태에서는 자동 교체를 할 수 없을 때.</exception>
    public static void StartInstall(string packagePath, string rid)
    {
        if (rid.StartsWith("win-", StringComparison.Ordinal))
        {
            // Inno Setup 설치 프로그램이 기존 설치를 같은 AppId로 덮어쓰고, /RELAUNCH=1이면 끝난 뒤 앱을 다시 실행한다
            // (NurseScheduler.iss의 [Run] 항목).
            Process.Start(new ProcessStartInfo(packagePath,
                "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1")
            {
                UseShellExecute = true,
            });
            return;
        }

        Directory.CreateDirectory(AppDataDirectory);
        string scriptPath = Path.Combine(Path.GetDirectoryName(packagePath)!, "apply-update.sh");
        string script;
        if (rid.StartsWith("osx-", StringComparison.Ordinal))
        {
            string bundle = FindAppBundle(AppContext.BaseDirectory)
                ?? throw new InvalidOperationException("앱 번들(.app) 안에서 실행 중이 아니라 자동으로 교체할 수 없습니다.");
            // 번들을 통째로 바꾸므로 번들이 있는 폴더(예: /Applications)에 쓸 수 있어야 한다.
            EnsureWritable(Path.GetDirectoryName(bundle)!);
            script = BuildMacScript(Environment.ProcessId, packagePath, bundle, LogPath, FailurePath);
        }
        else if (rid.StartsWith("linux-", StringComparison.Ordinal))
        {
            // 설치 폴더 안의 파일만 바꾸고 백업은 전용 임시 폴더에 두므로, 설치 폴더에만 쓸 수 있으면 된다.
            string installDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            EnsureWritable(installDir);
            string exe = Environment.ProcessPath ?? Path.Combine(installDir, "NurseScheduler");
            script = BuildLinuxScript(Environment.ProcessId, packagePath, installDir, exe, LogPath, FailurePath);
        }
        else
        {
            throw new InvalidOperationException($"자동 업데이트를 지원하지 않는 플랫폼입니다({rid}).");
        }

        // /bin/sh로 실행하므로 스크립트에 실행 권한은 필요 없다.
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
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
    /// 두 스크립트가 함께 쓰는 앞부분: 기록 함수와 앱 종료 대기.
    /// 앱이 60초 안에 끝나지 않으면 아무것도 바꾸지 않고 멈춘다(앱은 아직 실행 중이므로 다시 열지 않는다).
    /// </summary>
    private static string CommonHeader(int pid, string package, string log, string failed) => $$"""
        #!/bin/sh
        set -u
        PID={{pid}}
        PKG={{Quote(package)}}
        LOG={{Quote(log)}}
        FAILED={{Quote(failed)}}
        DIR="$(dirname "$PKG")"
        WORK="$DIR/extract"
        # 끝나면 DIR을 지우므로, 다시 실행하는 앱이 지워진 폴더를 현재 폴더로 물려받지 않게 한다.
        cd /
        log() { printf '%s %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$1" >> "$LOG" 2>/dev/null; }
        record() { log "업데이트 실패: $1"; printf '%s\n' "$1" > "$FAILED" 2>/dev/null; }
        i=0
        while kill -0 "$PID" 2>/dev/null; do
          if [ $i -ge 300 ]; then record "앱이 종료되지 않아 업데이트를 중단했습니다."; rm -rf "$DIR"; exit 1; fi
          sleep 0.2; i=$((i+1))
        done
        """;

    /// <summary>
    /// 앱 종료를 기다린 뒤 tar.gz를 풀어 설치 폴더 내용을 바꾸고 다시 실행한다.
    /// 배포 파일은 최상위에 NurseScheduler-&lt;버전&gt;-&lt;rid&gt;/ 폴더 하나를 담는다(installer/package-linux.sh).
    /// 백업은 전용 임시 폴더에 두고, 실패하면 백업으로 되돌린 뒤 이전 버전을 다시 실행하고 이유를 남긴다.
    /// 소스 파일이 CRLF로 체크아웃돼도 셸이 읽도록 줄바꿈을 LF로 맞춘다.
    /// </summary>
    internal static string BuildLinuxScript(int pid, string package, string installDir, string exe, string log, string failed) =>
        (CommonHeader(pid, package, log, failed) + "\n" + $$"""
        DEST={{Quote(installDir)}}
        EXE={{Quote(exe)}}
        BACKUP="$DIR/backup"
        finish() { rm -rf "$DIR"; nohup "$EXE" >/dev/null 2>&1 & exit "$1"; }
        fail() { record "$1"; finish 1; }
        mkdir "$WORK" && tar -xzf "$PKG" -C "$WORK" || fail "배포 파일의 압축을 풀지 못했습니다."
        SRC="$(find "$WORK" -mindepth 1 -maxdepth 1 -type d | head -n 1)"
        [ -n "$SRC" ] && [ -f "$SRC/NurseScheduler" ] || fail "배포 파일의 구성이 예상과 다릅니다."
        mkdir "$BACKUP" && cp -a "$DEST/." "$BACKUP/" || fail "기존 파일을 백업하지 못했습니다."
        if ! cp -a "$SRC/." "$DEST/"; then
          find "$DEST" -mindepth 1 -maxdepth 1 -exec rm -rf {} +
          if ! cp -a "$BACKUP/." "$DEST/"; then
            # 되돌리기도 실패하면 백업을 지우지 않고 위치를 남긴다.
            record "새 파일로 바꾸지 못했고 이전 버전으로도 되돌리지 못했습니다. 백업: $BACKUP"
            exit 1
          fi
          fail "새 파일로 바꾸지 못해 이전 버전으로 되돌렸습니다."
        fi
        log "업데이트 완료"
        finish 0
        """).ReplaceLineEndings("\n");

    /// <summary>
    /// 앱 종료를 기다린 뒤 zip(ditto로 만든 .app 번들)을 풀어 기존 번들과 바꾸고 다시 연다.
    /// 실패하면 기존 번들을 되돌린 뒤 다시 열고 이유를 남긴다.
    /// 소스 파일이 CRLF로 체크아웃돼도 셸이 읽도록 줄바꿈을 LF로 맞춘다.
    /// </summary>
    internal static string BuildMacScript(int pid, string package, string bundle, string log, string failed) =>
        (CommonHeader(pid, package, log, failed) + "\n" + $$"""
        APP={{Quote(bundle)}}
        OLD="$APP.update-backup"
        finish() { rm -rf "$DIR"; /usr/bin/open "$APP"; exit "$1"; }
        fail() { record "$1"; finish 1; }
        mkdir "$WORK" && /usr/bin/ditto -x -k "$PKG" "$WORK" || fail "배포 파일의 압축을 풀지 못했습니다."
        NEW="$(find "$WORK" -mindepth 1 -maxdepth 1 -name '*.app' -type d | head -n 1)"
        [ -n "$NEW" ] || fail "배포 파일의 구성이 예상과 다릅니다."
        rm -rf "$OLD" && mv "$APP" "$OLD" || fail "기존 앱을 옮기지 못했습니다."
        if mv "$NEW" "$APP"; then
          rm -rf "$OLD"
        else
          if ! mv "$OLD" "$APP"; then
            record "새 앱으로 바꾸지 못했고 이전 앱으로도 되돌리지 못했습니다. 백업: $OLD"
            rm -rf "$DIR"
            exit 1
          fi
          fail "새 앱으로 바꾸지 못해 이전 버전으로 되돌렸습니다."
        fi
        log "업데이트 완료"
        finish 0
        """).ReplaceLineEndings("\n");
}
