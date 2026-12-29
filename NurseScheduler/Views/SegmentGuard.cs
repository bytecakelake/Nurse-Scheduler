using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace NurseScheduler.Views;

/// <summary>
/// 하나를 고르는 묶음(<c>ListBox.seg</c>)의 선택이 Ctrl+클릭이나 Ctrl+Space로 풀리지 않게 한다.
/// 컨트롤에 <c>SelectionMode="AlwaysSelected"</c>를 두면 선택은 -1이 되지 않지만, 고른 칸을 Ctrl+클릭하면 첫 칸으로 바뀌어 버리므로
/// 선택을 바꾸는 이 두 입력은 처리된 것으로 두어 고른 값을 그대로 둔다. 스타일의 Setter로는 SelectionMode가 적용되지 않아 컨트롤마다 적는다.
/// </summary>
internal static class SegmentGuard
{
    private const KeyModifiers Toggle = KeyModifiers.Control | KeyModifiers.Meta;

    public static void Register()
    {
        InputElement.PointerPressedEvent.AddClassHandler<ListBox>(OnPointerPressed, RoutingStrategies.Tunnel);
        InputElement.KeyDownEvent.AddClassHandler<ListBox>(OnKeyDown, RoutingStrategies.Tunnel);
    }

    private static void OnPointerPressed(ListBox box, PointerPressedEventArgs e)
    {
        if (box.Classes.Contains("seg") && (e.KeyModifiers & Toggle) != 0)
        {
            e.Handled = true;
        }
    }

    private static void OnKeyDown(ListBox box, KeyEventArgs e)
    {
        if (box.Classes.Contains("seg") && e.Key == Key.Space && (e.KeyModifiers & Toggle) != 0)
        {
            e.Handled = true;
        }
    }
}
