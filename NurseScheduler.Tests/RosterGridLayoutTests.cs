using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

public class RosterGridLayoutTests
{
    // 창에서 위쪽 막대(64)와 버튼 줄(53)을 뺀 것이 격자의 높이다.
    private const int TopBar = 64;
    private const int ButtonRow = 53;

    private static GridMetrics Grid(int windowWidth, int windowHeight, int rows, int days = 31, GridDensity density = GridDensity.Auto)
    {
        double height = windowHeight - TopBar - ButtonRow;
        return RosterGridLayout.Measure(windowWidth, windowWidth, height, days, rows, density);
    }

    [Theory]
    [InlineData(1120, 640, 23)]
    [InlineData(1280, 800, 28)]
    [InlineData(1366, 700, 31)]
    [InlineData(1920, 1080, 49)]
    public void FourteenPeopleGetTheCellSizeOfTheMockup(int width, int height, int expected)
    {
        Assert.Equal(expected, Grid(width, height, rows: 14).Cell);
    }

    [Theory]
    [InlineData(5, 28)]
    [InlineData(14, 28)]
    [InlineData(30, 22)]
    [InlineData(45, 22)]
    public void CellSizeAtReferenceWindowFollowsTheTighterAxis(int rows, int expected)
    {
        // 1280x800에서 30명은 높이로는 (683-78)/30-3 = 17이라 22 아래로 내려가지 않고 세로로 스크롤한다.
        Assert.Equal(expected, Grid(1280, 800, rows).Cell);
    }

    [Fact]
    public void FewPeopleAreLimitedByWidthNotHeight()
    {
        Assert.Equal(49, Grid(1920, 1080, rows: 5).Cell);
        Assert.Equal(56, Grid(2560, 1440, rows: 5).Cell);
    }

    [Fact]
    public void TallWindowWithManyPeopleIsLimitedByHeight()
    {
        // (1900-117-78)/30-3 = 53.8 -> 53, 너비로는 56 이상이므로 높이가 정한다.
        var metrics = RosterGridLayout.Measure(2560, 2560, 1900 - TopBar - ButtonRow, 31, 30);
        Assert.Equal(53, metrics.Cell);
        Assert.Equal(0, metrics.MaxScrollY);
    }

    [Fact]
    public void SizeStaysBetween22And56()
    {
        foreach (int rows in new[] { 1, 5, 14, 30, 45, 200 })
        {
            foreach (int width in new[] { 600, 1120, 1920, 4000 })
            {
                int cell = Grid(width, 800, rows).Cell;
                Assert.InRange(cell, RosterGridLayout.MinCell, RosterGridLayout.MaxCell);
            }
        }
    }

    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void CellSizeDoesNotDependOnTheNumberOfDays(int days)
    {
        Assert.Equal(Grid(1280, 800, 14, 31).Cell, Grid(1280, 800, 14, days).Cell);
        Assert.Equal(Grid(1280, 800, 14, 31).TotalColumn, Grid(1280, 800, 14, days).TotalColumn);
    }

    [Theory]
    [InlineData(28, 1280, 800)]
    [InlineData(29, 1280, 800)]
    [InlineData(30, 1366, 700)]
    [InlineData(31, 1920, 1080)]
    public void SpareWidthStaysBetweenLastDayAndTotals(int days, int width, int height)
    {
        var metrics = Grid(width, height, 14, days);
        double need = RosterGridLayout.LabelWidth + (double)metrics.Pitch * days + metrics.TotalsWidth;

        Assert.Equal(width - need, metrics.SpareWidth);
        Assert.Equal(width, metrics.TableWidth);
        Assert.Equal(0, metrics.MaxScrollX);
    }

    [Fact]
    public void SpareHeightStaysBetweenLastPersonAndDailyRow()
    {
        var metrics = Grid(1280, 800, 14);
        double height = 800 - TopBar - ButtonRow;

        Assert.Equal(height - 42 - 36 - 14 * metrics.Pitch, metrics.SpareHeight);
        Assert.Equal(0, metrics.MaxScrollY);
    }

    [Fact]
    public void MinimumCellsScrollWhenTheyDoNotFit()
    {
        // 45명, 1280x800: 22칸이 세로로 넘친다. 가로는 맞는다.
        var metrics = Grid(1280, 800, 45);
        Assert.Equal(22, metrics.Cell);
        Assert.Equal(45 * 25 - (800 - TopBar - ButtonRow - 78), metrics.MaxScrollY);
        Assert.Equal(0, metrics.MaxScrollX);
        Assert.Equal(0, metrics.SpareHeight);
    }

