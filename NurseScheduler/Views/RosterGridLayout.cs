using System;

namespace NurseScheduler.Views;

/// <summary>표 밀도. 자동이 아니면 값이 곧 칸의 한 변(픽셀)이다.</summary>
public enum GridDensity
{
    Auto = 0,
    Wide = 40,
    Normal = 32,
    Narrow = 24,
}

/// <summary>격자의 크기와 스크롤 범위. 모든 값은 장치 독립 픽셀이다.</summary>
/// <param name="Cell">칸 한 변.</param>
/// <param name="Pitch">칸과 간격을 합친 한 칸의 너비와 높이(칸 + 3).</param>
/// <param name="TotalColumn">합계 한 칸의 너비. 합계 영역은 이 너비의 5칸이다.</param>
/// <param name="TableWidth">표의 전체 너비. 마지막 날짜와 합계 사이의 남는 너비를 포함한다.</param>
/// <param name="SpareWidth">마지막 날짜와 합계 사이에 비워 두는 너비.</param>
/// <param name="SpareHeight">마지막 직원과 일별 인원 사이에 비워 두는 높이.</param>
/// <param name="MaxScrollX">가로로 스크롤할 수 있는 거리. 0이면 스크롤하지 않는다.</param>
/// <param name="MaxScrollY">세로로 스크롤할 수 있는 거리. 0이면 스크롤하지 않는다.</param>
/// <param name="FontSize">칸 안 글자 크기.</param>
internal readonly record struct GridMetrics(
    int Cell,
    int Pitch,
    int TotalColumn,
    double TableWidth,
    double SpareWidth,
    double SpareHeight,
    double MaxScrollX,
    double MaxScrollY,
    double FontSize)
{
    public int TotalsWidth => TotalColumn * RosterGridLayout.TotalUnits;
}

/// <summary>가려진 날짜와 직원 수. 안내 버튼이 덮는 날짜도 가려진 것으로 센다.</summary>
internal readonly record struct HiddenHints(int DaysBefore, int DaysAfter, int RowsBelow);

/// <summary>
/// 근무표 격자의 칸 크기 규칙(docs/requirements.md). 화면 코드와 분리해 크기만 계산한다.
/// 칸은 22~56 픽셀 정사각형이고 간격은 가로세로 3이다. 달이 바뀌어도 크기가 같도록 31일과 모든 직원이 들어오는
/// 가장 큰 정수 크기를 쓰고, 옆 창을 닫은 너비로 재므로 옆 창을 열어도 크기가 변하지 않는다.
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
    public const int LabelWidth = TeamWidth + NameWidth;
    public const int HeaderHeight = 42;
    public const int FooterHeight = 36;

    /// <summary>합계 영역은 합계 한 칸 너비의 5배다. 근무표는 5개 칸으로, 희망 휴무는 한 칸으로 나눠 쓴다.</summary>
    public const int TotalUnits = 5;

    public const int MinTotalColumn = 34;
    public const int MaxTotalColumn = 48;

    /// <summary>날짜 안내 버튼의 최소 너비.</summary>
    public const int HintButtonMinWidth = 30;

    /// <summary>
    /// 격자 크기를 구한다.
    /// </summary>
    /// <param name="closedWidth">옆 창을 닫았을 때의 격자 너비. 칸 크기와 남는 너비는 이 값으로 정한다.</param>
    /// <param name="viewportWidth">지금 보이는 너비. 옆 창이 열려 있으면 closedWidth보다 좁다.</param>
    /// <param name="viewportHeight">격자의 높이(머리글과 일별 인원 포함).</param>
    /// <param name="days">이번 달 일수(28~31).</param>
    /// <param name="rows">직원 수.</param>
    public static GridMetrics Measure(
        double closedWidth,
        double viewportWidth,
        double viewportHeight,
        int days,
        int rows,
        GridDensity density = GridDensity.Auto)
    {
        int cell = density == GridDensity.Auto ? AutoCell(closedWidth, viewportHeight, rows) : (int)density;
        int pitch = cell + CellGap;

        // 합계 칸은 칸과 같이 넓어지되 34~48을 벗어나지 않는다.
        int total = Clamp(
            MinTotalColumn,
            (int)Math.Min(pitch, Math.Floor((closedWidth - LabelWidth - SizingDays * pitch) / TotalUnits)),
            MaxTotalColumn);

        double need = LabelWidth + (double)pitch * days + (double)total * TotalUnits;
        double tableWidth = Math.Max(closedWidth, need);
        double bodyHeight = (double)Math.Max(0, rows) * pitch;

        return new GridMetrics(
            cell,
            pitch,
            total,
            tableWidth,
            SpareWidth: Math.Max(0, closedWidth - need),
            SpareHeight: Math.Max(0, viewportHeight - HeaderHeight - FooterHeight - bodyHeight),
            MaxScrollX: Math.Max(0, tableWidth - viewportWidth),
            MaxScrollY: Math.Max(0, bodyHeight - Math.Max(0, viewportHeight - HeaderHeight - FooterHeight)),
            FontSize: Math.Clamp(cell * 0.46, 11, 22));
    }

    /// <summary>31일과 모든 직원이 들어오는 가장 큰 정수 칸 크기. 22보다 작아져야 하면 22로 두고 스크롤한다.</summary>
    public static int AutoCell(double closedWidth, double viewportHeight, int rows)
    {
        int count = Math.Max(1, rows);
        double byWidth = Math.Floor((closedWidth - LabelWidth - MinTotalColumn * TotalUnits) / SizingDays - CellGap);
        double byHeight = Math.Floor((viewportHeight - HeaderHeight - FooterHeight) / count - CellGap);
        return Clamp(MinCell, (int)Math.Min(Math.Min(byWidth, byHeight), MaxCell), MaxCell);
    }

    /// <summary>스크롤 위치에서 가려진 날짜와 아래쪽 직원 수.</summary>
    public static HiddenHints Hints(
        GridMetrics metrics,
        double scrollX,
        double scrollY,
        double viewportWidth,
        double viewportHeight,
        int days,
        int rows)
    {
        int pitch = metrics.Pitch;
        int button = Math.Max(HintButtonMinWidth, pitch);
        double end = scrollX + viewportWidth;

        int before = 0;
        if (scrollX > 1)
        {
            for (int day = 1; day <= days; day++)
            {
                if (LabelWidth + (day - 1) * pitch < scrollX + LabelWidth + button - 2)
                {
                    before++;
                }
            }
        }

        int after = 0;
        if (LabelWidth + (double)days * pitch > end + 1)
        {
            for (int day = 1; day <= days; day++)
            {
                if (LabelWidth + day * pitch > end - button + 2)
                {
                    after++;
                }
            }
        }

        int below = 0;
        for (int row = 0; row < rows; row++)
        {
            if (HeaderHeight + (row + 1) * pitch > scrollY + viewportHeight - FooterHeight + pitch / 2.0)
            {
                below++;
            }
        }

        return new HiddenHints(before, after, below);
    }

    private static int Clamp(int min, int value, int max) => Math.Max(min, Math.Min(max, value));
}
