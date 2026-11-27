using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using RunaAI.Desktop.Services;
using RunaAI.Desktop.ViewModels;
using RunaAI.Desktop.Views;

namespace RunaAI.Desktop;

public partial class App : Application
{
    private MainViewModel? _viewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        AppPaths.EnsureCreated();
        var settings = AppSettings.Load();
        var useGpu = settings.UseGpu && HardwareInfo.HasVulkan;
        Transcriber.ConfigureRuntime(useGpu);
        AudioTools.Startup();

        _viewModel = new MainViewModel(settings, useGpu);
        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.Show();

        var files = e.Args.Where(File.Exists).ToArray();
        if (files.Length > 0) _ = _viewModel.ImportFilesAsync(files);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Closes the main window and starts a new instance, e.g. to switch between CPU and GPU.</summary>
    public static void Restart()
    {
        var window = Current.MainWindow;
        var closed = false;
        void OnClosed(object? sender, EventArgs args) => closed = true;
        window.Closed += OnClosed;
        window.Close();
        window.Closed -= OnClosed;
        if (closed && Environment.ProcessPath is { } path) Process.Start(path);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Dialogs.Error("Something went wrong:\n\n" + e.Exception.Message);
        e.Handled = true;
    }
}
