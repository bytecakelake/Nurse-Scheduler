using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.Cli;

/// <summary><c>check</c>: 저장된 한 달 근무표를 하드 규칙과 확인할 내용으로 검사한다. 아무것도 바꾸지 않는다.</summary>
internal static class CheckCommand
{
    public static int Run(CliContext c, CliArgs args)
    {
        if (!CliArgs.TryParseMonth(args.Positionals[0], out int year, out int month))
        {
            c.Term.Notice(CliArgs.MonthError(args.Positionals[0]));
            return ExitCode.Usage;
        }

        string text = RosterIo.MonthText(year, month);
        var saved = RosterIo.LoadSaved(c.Db, year, month);
        if (saved.Count == 0)
        {
            c.Term.Notice($"{text} 근무표가 저장되어 있지 않습니다.");
            return ExitCode.Failed;
        }

        var (rows, grid) = RosterIo.Fill(c.Db, year, month, saved);
        var warnings = RosterIo.Validate(c.Db, year, month, rows, grid);
        var hard = warnings.Where(w => w.IsHardViolation).ToList();
        var soft = warnings.Where(w => !w.IsHardViolation).ToList();

        var info = c.Db.GetSavedRosterInfo(year, month);
        string origin = info is null ? "" : $", {info.MadeOn}에 {(info.Origin == RosterOrigin.Imported ? "불러옴" : "만듦")}";
        var teams = TeamRoster.ResolveSaved(c.Db.GetTeams(), c.Db.GetAllStaff(), year, month, saved.Keys);
        c.Term.Line($"{text} 근무표 (직원 {rows.Count}명{origin})");
        c.Term.Line($"근무 횟수 차이 최대 {RosterIssueFinder.MaxSpread(year, month, rows, teams, grid)}회");
        if (info is { Relaxation.IsNone: false })
        {
            // 완화한 근무표는 무엇을 완화했는지 알린다(앱의 옆 창 '이 달의 상태'와 같은 내용).
            var staffNames = c.Db.GetAllStaff().ToDictionary(s => s.Id, s => s.Name);
            string NameOf(uint id) => staffNames.GetValueOrDefault(id, $"직원 {id}");
            if (info.Relaxation.HasOffDayRelaxation)
            {
                c.Term.Line($"휴무 기준 완화: {RelaxationTexts.OffDaySummary(month, info.Relaxation, NameOf)}");
            }

            if (info.Relaxation.RunLengths.Count > 0)
            {
                c.Term.Line($"연속 근무 한도 완화: {RelaxationTexts.RunSummary(info.Relaxation, NameOf)}");
            }
        }

        Print(c, "규칙 위반", hard);
        Print(c, "확인할 내용", soft);

        if (hard.Count == 0)
        {
            c.Term.Line(soft.Count == 0 ? "모든 규칙을 지킵니다." : $"규칙 위반은 없습니다. 확인할 내용 {soft.Count}건이 있습니다.");
            return ExitCode.Ok;
        }

        c.Term.Line($"규칙 위반 {hard.Count}건이 있습니다.");
        return ExitCode.Failed;
    }

    private static void Print(CliContext c, string title, List<ValidationWarning> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        c.Term.Line();
        c.Term.Line($"[{title} {items.Count}건]");
        foreach (var w in items)
        {
            string who = w.StaffName is null ? "" : $"{w.StaffName} ";
            string day = w.Day is { } d ? $"{d}일 " : "";
            c.Term.Line($"  - {who}{day}[{w.RuleName}] {w.Message}");
        }
    }
}
