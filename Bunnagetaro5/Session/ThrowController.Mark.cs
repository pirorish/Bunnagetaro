using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bunnagetaro5.Services;
using Bunnagetaro5.Views;

namespace Bunnagetaro5.Session;

/// <summary>スクショモード（throw_mode = mark。修正J224・J226）。AI に投げず、撮った画像をキャプチャ窓の中（撮った場所）に出して書き込めるようにする。
/// 書き込みは、次に撮った時・プリセットを切り替えた時・終了の時に、その時の姿でログに残す。
/// 右クリックの「画像をコピー」「パスをコピー」は、その時の姿でログに残して（2回目からは画像を差し替えて）、画像とファイル、またはパスの文字をクリップボードへ入れる（修正J227）。
/// 「画像を自動でコピー」（修正J225）が ON なら、撮った時と書き込むたびに画像だけをクリップボードへ入れる</summary>
internal sealed partial class ThrowController
{
    /// <summary>出しているスクショ（UI スレッドだけで触る）</summary>
    private sealed class MarkRun
    {
        internal required MarkSurface Surface { get; init; }
        internal required string Kind { get; init; }
        internal required JsonObject Cfg { get; init; }
        internal required Dictionary<string, object?> Extra { get; init; }
        internal required Dictionary<string, object?> Diag { get; init; }
        internal JsonObject? Entry { get; set; }
        // コピーを続けて押しても、各回の画像と保存結果を取り違えないようにする（修正J229）
        internal Task<bool> Persist { get; set; } = Task.FromResult(false);
    }

    private MarkRun? _markRun;

    /// <summary>出しているスクショの書き込みの層（テスト用）</summary>
    internal MarkSurface? MarkSurfaceNow => _markRun?.Surface;

    /// <summary>テストでは実際のクリップボードを上書きせず、中身や失敗時の動きを確かめる</summary>
    internal Action<DataObject> SetMarkClipboard { get; set; } = data => Clipboard.SetDataObject(data, true);

    /// <summary>今のプリセットがスクショモードか（自動トリガでは撮らない）</summary>
    private bool MarkModeNow() => TranslatePipeline.ThrowModeOf(_cfg.EffectiveConfig()) == ConfigStore.ThrowModeMark;

    /// <summary>撮った画像を窓の中に出す（ワーカーから呼ぶ）</summary>
    private Task MarkAsync(BitmapSource img, List<object?>? rectNow, string kind, JsonObject cfg, long t0, CaptureWindow capRef)
    {
        Ui(() =>
        {
            CapturePending = false;
            double dpi = 1.0;
            try { dpi = VisualTreeHelper.GetDpi(capRef).PixelsPerDip; } catch { }
            var s = new MarkSurface(img, dpi, _ops.CaptureInsetPx);
            var run = new MarkRun
            {
                Surface = s,
                Kind = kind,
                Cfg = cfg,
                Extra = new Dictionary<string, object?>
                {
                    ["kind"] = kind,
                    ["rect_now"] = rectNow,
                    ["queued_sec"] = Math.Round(Stopwatch.GetElapsedTime(t0).TotalSeconds, 3),
                },
                Diag = new Dictionary<string, object?>
                {
                    ["pipeline"] = "mark",
                    ["raw_size"] = new List<object?> { img.PixelWidth, img.PixelHeight },
                },
            };
            s.CopyRequested += pathOnly => CopyMark(run, pathOnly);
            s.Changed = AutoCopy;
            s.AutoCopyEnabled = () => _cfg.Settings.MarkAutoCopy;
            if (!_ops.ShowMark(s))
            {
                AppLog.Warning("mark: 窓の中にスクショを出せない");
                _setStatus(Lang.T("スクショを出せませんでした", "Could not show the screenshot"));
                return;
            }
            _markRun = run;
            _setStatus(Lang.T("スクショモード: Shift+ドラッグでペン・右クリックで文字・太さ・色", "Screenshot mode: Shift+drag to draw; right-click for text, width and color"));
            AutoCopy(img);
        });
        return Task.CompletedTask;
    }

    /// <summary>ログに残した後の画面の扱い</summary>
    private enum MarkClear { None, Immediate, Fade, KeepVisual }

