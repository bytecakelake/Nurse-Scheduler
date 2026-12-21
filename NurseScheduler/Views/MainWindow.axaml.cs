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
}