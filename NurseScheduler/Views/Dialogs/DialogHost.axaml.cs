using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class DialogHost : UserControl
{
    public DialogHost()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, EscapeKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is DialogHostViewModel host)
            {
                host.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(DialogHostViewModel.Current))
                    {
                        FocusInitialButton();
                    }
                };
            }
        };
    }

    private void EscapeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is DialogHostViewModel host)
        {
            host.EscapeCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 대화상자가 새로 뜨면 내용이 정한 버튼에 포커스를 둔다. 키보드로 옮겨 온 것처럼 포커스 표시를 보여야 어디에 있는지 알 수 있다.
    /// 같은 대화상자에서 내용만 바뀌어도 새 내용의 버튼으로 옮긴다.
    /// </summary>
    private void FocusInitialButton()
    {
        if (DataContext is not DialogHostViewModel { Current: { } content })
        {
            return;
        }

        // 내용이 배치된 뒤에 포커스를 줘야 받는다.
        Dispatcher.UIThread.Post(() =>
        {
            var buttons = Footer.GetVisualDescendants().OfType<Button>().ToList();
            var target = buttons.FirstOrDefault(b => ReferenceEquals(b.Tag, content.InitialFocus) && b.IsEffectivelyEnabled)
                ?? buttons.FirstOrDefault(b => b.Tag is DialogButton { IsPrimary: true } && b.IsEffectivelyEnabled)
                ?? buttons.FirstOrDefault(b => b.IsEffectivelyEnabled);
            target?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
