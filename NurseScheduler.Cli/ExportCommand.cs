using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;

namespace NurseScheduler.Cli;

/// <summary><c>export</c>: 저장된 한 달 근무표를 엑셀 파일로 내보낸다. 이미 있는 파일은 묻기 전에는 건드리지 않는다.</summary>
internal static class ExportCommand
{
    public static int Run(CliContext c, CliArgs args)
    {
        if (!CliArgs.TryParseMonth(args.Positionals[0], out int year, out int month))
        {
            c.Term.Notice($"연-월을 읽을 수 없습니다: {args.Positionals[0]} (예: 2027-01)");
            return ExitCode.Usage;
        }

        var saved = RosterIo.LoadSaved(c.Db, year, month);
        if (saved.Count == 0)
        {
            return c.Fail(FileErrors.ExportEmpty());
        }

        string path = args.Positionals.Count > 1
            ? args.Positionals[1]
            : Path.Combine(c.WorkingDirectory, $"근무표_{year}-{month:D2}.xlsx");
        var (rows, grid) = RosterIo.Fill(c.Db, year, month, saved);
        var palette = ShiftPalette.FromStored(c.Db.GetShiftColors());
        bool replaceFlag = args.Flags.Contains("--replace");

        var mode = ExportWriteMode.CreateNew;
        if (File.Exists(path))
        {
            if (!ConfirmReplace(c, path, replaceFlag))
            {
                return ExitCode.Declined;
            }

            mode = ExportWriteMode.Replace;
        }

        while (true)
        {
            try
            {
                c.Excel.ExportScheduleToExcel(path, year, month, rows, grid, palette, mode);
                break;
            }
            catch (ExportTargetExistsException)
            {
                // 있는지 보고 쓰는 사이에 파일이 생겼다. 서비스가 쓰지 않았으므로 다시 묻는다.
                if (!ConfirmReplace(c, path, replaceFlag))
                {
                    return ExitCode.Declined;
                }

                mode = ExportWriteMode.Replace;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return c.Fail(FileErrors.ExportWriteFailed(path, e));
            }
        }

        c.Term.Line($"{RosterIo.MonthText(year, month)} 근무표를 파일로 내보냈습니다: {Path.GetFullPath(path)}");
        return ExitCode.Ok;
    }

    private static bool ConfirmReplace(CliContext c, string path, bool replaceFlag)
    {
        if (replaceFlag)
        {
            c.Term.Notice($"--replace: 이미 있는 파일을 덮어씁니다: {path}");
            return true;
        }

        if (!c.Term.IsInteractive)
        {
            c.Term.Notice($"같은 이름의 파일이 이미 있어 쓰지 않았습니다: {path}\n터미널에서 직접 실행해 묻는 말에 답하거나 --replace를 붙이거나 다른 파일 이름을 주세요.");
            return false;
        }

        bool yes = c.Term.Confirm($"{Path.GetFileName(path)} 파일이 이미 있습니다. 덮어쓰면 그 파일의 내용은 사라집니다. ({path}) 덮어쓸까요?");
        if (!yes)
        {
            c.Term.Notice("덮어쓰지 않았습니다.");
        }

        return yes;
    }
}
