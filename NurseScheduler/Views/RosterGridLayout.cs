using System;

namespace NurseScheduler.Views;

/// <summary>표 밀도. 자동이 아니면 값이 곧 칸의 한 변(장치 독립 픽셀)이다.</summary>
public enum GridDensity
{
    Auto = 0,
    Wide = 40,
    Normal = 32,
    Narrow = 24,
}

/// <summary>
/// 격자의 크기와 스크롤 범위. 길이는 모두 화면의 장치 픽셀(정수)이고, 배율이 100%이면 장치 독립 픽셀과 같다.
/// 칸과 간격, 줄을 장치 픽셀에 맞춰 정하므로 배율이 125%나 150%여도 칸은 정사각형이고 간격은 모두 같으며 줄은 한 픽셀이다.
/// </summary>
/// <param name="Scale">장치 독립 픽셀 하나가 차지하는 장치 픽셀 수(화면 배율과 전체 축소를 합친 값).</param>
/// <param name="Cell">칸 한 변.</param>
/// <param name="Gap">칸 사이 간격. 줄 한 픽셀을 포함한다.</param>
/// <param name="Pitch">칸과 간격을 합친 한 칸의 너비와 높이.</param>
/// <param name="TeamWidth">팀 칸의 너비.</param>
/// <param name="NameWidth">이름 칸의 너비.</param>
/// <param name="HeaderHeight">날짜 머리글의 높이.</param>
/// <param name="FooterHeight">일별 인원의 높이.</param>
/// <param name="TotalColumn">합계 한 칸의 너비. 합계 영역은 이 너비의 5칸이다.</param>
/// <param name="HintWidth">날짜 안내 버튼의 너비.</param>
/// <param name="BarThickness">스크롤 막대의 두께.</param>
/// <param name="VerticalBar">세로 스크롤 막대가 자리를 차지하는지.</param>
/// <param name="HorizontalBar">가로 스크롤 막대가 자리를 차지하는지.</param>
/// <param name="ViewportWidth">세로 막대를 뺀 보이는 너비(이름 칸 포함).</param>
/// <param name="BodyHeight">머리글, 일별 인원, 가로 막대를 뺀 직원 줄의 보이는 높이.</param>
/// <param name="TableWidth">표의 전체 너비. 마지막 날짜와 합계 사이의 남는 너비를 포함한다.</param>
/// <param name="SpareWidth">마지막 날짜와 합계 사이에 비워 두는 너비.</param>
/// <param name="SpareHeight">마지막 직원과 일별 인원 사이에 비워 두는 높이.</param>
/// <param name="MaxScrollX">가로로 스크롤할 수 있는 거리. 0이면 스크롤하지 않는다.</param>
/// <param name="MaxScrollY">세로로 스크롤할 수 있는 거리. 0이면 스크롤하지 않는다.</param>
/// <param name="FontSize">칸 안 글자 크기(장치 독립 픽셀).</param>
internal readonly record struct GridMetrics(
    double Scale,
    int Cell,
    int Gap,
    int Pitch,
    int TeamWidth,
    int NameWidth,
    int HeaderHeight,
    int FooterHeight,
    int TotalColumn,
    int HintWidth,
    int BarThickness,
    bool VerticalBar,
    bool HorizontalBar,
    int ViewportWidth,
    int BodyHeight,
    int TableWidth,
    int SpareWidth,
    int SpareHeight,
    int MaxScrollX,
    int MaxScrollY,
    double FontSize)
{
    public int LabelWidth => TeamWidth + NameWidth;

    public int TotalsWidth => TotalColumn * RosterGridLayout.TotalUnits;

    /// <summary>한 칸의 너비 안에서 칸이 시작하는 위치. 남는 간격은 오른쪽의 줄 앞에 둔다.</summary>
    public int CellInset => (Gap - 1) / 2;

    /// <summary>안내 버튼이 덮는 너비. 칸이 더 넓으면 칸 너비만큼 덮는다.</summary>
    public int HintCover => Math.Max(HintWidth, Pitch);

    /// <summary>일별 인원 칸의 위쪽 위치(격자 기준).</summary>
    public int FooterTop => HeaderHeight + BodyHeight;

    public double ToDip(double device) => device / Scale;
}

