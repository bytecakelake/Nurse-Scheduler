using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // 색 입력칸은 포커스를 잃거나 Enter를 누를 때 반영한다.
        AddHandler(KeyDownEvent, HexInputKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, HexInputLostFocus);

        // 대화상자 밖에서 마지막으로 포커스를 받은 칸을 기억해 두었다가, 대화상자가 닫히면 그곳으로 돌아온다.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (!PromptScrim.IsVisible && e.Source is InputElement element)
            {
                _opener = element;
                _openerFocusMethod = ((FocusChangedEventArgs)e).NavigationMethod;
            }
        });

        // 대화상자가 뜨면 기본 동작인 취소 버튼에 포커스를 둔다. Enter와 Esc가 모두 취소가 된다.
        // 키보드로 옮겨 온 것처럼 포커스 표시를 보여야 어디에 있는지 알 수 있다.
        PromptScrim.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
            {
                return;
            }

            if (PromptScrim.IsVisible)
            {
                PromptCancelButton.Focus(NavigationMethod.Tab);
            }
            else
            {
                // 탭 안이 다시 켜진 뒤에 포커스를 돌려줘야 하므로 한 박자 늦춘다.
                Dispatcher.UIThread.Post(() =>
                {
                    // 직원을 지웠으면 눌렀던 삭제 버튼도 없어졌으므로 이름 입력칸으로 보낸다.
                    if (_opener?.Focus(_openerFocusMethod) != true)
                    {
                        StaffNameBox.Focus(_openerFocusMethod);
                    }
                });
            }
        };

        // 근무 코드 색은 팔레트가 바뀔 때마다 앱 자원에 다시 채운다. 근무표의 내용은 건드리지 않는다.
        DataContextChanged += (_, _) =>
        {
            _colors?.PaletteChanged -= ApplyShiftColors;
            _colors = (DataContext as MainViewModel)?.ColorsVm;
            if (_colors is not null)
            {
                _colors.PaletteChanged += ApplyShiftColors;
                ApplyShiftColors();
            }
        };
    }

    private ShiftColorsViewModel? _colors;
    private InputElement? _opener;
    private NavigationMethod _openerFocusMethod;

    private void ApplyShiftColors() => ShiftBrushes.Apply(_colors!.Palette);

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

    private async void ExportToExcelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel mainViewModel ||
            !mainViewModel.RosterVm.HasRoster)
        {
            return;
        }

        var rosterViewModel = mainViewModel.RosterVm;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "스케줄 파일 저장",
            SuggestedFileName = $"NurseSchedule_{rosterViewModel.ShownYear}_{rosterViewModel.ShownMonth:D2}.xlsx",
            FileTypeChoices =
            [
                new FilePickerFileType("엑셀 파일")
                {
                    Patterns = ["*.xlsx"]
                }
            ],
            DefaultExtension = "xlsx"
        });

        if (file is not null)
        {
            rosterViewModel.ExportScheduleToExcel(file.Path.LocalPath);
        }
    }

    private async void ImportFromExcelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel mainViewModel ||
            !mainViewModel.RosterVm.CanImport)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "스케줄 파일 불러오기",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("엑셀 파일")
                {
                    Patterns = ["*.xlsx"]
                }
            ]
        });

        if (files.Count == 1)
        {
            await mainViewModel.RosterVm.ImportFromExcelCommand.ExecuteAsync(files[0].Path.LocalPath);
        }
    }
}