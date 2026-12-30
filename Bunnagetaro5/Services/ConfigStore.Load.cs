using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bunnagetaro5.Services;

/// <summary>config.json の読み込み・壊れた時の退避・既定のキーの補い・プリセットのモデルの扱い（ConfigStore を分けたもの）</summary>
public sealed partial class ConfigStore
{
    // ---------------------------------------------------------------- 読み込み

    /// <summary>config.json を読む（無ければ既定値）。
    /// 引っ越しを実施したら、ここで一度ディスクへ書き戻す。</summary>
    public void Load()
    {
        Migrations.Clear();
        LoadWarning = null;
        try { Directory.CreateDirectory(Paths.Root); } catch { }

        Root = DefaultConfig();
        HadSaved = false;
        bool loadFailed = false;
        bool hadConfigFile = File.Exists(Paths.ConfigJson);   // 前の版から上げた人か、新しく入れた人かの印（J199）
        if (File.Exists(Paths.ConfigJson))
        {
            try
            {
                // utf-8-sig相当: ReadAllTextがBOMを処理してくれる
                JsonNode? node;
                using (var fs = new FileStream(Paths.ConfigJson, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    node = JsonNode.Parse(fs);
                if (node is JsonObject saved)
                {
                    HadSaved = true;
                    Root = saved;
                    // 既定値の引っ越しとプリセットの追加は「読めたファイルの元の値」で
                    // 判断する（既定で埋めた値で判断しない）。埋めるのはその後
                    ApplyDefaultMigrations(saved);
                    OfferDefaultPresets(saved);
                    FillMissingKeysWithDefaults(saved);
                }
                else
                {
                    loadFailed = true;
                    AppLog.Error("config load failed: root is not JsonObject");
                }
            }
            catch (Exception e)
            {
                loadFailed = true;
                AppLog.Error("config load failed", e);
                Root = DefaultConfig();
            }

            if (loadFailed)
            {
                Root = DefaultConfig();
                string? badName = BackupCorruptConfig();
                string msg = badName is not null
                    ? Lang.T($"設定ファイルが読めなかったので既定で起動しました。元は {badName} に残してあります", $"The settings file could not be read, so the app started with defaults. The original is kept as {badName}")
                    : Lang.T("設定ファイルが読めなかったので既定で起動しました", "The settings file could not be read, so the app started with defaults");
                LoadWarning = msg;
                AppLog.Warning(msg);
            }
        }

        // 手編集configのbase_urlも読み込み時点で正規化する。解析不能ならDEFAULTへ退避
        // （不正値で走り続けて後で意味不明に失敗するよりマシ）
        try
        {
            string nb = NormBase(GetStr("base_url"));
            if (SafeHost(nb) is null)
            {
                AppLog.Warning(Lang.T("configのbase_urlが解析不能のためDEFAULTに退避: ", "config base_url could not be parsed, falling back to DEFAULT: ") + GetStr("base_url"));
                nb = DefaultBaseUrl;
            }
            Root["base_url"] = nb;
        }
        catch
        {
            Root["base_url"] = DefaultBaseUrl;
        }

        NormalizeBaseUrlList();
        NormalizePrompts(HadSaved);
        DropGlobalSettings(Root);   // 修正J121: グローバル設定をなくす（今の値をプリセットへ写す。プリセットの引っ越しの後に）

        // 引っ越しを実施したら一度ディスクへ書き戻す
        // （忘れると直したつもりが次回また引っ越しになるのでここでやる）
        // ただし壊れた config.json を読んで既定起動した回は、起動直後の Save() をしない
        bool engineDecided = DecideEngine(hadConfigFile);
        // 新しく入れた人が内蔵エンジンで始める時だけ、既定のプリセットを最初から内蔵エンジンの名前で作る（J201。ログに出る）。
        // すでに設定がある人のプリセットは決して書き換えない
        bool freshNames = !hadConfigFile && !loadFailed && !GetStr("engine", "local").Trim().Equals("ollama", StringComparison.OrdinalIgnoreCase)
            && LocalCatalog.ApplyBuiltinNamesToFreshPresets(Root["prompts"]) > 0;
        if (freshNames) engineDecided = true;
        if ((!HadSaved && !loadFailed) || Migrations.Count > 0 || (engineDecided && !loadFailed))
            Save();
        Settings.RaiseAll();
    }

    /// <summary>
    /// 設定 engine（local＝内蔵エンジン / ollama）が無い時の決め方（J199）。ふつうの版だけ。
    /// 設定ファイルがすでにあった（前の版から上げた）人は ollama を書き込んで今まで通り。
    /// 設定ファイルが無かった（新しく入れた）人は local を書き込む。どちらもログに出す。
    /// 持ち運び版は engine が無い時は内蔵エンジン（今まで通り。何も書かない）。
    /// engine を書いたら true
    /// </summary>
    private bool DecideEngine(bool hadConfigFile)
    {
        if (Paths.Portable) return false;
        if (GetStr("engine", "").Trim().Length > 0) return false;
        string e = hadConfigFile ? "ollama" : "local";
        Root["engine"] = e;
        AppLog.Info(hadConfigFile
            ? Lang.T("前の版の設定があるので Ollama のまま始めます（設定の「AI接続」で切り替えられます）。engine=ollama を書き込みました",
                     "Settings from a previous version were found, so the app keeps using Ollama (you can switch it in Settings > LLM connection). Wrote engine=ollama")
            : Lang.T("新しく入れたので内蔵エンジン（llama.cpp）で始めます（設定の「AI接続」で Ollama に切り替えられます）。engine=local を書き込みました",
                     "New install: starting with the built-in engine (llama.cpp); you can switch to Ollama in Settings > LLM connection. Wrote engine=local"));
        return true;
    }

    private const int MaxBadBackups = 3;

    /// <summary>接続先URL履歴を正規化・重複排除し、既定URLと現在のbase_urlを必ず含める。</summary>
    private void NormalizeBaseUrlList()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new JsonArray();
        void AddIfValid(string raw)
        {
            string norm = NormBase(raw);
            if (SafeHost(norm) is null) return;
            if (seen.Add(norm)) list.Add(JsonValue.Create(norm));
        }

        if (Root["base_url_list"] is JsonArray arr)
        {
            foreach (var n in arr)
            {
                string s = NodeToStr(n);
                if (s.Length > 0) AddIfValid(s);
            }
        }
        AddIfValid(DefaultBaseUrl);
        AddIfValid(GetStr("base_url", DefaultBaseUrl));
        Root["base_url_list"] = list;
    }

    /// <summary>壊れた config.json を config.json.bad-&lt;日時&gt; へ写し、最新3つまで残す。</summary>
    private string? BackupCorruptConfig()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string basePath = Paths.ConfigJson + ".bad-" + stamp;
            string badPath = basePath;
            for (int n = 1; File.Exists(badPath); n++)
                badPath = $"{basePath}-{n}";
            File.Copy(Paths.ConfigJson, badPath, overwrite: false);

            var old = Directory.GetFiles(Paths.Root, "config.json.bad-*")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(MaxBadBackups);
            foreach (var fi in old)
            {
                try { fi.Delete(); } catch { }
            }
            return Path.GetFileName(badPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("config bad backup failed", ex);
            return null;
        }
    }

