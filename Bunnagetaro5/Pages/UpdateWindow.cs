using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>
/// アップデート確認・実行の窓（修正J234）。
/// 新しい版・変更内容を表示し、「今すぐ更新」で zip をダウンロードして終了後に差し替え再起動する。
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly AppUpdater.ReleaseInfo _info;
    private readonly Action _quitForUpdate;
    private readonly Button _updateBtn;
    private readonly Button _laterBtn;
    private readonly ProgressBar _progress;
    private readonly TextBlock _status;
    private CancellationTokenSource? _cts;
    private bool _busy;

    internal UpdateWindow(AppUpdater.ReleaseInfo info, Action quitForUpdate)
    {
        _info = info;
        _quitForUpdate = quitForUpdate;

        Title = Lang.T("アップデートがあります", "Update available");
        Icon = AppIcon.Window();
        Width = 480;
        Height = 360;
        MinWidth = 380;
        MinHeight = 280;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Application.Current?.TryFindResource("Bg") as Brush ?? Brushes.White;

        var title = new TextBlock
        {
            Text = Lang.T($"新しいバージョンがあります（v{AppVersion.Text} → v{info.Version}）",
                          $"A new version is available (v{AppVersion.Text} → v{info.Version})"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };

        string notesText = string.IsNullOrWhiteSpace(info.Notes)
            ? Lang.T("変更内容の記載はありません。", "No release notes provided.")
            : info.Notes.Trim();
        var notes = new TextBox
        {
            Name = "UpdateNotesText",
            Text = notesText,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AcceptsReturn = true,
            Padding = new Thickness(8),
            FontSize = 12,
        };

        _progress = new ProgressBar
        {
            Name = "UpdateProgressBar",
            Height = 8,
            Minimum = 0,
            Maximum = 1,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 10, 0, 0),
        };

        _status = new TextBlock
        {
            Name = "UpdateStatusText",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = Application.Current?.TryFindResource("Subtle") as Brush ?? Brushes.Gray,
            Text = info.AssetUrl is not null
                ? Lang.T("「今すぐ更新」を押すとダウンロード後、自動で差し替えて再起動します。",
                         "Click \"Update now\" to download, replace files, and restart automatically.")
                : Lang.T("自動更新用の zip が見つかりません。GitHub のページからダウンロードしてください。",
                         "No update zip asset was found. Please download from the GitHub releases page."),
        };

        var openPage = new Button
        {
            Name = "OpenReleasePageLink",
            Content = new TextBlock
            {
                Text = Lang.T("GitHub で見る", "Open on GitHub"),
                TextDecorations = TextDecorations.Underline,
            },
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 4, 2, 4),
            Foreground = Application.Current?.TryFindResource("Accent") as Brush
                         ?? new SolidColorBrush(Color.FromRgb(0x00, 0x67, 0xC0)),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        openPage.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(info.HtmlUrl) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Error("update: open release page failed", ex); }
        };

        _laterBtn = new Button
        {
            Name = "UpdateLaterButton",
            Content = Lang.T("あとで", "Later"),
            IsCancel = true,
            MinWidth = 76,
            Margin = new Thickness(0, 0, 8, 0),
        };
        _laterBtn.Click += (_, _) =>
        {
            _cts?.Cancel();
            Close();
        };

        _updateBtn = new Button
        {
            Name = "UpdateNowButton",
            Content = Lang.T("今すぐ更新", "Update now"),
            IsDefault = info.AssetUrl is not null,
            IsEnabled = info.AssetUrl is not null,
            MinWidth = 96,
        };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primary)
            _updateBtn.Style = primary;
        _updateBtn.Click += async (_, _) => await StartUpdateAsync();

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        rightBtns.Children.Add(_laterBtn);
        rightBtns.Children.Add(_updateBtn);

        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(rightBtns);
        footer.Children.Add(openPage);

        var grid = new Grid { Margin = new Thickness(18, 16, 18, 16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(title, 0);
        Grid.SetRow(notes, 1);
        Grid.SetRow(_progress, 2);
        Grid.SetRow(_status, 3);
        Grid.SetRow(footer, 4);
        grid.Children.Add(title);
        grid.Children.Add(notes);
        grid.Children.Add(_progress);
        grid.Children.Add(_status);
        grid.Children.Add(footer);
        Content = grid;

        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        };
    }

    private async Task StartUpdateAsync()
    {
        if (_busy || string.IsNullOrEmpty(_info.AssetUrl)) return;
        _busy = true;
        _updateBtn.IsEnabled = false;
        _laterBtn.Content = Lang.T("キャンセル", "Cancel");
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        _status.Text = Lang.T("ダウンロード中…", "Downloading…");
        _cts = new CancellationTokenSource();
        try
        {
            var (tempDir, pkgRoot) = await AppUpdater.DownloadAndStageAsync(
                _info.AssetUrl,
                p => Dispatcher.BeginInvoke(() =>
                {
                    if (p is { } v)
                    {
                        _progress.IsIndeterminate = false;
                        _progress.Value = v;
                        _status.Text = Lang.T($"ダウンロード中… {(int)Math.Round(v * 100)}%",
                                              $"Downloading… {(int)Math.Round(v * 100)}%");
                    }
                    else
                    {
                        _progress.IsIndeterminate = true;
                    }
                }),
                _cts.Token);

            _progress.IsIndeterminate = true;
            _status.Text = Lang.T("更新を適用して再起動します…", "Applying update and restarting…");
            AppUpdater.LaunchApplyScript(tempDir, pkgRoot);
            Close();
            _quitForUpdate();
        }
        catch (OperationCanceledException)
        {
            _status.Text = Lang.T("キャンセルしました。", "Cancelled.");
            _progress.Visibility = Visibility.Collapsed;
            _laterBtn.Content = Lang.T("あとで", "Later");
            _updateBtn.IsEnabled = true;
            _busy = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("update: apply failed", ex);
            _status.Text = Lang.T("更新に失敗しました: ", "Update failed: ") + ex.Message;
            _progress.Visibility = Visibility.Collapsed;
            _laterBtn.Content = Lang.T("閉じる", "Close");
            _updateBtn.IsEnabled = true;
            _busy = false;
        }
    }
}
