using System.Text.RegularExpressions;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>명령줄 실행 파일이 앱의 화면 코드를 끌어오지 않고, 앱과 같은 패키지 버전을 쓰는지 지킨다.</summary>
public class CliPackageTests
{
    [Fact]
    public void CliAssembly_DoesNotReferenceGuiOrAppAssemblies()
    {
        // 앱 프로젝트를 참조하면 NativeAOT가 Avalonia까지 컴파일해 실행 파일이 60MB가 된다. 앱과 같은 소스는 링크로만 가져온다.
        var names = typeof(CliApp).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(names, n => n.StartsWith("Avalonia", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.StartsWith("Material", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.StartsWith("CommunityToolkit", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.StartsWith("Velopack", StringComparison.Ordinal));
        Assert.DoesNotContain("NurseScheduler", names);
    }

    [Fact]
    public void PackageVersions_MatchTheApp()
    {
        string root = FindRepositoryRoot();
        var cli = Packages(Path.Combine(root, "NurseScheduler.Cli", "NurseScheduler.Cli.csproj"));
        var app = Packages(Path.Combine(root, "NurseScheduler", "NurseScheduler.csproj"));

        Assert.NotEmpty(cli);
        foreach (var (name, version) in cli)
        {
            Assert.True(app.TryGetValue(name, out var appVersion), $"앱 프로젝트에 {name}이 없습니다.");
            Assert.Equal(appVersion, version);
        }
    }

    [Fact]
    public void DiagnosticLogProbePackages_MatchTheApp()
    {
        string root = FindRepositoryRoot();
        var probe = Packages(Path.Combine(root, "tests", "DiagnosticLogProbe", "DiagnosticLogProbe.csproj"));
        var app = Packages(Path.Combine(root, "NurseScheduler", "NurseScheduler.csproj"));
        Assert.Equal(app["NLog.Targets.AtomicFile"], probe["NLog.Targets.AtomicFile"]);
        Assert.Equal(app["SQLite.Framework"], probe["SQLite.Framework"]);
    }

    [Fact]
    public void CliVersion_ComesFromTheAppProject()
    {
        string root = FindRepositoryRoot();
        string appVersion = Regex.Match(File.ReadAllText(Path.Combine(root, "NurseScheduler", "NurseScheduler.csproj")), "(?<=<Version>)[^<]+").Value;

        // 릴리즈 워크플로의 환경 변수 VERSION이 MSBuild의 Version이 되어 "<버전>.ci.N" 또는 "<버전>-ci.N"이 될 수 있다.
        string current = NurseScheduler.Services.AppVersion.Current;
        Assert.True(
            current == appVersion || current.StartsWith(appVersion + ".ci.", StringComparison.Ordinal) || current.StartsWith(appVersion + "-ci.", StringComparison.Ordinal),
            $"앱 프로젝트 버전 {appVersion}, 명령줄 버전 {current}");
    }

    private static Dictionary<string, string> Packages(string csproj) =>
        Regex.Matches(File.ReadAllText(csproj), "<PackageReference Include=\"(?<name>[^\"]+)\" Version=\"(?<version>[^\"]+)\"")
            .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["version"].Value);

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NurseScheduler.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("저장소 루트를 찾지 못했습니다.");
    }
}
