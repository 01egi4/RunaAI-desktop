using NAudio.Wave;

namespace RunaAI.Desktop.Services;

public sealed class AudioPlayer : IDisposable
{
    private readonly WaveStream _reader;
    private readonly WaveOutEvent _output;
    private bool _disposed;

    public AudioPlayer(string path)
    {
        _reader = AudioTools.OpenReader(path);
        _output = new WaveOutEvent { DesiredLatency = 150 };
        _output.Init(_reader);
        _output.PlaybackStopped += OnPlaybackStopped;
    }

    /// <summary>Raised on the UI thread when playback reaches the end or fails.</summary>
    public event Action<Exception?>? Stopped;

    public TimeSpan Duration => _reader.TotalTime;

    public TimeSpan Position
    {
        get => _disposed ? TimeSpan.Zero : _reader.CurrentTime;
        set => _reader.CurrentTime = value < TimeSpan.Zero ? TimeSpan.Zero : value > Duration ? Duration : value;
    }

    public bool IsPlaying => !_disposed && _output.PlaybackState == PlaybackState.Playing;

    public void Play()
    {
        if (Position >= Duration - TimeSpan.FromMilliseconds(50)) Position = TimeSpan.Zero;
        _output.Play();
    }

    public void Pause() => _output.Pause();

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed) return;
        if (e.Exception == null && _reader.CurrentTime >= _reader.TotalTime - TimeSpan.FromMilliseconds(200))
        {
            _reader.CurrentTime = TimeSpan.Zero;
        }
        Stopped?.Invoke(e.Exception);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _output.PlaybackStopped -= OnPlaybackStopped;
        _output.Dispose();
        _reader.Dispose();
    }
}
