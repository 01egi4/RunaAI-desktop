using System.IO;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RunaAI.Desktop.Services;

public static class AudioTools
{
    public const int SpeechSampleRate = 16_000;
    private const int AacBitRate = 96_000;

    private static readonly HashSet<string> UncompressedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".wav", ".wave", ".aif", ".aiff" };

    public static readonly string[] AudioExtensions =
    [
        ".m4a", ".mp3", ".wav", ".wave", ".aac", ".wma", ".flac", ".amr", ".aif", ".aiff", ".ogg", ".opus",
    ];

    /// <summary>Video containers: only the first audio track is extracted; the video is never stored.</summary>
    public static readonly string[] VideoExtensions =
    [
        ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".3gp", ".3g2", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts",
    ];

    public static IEnumerable<string> ImportExtensions => AudioExtensions.Concat(VideoExtensions);

    public static bool IsVideo(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string ImportFilter =>
        "Audio and video files|" + Patterns(ImportExtensions) +
        "|Audio files|" + Patterns(AudioExtensions) +
        "|Video files (audio is extracted)|" + Patterns(VideoExtensions) +
        "|All files|*.*";

    private static string Patterns(IEnumerable<string> extensions) => string.Join(';', extensions.Select(extension => "*" + extension));

    public static void Startup() => MediaFoundationApi.Startup();

    public static TimeSpan GetDuration(string path)
    {
        using var reader = OpenReader(path);
        return reader.TotalTime;
    }

    /// <summary>Decodes any audio Windows can read into 16 kHz mono float samples for Whisper.</summary>
    public static float[] DecodeToSpeechSamples(string path, CancellationToken cancellationToken)
    {
        using var reader = OpenReader(path);
        ISampleProvider source = new MonoMixSampleProvider(reader.ToSampleProvider());
        if (source.WaveFormat.SampleRate != SpeechSampleRate)
        {
            source = new WdlResamplingSampleProvider(source, SpeechSampleRate);
        }

        var estimated = (int)Math.Min(int.MaxValue / 2, reader.TotalTime.TotalSeconds * SpeechSampleRate + SpeechSampleRate);
        var samples = new List<float>(Math.Max(estimated, SpeechSampleRate));
        var buffer = new float[SpeechSampleRate];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            samples.AddRange(buffer.AsSpan(0, read));
        }
        if (samples.Count == 0) throw new InvalidDataException("This file contains no decodable audio.");
        return [.. samples];
    }

    /// <summary>Loudness bars in 0..1 for drawing the waveform, computed without loading the whole file.</summary>
    public static float[] Waveform(string path, int bars, CancellationToken cancellationToken)
    {
        using var reader = OpenReader(path);
        var source = new MonoMixSampleProvider(reader.ToSampleProvider());
        var totalFrames = Math.Max(1L, (long)(reader.TotalTime.TotalSeconds * source.WaveFormat.SampleRate));
        var sums = new double[bars];
        var counts = new long[bars];
        var buffer = new float[source.WaveFormat.SampleRate];
        long position = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var index = 0; index < read; index++, position++)
            {
                var bar = (int)Math.Min(bars - 1, position * bars / totalFrames);
                sums[bar] += buffer[index] * buffer[index];
                counts[bar]++;
            }
        }

        var levels = new float[bars];
        for (var bar = 0; bar < bars; bar++)
        {
            levels[bar] = counts[bar] == 0 ? 0f : (float)Math.Sqrt(sums[bar] / counts[bar]);
        }
        var loudest = levels.Max();
        if (loudest <= 0f) return levels;
        for (var bar = 0; bar < bars; bar++)
        {
            levels[bar] = (float)Math.Sqrt(levels[bar] / loudest);
        }
        return levels;
    }

    /// <summary>
    /// Stores an imported file in the recordings folder. Compressed audio is copied as-is; uncompressed
    /// audio is converted to AAC (M4A) to save space; for videos only the audio track is kept.
    /// </summary>
    public static string StoreImport(string sourcePath, string baseName, CancellationToken cancellationToken)
    {
        if (IsVideo(sourcePath)) return ExtractAudio(sourcePath, baseName, cancellationToken);

        var extension = Path.GetExtension(sourcePath);
        if (UncompressedExtensions.Contains(extension))
        {
            var m4a = Path.Combine(AppPaths.Recordings, baseName + ".m4a");
            try
            {
                using var reader = OpenReader(sourcePath);
                EncodeToM4a(reader, m4a, cancellationToken);
                return m4a;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                TryDelete(m4a);
            }
            catch (OperationCanceledException)
            {
                TryDelete(m4a);
                throw;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var target = Path.Combine(AppPaths.Recordings, baseName + extension.ToLowerInvariant());
        File.Copy(sourcePath, target, overwrite: false);
        return target;
    }

    /// <summary>
    /// Extracts the audio track of a video to M4A, or to a compact 16 kHz mono WAV if this Windows
    /// edition has no AAC encoder.
    /// </summary>
    private static string ExtractAudio(string videoPath, string baseName, CancellationToken cancellationToken)
    {
        var m4a = Path.Combine(AppPaths.Recordings, baseName + ".m4a");
        try
        {
            using var reader = OpenReader(videoPath);
            EncodeToM4a(reader, m4a, cancellationToken);
            return m4a;
        }
        catch (InvalidDataException)
        {
            TryDelete(m4a);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryDelete(m4a);
            throw;
        }
        catch (Exception)
        {
            TryDelete(m4a);
        }

        var wav = Path.Combine(AppPaths.Recordings, baseName + ".wav");
        try
        {
            using var reader = OpenReader(videoPath);
            ISampleProvider samples = new MonoMixSampleProvider(reader.ToSampleProvider());
            if (samples.WaveFormat.SampleRate != SpeechSampleRate)
            {
                samples = new WdlResamplingSampleProvider(samples, SpeechSampleRate);
            }
            WaveFileWriter.CreateWaveFile16(wav, new CancellingSampleProvider(samples, cancellationToken));
            return wav;
        }
        catch
        {
            TryDelete(wav);
            throw;
        }
    }

    /// <summary>Converts a recorded WAV to AAC (M4A). Returns the WAV path if this Windows edition has no AAC encoder.</summary>
    public static string CompressRecording(string wavPath, string baseName)
    {
        var m4a = Path.Combine(AppPaths.Recordings, baseName + ".m4a");
        try
        {
            using (var reader = new WaveFileReader(wavPath))
            {
                EncodeToM4a(reader, m4a);
            }
            TryDelete(wavPath);
            return m4a;
        }
        catch (Exception)
        {
            TryDelete(m4a);
            var wav = Path.Combine(AppPaths.Recordings, baseName + ".wav");
            File.Move(wavPath, wav);
            return wav;
        }
    }

    private static void EncodeToM4a(WaveStream source, string target, CancellationToken cancellationToken = default)
    {
        // The Windows AAC encoder accepts 16-bit PCM at 44.1 or 48 kHz.
        ISampleProvider samples = new MonoMixSampleProvider(source.ToSampleProvider());
        if (samples.WaveFormat.SampleRate is not (44_100 or 48_000))
        {
            samples = new WdlResamplingSampleProvider(samples, 44_100);
        }
        if (cancellationToken.CanBeCanceled) samples = new CancellingSampleProvider(samples, cancellationToken);
        MediaFoundationEncoder.EncodeToAac(samples.ToWaveProvider16(), target, AacBitRate);
    }

    public static WaveStream OpenReader(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The audio file could not be found.", path);
        try
        {
            return new MediaFoundationReader(path);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            throw new InvalidDataException(IsVideo(path)
                ? $"No audio could be read from \"{Path.GetFileName(path)}\". The video may have no sound track, or Windows lacks a codec for its format."
                : $"Windows cannot decode \"{Path.GetFileName(path)}\". Try converting it to MP3, M4A or WAV.", exception);
        }
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Stops long conversions promptly when the user cancels.</summary>
    private sealed class CancellingSampleProvider(ISampleProvider source, CancellationToken cancellationToken) : ISampleProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return source.Read(buffer, offset, count);
        }
    }

    /// <summary>Averages all channels into one.</summary>
    private sealed class MonoMixSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _buffer = [];

        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            if (_channels == 1) return source.Read(buffer, offset, count);
            var needed = count * _channels;
            if (_buffer.Length < needed) _buffer = new float[needed];
            var read = source.Read(_buffer, 0, needed);
            var frames = read / _channels;
            for (var frame = 0; frame < frames; frame++)
            {
                float sum = 0;
                for (var channel = 0; channel < _channels; channel++) sum += _buffer[frame * _channels + channel];
                buffer[offset + frame] = sum / _channels;
            }
            return frames;
        }
    }
}
