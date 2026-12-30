using System.IO;
using System.Linq;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Update;
using Velopack.Sources;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>설치 시험용 업데이트 원본 바꿈(<see cref="VelopackAppUpdater.TestSourceVariable"/>). 설정하지 않으면 GitHub를 그대로 쓴다.</summary>
public class UpdateSourceTests
{
    private const string TestVersion = "2.0.0-beta.1.install.1";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Unset_variable_uses_github(string? value)
    {
        var source = VelopackAppUpdater.ResolveSource("win-x64", TestVersion, _ => value);
        Assert.IsType<GithubSource>(source);
    }

    [Fact]
    public void Missing_folder_is_ignored_and_uses_github()
    {
        string missing = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var source = VelopackAppUpdater.ResolveSource("win-x64", TestVersion, _ => missing);
        Assert.IsType<GithubSource>(source);
    }

    [Fact]
    public void Existing_folder_is_used_as_the_feed_and_only_the_named_variable_is_read()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string? asked = null;
            var source = VelopackAppUpdater.ResolveSource("win-x64-beta", TestVersion, name =>
            {
                asked = name;
                return folder;
            });
            Assert.IsType<SimpleFileSource>(source);
            Assert.Equal("NURSE_SCHEDULER_UPDATE_SOURCE", asked);
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Theory]
    [InlineData("win-x64", false)]
    [InlineData("win-x64-beta", true)]
    public void Github_source_is_unchanged_for_the_channel(string channel, bool prerelease)
    {
        var source = Assert.IsType<GithubSource>(VelopackAppUpdater.ResolveSource(channel, TestVersion, _ => null));
        Assert.Equal(prerelease, source.Prerelease);
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("2.0.0-beta.1")]
    [InlineData("2.0.0-ci.5")]
    [InlineData("2.0.0+install")]
    [InlineData("2.0.0-installer")]
    [InlineData("2.0.0-reinstall")]
    [InlineData("2.0.0+build-install")]
    [InlineData(null)]
    [InlineData("")]
    public void Folder_is_ignored_unless_the_installed_version_is_a_test_version(string? installed)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.IsType<GithubSource>(VelopackAppUpdater.ResolveSource("win-x64", installed, _ => folder));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Theory]
    [InlineData("2.0.0-install.1", true)]
    [InlineData("2.0.0-beta.1.install.2", true)]
    [InlineData("2.0.0-beta.1.INSTALL.2+abc", true)]
    [InlineData("2.0.0-beta.1", false)]
    [InlineData("2.0.0", false)]
    [InlineData("2.0.0-reinstall", false)]
    [InlineData("2.0.0+build-install", false)]
    public void Test_version_is_recognised_by_prerelease_label(string version, bool expected) =>
        Assert.Equal(expected, VelopackAppUpdater.IsTestVersion(version));

    [Fact]
    public void Override_and_ignored_override_each_write_one_log_line_without_the_path()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        string logs = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using (var log = new DiagnosticLog(logs))
            {
                VelopackAppUpdater.ResolveSource("win-x64", TestVersion, _ => folder, log);
                VelopackAppUpdater.ResolveSource("win-x64", "2.0.0", _ => folder, log);
                VelopackAppUpdater.ResolveSource("win-x64", TestVersion, _ => null, log);
                log.Flush();
            }

            string text = string.Join('\n', Directory.GetFiles(logs).Select(File.ReadAllText));
            string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            Assert.Contains("update.source.override", lines[0]);
            Assert.Contains("update.source.override_ignored", lines[1]);
            Assert.DoesNotContain(folder, text);
        }
        finally
        {
            Directory.Delete(folder);
            Directory.Delete(logs, true);
        }
    }
}
