using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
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
        RebuildCloudProviders();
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
        var statusText = model.IsCloud
            ? _viewModel.HasUnreadableApiKey(model) ? "Key needs replacement"
                : installed ? "Configured"
                : _viewModel.HasApiKey(model) ? "Resource endpoint needed" : "API key needed"
            : downloadingThis ? "Downloading…" : installed ? "Downloaded" : "Not downloaded";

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
            Text = statusText,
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
            Text = model.IsCloud
                ? $"Provider model {model.ApiModelId} · {(model.IsStreaming ? "Streaming" : "File transcription")} · usage billed by provider"
                : $"By {model.Credit} · Licence {model.License} · {model.SizeText}" +
                  (model.SupportsGpu ? "" : " · CPU only"),
        });

        if (model.IsCloud)
        {
            panel.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("SecondaryText"),
                Margin = new Thickness(22, 8, 0, 0),
                Text = "Configure this provider's key in the Cloud provider API keys section below.",
            });
        }
        else if (downloadingThis)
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
        if (!model.IsCloud) panel.Children.Add(actions);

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

    private void RebuildCloudProviders()
    {
        CloudProvidersPanel.Children.Clear();
        foreach (var (providerId, name) in new[]
                 {
                     ("elevenlabs", "ElevenLabs"),
                     ("microsoft", "Microsoft Azure"),
                     ("gemini", "Google Gemini"),
                     ("openai", "OpenAI"),
                     ("assemblyai", "AssemblyAI"),
                 })
        {
            CloudProvidersPanel.Children.Add(BuildProviderRow(providerId, name));
        }
    }

    private Border BuildProviderRow(string providerId, string name)
    {
        var panel = new StackPanel();
        var status = "Not configured";
        try
        {
            if (_viewModel.Settings.HasApiKey(providerId)) status = "Key saved for this Windows user";
        }
        catch (InvalidDataException)
        {
            status = "Saved key unreadable — replace it";
        }

        var header = new DockPanel();
        var statusText = new TextBlock
        {
            Text = status,
            Style = (Style)FindResource("SecondaryText"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(statusText, Dock.Right);
        header.Children.Add(statusText);
        header.Children.Add(new TextBlock
        {
            Text = name,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
        });
        panel.Children.Add(header);

        var keyRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var keyActions = new StackPanel { Orientation = Orientation.Horizontal };
        var keyBox = new PasswordBox
        {
            MinWidth = 160,
            Padding = new Thickness(8, 5, 8, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Paste your provider API key. The value is not displayed after saving.",
        };
        var saveKey = MakeButton("OutlinedButton", "\uE74E", "Save key", () =>
        {
            if (string.IsNullOrWhiteSpace(keyBox.Password))
            {
                Dialogs.Error("Enter an API key first.");
                return;
            }
            try
            {
                _viewModel.Settings.SetApiKey(providerId, keyBox.Password);
                if (Save())
                {
                    keyBox.Clear();
                    RebuildCloudProviders();
                    _viewModel.RefreshEngineAvailability();
                }
            }
            catch (CryptographicException exception)
            {
                Dialogs.Error("The API key could not be protected by Windows DPAPI.\n\n" + exception.Message);
            }
        });
        var clearKey = MakeButton("DangerTextButton", "\uE74D", "Remove", () =>
        {
            if (!Dialogs.Confirm($"Remove the saved {name} API key?", "Remove API key")) return;
            _viewModel.Settings.SetApiKey(providerId, "");
            if (Save())
            {
                RebuildCloudProviders();
                _viewModel.RefreshEngineAvailability();
            }
        });
        keyActions.Children.Add(saveKey);
        keyActions.Children.Add(clearKey);
        DockPanel.SetDock(keyActions, Dock.Right);
        keyRow.Children.Add(keyActions);
        keyRow.Children.Add(keyBox);
        panel.Children.Add(keyRow);
        panel.Children.Add(new TextBlock
        {
            Text = "Enter a new key to replace the saved one; the current key cannot be viewed.",
            Style = (Style)FindResource("SecondaryText"),
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        });

        if (providerId == "microsoft")
        {
            var speechEndpoint = new TextBox
            {
                Text = _viewModel.Settings.MicrosoftSpeechEndpoint,
                Margin = new Thickness(0, 8, 0, 0),
                Padding = new Thickness(8, 5, 8, 5),
                ToolTip = "Azure Speech resource endpoint for MAI batch, e.g. https://resource.cognitiveservices.azure.com",
            };
            var endpoint = new TextBox
            {
                Text = _viewModel.Settings.MicrosoftVoiceLiveEndpoint,
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 5, 8, 5),
                ToolTip = "Azure Voice Live HTTPS resource endpoint for streaming, e.g. https://resource.services.ai.azure.com",
            };
            panel.Children.Add(new TextBlock
            {
                Text = "Azure Speech API endpoint (batch transcription)",
                Style = (Style)FindResource("SecondaryText"),
                FontSize = 12,
                Margin = new Thickness(0, 10, 0, 0),
            });
            panel.Children.Add(speechEndpoint);
            panel.Children.Add(new TextBlock
            {
                Text = "Azure Voice Live endpoint (streaming transcription)",
                Style = (Style)FindResource("SecondaryText"),
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 0),
            });
            panel.Children.Add(endpoint);
            panel.Children.Add(MakeButton("OutlinedButton", "\uE74E", "Save Azure settings", () =>
            {
                _viewModel.Settings.MicrosoftSpeechEndpoint = speechEndpoint.Text.Trim().TrimEnd('/');
                _viewModel.Settings.MicrosoftVoiceLiveEndpoint = endpoint.Text.Trim().TrimEnd('/');
                if (Save()) _viewModel.RefreshEngineAvailability();
            }));
        }

        return new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(12),
            Background = (System.Windows.Media.Brush)FindResource("SurfaceContainerLow"),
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

    private bool Save()
    {
        try
        {
            _viewModel.Settings.Save();
            return true;
        }
        catch (IOException exception)
        {
            Dialogs.Error("Settings could not be saved.\n\n" + exception.Message);
            return false;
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
