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

        // 칸의 글자는 포커스를 잃을 때 뷰모델로 넘어간다. 아래 두 처리기는 입력 방식과 글자 표시만 맡는다.
        AddHandler(KeyDownEvent, CellKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, CellLostFocus);
    }

    // Enter로도 입력을 마칠 수 있게 다음 칸으로 포커스를 옮긴다.
    private void CellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is TextBox { DataContext: RosterCellViewModel })
        {
            FocusManager?.TryMoveFocus(NavigationDirection.Next);
            e.Handled = true;
        }
    }

    // 뷰모델이 입력을 받아들이지 않았거나 대소문자만 다르게 받아들여도 칸에는 저장된 값을 다시 보여 준다.
    private void CellLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: RosterCellViewModel cell } box)
        {
            box.Text = cell.DisplayShiftCode;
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
            SuggestedFileName = $"NurseSchedule_{rosterViewModel.SelectedYear}_{rosterViewModel.SelectedMonth:D2}.xlsx",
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
            mainViewModel.RosterVm.IsGenerating)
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
            mainViewModel.RosterVm.ImportScheduleFromExcel(files[0].Path.LocalPath);
        }
    }
}