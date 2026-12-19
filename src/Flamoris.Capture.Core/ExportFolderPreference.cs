using System.Text.Json;

namespace Flamoris.Capture.Core;

// Local preference only. Do not probe a possibly offline share during startup.
public sealed class ExportFolderPreference(string settingsDirectory)
{
    private readonly string file = Path.Combine(settingsDirectory, "export-folder.json");
    private sealed record Preference(string? Folder);

    private static bool Valid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) &&
        !value.StartsWith(@"\\?\", StringComparison.Ordinal) &&
        !value.StartsWith(@"\\.\", StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    public string? Load()
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 256 * 1024) return null;
            var folder = JsonSerializer.Deserialize<Preference>(stream)?.Folder;
            return Valid(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public void Save(string? folder)
    {
        if (folder is null)
        {
            File.Delete(file);
            return;
        }
        if (!Valid(folder)) throw new ArgumentException("invalid_folder", nameof(folder));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, new Preference(folder));
                stream.Flush(true);
            }
            File.Move(temporary, file, true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
