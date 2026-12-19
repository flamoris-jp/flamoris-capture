using Flamoris.Capture.Core;
using Xunit;

namespace Flamoris.Capture.Tests;

public sealed class ExportFolderPreferenceTests
{
    [Fact]
    public void RestoresOfflineFolderAcrossRestartsAndForgetsOnlyPreference()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new ExportFolderPreference(dir.FullName);
            Assert.Null(settings.Load());
            var folder = Path.Combine(dir.FullName, "録画 01");
            settings.Save(folder);
            Assert.Equal(folder, new ExportFolderPreference(dir.FullName).Load());
            Assert.False(Directory.Exists(folder));
            Assert.Throws<ArgumentException>(() => settings.Save("relative"));
            Assert.Equal(folder, settings.Load());
            settings.Save(dir.FullName);
            Assert.Equal(dir.FullName, new ExportFolderPreference(dir.FullName).Load());
            settings.Save(null);
            Assert.True(dir.Exists);
            Assert.Null(new ExportFolderPreference(dir.FullName).Load());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"Folder\":\"relative\"}")]
    public void InvalidSettingsLeaveDestinationUnset(string data)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "export-folder.json"), data);
            Assert.Null(new ExportFolderPreference(dir.FullName).Load());
        }
        finally { dir.Delete(true); }
    }
}
