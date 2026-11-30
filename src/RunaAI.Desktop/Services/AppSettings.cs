using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RunaAI.Desktop.Services;

public sealed class AppSettings
{
    /// <summary>Use a Vulkan GPU for transcription. Off by default; applied on next app start.</summary>
    public bool UseGpu { get; set; }

    /// <summary>WinMM input device number; -1 follows the Windows default microphone.</summary>
    public int MicrophoneDevice { get; set; } = -1;

    /// <summary>The speech model used for new transcriptions.</summary>
    public string SelectedModelId { get; set; } = SpeechModels.DefaultId;

    /// <summary>Measured ms of work per audio second, keyed by "modelId:cpu|gpu"; drives smooth progress estimates.</summary>
    public Dictionary<string, double> MeasuredSpeed { get; set; } = [];

    /// <summary>DPAPI-protected API credentials, scoped to the current Windows user.</summary>
    public Dictionary<string, string> ProtectedApiKeys { get; set; } = [];

    /// <summary>Azure Speech resource endpoint used for MAI batch transcription.</summary>
    public string MicrosoftSpeechEndpoint { get; set; } = "";

    /// <summary>Azure Voice Live resource endpoint, e.g. https://resource.services.ai.azure.com.</summary>
    public string MicrosoftVoiceLiveEndpoint { get; set; } = "";

    public void SetApiKey(string providerId, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ProtectedApiKeys.Remove(providerId);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            ProtectedApiKeys[providerId] = Convert.ToBase64String(
                ProtectedData.Protect(bytes, optionalEntropy: null, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public string? GetApiKey(string providerId)
    {
        if (!ProtectedApiKeys.TryGetValue(providerId, out var protectedValue)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedValue),
                optionalEntropy: null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            throw new InvalidDataException(
                $"The saved {SpeechModels.All.FirstOrDefault(model => model.ProviderId == providerId)?.ProviderName ?? providerId} API key cannot be decrypted. Replace it in Settings.",
                exception);
        }
    }

    public bool HasApiKey(string providerId) => !string.IsNullOrWhiteSpace(GetApiKey(providerId));

    public double SpeedEstimate(SpeechModel model, bool gpu) =>
        MeasuredSpeed.TryGetValue(SpeedKey(model, gpu), out var measured) && measured > 0
            ? measured
            : gpu ? model.DefaultGpuMsPerAudioSecond : model.DefaultCpuMsPerAudioSecond;

    public void RememberSpeed(SpeechModel model, bool gpu, double msPerAudioSecond)
    {
        var key = SpeedKey(model, gpu);
        // Blend with the previous measurement so one unusual run doesn't skew future estimates.
        MeasuredSpeed[key] = MeasuredSpeed.TryGetValue(key, out var previous) && previous > 0
            ? previous * 0.5 + msPerAudioSecond * 0.5
            : msPerAudioSecond;
    }

    private static string SpeedKey(SpeechModel model, bool gpu) => $"{model.Id}:{(gpu && model.SupportsGpu ? "gpu" : "cpu")}";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings)) ?? new();
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public void Save()
    {
        var temporary = AppPaths.Settings + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temporary, AppPaths.Settings, overwrite: true);
    }
}
