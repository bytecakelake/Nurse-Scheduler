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
    private const double ScrollBarThickness = 10;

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
    private GridMetrics _metrics;
    private GridBrushes? _brushes;
    private double _offsetX;
    private double _offsetY;
    private int _currentRow;
    private int _currentDay = 1;
    private bool _focusRing;
    private bool _syncingBars;
    private Region _hover;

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

    /// <summary>지금 크기 계산 결과. 시험과 화면 검사가 칸의 위치를 확인하는 데 쓴다.</summary>
    internal GridMetrics Metrics => _metrics;

    internal double OffsetX => _offsetX;
    internal double OffsetY => _offsetY;

    internal int CurrentRow => _currentRow;
    internal int CurrentDay => _currentDay;

    /// <summary>칸의 화면 위치(격자 기준). 가려졌으면 그대로 두고 호출한 쪽이 판단한다.</summary>
    internal Rect CellRect(int row, int day)
    {
        double x = RosterGridLayout.LabelWidth + (day - 1) * _metrics.Pitch - _offsetX + 1;
        double y = RosterGridLayout.HeaderHeight + row * _metrics.Pitch - _offsetY + 1;
        return new Rect(x, y, _metrics.Cell, _metrics.Cell);
    }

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
        var source = Source;
        int days = source?.DayCount ?? 31;
        int rows = source?.RowCount ?? 0;
        double closed = ClosedWidth > 0 ? ClosedWidth : finalSize.Width;
        _metrics = RosterGridLayout.Measure(closed, finalSize.Width, finalSize.Height, days, rows, Density);

        _offsetX = Math.Clamp(_offsetX, 0, _metrics.MaxScrollX);
        _offsetY = Math.Clamp(_offsetY, 0, _metrics.MaxScrollY);

        SyncBars(finalSize);
        PlaceHints(finalSize);
        _overlay.Arrange(new Rect(finalSize));
        UpdateHints(finalSize);
        return finalSize;
    }

    private static void Place(Control control, double x, double y, double width, double height)
    {
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        control.Width = width;
        control.Height = height;
    }

    private void SyncBars(Size size)
    {
        _syncingBars = true;
        bool horizontal = _metrics.MaxScrollX > 0;
        bool vertical = _metrics.MaxScrollY > 0;

        _horizontalBar.IsVisible = horizontal;
        _horizontalBar.Maximum = _metrics.MaxScrollX;
        _horizontalBar.ViewportSize = size.Width;
        _horizontalBar.LargeChange = size.Width - RosterGridLayout.LabelWidth;
        _horizontalBar.SmallChange = _metrics.Pitch;
        _horizontalBar.Value = _offsetX;
        Place(_horizontalBar, 0, Math.Max(0, size.Height - ScrollBarThickness), Math.Max(0, size.Width - (vertical ? ScrollBarThickness : 0)), ScrollBarThickness);

        double bodyHeight = Math.Max(0, size.Height - RosterGridLayout.HeaderHeight - RosterGridLayout.FooterHeight);
        _verticalBar.IsVisible = vertical;
        _verticalBar.Maximum = _metrics.MaxScrollY;
        _verticalBar.ViewportSize = bodyHeight;
        _verticalBar.LargeChange = bodyHeight;
        _verticalBar.SmallChange = _metrics.Pitch;
        _verticalBar.Value = _offsetY;
        Place(_verticalBar, Math.Max(0, size.Width - ScrollBarThickness), RosterGridLayout.HeaderHeight, ScrollBarThickness, bodyHeight);
        _syncingBars = false;
    }

    private void PlaceHints(Size size)
    {
        double width = Math.Max(RosterGridLayout.HintButtonMinWidth, _metrics.Pitch);
        Place(_hintBefore, RosterGridLayout.LabelWidth, 0, width, RosterGridLayout.HeaderHeight);
        Place(_hintAfter, Math.Max(0, size.Width - width - (_metrics.MaxScrollY > 0 ? ScrollBarThickness : 0)), 0, width, RosterGridLayout.HeaderHeight);
        Place(_hintBelow, 46, 7, double.NaN, 28);
    }

    private void UpdateHints() => UpdateHints(Bounds.Size);

    private void UpdateHints(Size viewport)
    {
        var source = Source;
        var hints = source is null
            ? default
            : RosterGridLayout.Hints(_metrics, _offsetX, _offsetY, viewport.Width, viewport.Height, source.DayCount, source.RowCount);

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

        double page = Bounds.Width - RosterGridLayout.LabelWidth - 2 * Math.Max(RosterGridLayout.HintButtonMinWidth, _metrics.Pitch);
        switch (kind)
        {
            case HintKind.Before:
                ScrollTo(_offsetX - page, _offsetY);
                break;
            case HintKind.After:
                ScrollTo(_offsetX + page, _offsetY);
                break;
            default:
                ScrollTo(_offsetX, _offsetY + Bounds.Height - 78);
                break;
        }

        Focus();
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
            ScrollTo(value, _offsetY);
        }
        else
        {
            ScrollTo(_offsetX, value);
        }
    }

    /// <summary>스크롤 위치를 옮긴다. 범위를 넘으면 맞추고 정수 픽셀로 둔다.</summary>
    internal void ScrollTo(double x, double y)
    {
        x = Math.Round(Math.Clamp(x, 0, _metrics.MaxScrollX));
        y = Math.Round(Math.Clamp(y, 0, _metrics.MaxScrollY));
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
        InvalidateVisual();
    }

    /// <summary>고른 칸이 보이게 가장 가까운 만큼만 옮긴다. 이름과 머리글, 일별 인원에 가려지지 않는다.</summary>
    internal void ScrollCellIntoView(int row, int day)
    {
        double left = RosterGridLayout.LabelWidth + (day - 1) * _metrics.Pitch;
        double top = RosterGridLayout.HeaderHeight + row * _metrics.Pitch;
        double x = _offsetX;
        double y = _offsetY;

        if (left - x < RosterGridLayout.LabelWidth + 2)
        {
            x = left - RosterGridLayout.LabelWidth - 2;
        }
        else if (left + _metrics.Pitch - x > Bounds.Width)
        {
            x = left + _metrics.Pitch - Bounds.Width;
        }

        if (top - y < RosterGridLayout.HeaderHeight + 2)
        {
            y = top - RosterGridLayout.HeaderHeight - 2;
        }
        else if (top + _metrics.Pitch - y > Bounds.Height - RosterGridLayout.FooterHeight - 2)
        {
            y = top + _metrics.Pitch - Bounds.Height + RosterGridLayout.FooterHeight + 2;
        }

        ScrollTo(x, y);
    }

    /// <summary>고른 칸을 보이는 영역의 가운데로 옮긴다(목록에서 칸을 골랐을 때).</summary>
    internal void ScrollCellToCenter(int row, int day)
    {
        double bodyWidth = Bounds.Width - RosterGridLayout.LabelWidth;
        double bodyHeight = Bounds.Height - RosterGridLayout.HeaderHeight - RosterGridLayout.FooterHeight;
        double left = (day - 1) * _metrics.Pitch;
        double top = row * _metrics.Pitch;
        ScrollTo(left + _metrics.Pitch / 2.0 - bodyWidth / 2, top + _metrics.Pitch / 2.0 - bodyHeight / 2);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double dx = e.Delta.X * WheelStep;
        double dy = e.Delta.Y * WheelStep;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _metrics.MaxScrollY == 0)
        {
            dx += dy;
            dy = 0;
        }

        double beforeX = _offsetX;
        double beforeY = _offsetY;
        ScrollTo(_offsetX - dx, _offsetY - dy);
        e.Handled = beforeX != _offsetX || beforeY != _offsetY;
    }

    // ---- 입력 ----------------------------------------------------------------------------------------------------

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SetHover(HitTest(e.GetPosition(this)));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(default);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not (RosterGrid or null))
        {
            return;
        }

        _focusRing = false;
        Focus();
        var hit = HitTest(e.GetPosition(this));
        if (hit.Kind == RegionKind.Cell)
        {
            SetCurrent(hit.Row, hit.Day);
            ActivateCurrent();
            e.Handled = true;
        }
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
        SetCurrent(row, day);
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

    private void SetCurrent(int row, int day)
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
        ScrollCellIntoView(_currentRow, _currentDay);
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
            // 키보드로 들어오면 포커스 표시를 보이고, 마우스로 누르면 보이지 않는다.
            _focusRing = e.NavigationMethod is not NavigationMethod.Pointer;
            ClampCurrent();
            ScrollCellIntoView(_currentRow, _currentDay);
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

    private enum RegionKind
    {
        None,
        Cell,
        Name,
        Team,
        DayHeader,
        Footer,
    }

    private readonly record struct Region(RegionKind Kind, int Row, int Day);

    private Region HitTest(Point point)
    {
        var source = Source;
        if (source is null)
        {
            return default;
        }

        double footerTop = Bounds.Height - RosterGridLayout.FooterHeight;
        bool inLabel = point.X < RosterGridLayout.LabelWidth;
        int day = DayAt(point.X);

        if (point.Y < RosterGridLayout.HeaderHeight)
        {
            return !inLabel && day > 0 ? new Region(RegionKind.DayHeader, -1, day) : default;
        }

        if (point.Y >= footerTop)
        {
            return !inLabel && day > 0 ? new Region(RegionKind.Footer, -1, day) : default;
        }

        int row = (int)Math.Floor((point.Y - RosterGridLayout.HeaderHeight + _offsetY) / _metrics.Pitch);
        if (row < 0 || row >= source.RowCount)
        {
            return default;
        }

        if (inLabel)
        {
            return new Region(point.X < RosterGridLayout.TeamWidth ? RegionKind.Team : RegionKind.Name, row, 0);
        }

        return day > 0 ? new Region(RegionKind.Cell, row, day) : default;
    }

    // 날짜 열 안의 x 좌표가 가리키는 날짜. 날짜 열 밖이면 0이다.
    private int DayAt(double x)
    {
        var source = Source;
        if (source is null || x < RosterGridLayout.LabelWidth)
        {
            return 0;
        }

        int day = (int)Math.Floor((x - RosterGridLayout.LabelWidth + _offsetX) / _metrics.Pitch) + 1;
        return day >= 1 && day <= source.DayCount ? day : 0;
    }

    private void SetHover(Region region)
    {
        if (region == _hover)
        {
            return;
        }

        _hover = region;
        InvalidateVisual();
        ToolTip.SetTip(this, TipFor(region));
    }

    private string? TipFor(Region region)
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

    internal string CurrentCellName()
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
        else if (change.Property == ClosedWidthProperty || change.Property == DensityProperty)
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
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachSource();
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
        }
    }

    private void DetachSource()
    {
        if (_attachedSource is not null)
        {
            _attachedSource.Changed -= SourceChanged;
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

    private static void Center(DrawingContext context, FormattedText text, Rect rect)
    {
        context.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));
    }

    public override void Render(DrawingContext context)
    {
        var source = Source;
        double width = Bounds.Width;
        double height = Bounds.Height;
        if (source is null || width <= 0 || height <= 0)
        {
            return;
        }

        var b = _brushes ??= ResolveBrushes();
        int pitch = _metrics.Pitch;
        int days = source.DayCount;
        int rows = source.RowCount;
        double bodyTop = RosterGridLayout.HeaderHeight;
        double bodyBottom = height - RosterGridLayout.FooterHeight;
        double label = RosterGridLayout.LabelWidth;
        var bodyArea = new Rect(label, bodyTop, Math.Max(0, width - label), Math.Max(0, bodyBottom - bodyTop));
        var labelArea = new Rect(0, bodyTop, label, bodyArea.Height);

        context.DrawRectangle(b.Surface, null, new Rect(0, 0, width, height));

        int firstRow = Math.Max(0, (int)Math.Floor(_offsetY / pitch));
        int lastRow = Math.Min(rows - 1, (int)Math.Floor((_offsetY + bodyArea.Height) / pitch));
        int firstDay = Math.Max(1, (int)Math.Floor(_offsetX / pitch));
        int lastDay = Math.Min(days, (int)Math.Ceiling((_offsetX + bodyArea.Width) / pitch) + 1);
        double totalsX = _metrics.TableWidth - _metrics.TotalsWidth - _offsetX;

        int hoverRow = _hover.Kind is RegionKind.Cell or RegionKind.Name or RegionKind.Team ? _hover.Row : -1;
        int hoverDay = _hover.Kind is RegionKind.Cell or RegionKind.DayHeader or RegionKind.Footer ? _hover.Day : 0;
        if (IsKeyboardFocusWithin && _focusRing && source.RowCount > 0)
        {
            hoverRow = hoverRow >= 0 ? hoverRow : _currentRow;
            hoverDay = hoverDay > 0 ? hoverDay : _currentDay;
        }

        // 몸통: 줄, 칸, 합계
        using (context.PushClip(bodyArea))
        {
            DrawBody(context, source, b, firstRow, lastRow, firstDay, lastDay, totalsX, bodyArea);
        }

        // 왼쪽 고정: 팀과 이름
        using (context.PushClip(labelArea))
        {
            DrawLabels(context, source, b, firstRow, lastRow, hoverRow, labelArea);
        }

        DrawHeader(context, source, b, firstDay, lastDay, totalsX, hoverDay, width);
        DrawFooter(context, source, b, firstDay, lastDay, totalsX, width, height);

        if (IsKeyboardFocusWithin && _focusRing && rows > 0 && _currentRow < rows)
        {
            using (context.PushClip(new Rect(0, bodyTop, width, bodyArea.Height)))
            {
                var ring = CellRect(_currentRow, _currentDay).Inflate(2.5);
                context.DrawRectangle(null, new Pen(b.Focus, 3), ring, 3, 3);
            }
        }
    }

    private void DrawBody(
        DrawingContext context, RosterGridSource source, GridBrushes b, int firstRow, int lastRow, int firstDay, int lastDay,
        double totalsX, Rect area)
    {
        int pitch = _metrics.Pitch;
        int cell = _metrics.Cell;
        double fontSize = _metrics.FontSize;
        double tableLeft = -_offsetX;
        bool columnLines = source.CanToggle;
        var headers = source.TotalHeaders;
        double totalColumn = _metrics.TotalsWidth / (double)headers.Count;

        for (int row = firstRow; row <= lastRow; row++)
        {
            double y = RosterGridLayout.HeaderHeight + row * pitch - _offsetY;

            // 줄과 팀 경계
            context.DrawRectangle(b.Line, null, new Rect(area.X, y + pitch - 1, area.Width, 1));
            if (row > 0 && source.Row(row).Team != source.Row(row - 1).Team)
            {
                context.DrawRectangle(b.StrongLine, null, new Rect(area.X, y, area.Width, 1));
            }

            for (int day = firstDay; day <= lastDay; day++)
            {
                double x = RosterGridLayout.LabelWidth + (day - 1) * pitch + tableLeft;
                var rect = new Rect(x + 1, y + 1, cell, cell);
                if (columnLines)
                {
                    context.DrawRectangle(b.Line, null, new Rect(x + pitch - 1, y, 1, pitch - 1));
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

                DrawShiftCell(context, source, b, rect, code, fontSize, source.HasWarning(row, day));
            }

            // 합계
            double totalsLeft = totalsX;
            context.DrawRectangle(b.StrongLine, null, new Rect(totalsLeft, y, 1, pitch - 1));
            for (int i = 0; i < headers.Count; i++)
            {
                var rect = new Rect(totalsLeft + i * totalColumn, y, totalColumn, pitch - 1);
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
            context.DrawRectangle(b.Error, null, rect.Inflate(2), 4, 4);
        }

        b.Shifts.TryGetValue(code, out var fill);
        context.DrawRectangle(fill ?? b.Fill, null, rect, 3, 3);
        if (warning)
        {
            context.DrawRectangle(null, new Pen(b.White, 2), rect.Deflate(1), 2, 2);
        }

        bool light = source.PrefersLightText(code);
        bool off = code == ShiftCodes.Off;
        string text = off ? "/" : code;
        var brush = light ? b.OnShiftLight : off ? b.Sub : b.OnShift;
        bool bold = !off;
        Center(context, Text(text, fontSize, brush, bold), rect);
    }

    private void DrawLabels(DrawingContext context, RosterGridSource source, GridBrushes b, int firstRow, int lastRow, int hoverRow, Rect area)
    {
        int pitch = _metrics.Pitch;
        int groupStart = firstRow;

        // 팀 칸은 같은 팀의 줄을 하나로 묶는다.
        while (groupStart > 0 && source.Row(groupStart - 1).Team == source.Row(firstRow).Team)
        {
            groupStart--;
        }

        for (int start = groupStart; start <= lastRow && start < source.RowCount;)
        {
            string team = source.Row(start).Team;
            int end = start;
            while (end + 1 < source.RowCount && source.Row(end + 1).Team == team)
            {
                end++;
            }

            double top = RosterGridLayout.HeaderHeight + start * pitch - _offsetY;
            double bottom = RosterGridLayout.HeaderHeight + (end + 1) * pitch - _offsetY;
            var group = new Rect(0, top, RosterGridLayout.TeamWidth, bottom - top);
            context.DrawRectangle(b.Fill, null, group);
            context.DrawRectangle(b.Line, null, new Rect(RosterGridLayout.TeamWidth - 1, top, 1, bottom - top));
            if (start > 0)
            {
                context.DrawRectangle(b.StrongLine, null, new Rect(0, top, RosterGridLayout.TeamWidth, 1));
            }

            DrawTeamName(context, b, team, group, area);
            start = end + 1;
        }

        for (int row = firstRow; row <= lastRow; row++)
        {
            double y = RosterGridLayout.HeaderHeight + row * pitch - _offsetY;
            var name = new Rect(RosterGridLayout.TeamWidth, y, RosterGridLayout.NameWidth, pitch);
            context.DrawRectangle(row == hoverRow ? b.Highlight : b.Surface, null, name);
            context.DrawRectangle(b.Line, null, new Rect(name.X, y + pitch - 1, name.Width, 1));
            if (row > 0 && source.Row(row).Team != source.Row(row - 1).Team)
            {
                context.DrawRectangle(b.StrongLine, null, new Rect(name.X, y, name.Width, 1));
            }

            context.DrawRectangle(b.StrongLine, null, new Rect(RosterGridLayout.LabelWidth - 1, y, 1, pitch));

            var text = NameText(source.Row(row), b);
            context.DrawText(text, new Point(name.X + 8, y + (pitch - 1 - text.Height) / 2));
        }
    }

    private void DrawTeamName(DrawingContext context, GridBrushes b, string team, Rect group, Rect area)
    {
        // 보이는 부분의 가운데에 글자를 한 줄에 하나씩 쌓는다. 앞 4글자만 쓴다.
        var visible = group.Intersect(area);
        if (visible.Height < 10)
        {
            return;
        }

        var chars = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(team);
        while (enumerator.MoveNext() && chars.Count < 4)
        {
            chars.Add((string)enumerator.Current);
        }

        const double lineHeight = 17;
        int fit = Math.Min(chars.Count, Math.Max(1, (int)(visible.Height / lineHeight)));
        double top = visible.Y + (visible.Height - fit * lineHeight) / 2;
        for (int i = 0; i < fit; i++)
        {
            Center(context, Text(chars[i], 13, b.Ink, bold: true), new Rect(0, top + i * lineHeight, group.Width - 1, lineHeight));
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
                MaxTextWidth = RosterGridLayout.NameWidth - 12,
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

    private void DrawHeader(DrawingContext context, RosterGridSource source, GridBrushes b, int firstDay, int lastDay, double totalsX, int hoverDay, double width)
    {
        int pitch = _metrics.Pitch;
        double label = RosterGridLayout.LabelWidth;
        double height = RosterGridLayout.HeaderHeight;
        var area = new Rect(label, 0, Math.Max(0, width - label), height);

        context.DrawRectangle(b.Fill, null, new Rect(0, 0, width, height));
        context.DrawRectangle(b.StrongLine, null, new Rect(0, height - 1, width, 1));

        using (context.PushClip(area))
        {
            for (int day = firstDay; day <= lastDay; day++)
            {
                double x = label + (day - 1) * pitch - _offsetX;
                var rect = new Rect(x, 0, pitch, height - 1);
                if (day == hoverDay)
                {
                    context.DrawRectangle(b.Highlight, null, rect);
                }

                var weekday = new DateTime(source.Year, source.Month, day).DayOfWeek;
                var brush = weekday == DayOfWeek.Sunday ? b.Sunday : weekday == DayOfWeek.Saturday ? b.Saturday : b.Ink;
                var small = weekday == DayOfWeek.Sunday ? b.Sunday : weekday == DayOfWeek.Saturday ? b.Saturday : b.Sub;
                var number = Text(day.ToString(CultureInfo.CurrentCulture), 13, brush);
                var name = Text(Weekdays[(int)weekday], 11, small);
                double top = (height - 1 - number.Height - name.Height) / 2;
                context.DrawText(number, new Point(rect.X + (rect.Width - number.Width) / 2, top));
                context.DrawText(name, new Point(rect.X + (rect.Width - name.Width) / 2, top + number.Height));
            }

            DrawTotalHeaders(context, source, b, totalsX, height);
        }

        var corner = new Rect(0, 0, label, height - 1);
        context.DrawRectangle(b.Fill, null, corner);
        context.DrawRectangle(b.StrongLine, null, new Rect(label - 1, 0, 1, height));
        Center(context, Text("이름", 13, b.Ink), new Rect(0, 0, label - 1, height - 1));
    }

    private static readonly string[] Weekdays = ["일", "월", "화", "수", "목", "금", "토"];

    private void DrawTotalHeaders(DrawingContext context, RosterGridSource source, GridBrushes b, double totalsX, double height)
    {
        var headers = source.TotalHeaders;
        double column = _metrics.TotalsWidth / (double)headers.Count;
        context.DrawRectangle(b.StrongLine, null, new Rect(totalsX, 0, 1, height));
        for (int i = 0; i < headers.Count; i++)
        {
            var rect = new Rect(totalsX + i * column, 0, column, height - 1);
            if (headers[i].ShiftCode is { } code)
            {
                var chip = new Rect(rect.X + 2, (height - 28) / 2, rect.Width - 4, 28);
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

    private void DrawFooter(DrawingContext context, RosterGridSource source, GridBrushes b, int firstDay, int lastDay, double totalsX, double width, double height)
    {
        int pitch = _metrics.Pitch;
        double label = RosterGridLayout.LabelWidth;
        double top = height - RosterGridLayout.FooterHeight;
        var area = new Rect(label, top, Math.Max(0, width - label), RosterGridLayout.FooterHeight);

        context.DrawRectangle(b.Fill, null, new Rect(0, top, width, RosterGridLayout.FooterHeight));
        context.DrawRectangle(b.StrongLine, null, new Rect(0, top, width, 1));

        using (context.PushClip(area))
        {
            for (int day = firstDay; day <= lastDay; day++)
            {
                double x = label + (day - 1) * pitch - _offsetX;
                var rect = new Rect(x, top + 1, pitch, RosterGridLayout.FooterHeight - 1);
                bool low = source.FooterLow(day);
                if (low)
                {
                    context.DrawRectangle(b.Error, null, rect);
                }
                else if (day == (_hover.Kind is RegionKind.Cell or RegionKind.DayHeader or RegionKind.Footer ? _hover.Day : 0))
                {
                    context.DrawRectangle(b.Highlight, null, rect);
                }

                int value = source.Footer(day);
                if (value > 0 || source.ShowZeros)
                {
                    Center(context, Text(value.ToString(CultureInfo.CurrentCulture), 13, low ? b.OnError : b.Ink, bold: low), rect);
                }
            }

            context.DrawRectangle(b.StrongLine, null, new Rect(totalsX, top, 1, RosterGridLayout.FooterHeight));
        }

        var corner = new Rect(0, top + 1, label - 1, RosterGridLayout.FooterHeight - 1);
        context.DrawRectangle(b.Fill, null, corner);
        context.DrawRectangle(b.StrongLine, null, new Rect(label - 1, top, 1, RosterGridLayout.FooterHeight));
        Center(context, Text(source.FooterLabel, 13, b.Ink), corner);
    }
}
