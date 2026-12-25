using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

public class WindowSizingTests
{
    [Fact]
    public void LargeScreenKeepsReferenceAndMinimumWindow()
    {
        Assert.Equal((1280d, 800d, 1120d, 640d), WindowSizing.Fit(1280, 800, 1920, 1040));
    }

    [Fact]
    public void SmallScreenShrinksTheWindowAndLowersTheMinimum()
    {
        Assert.Equal((1024d, 700d, 1024d, 640d), WindowSizing.Fit(1280, 800, 1024, 700));
        Assert.Equal((1100d, 600d, 1100d, 600d), WindowSizing.Fit(1280, 800, 1100, 600));
    }

    [Fact]
    public void WindowTheUserMadeBiggerIsNotShrunkOnALargeScreen()
    {
        Assert.Equal((1600d, 900d, 1120d, 640d), WindowSizing.Fit(1600, 900, 1920, 1040));
    }

    [Theory]
    [InlineData(1280, 800, 1)]
    [InlineData(1120, 640, 1)]
    [InlineData(1920, 1080, 1)]
    [InlineData(560, 640, 0.5)]
    [InlineData(1120, 320, 0.5)]
    [InlineData(2000, 1300, 1)]
    public void ScaleIsOneAtOrAboveTheMinimumAndUniformBelow(double width, double height, double expected)
    {
        Assert.Equal(expected, WindowSizing.Scale(width, height), 6);
    }

    [Fact]
    public void ScaleFollowsTheTighterAxis()
    {
        Assert.Equal(1000 / 1120d, WindowSizing.Scale(1000, 1300), 6);
        Assert.Equal(500 / 640d, WindowSizing.Scale(1280, 500), 6);
    }

    [Fact]
    public void EmptySizeDoesNotScale()
    {
        Assert.Equal(1, WindowSizing.Scale(0, 0));
    }
}
