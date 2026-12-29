using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RunaAI.Desktop.Services;

/// <summary>Local TinyASR v10 C API. Models are downloaded and hash-checked by ModelManager.</summary>
internal static class TinyAsrTranscriber
{
    private const string Library = "tinyasr.dll";
    private const CallingConvention Convention = CallingConvention.Cdecl;
    private const int ChunkSize = 16000;

    [DllImport(Library, CallingConvention = Convention)]
    private static extern uint tinyasr_version();
    [DllImport(Library, CallingConvention = Convention)]
    private static extern IntPtr tinyasr_load(byte[] model, nuint modelLength, byte[] vad, nuint vadLength, [Out] byte[] error, nuint errorLength);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern void tinyasr_set_threads(IntPtr model, uint threads);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern IntPtr tinyasr_file_new(IntPtr model, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, uint beam, [Out] byte[] error, nuint errorLength);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern void tinyasr_file_push(IntPtr file, float[] samples, nuint count);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern IntPtr tinyasr_file_next(IntPtr file);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern void tinyasr_file_finish(IntPtr file);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern void tinyasr_file_free(IntPtr file);
    [DllImport(Library, CallingConvention = Convention)]
    private static extern void tinyasr_free(IntPtr model);

    internal static Task<TranscriptionResult> RunAsync(float[] samples, SpeechModel model, Action<TranscriptionProgress> report, CancellationToken token) =>
        Task.Run(() => Run(samples, model, report, token), token);

    private static byte[] Expand(SpeechModel model, string name, int maximumBytes, CancellationToken token)
    {
        using var source = File.OpenRead(ModelManager.PathOf(model, name));
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int n;
        while ((n = gzip.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (output.Length + n > maximumBytes) throw new InvalidDataException("TinyASR model exceeds its expected size.");
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    private static TranscriptionResult Run(float[] samples, SpeechModel model, Action<TranscriptionProgress> report, CancellationToken token)
    {
        if (tinyasr_version() != 10) throw new InvalidOperationException("The TinyASR runtime version is incompatible. Reinstall RunaAI.");
        token.ThrowIfCancellationRequested();
        var asr = Expand(model, "lt-lv.tzf.gz", 42_000_000, token);
        var vad = Expand(model, "silero_vad.onnx.gz", 3_000_000, token);
        var error = new byte[1024];
        var native = tinyasr_load(asr, (nuint)asr.Length, vad, (nuint)vad.Length, error, (nuint)error.Length);
        if (native == IntPtr.Zero) throw new InvalidDataException("TinyASR model load failed: " + Error(error));
        try
        {
            token.ThrowIfCancellationRequested();
            tinyasr_set_threads(native, (uint)Math.Clamp(HardwareInfo.InferenceThreads, 1, 4));
            Array.Clear(error);
            var file = tinyasr_file_new(native, "lv", 4, error, (nuint)error.Length);
            if (file == IntPtr.Zero) throw new InvalidDataException("TinyASR could not start Latvian recognition: " + Error(error));
            try
            {
                var stopwatch = Stopwatch.StartNew();
                var text = new StringBuilder();
                var chunk = new float[ChunkSize];
                report(new TranscriptionProgress(TranscriptionStage.Transcribing, 0, ""));
                for (int offset = 0; offset < samples.Length; offset += ChunkSize)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Math.Min(ChunkSize, samples.Length - offset);
                    for (int i = 0; i < count; i++) chunk[i] = Math.Clamp(samples[offset + i], -1, 1);
                    tinyasr_file_push(file, chunk, (nuint)count);
                    Drain(file, text, token);
                    report(new TranscriptionProgress(TranscriptionStage.Transcribing, Math.Min(0.97, (offset + count) / (double)samples.Length), text.ToString().Trim()));
                }
                token.ThrowIfCancellationRequested();
                tinyasr_file_finish(file);
                Drain(file, text, token);
                token.ThrowIfCancellationRequested();
                var result = text.ToString().Trim();
                report(new TranscriptionProgress(TranscriptionStage.Transcribing, 1, result));
                return new TranscriptionResult(result, stopwatch.Elapsed.TotalMilliseconds / Math.Max(1, samples.Length / (double)ChunkSize));
            }
            finally { tinyasr_file_free(file); }
        }
        finally { tinyasr_free(native); }
    }

    private static void Drain(IntPtr file, StringBuilder text, CancellationToken token)
    {
        IntPtr json;
        while ((json = tinyasr_file_next(file)) != IntPtr.Zero)
        {
            token.ThrowIfCancellationRequested();
            // The native string is owned by the file and only valid until the next API call.
            using var document = JsonDocument.Parse(Marshal.PtrToStringUTF8(json)!);
            foreach (var word in document.RootElement.EnumerateArray())
            {
                var value = word.GetProperty("text").GetString();
                if (string.IsNullOrEmpty(value)) continue;
                bool join = word.TryGetProperty("join", out var flag) && flag.ValueKind == JsonValueKind.True;
                if (!join && text.Length > 0 && !char.IsWhiteSpace(text[^1])) text.Append(' ');
                text.Append(value);
            }
        }
    }

    private static string Error(byte[] buffer) => Encoding.UTF8.GetString(buffer).TrimEnd('\0');
}