    [Fact]
    public void ScrollThresholdIsWhereMinimumCellsStopFittingTheWidth()
    {
        // 31일 22칸: 122 + 25*31 + 5*34 = 1067.
        Assert.Equal(0, RosterGridLayout.Measure(1067, 1067, 400, 31, 5).MaxScrollX);
        Assert.Equal(0, RosterGridLayout.Measure(1120, 1120, 400, 31, 5).MaxScrollX);

        var narrow = RosterGridLayout.Measure(1000, 1000, 400, 31, 5);
        Assert.Equal(22, narrow.Cell);
        Assert.Equal(1067 - 1000, narrow.MaxScrollX);
    }

    [Fact]
    public void OpeningTheSidePanelOnlyAddsHorizontalScroll()
    {
        const int width = 1280;
        const int panel = width / 4;
        var closed = RosterGridLayout.Measure(width, width, 683, 31, 14);
        var open = RosterGridLayout.Measure(width, width - panel, 683, 31, 14);

        Assert.Equal(closed.Cell, open.Cell);
        Assert.Equal(closed.TotalColumn, open.TotalColumn);
        Assert.Equal(closed.TableWidth, open.TableWidth);
        Assert.Equal(closed.SpareWidth, open.SpareWidth);
        Assert.Equal(0, closed.MaxScrollX);
        Assert.Equal(panel, open.MaxScrollX);
    }

    [Theory]
    [InlineData(GridDensity.Wide, 40)]
    [InlineData(GridDensity.Normal, 32)]
    [InlineData(GridDensity.Narrow, 24)]
    public void DensityOverrideSetsTheCellDirectly(GridDensity density, int expected)
    {
        var metrics = Grid(1280, 800, 45, density: density);

        Assert.Equal(expected, metrics.Cell);
        Assert.Equal(expected + 3, metrics.Pitch);
        Assert.True(metrics.MaxScrollX > 0 || density == GridDensity.Narrow);
        Assert.True(metrics.MaxScrollY > 0);
    }

    [Fact]
    public void TotalColumnGrowsWithCellsWithinLimits()
    {
        Assert.Equal(34, Grid(1120, 640, 14).TotalColumn);
        Assert.Equal(37, Grid(1920, 1080, 14).TotalColumn);
        Assert.Equal(48, RosterGridLayout.Measure(4000, 4000, 2000, 31, 5).TotalColumn);
        Assert.Equal(34, RosterGridLayout.Measure(800, 800, 600, 31, 5).TotalColumn);
    }

    [Fact]
    public void FontSizeFollowsTheCellWithinLimits()
    {
        Assert.Equal(11, Grid(1120, 640, 45).FontSize);
        Assert.Equal(22, RosterGridLayout.Measure(4000, 4000, 2000, 31, 5).FontSize);
        Assert.Equal(12.88, Grid(1280, 800, 14).FontSize, 2);
    }

    [Fact]
    public void NoHintsWhenEverythingIsVisible()
    {
        var metrics = Grid(1280, 800, 14);
        var hints = RosterGridLayout.Hints(metrics, 0, 0, 1280, 683, 31, 14);

        Assert.Equal(new HiddenHints(0, 0, 0), hints);
    }

    [Fact]
    public void HintsCountDaysHiddenBehindTheSidePanelAndTheButton()
    {
        // 목업: 1120x640에서 옆 창을 열면 가려진 날짜 5일, 1280x800은 5일, 1366x700은 6일, 1920x1080은 7일.
        foreach (var (width, height, expected) in new[] { (1120, 640, 5), (1280, 800, 5), (1366, 700, 6), (1920, 1080, 7) })
        {
            var metrics = Grid(width, height, 14);
            var hints = RosterGridLayout.Hints(metrics, 0, 0, width * 3 / 4.0, height - TopBar - ButtonRow, 31, 14);

            Assert.Equal(expected, hints.DaysAfter);
            Assert.Equal(0, hints.DaysBefore);
        }
    }

    [Fact]
    public void HintsCountDaysScrolledAwayOnTheLeft()
    {
        double viewport = 1280 * 3 / 4.0;
        var open = RosterGridLayout.Measure(1280, viewport, 683, 31, 14);
        var scrolled = RosterGridLayout.Hints(open, open.MaxScrollX, 0, viewport, 683, 31, 14);

        Assert.True(scrolled.DaysBefore > 0);
        Assert.Equal(0, scrolled.DaysAfter);
    }

    [Fact]
    public void HintsCountPeopleBelowTheView()
    {
        // 목업: 1120x672에서 45명이면 아래 27명.
        var metrics = RosterGridLayout.Measure(1120, 1120, 523, 31, 45);
        var hints = RosterGridLayout.Hints(metrics, 0, 0, 1120, 523, 31, 45);

        Assert.Equal(27, hints.RowsBelow);

        var scrolled = RosterGridLayout.Hints(metrics, 0, metrics.MaxScrollY, 1120, 523, 31, 45);
        Assert.Equal(0, scrolled.RowsBelow);
    }
}
