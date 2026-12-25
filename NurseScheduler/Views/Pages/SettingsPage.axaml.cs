using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();

        // 입력칸은 포커스를 잃거나 Enter를 누를 때 반영한다. 색 고르기는 Esc로 닫는다.
        AddHandler(KeyDownEvent, PageKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, EntryLostFocus);

        // 다른 화면으로 옮기면 열려 있던 색 고르기를 닫는다(올바른 입력은 반영한다).
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !IsVisible && DataContext is SettingsPageViewModel page)
            {
                page.Colors.CloseAll();
            }
        };
    }

    private static void PageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is TextBox { DataContext: SettingEntryViewModel entry })
        {
            entry.Commit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ColorRowOf(e.Source) is { IsOpen: true } row)
        {
            row.Cancel();
            e.Handled = true;
        }
    }

    private static void EntryLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: SettingEntryViewModel entry })
        {
            entry.Commit();
        }
    }

    // 색 고르기 안에서 일어난 입력이 어느 색의 것인지 찾는다. 팝업의 내용은 팝업의 논리 부모를 따라 올라간다.
    private static ShiftColorRowViewModel? ColorRowOf(object? source)
    {
        for (var element = source as Avalonia.StyledElement; element is not null; element = element.Parent)
        {
            if (element.DataContext is ShiftColorRowViewModel row)
            {
                return row;
            }
        }

        return null;
    }

    // 색 고르기가 열리면 포커스를 안으로 옮긴다. 키보드로 열었을 때만 포커스 표시를 보인다.
    private static void ColorPickerOpened(object? sender, System.EventArgs e)
    {
        if (sender is not Popup { Child: { } child } popup)
        {
            return;
        }

        // 위쪽 메뉴는 팝업을 닫는 누름이 곧바로 메뉴 동작이 되게 한다. 색 단추까지 통과시키면 닫은 팝업이 다시 열린다.
        if (TopLevel.GetTopLevel(popup) is { } top)
        {
            popup.OverlayInputPassThroughElement = top.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("top-bar"));
        }

        var method = popup.PlacementTarget is { } target && target.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var button in child.GetVisualDescendants())
            {
                if (button is Button { Focusable: true } first)
                {
                    first.Focus(method);
                    return;
                }
            }
        });
    }

    // 닫히면 포커스를 색 버튼으로 돌려준다. 다른 곳을 눌러 닫았으면 그 곳의 포커스를 뺏지 않는다.
    private static void ColorPickerClosed(object? sender, System.EventArgs e)
    {
        if (sender is not Popup { PlacementTarget: { } target, Child: { } child } popup)
        {
            return;
        }

        var focused = TopLevel.GetTopLevel(target)?.FocusManager?.GetFocusedElement() as Avalonia.Visual;
        if (focused is null || child.IsVisualAncestorOf(focused) || ReferenceEquals(child, focused))
        {
            target.Focus(popup.IsKeyboardFocusWithin ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
    }
}
