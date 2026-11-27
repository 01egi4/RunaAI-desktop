using System.IO;
using NAudio.Wave;

namespace RunaAI.Desktop.Services;

public sealed record SavedAudio(string Path, long DurationMs);

public sealed record MicrophoneInfo(int Device, string Name);

public sealed class AudioRecorder
{
    private static readonly WaveFormat RecordingFormat = new(44_100, 16, 1);

    private WaveInEvent? _input;
    private WaveFileWriter? _writer;
    private string? _wavPath;
    private long _bytesWritten;
    private TaskCompletionSource<Exception?>? _stopped;

    public bool IsRecording => _input != null;

    /// <summary>Raised on a background thread with a perceptual level in 0..1.</summary>
    public event Action<float>? LevelChanged;

    /// <summary>Raised when recording stops unexpectedly, e.g. the microphone was unplugged.</summary>
    public event Action<Exception>? Failed;

    public static IReadOnlyList<MicrophoneInfo> Microphones()
    {
        var list = new List<MicrophoneInfo> { new(-1, "Windows default microphone") };
        for (var device = 0; device < WaveInEvent.DeviceCount; device++)
        {
            list.Add(new MicrophoneInfo(device, WaveInEvent.GetCapabilities(device).ProductName));
        }
        return list;
    }

    public TimeSpan Elapsed => TimeSpan.FromSeconds(_bytesWritten / (double)RecordingFormat.AverageBytesPerSecond);

    public void Start(int device)
    {
        if (IsRecording) throw new InvalidOperationException("Already recording.");
        if (WaveInEvent.DeviceCount == 0) throw new InvalidOperationException("No microphone was found.");

        _wavPath = AppPaths.NewTempFile(".wav");
        _writer = new WaveFileWriter(_wavPath, RecordingFormat);
        _bytesWritten = 0;
        _stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new WaveInEvent
        {
            DeviceNumber = device < WaveInEvent.DeviceCount ? device : -1,
            WaveFormat = RecordingFormat,
            BufferMilliseconds = 50,
        };
        input.DataAvailable += OnData;
        input.RecordingStopped += OnStopped;
        _input = input;
        try
        {
            input.StartRecording();
        }
        catch
        {
            Cleanup();
            AudioTools.TryDelete(_wavPath);
            throw;
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        _writer?.Write(e.Buffer, 0, e.BytesRecorded);
        Interlocked.Add(ref _bytesWritten, e.BytesRecorded);

        double sum = 0;
        var samples = e.BytesRecorded / 2;
        for (var index = 0; index < samples; index++)
        {
            var value = BitConverter.ToInt16(e.Buffer, index * 2) / 32768.0;
            sum += value * value;
        }
        var rms = samples == 0 ? 0 : Math.Sqrt(sum / samples);
        var decibels = 20 * Math.Log10(Math.Max(rms, 1e-5));
        LevelChanged?.Invoke((float)Math.Clamp((decibels + 60) / 60, 0, 1));
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        var stopped = _stopped;
        if (e.Exception != null && stopped?.Task.IsCompleted == false && _input != null && !_stopping)
        {
            Failed?.Invoke(e.Exception);
        }
        stopped?.TrySetResult(e.Exception);
    }

    private bool _stopping;

    /// <summary>Stops recording and stores the audio as M4A in the recordings folder.</summary>
    public async Task<SavedAudio> StopAsync(string baseName)
    {
        var wav = await StopInternalAsync();
        var durationMs = (long)(new FileInfo(wav).Length - 44) * 1000 / RecordingFormat.AverageBytesPerSecond;
        if (durationMs < 300)
        {
            AudioTools.TryDelete(wav);
            throw new InvalidOperationException("The recording is too short.");
        }
        var path = await Task.Run(() => AudioTools.CompressRecording(wav, baseName));
        return new SavedAudio(path, durationMs);
    }

    public async Task DiscardAsync()
    {
        if (!IsRecording) return;
        AudioTools.TryDelete(await StopInternalAsync());
    }

    private async Task<string> StopInternalAsync()
    {
        var input = _input ?? throw new InvalidOperationException("Not recording.");
        _stopping = true;
        input.StopRecording();
        await _stopped!.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var path = _wavPath!;
        Cleanup();
        return path;
    }

    private void Cleanup()
    {
        if (_input != null)
        {
            _input.DataAvailable -= OnData;
            _input.RecordingStopped -= OnStopped;
            _input.Dispose();
        }
        _writer?.Dispose();
        _input = null;
        _writer = null;
        _stopping = false;
    }
}
