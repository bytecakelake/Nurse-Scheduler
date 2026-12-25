using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using NurseScheduler.Models;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

/// <summary>
/// 설정 화면의 근무 색상 미리보기. 근무표 격자와 같은 규칙으로 칸을 그린다: 정사각형 칸, 칸 사이 간격 3,
/// 휴무는 /, 글자색은 배경과 대비가 높은 쪽. 칸 크기는 근무표 격자의 크기 규칙(<see cref="RosterGridLayout"/>)에서 구하므로
/// 표 밀도를 바꾸면 근무표와 같은 크기로 보인다. 색은 <see cref="Palette"/>에서 곧바로 읽어, 색을 바꾸면 바로 다시 그린다.
/// </summary>
internal sealed class ShiftPreview : Control
{
    /// <summary>이름 칸의 너비(장치 독립 픽셀).</summary>
    public const int NameWidth = 80;

    public static readonly StyledProperty<ShiftPalette> PaletteProperty =
        AvaloniaProperty.Register<ShiftPreview, ShiftPalette>(nameof(Palette), ShiftPalette.Default);

    public static readonly StyledProperty<GridDensity> DensityProperty =
        AvaloniaProperty.Register<ShiftPreview, GridDensity>(nameof(Density));

    public static readonly StyledProperty<double> FrameWidthProperty =
        AvaloniaProperty.Register<ShiftPreview, double>(nameof(FrameWidth));

    public static readonly StyledProperty<double> FrameHeightProperty =
        AvaloniaProperty.Register<ShiftPreview, double>(nameof(FrameHeight));

    public static readonly StyledProperty<int> StaffCountProperty =
        AvaloniaProperty.Register<ShiftPreview, int>(nameof(StaffCount));

    private readonly Dictionary<(string Text, double Size, bool Bold, IBrush Brush), FormattedText> _texts = [];
    private double _scale = 1;
    private double _phaseX;
    private double _phaseY;
    private int _cell;
    private int _gap;

    static ShiftPreview()
    {
        AffectsMeasure<ShiftPreview>(DensityProperty, FrameWidthProperty, FrameHeightProperty, StaffCountProperty, MinSizeScaler.ZoomProperty);
        AffectsRender<ShiftPreview>(PaletteProperty);
    }

    /// <summary>지금 쓰는 근무 색.</summary>
    public ShiftPalette Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    /// <summary>설정의 표 밀도.</summary>
    public GridDensity Density
    {
        get => GetValue(DensityProperty);
        set => SetValue(DensityProperty, value);
    }

    /// <summary>쪽 틀의 너비. 근무표 격자가 옆 창을 닫았을 때 쓰는 너비와 같다.</summary>
    public double FrameWidth
    {
        get => GetValue(FrameWidthProperty);
        set => SetValue(FrameWidthProperty, value);
    }

    /// <summary>쪽 틀의 높이. 버튼 줄을 뺀 나머지가 근무표 격자의 높이와 같다.</summary>
    public double FrameHeight
    {
        get => GetValue(FrameHeightProperty);
        set => SetValue(FrameHeightProperty, value);
    }

    /// <summary>근무표에 들어가는 직원 수. 표 밀도가 자동일 때 칸 크기를 근무표와 같게 정하는 데 쓴다.</summary>
    public int StaffCount
    {
        get => GetValue(StaffCountProperty);
        set => SetValue(StaffCountProperty, value);
    }

    private static IReadOnlyList<ShiftPreviewRow> Rows => ShiftPreviewSample.Rows;

    protected override Size MeasureOverride(Size availableSize)
    {
        (_scale, _phaseX, _phaseY) = ReadTransform();
        _texts.Clear();
        double rowHeight = Math.Max(0, FrameHeight - ButtonRowHeight());
        var metrics = RosterGridLayout.Measure(
            FrameWidth, FrameWidth, rowHeight, RosterGridLayout.SizingDays, StaffCount, Density, _scale);
        _cell = metrics.Cell;
        _gap = metrics.Gap;
        int pitch = _cell + _gap;
        int name = RosterGridLayout.Px(NameWidth, _scale);
        return new Size((name + ShiftPreviewSample.Days * pitch) / _scale, Rows.Count * pitch / _scale);
    }

    // 버튼 줄의 높이는 쪽 틀이 정하므로 같은 토큰을 읽는다.
    private double ButtonRowHeight() =>
        this.TryFindResource("ButtonRowHeight", ActualThemeVariant, out var value) && value is double height ? height : 0;

