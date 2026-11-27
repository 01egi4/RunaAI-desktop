namespace RunaAI.Desktop.Services;

public enum EngineKind
{
    Whisper,
    Parakeet,
}

public sealed record ModelFile(string Name, string Url, long Size, string Sha256);

/// <summary>A free, offline speech model that can transcribe Latvian.</summary>
public sealed record SpeechModel(
    string Id,
    EngineKind Kind,
    string Name,
    string ShortName,
    string Description,
    string Credit,
    string License,
    bool SupportsGpu,
    double DefaultCpuMsPerAudioSecond,
    double DefaultGpuMsPerAudioSecond,
    IReadOnlyList<ModelFile> Files)
{
    public long TotalSize => Files.Sum(file => file.Size);

    public string SizeText => FormatSize(TotalSize);

    public override string ToString() => ShortName;

    private static string FormatSize(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";
}

public static class SpeechModels
{
    public const string DefaultId = "whisper-lv-large";

    public static readonly SpeechModel WhisperLatvianLarge = new(
        DefaultId,
        EngineKind.Whisper,
        "Whisper Large v3 · Latvian",
        "Whisper Large (Latvian)",
        "Most accurate. Whisper Large v3 fine-tuned on Latvian speech. Slowest of the three.",
        "AI Lab IMCS, University of Latvia",
        "Apache-2.0",
        SupportsGpu: true,
        DefaultCpuMsPerAudioSecond: 1150,
        DefaultGpuMsPerAudioSecond: 350,
        [
            new ModelFile(
                "ggml-model-q4_0.bin",
                "https://huggingface.co/AiLab-IMCS-UL/whisper-large-v3-lv-late-cv19/resolve/main/ggml-model-q4_0.bin?download=true",
                889_340_843L,
                "ce1cf9683e880f63f56bdd30865dbea26b0cad951db7b145cf396cd638ede87f"),
        ]);

    public static readonly SpeechModel WhisperLatvianSmall = new(
        "whisper-lv-small",
        EngineKind.Whisper,
        "Whisper Small · Latvian",
        "Whisper Small (Latvian)",
        "About twice as fast as Large, with more mistakes (it can skip or repeat words). Good for quick drafts and slower computers.",
        "Raivis Dejus",
        "Apache-2.0",
        SupportsGpu: true,
        DefaultCpuMsPerAudioSecond: 650,
        DefaultGpuMsPerAudioSecond: 200,
        [
            new ModelFile(
                "ggml-model.bin",
                "https://huggingface.co/RaivisDejus/whisper-small-lv/resolve/main/ggml-model.bin?download=true",
                487_601_984L,
                "069b32aa3b745f93b62632da0d3d79579297547a55dcc534bb35fa93cd4fef94"),
        ]);

    private const string ParakeetBase =
        "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/main/";

    public static readonly SpeechModel Parakeet = new(
        "parakeet-v3",
        EngineKind.Parakeet,
        "NVIDIA Parakeet TDT 0.6B v3",
        "Parakeet v3",
        "Fastest engine: multilingual NVIDIA model (25 European languages incl. Latvian) with punctuation. " +
        "Not fine-tuned for Latvian, so expect noticeably more spelling mistakes — good for quick drafts. Runs on the CPU.",
        "NVIDIA, packaged by the sherpa-onnx project",
        "CC-BY-4.0",
        SupportsGpu: false,
        DefaultCpuMsPerAudioSecond: 200,
        DefaultGpuMsPerAudioSecond: 200,
        [
            new ModelFile("encoder.int8.onnx", ParakeetBase + "encoder.int8.onnx", 652_282_294L,
                "1afbe69c1ffdabee94755f42e4daf1d93549131a3da11356bda84fcef0f2c479"),
            new ModelFile("decoder.int8.onnx", ParakeetBase + "decoder.int8.onnx", 11_845_274L,
                "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            new ModelFile("joiner.int8.onnx", ParakeetBase + "joiner.int8.onnx", 6_355_277L,
                "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            new ModelFile("tokens.txt", ParakeetBase + "tokens.txt", 93_939L,
                "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            new ModelFile("silero_vad.onnx",
                "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx", 643_854L,
                "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6"),
        ]);

    public static IReadOnlyList<SpeechModel> All { get; } = [WhisperLatvianLarge, WhisperLatvianSmall, Parakeet];

    public static SpeechModel? Find(string? id) => All.FirstOrDefault(model => model.Id == id);

    public static SpeechModel FindOrDefault(string? id) => Find(id) ?? WhisperLatvianLarge;
}
