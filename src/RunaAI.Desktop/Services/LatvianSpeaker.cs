using System.Globalization;
using System.Speech.Synthesis;

namespace RunaAI.Desktop.Services;

/// <summary>Reads transcripts aloud with an installed Latvian Windows (SAPI 5) voice.</summary>
public sealed class LatvianSpeaker : IDisposable
{
    private readonly SpeechSynthesizer _synthesizer = new();

    public LatvianSpeaker()
    {
        _synthesizer.SetOutputToDefaultAudioDevice();
        _synthesizer.SpeakCompleted += (_, _) => Completed?.Invoke();
    }

    public event Action? Completed;

    public bool HasLatvianVoice => FindVoice() != null;

    private InstalledVoice? FindVoice() =>
        _synthesizer.GetInstalledVoices()
            .FirstOrDefault(voice => voice.Enabled &&
                voice.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals("lv", StringComparison.OrdinalIgnoreCase));

    public void Speak(string text)
    {
        var voice = FindVoice() ?? throw new InvalidOperationException(
            "No Latvian text-to-speech voice is installed in Windows. Install a Latvian SAPI 5 voice to use Read aloud.");
        _synthesizer.SpeakAsyncCancelAll();
        _synthesizer.SelectVoice(voice.VoiceInfo.Name);
        var prompt = new PromptBuilder(new CultureInfo("lv-LV"));
        prompt.AppendText(text);
        _synthesizer.SpeakAsync(prompt);
    }

    public void Stop() => _synthesizer.SpeakAsyncCancelAll();

    public void Dispose() => _synthesizer.Dispose();
}
