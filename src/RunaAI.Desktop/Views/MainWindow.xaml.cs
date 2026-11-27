using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RunaAI.Desktop.ViewModels;

namespace RunaAI.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _viewModel.SetSelectedItems(RecordingList.SelectedItems);

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        new SettingsWindow(_viewModel) { Owner = this }.ShowDialog();

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (MoreButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = MoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnTitleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) _viewModel.StartRenameCommand.Execute(null);
    }

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;
        Dispatcher.BeginInvoke(() =>
        {
            RenameBox.Focus();
            RenameBox.SelectAll();
        });
    }

    private void OnEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox editor) Dispatcher.BeginInvoke(() => editor.Focus());
    }

    private static string[] DroppedFiles(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths ? paths.Where(File.Exists).ToArray() : [];

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        var files = DroppedFiles(e);
        if (files.Length > 0) await _viewModel.ImportFilesAsync(files);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.ConfirmClose()) e.Cancel = true;
    }
}
