using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using RunaAI.Desktop.Services;

namespace RunaAI.Desktop.ViewModels;

public enum RecordingStatus
{
    NotTranscribed,
    Transcribing,
    Transcribed,
    Failed,
}

public sealed partial class RecordingItemViewModel : ObservableObject
{
    public RecordingItemViewModel(RecordingRow row)
    {
        Id = row.Id;
        _title = row.Title;
        CreatedAt = row.CreatedAt.ToLocalTime().DateTime;
        DurationMs = row.DurationMs;
        _audioPath = row.AudioPath is { } path && File.Exists(path) ? path : null;
        _transcript = row.Transcript;
        _transcribedAt = row.TranscribedAt?.ToLocalTime().DateTime;
        _engineId = row.EngineId;
    }

    public long Id { get; }
    public DateTime CreatedAt { get; }
    public long DurationMs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchText))]
    private string _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAudio), nameof(AudioInfo))]
    private string? _audioPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranscript), nameof(Preview), nameof(Status), nameof(SearchText), nameof(WordCount))]
    private string _transcript;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranscribedInfo))]
    private DateTime? _transcribedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranscribedInfo))]
    private string? _engineId;

    public string TranscribedInfo
    {
        get
        {
            if (TranscribedAt is not { } at) return "";
            var text = "Transcribed " + at.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
            return SpeechModels.Find(EngineId) is { } model ? $"{text} · {model.ShortName}" : text;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(Preview))]
    private bool _isTranscribing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double _progress;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private string _stageText = "";

    [ObservableProperty]
    private string _partialText = "";

    [ObservableProperty]
    private TimeSpan _elapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    private string? _error;

    public bool HasAudio => AudioPath != null;
    public bool HasTranscript => !string.IsNullOrWhiteSpace(Transcript);

    public RecordingStatus Status =>
        IsTranscribing ? RecordingStatus.Transcribing
        : HasTranscript ? RecordingStatus.Transcribed
        : Error != null ? RecordingStatus.Failed
        : RecordingStatus.NotTranscribed;

    public string ProgressText => $"{Math.Round(Progress * 100)}%";

    public string DateText => CreatedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
    public string DurationText => FormatTime(TimeSpan.FromMilliseconds(DurationMs));

    public string Preview => HasTranscript
        ? Transcript.Length > 140 ? Transcript[..140].TrimEnd() + "…" : Transcript
        : "";

    public int WordCount => HasTranscript
        ? Transcript.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length
        : 0;

    public string AudioInfo
    {
        get
        {
            if (AudioPath == null) return "Audio deleted";
            try
            {
                var file = new FileInfo(AudioPath);
                return $"{Path.GetExtension(AudioPath).TrimStart('.').ToUpperInvariant()} · {FormatSize(file.Length)}";
            }
            catch (IOException)
            {
                return "";
            }
        }
    }

    public string SearchText => Title + "\n" + Transcript;

    public static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}
