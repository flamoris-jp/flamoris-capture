using System.Windows;
using System.Windows.Controls;
using Flamoris.Capture.Core;

namespace Flamoris.Capture.App;

public partial class MainWindow
{
    private void EditRecordingOptions(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window { Owner = this, Title = "録画の設定", Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        var crop = new CheckBox { Content = "ウィンドウの一部だけ録画する", IsChecked = recordingRegion != null };
        panel.Children.Add(crop);
        panel.Children.Add(new TextBlock { Text = "オフの場合は全体を録画します。共有画面の範囲は変わりません。", Margin = new Thickness(0,6,0,12) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, IsEnabled = crop.IsChecked == true };
        crop.Click += (_, _) => row.IsEnabled = crop.IsChecked == true;
        panel.Children.Add(row);
        TextBox Field(string label, int value)
        {
            var group = new StackPanel { Margin = new Thickness(0,0,12,0) };
            group.Children.Add(new TextBlock { Text = label });
            var field = new TextBox { Text = value.ToString(), Width = 90, Padding = new Thickness(4) };
            group.Children.Add(field);
            row.Children.Add(group);
            return field;
        }
        var x = Field("左から (px)", recordingRegion?.X ?? 0);
        var y = Field("上から (px)", recordingRegion?.Y ?? 0);
        var width = Field("幅 (px)", recordingRegion?.Width ?? 640);
        var height = Field("高さ (px)", recordingRegion?.Height ?? 360);
        panel.Children.Add(new TextBlock { Text = "フレームレート（目標）", Margin = new Thickness(0,16,0,4) });
        var rate = new ComboBox { ItemsSource = new[] { "10 fps", "30 fps", "60 fps" },
            SelectedIndex = recordingRate == 60 ? 2 : recordingRate == 30 ? 1 : 0 };
        panel.Children.Add(rate);
        panel.Children.Add(new TextBlock { Text = "最大15分・9,000コマ・画像512 MiBのいずれかで停止します。" });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,20,0,0) };
        var ok = new Button { Content = "適用", IsDefault = true, Width = 90 };
        ok.Click += (_, _) =>
        {
            PixelRect? region = null;
            if (crop.IsChecked == true)
            {
                if (!int.TryParse(x.Text, out var left) || !int.TryParse(y.Text, out var top) ||
                    !int.TryParse(width.Text, out var w) || !int.TryParse(height.Text, out var h) ||
                    left < 0 || top < 0 || w < 1 || h < 1 || (long)left + w > 8192 || (long)top + h > 8192)
                {
                    MessageBox.Show(dialog, "左と上は0以上、幅と高さは1以上で、各辺8192 px以内にしてください。");
                    return;
                }
                region = new(left, top, w, h);
            }
            if (session.Observation.IsRecording || exporting) return;
            recordingRegion = region;
            recordingRate = new[] { 10, 30, 60 }[rate.SelectedIndex];
            dialog.DialogResult = true;
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "キャンセル", Width = 90, IsCancel = true, Margin = new Thickness(8,0,0,0) });
        panel.Children.Add(buttons);
        dialog.ShowDialog();
    }
}
