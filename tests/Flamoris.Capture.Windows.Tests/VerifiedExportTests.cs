using System.IO;
using Flamoris.Capture.Windows;
using Xunit;

namespace Flamoris.Capture.Windows.Tests;

public sealed class VerifiedExportTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("replace")]
    [InlineData("collision")]
    [InlineData("cancel")]
    [InlineData("missing")]
    public async Task PublicationPreservesRecoveryUntilCommit(string mode)
    {
        using var cancel = new CancellationTokenSource();
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var source = Path.Combine(dir, "local");
            var output = Path.Combine(dir, mode == "missing" ? "missing/file" : "final");
            var data = new byte[320000];
            new Random(123).NextBytes(data);
            await File.WriteAllBytesAsync(source, data);
            if (mode is "replace" or "collision") await File.WriteAllTextAsync(output, "original");
            if (mode == "cancel") cancel.Cancel();
            Task Publish() => VerifiedExport.PublishAsync(source, output, mode == "replace", cancel.Token);
            if (mode is "success" or "replace")
            {
                await Publish();
                Assert.Equal(data, await File.ReadAllBytesAsync(output));
                Assert.False(File.Exists(source));
            }
            else
            {
                var error = await Assert.ThrowsAsync<ExportTransferException>(Publish);
                Assert.Equal(source, error.LocalPath);
                Assert.Equal(data, await File.ReadAllBytesAsync(source));
                if (mode == "collision") Assert.Equal("original", await File.ReadAllTextAsync(output));
                else Assert.False(File.Exists(output));
            }
            Assert.Empty(Directory.GetFiles(dir, "*.partial"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("ab", "size_mismatch")]
    [InlineData("abd", "hash_mismatch")]
    public async Task RejectsShortOrCorruptCopy(string value, string reason)
    {
        using var source = new MemoryStream("abc"u8.ToArray());
        using var copy = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(value));
        var error = await Assert.ThrowsAsync<IOException>(() => VerifiedExport.VerifyAsync(source, copy, default));
        Assert.Equal(reason, error.Message);
    }
}
