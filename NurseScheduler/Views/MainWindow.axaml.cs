using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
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
        if (DataContext is not MainViewModel mainViewModel)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "근무표 파일 불러오기",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("엑셀 파일")
                {
                    Patterns = ["*.xlsx"]
                }
            ]
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            mainViewModel.RosterVm.ImportFromExcelCommand.Execute(path);
        }
    }
}
