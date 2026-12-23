using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // 칸과 색 입력칸의 글자는 포커스를 잃을 때나 Enter에 뷰모델로 넘어간다. 아래 두 처리기는 입력 방식과 글자 표시만 맡는다.
        AddHandler(KeyDownEvent, CellKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, CellLostFocus);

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

    // Enter로 입력을 반영하고 같은 행의 다음 날 칸으로 옮긴다. 마지막 날이면 포커스는 그대로 둔다.
    // 포커스 이동을 화면 탐색에 맡기면 경고 목록이나 탭 버튼으로 가 버려 다음 Enter가 근무표를 잃게 한다.
    private void CellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is TextBox { DataContext: RosterCellViewModel cell } box)
        {
            BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            box.Text = cell.DisplayShiftCode;
            if (box.FindAncestorOfType<ItemsControl>() is { } cells &&
                cells.ContainerFromIndex(cells.IndexFromContainer(cells.ContainerFromItem(cell)!) + 1) is { } next)
            {
                next.FindDescendantOfType<TextBox>()?.Focus(NavigationMethod.Tab);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.Source is TextBox { DataContext: ShiftColorRowViewModel row } hexBox)
        {
            BindingOperations.GetBindingExpressionBase(hexBox, TextBox.TextProperty)?.UpdateSource();
            hexBox.Text = row.HexInput;
            e.Handled = true;
        }
    }

    // 뷰모델이 입력을 받아들이지 않았거나 대소문자만 다르게 받아들여도(색 입력칸은 #RRGGBB로 맞춰) 저장된 값을 다시 보여 준다.
    private void CellLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: RosterCellViewModel cell } box)
        {
            box.Text = cell.DisplayShiftCode;
        }
        else if (e.Source is TextBox { DataContext: ShiftColorRowViewModel row } hexBox)
        {
            hexBox.Text = row.HexInput;
        }
    }

    private async void ExportToExcelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel mainViewModel ||
            !mainViewModel.RosterVm.HasCandidate)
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