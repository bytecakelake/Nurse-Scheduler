using System.Collections.Specialized;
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
                        WatchButtons(host.Current);
                        FocusInitialButton(resetScroll: true);
                    }
                };
            }
        };
    }

    // 팀 관리에서 방금 더한 줄은 이름 입력칸이 선택되어 바로 고칠 수 있다.
    private void TeamNameLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: TeamRowViewModel { WantsFocus: true } row } box)
        {
            row.WantsFocus = false;
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus(NavigationMethod.Tab);
                box.SelectAll();
            }, DispatcherPriority.Loaded);
        }
    }

    private DialogContent? _watched;

    /// <summary>같은 내용이 버튼을 바꿔 끼우면(저장 실패의 닫기 질문) 포커스가 있던 버튼이 사라지므로 새 버튼으로 옮긴다.</summary>
    private void WatchButtons(DialogContent? content)
    {
        if (ReferenceEquals(_watched, content))
        {
            return;
        }

        _watched?.Buttons.CollectionChanged -= OnButtonsChanged;
        _watched = content;
        _watched?.Buttons.CollectionChanged += OnButtonsChanged;
    }

    private void OnButtonsChanged(object? sender, NotifyCollectionChangedEventArgs e) => FocusInitialButton(resetScroll: false);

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
    /// 대화상자가 새로 뜬 때는(<paramref name="resetScroll"/>) 아래 버튼에 포커스가 가며 본문이 아래로 밀리지 않도록 맨 위로 되돌려 첫 항목부터 보인다.
    /// 고르는 동안 확인 항목이 다시 계산되어도 읽던 자리는 그대로다.
    /// </summary>
    private void FocusInitialButton(bool resetScroll)
    {
        if (DataContext is not DialogHostViewModel { Current: { } content })
        {
            return;
        }

        // 내용이 배치된 뒤에 포커스를 줘야 받는다.
        Dispatcher.UIThread.Post(() =>
        {
            // 고르는 칸 하나뿐인 질문은 그 칸에서 시작한다.
            if (content.FocusesInput && this.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible) is { } input)
            {
                input.Focus(NavigationMethod.Tab);
                return;
            }

            var buttons = Footer.GetVisualDescendants().OfType<Button>().ToList();
            var target = buttons.FirstOrDefault(b => ReferenceEquals(b.Tag, content.InitialFocus) && b.IsEffectivelyEnabled)
                ?? buttons.FirstOrDefault(b => b.Tag is DialogButton { IsPrimary: true } && b.IsEffectivelyEnabled)
                ?? buttons.FirstOrDefault(b => b.IsEffectivelyEnabled);
            target?.Focus(NavigationMethod.Tab);
            if (resetScroll)
            {
                BodyScroll.Offset = default;
            }
        }, DispatcherPriority.Loaded);
    }
}
