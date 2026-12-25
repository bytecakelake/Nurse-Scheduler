using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurseScheduler.Models;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

/// <summary>
/// 근무표와 희망 휴무 화면이 함께 쓰는 격자. 칸은 정사각형이고 크기는 <see cref="RosterGridLayout"/>이 정한다.
/// 이름, 날짜 머리글, 일별 인원은 스크롤해도 고정하고, 합계는 오른쪽 끝에 붙는다.
/// 칸마다 컨트롤을 만들지 않고 보이는 칸만 직접 그려 45명 × 31일도 가볍게 스크롤한다.
/// 길이와 스크롤 위치는 장치 픽셀 정수로 다루고 그릴 때만 장치 독립 픽셀로 바꾼다. 그래서 화면 배율이 125%여도
/// 칸은 정사각형이고 간격은 모두 같으며 줄은 한 픽셀이다.
/// </summary>
internal sealed class RosterGrid : Decorator
{
    public static readonly StyledProperty<RosterGridSource?> SourceProperty =
        AvaloniaProperty.Register<RosterGrid, RosterGridSource?>(nameof(Source));

    /// <summary>옆 창을 닫았을 때의 너비. 칸 크기는 이 값으로 정하므로 옆 창을 열어도 변하지 않는다. 0이면 격자 자신의 너비를 쓴다.</summary>
    public static readonly StyledProperty<double> ClosedWidthProperty =
        AvaloniaProperty.Register<RosterGrid, double>(nameof(ClosedWidth));

    public static readonly StyledProperty<GridDensity> DensityProperty =
        AvaloniaProperty.Register<RosterGrid, GridDensity>(nameof(Density));

    private const double WheelStep = 48;

