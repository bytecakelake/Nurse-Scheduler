using System;
using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

public class RosterGridLayoutTests
{
    // 창에서 위쪽 막대(64)와 버튼 줄(53)을 뺀 것이 격자의 높이다.
    private const int TopBar = 64;
    private const int ButtonRow = 53;

    private static GridMetrics Grid(int windowWidth, int windowHeight, int rows, int days = 31, GridDensity density = GridDensity.Auto, double scale = 1)
    {
        double height = windowHeight - TopBar - ButtonRow;
        return RosterGridLayout.Measure(windowWidth, windowWidth, height, days, rows, density, scale);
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
        int need = RosterGridLayout.LabelWidth + metrics.Pitch * days + metrics.TotalsWidth;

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
        var hints = RosterGridLayout.Hints(metrics, 0, 0, 31, 14);

        Assert.Equal(new HiddenHints(0, 0, 0), hints);
    }

    [Fact]
    public void HintsCountDaysHiddenBehindTheSidePanelAndTheButton()
    {
        // 목업: 1120x640에서 옆 창을 열면 가려진 날짜 5일, 1280x800은 5일, 1366x700은 6일, 1920x1080은 7일.
        foreach (var (width, height, expected) in new[] { (1120, 640, 5), (1280, 800, 5), (1366, 700, 6), (1920, 1080, 7) })
        {
            var metrics = RosterGridLayout.Measure(width, width * 3 / 4.0, height - TopBar - ButtonRow, 31, 14);
            var hints = RosterGridLayout.Hints(metrics, 0, 0, 31, 14);

            Assert.Equal(expected, hints.DaysAfter);
            Assert.Equal(0, hints.DaysBefore);
        }
    }

    [Fact]
    public void HintsCountDaysScrolledAwayOnTheLeft()
    {
        double viewport = 1280 * 3 / 4.0;
        var open = RosterGridLayout.Measure(1280, viewport, 683, 31, 14);
        var scrolled = RosterGridLayout.Hints(open, open.MaxScrollX, 0, 31, 14);

        Assert.True(scrolled.DaysBefore > 0);
        Assert.Equal(0, scrolled.DaysAfter);
    }

    [Fact]
    public void HintsCountPeopleBelowTheView()
    {
        // 목업: 1120x672에서 45명이면 아래 27명.
        var metrics = RosterGridLayout.Measure(1120, 1120, 523, 31, 45);
        var hints = RosterGridLayout.Hints(metrics, 0, 0, 31, 45);

        Assert.Equal(27, hints.RowsBelow);

        var scrolled = RosterGridLayout.Hints(metrics, 0, metrics.MaxScrollY, 31, 45);
        Assert.Equal(0, scrolled.RowsBelow);
    }

    [Fact]
    public void ScrollBarsTakeTheirOwnSpaceInsteadOfCoveringCells()
    {
        // 45명, 1280x800: 세로 막대가 오른쪽 10을 차지하고, 남는 너비가 그만큼 줄어든다.
        var closed = Grid(1280, 800, 45);
        Assert.True(closed.VerticalBar);
        Assert.False(closed.HorizontalBar);
        Assert.Equal(1280 - 10, closed.ViewportWidth);
        Assert.Equal(1280 - 10, closed.TableWidth);
        Assert.Equal(0, closed.MaxScrollX);
        Assert.Equal(683 - 78, closed.BodyHeight);

        // 옆 창을 열면 가로 막대가 아래 10을 차지해 직원 줄의 높이가 줄고 세로로 그만큼 더 스크롤한다.
        var open = RosterGridLayout.Measure(1280, 960, 683, 31, 14);
        Assert.True(open.HorizontalBar);
        Assert.False(open.VerticalBar);
        Assert.Equal(683 - 78 - 10, open.BodyHeight);
        Assert.Equal(open.TableWidth - 960, open.MaxScrollX);
    }

    [Fact]
    public void HorizontalBarMakesTheVerticalBarAppearWhenRowsJustFit()
    {
        // 칸 크기는 막대 없이 정하므로 꼭 맞던 직원 줄이 가로 막대 10 때문에 넘치면 세로 막대도 생긴다.
        var closed = Grid(1280, 800, 14);
        int bodyHeight = 683 - 78;
        int rows = bodyHeight / closed.Pitch;
        var withoutBar = RosterGridLayout.Measure(1280, 1280, 683, 31, rows);
        var withBar = RosterGridLayout.Measure(1280, 960, 683, 31, rows);

        Assert.Equal(withoutBar.Cell, withBar.Cell);
        Assert.True(withBar.HorizontalBar);
        Assert.Equal(withBar.VerticalBar, rows * withBar.Pitch > bodyHeight - 10);
    }

