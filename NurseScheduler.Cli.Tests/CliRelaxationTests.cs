using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>
/// 명령줄의 휴무 기준 완화: <c>generate --relax</c>와 설정, 쓴 완화를 알리는 말, 저장된 완화 기록을 읽는 <c>check</c>.
/// 한 팀 5명의 2026년 5월은 휴무 합계가 기준에 2일 모자란다.
/// </summary>
public class CliRelaxationTests
{
    private const string Month = "2026-05";

    // 한 팀 5명(2팀은 지운다).
    private static CliHarness ShortMonthHarness()
    {
        var cli = new CliHarness(withStaff: false);
        using var db = cli.Open();
        (string Name, NurseRole Role)[] people =
        [
            ("김수간", NurseRole.Leader), ("정신규", NurseRole.Newbie), ("이간호", NurseRole.General), ("박간호", NurseRole.General), ("최간호", NurseRole.General),
        ];
        foreach (var (name, role) in people)
        {
            Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = name, Role = role, TeamId = 1, MaxConsecutiveDays = 4 }));
        }

        Assert.Null(db.DeleteTeam(2));
        return cli;
    }

    private static string Relaxations(CliHarness cli)
    {
        using var db = cli.Open();
        return db.GetSavedRosterInfo(2026, 5)!.Relaxations;
    }

    [Fact]
    public void Generate_ShortMonthWithoutPermission_FailsBeforeSolving_AndPointsToTheFlag()
    {
        using var cli = ShortMonthHarness();

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Equal(0, cli.EngineCalls);
        Assert.Contains("[휴무 기준 미달]", term.Errors);
        Assert.Contains("--relax", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_RelaxFlag_SavesTheRelaxedRoster_TellsWhatWasRelaxed_AndCheckAcceptsIt()
    {
        using var cli = ShortMonthHarness();
        ScheduleRequest? seen = null;
        cli.Engine = (request, progress, token) =>
        {
            seen = request;
            return CliTestRosters.Generate(request, progress, token);
        };

        var (code, term) = cli.Run("generate", Month, "--relax");

        Assert.Equal(ExitCode.Ok, code);
        Assert.True(seen!.Options.Relaxation.Allowed);
        Assert.Contains("2026-05 근무표를 만들어 저장했습니다", term.Output);
        Assert.Contains("휴무 기준(토·일 10일 + 1일 = 11일)을 완화했습니다", term.Output);
        Assert.Contains("휴무 1일 줄임", term.Output);
        Assert.StartsWith("off=", Relaxations(cli));

        var (checkCode, check) = cli.Run("check", Month);
        Assert.Equal(ExitCode.Ok, checkCode);
        Assert.DoesNotContain("규칙 위반", check.Output + check.Errors);
        Assert.Contains("휴무 기준 완화: ", check.Output);
    }

    [Fact]
    public void Generate_AutomaticSetting_RelaxesWithoutTheFlag_AndMidRemovalFirstSavesTheMark()
    {
        using var cli = ShortMonthHarness();
        using (var db = cli.Open())
        {
            Assert.Null(db.SetSetting(AppSettings.RelaxationModeName, "auto"));
            Assert.Null(db.SetSetting(AppSettings.RelaxFirstName, "mid"));
        }

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Ok, code);
        Assert.Equal("m", Relaxations(cli));
        Assert.Contains("5월 M 근무 없앰", term.Output);
        Assert.DoesNotContain(cli.Saved(2026, 5).Values.SelectMany(days => days.Values), shift => shift == ShiftCodes.Mid);
        Assert.Equal(ExitCode.Ok, cli.Run("check", Month).Code);
    }

    [Fact]
    public void Check_ReadsTheStoredRecord_SoARosterWithoutItIsHeldToTheBasis()
    {
        using var cli = ShortMonthHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--relax").Code);

        // 완화 기록을 지우면(기록 없는 2.1.0 이후 근무표) 기준에 못 미치는 사람이 위반으로 나온다.
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(cli.DbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("UPDATE SavedRosterInfoEntity SET Relaxations = ''");
        }

        var (code, check) = cli.Run("check", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("휴무 기준 11일", check.Output + check.Errors);
    }

    [Fact]
    public void RelaxFlag_BelongsToGenerateOnly()
    {
        using var cli = ShortMonthHarness();

        Assert.Equal(ExitCode.Usage, cli.Run("check", Month, "--relax").Code);
        Assert.Equal(ExitCode.Usage, cli.Run("export", Month, "--relax").Code);
        Assert.Contains("--relax", cli.Run("help", "generate").Term.Output);
    }

    [Fact]
    public void Import_AShortMonthRosterThatFitsTheRelaxation_RecordsAndAnnouncesIt_AndCheckPrintsWhatWasRelaxed()
    {
        using var cli = ShortMonthHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--relax").Code);
        string recorded = Relaxations(cli);
        string file = Path.Combine(cli.Folder, "relaxed.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);

        // 완화 기록이 없는 상태에서 같은 달로 불러오면 기록을 추정해 다시 적는다.
        var (code, import) = cli.Run("import", Month, file, "--replace");

        Assert.Equal(ExitCode.Ok, code);
        Assert.Equal(recorded, Relaxations(cli));
        Assert.Contains("완화한 근무표로 보고 기록했습니다", import.Output);
        Assert.DoesNotContain("확인할 내용", import.Output);
        using (var db = cli.Open())
        {
            Assert.Equal(RosterOrigin.Imported, db.GetSavedRosterInfo(2026, 5)!.Origin);
        }

        var (checkCode, check) = cli.Run("check", Month);
        Assert.Equal(ExitCode.Ok, checkCode);
        Assert.Contains("휴무 기준 완화: ", check.Output);
        Assert.Contains("휴무 1일 줄임", check.Output);
    }

    [Fact]
    public void Check_PrintsTheMidRemovalToo()
    {
        using var cli = ShortMonthHarness();
        using (var db = cli.Open())
        {
            Assert.Null(db.SetSetting(AppSettings.RelaxationModeName, "auto"));
            Assert.Null(db.SetSetting(AppSettings.RelaxFirstName, "mid"));
        }

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);

        Assert.Contains("휴무 기준 완화: 5월 M 근무 없앰", cli.Run("check", Month).Term.Output);
    }
}
