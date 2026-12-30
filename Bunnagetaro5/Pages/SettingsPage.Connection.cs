using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>設定ページのAI接続（SettingsPage の partial class）。</summary>
public partial class SettingsPage
{
    // ---------------- AI接続 ----------------

    private void BuildAiSection()
    {
        var host = Pane(CatAi);
        host.Children.Add(Section(Lang.T("AI接続", "LLM connection"), first: true));

        var urlRow = new SettingRow("Ollama URL", Lang.T("例: http://localhost:11434", "e.g. http://localhost:11434"), MakeUrlBox());

        var connCtl = new StackPanel { Orientation = Orientation.Horizontal };
        _testBtn = new Button { Content = Lang.T("接続テスト", "Test connection"), Margin = new Thickness(0, 0, 6, 0), Name = "ConnTestButton" };
        _fetchBtn = new Button { Content = Lang.T("モデル一覧を取得", "Fetch models"), Name = "FetchModelsButton" };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style pst)
            _fetchBtn.Style = pst;
        _testBtn.Click += TestConn_Click;
        _fetchBtn.Click += FetchModels_Click;
        connCtl.Children.Add(_testBtn);
        connCtl.Children.Add(_fetchBtn);
        _connRow = new SettingRow(Lang.T("接続確認・モデル取得", "Connection and models"), "", connCtl);
        var ollamaCard = MakeGroupCard(urlRow, _connRow);
        ollamaCard.Name = "OllamaConnCard";
        _ollamaCard = ollamaCard;
        {
            // 内蔵エンジンの代わりに Ollama を使うか（設定 engine。OFF＝local、ON＝ollama。ふつうの版も持ち運び版も）
            _useOllamaChk = MakeSwitch("UseOllamaChk", !UsingBuiltinEngine);
            _useOllamaChk.Checked += (_, _) => SetUseOllama(true);
            _useOllamaChk.Unchecked += (_, _) => SetUseOllama(false);
            var useRow = new SettingRow(Lang.T("Ollama を使う（内蔵エンジンの代わりに）", "Use Ollama (instead of the built-in engine)"),
                Lang.T("OFF: 内蔵エンジン（llama.cpp）を使います。ON: 別に動かしている Ollama につなぎます", "OFF: use the built-in engine (llama.cpp). ON: connect to an Ollama you run separately"),
                _useOllamaChk);
            host.Children.Add(MakeGroupCard(useRow));
            var infoRow = new SettingRow(Lang.T("内蔵エンジン（llama.cpp）を使います。Ollama は要りません", "Using the built-in engine (llama.cpp). Ollama is not needed"), "", new TextBlock());
            _builtinInfoCard = MakeGroupCard(infoRow);
            _builtinInfoCard.Name = "BuiltinEngineInfoCard";
            host.Children.Add(_builtinInfoCard);
            host.Children.Add(ollamaCard);
            ApplyEngineVisibility();
        }

