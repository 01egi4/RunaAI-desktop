using System.Diagnostics;
using System.Text;
using SherpaOnnx;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace RunaAI.Desktop.Services;

public enum TranscriptionStage
{
    PreparingAudio,
    LoadingModel,
    WaitingForProvider,
    Transcribing,
}

public sealed record TranscriptionProgress(TranscriptionStage Stage, double Fraction, string PartialText);

public sealed record TranscriptionResult(string Text, double MsPerAudioSecond, string? Warning = null);

/// <summary>Runs one transcription at a time with whichever offline engine the chosen model needs.</summary>
public sealed class Transcriber : IDisposable
{
    private const double MaxEstimate = 0.97;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private WhisperFactory? _whisper;
    private string? _whisperPath;
    private OfflineRecognizer? _parakeet;

    /// <summary>Selects the Whisper native runtime. Must be called before the first transcription in this process.</summary>
    public static void ConfigureRuntime(bool useGpu)
    {
        RuntimeOptions.RuntimeLibraryOrder = useGpu
            ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
            : [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    /// <summary>The Whisper native runtime actually in use, or null before a Whisper model is first loaded.</summary>
    public static string? LoadedRuntime => RuntimeOptions.LoadedLibrary switch
    {
        null => null,
        RuntimeLibrary.Vulkan => "GPU (Vulkan)",
        RuntimeLibrary.Cpu => "CPU",
        RuntimeLibrary.CpuNoAvx => "CPU (no AVX)",
        var other => other.ToString(),
    };

    public async Task<TranscriptionResult> TranscribeAsync(
        string audioPath,
        SpeechModel model,
        bool useGpu,
        double estimatedMsPerAudioSecond,
        Action<TranscriptionProgress> report,
        CancellationToken cancellationToken)
    {
        if (model.IsCloud)
        {
            throw new InvalidOperationException("Cloud engines must be run through CloudTranscriber.");
        }
        await _lock.WaitAsync(cancellationToken);
        try
        {
            report(new TranscriptionProgress(TranscriptionStage.PreparingAudio, 0, ""));
            var samples = await Task.Run(() => AudioTools.DecodeToSpeechSamples(audioPath, cancellationToken), cancellationToken);
            report(new TranscriptionProgress(TranscriptionStage.LoadingModel, 0, ""));
            return model.Kind switch
            {
                EngineKind.TinyAsr => await TinyAsrTranscriber.RunAsync(samples, model, report, cancellationToken),
                EngineKind.Parakeet => await RunParakeetAsync(samples, model, report, cancellationToken),
                EngineKind.Whisper => await RunWhisperAsync(samples, model, useGpu && model.SupportsGpu, estimatedMsPerAudioSecond, report, cancellationToken),
                _ => throw new NotSupportedException($"{model.ShortName} is not a local transcription engine."),
            };
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<TranscriptionResult> RunWhisperAsync(
        float[] samples,
        SpeechModel model,
        bool useGpu,
        double estimatedMsPerAudioSecond,
        Action<TranscriptionProgress> report,
        CancellationToken cancellationToken)
    {
        var audioSeconds = samples.Length / (double)AudioTools.SpeechSampleRate;
        var modelPath = ModelManager.PathOf(model, model.Files[0].Name);
        var factory = await Task.Run(() => GetWhisper(modelPath, useGpu), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var text = new StringBuilder();
        var textLock = new object();
        double segmentFraction = 0;
        var nativeProgress = 0;
        var stopwatch = Stopwatch.StartNew();
        // Whisper always encodes 30-second windows, so very short audio costs a full window.
        var effectiveSeconds = Math.Max(audioSeconds, 30);

        await using var processor = factory.CreateBuilder()
            .WithLanguage("lv")
            .WithThreads(HardwareInfo.InferenceThreads)
            .WithGreedySamplingStrategy(strategy => strategy.WithBestOf(2))
            .WithProgressHandler(progress => Volatile.Write(ref nativeProgress, progress))
            .Build();

        using var reporterCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reporter = Task.Run(async () =>
        {
            double shown = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(reporterCancellation.Token))
            {
                var estimate = stopwatch.Elapsed.TotalMilliseconds / (effectiveSeconds * estimatedMsPerAudioSecond);
                shown = Math.Max(shown, Math.Min(MaxEstimate, Math.Max(
                    Math.Max(Volatile.Read(ref segmentFraction), Volatile.Read(ref nativeProgress) / 100.0),
                    estimate)));
                string partial;
                lock (textLock) partial = text.ToString().Trim();
                report(new TranscriptionProgress(TranscriptionStage.Transcribing, shown, partial));
            }
        }, reporterCancellation.Token);

        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 0, ""));
        try
        {
            await foreach (var segment in processor.ProcessAsync(samples, cancellationToken))
            {
                lock (textLock) text.Append(segment.Text);
                Volatile.Write(ref segmentFraction, Math.Min(1, segment.End.TotalSeconds / Math.Max(audioSeconds, 1)));
            }
        }
        finally
        {
            reporterCancellation.Cancel();
            try { await reporter; } catch (OperationCanceledException) { }
        }
        cancellationToken.ThrowIfCancellationRequested();

        var result = Normalize(text.ToString());
        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 1, result));
        return new TranscriptionResult(result, stopwatch.Elapsed.TotalMilliseconds / effectiveSeconds);
    }

