using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace RunaAI.Desktop.Services;

/// <summary>
/// Downloads speech models once, resuming interrupted downloads and verifying every file against
/// its published size and SHA-256 before installing it under %LOCALAPPDATA%\RunaAI\models\&lt;id&gt;.
/// </summary>
public sealed class ModelManager
{
    public static string FolderOf(SpeechModel model) => Path.Combine(AppPaths.Models, model.Id);

    public static string PathOf(SpeechModel model, string fileName) => Path.Combine(FolderOf(model), fileName);

    /// <summary>Moves the large model from the first release's flat layout into its own folder.</summary>
    public static void MigrateLegacyLayout()
    {
        var model = SpeechModels.WhisperLatvianLarge;
        var file = model.Files[0];
        var legacy = Path.Combine(AppPaths.Models, file.Name);
        var target = PathOf(model, file.Name);
        try
        {
            if (!File.Exists(legacy) || File.Exists(target)) return;
            Directory.CreateDirectory(FolderOf(model));
            File.Move(legacy, target);
            if (File.Exists(legacy + ".part")) File.Delete(legacy + ".part");
        }
        catch (IOException)
        {
        }
    }

    public bool IsInstalled(SpeechModel model) =>
        model.Files.Count > 0 &&
        model.Files.All(file => new FileInfo(PathOf(model, file.Name)) is { Exists: true } info && info.Length == file.Size);

    /// <summary>Reports overall progress in 0..1.</summary>
    public async Task DownloadAsync(SpeechModel model, IProgress<double> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(FolderOf(model));
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RunaAI-Desktop/1.0");

        var total = (double)model.TotalSize;
        long completed = 0;
        foreach (var file in model.Files)
        {
            var target = PathOf(model, file.Name);
            if (new FileInfo(target) is { Exists: true } existing && existing.Length == file.Size)
            {
                completed += file.Size;
                continue;
            }
            var done = completed;
            await DownloadFileAsync(http, file, target,
                new Progress<long>(bytes => progress.Report(Math.Min(0.99, (done + bytes) / total))), cancellationToken);
            completed += file.Size;
        }
        progress.Report(1.0);
    }

    private static async Task DownloadFileAsync(
        HttpClient http, ModelFile file, string target, IProgress<long> progress, CancellationToken cancellationToken)
    {
        var partial = target + ".part";
        long existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (existing > file.Size)
        {
            File.Delete(partial);
            existing = 0;
        }

        if (existing < file.Size)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            if (existing > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (existing > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent) existing = 0;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                partial, existing > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
            var buffer = new byte[1 << 16];
            var downloaded = existing;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                progress.Report(downloaded);
            }
        }

        if (new FileInfo(partial).Length != file.Size)
        {
            throw new IOException($"The download of {file.Name} was incomplete. Please try again.");
        }

        string hash;
        await using (var stream = File.OpenRead(partial))
        {
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        }
        if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partial);
            throw new IOException($"{file.Name} failed verification and was removed. Please try again.");
        }
        File.Move(partial, target, overwrite: true);
    }

    public void Delete(SpeechModel model)
    {
        var folder = FolderOf(model);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
