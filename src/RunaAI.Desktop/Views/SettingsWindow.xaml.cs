using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RunaAI.Desktop.Services;
using RunaAI.Desktop.ViewModels;

namespace RunaAI.Desktop.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly bool _loaded;

    public SettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        var settings = viewModel.Settings;

        CpuInfo.Text = $"{HardwareInfo.CpuName} · {HardwareInfo.InferenceThreads} threads";
        var gpus = HardwareInfo.GpuNames.Count == 0 ? "No graphics card detected" : string.Join(", ", HardwareInfo.GpuNames);
        if (HardwareInfo.HasVulkan)
        {
            GpuInfo.Text = gpus + ". Falls back to CPU if the GPU cannot be used.";
        }
        else
        {
            GpuInfo.Text = gpus + " · No Vulkan driver found, so the GPU cannot be used.";
            GpuOption.IsEnabled = false;
        }
        if (settings.UseGpu && HardwareInfo.HasVulkan) GpuOption.IsChecked = true;
        else CpuOption.IsChecked = true;
        EngineInUse.Text = "In use now: " + (Transcriber.LoadedRuntime ?? "loads with the first transcription") +
                           (viewModel.GpuEnabledThisSession ? " · GPU mode" : " · CPU mode");

        var microphones = AudioRecorder.Microphones();
        MicrophoneBox.ItemsSource = microphones;
        MicrophoneBox.SelectedItem = microphones.FirstOrDefault(mic => mic.Device == settings.MicrophoneDevice) ?? microphones[0];

        RebuildEngines();
        _viewModel.ModelsChanged += RebuildEngines;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) =>
        {
            _viewModel.ModelsChanged -= RebuildEngines;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        };

        try
        {
            using var speaker = new LatvianSpeaker();
            VoiceStatus.Text = speaker.HasLatvianVoice
                ? "A Latvian Windows voice is installed. Use Read aloud on any transcript."
                : "No Latvian voice is installed in Windows. Read aloud needs a Latvian SAPI 5 voice " +
                  "(Windows does not include one by default).";
        }
        catch (Exception exception)
        {
            VoiceStatus.Text = "Text-to-speech is unavailable: " + exception.Message;
        }
        _loaded = true;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedModel) or nameof(MainViewModel.IsDownloadingModel))
        {
            // Rebuild after the current event (often a RadioButton click) has finished.
            Dispatcher.BeginInvoke(RebuildEngines);
        }
    }

    private void RebuildEngines()
    {
        EnginesPanel.Children.Clear();
        foreach (var model in _viewModel.Engines)
        {
            EnginesPanel.Children.Add(BuildEngineRow(model));
        }
    }

    private Border BuildEngineRow(SpeechModel model)
    {
        var installed = _viewModel.IsInstalled(model);
        var selected = _viewModel.SelectedModel == model;
        var downloadingThis = _viewModel.IsDownloadingModel && _viewModel.DownloadingModel == model;

        var panel = new StackPanel();
        var header = new DockPanel();
        var use = new RadioButton
        {
            GroupName = "SpeechEngine",
            IsChecked = selected,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = model.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 },
        };
        use.Checked += (_, _) => _viewModel.SelectedModel = model;
        var status = new TextBlock
        {
            Style = (Style)FindResource("SecondaryText"),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
            Text = downloadingThis ? "Downloading…" : installed ? "Installed" : "Not downloaded",
        };
        DockPanel.SetDock(status, Dock.Right);
        header.Children.Add(status);
        header.Children.Add(use);
        panel.Children.Add(header);

        panel.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("SecondaryText"),
            Margin = new Thickness(22, 4, 0, 0),
            Text = model.Description,
        });
        panel.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("SecondaryText"),
            Margin = new Thickness(22, 2, 0, 0),
            FontSize = 12,
            Text = $"By {model.Credit} · Licence {model.License} · {model.SizeText}" +
                   (model.SupportsGpu ? "" : " · CPU only"),
        });

        if (downloadingThis)
        {
            var bar = new ProgressBar { Style = (Style)FindResource("SlimProgress"), Margin = new Thickness(22, 10, 0, 0) };
            bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new System.Windows.Data.Binding(nameof(MainViewModel.ModelDownloadProgress)) { Source = _viewModel, Mode = System.Windows.Data.BindingMode.OneWay });
            panel.Children.Add(bar);
        }

        var actions = new WrapPanel { Margin = new Thickness(16, 8, 0, 0) };
        if (downloadingThis)
        {
            actions.Children.Add(MakeButton("OutlinedButton", "\uE769", "Pause", () => _viewModel.CancelModelDownloadCommand.Execute(null)));
        }
        else if (!installed)
        {
            var download = MakeButton("OutlinedButton", "\uE896", "Download", async () =>
            {
                _viewModel.SelectedModel = model;
                await _viewModel.DownloadAsync(model);
            });
            download.IsEnabled = !_viewModel.IsDownloadingModel;
            actions.Children.Add(download);
        }
        else
        {
            actions.Children.Add(MakeButton("DangerTextButton", "\uE74D", "Delete", () => DeleteModel(model)));
        }
        panel.Children.Add(actions);

        return new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(12),
            Background = (System.Windows.Media.Brush)FindResource(selected ? "SurfaceContainerLow" : "Card"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("CardBorder"),
            BorderThickness = new Thickness(1),
            Child = panel,
        };
    }

    private Button MakeButton(string style, string glyph, string text, Action onClick)
    {
        var button = new Button { Style = (Style)FindResource(style), Tag = glyph, Content = text, Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void DeleteModel(SpeechModel model)
    {
        if (!Dialogs.Confirm($"Delete {model.ShortName} ({model.SizeText})? You can download it again later.", "Delete engine")) return;
        if (!_viewModel.DeleteModel(model))
        {
            Dialogs.Error("The engine is in use. Wait for the transcription or download to finish.");
        }
    }

    private void OnEngineChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        var useGpu = GpuOption.IsChecked == true;
        _viewModel.Settings.UseGpu = useGpu;
        Save();
        RestartPanel.Visibility = useGpu != _viewModel.GpuEnabledThisSession ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMicrophoneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || MicrophoneBox.SelectedItem is not MicrophoneInfo microphone) return;
        _viewModel.Settings.MicrophoneDevice = microphone.Device;
        Save();
    }

    private void Save()
    {
        try
        {
            _viewModel.Settings.Save();
        }
        catch (IOException exception)
        {
            Dialogs.Error("Settings could not be saved.\n\n" + exception.Message);
        }
    }

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        Close();
        App.Restart();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(AppPaths.Root) { UseShellExecute = true });

    private void OnDoneClick(object sender, RoutedEventArgs e) => Close();
}
