using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class StaffPage : UserControl
{
    private StaffManagementViewModel? _vm;

    public StaffPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null)
            {
                _vm.FocusRequested -= Focus;
            }

            _vm = DataContext as StaffManagementViewModel;
            if (_vm is not null)
            {
                _vm.FocusRequested += Focus;
            }
        };

        ListArea.SizeChanged += (_, e) => _vm?.FitRows(e.NewSize.Height);

        // 검색 상자: 아래, 위 방향키로 제안을 고르고 Enter로 쓰고 Esc로 닫는다. 제안이 닫혀 있으면 Esc는 고른 직원을 닫는다.
        SearchBox.GotFocus += (_, _) => _vm?.OpenSuggestions();
        SearchBox.LostFocus += (_, _) => _vm?.CloseSuggestions();
        SearchBox.AddHandler(KeyDownEvent, SearchKeyDown, RoutingStrategies.Tunnel);
        NameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _vm?.SaveStaffCommand.CanExecute(null) == true)
            {
                _vm.SaveStaffCommand.Execute(null);
                e.Handled = true;
            }
        };

        TenureBox.LostFocus += (_, _) => _vm?.CommitTenure();
        TenureBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _vm?.SaveStaffCommand.CanExecute(null) == true)
            {
                _vm.SaveStaffCommand.Execute(null);
                e.Handled = true;
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && _vm is { } vm)
            {
                _ = vm.CloseAsync();
                e.Handled = true;
            }
        };
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                vm.MoveSuggestion(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Enter when vm.TakeCurrentSuggestion():
                e.Handled = true;
                break;
            case Key.Escape when vm.IsSuggestionListVisible:
                vm.CloseSuggestions();
                e.Handled = true;
                break;
        }
    }

    /// <summary>대화상자가 닫힌 뒤 눌렀던 버튼이 없어졌을 때(직원 삭제) 포커스를 검색 상자로 돌려준다.</summary>
    public bool FocusSearchBox(NavigationMethod method) => SearchBox.Focus(method);

    // 화면이 새 내용을 배치한 뒤에 포커스를 줘야 받는다.
    private void Focus(StaffFocusTarget target, uint staffId) =>
        Dispatcher.UIThread.Post(() =>
        {
            switch (target)
            {
                case StaffFocusTarget.Search:
                    SearchBox.Focus(NavigationMethod.Tab);
                    break;
                case StaffFocusTarget.SearchEnd:
                    SearchBox.Focus(NavigationMethod.Tab);
                    SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
                    break;
                case StaffFocusTarget.Name:
                    NameBox.Focus(NavigationMethod.Tab);
                    NameBox.SelectAll();
                    break;
                case StaffFocusTarget.Tenure:
                    TenureBox.Focus(NavigationMethod.Tab);
                    TenureBox.SelectAll();
                    break;
                case StaffFocusTarget.Row:
                    var row = RowsList.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(b => b.DataContext is StaffRowViewModel r && r.Staff.Id == staffId);
                    (row as Control ?? SearchBox).Focus(NavigationMethod.Tab);
                    break;
            }
        }, DispatcherPriority.Loaded);
}
