using Xunit;

namespace NurseScheduler.Cli.Tests;

public class CliArgsTests
{
    [Theory]
    [InlineData("2027-01", 2027, 1)]
    [InlineData("2027-1", 2027, 1)]
    [InlineData("2027/12", 2027, 12)]
    [InlineData("202702", 2027, 2)]
    public void TryParseMonth_ReadsCommonForms(string text, int year, int month)
    {
        Assert.True(CliArgs.TryParseMonth(text, out int y, out int m));
        Assert.Equal((year, month), (y, m));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2027")]
    [InlineData("2027-13")]
    [InlineData("2027-00")]
    [InlineData("27-01")]
    [InlineData("2027-01-01")]
    [InlineData("일월")]
    [InlineData("-2027-01")]
    [InlineData("0001-01")]
    [InlineData("9999-12")]
    public void TryParseMonth_RejectsOthers(string text) => Assert.False(CliArgs.TryParseMonth(text, out _, out _));

    [Fact]
    public void NoArguments_ShowsHelp() => Assert.Equal("help", CliArgs.Parse([]).Command);

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("/?")]
    public void HelpFlags_MeanHelp(string flag) => Assert.Equal("help", CliArgs.Parse([flag]).Command);

    [Theory]
    [InlineData("-v")]
    [InlineData("--version")]
    public void VersionFlags_MeanVersion(string flag) => Assert.Equal("version", CliArgs.Parse([flag]).Command);

    [Fact]
    public void CommandHelp_NamesTheCommand()
    {
        var parsed = CliArgs.Parse(["generate", "--help"]);
        Assert.Equal("help", parsed.Command);
        Assert.Equal(["generate"], parsed.Positionals);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Generate_ReadsMonthAndOptions()
    {
        var parsed = CliArgs.Parse(["generate", "2027-01", "--fairness", "thorough", "--seed=-5", "--replace", "--exclude-night", "김,이"]);
        Assert.Null(parsed.Error);
        Assert.Equal(["2027-01"], parsed.Positionals);
        Assert.Equal("thorough", parsed.Values["--fairness"]);
        Assert.Equal("-5", parsed.Values["--seed"]);
        Assert.Equal("김,이", parsed.Values["--exclude-night"]);
        Assert.Contains("--replace", parsed.Flags);
    }

    [Fact]
    public void OptionsMayComeBeforePositionals()
    {
        var parsed = CliArgs.Parse(["export", "--replace", "2027-01", "out.xlsx"]);
        Assert.Null(parsed.Error);
        Assert.Equal(["2027-01", "out.xlsx"], parsed.Positionals);
    }

    [Fact]
    public void DoubleDash_EndsOptions()
    {
        var parsed = CliArgs.Parse(["import", "2027-01", "--", "--odd-name.xlsx"]);
        Assert.Null(parsed.Error);
        Assert.Equal(["2027-01", "--odd-name.xlsx"], parsed.Positionals);
    }

    [Theory]
    [InlineData("nope", "알 수 없는 명령")]
    [InlineData("generate", "연-월이 필요")]
    [InlineData("check", "연-월이 필요")]
    [InlineData("import 2027-01", "불러올 파일이 필요")]
    [InlineData("generate 2027-01 2027-02", "필요 없는 인자")]
    [InlineData("generate 2027-01 --fairness", "값이 필요")]
    [InlineData("generate 2027-01 --seed 1 --seed 2", "두 번")]
    [InlineData("generate 2027-01 --replace=yes", "값을 받지 않습니다")]
    [InlineData("check 2027-01 --replace", "없는 옵션")]
    [InlineData("staff a b", "필요 없는 인자")]
    public void Mistakes_AreReportedInKorean(string line, string expected)
    {
        var parsed = CliArgs.Parse(line.Split(' '));
        Assert.NotNull(parsed.Error);
        Assert.Contains(expected, parsed.Error);
    }
}
