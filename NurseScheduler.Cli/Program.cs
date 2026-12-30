using NurseScheduler.Cli;
using NurseScheduler.Services;
using NurseScheduler.Services.Logging;

// 앱(NurseScheduler.exe)은 콘솔에 쓸 수 없는 WinExe라 명령줄은 이 실행 파일이 맡는다.
// 같은 데이터 폴더(AppFolders.Data)와 같은 데이터베이스를 쓰며, 앱이 열려 있어도 함께 쓸 수 있다.
var term = Terminal.ForConsole();
var log = DiagnosticLog.OpenDefault();
try
{
    return CliApp.Run(args, term, () => new CliContext(new DatabaseService(), term) { Log = log });
}
catch (Exception e)
{
    // 예상하지 못한 예외는 앱과 같이 진단 로그에 종류와 위치만 남기고(메시지·경로 제외) 알린다.
    log.Fatal("cli.crash", e);
    term.Notice($"예상하지 못한 오류로 멈췄습니다: {e.GetType().Name}. 진단 로그(데이터 폴더의 logs)를 개발자에게 보내 주세요.");
    return ExitCode.Failed;
}
finally
{
    log.Dispose();
}
