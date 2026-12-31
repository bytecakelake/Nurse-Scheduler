using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // 대화상자 밖에서 마지막으로 포커스를 받은 칸을 기억해 두었다가, 대화상자가 닫히면 그곳으로 돌아온다.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (!DialogHostView.IsVisible && e.Source is InputElement element)
            {
                _opener = element;
                _openerFocusMethod = ((FocusChangedEventArgs)e).NavigationMethod;
            }
        });

        DialogHostView.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
            {
                return;
            }

            // 뜰 때의 포커스는 대화상자가 정한다(DialogHost). 닫히면 연 곳으로 돌려준다.
            if (!DialogHostView.IsVisible)
            {
                // 화면 안이 다시 켜진 뒤에 포커스를 돌려줘야 하므로 한 박자 늦춘다.
                Dispatcher.UIThread.Post(() =>
                {
                    // 눌렀던 컨트롤이 없어졌거나 다른 화면으로 옮겨 갔으면(직원 삭제, 빈 달의 생성하기, 희망 휴무에서 만든 뒤 근무표 화면)
                    // 지금 화면에서 이어 갈 컨트롤로 보낸다.
                    if (_opener?.Focus(_openerFocusMethod) != true)
                    {
                        FocusCurrentPage(_openerFocusMethod);
                    }
                });
            }
        };

        // Carousel은 어느 컨트롤도 쓰지 않은 방향키와 Home, End로 다른 화면으로 넘어가 버린다. 화면은 위쪽 메뉴로만 바꾼다.
        foreach (Control page in PageCarousel.Items!)
        {
            page.KeyDown += (_, e) => e.Handled |= e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
        }

        // 근무 코드 색은 팔레트가 바뀔 때마다 앱 자원에 다시 채운다. 근무표의 내용은 건드리지 않는다.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel main)
            {
                main.RosterVm.CloseRequested += () =>
                {
                    _closeConfirmed = true;
                    Close();
                };
            }

            _colors?.PaletteChanged -= ApplyShiftColors;
            _colors = (DataContext as MainViewModel)?.ColorsVm;
            if (_colors is not null)
            {
                _colors.PaletteChanged += ApplyShiftColors;
                ApplyShiftColors();
            }
        };

        Opened += (_, _) => FitToScreen();

        // 저장하지 못한 만든 결과가 있으면 닫기 전에 버려도 되는지 묻는다. "버리고 닫기"를 고르면 그대로 닫는다.
        Closing += (_, e) =>
        {
            if (!_closeConfirmed && DataContext is MainViewModel main && !main.RosterVm.TryCloseWindow())
            {
                e.Cancel = true;
            }
        };
    }

    // 직원 화면은 검색 상자로, 다른 화면은 보이는 근무표 칸으로, 없으면 보이고 쓸 수 있는 첫 컨트롤로 보낸다.
    private void FocusCurrentPage(NavigationMethod method)
    {
        if (PageCarousel.SelectedItem is not Control page)
        {
            return;
        }

        if (page == StaffPageView)
        {
            StaffPageView.FocusSearchBox(method);
            return;
        }

        var candidates = page.GetVisualDescendants().OfType<InputElement>()
            .Where(element => element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled && KeyboardNavigation.GetIsTabStop(element))
            .ToList();
        (candidates.OfType<RosterGrid>().FirstOrDefault() ?? candidates.FirstOrDefault())?.Focus(method);
    }

    private ShiftColorsViewModel? _colors;
    private bool _closeConfirmed;
    private InputElement? _opener;
    private NavigationMethod _openerFocusMethod;

    private void ApplyShiftColors() => ShiftBrushes.Apply(_colors!.Palette);

    // 화면이 창보다 작으면 창을 화면 안으로 줄이고 최소 크기도 낮춘다. 내용은 MinSizeScaler가 줄여 보인다.
    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0)
        {
            return;
        }

        // 제목 줄과 테두리는 작업 영역에서 빼고 본다.
        double scaling = screen.Scaling;
        double frameWidth = Math.Max(0, (FrameSize?.Width ?? Width) - Width);
        double frameHeight = Math.Max(0, (FrameSize?.Height ?? Height) - Height);
        var fit = WindowSizing.Fit(
            Width,
            Height,
            screen.WorkingArea.Width / scaling - frameWidth,
            screen.WorkingArea.Height / scaling - frameHeight);

        MinWidth = fit.MinWidth;
        MinHeight = fit.MinHeight;
        if (fit.Width < Width || fit.Height < Height)
        {
            Width = fit.Width;
            Height = fit.Height;
            Position = screen.WorkingArea.Position;
        }
    }
}
