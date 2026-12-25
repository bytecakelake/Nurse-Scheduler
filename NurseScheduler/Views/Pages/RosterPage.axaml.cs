using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class RosterPage : UserControl
{
    public RosterPage()
    {
        InitializeComponent();
    }

    private async void ExportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RosterViewModel roster || !roster.HasRoster || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "스케줄 파일 저장",
            SuggestedFileName = $"NurseSchedule_{roster.ShownYear}_{roster.ShownMonth:D2}.xlsx",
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
            roster.ExportScheduleToExcel(file.Path.LocalPath);
        }
    }

    private async void ImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RosterViewModel roster || !roster.CanImport || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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
            await roster.ImportFromExcelCommand.ExecuteAsync(files[0].Path.LocalPath);
        }
    }
}
