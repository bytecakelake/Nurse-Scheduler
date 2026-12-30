using System.IO;
using NurseScheduler.Services.Update;
using Velopack.Sources;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>설치 시험용 업데이트 원본 바꿈(<see cref="VelopackAppUpdater.TestSourceVariable"/>). 설정하지 않으면 GitHub를 그대로 쓴다.</summary>
public class UpdateSourceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Unset_variable_uses_github(string? value)
    {
        var source = VelopackAppUpdater.ResolveSource("win-x64", _ => value);
        Assert.IsType<GithubSource>(source);
    }

    [Fact]
    public void Missing_folder_is_ignored_and_uses_github()
    {
        string missing = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var source = VelopackAppUpdater.ResolveSource("win-x64", _ => missing);
        Assert.IsType<GithubSource>(source);
    }

    [Fact]
    public void Existing_folder_is_used_as_the_feed_and_only_the_named_variable_is_read()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string? asked = null;
            var source = VelopackAppUpdater.ResolveSource("win-x64-beta", name =>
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
        var source = Assert.IsType<GithubSource>(VelopackAppUpdater.ResolveSource(channel, _ => null));
        Assert.Equal(prerelease, source.Prerelease);
    }
}
