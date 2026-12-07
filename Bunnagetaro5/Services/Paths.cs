using System.IO;

namespace Bunnagetaro5.Services;

/// <summary>
/// データの置き場所。ふつうの版は %APPDATA%\Bunnagetaro5 だけを読み書きする。
/// 持ち運び版（exe の横に portable.txt がある）は、exe の横の Data フォルダだけを使う（USB メモリごと持ち歩ける）。
/// </summary>
public sealed class Paths
{
    /// <summary>持ち運び版の印のファイル名（exe の横。中身は説明の1行）</summary>
    public const string PortableMarker = "portable.txt";

    /// <summary>持ち運び版のデータのフォルダ名（exe の横）</summary>
    public const string PortableDataName = "Data";

    public string Root { get; }      // ふつうの版: %APPDATA%\Bunnagetaro5 ／ 持ち運び版: exe の横の Data
    public string BaseDir { get; }   // exe のあるフォルダ
    public bool Portable { get; }    // 持ち運び版か（BaseDir に portable.txt がある）

    /// <param name="root">データの置き場所を決め打ちする（テスト用）。null なら上の決まりで選ぶ</param>
    /// <param name="baseDir">exe のあるフォルダ（テスト用）。null なら実行中の exe のフォルダ</param>
    public Paths(string? root = null, string? baseDir = null)
    {
        BaseDir = baseDir ?? AppContext.BaseDirectory;
        Portable = IsPortableDir(BaseDir);
        if (root is not null) Root = root;
        else if (Portable) Root = Path.Combine(BaseDir, PortableDataName);
        else Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bunnagetaro5");
    }

    /// <summary>そのフォルダに持ち運び版の印があるか</summary>
    public static bool IsPortableDir(string dir)
    {
        try { return File.Exists(Path.Combine(dir, PortableMarker)); }
        catch { return false; }
    }

    public string ConfigJson => Path.Combine(Root, "config.json");
    public string ConfigBak => ConfigJson + ".bak";
    public string LogsDir => Path.Combine(Root, "logs");
    public string EntriesJson => Path.Combine(LogsDir, "entries.json");
    public string ImagesDir => Path.Combine(LogsDir, "images");
    public string DefaultShotsDir => Path.Combine(Root, "shots");
    public string AppLogFile => Path.Combine(Root, "app.log");
    public string CrashLog => Path.Combine(Root, "crash.log");
    /// <summary>持ち運び版でアプリから落としたモデルの置き場所（Data\models）</summary>
    public string ModelsDir => Path.Combine(Root, "models");
    /// <summary>持ち運び版に同梱した llama.cpp のフォルダ（exe の横の Engine\llama）</summary>
    public string EngineDir => Path.Combine(BaseDir, "Engine", "llama");
}
