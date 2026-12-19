using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Flamoris.Capture.Core;
using Flamoris.Capture.Windows;
using Flamoris.Mcp.Core;
using Microsoft.Win32;

namespace Flamoris.Capture.App;

public partial class MainWindow
{
    private string? consentSession, destination;
    private CancellationTokenSource? audioStop, remoteSave;
    private Task<ProcessAudio?>? sound;
    private long consentGeneration;
    private volatile string saveState = "idle";

    private void ClearConsent()
    {
        consentSession = null;
        consentGeneration++;
        Remote.IsChecked = RemoteRecord.IsChecked = Audio.IsChecked = false;
        remoteSave?.Cancel();
    }

    private void ConsentChanged(object sender, RoutedEventArgs e)
    {
        var box = (System.Windows.Controls.CheckBox)sender;
        consentGeneration++;
        if (box.IsChecked == true)
        {
            var id = session.Info.SessionId;
            string message = sender == Audio
                ? "対象プロセスと子プロセスの音を録音します。同じアプリの別ウィンドウやタブの音も含まれることがあります。"
                : sender == Remote
                    ? "編集接続から対象の前面ウィンドウへクリックや文字入力が可能になります。送信や変更が発生する場合があります。"
                    : "編集接続から録画開始・停止と選択フォルダーへの保存を許可します。録画開始で前回の一時録画が置き換わります。";
            if (MessageBox.Show(this, message, "今回の共有中に許可", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
                id != session.Info.SessionId || !session.Info.SharingAllowed) box.IsChecked = false;
            else consentSession = id;
        }
        if (RemoteRecord.IsChecked != true) remoteSave?.Cancel();
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "遠隔保存先（共有フォルダーも選択可）" };
        if (picker.ShowDialog(this) != true) return;
        destination = picker.FolderName;
        FolderButton.ToolTip = destination;
        RemoteRecord.IsChecked = false;
        consentGeneration++;
    }

    private nint Authorize(ControlCommand command)
    {
        if (closing || !IsEnabled || consentSession != session.Info.SessionId || approved is null ||
            selectedChoice is null || !session.IsCurrent(approved)) throw new CaptureFault("forbidden");
        bool recorder = command.Action is "recordStart" or "recordStop" or "save";
        if ((recorder ? RemoteRecord : Remote).IsChecked != true) throw new CaptureFault("forbidden");
        return selectedChoice.Handle;
    }

    private async Task<JsonElement> ControlAsync(ControlCommand action, RequestContext context, CancellationToken token)
    {
        var ticket = await Dispatcher.InvokeAsync(() => (Root: Authorize(action), Epoch: consentGeneration),
            DispatcherPriority.Normal, token);
        nint focus = action.Action is "key" or "text" ?
            WindowControl.Focus(ticket.Root, action.Action == "text") : 0;
        return await Dispatcher.InvokeAsync(() => context.CommitAsync(() =>
        {
            if (ticket.Epoch != consentGeneration || ticket.Root != Authorize(action)) throw new CaptureFault("forbidden");
            string result = "queued";
            switch (action.Action)
            {
                case "recordStart":
                    BeginTake();
                    result = "recording";
                    break;
                case "recordStop":
                    session.Observation.StopRecording();
                    result = "stopping";
                    break;
                case "save":
                    if (destination is null || session.Observation.Summary().FrameCount == 0)
                        throw new CaptureFault("save_unavailable");
                    if (exporting || session.Observation.IsRecording) throw new CaptureFault("busy");
                    remoteSave = new CancellationTokenSource();
                    exporting = true;
                    var file = $"Capture-{Guid.NewGuid():N}.mp4";
                    exportTask = SaveToFolderAsync(Path.Combine(destination, file), remoteSave.Token, action);
                    return JsonSerializer.SerializeToElement(new { result = "saving", file });

                default:
                    WindowControl.Send(ticket.Root, action, focus);
                    break;
            }
            return JsonSerializer.SerializeToElement(new { result });
        }).GetAwaiter().GetResult(), DispatcherPriority.Normal, token);
    }

    private void BeginTake()
    {
        if (exporting || session.Observation.IsRecording || sound is { IsCompleted: false }) throw new CaptureFault("busy");
        PixelRect? region = null;
        if (!string.IsNullOrWhiteSpace(RegionInput.Text))
        {
            var values = RegionInput.Text.Split(',').Select(s => int.TryParse(s, out int n) ? n : -1).ToArray();
            if (values.Length != 4) throw new CaptureFault("invalid_request");
            region = new(values[0], values[1], values[2], values[3]);
        }
        bool audio = Audio.IsChecked == true;
        if (approved is null || !session.IsCurrent(approved)) throw new CaptureFault("forbidden");
        if (audio && (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) || consentSession != session.Info.SessionId))
            throw new CaptureFault("audio_unavailable");
        session.Invoke(() =>
        {
            if (!session.IsCurrent(approved)) throw new CaptureFault("forbidden");
            session.Observation.StartRecording(Rate.SelectedIndex switch { 1 => 30, 2 => 60, _ => 10 }, region);
            audioStop = new CancellationTokenSource();
            return true;
        });
        viewingRecording = playing = false;
        JobLabel.Text = audio ? "音声取得中" : "";
        saveState = "idle";
        sound = audio ? RecordSoundAsync(approved.ProcessId, session.Observation.StartTicks,
            session.Observation.Completion, audioStop!.Token) : null;
    }

    private async Task<ProcessAudio?> RecordSoundAsync(uint pid, long origin, Task done, CancellationToken token)
    {
        try
        {
            var data = await Task.Run(() => ProcessAudio.Record(pid, origin, done, token));
            if (!closing) JobLabel.Text = "録音終了";
            return data;
        }
        catch (OperationCanceledException) { return null; }
        catch
        {
            session.Observation.StopRecording();
            if (!closing) JobLabel.Text = "録音失敗（映像のみ）";
            return null;
        }
    }

    private async Task ExportAsync(string path, CancellationToken token, ControlCommand? remote = null)
    {
        var audio = sound is null ? null : await sound;
        if (remote is not null && sound is not null && audio is null) throw new CaptureFault("audio_unavailable");
        await VideoExporter.SaveMp4Async(session.Observation, path, token, audio, remote is null, remote?.StartMs, remote?.DurationMs);
    }

    private async Task SaveToFolderAsync(string path, CancellationToken token, ControlCommand request)
    {
        saveState = "saving";
        JobLabel.Text = "保存中";
        try
        {
            await Task.Yield();
            await ExportAsync(path, token, request);
            saveState = "saved";
            JobLabel.Text = "保存完了";
        }
        catch { saveState = "failed"; JobLabel.Text = "保存失敗または中止"; }
        finally { exporting = false; }
    }
}
