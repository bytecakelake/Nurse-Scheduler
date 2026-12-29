using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace NurseScheduler.Views;

/// <summary>
/// 하나를 고르는 묶음(<c>ListBox.seg</c>)의 선택이 Ctrl+클릭, Ctrl+Space, Ctrl+Enter로 풀리지 않게 한다.
/// 컨트롤에 <c>SelectionMode="AlwaysSelected"</c>를 두면 선택은 -1이 되지 않지만, 고른 칸의 선택을 풀면 첫 칸으로 바뀌어 버리므로
/// 이 입력들은 처리된 것으로 두어 고른 값을 그대로 둔다. 스타일의 Setter로는 SelectionMode가 적용되지 않아 컨트롤마다 적는다.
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
        if (!box.Classes.Contains("seg"))
        {
            return;
        }

        if ((e.Key is Key.Space or Key.Enter) && (e.KeyModifiers & Toggle) != 0)
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || box.ItemCount == 0)
        {
            return;
        }

        // 라디오 묶음처럼 방향키는 선택을 옮기고 그 칸에 포커스를 둔다. 끝에서는 멈춘다.
        int current = box.SelectedIndex;
        if (TopLevel.GetTopLevel(box)?.FocusManager?.GetFocusedElement() is Control focused
            && box.IndexFromContainer(focused) is var at and >= 0)
        {
            current = at;
        }

        if (SegmentKeys.Target(e.Key, current, box.ItemCount) is not int next)
        {
            return;
        }

        e.Handled = true;
        box.SelectedIndex = next;
        box.ContainerFromIndex(next)?.Focus(NavigationMethod.Directional);
    }
}