/// <summary>가려진 날짜와 직원 수. 안내 버튼이 덮는 날짜도 가려진 것으로 센다.</summary>
internal readonly record struct HiddenHints(int DaysBefore, int DaysAfter, int RowsBelow);

internal enum RegionKind
{
    None,
    Cell,
    Name,
    Team,
    DayHeader,
    Footer,
}

/// <summary>격자 안의 한 곳. 칸이면 줄(0부터)과 날짜(1부터), 머리글과 일별 인원이면 날짜만 쓴다.</summary>
internal readonly record struct GridRegion(RegionKind Kind, int Row, int Day);

/// <summary>
/// 근무표 격자의 칸 크기 규칙(docs/requirements.md). 화면 코드와 분리해 크기만 계산한다.
/// 칸은 22~56 픽셀 정사각형이고 간격은 3이다. 달이 바뀌어도 크기가 같도록 31일과 모든 직원이 들어오는
/// 가장 큰 정수 크기를 쓰고, 옆 창을 닫은 너비로 재므로 옆 창을 열어도 크기가 변하지 않는다.
/// 배율이 100%가 아니면 같은 규칙을 장치 픽셀에서 적용해 칸 크기와 간격을 정수 장치 픽셀로 맞춘다.
/// </summary>
internal static class RosterGridLayout
{
    public const int MinCell = 22;
    public const int MaxCell = 56;
    public const int CellGap = 3;

    /// <summary>칸 크기는 한 달이 가장 긴 31일로 잰다.</summary>
    public const int SizingDays = 31;

    public const int TeamWidth = 26;
    public const int NameWidth = 96;
    public const int HeaderHeight = 42;
    public const int FooterHeight = 36;

    /// <summary>합계 영역은 합계 한 칸 너비의 5배다. 근무표는 5개 칸으로, 희망 휴무는 한 칸으로 나눠 쓴다.</summary>
    public const int TotalUnits = 5;

    public const int MinTotalColumn = 34;
    public const int MaxTotalColumn = 48;

    /// <summary>날짜 안내 버튼의 최소 너비.</summary>
    public const int HintButtonMinWidth = 30;

    public const int ScrollBarThickness = 10;

