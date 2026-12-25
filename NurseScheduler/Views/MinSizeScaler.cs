using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NurseScheduler.Views;

/// <summary>
/// 창이 최소 크기(<see cref="WindowSizing"/>)보다 작을 때 자식을 같은 비율로 줄여 보인다.
/// 자식은 항상 최소 크기 이상의 공간에서 배치되므로 화면이 작아도 배치가 바뀌지 않는다.
/// </summary>
internal sealed class MinSizeScaler : Decorator
{
    /// <summary>
    /// 자식에게 적용한 축소 비율. 안으로 이어받으므로 격자가 줄여 보이는 정도를 알고 칸과 줄을 장치 픽셀에 맞춘다.
    /// </summary>
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.RegisterAttached<MinSizeScaler, Control, double>("Zoom", 1, inherits: true);

    private readonly ScaleTransform _scale = new();

    public MinSizeScaler()
    {
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is null || double.IsInfinity(availableSize.Width) || double.IsInfinity(availableSize.Height))
        {
            return base.MeasureOverride(availableSize);
        }

        double scale = WindowSizing.Scale(availableSize.Width, availableSize.Height);
        Child.Measure(new Size(availableSize.Width / scale, availableSize.Height / scale));
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is null)
        {
            return finalSize;
        }

        double scale = WindowSizing.Scale(finalSize.Width, finalSize.Height);
        SetValue(ZoomProperty, scale);
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
        Child.RenderTransform = _scale;
        Child.RenderTransformOrigin = RelativePoint.TopLeft;
        Child.Arrange(new Rect(0, 0, finalSize.Width / scale, finalSize.Height / scale));
        return finalSize;
    }
}
