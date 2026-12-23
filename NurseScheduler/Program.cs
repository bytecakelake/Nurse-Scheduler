using System;
using System.Threading.Tasks;
using Avalonia;
using NurseScheduler.Services.Logging;
using Velopack;

namespace NurseScheduler;

sealed class Program
{
    /// <summary>진단 로그. <see cref="Main"/>이 연다. 화면 미리 보기처럼 <see cref="Main"/>을 거치지 않은 실행에서는 아무것도 남기지 않는다.</summary>
    internal static DiagnosticLog Log { get; private set; } = DiagnosticLog.Off;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack이 설치·업데이트·제거 중에 앱을 특수 인자로 실행하면 여기서 처리하고 바로 종료한다.
        // 화면을 만들기 전에 불러야 한다.
        VelopackApp.Build().Run();

        // 설치·업데이트 중 특수 인자로 실행된 경우에는 위에서 이미 끝났으므로 로그를 남기지 않는다.
        var log = Log = DiagnosticLog.OpenDefault();
        log.LogStart();

        // 예외는 기록만 하고 지금까지의 동작(앱 종료, 무시)을 바꾸지 않는다.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
            {
                log.Fatal("app.crash", exception);
            }
            else
            {
                log.Error("app.crash", ("type", e.ExceptionObject?.GetType().FullName));
                log.Flush();
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) => log.Error("app.unobserved-task", e.Exception);

        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        log.LogExit(exitCode);
        log.Dispose();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