    /// <summary>장치 독립 픽셀을 장치 픽셀로 바꾼다. 절반은 올린다.</summary>
    public static int Px(double dip, double scale) => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 격자 크기를 구한다. 입력은 장치 독립 픽셀, 결과는 장치 픽셀이다.
    /// 스크롤 막대는 칸을 덮지 않고 자리를 차지하며, 두 막대가 서로의 필요를 바꾸므로 안정될 때까지 따져 본다.
    /// </summary>
    /// <param name="closedWidth">옆 창을 닫았을 때의 격자 너비. 칸 크기와 남는 너비는 이 값으로 정한다.</param>
    /// <param name="viewportWidth">지금 보이는 너비. 옆 창이 열려 있으면 closedWidth보다 좁다.</param>
    /// <param name="viewportHeight">격자의 높이(머리글과 일별 인원 포함).</param>
    /// <param name="days">이번 달 일수(28~31).</param>
    /// <param name="rows">직원 수.</param>
    /// <param name="scale">장치 독립 픽셀 하나가 차지하는 장치 픽셀 수.</param>
    public static GridMetrics Measure(
        double closedWidth,
        double viewportWidth,
        double viewportHeight,
        int days,
        int rows,
        GridDensity density = GridDensity.Auto,
        double scale = 1)
    {
        int closed = Floor(closedWidth * scale);
        int view = Floor(viewportWidth * scale);
        int height = Floor(viewportHeight * scale);

        int gap = Math.Max(2, Px(CellGap, scale));
        int team = Px(TeamWidth, scale);
        int name = Px(NameWidth, scale);
        int label = team + name;
        int header = Px(HeaderHeight, scale);
        int footer = Px(FooterHeight, scale);
        int bar = Px(ScrollBarThickness, scale);
        int hint = Px(HintButtonMinWidth, scale);

        int cell = density == GridDensity.Auto
            ? AutoCell(closed, height, rows, gap, label, header, footer, scale)
            : Math.Max(1, Px((int)density, scale));
        int pitch = cell + gap;

        // 합계 칸은 칸과 같이 넓어지되 34~48(장치 독립 픽셀)을 벗어나지 않는다.
        int total = Math.Clamp(
            Math.Min(pitch, (closed - label - SizingDays * pitch) / TotalUnits),
            Px(MinTotalColumn, scale),
            Px(MaxTotalColumn, scale));

        long need = label + (long)pitch * days + (long)total * TotalUnits;
        long bodyRows = (long)Math.Max(0, rows) * pitch;
        int bodyFull = Math.Max(0, height - header - footer);

        bool vertical = false;
        bool horizontal = false;
        for (int i = 0; i < 3; i++)
        {
            vertical = bodyRows > bodyFull - (horizontal ? bar : 0);
            horizontal = Math.Max(closed - (vertical ? bar : 0), need) > view - (vertical ? bar : 0);
        }

        int viewWidth = view - (vertical ? bar : 0);
        int bodyHeight = Math.Max(0, bodyFull - (horizontal ? bar : 0));
        long closedView = closed - (vertical ? bar : 0);
        long tableWidth = Math.Max(closedView, need);

        return new GridMetrics(
            scale,
            cell,
            gap,
            pitch,
            team,
            name,
            header,
            footer,
            total,
            hint,
            bar,
            vertical,
            horizontal,
            viewWidth,
            bodyHeight,
            (int)tableWidth,
            SpareWidth: (int)Math.Max(0, closedView - need),
            SpareHeight: (int)Math.Max(0, bodyHeight - bodyRows),
            MaxScrollX: (int)Math.Max(0, tableWidth - viewWidth),
            MaxScrollY: (int)Math.Max(0, bodyRows - bodyHeight),
            FontSize: Math.Clamp(cell / scale * 0.46, 11, 22));
    }

    /// <summary>31일과 모든 직원이 들어오는 가장 큰 정수 칸 크기(장치 픽셀). 22보다 작아져야 하면 22로 두고 스크롤한다.</summary>
    private static int AutoCell(int closedWidth, int height, int rows, int gap, int label, int header, int footer, double scale)
    {
        int count = Math.Max(1, rows);
        int totalMin = Px(MinTotalColumn, scale);
        int byWidth = (int)Math.Floor((double)(closedWidth - label - totalMin * TotalUnits) / SizingDays) - gap;
        int byHeight = (int)Math.Floor((double)(height - header - footer) / count) - gap;
        return Math.Clamp(Math.Min(byWidth, byHeight), Px(MinCell, scale), Px(MaxCell, scale));
    }

    /// <summary>스크롤 위치에서 가려진 날짜와 아래쪽 직원 수.</summary>
    public static HiddenHints Hints(GridMetrics metrics, int scrollX, int scrollY, int days, int rows)
    {
        int pitch = metrics.Pitch;
        int label = metrics.LabelWidth;
        int button = metrics.HintCover;
        int slack = Px(2, metrics.Scale);
        long end = (long)scrollX + metrics.ViewportWidth;

        int before = 0;
        if (scrollX > slack / 2)
        {
            for (int day = 1; day <= days; day++)
            {
                if (label + (day - 1) * pitch < scrollX + label + button - slack)
                {
                    before++;
                }
            }
        }

        int after = 0;
        if (label + (long)days * pitch > end + Math.Max(1, slack / 2))
        {
            for (int day = 1; day <= days; day++)
            {
                if (label + (long)day * pitch > end - button + slack)
                {
                    after++;
                }
            }
        }

        int below = 0;
        for (int row = 0; row < rows; row++)
        {
            if (metrics.HeaderHeight + (row + 1) * pitch > scrollY + metrics.HeaderHeight + metrics.BodyHeight + pitch / 2.0)
            {
                below++;
            }
        }

        return new HiddenHints(before, after, below);
    }

