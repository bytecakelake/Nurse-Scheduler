using NurseScheduler.Models;

namespace NurseScheduler.Cli;

/// <summary><c>staff</c>: 직원 목록. 연-월을 주면 그 달에 일하는 직원만 보인다. 직원 등록과 고치기는 앱에서 한다.</summary>
internal static class StaffCommand
{
    public static int Run(CliContext c, CliArgs args)
    {
        (int Year, int Month)? when = null;
        if (args.Positionals.Count == 1)
        {
            if (!CliArgs.TryParseMonth(args.Positionals[0], out int y, out int m))
            {
                c.Term.Notice(CliArgs.MonthError(args.Positionals[0]));
                return ExitCode.Usage;
            }

            when = (y, m);
        }

        var all = c.Db.GetAllStaff();
        var shown = when is { } w ? StaffRoster.WorkingIn(all, w.Year, w.Month) : all;
        if (shown.Count == 0)
        {
            c.Term.Line(when is { } none ? $"{RosterIo.MonthText(none.Year, none.Month)}에 일하는 직원이 없습니다." : "등록된 직원이 없습니다. 앱의 직원 화면에서 등록해 주세요.");
            return ExitCode.Ok;
        }

        c.Term.Line(when is { } t ? $"{RosterIo.MonthText(t.Year, t.Month)} 직원 {shown.Count}명" : $"직원 {shown.Count}명");
        c.Term.Line("번호\t이름\t팀\t역할\t근속 월수\t상태");
        foreach (var s in shown)
        {
            string status = s.LastWorkMonth is { } last ? $"퇴사({last / 100}-{last % 100:D2}까지 근무)" : "재직";
            c.Term.Line($"{s.Id}\t{s.Name}\t{s.TeamLabel}\t{s.RoleDisplayName}\t{(s.TenureMonths is { } tenure ? tenure.ToString() : "-")}\t{status}");
        }

        return ExitCode.Ok;
    }
}
