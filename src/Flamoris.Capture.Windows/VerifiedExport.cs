using System.Security.Cryptography;

namespace Flamoris.Capture.Windows;

public sealed class ExportTransferException(string localPath, Exception cause)
    : IOException("export_transfer_failed", cause)
{
    public string LocalPath { get; } = localPath;
}

internal static class VerifiedExport
{
    internal static string NewLocalPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("local_folder_unavailable");
        var directory = Directory.CreateDirectory(Path.Combine(root, "FLAMORIS", "Capture", "Exports"));
        return Path.Combine(directory.FullName, $"Capture-{Guid.NewGuid():N}.mp4");
    }

    private static FileStream Read(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static async Task VerifyAsync(Stream original, Stream copy, CancellationToken token)
    {
        if (original.Length == 0 || original.Length != copy.Length) throw new IOException("size_mismatch");
        original.Position = copy.Position = 0;
        byte[] expected = await SHA256.HashDataAsync(original, token).ConfigureAwait(false);
        byte[] actual = await SHA256.HashDataAsync(copy, token).ConfigureAwait(false);
        if (!expected.AsSpan().SequenceEqual(actual)) throw new IOException("hash_mismatch");
    }

    // The local file is a completed encode. Only remove it after verified publication.
    internal static async Task PublishAsync(string local, string output, bool overwrite, CancellationToken token)
    {
        string? owned = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var partial = Path.Combine(Path.GetDirectoryName(output)!, $"Capture-{Guid.NewGuid():N}.partial");
            await using (var source = Read(local))
            {
                await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 128 * 1024, FileOptions.Asynchronous))
                {
                    owned = partial;
                    await source.CopyToAsync(target, token).ConfigureAwait(false);
                    await target.FlushAsync(token).ConfigureAwait(false);
                    target.Flush(flushToDisk: true);
                }
                await using var check = Read(partial);
                await VerifyAsync(source, check, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, output, overwrite);
            owned = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or ArgumentException or NotSupportedException or CryptographicException)
        {
            throw new ExportTransferException(local, error);
        }
        finally
        {
            if (owned != null) TryRemove(owned);
        }
        TryRemove(local);
    }

    internal static void TryRemove(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
