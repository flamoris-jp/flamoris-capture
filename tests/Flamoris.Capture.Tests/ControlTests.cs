using System.Text.Json;
using Flamoris.Capture.Core;
using Flamoris.Capture.Mcp;
using Flamoris.Logging;
using Flamoris.Mcp.Core;
using Xunit;

namespace Flamoris.Capture.Tests;

public sealed class ControlTests
{
    [Fact]
    public void CommandShapesAreBounded()
    {
        new ControlCommand("drag", 1, 2, 3, 4).Validate();
        new ControlCommand("scroll", 0, 1, Steps: -1).Validate();
        new ControlCommand("text", Text: "共有").Validate();
        new ControlCommand("save", StartMs: 1200, DurationMs: 3000).Validate();
        foreach (var bad in new ControlCommand[] {
            new("click", -1, 0), new("drag", 1, 1), new("scroll", 0, 0, Steps: 0),
            new("text", Text: "line\n"), new("text", Text: new string('a', 257)),
            new("key", Key: "unknown"), new("save", Text: "path"), new("save", StartMs: 0), new("save", StartMs: 0, DurationMs: 31000), new("other") })
            Assert.Throws<CaptureFault>(() => bad.Validate());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ControlRequiresEditGuardAndActiveSharing(bool edit)
    {
        using var session = new CaptureSession(new CaptureTests.Backend());
        var target = new CaptureTests.Target();
        session.SelectAndAllow(target);
        session.SetSharing(true);
        int calls = 0;
        var host = new CaptureMcpHost(session, control: (_, context, _) =>
            context.CommitAsync(() => JsonSerializer.SerializeToElement(++calls)));
        using var boundary = new McpBoundary(host, host.Tools(), new() { ApplicationLifetime = true },
            new McpDiagnostics(FlamorisLogger.Create()));
        using var grant = await boundary.EnableAsync(edit ? McpPermission.Edit : McpPermission.ReadOnly);
        var snapshot = host.Snapshot;
        var guard = new RequestGuard(snapshot.RuntimeId, snapshot.DocumentToken, snapshot.Revision);
        var input = JsonSerializer.SerializeToElement(new { action = "click", x = 5, y = 10 });
        Assert.True((await boundary.InvokeAsync(grant, "capture.control", input, null)).IsError);
        Assert.Equal(!edit, (await boundary.InvokeAsync(grant, "capture.control", input, guard)).IsError);
        session.SetSharing(false);
        Assert.False(session.IsCurrent(target));
        Assert.True((await boundary.InvokeAsync(grant, "capture.control", input, guard)).IsError);
        session.SetSharing(true);
        Assert.True((await boundary.InvokeAsync(grant, "capture.control", input, guard)).IsError);
        Assert.Equal(edit ? 1 : 0, calls);
    }

    [Fact]
    public void ControlCatalogMatchesOptInHost()
    {
        using var session = new CaptureSession(new CaptureTests.Backend());
        var host = new CaptureMcpHost(session, control: (_, _, _) => throw new NotSupportedException());
        using var boundary = new McpBoundary(host, host.Tools(), new(), new McpDiagnostics(FlamorisLogger.Create()));
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "hub-capture.control.json")));
        var expected = file.RootElement.GetProperty("tools").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
        Assert.False(expected["capture.control"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        foreach (var tool in boundary.DescribeCatalog().EnumerateArray())
        {
            Assert.True(expected.Remove(tool.GetProperty("name").GetString()!, out var item));
            Assert.True(JsonElement.DeepEquals(tool.GetProperty("input_schema"), item.GetProperty("input_schema")));
        }
        Assert.Empty(expected);
    }

    [Fact]
    public async Task RecordingOptionsApplyToAcquisition()
    {
        var backend = new CaptureTests.Backend { LiveClock = true };
        using var session = new CaptureSession(backend);
        session.SelectAndAllow(new CaptureTests.Target());
        session.SetSharing(true);
        var workspace = session.Observation;
        Assert.Throws<CaptureFault>(() => workspace.StartRecording(45, null));
        Assert.Throws<CaptureFault>(() => workspace.StartRecording(30, new(0, 0, 1, 0)));
        var region = new PixelRect(0, 0, 1, 1);
        workspace.StartRecording(30, region);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (workspace.Frames(false).Length == 0) await Task.Delay(10, timeout.Token);
            Assert.Equal(30, workspace.Summary().FramesPerSecond);
            Assert.Equal(region, backend.LastRegion);
        }
        finally { workspace.StopRecording(); await workspace.Completion; }
    }
}
