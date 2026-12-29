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
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RosterViewModel roster)
            {
                roster.PickImportFile = PickImportFileAsync;
                roster.PickExportPath = PickExportPathAsync;
            }
        };
    }

    private RosterViewModel? Roster => DataContext as RosterViewModel;

    private void CloseStatePanelClick(object? sender, RoutedEventArgs e)
    {
        if (Roster is { } roster)
        {
            roster.IsStatePanelOpen = false;
        }
    }

    private void ExportClick(object? sender, RoutedEventArgs e)
    {
        FileButton.Flyout?.Hide();
        Roster?.ShowExportCommand.Execute(null);
    }

    private void ImportClick(object? sender, RoutedEventArgs e)
    {
        FileButton.Flyout?.Hide();
        Roster?.ShowImportCommand.Execute(null);
    }

    private async System.Threading.Tasks.Task<string?> PickExportPathAsync(string current)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return null;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "근무표 파일 저장",
            SuggestedFileName = System.IO.Path.GetFileName(current),
            FileTypeChoices = [new FilePickerFileType("엑셀 파일") { Patterns = ["*.xlsx"] }],
            DefaultExtension = "xlsx",
        });
        return file?.Path.LocalPath;
    }

    private async System.Threading.Tasks.Task<string?> PickImportFileAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return null;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "근무표 파일 불러오기",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("엑셀 파일") { Patterns = ["*.xlsx"] }],
        });
        return files.Count == 1 ? files[0].Path.LocalPath : null;
    }
}