    /// <summary>知らないキーは残し、既定にあって無いキーだけ既定値で埋める。</summary>
    private static void FillMissingKeysWithDefaults(JsonObject saved)
    {
        foreach (var kv in DefaultConfig())
            if (!saved.ContainsKey(kv.Key))
                saved[kv.Key] = kv.Value?.DeepClone();
    }

    /// <summary>プリセットのモデル（モデルはいつもプリセットごと）。</summary>
    public static string PresetModel(JsonObject? p) => p is null ? "" : NodeToStr(p["model"]).Trim();

    /// <summary>読み込み時のプリセットのモデル。持っていればそれ。無い古い config では、
    /// 今まで実際に使っていたモデルを写す:「グローバル設定を使う」を外したプリセットは
    /// settings の model、使うプリセットはグローバルの model</summary>
    private static string PresetModelFrom(JsonObject cfg, JsonObject p, bool useGlobal)
    {
        if (p.ContainsKey("model")) return NodeToStr(p["model"]).Trim();
        if (!useGlobal && p["settings"] is JsonObject st && NodeToStr(st["model"]).Trim() is { Length: > 0 } sm) return sm;
        return NodeToStr(cfg["model"]).Trim();
    }

    /// <summary>修正J121（SETTINGS_FLOW_ROUND1。人の判断 2026-11-27「グローバル設定はいらない」）:
    /// プリセットはいつも自分の設定を持つ。「グローバル設定を使う」だったプリセットは、今のグローバルの値を写してから外す
    /// （動きは変わらない・値は消さない）。専用の設定を持つプリセットも、足りないキーをグローバルの値で埋める</summary>
    internal static bool DropGlobalSettings(JsonObject root)
    {
        if (root["prompts"] is not JsonArray arr) return false;
        bool changed = false;
        foreach (var n in arr)
        {
            if (n is not JsonObject p) continue;
            bool own = p["use_global"] is JsonValue ug && ug.GetValueKind() == JsonValueKind.False;
            var raw = own ? p["settings"] : null;
            var st = PresetSettingsFrom(root, raw);
            if (!own || p["settings"] is not JsonObject old || old.ToJsonString() != st.ToJsonString())
            {
                p["settings"] = st;
                changed = true;
            }
            if (!own)
            {
                p["use_global"] = false;
                changed = true;
            }
        }
        if (changed) AppLog.Info(Lang.T("グローバル設定をなくした: グローバルを使っていたプリセットへ今の値を写した（修正J121）", "Removed the global settings: copied the current values into presets that used them (J121)"));
        return changed;
    }

    /// <summary>プリセット専用の設定を PresetKeys だけの形にそろえる。無いキーは
    /// グローバル（cfg）の今の値で埋める。</summary>
    public static JsonObject PresetSettingsFrom(JsonObject cfg, JsonNode? raw)
    {
        var defaults = DefaultConfig();
        var outObj = new JsonObject();
        foreach (string k in PresetKeys)
        {
            JsonNode? v = null;
            if (raw is JsonObject r && r.TryGetPropertyValue(k, out var rv) && rv is not null) v = rv;
            else if (cfg.TryGetPropertyValue(k, out var cv) && cv is not null) v = cv;
            else v = defaults[k];
            outObj[k] = v?.DeepClone();
        }
        return outObj;
    }
}
