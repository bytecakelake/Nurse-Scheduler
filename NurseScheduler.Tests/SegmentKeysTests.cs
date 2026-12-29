using Xunit;
using Avalonia.Input;
using NurseScheduler.Views;

namespace NurseScheduler.Tests;

public class SegmentKeysTests
{
    [Theory]
    [InlineData(Key.Right, 1, 4, 2)]
    [InlineData(Key.Down, 1, 4, 2)]
    [InlineData(Key.Left, 2, 4, 1)]
    [InlineData(Key.Up, 2, 4, 1)]
    [InlineData(Key.Left, 0, 4, 0)]
    [InlineData(Key.Right, 3, 4, 3)]
    [InlineData(Key.Home, 2, 4, 0)]
    [InlineData(Key.End, 1, 4, 3)]
    [InlineData(Key.Right, -1, 4, 0)]
    public void MovesAndStopsAtEnds(Key key, int current, int count, int expected)
        => Assert.Equal(expected, SegmentKeys.Target(key, current, count));

    [Fact]
    public void IgnoresOtherKeysAndEmptyGroups()
    {
        Assert.Null(SegmentKeys.Target(Key.A, 1, 4));
        Assert.Null(SegmentKeys.Target(Key.Space, 1, 4));
        Assert.Null(SegmentKeys.Target(Key.Right, 0, 0));
    }
}
