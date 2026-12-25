using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();

        // 색 입력칸은 포커스를 잃거나 Enter를 누를 때 반영한다.
        AddHandler(KeyDownEvent, HexInputKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, HexInputLostFocus);
    }

    private static void HexInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is TextBox { DataContext: ShiftColorRowViewModel row })
        {
            row.CommitHexInput();
            e.Handled = true;
        }
    }

    private static void HexInputLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: ShiftColorRowViewModel row })
        {
            row.CommitHexInput();
        }
    }
}
