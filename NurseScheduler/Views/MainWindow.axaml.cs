using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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

        // 대화상자가 뜨면 기본 동작인 취소 버튼에 포커스를 둔다. Enter와 Esc가 모두 취소가 된다.
        PromptScrim.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && PromptScrim.IsVisible)
            {
                PromptCancelButton.Focus();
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