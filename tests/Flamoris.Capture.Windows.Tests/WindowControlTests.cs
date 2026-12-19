using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Flamoris.Capture.App;
using Flamoris.Capture.Core;
using Xunit;

namespace Flamoris.Capture.Windows.Tests;

public sealed class WindowControlTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint exStyle, string type, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref WindowControl.Point point);

    [Fact]
    public void HitTestingStaysWithinCoveredTargetAndRejectsSensitiveFields()
    {
        static nint Create(string type, uint style, nint parent = 0, int x = 0)
        {
            var h = CreateWindowExW(0x08000000, type, "", style | 0x10000000, x, 0,
                parent == 0 ? 300 : 90, 80, parent, 0, 0, 0);
            Assert.NotEqual((nint)0, h);
            return h;
        }
        var root = Create("STATIC", 0x80000000);
        nint cover = 0;
        try
        {
            var entry = Create("EDIT", 0x40000000, root);
            var password = Create("EDIT", 0x40000020, root, 100);
            var readOnly = Create("EDIT", 0x40000800, root, 200);
            cover = Create("STATIC", 0x80000000);
            var p = new WindowControl.Point { X = 12, Y = 12 };
            Assert.True(ClientToScreen(root, ref p));
            Assert.Equal(entry, WindowControl.ChildAt(root, p));
            Assert.True(WindowControl.NativeEdit(entry));
            Assert.Throws<CaptureFault>(() => WindowControl.NativeEdit(password));
            Assert.Throws<CaptureFault>(() => WindowControl.NativeEdit(readOnly));
            Assert.Throws<CaptureFault>(() => WindowControl.Send(root, new("click", 12, 12), 0));
        }
        finally
        {
            if (cover != 0) DestroyWindow(cover);
            DestroyWindow(root);
        }
    }

    [Fact]
    public void SelectorRefreshesOnOpenAndDetailedOptionsStayInMenu()
    {
        var xml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "MainWindow.source.xml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Find(string name) => xml.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        Assert.Equal("RefreshWindows", (string?)Find("WindowsList").Attribute("DropDownOpened"));
        Assert.Equal("SelectWindow", (string?)Find("WindowsList").Attribute("SelectionChanged"));
        foreach (string n in new[] { "Remote", "Audio", "RemoteRecord", "Operations" })
            Assert.Equal("MenuItem", Find(n).Name.LocalName);
        Assert.Null(Find("Operations").Attribute("IsChecked"));
        Assert.Null(Find("Share").Attribute("IsChecked"));
    }
}
