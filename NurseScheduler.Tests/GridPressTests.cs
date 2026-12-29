using System.Collections.Generic;
using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>격자를 누를 때의 순서를 화면 없이 확인한다. 눌린 칸은 포커스를 받기 전에 정해야 한다.</summary>
public class GridPressTests
{
    [Fact]
    public void ThePressedCellIsResolvedBeforeFocusMovesTheScroll_AndStaysTheOneSelected()
    {
        var calls = new List<string>();
        int scroll = 0;
        // 포커스를 받으면 스크롤이 움직여, 같은 자리를 다시 풀면 다른 칸이 나온다.
        GridRegion Resolve()
        {
            calls.Add("resolve");
            return new GridRegion(RegionKind.Cell, 2, 5 + scroll);
        }

        bool handled = GridPress.Press(
            Resolve,
            (row, day) => calls.Add($"select {row},{day}"),
            () => { calls.Add("focus"); scroll = 3; },
            () => calls.Add("activate"));

        Assert.True(handled);
        Assert.Equal(["resolve", "select 2,5", "focus", "activate"], calls);
    }

    [Fact]
    public void PressingSomethingOtherThanACell_OnlyFocuses()
    {
        foreach (var kind in new[] { RegionKind.Name, RegionKind.DayHeader, RegionKind.Footer, RegionKind.None })
        {
            var calls = new List<string>();

            bool handled = GridPress.Press(
                () => new GridRegion(kind, 1, 1),
                (row, day) => calls.Add("select"),
                () => calls.Add("focus"),
                () => calls.Add("activate"));

            Assert.False(handled);
            Assert.Equal(["focus"], calls);
        }
    }
}
