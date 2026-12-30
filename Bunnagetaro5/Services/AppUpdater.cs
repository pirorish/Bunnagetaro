using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Bunnagetaro5.Services;

/// <summary>
/// アプリ内アップデート（修正J234）。
/// GitHub Releases（pirorish/Bunnagetaro）の最新版を確認し、zip を一時フォルダへダウンロード・展開し、
/// 終了後に本体と必要なファイルを差し替えて再起動する。
/// 持ち運び版の Data フォルダと portable.txt は絶対に触らない。
/// </summary>
public static class AppUpdater
{
    public const string ReleaseApiUrl = "https://api.github.com/repos/pirorish/Bunnagetaro/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/pirorish/Bunnagetaro/releases";
    private const string ExeName = "Bunnagetaro.exe";

    public sealed record ReleaseInfo(
        string Version,
        string Tag,
        string Notes,
        string HtmlUrl,
        string? AssetName,
        string? AssetUrl,
        long AssetSize);

    public sealed record CheckResult(
        bool Success,
        bool HasUpdate,
        ReleaseInfo? Release,
        string? ErrorMessage);

    private static readonly HttpClient SharedHttp = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Bunnagetaro5/" + AppVersion.Text);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    // ---------------- バージョン比較・JSON 解析（純関数） ----------------

