using NurseScheduler.Models;
using NurseScheduler.Services;
using SQLite.Framework.Enums;
using SQLite.Framework.Exceptions;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>
/// <c>generate</c>가 저장소를 읽지 못할 때(다른 프로그램이 파일을 잠근 것과 같다). 예상하지 못한 오류로 멈추지 않고 앱과 같은 읽기 오류로 알리며,
/// 아무것도 저장하지 않는다.
/// </summary>
public class CliReadFailureTests
{
    private const string Month = "2026-05";

    /// <summary>켜면 5월 희망 휴무를 읽을 때 잠긴 데이터베이스처럼 실패하는 연결.</summary>
    private sealed class UnreadableWantedOffs(string path) : DatabaseService(path)
    {
        public bool Unreadable { get; set; }

        public override List<WantedOffEntity> GetWantedOffs(int year, int month) =>
            Unreadable && month == 5 ? throw new SQLiteException(SQLiteResult.Busy, "database is locked", "SELECT") : base.GetWantedOffs(year, month);
    }

    [Fact]
    public void Generate_WhenTheWantedOffsCannotBeRead_ReportsTheReadErrorWithoutSolving()
    {
        using var cli = new CliHarness();
        cli.OpenForCommand = path => new UnreadableWantedOffs(path) { Unreadable = true };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("2026년 5월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 시도해 주세요. (원인: database is locked)", term.Errors);
        Assert.DoesNotContain("예상하지 못한 오류", term.Errors);
        Assert.Equal(0, cli.EngineCalls);
        Assert.Equal(0, cli.Revision(2026, 5).Count);
    }

    [Fact]
    public void Generate_WhenTheWantedOffsCannotBeReadAfterSolving_DoesNotSaveTheResult()
    {
        using var cli = new CliHarness();
        UnreadableWantedOffs? db = null;
        cli.OpenForCommand = path => db = new UnreadableWantedOffs(path);
        cli.Engine = (request, progress, token) =>
        {
            var result = CliTestRosters.Generate(request, progress, token);
            db!.Unreadable = true; // 계산이 끝난 뒤로 희망 휴무를 읽지 못한다.
            return result;
        };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("2026년 5월 근무표를 확인할 내용을 읽지 못해 만든 근무표를 저장하지 않았습니다. 아무것도 바꾸지 않았습니다.", term.Errors);
        Assert.Equal(1, cli.EngineCalls);
        Assert.Equal(0, cli.Revision(2026, 5).Count);
    }
}