    /// <summary>出しているスクショを今の姿でログに残す（まだ残していなければ足し、残していれば画像を差し替える）。
    /// clear に応じて窓の中から下ろす。UI スレッドで呼ぶ。返すのは保存の済む Task と、残した画像</summary>
    private (Task<bool> Persist, BitmapSource? Image) FlushMark(MarkClear clear)
    {
        var run = _markRun;
        if (run is null) return (Task.FromResult(false), null);
        BitmapSource? bmp = null;
        try
        {
            bmp = run.Surface.Render();
            var png = ScreenShot.PngBytes(bmp);
            if (run.Entry is null)
            {
                var (entry, persistTask) = _store.AddPendingDeferred(bmp, "", run.Kind, run.Extra, bmp, png, shotsCfg: run.Cfg);
                run.Entry = entry;
                var diag = run.Diag;
                run.Persist = persistTask.ContinueWith(t =>
                {
                    bool saved = t.Status == TaskStatus.RanToCompletion && _store.ImagePath(entry) is not null;
                    if (!saved) AppLog.Error("mark: ログの画像の保存に失敗", t.Exception?.GetBaseException() ?? new Exception("no file"));
                    diag["entry_id"] = LogStore.GetStr(entry, "id") ?? "";
                    _store.Finish(entry, MarkLogText, saved ? "ok" : "failed", LogStore.ToNode(diag) as JsonObject);
                    Ui(() =>
                    {
                        if (!saved) MarkSaveFailed();
                        _logPage.RefreshOrAppend(entry);
                    });
                    return saved;
                }, TaskScheduler.Default);
            }
            else
            {
                var entry = run.Entry;
                run.Persist = run.Persist.ContinueWith(_ =>
                {
                    bool saved = _store.ReplaceImage(entry, png);
                    if (!saved) AppLog.Warning("mark: ログの画像を差し替えられない");
                    Ui(() =>
                    {
                        if (!saved) MarkSaveFailed();
                        _logPage.ReloadThumb(entry);
                    });
                    return saved;
                }, TaskScheduler.Default);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("mark: ログに残せない", ex);
            run.Persist = run.Persist.ContinueWith(_ => false, TaskScheduler.Default);
            Ui(MarkSaveFailed);
        }
        if (clear != MarkClear.None)
        {
            _markRun = null;
            run.Surface.Changed = null;   // 下ろした後に遅れて来る自動コピーで、新しいクリップボードを上書きしない
            if (clear == MarkClear.Immediate)
            {
                _ops.ClearMark(fade: false);
            }
            else if (clear == MarkClear.Fade)
            {
                run.Surface.IsHitTestVisible = false;
                _ops.ClearMark(fade: true);
            }
            else
            {
                // KeepVisual: 窓ごと閉じるので、解答欄へ戻さず描いた絵のままフェードアウトして閉じる（修正J233）
                run.Surface.IsHitTestVisible = false;
            }
        }
        return (run.Persist, bmp);
    }

    private void MarkSaveFailed() =>
        _setStatus(Lang.T("スクショをログに保存できませんでした（app.log参照）", "Could not save the screenshot to the log (see app.log)"));

    /// <summary>右クリックの「画像をコピー」「パスをコピー」: 今の姿でログに残し、画像とファイル、またはパスの文字をクリップボードへ</summary>
    private void CopyMark(MarkRun run, bool pathOnly)
    {
        if (_markRun != run) return;
        var (persist, bmp) = FlushMark(MarkClear.None);
        if (bmp is null) return;
        persist.ContinueWith(t => Ui(() =>
        {
            string? path = t.IsCompletedSuccessfully && t.Result && run.Entry is { } e ? _store.ImagePath(e) : null;
            try
            {
                if (pathOnly)
                {
                    if (path is null)
                    {
                        _setStatus(Lang.T("パスをコピーできませんでした（ファイルの保存に失敗。app.log参照）", "Could not copy the path (saving the file failed; see app.log)"));
                        return;
                    }
                    SetMarkClipboard(MarkSurface.BuildPathData(path));
                    AppLog.Info("mark: パスをクリップボードへ（" + path + "）");
                    _setStatus(Lang.T("スクショのパスをコピーしました", "Copied the screenshot path"));
                    return;
                }
                SetMarkClipboard(MarkSurface.BuildClipData(bmp, path));
                AppLog.Info("mark: 画像をクリップボードへ（" + (path ?? "ファイル無し") + "）");
                _setStatus(path is not null ? Lang.T("スクショの画像をコピーしました", "Copied the screenshot image")
                                            : Lang.T("画像だけコピーしました（ファイルの保存に失敗。app.log参照）", "Copied the image only (saving the file failed; see app.log)"));
            }
            catch (Exception ex)
            {
                AppLog.Error("mark: クリップボードへ入れられない", ex);
                _setStatus(Lang.T("コピーに失敗しました（app.log参照）", "Copy failed (see app.log)"));
            }
        }), TaskScheduler.Default);
    }

    /// <summary>プリセットを切り替えた。スクショモードでなくなったら、書き込みをログに残して薄れて下ろす</summary>
    internal void OnPresetSwitched()
    {
        if (_markRun is null || MarkModeNow()) return;
        FlushMark(MarkClear.Fade);
    }

    /// <summary>キャプチャ窓を閉じる時: 出しているスクショをログに残し、描いた絵のまま窓と一緒にフェードアウトさせる（修正J233）</summary>
    internal void FlushMarkOnClose()
    {
        if (_markRun is null) return;
        FlushMark(MarkClear.KeepVisual);
    }

    /// <summary>終了の時: 出しているスクショをログに残す（保存を少し待つ）</summary>
    private void FlushMarkOnQuit(int waitMs)
    {
        if (_markRun is null) return;
        var (persist, _) = FlushMark(MarkClear.None);
        try { persist.Wait(waitMs); } catch { }
    }

    /// <summary>画像の自動コピー（画像だけ。ファイル・パスは右クリックの「画像をコピー」「パスをコピー」で）</summary>
    private void AutoCopy(BitmapSource bmp)
    {
        if (!_cfg.Settings.MarkAutoCopy) return;   // 書き込みの通知を待つ間に OFF になった時もコピーしない
        try { SetMarkClipboard(MarkSurface.BuildClipData(bmp, null)); }
        catch (Exception ex)
        {
            AppLog.Warning("mark: 自動コピーに失敗（" + ex.Message + "）");
            _setStatus(Lang.T("画像を自動でコピーできませんでした（app.log参照）", "Could not copy the image automatically (see app.log)"));
        }
    }

    /// <summary>スクショモードのログの文（答えの代わり）</summary>
    internal static string MarkLogText => Lang.T("（スクショ）", "(screenshot)");
}
