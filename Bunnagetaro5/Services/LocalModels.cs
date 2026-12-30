using System.IO;

namespace Bunnagetaro5.Services;

/// <summary>持ち運び版で使うモデルのファイル（本体の gguf と、絵の部品の mmproj）。</summary>
public sealed record LocalModelFiles(string Dir, string Model, string? Mmproj);

/// <summary>
/// 持ち運び版のモデルの置き場所（Data\models\&lt;名前&gt;\）の読み取り。
/// モデルの名前から決まるフォルダに、本体の .gguf と（あれば）名前に mmproj を含む .gguf を置く。
/// 途中まで落とした物は .part なので数えない。
/// </summary>
public static class LocalModels
{
    /// <summary>モデルの名前をフォルダ名にする（使えない文字は _ に）</summary>
    public static string DirNameOf(string model)
    {
        var chars = (model ?? "").Trim().ToCharArray();
        var bad = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++)
            if (Array.IndexOf(bad, chars[i]) >= 0 || chars[i] == ':') chars[i] = '_';
        return new string(chars).Trim('.', ' ');
    }

    /// <summary>モデルのファイルを探す。フォルダが無い・本体の gguf が無ければ null</summary>
    public static LocalModelFiles? Resolve(string modelsDir, string model)
    {
        string name = DirNameOf(model);
        if (name.Length == 0) return null;
        string dir = Path.Combine(modelsDir, name);
        if (!Directory.Exists(dir)) return null;
        string[] ggufs;
        try { ggufs = Directory.GetFiles(dir, "*.gguf"); }
        catch { return null; }
        Array.Sort(ggufs, StringComparer.OrdinalIgnoreCase);
        // 一覧（LocalCatalog）にあるモデルは、一覧のファイルが全部そろっている時だけ「入っている」（J207。
        // 絵の部品を落とす途中で切れた物を、部品の無いまま使わない・「✓ 入っています」と出さない）
        if (LocalCatalog.All.FirstOrDefault(e => string.Equals(DirNameOf(e.Name), name, StringComparison.OrdinalIgnoreCase)) is { } entry
            && entry.Files.Any(f => !File.Exists(Path.Combine(dir, f))))
            return null;
        string? main = ggufs.FirstOrDefault(f => !IsMmproj(f));
        if (main is null) return null;
        string? mm = ggufs.FirstOrDefault(IsMmproj);
        return new LocalModelFiles(dir, main, mm);
    }

    private static bool IsMmproj(string path)
        => Path.GetFileName(path).Contains("mmproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>入っているモデルの名前（フォルダ名）と、ファイルの合計の大きさ</summary>
    public static Dictionary<string, long> Installed(string modelsDir)
    {
        var res = new Dictionary<string, long>();
        if (!Directory.Exists(modelsDir)) return res;
        foreach (string d in Directory.GetDirectories(modelsDir))
        {
            string name = Path.GetFileName(d);
            var f = Resolve(modelsDir, name);
            if (f is null) continue;
            long size = new FileInfo(f.Model).Length + (f.Mmproj is null ? 0 : new FileInfo(f.Mmproj).Length);
            res[name] = size;
        }
        return res;
    }
}
