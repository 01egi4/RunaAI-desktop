using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunaAI.Desktop.Services;

namespace RunaAI.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int WaveformBars = 120;

    private readonly RecordingRepository _repository;
    private readonly ModelManager _models = new();
    private readonly Transcriber _transcriber = new();
    private readonly CloudTranscriber _cloudTranscriber = new();
    private readonly AudioRecorder _recorder = new();
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private readonly DispatcherTimer _recordingTimer;
    private readonly DispatcherTimer _playbackTimer;
    private readonly DispatcherTimer _jobTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly Dictionary<long, float[]> _waveforms = new();

    private LatvianSpeaker? _speaker;
    private AudioPlayer? _player;
    private TimeSpan _pendingSeek;
    private CancellationTokenSource? _waveformCancellation;
    private CancellationTokenSource? _modelCancellation;
    private CancellationTokenSource? _jobCancellation;
    private CancellationTokenSource? _importCancellation;
    private RecordingItemViewModel? _activeJob;
    private Stopwatch? _jobStopwatch;
    private DateTimeOffset _recordingStartedAt;
    private IList _selectedItems = Array.Empty<object>();

    public MainViewModel(AppSettings settings, bool gpuEnabled)
    {
        Settings = settings;
        GpuEnabledThisSession = gpuEnabled;
        ModelManager.MigrateLegacyLayout();
        _selectedModel = SpeechModels.FindOrDefault(settings.SelectedModelId);
        _repository = new RecordingRepository(AppPaths.Database);
        Recordings = new ObservableCollection<RecordingItemViewModel>(
            _repository.GetAll().Select(row => new RecordingItemViewModel(row)));
        Recordings.CollectionChanged += OnRecordingsChanged;
        RecordingsView = CollectionViewSource.GetDefaultView(Recordings);
        RecordingsView.Filter = MatchesSearch;
        IsModelInstalled = IsInstalled(SelectedModel);

        _recordingTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal,
            (_, _) => RecordingTimeText = RecordingItemViewModel.FormatTime(_recorder.Elapsed), _dispatcher);
        _recordingTimer.Stop();
        _playbackTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal,
            (_, _) => UpdatePlaybackPosition(), _dispatcher);
        _playbackTimer.Stop();
        _jobTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal,
            (_, _) => { if (_activeJob != null && _jobStopwatch != null) _activeJob.Elapsed = _jobStopwatch.Elapsed; }, _dispatcher);
        _jobTimer.Stop();
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Normal,
            (_, _) => { IsToastVisible = false; _toastTimer!.Stop(); }, _dispatcher);
        _toastTimer.Stop();

        _recorder.LevelChanged += level => _dispatcher.BeginInvoke(() => InputLevel = level);
        _recorder.Failed += error => _dispatcher.BeginInvoke(async () =>
        {
            ShowToast("The microphone stopped: " + error.Message);
            if (_recorder.IsRecording) await StopRecordingAsync();
        });

        SelectedRecording = Recordings.FirstOrDefault();
    }

    public AppSettings Settings { get; }
    public bool GpuEnabledThisSession { get; }
    public ModelManager Models => _models;
    public ObservableCollection<RecordingItemViewModel> Recordings { get; }
    public ICollectionView RecordingsView { get; }
    public bool IsEmpty => Recordings.Count == 0;
    public bool IsJobRunning => _activeJob != null;

    private void OnRecordingsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(IsEmpty));

    // ---------- Search & selection ----------

    [ObservableProperty]
    private string _searchQuery = "";

    partial void OnSearchQueryChanged(string value) => RecordingsView.Refresh();

    private bool MatchesSearch(object item) =>
        string.IsNullOrWhiteSpace(SearchQuery) ||
        (item is RecordingItemViewModel recording &&
         recording.SearchText.Contains(SearchQuery.Trim(), StringComparison.CurrentCultureIgnoreCase));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanTranscribe), nameof(PlayerDurationText))]
    private RecordingItemViewModel? _selectedRecording;

    public bool HasSelection => SelectedRecording != null;

    partial void OnSelectedRecordingChanging(RecordingItemViewModel? value)
    {
        if (SelectedRecording != null) SelectedRecording.PropertyChanged -= OnSelectedPropertyChanged;
    }

    partial void OnSelectedRecordingChanged(RecordingItemViewModel? value)
    {
        if (value != null) value.PropertyChanged += OnSelectedPropertyChanged;
        IsEditing = false;
        IsRenaming = false;
        StopSpeaking();
        ResetPlayer();
        LoadWaveform(value);
    }

    private void OnSelectedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RecordingItemViewModel.AudioPath) or nameof(RecordingItemViewModel.IsTranscribing))
        {
            OnPropertyChanged(nameof(CanTranscribe));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMultiSelection), nameof(SelectionText))]
    private int _selectionCount;

    public bool IsMultiSelection => SelectionCount > 1;
    public string SelectionText => $"{SelectionCount} selected";

    /// <summary>Called by the view because ListBox.SelectedItems cannot be bound.</summary>
    public void SetSelectedItems(IList items)
    {
        _selectedItems = items;
        SelectionCount = items.Count;
    }

    private List<RecordingItemViewModel> SelectedItems() => _selectedItems.OfType<RecordingItemViewModel>().ToList();

    // ---------- Toasts ----------

    [ObservableProperty]
    private string _toastText = "";

    [ObservableProperty]
    private bool _isToastVisible;

    public void ShowToast(string text)
    {
        ToastText = text;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    [RelayCommand]
    private void DismissToast() => IsToastVisible = false;

    // ---------- Speech engines ----------

    public IReadOnlyList<SpeechModel> Engines => SpeechModels.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelSizeText), nameof(DownloadTitle), nameof(EngineSetupText),
        nameof(MissingEngineText), nameof(IsSelectedCloudEngine), nameof(ShowModelDownloadButton),
        nameof(ShowModelPauseButton))]
    private SpeechModel _selectedModel;

    partial void OnSelectedModelChanged(SpeechModel value)
    {
        IsModelInstalled = IsInstalled(value);
        if (Settings.SelectedModelId == value.Id) return;
        Settings.SelectedModelId = value.Id;
        try { Settings.Save(); } catch (IOException) { }
    }

    public bool IsInstalled(SpeechModel model)
    {
        if (!model.IsCloud) return _models.IsInstalled(model);
        try
        {
            if (!Settings.HasApiKey(model.ProviderId!)) return false;
        }
        catch (InvalidDataException) { return false; }

        return model.Kind switch
        {
            EngineKind.MicrosoftMaiBatch => IsHttpsEndpoint(Settings.MicrosoftSpeechEndpoint),
            EngineKind.MicrosoftMaiLive => IsHttpsEndpoint(Settings.MicrosoftVoiceLiveEndpoint),
            _ => true,
        };
    }

    public bool HasApiKey(SpeechModel model)
    {
        if (model.ProviderId is not { } providerId) return false;
        try { return Settings.HasApiKey(providerId); }
        catch (InvalidDataException) { return false; }
    }

    public bool HasUnreadableApiKey(SpeechModel model)
    {
        if (model.ProviderId is not { } providerId || !Settings.ProtectedApiKeys.ContainsKey(providerId)) return false;
        try { _ = Settings.GetApiKey(providerId); return false; }
        catch (InvalidDataException) { return true; }
    }

    public bool IsSelectedCloudEngine => SelectedModel.IsCloud;
    public bool ShowModelDownloadButton => !IsSelectedCloudEngine && !IsDownloadingModel;
    public bool ShowModelPauseButton => !IsSelectedCloudEngine && IsDownloadingModel;

    public string EngineSetupText => SelectedModel.IsCloud
        ? $"Use your own {SelectedModel.ProviderName} account. Transcription uploads this recording to that provider and may incur charges."
        : $"A one-time download of {ModelSizeText}. After that, this engine works offline.";

    public string MissingEngineText => SelectedModel.IsCloud
        ? HasUnreadableApiKey(SelectedModel)
            ? $"Replace the unreadable {SelectedModel.ProviderName} key in Settings."
            : SelectedModel.ProviderId == "microsoft" && HasApiKey(SelectedModel) &&
              !IsHttpsEndpoint(SelectedModel.Kind == EngineKind.MicrosoftMaiBatch
                  ? Settings.MicrosoftSpeechEndpoint
                  : Settings.MicrosoftVoiceLiveEndpoint)
                ? "Set the matching Azure resource endpoint in Settings."
            : $"Add your {SelectedModel.ProviderName} API key in Settings to use this engine."
        : "Download this engine (card above) to transcribe.";

    public void RefreshEngineAvailability()
    {
        IsModelInstalled = IsInstalled(SelectedModel);
        OnPropertyChanged(nameof(MissingEngineText));
        ModelsChanged?.Invoke();
    }

    private static bool IsHttpsEndpoint(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath is "" or "/" &&
        (uri.Host.EndsWith(".cognitiveservices.azure.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".services.ai.azure.com", StringComparison.OrdinalIgnoreCase));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTranscribe))]
    private bool _isModelInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadTitle), nameof(ShowModelDownloadButton), nameof(ShowModelPauseButton))]
    private bool _isDownloadingModel;

    [ObservableProperty]
    private double _modelDownloadProgress;

    private SpeechModel? _downloadingModel;

    public SpeechModel? DownloadingModel => _downloadingModel;

    public string ModelSizeText => RecordingItemViewModel.FormatSize(SelectedModel.TotalSize);

    public string DownloadTitle => IsDownloadingModel && _downloadingModel is { } downloading
        ? $"Downloading {downloading.ShortName}"
        : SelectedModel.IsCloud ? $"Configure {SelectedModel.ProviderName}" : $"Download {SelectedModel.ShortName}";

    public event Action? ModelsChanged;

    [RelayCommand]
    private async Task DownloadModelAsync() => await DownloadAsync(SelectedModel);

    public async Task DownloadAsync(SpeechModel model)
    {
        if (model.IsCloud) return;
        if (IsDownloadingModel) return;
        _downloadingModel = model;
        ModelDownloadProgress = 0;
        IsDownloadingModel = true;
        _modelCancellation = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(value => ModelDownloadProgress = value);
            await Task.Run(() => _models.DownloadAsync(model, progress, _modelCancellation.Token));
            ShowToast($"{model.ShortName} is ready.");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Download paused. It will resume where it stopped.");
        }
        catch (Exception exception)
        {
            Dialogs.Error($"{model.ShortName} could not be downloaded.\n\n" + exception.Message);
        }
        finally
        {
            IsDownloadingModel = false;
            _downloadingModel = null;
            _modelCancellation.Dispose();
            _modelCancellation = null;
            IsModelInstalled = IsInstalled(SelectedModel);
            ModelsChanged?.Invoke();
        }
    }

    [RelayCommand]
    private void CancelModelDownload() => _modelCancellation?.Cancel();

    /// <summary>Removes a model from disk and memory. Returns false if it is in use.</summary>
    public bool DeleteModel(SpeechModel model)
    {
        if (model.IsCloud || IsJobRunning || IsDownloadingModel) return false;
        _transcriber.Unload();
        _models.Delete(model);
        IsModelInstalled = IsInstalled(SelectedModel);
        ModelsChanged?.Invoke();
        return true;
    }

    // ---------- Recording ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecorderIdle))]
    private bool _isRecording;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecorderIdle))]
    private bool _isSaving;

    [ObservableProperty]
    private string _savingText = "";

    [ObservableProperty]
    private string _recordingTimeText = "0:00";

    [ObservableProperty]
    private double _inputLevel;

    public bool IsRecorderIdle => !IsRecording && !IsSaving;

    [RelayCommand]
    private void StartRecording()
    {
        if (IsRecording || IsSaving) return;
        PausePlayback();
        StopSpeaking();
        try
        {
            _recorder.Start(Settings.MicrophoneDevice);
        }
        catch (Exception exception)
        {
            Dialogs.Error("Recording could not start.\n\n" + exception.Message +
                          "\n\nCheck that a microphone is connected and that desktop apps may use it " +
                          "(Windows Settings › Privacy & security › Microphone).");
            return;
        }
        _recordingStartedAt = DateTimeOffset.Now;
        RecordingTimeText = "0:00";
        InputLevel = 0;
        IsRecording = true;
        _recordingTimer.Start();
    }

    [RelayCommand]
    private async Task StopRecordingAsync()
    {
        if (!IsRecording) return;
        _recordingTimer.Stop();
        IsRecording = false;
        IsSaving = true;
        SavingText = "Saving recording…";
        try
        {
            var audio = await _recorder.StopAsync(NewBaseName("rec"));
            var title = "Recording " + _recordingStartedAt.ToString("d MMM yyyy HH:mm");
            AddRecording(_repository.Insert(title, _recordingStartedAt, audio.DurationMs, audio.Path));
            ShowToast("Recording saved. Click Transcribe when you are ready.");
        }
        catch (Exception exception)
        {
            Dialogs.Error("The recording could not be saved.\n\n" + exception.Message);
        }
        finally
        {
            IsSaving = false;
            InputLevel = 0;
        }
    }

    [RelayCommand]
    private async Task DiscardRecordingAsync()
    {
        if (!IsRecording) return;
        if (_recorder.Elapsed > TimeSpan.FromSeconds(10) &&
            !Dialogs.Confirm("Discard this recording? It will not be saved.", "Discard recording")) return;
        _recordingTimer.Stop();
        IsRecording = false;
        InputLevel = 0;
        await _recorder.DiscardAsync();
    }

    private void AddRecording(RecordingRow row)
    {
        var item = new RecordingItemViewModel(row);
        Recordings.Insert(0, item);
        SearchQuery = "";
        SelectedRecording = item;
    }

    private static string NewBaseName(string prefix) =>
        $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";

    // ---------- Import ----------

    [RelayCommand]
    private Task ImportAsync() => ImportFilesAsync(Dialogs.PickAudioFiles());

    public async Task ImportFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (IsSaving)
        {
            ShowToast("Please wait until the current import finishes.");
            return;
        }
        IsSaving = true;
        _importCancellation = new CancellationTokenSource();
        var token = _importCancellation.Token;
        var failures = new List<string>();
        var imported = 0;
        try
        {
            for (var index = 0; index < paths.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var path = paths[index];
                var what = AudioTools.IsVideo(path) ? "Extracting audio from video" : "Importing audio";
                SavingText = paths.Count == 1 ? what + "…" : $"{what} ({index + 1} of {paths.Count})…";
                try
                {
                    var (stored, duration) = await Task.Run(() =>
                    {
                        var length = AudioTools.GetDuration(path);
                        if (length <= TimeSpan.Zero) throw new InvalidDataException("The file contains no audio.");
                        return (AudioTools.StoreImport(path, NewBaseName("import"), token), length);
                    }, token);
                    AddRecording(_repository.Insert(
                        Path.GetFileNameWithoutExtension(path), DateTimeOffset.Now, (long)duration.TotalMilliseconds, stored));
                    imported++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"{Path.GetFileName(path)}: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsSaving = false;
            _importCancellation.Dispose();
            _importCancellation = null;
        }

        if (imported > 0) ShowToast(imported == 1 ? "Audio imported." : $"{imported} files imported.");
        if (failures.Count > 0) Dialogs.Error("Some files could not be imported:\n\n" + string.Join("\n", failures));
    }

    [RelayCommand]
    private void CancelImport() => _importCancellation?.Cancel();

    // ---------- Playback ----------

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private double _playbackProgress;

    [ObservableProperty]
    private string _playbackPositionText = "0:00";

    [ObservableProperty]
    private float[]? _waveformLevels;

    public string PlayerDurationText => SelectedRecording == null ? "0:00" : SelectedRecording.DurationText;

    private TimeSpan SelectedDuration =>
        _player?.Duration ?? TimeSpan.FromMilliseconds(SelectedRecording?.DurationMs ?? 0);

    private void LoadWaveform(RecordingItemViewModel? item)
    {
        _waveformCancellation?.Cancel();
        WaveformLevels = null;
        if (item?.AudioPath is not { } path) return;
        if (_waveforms.TryGetValue(item.Id, out var cached))
        {
            WaveformLevels = cached;
            return;
        }

        var cancellation = _waveformCancellation = new CancellationTokenSource();
        Task.Run(() => AudioTools.Waveform(path, WaveformBars, cancellation.Token), cancellation.Token)
            .ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully)
                {
                    _waveforms[item.Id] = task.Result;
                    if (SelectedRecording == item) WaveformLevels = task.Result;
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (SelectedRecording?.AudioPath is not { } path) return;
        if (IsPlaying)
        {
            PausePlayback();
            return;
        }
        StopSpeaking();
        try
        {
            if (_player == null)
            {
                _player = new AudioPlayer(path);
                _player.Stopped += OnPlayerStopped;
                _player.Position = _pendingSeek;
            }
            _player.Play();
            IsPlaying = true;
            _playbackTimer.Start();
        }
        catch (Exception exception)
        {
            ResetPlayer();
            Dialogs.Error("This audio cannot be played.\n\n" + exception.Message);
        }
    }

    private void OnPlayerStopped(Exception? error)
    {
        _dispatcher.BeginInvoke(() =>
        {
            IsPlaying = false;
            _playbackTimer.Stop();
            UpdatePlaybackPosition();
            if (error != null) ShowToast("Playback stopped: " + error.Message);
        });
    }

    [RelayCommand]
    private void Seek(double fraction)
    {
        var target = TimeSpan.FromTicks((long)(SelectedDuration.Ticks * Math.Clamp(fraction, 0, 1)));
        if (_player != null) _player.Position = target;
        else _pendingSeek = target;
        UpdatePlaybackPosition();
    }

    [RelayCommand]
    private void Skip(string seconds)
    {
        var current = _player?.Position ?? _pendingSeek;
        var target = current + TimeSpan.FromSeconds(double.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture));
        var duration = SelectedDuration;
        if (duration <= TimeSpan.Zero) return;
        Seek(target.TotalMilliseconds / duration.TotalMilliseconds);
    }

    private void UpdatePlaybackPosition()
    {
        var position = _player?.Position ?? _pendingSeek;
        var duration = SelectedDuration;
        PlaybackProgress = duration > TimeSpan.Zero ? position.TotalMilliseconds / duration.TotalMilliseconds : 0;
        PlaybackPositionText = RecordingItemViewModel.FormatTime(position);
    }

    private void PausePlayback()
    {
        _player?.Pause();
        IsPlaying = false;
        _playbackTimer.Stop();
    }

    private void ResetPlayer()
    {
        _playbackTimer.Stop();
        if (_player != null)
        {
            _player.Stopped -= OnPlayerStopped;
            _player.Dispose();
            _player = null;
        }
        _pendingSeek = TimeSpan.Zero;
        IsPlaying = false;
        UpdatePlaybackPosition();
        OnPropertyChanged(nameof(PlayerDurationText));
    }

    // ---------- Transcription ----------

    public bool CanTranscribe =>
        SelectedRecording is { HasAudio: true, IsTranscribing: false } && IsModelInstalled && !IsJobRunning;

    [RelayCommand]
    private async Task TranscribeAsync()
    {
        var item = SelectedRecording;
        if (item?.AudioPath is not { } audioPath) return;
        if (!IsModelInstalled)
        {
            ShowToast(MissingEngineText);
            return;
        }
        if (_activeJob != null)
        {
            ShowToast($"Please wait: \"{_activeJob.Title}\" is being transcribed.");
            return;
        }
        if (item.HasTranscript && !Dialogs.Confirm(
                "Transcribe this recording again? The current transcript, including your edits, will be replaced.",
                "Transcribe again")) return;

        if (SelectedModel.IsCloud && !Dialogs.Confirm(
                $"This uploads a copy of this recording to {SelectedModel.ProviderName} for transcription. " +
                "The provider may charge your account and will process the audio under its own terms. " +
                "Your API key is sent to the provider with the audio; RunaAI servers do not receive either. Continue?",
                "Use cloud transcription")) return;

        var cancellation = _jobCancellation = new CancellationTokenSource();
        _activeJob = item;
        _jobStopwatch = Stopwatch.StartNew();
        item.Error = null;
        item.PartialText = "";
        item.Progress = 0;
        item.Elapsed = TimeSpan.Zero;
        item.IsProgressIndeterminate = true;
        item.StageText = SelectedModel.IsCloud
            ? SelectedModel.IsStreaming ? "Connecting to cloud provider…" : "Uploading audio to cloud provider…"
            : "Preparing audio…";
        item.IsTranscribing = true;
        if (SelectedRecording == item) IsEditing = false;
        RefreshJobState();
        _jobTimer.Start();

        var model = SelectedModel;
        var useGpu = GpuEnabledThisSession && model.SupportsGpu;
        var estimate = Settings.SpeedEstimate(model, useGpu);
        try
        {
            Action<TranscriptionProgress> onProgress =
                progress => _dispatcher.BeginInvoke(() => ApplyProgress(item, progress));
            var result = model.IsCloud
                ? await _cloudTranscriber.TranscribeAsync(audioPath, model, Settings, onProgress, cancellation.Token)
                : await _transcriber.TranscribeAsync(audioPath, model, useGpu, estimate, onProgress, cancellation.Token);

            var now = DateTimeOffset.Now;
            _repository.UpdateTranscript(item.Id, result.Text, now, model.Id);
            item.Transcript = result.Text;
            item.TranscribedAt = now.LocalDateTime;
            item.EngineId = model.Id;
            if (!model.IsCloud) RememberSpeed(model, useGpu, result.MsPerAudioSecond);
            if (result.Text.Length == 0)
            {
                item.Error = "No speech was recognised in this recording.";
                ShowToast(item.Error);
            }
            else
            {
                ShowToast($"\"{item.Title}\" transcribed in {RecordingItemViewModel.FormatTime(_jobStopwatch.Elapsed)}.");
            }
            if (result.Warning is not null) Dialogs.Error(result.Warning, "Cloud file cleanup");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Transcription cancelled.");
        }
        catch (Exception exception)
        {
            item.Error = exception.Message;
            Dialogs.Error("Transcription failed.\n\n" + exception.Message);
        }
        finally
        {
            _jobTimer.Stop();
            item.IsTranscribing = false;
            item.PartialText = "";
            _activeJob = null;
            _jobCancellation = null;
            cancellation.Dispose();
            RefreshJobState();
        }
    }

    private void ApplyProgress(RecordingItemViewModel item, TranscriptionProgress progress)
    {
        if (!item.IsTranscribing || _activeJob != item) return;
        item.IsProgressIndeterminate = progress.Stage != TranscriptionStage.Transcribing;
        item.StageText = progress.Stage switch
        {
            TranscriptionStage.PreparingAudio => "Preparing audio…",
            TranscriptionStage.LoadingModel => "Loading the speech model…",
            TranscriptionStage.WaitingForProvider => "Waiting for cloud provider…",
            _ => "Transcribing…",
        };
        item.Progress = Math.Max(item.Progress, progress.Fraction);
        if (progress.PartialText.Length > 0) item.PartialText = progress.PartialText;
    }

    private void RememberSpeed(SpeechModel model, bool useGpu, double measured)
    {
        if (measured <= 0 || double.IsNaN(measured)) return;
        // The GPU runtime may have fallen back to CPU, so trust what actually loaded.
        var onGpu = useGpu && Transcriber.LoadedRuntime?.StartsWith("GPU", StringComparison.Ordinal) == true;
        Settings.RememberSpeed(model, onGpu, measured);
        try { Settings.Save(); } catch (IOException) { }
    }

    [RelayCommand]
    private void CancelTranscription()
    {
        if (_jobCancellation == null) return;
        _jobCancellation.Cancel();
        if (_activeJob != null) _activeJob.StageText = "Stopping…";
    }

    private void RefreshJobState()
    {
        OnPropertyChanged(nameof(IsJobRunning));
        OnPropertyChanged(nameof(CanTranscribe));
    }

    // ---------- Transcript ----------

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editText = "";

    [ObservableProperty]
    private bool _isSpeaking;

    [RelayCommand]
    private void EditTranscript()
    {
        if (SelectedRecording is not { IsTranscribing: false } item) return;
        StopSpeaking();
        EditText = item.Transcript;
        IsEditing = true;
    }

    [RelayCommand]
    private void SaveTranscript()
    {
        if (SelectedRecording is not { } item || !IsEditing) return;
        var text = EditText.Trim();
        _repository.UpdateTranscript(item.Id, text, null);
        item.Transcript = text;
        IsEditing = false;
        ShowToast("Transcript saved.");
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private void CopyTranscript()
    {
        if (SelectedRecording is not { HasTranscript: true } item) return;
        try
        {
            Clipboard.SetText(item.Transcript);
            ShowToast("Transcript copied.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowToast("The clipboard is busy. Please try again.");
        }
    }

    [RelayCommand]
    private void ReadAloud()
    {
        if (IsSpeaking)
        {
            StopSpeaking();
            return;
        }
        if (SelectedRecording is not { HasTranscript: true } item) return;
        try
        {
            if (_speaker == null)
            {
                _speaker = new LatvianSpeaker();
                _speaker.Completed += () => _dispatcher.BeginInvoke(() => IsSpeaking = false);
            }
            PausePlayback();
            _speaker.Speak(item.Transcript);
            IsSpeaking = true;
        }
        catch (Exception exception)
        {
            Dialogs.Error(exception.Message, "Read aloud");
        }
    }

    private void StopSpeaking()
    {
        if (!IsSpeaking) return;
        _speaker?.Stop();
        IsSpeaking = false;
    }

    [RelayCommand]
    private void ExportTranscript()
    {
        if (SelectedRecording is not { HasTranscript: true } item) return;
        var path = Dialogs.PickSavePath("Export transcript", SafeFileName(item.Title), DocumentExporter.SaveFilter);
        if (path == null) return;
        try
        {
            DocumentExporter.Save(path, item.Title, item.CreatedAt, item.Transcript);
            ShowToast("Exported to " + Path.GetFileName(path));
        }
        catch (Exception exception)
        {
            Dialogs.Error("The transcript could not be exported.\n\n" + exception.Message);
        }
    }

    [RelayCommand]
    private void PrintTranscript()
    {
        if (SelectedRecording is not { HasTranscript: true } item) return;
        try
        {
            DocumentExporter.Print(item.Title, item.CreatedAt, item.Transcript);
        }
        catch (Exception exception)
        {
            Dialogs.Error("Printing failed.\n\n" + exception.Message);
        }
    }

    // ---------- Rename ----------

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameText = "";

    [RelayCommand]
    private void StartRename()
    {
        if (SelectedRecording is not { } item) return;
        RenameText = item.Title;
        IsRenaming = true;
    }

    [RelayCommand]
    private void CommitRename()
    {
        if (!IsRenaming) return;
        IsRenaming = false;
        if (SelectedRecording is not { } item) return;
        var title = RenameText.Trim();
        if (title.Length == 0 || title == item.Title) return;
        _repository.UpdateTitle(item.Id, title);
        item.Title = title;
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    // ---------- Audio file actions ----------

    [RelayCommand]
    private void SaveAudioAs()
    {
        if (SelectedRecording is not { AudioPath: { } source } item) return;
        var extension = Path.GetExtension(source);
        var target = Dialogs.PickSavePath("Save audio", SafeFileName(item.Title) + extension,
            $"{extension.TrimStart('.').ToUpperInvariant()} audio|*{extension}");
        if (target == null) return;
        try
        {
            File.Copy(source, target, overwrite: true);
            ShowToast("Audio saved to " + Path.GetFileName(target));
        }
        catch (Exception exception)
        {
            Dialogs.Error("The audio could not be saved.\n\n" + exception.Message);
        }
    }

    [RelayCommand]
    private void CopyAudio()
    {
        if (SelectedRecording?.AudioPath is not { } path) return;
        try
        {
            Clipboard.SetFileDropList([path]);
            ShowToast("Audio file copied. Paste it into Teams, Outlook or a folder.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowToast("The clipboard is busy. Please try again.");
        }
    }

    [RelayCommand]
    private void ShowAudioInFolder()
    {
        if (SelectedRecording?.AudioPath is not { } path) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void DeleteAudio()
    {
        if (SelectedRecording is not { HasAudio: true } item) return;
        if (!Dialogs.Confirm("Delete the audio of this recording? The transcript is kept.", "Delete audio")) return;
        DeleteAudioOf([item]);
    }

    [RelayCommand]
    private void DeleteRecording()
    {
        if (SelectedRecording is not { } item) return;
        if (!Dialogs.Confirm($"Delete \"{item.Title}\" with its audio and transcript?", "Delete recording")) return;
        DeleteRecordings([item]);
    }

    [RelayCommand]
    private void DeleteSelectedAudio()
    {
        var items = SelectedItems().Where(item => item.HasAudio).ToList();
        if (items.Count == 0)
        {
            ShowToast("The selected recordings have no audio left.");
            return;
        }
        if (!Dialogs.Confirm($"Delete the audio of {items.Count} recording(s)? Their transcripts are kept.", "Delete audio")) return;
        DeleteAudioOf(items);
    }

    [RelayCommand]
    private void DeleteSelectedRecordings()
    {
        var items = SelectedItems();
        if (items.Count == 0) return;
        if (!Dialogs.Confirm($"Delete {items.Count} recording(s) with their audio and transcripts?", "Delete recordings")) return;
        DeleteRecordings(items);
    }

    private void DeleteAudioOf(List<RecordingItemViewModel> items)
    {
        var skipped = 0;
        foreach (var item in items)
        {
            if (item == _activeJob)
            {
                skipped++;
                continue;
            }
            if (item == SelectedRecording) ResetPlayer();
            AudioTools.TryDelete(item.AudioPath);
            _repository.ClearAudio(item.Id);
            _waveforms.Remove(item.Id);
            item.AudioPath = null;
            if (item == SelectedRecording) WaveformLevels = null;
        }
        ShowToast(skipped > 0 ? "Audio deleted, except for the recording being transcribed." : "Audio deleted.");
    }

    private void DeleteRecordings(List<RecordingItemViewModel> items)
    {
        var skipped = 0;
        var index = SelectedRecording == null ? 0 : Recordings.IndexOf(SelectedRecording);
        foreach (var item in items)
        {
            if (item == _activeJob)
            {
                skipped++;
                continue;
            }
            if (item == SelectedRecording) ResetPlayer();
            AudioTools.TryDelete(item.AudioPath);
            _repository.Delete(item.Id);
            _waveforms.Remove(item.Id);
            Recordings.Remove(item);
        }
        if (SelectedRecording == null || !Recordings.Contains(SelectedRecording))
        {
            SelectedRecording = Recordings.Count == 0 ? null : Recordings[Math.Clamp(index, 0, Recordings.Count - 1)];
        }
        ShowToast(skipped > 0 ? "Deleted, except for the recording being transcribed." : "Deleted.");
    }

    private static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim();
        return cleaned.Length == 0 ? "RunaAI" : cleaned;
    }

    // ---------- Lifetime ----------

    /// <summary>Asks before closing while work would be lost.</summary>
    public bool ConfirmClose()
    {
        if (IsRecording && !Dialogs.Confirm("A recording is in progress and will be lost. Close RunaAI?", "Close RunaAI")) return false;
        if (IsJobRunning && !Dialogs.Confirm("A transcription is running and will be stopped. Close RunaAI?", "Close RunaAI")) return false;
        return true;
    }

    public void Dispose()
    {
        _jobCancellation?.Cancel();
        _modelCancellation?.Cancel();
        _importCancellation?.Cancel();
        _waveformCancellation?.Cancel();
        if (_recorder.IsRecording) _recorder.DiscardAsync().Wait(TimeSpan.FromSeconds(2));
        ResetPlayer();
        _speaker?.Dispose();
    }
}