    /// <summary>격자 기준 위치(장치 픽셀)가 가리키는 곳. 스크롤 막대 자리와 날짜 열 밖은 비어 있는 것으로 본다.</summary>
    public static GridRegion HitTest(GridMetrics metrics, double x, double y, int scrollX, int scrollY, int days, int rows)
    {
        if (x < 0 || y < 0 || x >= metrics.ViewportWidth || y >= metrics.FooterTop + metrics.FooterHeight)
        {
            return default;
        }

        bool inLabel = x < metrics.LabelWidth;
        int day = inLabel ? 0 : (int)Math.Floor((x - metrics.LabelWidth + scrollX) / metrics.Pitch) + 1;
        if (day < 1 || day > days)
        {
            day = 0;
        }

        if (y < metrics.HeaderHeight)
        {
            return day > 0 ? new GridRegion(RegionKind.DayHeader, -1, day) : default;
        }

        if (y >= metrics.FooterTop)
        {
            return day > 0 ? new GridRegion(RegionKind.Footer, -1, day) : default;
        }

        int row = (int)Math.Floor((y - metrics.HeaderHeight + scrollY) / metrics.Pitch);
        if (row < 0 || row >= rows)
        {
            return default;
        }

        if (inLabel)
        {
            return new GridRegion(x < metrics.TeamWidth ? RegionKind.Team : RegionKind.Name, row, 0);
        }

        return day > 0 ? new GridRegion(RegionKind.Cell, row, day) : default;
    }

    /// <summary>
    /// 고른 칸이 보이게 가장 가까운 만큼만 옮긴 스크롤 위치. 이름, 머리글, 일별 인원, 스크롤 막대, 날짜 안내 버튼에 가려지지 않는다.
    /// 안내 버튼은 스크롤 위치가 맨 앞이나 맨 끝이 아닐 때만 나타나므로 그때만 자리를 비워 둔다.
    /// </summary>
    public static (int X, int Y) Reveal(GridMetrics metrics, int scrollX, int scrollY, int row, int day)
    {
        int pitch = metrics.Pitch;
        int cover = metrics.HintCover;
        int bodyWidth = metrics.ViewportWidth - metrics.LabelWidth;
        int left = (day - 1) * pitch;
        int right = left + pitch;

        int x = scrollX;
        if (x > 0 && left < x + cover)
        {
            x = left - cover;
        }
        else if (x < metrics.MaxScrollX && right > x + bodyWidth - cover)
        {
            x = right + cover - bodyWidth;
        }

        int top = row * pitch;
        int bottom = top + pitch;
        int y = scrollY;
        if (top < y)
        {
            y = top;
        }
        else if (bottom > y + metrics.BodyHeight)
        {
            y = bottom - metrics.BodyHeight;
        }

        return (Math.Clamp(x, 0, metrics.MaxScrollX), Math.Clamp(y, 0, metrics.MaxScrollY));
    }

    /// <summary>
    /// <paramref name="row"/>가 속한 팀 칸의 줄 범위. 팀 번호가 같은 이웃한 줄을 묶는다.
    /// 이름이 같은 팀(지운 팀의 이름을 새 팀이 다시 쓴 경우)도 번호가 다르면 따로 묶인다.
    /// </summary>
    public static (int Start, int End) TeamGroup(Func<int, int> teamIdOf, int rowCount, int row)
    {
        int teamId = teamIdOf(row);
        int start = row;
        while (start > 0 && teamIdOf(start - 1) == teamId)
        {
            start--;
        }

        int end = row;
        while (end + 1 < rowCount && teamIdOf(end + 1) == teamId)
        {
            end++;
        }

        return (start, end);
    }

    private static int Floor(double value) => (int)Math.Floor(value + 1e-6);
}
