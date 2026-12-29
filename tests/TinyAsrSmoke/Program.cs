using System.Runtime.InteropServices;
using RunaAI.Desktop.Services;

if (args.Length != 2) throw new ArgumentException("Expected Latvian WAV and path to tinyasr.dll");
var model = SpeechModels.FindOrDefault(null);
if (model.Id != "tinyasr-lv" || new AppSettings().SelectedModelId != model.Id || model.IsCloud || model.SupportsGpu)
    throw new Exception("TinyASR default model regression");
foreach (var id in new[] { "whisper-lv-large", "whisper-lv-small", "parakeet-v3" })
    if (SpeechModels.Find(id) is null) throw new Exception("Legacy ID missing: " + id);
NativeLibrary.SetDllImportResolver(typeof(Transcriber).Assembly, (name, assembly, path) =>
    name == "tinyasr.dll" ? NativeLibrary.Load(Path.GetFullPath(args[1])) : IntPtr.Zero);
AppPaths.EnsureCreated();
var manager = new ModelManager();
await manager.DownloadAsync(model, new Progress<double>(), CancellationToken.None);
if (!manager.IsInstalled(model)) throw new Exception("Model installation failed");
AudioTools.Startup();
using var transcriber = new Transcriber();
var events = new List<TranscriptionProgress>();
var result = await transcriber.TranscribeAsync(Path.GetFullPath(args[0]), model, false, 100, events.Add, CancellationToken.None);
Console.WriteLine(result.Text);
if (!result.Text.Contains("vilcien", StringComparison.OrdinalIgnoreCase) ||
    !result.Text.Contains("automašīn", StringComparison.OrdinalIgnoreCase) ||
    !result.Text.Contains("transportlīdzek", StringComparison.OrdinalIgnoreCase))
    throw new Exception("Latvian smoke test did not recognise expected words");
if (events.Last().Fraction != 1 || events.Last().PartialText != result.Text) throw new Exception("Missing final progress");
using var cancel = new CancellationTokenSource();
try
{
    await transcriber.TranscribeAsync(Path.GetFullPath(args[0]), model, false, 100,
        p => { if (p.Stage == TranscriptionStage.Transcribing) cancel.Cancel(); }, cancel.Token);
    throw new Exception("Cancellation failed");
}
catch (OperationCanceledException) { }
Console.WriteLine("PASS: Latvian transcription, default/legacy model IDs, download hashes, progress and cancellation.");
