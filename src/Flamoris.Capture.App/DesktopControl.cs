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
        remoteSave?.Cancel();
    }

    private int recordingRate = 10;
    private PixelRect? recordingRegion;
    private string SharedFeatures() => "画面" +
        (Remote.IsChecked ? "・遠隔操作（背面含む）" : "") +
        (RemoteRecord.IsChecked ? "・遠隔録画と保存" : "") +
        (Audio.IsChecked ? "・録画時の音声" : "");

    private bool ConfirmShare()
    {
        if (!Remote.IsChecked && !RemoteRecord.IsChecked && !Audio.IsChecked) return notice.Confirm(this);
        string message = $"「{selectedChoice?.Title}」を共有しますか？\n\n{SharedFeatures()}";
        if (Remote.IsChecked) message += "\n背面でもクリックや文字入力、送信が可能になります。";
        if (RemoteRecord.IsChecked) message += "\n録画開始で前の一時録画が置き換わります。保存先は手元で選択します。";
        if (Audio.IsChecked) message += "\n同じアプリの別画面や子プロセスの音も録音されることがあります。";
        return MessageBox.Show(this, message + "\n\n機密情報を表示しないでください。", "共有の確認",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "遠隔保存先（共有フォルダーも選択可）" };
        if (picker.ShowDialog(this) != true) return;
        destination = picker.FolderName;
        FolderButton.ToolTip = destination;
        FolderButton.Header = "遠隔保存先を変更…";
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
        bool audio = Audio.IsChecked == true;
        if (approved is null || !session.IsCurrent(approved)) throw new CaptureFault("forbidden");
        if (audio && (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) || consentSession != session.Info.SessionId))
            throw new CaptureFault("audio_unavailable");
        session.Invoke(() =>
        {
            if (!session.IsCurrent(approved)) throw new CaptureFault("forbidden");
            session.Observation.StartRecording(recordingRate, recordingRegion);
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

    private void ShowRecovery(ExportTransferException error)
    {
        if (closing) return;
        string reason = error.InnerException switch
        {
            UnauthorizedAccessException => "保存先へのアクセスが拒否されました。",
            OperationCanceledException => "転送を中止しました。",
            IOException { Message: "size_mismatch" or "hash_mismatch" } => "転送後の照合に失敗しました。",
            _ => "保存先への転送が完了しませんでした。"
        };
        JobLabel.Text = "転送未完了（ローカルに保存済み）";
        JobLabel.ToolTip = error.LocalPath;
        MessageBox.Show(this, $"{reason}\n完成した動画は次の場所に残っています。\n{error.LocalPath}",
            "動画の保存", MessageBoxButton.OK, MessageBoxImage.Warning);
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
        catch (ExportTransferException error)
        {
            saveState = "failed";
            ShowRecovery(error);
        }
        catch { saveState = "failed"; JobLabel.Text = "保存失敗または中止"; }
        finally { exporting = false; }
    }
}
