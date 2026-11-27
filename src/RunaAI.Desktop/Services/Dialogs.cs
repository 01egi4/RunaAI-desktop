using System.Windows;
using Microsoft.Win32;

namespace RunaAI.Desktop.Services;

public static class Dialogs
{
    private static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } window ? window : null;

    public static bool Confirm(string message, string title) =>
        Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public static void Error(string message, string title = "RunaAI") =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, title, buttons, image)
            : MessageBox.Show(message, title, buttons, image);

    public static string[] PickAudioFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import audio or video",
            Filter = AudioTools.ImportFilter,
            Multiselect = true,
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileNames : [];
    }

    public static string? PickSavePath(string title, string fileName, string filter)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = fileName,
            Filter = filter,
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }
}
