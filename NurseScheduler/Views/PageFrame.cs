using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace NurseScheduler.Views;

/// <summary>
/// 근무표, 희망 휴무, 직원, 설정이 같이 쓰는 쪽 틀. 위에 버튼 줄, 아래에 내용이 있고,
/// 옆 창은 오른쪽 12칸 중 3칸에서 버튼 줄과 같은 높이에서 시작해 같은 곳에서 끝난다.
/// </summary>
public sealed class PageFrame : ContentControl
{
    public static readonly StyledProperty<object?> ButtonRowProperty =
        AvaloniaProperty.Register<PageFrame, object?>(nameof(ButtonRow));

    public static readonly StyledProperty<object?> SidePanelProperty =
        AvaloniaProperty.Register<PageFrame, object?>(nameof(SidePanel));

    public static readonly StyledProperty<bool> IsSidePanelOpenProperty =
        AvaloniaProperty.Register<PageFrame, bool>(nameof(IsSidePanelOpen));

    private Grid? _root;

    public object? ButtonRow
    {
        get => GetValue(ButtonRowProperty);
        set => SetValue(ButtonRowProperty, value);
    }

    public object? SidePanel
    {
        get => GetValue(SidePanelProperty);
        set => SetValue(SidePanelProperty, value);
    }

    public bool IsSidePanelOpen
    {
        get => GetValue(IsSidePanelOpenProperty);
        set => SetValue(IsSidePanelOpenProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(PageFrame);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _root = e.NameScope.Find<Grid>("PART_Root");
        UpdateColumns();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSidePanelOpenProperty)
        {
            UpdateColumns();
        }
    }

    // 옆 창을 열면 내용 9칸, 옆 창 3칸으로 나눈다. 닫으면 내용이 12칸을 모두 쓴다.
    private void UpdateColumns()
    {
        if (_root is null)
        {
            return;
        }

        _root.ColumnDefinitions.Clear();
        _root.ColumnDefinitions.Add(new ColumnDefinition(IsSidePanelOpen ? 9 : 1, GridUnitType.Star));
        _root.ColumnDefinitions.Add(new ColumnDefinition(IsSidePanelOpen ? 3 : 0, GridUnitType.Star));
    }
}