    // 화면 배율과 전체 축소를 합친 배율, 장치 픽셀 경계에서 벗어난 만큼. 격자와 같은 방법으로 읽어 칸과 줄이 선명하다.
    private (double Scale, double PhaseX, double PhaseY) ReadTransform()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return (1, 0, 0);
        }

        double rendering = top.RenderScaling;
        if (this.TransformToVisual(top) is not { } matrix)
        {
            return (rendering, 0, 0);
        }

        double zoom = Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);
        return (rendering * (zoom > 0 ? zoom : 1), Phase(matrix.M31 * rendering), Phase(matrix.M32 * rendering));
    }

    private static double Phase(double origin)
    {
        double phase = Math.Round(origin) - origin;
        return Math.Abs(phase) < 1e-6 ? 0 : phase;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += LayoutFinished;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= LayoutFinished;
        base.OnDetachedFromVisualTree(e);
    }

    // 배치가 끝난 뒤의 위치로 다시 확인한다. 배율이 바뀌었으면 다시 재고, 위치만 장치 픽셀에서 벗어났으면 다시 그린다.
    private void LayoutFinished(object? sender, EventArgs e)
    {
        var (scale, phaseX, phaseY) = ReadTransform();
        if (Math.Abs(scale - _scale) > 1e-9)
        {
            InvalidateMeasure();
        }
        else if (Math.Abs(phaseX - _phaseX) > 1e-6 || Math.Abs(phaseY - _phaseY) > 1e-6)
        {
            (_phaseX, _phaseY) = (phaseX, phaseY);
            InvalidateVisual();
        }
    }

    // 장치 픽셀 길이를 장치 독립 픽셀 위치와 크기로 바꾼다.
    private Rect Dip(double x, double y, double width, double height) =>
        new((x + _phaseX) / _scale, (y + _phaseY) / _scale, width / _scale, height / _scale);

    private Point Snap(double x, double y) => new(Math.Round(x * _scale) / _scale, Math.Round(y * _scale) / _scale);

    private IBrush Find(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private FormattedText Text(string text, double size, IBrush brush, bool bold)
    {
        var key = (text, size, bold, brush);
        if (!_texts.TryGetValue(key, out var formatted))
        {
            formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal),
                size,
                brush);
            _texts[key] = formatted;
        }

        return formatted;
    }

    public override void Render(DrawingContext context)
    {
        int pitch = _cell + _gap;
        if (_cell <= 0)
        {
            return;
        }

        var surface = Find("SurfaceBrush", Brushes.White);
        var line = Find("LineBrush", Brushes.LightGray);
        var ink = Find("InkBrush", Brushes.Black);
        var sub = Find("SubBrush", Brushes.Gray);
        var onShift = Find("OnShiftBrush", Brushes.Black);
        var onShiftLight = Find("OnShiftLightBrush", Brushes.White);
        var palette = Palette;
        double fontSize = Math.Clamp(_cell / _scale * 0.46, 11, 22);
        int nameWidth = RosterGridLayout.Px(NameWidth, _scale);
        int inset = (_gap - 1) / 2;

        context.DrawRectangle(surface, null, new Rect(Bounds.Size));
        for (int row = 0; row < Rows.Count; row++)
        {
            int y = row * pitch;
            context.DrawRectangle(line, null, Dip(0, y + pitch - 1, nameWidth + ShiftPreviewSample.Days * pitch, 1));

            var name = Text(Rows[row].Name, 14, ink, bold: false);
            var nameBox = Dip(0, y, nameWidth, pitch - 1);
            context.DrawText(name, Snap(nameBox.X, nameBox.Y + (nameBox.Height - name.Height) / 2));

            for (int day = 0; day < ShiftPreviewSample.Days; day++)
            {
                string code = Rows[row].Codes[day];
                var color = palette.Fill(code);
                var rect = Dip(nameWidth + day * pitch + inset, y + inset, _cell, _cell);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)), null, rect, 3, 3);

                bool off = code == ShiftCodes.Off;
                var brush = palette.PrefersLightText(code) ? onShiftLight : off ? sub : onShift;
                var text = Text(off ? "/" : code, fontSize, brush, bold: !off);
                context.DrawText(text, Snap(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));
            }
        }
    }
}