    /// <summary>
    /// Splits the audio on pauses with Silero VAD and recognises each phrase separately. This keeps memory
    /// bounded for long recordings, gives real progress and lets Cancel take effect between phrases.
    /// </summary>
    private async Task<TranscriptionResult> RunParakeetAsync(
        float[] samples, SpeechModel model, Action<TranscriptionProgress> report, CancellationToken cancellationToken)
    {
        var recognizer = await Task.Run(() => GetParakeet(model), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 0, ""));

        var stopwatch = Stopwatch.StartNew();
        var audioSeconds = Math.Max(samples.Length / (double)AudioTools.SpeechSampleRate, 1);
        var text = await Task.Run(() =>
        {
            var vadConfig = new VadModelConfig { SampleRate = AudioTools.SpeechSampleRate, NumThreads = 1 };
            vadConfig.SileroVad.Model = ModelManager.PathOf(model, "silero_vad.onnx");
            vadConfig.SileroVad.Threshold = 0.3f;
            vadConfig.SileroVad.MinSilenceDuration = 0.4f;
            vadConfig.SileroVad.MinSpeechDuration = 0.25f;
            vadConfig.SileroVad.MaxSpeechDuration = 20f;
            vadConfig.SileroVad.WindowSize = 512;
            using var vad = new VoiceActivityDetector(vadConfig, 60);

            var builder = new StringBuilder();
            var lastReport = Stopwatch.StartNew();
            var window = vadConfig.SileroVad.WindowSize;
            var chunk = new float[window];
            for (var offset = 0; offset < samples.Length; offset += window)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(window, samples.Length - offset);
                if (count < window) Array.Clear(chunk);
                Array.Copy(samples, offset, chunk, 0, count);
                vad.AcceptWaveform(chunk);
                Drain(vad, recognizer, builder, cancellationToken);
                if (lastReport.ElapsedMilliseconds >= 300)
                {
                    lastReport.Restart();
                    report(new TranscriptionProgress(TranscriptionStage.Transcribing,
                        Math.Min(MaxEstimate, offset / (double)samples.Length), builder.ToString().Trim()));
                }
            }
            vad.Flush();
            Drain(vad, recognizer, builder, cancellationToken);
            return builder.ToString();
        }, cancellationToken);

        var result = Normalize(text);
        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 1, result));
        return new TranscriptionResult(result, stopwatch.Elapsed.TotalMilliseconds / audioSeconds);
    }

    private static void Drain(VoiceActivityDetector vad, OfflineRecognizer recognizer, StringBuilder text, CancellationToken cancellationToken)
    {
        while (!vad.IsEmpty())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var segment = vad.Front();
            using (var stream = recognizer.CreateStream())
            {
                stream.AcceptWaveform(AudioTools.SpeechSampleRate, segment.Samples);
                recognizer.Decode(stream);
                text.Append(' ').Append(stream.Result.Text);
            }
            vad.Pop();
        }
    }

    private WhisperFactory GetWhisper(string modelPath, bool useGpu)
    {
        if (_whisper != null && _whisperPath == modelPath) return _whisper;
        _whisper?.Dispose();
        _whisper = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
        {
            UseGpu = useGpu,
            // Flash attention made CPU encoding ~65% slower in our benchmarks.
            UseFlashAttention = useGpu,
        });
        _whisperPath = modelPath;
        return _whisper;
    }

    private OfflineRecognizer GetParakeet(SpeechModel model)
    {
        if (_parakeet != null) return _parakeet;
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = AudioTools.SpeechSampleRate;
        // Overridden from the model's own metadata (128 for Parakeet).
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = ModelManager.PathOf(model, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = ModelManager.PathOf(model, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = ModelManager.PathOf(model, "joiner.int8.onnx");
        config.ModelConfig.Tokens = ModelManager.PathOf(model, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = HardwareInfo.InferenceThreads;
        config.ModelConfig.Provider = "cpu";
        config.DecodingMethod = "greedy_search";
        _parakeet = new OfflineRecognizer(config);
        return _parakeet;
    }

    /// <summary>Frees loaded models from memory, e.g. before deleting model files.</summary>
    public void Unload()
    {
        _lock.Wait();
        try
        {
            _whisper?.Dispose();
            _whisper = null;
            _whisperPath = null;
            _parakeet?.Dispose();
            _parakeet = null;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public void Dispose()
    {
        _whisper?.Dispose();
        _parakeet?.Dispose();
        _lock.Dispose();
    }
}
