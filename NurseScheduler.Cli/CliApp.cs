using NurseScheduler.Services;

namespace NurseScheduler.Cli;

/// <summary>명령을 골라 실행하고 종료 코드를 돌려준다. 예상하지 못한 예외는 삼키지 않는다(진단 로그에 남기고 다시 던진다).</summary>
internal static class CliApp
{
    public static int Run(IReadOnlyList<string> args, Terminal term, Func<CliContext> openContext)
    {
        var parsed = CliArgs.Parse(args);
        if (parsed.Error is not null)
        {
            term.Notice(parsed.Error);
            term.Notice("사용법은 `nurse-scheduler help`로 볼 수 있습니다.");
            return ExitCode.Usage;
        }

        switch (parsed.Command)
        {
            case "help":
                CliHelp.Show(term, parsed.Positionals.FirstOrDefault());
                return ExitCode.Ok;
            case "version":
                term.Line($"nurse-scheduler {AppVersion.Current}");
                return ExitCode.Ok;
        }

        CliContext context;
        try
        {
            context = openContext();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SQLite.Framework.Exceptions.SQLiteException)
        {
            term.Notice($"데이터베이스를 열지 못했습니다. 앱이 같은 폴더를 쓰고 있는지, 폴더 권한이 있는지 확인해 주세요: {AppFolders.Data}");
            return ExitCode.Failed;
        }

        using (context.Db)
        {
            return parsed.Command switch
            {
                "generate" => GenerateCommand.Run(context, parsed),
                "check" => CheckCommand.Run(context, parsed),
                "export" => ExportCommand.Run(context, parsed),
                "import" => ImportCommand.Run(context, parsed),
                "staff" => StaffCommand.Run(context, parsed),
                _ => ExitCode.Usage,
            };
        }
    }
}