    // 스크롤 막대와 안내 버튼은 격자 위에 얹는 층에 둔다. 격자 자신은 직접 그린다.
    private readonly Canvas _overlay = new();
    private readonly ScrollBar _horizontalBar = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, Minimum = 0, IsVisible = false };
    private readonly ScrollBar _verticalBar = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, Minimum = 0, IsVisible = false };
    private readonly Button _hintBefore = new();
    private readonly Button _hintAfter = new();
    private readonly Button _hintBelow = new();

    private readonly Dictionary<(string Text, double Size, bool Bold, IBrush Brush), FormattedText> _texts = [];
    private readonly Dictionary<(string Name, string Role), FormattedText> _names = [];

    private RosterGridSource? _attachedSource;
    private TopLevel? _attachedTopLevel;
    private GridMetrics _metrics;
    private GridBrushes? _brushes;
    private int _offsetX;
    private int _offsetY;
    private int _currentRow;
    private int _currentDay = 1;
    private bool _focusRing;
    private bool _syncingBars;
    private GridRegion _hover;
    private Point? _pointer;

    // 장치 독립 픽셀 하나가 차지하는 장치 픽셀 수와, 격자의 왼쪽 위가 장치 픽셀 경계에서 벗어난 만큼.
    // 전체를 줄여 보일 때(MinSizeScaler)는 격자의 위치가 장치 픽셀에 맞지 않아 이만큼 옮겨 그려야 줄이 선명하다.
    private double _scale = 1;
    private double _phaseX;
    private double _phaseY;

    public RosterGrid()
    {
        Focusable = true;
        IsTabStop = true;
        ClipToBounds = true;
        UseLayoutRounding = true;
        Child = _overlay;
        ActualThemeVariantChanged += (_, _) => SourceChanged();

        foreach (var (hint, kind) in new[] { (_hintBefore, HintKind.Before), (_hintAfter, HintKind.After), (_hintBelow, HintKind.Below) })
        {
            hint.Classes.Add("more");
            hint.IsVisible = false;
            hint.Tag = kind;
            hint.Click += HintClicked;
        }

        _hintBelow.Classes.Add("below");
        _overlay.Children.Add(_hintBefore);
        _overlay.Children.Add(_hintAfter);
        _overlay.Children.Add(_hintBelow);
        _overlay.Children.Add(_horizontalBar);
        _overlay.Children.Add(_verticalBar);

        _horizontalBar.ValueChanged += (_, e) => BarMoved(e.NewValue, horizontal: true);
        _verticalBar.ValueChanged += (_, e) => BarMoved(e.NewValue, horizontal: false);
    }

    public RosterGridSource? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public double ClosedWidth
    {
        get => GetValue(ClosedWidthProperty);
        set => SetValue(ClosedWidthProperty, value);
    }

    public GridDensity Density
    {
        get => GetValue(DensityProperty);
        set => SetValue(DensityProperty, value);
    }

    // 장치 픽셀 길이를 장치 독립 픽셀 위치와 크기로 바꾼다. 격자의 위치가 장치 픽셀에 맞지 않으면 그만큼 옮긴다.
    private Rect Dip(double x, double y, double width, double height) =>
        new((x + _phaseX) / _scale, (y + _phaseY) / _scale, width / _scale, height / _scale);

    /// <summary>칸의 화면 위치(격자 기준, 장치 독립 픽셀). 가려졌으면 그대로 두고 호출한 쪽이 판단한다.</summary>
    private Rect CellRect(int row, int day) => Dip(
        _metrics.LabelWidth + (day - 1) * _metrics.Pitch - _offsetX + _metrics.CellInset,
        _metrics.HeaderHeight + row * _metrics.Pitch - _offsetY + _metrics.CellInset,
        _metrics.Cell,
        _metrics.Cell);

    // ---- 배치 ----------------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(
            double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        _overlay.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        RefreshScale();
        var source = Source;
        int days = source?.DayCount ?? 31;
        int rows = source?.RowCount ?? 0;
        double closed = ClosedWidth > 0 ? ClosedWidth : finalSize.Width;
        _metrics = RosterGridLayout.Measure(closed, finalSize.Width, finalSize.Height, days, rows, Density, _scale);

        _offsetX = Math.Clamp(_offsetX, 0, _metrics.MaxScrollX);
        _offsetY = Math.Clamp(_offsetY, 0, _metrics.MaxScrollY);

        SyncBars();
        PlaceHints();
        _overlay.Arrange(new Rect(finalSize));
        UpdateHints();
        return finalSize;
    }

    // 화면 배율과 전체 축소를 합친 배율, 격자의 위치가 장치 픽셀에서 벗어난 만큼을 읽는다.
    // 배율이 바뀌면(창을 다른 화면으로 옮겼을 때) 스크롤 위치도 같은 곳을 보이도록 새 배율로 바꾼다.
    private void RefreshScale()
    {
        var (scale, phaseX, phaseY) = ReadTransform();
        if (Math.Abs(scale - _scale) > 1e-9)
        {
            double ratio = scale / _scale;
            _offsetX = (int)Math.Round(_offsetX * ratio);
            _offsetY = (int)Math.Round(_offsetY * ratio);
            _texts.Clear();
            _names.Clear();
        }

        _scale = scale;
        _phaseX = phaseX;
        _phaseY = phaseY;
    }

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

    // 배치가 끝난 뒤의 위치로 다시 확인한다. 위쪽의 배치가 바뀌어 격자가 장치 픽셀 경계에서 벗어났으면 다시 그린다.
    private void LayoutFinished(object? sender, EventArgs e)
    {
        var (scale, phaseX, phaseY) = ReadTransform();
        if (Math.Abs(scale - _scale) > 1e-9)
        {
            InvalidateArrange();
        }
        else if (Math.Abs(phaseX - _phaseX) > 1e-6 || Math.Abs(phaseY - _phaseY) > 1e-6)
        {
            _phaseX = phaseX;
            _phaseY = phaseY;
            InvalidateVisual();
        }
    }

    private static double Phase(double origin)
    {
        double phase = Math.Round(origin) - origin;
        return Math.Abs(phase) < 1e-6 ? 0 : phase;
    }

    private void Place(Control control, double x, double y, double width, double height)
    {
        Canvas.SetLeft(control, x / _scale);
        Canvas.SetTop(control, y / _scale);
        control.Width = width / _scale;
        control.Height = height / _scale;
    }

    private void SyncBars()
    {
        var m = _metrics;
        _syncingBars = true;

        _horizontalBar.IsVisible = m.HorizontalBar;
        _horizontalBar.Maximum = m.MaxScrollX;
        _horizontalBar.ViewportSize = m.ViewportWidth;
        _horizontalBar.LargeChange = m.ViewportWidth - m.LabelWidth;
        _horizontalBar.SmallChange = m.Pitch;
        _horizontalBar.Value = _offsetX;
        Place(_horizontalBar, 0, m.FooterTop + m.FooterHeight, m.ViewportWidth, m.BarThickness);

        _verticalBar.IsVisible = m.VerticalBar;
        _verticalBar.Maximum = m.MaxScrollY;
        _verticalBar.ViewportSize = m.BodyHeight;
        _verticalBar.LargeChange = m.BodyHeight;
        _verticalBar.SmallChange = m.Pitch;
        _verticalBar.Value = _offsetY;
        Place(_verticalBar, m.ViewportWidth, m.HeaderHeight, m.BarThickness, m.BodyHeight);
        _syncingBars = false;
    }

    private void PlaceHints()
    {
        var m = _metrics;
        Place(_hintBefore, m.LabelWidth, 0, m.HintCover, m.HeaderHeight - 1);
        Place(_hintAfter, Math.Max(0, m.ViewportWidth - m.HintCover), 0, m.HintCover, m.HeaderHeight - 1);
        _hintBelow.Width = double.NaN;
        _hintBelow.Height = 28;
        Canvas.SetLeft(_hintBelow, 46);
        Canvas.SetTop(_hintBelow, 7);
    }

    private void UpdateHints()
    {
        var source = Source;
        var hints = source is null
            ? default
            : RosterGridLayout.Hints(_metrics, _offsetX, _offsetY, source.DayCount, source.RowCount);

        SetHint(_hintBefore, hints.DaysBefore, $"{hints.DaysBefore}일\n◀", $"앞 {hints.DaysBefore}일 보기");
        SetHint(_hintAfter, hints.DaysAfter, $"{hints.DaysAfter}일\n▶", $"뒤 {hints.DaysAfter}일 보기");
        SetHint(_hintBelow, hints.RowsBelow, $"▼ {hints.RowsBelow}명", $"아래 {hints.RowsBelow}명 보기");
    }

    private static void SetHint(Button button, int count, string text, string name)
    {
        bool visible = count > 0;
        if (visible)
        {
            button.Content = text;
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
        }

        button.IsVisible = visible;
    }

    private enum HintKind
    {
        Before,
        After,
        Below,
    }

    private void HintClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HintKind kind })
        {
            return;
        }

        int page = _metrics.ViewportWidth - _metrics.LabelWidth - 2 * _metrics.HintCover;
        switch (kind)
        {
            case HintKind.Before:
                ScrollTo(_offsetX - page, _offsetY);
                break;
            case HintKind.After:
                ScrollTo(_offsetX + page, _offsetY);
                break;
            default:
                ScrollTo(_offsetX, _offsetY + _metrics.BodyHeight);
                break;
        }

        Focus(NavigationMethod.Pointer);
    }

    // ---- 스크롤 --------------------------------------------------------------------------------------------------

    private void BarMoved(double value, bool horizontal)
    {
        if (_syncingBars)
        {
            return;
        }

        if (horizontal)
        {
            ScrollTo((int)Math.Round(value), _offsetY);
        }
        else
        {
            ScrollTo(_offsetX, (int)Math.Round(value));
        }
    }

    /// <summary>스크롤 위치를 옮긴다(장치 픽셀). 범위를 넘으면 맞춘다.</summary>
    private void ScrollTo(int x, int y)
    {
        x = Math.Clamp(x, 0, _metrics.MaxScrollX);
        y = Math.Clamp(y, 0, _metrics.MaxScrollY);
        if (x == _offsetX && y == _offsetY)
        {
            return;
        }

        _offsetX = x;
        _offsetY = y;
        _syncingBars = true;
        _horizontalBar.Value = x;
        _verticalBar.Value = y;
        _syncingBars = false;
        UpdateHints();

        // 포인터는 가만히 있어도 그 아래의 칸이 바뀌므로 강조도 따라간다.
        if (_pointer is { } pointer)
        {
            SetHover(RegionAt(pointer));
        }

        InvalidateVisual();
    }

    // 목록에서 고른 칸을 격자 가운데로 옮긴다. 가장자리의 칸은 옮길 수 있는 데까지만 옮긴다.
    private void CenterCell(int row, int day)
    {
        var m = _metrics;
        int x = (day - 1) * m.Pitch - (m.ViewportWidth - m.LabelWidth - m.Pitch) / 2;
        int y = row * m.Pitch - (m.BodyHeight - m.Pitch) / 2;
        ScrollTo(Math.Clamp(x, 0, m.MaxScrollX), Math.Clamp(y, 0, m.MaxScrollY));
    }

    private void ScrollCellIntoView(int row, int day)
    {
        var (x, y) = RosterGridLayout.Reveal(_metrics, _offsetX, _offsetY, row, day);
        ScrollTo(x, y);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        int step = RosterGridLayout.Px(WheelStep, _scale);
        double dx = e.Delta.X * step;
        double dy = e.Delta.Y * step;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _metrics.MaxScrollY == 0)
        {
            dx += dy;
            dy = 0;
        }

        int beforeX = _offsetX;
        int beforeY = _offsetY;
        ScrollTo(_offsetX - (int)Math.Round(dx), _offsetY - (int)Math.Round(dy));
        e.Handled = beforeX != _offsetX || beforeY != _offsetY;
    }

    // ---- 입력 ----------------------------------------------------------------------------------------------------

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        SetHover(RegionAt(_pointer.Value));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        SetHover(default);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not (RosterGrid or null))
        {
            return;
        }

        var position = e.GetPosition(this);
        _focusRing = false;
        e.Handled = GridPress.Press(
            () => RegionAt(position),
            (row, day) => SetCurrent(row, day, reveal: false),
            () => Focus(NavigationMethod.Pointer),
            ActivateCurrent);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var source = Source;
        if (source is null || source.RowCount == 0 || e.KeyModifiers is not (KeyModifiers.None))
        {
            return;
        }

        int row = _currentRow;
        int day = _currentDay;
        switch (e.Key)
        {
            case Key.Right: day++; break;
            case Key.Left: day--; break;
            case Key.Down: row++; break;
            case Key.Up: row--; break;
            case Key.Home: day = 1; break;
            case Key.End: day = source.DayCount; break;
            case Key.Space or Key.Enter:
                ActivateCurrent();
                e.Handled = true;
                return;
            default:
                return;
        }

        _focusRing = true;
        SetCurrent(row, day, reveal: true);
        e.Handled = true;
    }

    private void ActivateCurrent()
    {
        var source = Source;
        if (source is { CanToggle: true } && _currentRow < source.RowCount)
        {
            source.Toggle(_currentRow, _currentDay);
        }
    }

    private void SetCurrent(int row, int day, bool reveal)
    {
        var source = Source;
        if (source is null || source.RowCount == 0)
        {
            return;
        }

        int previousRow = _currentRow;
        int previousDay = _currentDay;
        _currentRow = Math.Clamp(row, 0, source.RowCount - 1);
        _currentDay = Math.Clamp(day, 1, source.DayCount);
        if (reveal)
        {
            ScrollCellIntoView(_currentRow, _currentDay);
        }

        InvalidateVisual();
        if ((previousRow, previousDay) != (_currentRow, _currentDay))
        {
            RaiseNameChanged();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source == this)
        {
            // 키보드로 들어오면 포커스 표시를 보이고 고른 칸이 보이게 옮긴다. 마우스로 누르면 보이지 않고 스크롤도 하지 않는다.
            bool pointer = e.NavigationMethod is NavigationMethod.Pointer;
            _focusRing = !pointer;
            ClampCurrent();
            if (!pointer)
            {
                ScrollCellIntoView(_currentRow, _currentDay);
            }

            InvalidateVisual();
            RaiseNameChanged();
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    private void ClampCurrent()
    {
        var source = Source;
        if (source is null || source.RowCount == 0)
        {
            return;
        }

        _currentRow = Math.Clamp(_currentRow, 0, source.RowCount - 1);
        _currentDay = Math.Clamp(_currentDay, 1, source.DayCount);
    }

    // ---- 위치 찾기와 강조 ------------------------------------------------------------------------------------------

    private GridRegion RegionAt(Point point)
    {
        var source = Source;
        return source is null
            ? default
            : RosterGridLayout.HitTest(_metrics, point.X * _scale, point.Y * _scale, _offsetX, _offsetY, source.DayCount, source.RowCount);
    }

    private void SetHover(GridRegion region)
    {
        if (region == _hover)
        {
            return;
        }

        _hover = region;
        InvalidateVisual();
        ToolTip.SetTip(this, TipFor(region));
    }

    private string? TipFor(GridRegion region)
    {
        var source = Source;
        if (source is null)
        {
            return null;
        }

        return region.Kind switch
        {
            RegionKind.Footer => source.FooterTip(region.Day),
            RegionKind.Name => NameTip(source.Row(region.Row)),
            RegionKind.Team => source.Row(region.Row).Team,
            _ => null,
        };
    }

    private static string NameTip(GridRowLabel row) => row.Role.Length == 0 ? row.Name : $"{row.Name} · {row.Role}";

    // ---- 보조 기술 -----------------------------------------------------------------------------------------------

    private string CurrentCellName()
    {
        var source = Source;
        return source is null || source.RowCount == 0 || _currentRow >= source.RowCount
            ? string.Empty
            : source.AccessibleName(_currentRow, _currentDay);
    }

    private string _announcedName = string.Empty;

    private void RaiseNameChanged()
    {
        string name = CurrentCellName();
        if (name == _announcedName)
        {
            return;
        }

        string previous = _announcedName;
        _announcedName = name;
        ControlAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, previous, name);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RosterGridPeer(this);

    private sealed class RosterGridPeer(RosterGrid owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Table;

        protected override string? GetNameCore()
        {
            string cell = owner.CurrentCellName();
            string? label = AutomationProperties.GetName(owner);
            return owner.IsKeyboardFocusWithin && cell.Length > 0 ? cell : label;
        }

        protected override bool IsKeyboardFocusableCore() => true;
    }

    // ---- 데이터 연결 ---------------------------------------------------------------------------------------------

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            AttachSource();
            SourceChanged();
        }
        else if (change.Property == ClosedWidthProperty || change.Property == DensityProperty || change.Property == MinSizeScaler.ZoomProperty)
        {
            InvalidateArrange();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachSource();
        _brushes = null;

        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged += ScalingChanged;
        }

        LayoutUpdated += LayoutFinished;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachSource();
        LayoutUpdated -= LayoutFinished;
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged -= ScalingChanged;
            _attachedTopLevel = null;
        }
    }

    // 창을 배율이 다른 화면으로 옮기면 칸 크기와 간격을 새 배율의 장치 픽셀에 맞춰 다시 정한다.
    private void ScalingChanged(object? sender, EventArgs e)
    {
        InvalidateArrange();
        InvalidateVisual();
    }

    private void AttachSource()
    {
        if (VisualRoot is null || ReferenceEquals(_attachedSource, Source))
        {
            return;
        }

        DetachSource();
        _attachedSource = Source;
        if (_attachedSource is not null)
        {
            _attachedSource.Changed += SourceChanged;
            _attachedSource.CenterRequested += CenterCell;
        }
    }

    private void DetachSource()
    {
        if (_attachedSource is not null)
        {
            _attachedSource.Changed -= SourceChanged;
            _attachedSource.CenterRequested -= CenterCell;
            _attachedSource = null;
        }
    }

    // 내용이나 색이 바뀌면 칸 크기부터 다시 계산한다(직원 수와 날짜 수가 바뀔 수 있다).
    private void SourceChanged()
    {
        _brushes = null;
        _texts.Clear();
        _names.Clear();
        _announcedName = string.Empty;
        ClampCurrent();
        InvalidateMeasure();
        InvalidateArrange();
        InvalidateVisual();
        Dispatcher.UIThread.Post(RaiseNameChanged, DispatcherPriority.Background);
    }

    // ---- 그리기 --------------------------------------------------------------------------------------------------

    private sealed record GridBrushes(
        IBrush Surface, IBrush Fill, IBrush FillHover, IBrush Line, IBrush StrongLine, IBrush Ink, IBrush Sub,
        IBrush Saturday, IBrush Sunday, IBrush Highlight, IBrush Focus, IBrush Error, IBrush OnError, IBrush OnShift,
        IBrush OnShiftLight, IBrush White, Dictionary<string, IBrush> Shifts);

    private GridBrushes ResolveBrushes()
    {
        IBrush Find(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

        var shifts = new Dictionary<string, IBrush>();
        foreach (string code in ShiftCodes.AllShifts)
        {
            shifts[code] = Find(ShiftBrushes.Key(code), Avalonia.Media.Brushes.LightGray);
        }

        shifts[ShiftCodes.WantedOff] = Find(ShiftBrushes.Key(ShiftCodes.WantedOff), Avalonia.Media.Brushes.LightGray);

        return new GridBrushes(
            Find("SurfaceBrush", Avalonia.Media.Brushes.White),
            Find("FillBrush", Avalonia.Media.Brushes.LightGray),
            Find("FillHoverBrush", Avalonia.Media.Brushes.LightGray),
            Find("LineBrush", Avalonia.Media.Brushes.LightGray),
            Find("StrongLineBrush", Avalonia.Media.Brushes.Gray),
            Find("InkBrush", Avalonia.Media.Brushes.Black),
            Find("SubBrush", Avalonia.Media.Brushes.Gray),
            Find("SaturdayBrush", Avalonia.Media.Brushes.Blue),
            Find("SundayBrush", Avalonia.Media.Brushes.Red),
            Find("HoverHighlightBrush", Avalonia.Media.Brushes.LightBlue),
            Find("FocusBrush", Avalonia.Media.Brushes.Blue),
            Find("ErrorBrush", Avalonia.Media.Brushes.Red),
            Find("OnErrorBrush", Avalonia.Media.Brushes.White),
            Find("OnShiftBrush", Avalonia.Media.Brushes.Black),
            Find("OnShiftLightBrush", Avalonia.Media.Brushes.White),
            Avalonia.Media.Brushes.White,
            shifts);
    }

    private FormattedText Text(string text, double size, IBrush brush, bool bold = false)
    {
        var key = (text, size, bold, brush);
        if (!_texts.TryGetValue(key, out var formatted))
        {
            if (_texts.Count > 2000)
            {
                _texts.Clear();
            }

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

    // 글자는 장치 픽셀 경계에 놓아 흐려지지 않게 한다.
    private Point Snap(double x, double y) => new(Math.Round(x * _scale) / _scale, Math.Round(y * _scale) / _scale);

    private void Center(DrawingContext context, FormattedText text, Rect rect) =>
        context.DrawText(text, Snap(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));

    public override void Render(DrawingContext context)
    {
        var source = Source;
        double fullWidth = Bounds.Width * _scale;
        double fullHeight = Bounds.Height * _scale;
        if (source is null || fullWidth <= 0 || fullHeight <= 0)
        {
            return;
        }

        var b = _brushes ??= ResolveBrushes();
        var m = _metrics;
        int pitch = m.Pitch;
        int days = source.DayCount;
        int rows = source.RowCount;
        int label = m.LabelWidth;
        var bodyArea = new Rect(label, m.HeaderHeight, Math.Max(0, m.ViewportWidth - label), m.BodyHeight);
        var labelArea = new Rect(0, m.HeaderHeight, label, m.BodyHeight);

        context.DrawRectangle(b.Surface, null, new Rect(Bounds.Size));

        int firstRow = Math.Max(0, _offsetY / pitch);
        int lastRow = Math.Min(rows - 1, (_offsetY + m.BodyHeight) / pitch);
        int firstDay = Math.Max(1, _offsetX / pitch);
        int lastDay = Math.Min(days, (int)Math.Ceiling((_offsetX + bodyArea.Width) / pitch) + 1);
        int totalsX = m.TableWidth - m.TotalsWidth - _offsetX;

        int hoverRow = _hover.Kind is RegionKind.Cell or RegionKind.Name or RegionKind.Team ? _hover.Row : -1;
        int hoverDay = _hover.Kind is RegionKind.Cell or RegionKind.DayHeader or RegionKind.Footer ? _hover.Day : 0;
        bool ring = IsKeyboardFocusWithin && _focusRing && rows > 0 && _currentRow < rows;
        if (ring)
        {
            hoverRow = hoverRow >= 0 ? hoverRow : _currentRow;
            hoverDay = hoverDay > 0 ? hoverDay : _currentDay;
        }

        // 몸통: 줄, 칸, 합계
        using (context.PushClip(Dip(bodyArea.X, bodyArea.Y, bodyArea.Width, bodyArea.Height)))
        {
            DrawBody(context, source, b, firstRow, lastRow, firstDay, lastDay, totalsX, bodyArea);
            if (ring)
            {
                DrawFocusRing(context, b);
            }

            if (source.Spotlight is { } spot && spot.Row < rows && spot.Day <= days)
            {
                DrawSpotlight(context, b, spot.Row, spot.Day);
            }
        }

        // 왼쪽 고정: 팀과 이름
        using (context.PushClip(Dip(labelArea.X, labelArea.Y, labelArea.Width, labelArea.Height)))
        {
            DrawLabels(context, source, b, firstRow, lastRow, hoverRow);
        }

        DrawHeader(context, source, b, firstDay, lastDay, totalsX, hoverDay, fullWidth);
        DrawFooter(context, source, b, firstDay, lastDay, totalsX, fullWidth);
    }

    // 고른 칸의 테두리. 칸과 간격 안에만 그려 이웃 칸이나 고정된 부분을 덮지 않고, 칸의 색과 상관없이 보이도록 안쪽에 흰 선을 둔다.
    private void DrawFocusRing(DrawingContext context, GridBrushes b)
    {
        var m = _metrics;
        int blue = RosterGridLayout.Px(2, _scale);
        int white = RosterGridLayout.Px(1, _scale);
        int x = m.LabelWidth + (_currentDay - 1) * m.Pitch - _offsetX;
        int y = m.HeaderHeight + _currentRow * m.Pitch - _offsetY;
        int side = m.Cell + 2 * m.CellInset;

        Frame(context, b.Focus, x, y, side, blue);
        Frame(context, b.White, x + blue, y + blue, side - 2 * blue, white);
    }

    // 확인 필요 목록에서 고른 칸의 테두리: 포커스 표시보다 굵게 그려 구분한다.
    private void DrawSpotlight(DrawingContext context, GridBrushes b, int row, int day)
    {
        var m = _metrics;
        int x = m.LabelWidth + (day - 1) * m.Pitch - _offsetX;
        int y = m.HeaderHeight + row * m.Pitch - _offsetY;
        int side = m.Cell + 2 * m.CellInset;
        Frame(context, b.Focus, x, y, side, RosterGridLayout.Px(3, _scale));
    }

    private void Frame(DrawingContext context, IBrush brush, int x, int y, int side, int thickness)
    {
        context.DrawRectangle(brush, null, Dip(x, y, side, thickness));
        context.DrawRectangle(brush, null, Dip(x, y + side - thickness, side, thickness));
        context.DrawRectangle(brush, null, Dip(x, y + thickness, thickness, side - 2 * thickness));
        context.DrawRectangle(brush, null, Dip(x + side - thickness, y + thickness, thickness, side - 2 * thickness));
    }

    private void DrawBody(
        DrawingContext context, RosterGridSource source, GridBrushes b, int firstRow, int lastRow, int firstDay, int lastDay,
        int totalsX, Rect area)
    {
        var m = _metrics;
        int pitch = m.Pitch;
        int cell = m.Cell;
        int inset = m.CellInset;
        bool columnLines = source.CanToggle;
        var headers = source.TotalHeaders;
        double totalColumn = m.TotalsWidth / (double)headers.Count;

        for (int row = firstRow; row <= lastRow; row++)
        {
            int y = m.HeaderHeight + row * pitch - _offsetY;

            // 줄과 팀 경계
            context.DrawRectangle(b.Line, null, Dip(area.X, y + pitch - 1, area.Width, 1));
            if (row > 0 && source.Row(row).Team != source.Row(row - 1).Team)
            {
                context.DrawRectangle(b.StrongLine, null, Dip(area.X, y, area.Width, 1));
            }

            for (int day = firstDay; day <= lastDay; day++)
            {
                int x = m.LabelWidth + (day - 1) * pitch - _offsetX;
                var rect = Dip(x + inset, y + inset, cell, cell);
                if (columnLines)
                {
                    context.DrawRectangle(b.Line, null, Dip(x + pitch - 1, y, 1, pitch - 1));
                }

                string code = source.Code(row, day);
                if (code.Length == 0)
                {
                    if (_hover is { Kind: RegionKind.Cell } hover && hover.Row == row && hover.Day == day && columnLines)
                    {
                        context.DrawRectangle(b.FillHover, null, rect, 3, 3);
                    }

                    continue;
                }

                DrawShiftCell(context, source, b, rect, code, m.FontSize, source.HasWarning(row, day));
            }

            // 합계
            context.DrawRectangle(b.StrongLine, null, Dip(totalsX, y, 1, pitch - 1));
            for (int i = 0; i < headers.Count; i++)
            {
                var rect = Dip(totalsX + i * totalColumn, y, totalColumn, pitch - 1);
                int total = source.Total(row, i);
                if (total > 0 || source.ShowZeros)
                {
                    Center(context, Text(total.ToString(CultureInfo.CurrentCulture), 13, b.Ink), rect);
                }
            }
        }
    }

    private void DrawShiftCell(DrawingContext context, RosterGridSource source, GridBrushes b, Rect rect, string code, double fontSize, bool warning)
    {
        if (warning)
        {
            // 규칙 위반: 붉은 테두리와 흰 안쪽 고리. 칸의 색과 상관없이 같은 모양이다.
            context.DrawRectangle(b.Error, null, rect.Inflate(Math.Max(2, _metrics.Gap - 1) / _scale), 4, 4);
        }

        b.Shifts.TryGetValue(code, out var fill);
        context.DrawRectangle(fill ?? b.Fill, null, rect, 3, 3);
        if (warning)
        {
            double ring = RosterGridLayout.Px(2, _scale) / _scale;
            context.DrawRectangle(null, new Pen(b.White, ring), rect.Deflate(ring / 2), 2, 2);
        }

        bool light = source.PrefersLightText(code);
        bool off = code == ShiftCodes.Off;
        string text = off ? "/" : code;
        var brush = light ? b.OnShiftLight : off ? b.Sub : b.OnShift;
        bool bold = !off;
        Center(context, Text(text, fontSize, brush, bold), rect);
    }

    private void DrawLabels(DrawingContext context, RosterGridSource source, GridBrushes b, int firstRow, int lastRow, int hoverRow)
    {
        var m = _metrics;
        int pitch = m.Pitch;
        int groupStart = firstRow;

        // 팀 칸은 같은 팀의 줄을 하나로 묶는다.
        while (groupStart > 0 && source.Row(groupStart - 1).Team == source.Row(firstRow).Team)
        {
            groupStart--;
        }

        var area = new Rect(0, m.HeaderHeight, m.LabelWidth, m.BodyHeight);
        for (int start = groupStart; start <= lastRow && start < source.RowCount;)
        {
            string team = source.Row(start).Team;
            int end = start;
            while (end + 1 < source.RowCount && source.Row(end + 1).Team == team)
            {
                end++;
            }

            int top = m.HeaderHeight + start * pitch - _offsetY;
            int bottom = m.HeaderHeight + (end + 1) * pitch - _offsetY;
            context.DrawRectangle(b.Fill, null, Dip(0, top, m.TeamWidth, bottom - top));
            context.DrawRectangle(b.Line, null, Dip(m.TeamWidth - 1, top, 1, bottom - top));
            if (start > 0)
            {
                context.DrawRectangle(b.StrongLine, null, Dip(0, top, m.TeamWidth, 1));
            }

            DrawTeamName(context, b, team, new Rect(0, top, m.TeamWidth, bottom - top), area);
            start = end + 1;
        }

        for (int row = firstRow; row <= lastRow; row++)
        {
            int y = m.HeaderHeight + row * pitch - _offsetY;
            context.DrawRectangle(row == hoverRow ? b.Highlight : b.Surface, null, Dip(m.TeamWidth, y, m.NameWidth, pitch));
            context.DrawRectangle(b.Line, null, Dip(m.TeamWidth, y + pitch - 1, m.NameWidth, 1));
            if (row > 0 && source.Row(row).Team != source.Row(row - 1).Team)
            {
                context.DrawRectangle(b.StrongLine, null, Dip(m.TeamWidth, y, m.NameWidth, 1));
            }

            context.DrawRectangle(b.StrongLine, null, Dip(m.LabelWidth - 1, y, 1, pitch));

            var text = NameText(source.Row(row), b);
            var nameBox = Dip(m.TeamWidth, y, m.NameWidth, pitch - 1);
            context.DrawText(text, Snap(nameBox.X + 8, nameBox.Y + (nameBox.Height - text.Height) / 2));
        }
    }

    // 팀 이름은 보이는 부분의 가운데에 글자를 한 줄에 하나씩 쌓는다. 앞 4글자만 쓴다. 영역은 장치 픽셀이다.
    private void DrawTeamName(DrawingContext context, GridBrushes b, string team, Rect group, Rect area)
    {
        var visible = group.Intersect(area);
        if (visible.Height < 10 * _scale)
        {
            return;
        }

        var chars = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(team);
        while (enumerator.MoveNext() && chars.Count < 4)
        {
            chars.Add((string)enumerator.Current);
        }

        double lineHeight = 17 * _scale;
        int fit = Math.Min(chars.Count, Math.Max(1, (int)(visible.Height / lineHeight)));
        double top = visible.Y + (visible.Height - fit * lineHeight) / 2;
        for (int i = 0; i < fit; i++)
        {
            Center(context, Text(chars[i], 13, b.Ink, bold: true), Dip(0, top + i * lineHeight, group.Width - 1, lineHeight));
        }
    }

    private FormattedText NameText(GridRowLabel row, GridBrushes b)
    {
        if (!_names.TryGetValue((row.Name, row.Role), out var text))
        {
            string content = row.Role.Length == 0 ? row.Name : $"{row.Name}  {row.Role}";
            text = new FormattedText(
                content,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this)),
                13,
                b.Ink)
            {
                MaxTextWidth = _metrics.ToDip(_metrics.NameWidth) - 12,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };

            if (row.Role.Length > 0)
            {
                text.SetFontSize(11, row.Name.Length + 2, row.Role.Length);
                text.SetForegroundBrush(b.Sub, row.Name.Length + 2, row.Role.Length);
            }

            _names[(row.Name, row.Role)] = text;
        }

        return text;
    }

    private void DrawHeader(DrawingContext context, RosterGridSource source, GridBrushes b, int firstDay, int lastDay, int totalsX, int hoverDay, double fullWidth)
    {
        var m = _metrics;
        int pitch = m.Pitch;
        int label = m.LabelWidth;
        int height = m.HeaderHeight;

        context.DrawRectangle(b.Fill, null, Dip(0, 0, fullWidth, height));
        context.DrawRectangle(b.StrongLine, null, Dip(0, height - 1, fullWidth, 1));

        using (context.PushClip(Dip(label, 0, Math.Max(0, m.ViewportWidth - label), height)))
        {
            for (int day = firstDay; day <= lastDay; day++)
            {
                int x = label + (day - 1) * pitch - _offsetX;
                var rect = Dip(x, 0, pitch, height - 1);
                if (day == hoverDay)
                {
                    context.DrawRectangle(b.Highlight, null, rect);
                }

                var weekday = new DateTime(source.Year, source.Month, day).DayOfWeek;
                var brush = weekday == DayOfWeek.Sunday ? b.Sunday : weekday == DayOfWeek.Saturday ? b.Saturday : b.Ink;
                var small = weekday == DayOfWeek.Sunday ? b.Sunday : weekday == DayOfWeek.Saturday ? b.Saturday : b.Sub;
                var number = Text(day.ToString(CultureInfo.CurrentCulture), 13, brush);
                var name = Text(Weekdays[(int)weekday], 11, small);
                double top = rect.Y + (rect.Height - number.Height - name.Height) / 2;
                context.DrawText(number, Snap(rect.X + (rect.Width - number.Width) / 2, top));
                context.DrawText(name, Snap(rect.X + (rect.Width - name.Width) / 2, top + number.Height));
            }

            DrawTotalHeaders(context, source, b, totalsX, height);
        }

        context.DrawRectangle(b.Fill, null, Dip(0, 0, label, height - 1));
        context.DrawRectangle(b.StrongLine, null, Dip(label - 1, 0, 1, height));
        Center(context, Text("이름", 13, b.Ink), Dip(0, 0, label - 1, height - 1));
    }

    private static readonly string[] Weekdays = ["일", "월", "화", "수", "목", "금", "토"];

    private void DrawTotalHeaders(DrawingContext context, RosterGridSource source, GridBrushes b, int totalsX, int height)
    {
        var headers = source.TotalHeaders;
        double column = _metrics.TotalsWidth / (double)headers.Count;
        double chipHeight = 28 * _scale;
        double chipInset = 2 * _scale;
        context.DrawRectangle(b.StrongLine, null, Dip(totalsX, 0, 1, height));
        for (int i = 0; i < headers.Count; i++)
        {
            var rect = Dip(totalsX + i * column, 0, column, height - 1);
            if (headers[i].ShiftCode is { } code)
            {
                var chip = Dip(totalsX + i * column + chipInset, Math.Round((height - chipHeight) / 2), column - 2 * chipInset, chipHeight);
                b.Shifts.TryGetValue(code, out var fill);
                context.DrawRectangle(fill ?? b.Fill, null, chip, 3, 3);
                var ink = source.PrefersLightText(code) ? b.OnShiftLight : b.OnShift;
                Center(context, Text(headers[i].Text, 13, ink, bold: true), chip);
            }
            else
            {
                Center(context, Text(headers[i].Text, 13, b.Ink), rect);
            }
        }
    }

    private void DrawFooter(DrawingContext context, RosterGridSource source, GridBrushes b, int firstDay, int lastDay, int totalsX, double fullWidth)
    {
        var m = _metrics;
        int pitch = m.Pitch;
        int label = m.LabelWidth;
        int top = m.FooterTop;

        context.DrawRectangle(b.Fill, null, Dip(0, top, fullWidth, m.FooterHeight));
        context.DrawRectangle(b.StrongLine, null, Dip(0, top, fullWidth, 1));

        using (context.PushClip(Dip(label, top, Math.Max(0, m.ViewportWidth - label), m.FooterHeight)))
        {
            int hovered = _hover.Kind is RegionKind.Cell or RegionKind.DayHeader or RegionKind.Footer ? _hover.Day : 0;
            for (int day = firstDay; day <= lastDay; day++)
            {
                int x = label + (day - 1) * pitch - _offsetX;
                var rect = Dip(x, top + 1, pitch, m.FooterHeight - 1);
                bool low = source.FooterLow(day);
                if (low)
                {
                    context.DrawRectangle(b.Error, null, rect);
                }
                else if (day == hovered)
                {
                    context.DrawRectangle(b.Highlight, null, rect);
                }

                int value = source.Footer(day);
                if (value > 0 || source.ShowZeros)
                {
                    Center(context, Text(value.ToString(CultureInfo.CurrentCulture), 13, low ? b.OnError : b.Ink, bold: low), rect);
                }
            }

            context.DrawRectangle(b.StrongLine, null, Dip(totalsX, top, 1, m.FooterHeight));
        }

        var corner = Dip(0, top + 1, label - 1, m.FooterHeight - 1);
        context.DrawRectangle(b.Fill, null, corner);
        context.DrawRectangle(b.StrongLine, null, Dip(label - 1, top, 1, m.FooterHeight));
        Center(context, Text(source.FooterLabel, 13, b.Ink), corner);
    }
}