    [Fact]
    public void HintsAtTheEdgesIgnoreTheScrollBarWidth()
    {
        // 칸이 큰 45명은 세로 막대가 있다. 막대를 뺀 너비로 세므로 끝까지 스크롤하면 뒤에 가려진 날짜가 없고 처음에는 앞이 없다.
        var open = RosterGridLayout.Measure(1280, 960, 683, 31, 45, GridDensity.Wide);
        Assert.True(open.VerticalBar);

        Assert.Equal(0, RosterGridLayout.Hints(open, 0, 0, 31, 45).DaysBefore);
        Assert.Equal(0, RosterGridLayout.Hints(open, open.MaxScrollX, 0, 31, 45).DaysAfter);
        Assert.True(RosterGridLayout.Hints(open, 0, 0, 31, 45).DaysAfter > 0);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void ScaledGridUsesWholeDevicePixelsAndTheLargestCellThatFits(double scale)
    {
        foreach (var (width, height) in new[] { (1120, 640), (1280, 800), (1366, 700), (1920, 1080) })
        {
            foreach (int rows in new[] { 5, 14, 30 })
            {
                double gridHeight = height - TopBar - ButtonRow;
                var m = RosterGridLayout.Measure(width, width, gridHeight, 31, rows, GridDensity.Auto, scale);

                Assert.Equal(m.Cell + m.Gap, m.Pitch);
                Assert.Equal(RosterGridLayout.Px(RosterGridLayout.CellGap, scale), m.Gap);
                Assert.InRange(m.Cell, RosterGridLayout.Px(RosterGridLayout.MinCell, scale), RosterGridLayout.Px(RosterGridLayout.MaxCell, scale));

                // 한 픽셀 더 크면 31일이나 모든 직원이 들어가지 않는다(최소와 최대 크기는 제외).
                if (m.Cell > RosterGridLayout.Px(RosterGridLayout.MinCell, scale) && m.Cell < RosterGridLayout.Px(RosterGridLayout.MaxCell, scale))
                {
                    int next = m.Cell + 1 + m.Gap;
                    int closed = (int)Math.Floor(width * scale);
                    int tall = (int)Math.Floor(gridHeight * scale);
                    bool widthFits = m.LabelWidth + 31 * next + 5 * RosterGridLayout.Px(RosterGridLayout.MinTotalColumn, scale) <= closed;
                    bool heightFits = m.HeaderHeight + m.FooterHeight + rows * next <= tall;
                    Assert.False(widthFits && heightFits);
                }
            }
        }
    }

    [Theory]
    [InlineData(1.25, 28)]
    [InlineData(1.5, 28)]
    [InlineData(1.75, 28)]
    public void ScaledCellKeepsTheMockupSizeInIndependentPixels(double scale, int dips)
    {
        // 1280x800에서 14명: 100%에서 28이고, 다른 배율에서도 장치 독립 픽셀로 1 이내로 같다.
        var m = Grid(1280, 800, 14, scale: scale);

        Assert.InRange(m.Cell / scale, dips - 1.0, dips + 1.0);
        Assert.InRange(m.Gap / scale, 2.5, 3.5);
        Assert.Equal(0, m.MaxScrollX);
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public void ScaledOpeningOfTheSidePanelStillKeepsTheCellSize(double scale)
    {
        var closed = RosterGridLayout.Measure(1280, 1280, 683, 31, 14, GridDensity.Auto, scale);
        var open = RosterGridLayout.Measure(1280, 960, 683, 31, 14, GridDensity.Auto, scale);

        Assert.Equal(closed.Cell, open.Cell);
        Assert.Equal(closed.TableWidth, open.TableWidth);
        Assert.Equal(closed.SpareWidth, open.SpareWidth);
        Assert.Equal((int)Math.Floor(320 * scale), open.MaxScrollX);
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public void ScaledDensityIsInIndependentPixels(double scale)
    {
        var m = Grid(1280, 800, 45, density: GridDensity.Normal, scale: scale);

        Assert.Equal(RosterGridLayout.Px(32, scale), m.Cell);
    }

    [Fact]
    public void ReducedWholeScreenScaleMeasuresInTheSameWay()
    {
        // 최소 창보다 작은 화면: 1920x1080 화면에서 175%이면 1097x617 크기이고 전체가 0.96배로 줄어 보인다. 합쳐서 1.69배다.
        var m = RosterGridLayout.Measure(1120, 1120, 640 - TopBar - ButtonRow, 31, 14, GridDensity.Auto, 1.75 * 0.964);

        Assert.Equal(m.Cell + m.Gap, m.Pitch);
        Assert.True(m.TableWidth >= m.LabelWidth + 31 * m.Pitch + m.TotalsWidth);
    }

    [Fact]
    public void ClickResolvesTheCellUnderThePointerAtTheCurrentScroll()
    {
        // 45명, 1280x800, 위로 288 스크롤한 상태에서 30번째 줄의 10일을 누르면 그 칸이다(예전에는 18번째 줄이 저장됐다).
        var m = Grid(1280, 800, 45);
        double x = m.LabelWidth + 9 * m.Pitch + m.Cell / 2.0;
        double y = m.HeaderHeight + 30 * m.Pitch - 288 + m.Cell / 2.0;

        Assert.Equal(new GridRegion(RegionKind.Cell, 30, 10), RosterGridLayout.HitTest(m, x, y, 0, 288, 31, 45));
        Assert.Equal(new GridRegion(RegionKind.Cell, 18, 10), RosterGridLayout.HitTest(m, x, y, 0, 0, 31, 45));
    }

    [Fact]
    public void HitTestSeparatesCellsNamesHeadersAndTheBarStrips()
    {
        var m = Grid(1280, 800, 45);
        int body = m.HeaderHeight + 5;

        Assert.Equal(RegionKind.Team, RosterGridLayout.HitTest(m, 5, body, 0, 0, 31, 45).Kind);
        Assert.Equal(RegionKind.Name, RosterGridLayout.HitTest(m, 60, body, 0, 0, 31, 45).Kind);
        Assert.Equal(new GridRegion(RegionKind.DayHeader, -1, 1), RosterGridLayout.HitTest(m, m.LabelWidth + 3, 10, 0, 0, 31, 45));
        Assert.Equal(new GridRegion(RegionKind.Footer, -1, 2), RosterGridLayout.HitTest(m, m.LabelWidth + m.Pitch + 3, m.FooterTop + 5, 0, 0, 31, 45));
        Assert.Equal(RegionKind.None, RosterGridLayout.HitTest(m, m.ViewportWidth + 2, body, 0, 0, 31, 45).Kind);
        Assert.Equal(RegionKind.None, RosterGridLayout.HitTest(m, m.LabelWidth + 31 * m.Pitch + 3, body, 0, 0, 31, 45).Kind);
        Assert.Equal(RegionKind.None, RosterGridLayout.HitTest(m, 60, m.FooterTop + m.FooterHeight + 2, 0, 0, 31, 45).Kind);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.75)]
    public void RevealNeverLeavesTheCellUnderFixedPartsHintsOrBars(double scale)
    {
        // 옆 창을 연 격자에서 모든 칸을 차례로 골라 본다. 시작 위치는 맨 앞, 중간, 맨 끝이다.
        foreach (int rows in new[] { 14, 45 })
        {
            var m = RosterGridLayout.Measure(1280, 960, 683, 31, rows, GridDensity.Auto, scale);
            int bodyWidth = m.ViewportWidth - m.LabelWidth;

            foreach (int startX in new[] { 0, m.MaxScrollX / 2, m.MaxScrollX })
            {
                foreach (int startY in new[] { 0, m.MaxScrollY / 2, m.MaxScrollY })
                {
                    for (int row = 0; row < rows; row++)
                    {
                        for (int day = 1; day <= 31; day++)
                        {
                            var (x, y) = RosterGridLayout.Reveal(m, startX, startY, row, day);
                            int left = (day - 1) * m.Pitch;
                            int top = row * m.Pitch;

                            Assert.InRange(x, 0, m.MaxScrollX);
                            Assert.InRange(y, 0, m.MaxScrollY);
                            Assert.True(left >= x + (x > 0 ? m.HintCover : 0));
                            Assert.True(left + m.Pitch <= x + bodyWidth - (x < m.MaxScrollX ? m.HintCover : 0));
                            Assert.True(top >= y);
                            Assert.True(top + m.Pitch <= y + m.BodyHeight);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void RevealMovesNothingForACellThatIsAlreadyVisible()
    {
        var m = RosterGridLayout.Measure(1280, 960, 683, 31, 14);

        Assert.Equal((0, 0), RosterGridLayout.Reveal(m, 0, 0, 3, 4));
        var (x, _) = RosterGridLayout.Reveal(m, 0, 0, 3, 31);

        // 마지막 날짜는 뒤 안내 버튼 너비만큼 비우고 보이는 만큼만 옮긴다.
        Assert.Equal(31 * m.Pitch + m.HintCover - (m.ViewportWidth - m.LabelWidth), x);
        Assert.True(x < m.MaxScrollX);
    }
}
