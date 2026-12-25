using System;

namespace NurseScheduler.Views;

/// <summary>
/// 창 크기 규칙. 기준 창은 1280x800, 최소 창은 1120x640(장치 독립 픽셀)이다.
/// 화면이 최소 창보다 작으면 배치는 그대로 두고 전체를 같은 비율로 줄인다.
/// </summary>
internal static class WindowSizing
{
    public const double ReferenceWidth = 1280;
    public const double ReferenceHeight = 800;
    public const double MinWidth = 1120;
    public const double MinHeight = 640;

    /// <summary>
    /// 사용할 수 있는 화면 크기에 맞춘 창 크기. 화면이 넉넉하면 요청한 크기와 최소 창 그대로이고,
    /// 모자라면 화면 크기까지 줄여 최소 창도 함께 낮춘다. 그러면 내용은 <see cref="Scale"/>로 줄어든다.
    /// </summary>
    public static (double Width, double Height, double MinWidth, double MinHeight) Fit(
        double requestedWidth, double requestedHeight, double availableWidth, double availableHeight)
    {
        double width = Math.Min(requestedWidth, availableWidth);
        double height = Math.Min(requestedHeight, availableHeight);
        return (width, height, Math.Min(MinWidth, width), Math.Min(MinHeight, height));
    }

    /// <summary>창 안의 내용을 줄이는 비율. 최소 창 이상이면 1이다.</summary>
    public static double Scale(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return 1;
        }

        return Math.Min(1, Math.Min(width / MinWidth, height / MinHeight));
    }
}
