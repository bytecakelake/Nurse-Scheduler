using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>
/// <c>generate</c>의 사전 점검 출력이 막는 항목마다 권고를 그 밑에 보이고 솔버는 돌리지 않는지(대화상자와 같은 문장). 실제 명령 실행 경로를 쓴다.
/// </summary>
public class CliAdviceTests
{
    private const string Month = "2026-05";

    private static CliHarness Harness(int leaders, int others)
    {
        var cli = new CliHarness(withStaff: false);
        using var db = cli.Open();
        for (int i = 0; i < leaders + others; i++)
        {
            Assert.Null(db.AddStaff(new StaffMemberEntity
            {
                TenureMonths = 24,
                Name = i < leaders ? $"리더{i + 1}" : $"간호{i + 1}",
                Role = i < leaders ? NurseRole.Leader : NurseRole.General,
                TeamId = 1,
                MaxConsecutiveDays = 4,
            }));
        }

        Assert.Null(db.DeleteTeam(2));
        return cli;
    }

    private static string[] Lines(FakeTerminal term) => term.Errors.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Generate_ShortMonth_PrintsEachAdviceUnderItsIssue_AndTheDisclaimerOnce_WithoutSolving()
    {
        using var cli = Harness(1, 4);

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Equal(0, cli.EngineCalls);
        var lines = Lines(term);
        int issue = Array.FindIndex(lines, l => l.StartsWith("- [휴무 기준 미달]"));
        Assert.True(issue >= 0, term.Errors);
        Assert.StartsWith("권고: '휴무 기준과 연속 근무 한도 완화'를 켜세요(M 없애기 9회로 부족한 2일을 메울 수 있습니다)", lines[issue + 1]);
        Assert.EndsWith("명령줄에서는 --relax를 붙이세요.", lines[issue + 1]);
        Assert.Equal("권고: 직원을 1명 더 등록하세요(지금 5명, 필요 6명 이상).", lines[issue + 2]);
        Assert.Single(lines, l => l == PreCheckTexts.AdviceDisclaimer);
    }

    [Fact]
    public void Generate_WithTheRelaxFlag_PrintsNoAdvice()
    {
        using var cli = Harness(1, 4);

        var (code, term) = cli.Run("generate", Month, "--relax");

        Assert.Equal(ExitCode.Ok, code);
        Assert.DoesNotContain("권고:", term.Errors + term.Output);
    }

    [Fact]
    public void Generate_WantedOffClash_PrintsTheSameAdviceTheDialogShows()
    {
        using var cli = Harness(1, 4);
        using (var db = cli.Open())
        {
            foreach (var s in db.GetAllStaff().Take(3))
            {
                db.SetWantedOff(s.Id, 2026, 5, 10);
            }
        }

        var (code, term) = cli.Run("generate", Month, "--relax");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("권고: 10일 1팀 희망 휴무 3건 중 1건을 다른 날로 옮기세요(지금 근무 가능 2명, 필요 3명).", Lines(term));
    }

    [Fact]
    public void Generate_NightDelegatesExcluded_AdvisesSelectingMore_WithoutMentioningTheDialog()
    {
        using var cli = Harness(1, 6);

        var (code, term) = cli.Run("generate", Month, "--exclude-night", "간호2,간호3,간호4,간호5,간호6,간호7");

        Assert.Equal(ExitCode.Failed, code);
        var advice = Assert.Single(Lines(term), l => l.StartsWith("권고: 1팀 추가 밤 근무자를"));
        Assert.Equal("권고: 1팀 추가 밤 근무자를 4명 더 고르세요(남은 밤 근무 27회). 명령줄에서는 --exclude-night에서 뺀 직원을 다시 포함하세요.", advice);
        Assert.DoesNotContain("대화상자", advice);
        Assert.Contains("--exclude-night", advice);
    }

    [Fact]
    public void Generate_TooFewStaff_AlsoPrintsTheAdvice()
    {
        using var cli = Harness(1, 1);

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Equal(0, cli.EngineCalls);
        Assert.Contains("권고: 직원을 1명 더 등록하세요(지금 2명, 필요 3명 이상).", Lines(term));
        Assert.Contains(PreCheckTexts.AdviceDisclaimer, Lines(term));
    }

    [Fact]
    public void Generate_NoSolutionBecauseOfTheRunLimit_PrintsTheRelaxHint_ButNotWithRelax()
    {
        using var cli = new CliHarness();
        cli.Engine = (_, _, _) => new ScheduleResult { IsFeasible = false, ErrorMessage = "규칙을 모두 지키는 근무표가 없습니다.", DiagnosticBottlenecks = ["김수간 연속 근무 최대 4일 한도와 부딪힙니다"] };

        var (code, term) = cli.Run("generate", Month);
        var (relaxedCode, relaxed) = cli.Run("generate", Month, "--relax");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("--relax를 붙이거나 설정에서 휴무 기준 완화를 자동으로 하면", term.Errors);
        Assert.Equal(ExitCode.Failed, relaxedCode);
        Assert.DoesNotContain("--relax를 붙이거나", relaxed.Errors);
    }
}