        // モデルを入れる・消すは、おすすめの一覧を持つ別のカード（SettingsPage.Pull.cs）。
        // Ollama の ON/OFF で中身が替わるので、入れ物に入れて作り直せるようにする
        host.Children.Add(Section(Lang.T("モデル", "Models")));
        _modelCardHost = new StackPanel { Name = "ModelCardHost" };
        _modelCardHost.Children.Add(BuildModelCard());
        host.Children.Add(_modelCardHost);
    }

    /// <summary>内蔵エンジン（llama.cpp）を使う設定か。設定 engine が ollama でなければ内蔵（ふつうの版も持ち運び版も）</summary>
    private bool UsingBuiltinEngine => LocalEngine.WantedFor(_cfg.Paths, _cfg);

    private System.Windows.Controls.Border _ollamaCard = null!;
    private System.Windows.Controls.Border? _builtinInfoCard;
    private StackPanel _modelCardHost = null!;
    internal CheckBox? UseOllamaCheck => _useOllamaChk;
    private CheckBox? _useOllamaChk;
    private bool _engineRevert;

    /// <summary>エンジンが替わったと、アプリ本体（前提チェックの測り直し）へ知らせる</summary>
    public Action? EngineChanged;

    /// <summary>Ollama の URL・接続テストのカードか、内蔵エンジンの案内か（いまの engine で出し分ける）</summary>
    private void ApplyEngineVisibility()
    {
        bool builtin = UsingBuiltinEngine;
        _ollamaCard.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;
        if (_builtinInfoCard is not null) _builtinInfoCard.Visibility = builtin ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>「Ollama を使う」の切り替え。再起動せずに、エンジン・接続のカード・モデルのカードを替える</summary>
    private void SetUseOllama(bool on)
    {
        if (_engineRevert) return;
        if (ModelOpBusy)
        {
            // 入れている・消している間は替えない（途中の物が行き場を無くす）
            _engineRevert = true;
            try { _useOllamaChk!.IsChecked = !on; }
            finally { _engineRevert = false; }
            ShowModelNote(Lang.T("モデルを入れている途中は切り替えられません（終わるか「やめる」を押してから）", "Cannot switch while a model is being installed or deleted (wait or press Cancel first)"));
            return;
        }
        _cfg.SetStr("engine", on ? "ollama" : "local");
        if (on) LocalEngine.Disable();   // llama-server を止める
        else LocalEngine.Enable(LocalEngine.CreateFor(_cfg.Paths));
        // 別のページの設定（プリセットのモデル名）は書き換えない。合わない名前は、使う時の知らせで代わりを言う（J201）
        AppLog.Info("engine switched: " + (on ? "ollama" : "local (built-in llama.cpp)"));
        ApplyEngineVisibility();
        // 前のエンジンのモデル一覧を残さない（取り直しに失敗しても、前の側の名前が候補に出たままにならない。J210）
        RememberModelList(new List<string>());
        _modelSizes = new Dictionary<string, long>();
        ReloadModelList();
        _modelCardHost.Children.Clear();
        _modelCardHost.Children.Add(BuildModelCard());
        SaveSoon();
        EngineChanged?.Invoke();
        _ = RefreshModelsAsync(_urlBox.Text.Trim());   // 一覧を替えた側のものへ取り直す
    }

    private sealed class UrlDeletableConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string s && s != ConfigStore.DefaultBaseUrl ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    private ComboBox MakeUrlBox()
    {
        _urlBox = new ComboBox
        {
            IsEditable = true,
            Width = 280,
            HorizontalAlignment = HorizontalAlignment.Right,
            Name = "UrlBox",
        };
        var baseItemStyle = Application.Current?.TryFindResource(typeof(ComboBoxItem)) as Style;
        var itemStyle = new Style(typeof(ComboBoxItem), baseItemStyle);
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        _urlBox.ItemContainerStyle = itemStyle;
        _urlBox.ItemTemplate = MakeUrlItemTemplate();

        ReloadUrlList();
        _fillingUrl = true;
        try { _urlBox.Text = _cfg.Settings.BaseUrl; }
        finally { _fillingUrl = false; }
        _urlBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitUrl(); e.Handled = true; }
        };
        BindCommitOnFocusLoss(_urlBox, CommitUrl);
        _urlBox.SelectionChanged += (_, _) =>
        {
            if (_fillingUrl) return;
            if (_urlBox.SelectedItem is string s && s.Length > 0)
            {
                _urlBox.Text = s;
                CommitUrl();
            }
        };
        return _urlBox;
    }

    private DataTemplate MakeUrlItemTemplate()
    {
        var dt = new DataTemplate(typeof(string));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var col1 = new FrameworkElementFactory(typeof(ColumnDefinition));
        col1.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var col2 = new FrameworkElementFactory(typeof(ColumnDefinition));
        col2.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        grid.AppendChild(col1);
        grid.AppendChild(col2);

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(Grid.ColumnProperty, 0);

        var del = new FrameworkElementFactory(typeof(Button));
        del.SetValue(FrameworkElement.NameProperty, "UrlRowDelButton");
        del.SetValue(ContentControl.ContentProperty, Lang.T("×", "×"));
        del.SetValue(FrameworkElement.WidthProperty, 20.0);
        del.SetValue(FrameworkElement.HeightProperty, 20.0);
        del.SetValue(Control.FontSizeProperty, 11.0);
        del.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        del.SetValue(FrameworkElement.ToolTipProperty, Lang.T("履歴から削除", "Remove from history"));
        del.SetValue(FrameworkElement.StyleProperty, MakeSubtleDelButtonStyle());
        del.SetValue(Grid.ColumnProperty, 1);
        del.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding
        {
            Converter = new UrlDeletableConverter(),
        });
        del.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler((s, e) =>
            {
                e.Handled = true;
                if (s is FrameworkElement fe && fe.DataContext is string u)
                    DeleteUrlFromHistory(u);
            }));

        grid.AppendChild(text);
        grid.AppendChild(del);
        dt.VisualTree = grid;
        return dt;
    }

    private static Style MakeSubtleDelButtonStyle()
    {
        var st = new Style(typeof(Button));
        st.Setters.Add(new Setter(Control.OverridesDefaultStyleProperty, true));
        st.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        st.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        st.Setters.Add(new Setter(Control.ForegroundProperty, SettingRow.SubtleBrush()));
        st.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
        st.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));

        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0));
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(20, 0, 0, 0))));
        tpl.Triggers.Add(hover);

        st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        return st;
    }

    internal void DeleteUrlFromHistory(string target)
    {
        string norm = ConfigStore.NormBase(target);
        if (norm == ConfigStore.DefaultBaseUrl) return;
        var list = (_cfg.Settings.BaseUrlList as JsonArray)?
            .Select(x => S(x)).Where(x => x.Trim().Length > 0).ToList() ?? new List<string>();
        if (!list.Remove(norm)) return;
        if (!list.Contains(ConfigStore.DefaultBaseUrl))
            list.Insert(0, ConfigStore.DefaultBaseUrl);

        var arr = new JsonArray();
        foreach (var u in list) arr.Add(JsonValue.Create(u));
        _cfg.Settings.BaseUrlList = arr;

        bool wasActive = _cfg.Settings.BaseUrl == norm;
        string next = wasActive ? list[0] : _cfg.Settings.BaseUrl;
        if (wasActive)
        {
            _cfg.Settings.BaseUrl = next;
            _fillingUrl = true;
            try { _urlBox.Text = next; }
            finally { _fillingUrl = false; }
        }
        ReloadUrlList();
        SaveSoon();
        if (wasActive) _ = RefreshModelsAsync(next);
    }

    private void ReloadUrlList()
    {
        var list = (_cfg.Settings.BaseUrlList as JsonArray)?
            .Select(x => S(x)).Where(x => x.Trim().Length > 0).ToList() ?? new List<string>();
        if (!list.Contains(ConfigStore.DefaultBaseUrl))
            list.Insert(0, ConfigStore.DefaultBaseUrl);
        string cur = _cfg.Settings.BaseUrl;
        if (cur.Length > 0 && !list.Contains(cur))
            list.Add(cur);

        string keep = _urlBox.Text;
        _fillingUrl = true;
        try
        {
            _urlBox.ItemsSource = list;
            _urlBox.Text = keep;
        }
        finally { _fillingUrl = false; }
    }

    private void RememberUrl(string norm)
    {
        var list = (_cfg.Settings.BaseUrlList as JsonArray)?
            .Select(x => S(x)).Where(x => x.Trim().Length > 0).ToList() ?? new List<string>();
        if (list.Contains(norm)) return;
        list.Add(norm);
        var arr = new JsonArray();
        foreach (var u in list) arr.Add(JsonValue.Create(u));
        _cfg.Settings.BaseUrlList = arr;
        ReloadUrlList();
        SaveSoon();
    }

    private bool _committingUrl;

    /// <summary>URL欄の確定（空→既定、localhost以外へ変える前に確認、壊れたURLは保存しない）。</summary>
    private void CommitUrl()
    {
        if (_committingUrl) return;
        _committingUrl = true;
        try
        {
            CommitUrlCore();
        }
        finally
        {
            _committingUrl = false;
        }
    }

    private void CommitUrlCore()
    {
        string url = _urlBox.Text.Trim();
        if (url.Length == 0) url = ConfigStore.DefaultBaseUrl;
        var norm = ConfigStore.NormBase(url);
        var host = ConfigStore.SafeHost(norm);
        var old = _cfg.Settings.BaseUrl;
        if (host is null)
        {
            ShowConnNote(Lang.T("URLが不正です（サーバー名・ポートが空/不正、または不正な文字を含む）。例: http://localhost:11434", "Invalid URL (missing or bad host/port, or invalid characters). e.g. http://localhost:11434"));
            return;
        }
        if (norm != old && host is not ("localhost" or "127.0.0.1" or "::1" or "[::1]"))
        {
            var owner = Window.GetWindow(this);
            var r = owner is null
                ? MessageBoxResult.Yes
                : MessageBox.Show(owner,
                    Lang.T("AIサーバーがローカル以外（" + host + "）を向いています。\n" +
                           "スクリーンショットの内容がこのサーバーへ送られます。続けていいですか？",
                           "The LLM server points somewhere other than this PC (" + host + ").\n" +
                           "Screenshot contents will be sent to this server. Continue?"),
                    Lang.T("localhost以外のAIサーバー", "LLM server other than localhost"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes)
            {
                _fillingUrl = true;
                try { _urlBox.Text = old; }
                finally { _fillingUrl = false; }
                ShowConnNote(Lang.T("URLの変更を取り消しました。URLをlocalhost（例: http://localhost:11434）にしてください", "URL change cancelled. Please use localhost (e.g. http://localhost:11434)"));
                return;
            }
        }
        _fillingUrl = true;
        try { _urlBox.Text = norm; }
        finally { _fillingUrl = false; }
        RememberUrl(norm);
        if (norm != old)
        {
            _cfg.Settings.BaseUrl = norm;
            SaveSoon();
            _ = RefreshModelsAsync(norm);
            return;
        }
        ShowConnNote("");
    }

    private void ShowConnNote(string note) => _connRow.SetDesc(note);

    private async void TestConn_Click(object sender, RoutedEventArgs e)
    {
        _testBtn.IsEnabled = false;
        _fetchBtn.IsEnabled = false;
        ShowConnNote(Lang.T("接続テスト中…", "Testing connection…"));
        try
        {
            var info = await OllamaClient.GetTagInfoAsync(_urlBox.Text.Trim());
            var names = new List<string>(info.Keys);
            var eff = _cfg.EffectiveConfig();
            var model = eff.TryGetPropertyValue("model", out var mn) ? ConfigStore.NodeToStr(mn) : "";
            // vision対応の判定（モデル情報を見る）
            if (!OllamaClient.ModelInstalled(model, names))
            {
                var heads = string.Join(", ",
                    names.Take(8).Select(n => n + " " + OllamaClient.FmtGb(info.TryGetValue(n, out var b) ? b : 0)));
                ShowConnNote(Lang.T(
                    "⚠ つながりました（モデル " + names.Count + " 個）。ただし " + model +
                    " は導入済みモデルにありません（" + (heads.Length > 0 ? heads : "なし") + "）。" +
                    "下の「モデル」のカードから入れられます（ollama pull " + model + " でも入れられます）",
                    "⚠ Connected (" + names.Count + " models), but " + model +
                    " is not installed (" + (heads.Length > 0 ? heads : "none") + "). " +
                    "You can install it from the Models card below (or with: ollama pull " + model + ")."));
            }
            else
            {
                ShowConnNote(Lang.T("つながりました（モデル " + names.Count + " 個）", "Connected (" + names.Count + " models)"));
            }
        }
        catch (Exception ex)
        {
            ShowConnNote(Lang.T("❌ 接続失敗: ", "❌ Connection failed: ") + ex.Message);
        }
        finally
        {
            _testBtn.IsEnabled = true;
            _fetchBtn.IsEnabled = true;
        }
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
        => await RefreshModelsAsync(_urlBox.Text.Trim());

    private async System.Threading.Tasks.Task RefreshModelsAsync(string url)
    {
        _connCts?.Cancel();
        _connCts?.Dispose();
        var cts = new System.Threading.CancellationTokenSource();
        _connCts = cts;

        _testBtn.IsEnabled = false;
        _fetchBtn.IsEnabled = false;
        ShowConnNote(Lang.T("取得中…", "Fetching…"));
        try
        {
            var info = await OllamaClient.GetTagInfoAsync(url, cts.Token);
            if (cts.IsCancellationRequested) return;
            var names = info.Keys.ToList();
            names.Sort(StringComparer.Ordinal);
            // 導入済み一覧をsettingsへ控える（同じ並びなら書かない）
            RememberModelList(names);
            _modelSizes = info;
            ReloadModelList();
            SaveSoon();
            ShowConnNote(Lang.T("✅ 導入済み " + names.Count + "件 / ", "✅ " + names.Count + " installed / ") + OllamaClient.SizesLine(info, names));
            _setStatus(Lang.T("モデル一覧を更新（" + names.Count + "件）", "Model list updated (" + names.Count + ")"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                ShowConnNote(Lang.T("取得失敗: ", "Fetch failed: ") + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_connCts, cts))
            {
                _testBtn.IsEnabled = true;
                _fetchBtn.IsEnabled = true;
            }
        }
    }

    /// <summary>モデル欄の候補: 導入済み Ollama モデル一覧（model_list）。
    /// 内蔵の OCR は「ぶん投げ方」へ移したため AI モデル一覧には混ぜない</summary>
    private List<string> ModelChoices() =>
        (_cfg.Settings.ModelList as JsonArray)?
            .Select(x => S(x)).Where(x => x.Trim() != "" && !BuiltinOcr.IsBuiltin(S(x))).ToList() ?? new List<string>();

    /// <summary>設定ページの生成欄のモデル候補を、いま保存してある model_list で入れ直す
    /// （起動時の一覧読みが終わった時など）。欄の書きかけの文字は変えない</summary>
    public void ReloadModelList()
    {
        var ml = ModelChoices();
        string keep = _modelCb.Text;
        string keepVlm = _ocrVlmModelCb.Text;
        bool wasFilling = _filling;
        _filling = true;
        try
        {
            _modelCb.ItemsSource = ml;
            _modelCb.Text = keep;
            _ocrVlmModelCb.ItemsSource = ml;
            _ocrVlmModelCb.Text = keepVlm;
        }
        finally { _filling = wasFilling; }
        ReloadRemoveList();
    }

    /// <summary>導入済み一覧を model_list に控える。同じ並びなら書かない。変えたら true</summary>
    public bool RememberModelList(List<string> names)
    {
        if (_cfg.Settings.ModelList is JsonArray cur)
        {
            bool same = cur.Count == names.Count;
            if (same)
            {
                for (int i = 0; i < names.Count; i++)
                {
                    if (cur[i] is not null && cur[i]!.GetValueKind() == JsonValueKind.String &&
                        cur[i]!.GetValue<string>() == names[i]) continue;
                    same = false;
                    break;
                }
            }
            if (same) return false;
        }
        var arr = new JsonArray();
        foreach (var n in names) arr.Add(JsonValue.Create(n));
        _cfg.Settings.ModelList = arr;
        return true;
    }
}

