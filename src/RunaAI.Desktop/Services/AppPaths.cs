using System.IO;

namespace RunaAI.Desktop.Services;

/// <summary>All app data lives under %LOCALAPPDATA%\RunaAI and never leaves the computer.</summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RunaAI");

    public static string Recordings { get; } = Path.Combine(Root, "recordings");
    public static string Models { get; } = Path.Combine(Root, "models");
    public static string Temp { get; } = Path.Combine(Root, "temp");
    public static string Database { get; } = Path.Combine(Root, "runaai.db");
    public static string Settings { get; } = Path.Combine(Root, "settings.json");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Recordings);
        Directory.CreateDirectory(Models);
        Directory.CreateDirectory(Temp);
        foreach (var file in Directory.EnumerateFiles(Temp))
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static string NewTempFile(string extension) =>
        Path.Combine(Temp, $"{Guid.NewGuid():N}{extension}");
}