    /// <summary>タグ名や版（"v1.8.0", "1.8.0-beta" 等）を Major.Minor.Build として読む</summary>
    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int cut = s.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) s = s[..cut];
        var parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        if (!int.TryParse(parts[0], out int maj) || maj < 0) return false;
        if (!int.TryParse(parts[1], out int min) || min < 0) return false;
        int build = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out build) || build < 0)) return false;
        version = new Version(maj, min, build);
        return true;
    }

    /// <summary>latest が current より新しいか</summary>
    public static bool IsNewer(string? latestTag, string? currentVersion)
    {
        if (!TryParseVersion(latestTag, out var latest)) return false;
        if (!TryParseVersion(currentVersion, out var cur)) return false;
        return latest > cur;
    }

    /// <summary>GitHub Releases API（/releases/latest）の JSON を読む</summary>
    public static ReleaseInfo? ParseReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        string tag = root.TryGetProperty("tag_name", out var tn) && tn.ValueKind == JsonValueKind.String
            ? tn.GetString() ?? "" : "";
        if (!TryParseVersion(tag, out var ver)) return null;
        string version = $"{ver.Major}.{ver.Minor}.{ver.Build}";
        string notes = root.TryGetProperty("body", out var bd) && bd.ValueKind == JsonValueKind.String
            ? bd.GetString() ?? "" : "";
        string htmlUrl = root.TryGetProperty("html_url", out var hu) && hu.ValueKind == JsonValueKind.String
            ? hu.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

        string? assetName = null;
        string? assetUrl = null;
        long assetSize = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            string? fallbackName = null;
            string? fallbackUrl = null;
            long fallbackSize = 0;
            foreach (var a in assets.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                string name = a.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String
                    ? nm.GetString() ?? "" : "";
                string url = a.TryGetProperty("browser_download_url", out var du) && du.ValueKind == JsonValueKind.String
                    ? du.GetString() ?? "" : "";
                long size = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;
                if (string.IsNullOrEmpty(url) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = url;
                    assetSize = size;
                    break;
                }
                if (fallbackUrl is null)
                {
                    fallbackName = name;
                    fallbackUrl = url;
                    fallbackSize = size;
                }
            }
            if (assetUrl is null && fallbackUrl is not null)
            {
                assetName = fallbackName;
                assetUrl = fallbackUrl;
                assetSize = fallbackSize;
            }
        }
        return new ReleaseInfo(version, tag, notes, htmlUrl, assetName, assetUrl, assetSize);
    }

    // ---------------- 最新版の確認 ----------------

    /// <summary>GitHub Releases で最新版を確認する</summary>
    public static Task<CheckResult> CheckAsync(CancellationToken ct = default)
        => CheckAsync(SharedHttp, ReleaseApiUrl, AppVersion.Text, ct);

    internal static async Task<CheckResult> CheckAsync(HttpClient http, string apiUrl, string currentVersion, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(apiUrl, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                // まだリリースが無いリポジトリは「最新」と同じ扱い（エラーにしない）
                return new CheckResult(true, false, null, null);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new CheckResult(false, false, null,
                    Lang.T($"更新の確認に失敗しました（HTTP {(int)resp.StatusCode}）",
                           $"Update check failed (HTTP {(int)resp.StatusCode})"));
            }
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var info = ParseReleaseJson(json);
            if (info is null)
            {
                return new CheckResult(false, false, null,
                    Lang.T("更新情報の読み取りに失敗しました", "Could not read the release info"));
            }
            bool newer = IsNewer(info.Tag, currentVersion);
            return new CheckResult(true, newer, info, null);
        }
        catch (OperationCanceledException)
        {
            return new CheckResult(false, false, null,
                Lang.T("更新の確認が時間切れになりました", "Update check timed out"));
        }
        catch (Exception ex)
        {
            AppLog.Warning("update: check failed: " + ex.Message);
            return new CheckResult(false, false, null,
                Lang.T("更新を確認できませんでした（通信環境を確認してください）",
                       "Could not check for updates (check your connection)"));
        }
    }

    // ---------------- ダウンロード・展開・差し替え ----------------

    /// <summary>zip をダウンロードして一時フォルダへ安全に展開し、(一時フォルダ, 展開ルート) を返す</summary>
    public static async Task<(string TempDir, string PackageRoot)> DownloadAndStageAsync(
        string assetUrl, Action<double?>? onProgress = null, CancellationToken ct = default)
        => await DownloadAndStageAsync(SharedHttp, assetUrl, onProgress, ct).ConfigureAwait(false);

    internal static async Task<(string TempDir, string PackageRoot)> DownloadAndStageAsync(
        HttpClient http, string assetUrl, Action<double?>? onProgress, CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "BunnagetaroUpdate_" + Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(tempDir, "update.zip");
        string extractDir = Path.Combine(tempDir, "extracted");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, assetUrl);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(zipPath))
            {
                var buf = new byte[81920];
                long readTotal = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    readTotal += n;
                    onProgress?.Invoke(total is > 0 ? Math.Clamp((double)readTotal / total.Value, 0.0, 1.0) : null);
                }
            }
            ExtractZipSafely(zipPath, extractDir);
            string pkgRoot = ResolvePackageRoot(extractDir);
            return (tempDir, pkgRoot);
        }
        catch
        {
            try { Directory.Delete(tempDir, true); } catch { }
            throw;
        }
    }

    /// <summary>Zip Slip を防ぎつつ zip を展開する</summary>
    internal static void ExtractZipSafely(string zipPath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        string fullDest = Path.GetFullPath(destDir);
        if (!fullDest.EndsWith(Path.DirectorySeparatorChar)) fullDest += Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            string outPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!outPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("unsafe zip entry: " + entry.FullName);
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(outPath);
                continue;
            }
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            entry.ExtractToFile(outPath, overwrite: true);
        }
    }

    /// <summary>展開先直下に単一フォルダだけがある場合はその中をルートにする。Bunnagetaro.exe が無ければ例外</summary>
    internal static string ResolvePackageRoot(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, ExeName))) return extractDir;
        var dirs = Directory.GetDirectories(extractDir);
        var files = Directory.GetFiles(extractDir);
        if (files.Length == 0 && dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], ExeName)))
            return dirs[0];
        throw new InvalidDataException(Lang.T("更新パッケージに Bunnagetaro.exe が見つかりませんでした",
                                              "Bunnagetaro.exe was not found in the update package"));
    }

    /// <summary>ユーザー固有ファイル（Data フォルダ・portable.txt）として保護すべき相対パスか</summary>
    internal static bool IsProtectedRelativePath(string relPath)
    {
        string norm = relPath.Replace('/', '\\').TrimStart('\\');
        if (norm.Equals("portable.txt", StringComparison.OrdinalIgnoreCase)) return true;
        if (norm.Equals("Data", StringComparison.OrdinalIgnoreCase)) return true;
        if (norm.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>展開済みパッケージからアプリフォルダへファイルを反映する（Data・portable.txt は保護、
    /// Engine を含むパッケージなら旧 Engine の不要ファイルも整理、update_delete.txt があれば指定ファイルを削除）。
    /// テスト用かつ差し替え仕様の正本</summary>
    internal static void CopyPackageFiles(string packageRoot, string appDir)
    {
        string srcEngine = Path.Combine(packageRoot, "Engine");
        string dstEngine = Path.Combine(appDir, "Engine");
        if (Directory.Exists(srcEngine) && Directory.Exists(dstEngine))
            Directory.Delete(dstEngine, true);

        foreach (string file in Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(packageRoot, file);
            if (IsProtectedRelativePath(rel)) continue;
            if (rel.Equals("update_delete.txt", StringComparison.OrdinalIgnoreCase)) continue;
            string dst = Path.Combine(appDir, rel);
            string? dir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(file, dst, overwrite: true);
        }

        string delList = Path.Combine(packageRoot, "update_delete.txt");
        if (File.Exists(delList))
        {
            string fullApp = Path.GetFullPath(appDir);
            if (!fullApp.EndsWith(Path.DirectorySeparatorChar)) fullApp += Path.DirectorySeparatorChar;
            foreach (string raw in File.ReadAllLines(delList))
            {
                string rel = raw.Trim();
                if (rel.Length == 0 || rel.StartsWith('#') || IsProtectedRelativePath(rel)) continue;
                string target = Path.GetFullPath(Path.Combine(appDir, rel));
                if (!target.StartsWith(fullApp, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(target)) File.Delete(target);
                else if (Directory.Exists(target)) Directory.Delete(target, true);
            }
        }
    }

    /// <summary>終了待ち → ファイル差し替え（Data・portable.txt 保護）→ 再起動 → 一時掃除 の PowerShell スクリプトを作る</summary>
    internal static string BuildApplyScript(int processId, string packageRoot, string appDir, string exePath, string tempDir)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        return $$"""
$ErrorActionPreference = 'SilentlyContinue'
$targetPid = {{processId}}
$srcDir = {{Q(packageRoot)}}
$appDir = {{Q(appDir)}}
$exePath = {{Q(exePath)}}
$tempDir = {{Q(tempDir)}}

# 元のアプリが終了するまで最大30秒待つ
for ($i = 0; $i -lt 150; $i++) {
    if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 200
}
Start-Sleep -Milliseconds 300

# Engine を含むパッケージなら古い Engine を消してから入れ替える（不要な旧ファイルが残らないように）
$srcEngine = Join-Path $srcDir 'Engine'
$dstEngine = Join-Path $appDir 'Engine'
if ((Test-Path -LiteralPath $srcEngine) -and (Test-Path -LiteralPath $dstEngine)) {
    Remove-Item -LiteralPath $dstEngine -Recurse -Force -ErrorAction SilentlyContinue
}

# Data フォルダと portable.txt は絶対に触らない
Get-ChildItem -LiteralPath $srcDir -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($srcDir.Length).TrimStart('\', '/')
    if ($rel -ieq 'portable.txt' -or $rel -ieq 'Data' -or $rel -ilike 'Data\*' -or $rel -ieq 'update_delete.txt') { return }
    $dst = Join-Path $appDir $rel
    $parent = Split-Path -Parent $dst
    if ($parent -and -not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    for ($try = 0; $try -lt 10; $try++) {
        try {
            Copy-Item -LiteralPath $_.FullName -Destination $dst -Force -ErrorAction Stop
            break
        } catch {
            Start-Sleep -Milliseconds 200
        }
    }
}

# パッケージに削除一覧（update_delete.txt）があれば不要な旧ファイルを消す
$delList = Join-Path $srcDir 'update_delete.txt'
if (Test-Path -LiteralPath $delList) {
    $appFull = [System.IO.Path]::GetFullPath($appDir).TrimEnd('\') + '\'
    Get-Content -LiteralPath $delList -Encoding UTF8 | ForEach-Object {
        $rel = $_.Trim()
        if (-not $rel -or $rel.StartsWith('#')) { return }
        if ($rel -ieq 'portable.txt' -or $rel -ieq 'Data' -or $rel -ilike 'Data\*') { return }
        $target = [System.IO.Path]::GetFullPath((Join-Path $appDir $rel))
        if (-not $target.StartsWith($appFull, [System.StringComparison]::OrdinalIgnoreCase)) { return }
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

if (Test-Path -LiteralPath $exePath) {
    Start-Process -FilePath $exePath -WorkingDirectory $appDir
}
Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
""";
    }

    /// <summary>差し替えスクリプトを起動する（呼び出し側はこの直後にアプリを終了する）</summary>
    public static void LaunchApplyScript(string tempDir, string packageRoot, string? appDir = null, string? exePath = null)
    {
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
            throw new InvalidOperationException(Lang.T("exe の場所が分かりません", "Could not determine the exe path"));
        appDir ??= Path.GetDirectoryName(exePath)
            ?? throw new InvalidOperationException(Lang.T("アプリのフォルダが分かりません", "Could not determine the app directory"));

        string scriptPath = Path.Combine(tempDir, "apply.ps1");
        string script = BuildApplyScript(Environment.ProcessId, packageRoot, appDir, exePath, tempDir);
        // Windows PowerShell 5.1 で日本語パスが文字化けしないよう BOM 付き UTF-8 で書く
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }
}
