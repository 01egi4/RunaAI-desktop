namespace RunaAI.Desktop.Services;

public enum EngineKind
{
    Whisper,
    Parakeet,
    ElevenLabsBatch,
    ElevenLabsLive,
    MicrosoftMaiBatch,
    MicrosoftMaiLive,
    GeminiBatch,
    GeminiLive,
    OpenAiBatch,
    OpenAiLive,
    OpenAiWhisper,
    AssemblyAiBatch,
    TinyAsr,
}

public sealed record ModelFile(string Name, string Url, long Size, string Sha256);

/// <summary>A local speech model or a selectable cloud transcription endpoint.</summary>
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
    IReadOnlyList<ModelFile> Files,
    string? ProviderId = null,
    string? ApiModelId = null)
{
    public long TotalSize => Files.Sum(file => file.Size);

    public string SizeText => IsCloud ? "API" : FormatSize(TotalSize);

    public override string ToString() => ShortName;

    public bool IsCloud => ProviderId is not null;
    public bool IsStreaming => Kind is EngineKind.ElevenLabsLive or EngineKind.MicrosoftMaiLive or
        EngineKind.GeminiLive or EngineKind.OpenAiLive;
    public string ProviderName => ProviderId switch
    {
        "elevenlabs" => "ElevenLabs",
        "microsoft" => "Microsoft Azure",
        "gemini" => "Google Gemini",
        "openai" => "OpenAI",
        "assemblyai" => "AssemblyAI",
        _ => "local",
    };

    private static string FormatSize(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";
}

public static class SpeechModels
{
    public const string DefaultId = "tinyasr-lv";

    private const string TinyAsrBase = "https://raw.githubusercontent.com/dkaraush/tinyasr/c2e03f26442ab2e4b9e14c3919a85eede2f86d84/models/";

    public static readonly SpeechModel TinyAsrLatvian = new(
        DefaultId, EngineKind.TinyAsr, "TinyASR · Latvian (recommended)", "TinyASR (Latvian)",
        "Fast, compact offline Latvian speech recognition, with punctuation. Runs on the CPU. Requires a one-time download.",
        "Telegram / dkaraush (Silero VAD: MIT)", "Apache-2.0",
        SupportsGpu: false, DefaultCpuMsPerAudioSecond: 100, DefaultGpuMsPerAudioSecond: 100,
        [
            new ModelFile("lt-lv.tzf.gz", TinyAsrBase + "lt-lv.tzf.gz", 36_807_639L,
                "908d833e27a77289c20ff114b9567e45836d33eb7b79af037df649906b7d6991"),
            new ModelFile("silero_vad.onnx.gz", TinyAsrBase + "silero_vad.onnx.gz", 1_936_861L,
                "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13"),
        ]);

    public static readonly SpeechModel WhisperLatvianLarge = new(
        "whisper-lv-large",
        EngineKind.Whisper,
        "Whisper Large v3 · Latvian",
        "Whisper Large (Latvian)",
        "Whisper Large v3 fine-tuned on Latvian speech. High-accuracy alternative; slower and larger.",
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
        "Fast multilingual NVIDIA model (25 European languages incl. Latvian) with punctuation. " +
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

    private static SpeechModel Cloud(
        string id, EngineKind kind, string name, string shortName, string description, string providerId, string apiModelId) =>
        new(id, kind, name, shortName, description, providerId switch
        {
            "elevenlabs" => "ElevenLabs",
            "microsoft" => "Microsoft",
            "gemini" => "Google",
            "openai" => "OpenAI",
            "assemblyai" => "AssemblyAI",
            _ => providerId,
        }, "Provider terms", false, 0, 0, [],
            ProviderId: providerId, ApiModelId: apiModelId);

    public static readonly SpeechModel ElevenLabsBatch = Cloud(
        "elevenlabs-scribe-v3", EngineKind.ElevenLabsBatch, "ElevenLabs Scribe v3", "Scribe v3",
        "Cloud batch transcription. The recording is uploaded to ElevenLabs; provider usage charges may apply.",
        "elevenlabs", "scribe_v3");

    public static readonly SpeechModel ElevenLabsLive = Cloud(
        "elevenlabs-scribe-v3-live", EngineKind.ElevenLabsLive, "ElevenLabs Scribe v3 Live", "Scribe v3 Live",
        "Cloud streaming transcription. Saved audio is streamed to ElevenLabs in real time; provider usage charges may apply.",
        "elevenlabs", "scribe_v3_live");

    public static readonly SpeechModel MicrosoftMaiBatch = Cloud(
        "microsoft-mai-transcribe-2", EngineKind.MicrosoftMaiBatch, "Microsoft MAI-Transcribe-2", "MAI-Transcribe-2",
        "Cloud batch transcription. Requires an Azure Speech resource endpoint; provider usage charges may apply.",
        "microsoft", "MAI-Transcribe-2");

    public static readonly SpeechModel MicrosoftMaiLive = Cloud(
        "microsoft-mai-transcribe-2-live", EngineKind.MicrosoftMaiLive, "Microsoft MAI-Transcribe-2 Streaming", "MAI-Transcribe-2 Live",
        "Cloud streaming transcription. Requires a Voice Live resource and a supported region; provider usage charges may apply.",
        "microsoft", "mai-transcribe-2-streaming");

    public static readonly SpeechModel GeminiBatch = Cloud(
        "gemini-3.5-transcribe", EngineKind.GeminiBatch, "Gemini 3.5 Transcribe", "Gemini 3.5",
        "Cloud batch transcription. Audio is sent to Google; provider usage charges and data terms apply.",
        "gemini", "gemini-3.5-transcribe");

    public static readonly SpeechModel GeminiLive = Cloud(
        "gemini-3.5-transcribe-live", EngineKind.GeminiLive, "Gemini 3.5 Transcribe Live", "Gemini Live",
        "Cloud streaming transcription. Saved audio is streamed to Google in real time; provider usage charges and data terms apply.",
        "gemini", "gemini-3.5-transcribe-live");

    public static readonly SpeechModel OpenAiBatch = Cloud(
        "openai-gpt-transcribe", EngineKind.OpenAiBatch, "OpenAI GPT Transcribe", "GPT Transcribe",
        "Cloud batch transcription. Audio is uploaded to OpenAI; provider usage charges may apply.",
        "openai", "gpt-transcribe");

    public static readonly SpeechModel OpenAiWhisper = Cloud(
        "openai-whisper-1", EngineKind.OpenAiWhisper, "OpenAI Whisper-1 (legacy)", "Whisper-1 (cloud)",
        "Legacy cloud transcription endpoint, scheduled for retirement. This is not a separate hosted Whisper Large v3 endpoint; use GPT Transcribe for new setups.",
        "openai", "whisper-1");

    public static readonly SpeechModel OpenAiLive = Cloud(
        "openai-gpt-live-transcribe", EngineKind.OpenAiLive, "OpenAI GPT Live Transcribe", "GPT Live",
        "Cloud streaming transcription. Saved audio is streamed to OpenAI in real time; provider usage charges may apply.",
        "openai", "gpt-live-transcribe");

    public static readonly SpeechModel AssemblyAiBatch = Cloud(
        "assemblyai-universal-2", EngineKind.AssemblyAiBatch, "AssemblyAI Universal-2", "Universal-2",
        "Cloud batch transcription. Latvian is supported for prerecorded audio; streaming Latvian is not offered.",
        "assemblyai", "universal-2");

    public static IReadOnlyList<SpeechModel> All { get; } =
    [
        TinyAsrLatvian, WhisperLatvianLarge, WhisperLatvianSmall, Parakeet,
        ElevenLabsBatch, ElevenLabsLive,
        MicrosoftMaiBatch, MicrosoftMaiLive,
        GeminiBatch, GeminiLive,
        OpenAiBatch, OpenAiWhisper, OpenAiLive,
        AssemblyAiBatch,
    ];

    public static SpeechModel? Find(string? id) => All.FirstOrDefault(model => model.Id == id);

    public static SpeechModel FindOrDefault(string? id) => Find(id) ?? TinyAsrLatvian;
}
