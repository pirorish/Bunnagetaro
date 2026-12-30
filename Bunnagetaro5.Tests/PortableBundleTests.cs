using System;
using System.IO;
using System.Linq;
using Bunnagetaro5.Pages;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// 持ち運び版にだけ llama.cpp を同梱する作り（J191）。
/// llama.cpp（Engine\llama）はふつうの publish にも入り、portable.txt だけが -p:Portable=true の時に入る（J198 で広げた）。
/// </summary>
public class PortableBundleTests
{
    private static string CsprojText() => File.ReadAllText(CsprojPath());

    private static string CsprojPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "Bunnagetaro5", "Bunnagetaro5.csproj");
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException("Bunnagetaro5.csproj");
    }

    [Fact]
    public void ふつうのビルドの出力にはEngineもportable_txtも無い()
    {
        Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Engine")));
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt")));
    }

    [Fact]
    public void csprojのllama_cppの落とし方と同梱は_Portableの時だけで_版とSHA256が固定()
    {
        string t = CsprojText();
        Assert.Contains("llama-b13026-bin-win-vulkan-x64.zip", t);
        Assert.Contains("71bd2f346378356ce0bc47fad524d366e6a1e24b6d1d3271f88e5a58ea4143b0", t);
        Assert.Contains("Timeout=\"900000\"", t);
        // llama.cpp を落とす・Engine\llama を出す対象は、ふつうの版にも入る（条件なし）。portable.txt だけ Portable=true の時
        foreach (string name in new[] { "FetchLlamaEngine", "AddEngineFiles" })
        {
            int i = t.IndexOf("<Target Name=\"" + name + "\"", StringComparison.Ordinal);
            Assert.True(i >= 0, name);
            int end = t.IndexOf('>', i);
            Assert.DoesNotContain("Portable", t.Substring(i, end - i));
        }
        int eng = t.IndexOf("<Target Name=\"AddEngineFiles\"", StringComparison.Ordinal);
        int add = t.IndexOf("<Target Name=\"AddPortableFiles\"", StringComparison.Ordinal);
        int addEnd = t.IndexOf('>', add);
        Assert.Contains("Condition=\"'$(Portable)' == 'true'\"", t.Substring(add, addEnd - add));
        Assert.True(t.IndexOf("RelativePath=\"Engine", StringComparison.Ordinal) is var e1 && e1 > eng && e1 < add);
        Assert.True(t.IndexOf("RelativePath=\"portable.txt\"", StringComparison.Ordinal) > add);
    }

    [Fact]
    public void J218_同梱するのはllama_serverとそのDLLだけ_ほかの道具のexeとimpl_dllは入れない()
    {
        string t = CsprojText();
        int eng = t.IndexOf("<Target Name=\"AddEngineFiles\"", StringComparison.Ordinal);
        int engEnd = t.IndexOf("</Target>", eng, StringComparison.Ordinal);
        string body = t.Substring(eng, engEnd - eng);
        Assert.Contains("Exclude=\"$(LlamaCacheDir)bin\\*.exe;$(LlamaCacheDir)bin\\*-impl.dll\"", body);
        Assert.Contains("$(LlamaCacheDir)bin\\llama-server.exe;$(LlamaCacheDir)bin\\llama-server-impl.dll", body);
        // 落としてある llama.cpp があれば、入れる物を実際に数えて確かめる（ビルドの時に落とすので、たいていある）
        string bin = Path.Combine(Path.GetDirectoryName(CsprojPath())!, "..", ".models", "llama-b13026-vulkan", "bin");
        if (!Directory.Exists(bin)) return;
        var kept = Directory.GetFiles(bin).Select(Path.GetFileName).Where(n =>
            n == "llama-server.exe" || n == "llama-server-impl.dll" ||
            !(n!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || n.EndsWith("-impl.dll", StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.Contains("llama-server.exe", kept);
        Assert.Contains("llama-server-impl.dll", kept);
        foreach (var need in new[] { "llama.dll", "llama-common.dll", "mtmd.dll", "ggml.dll", "ggml-base.dll", "ggml-vulkan.dll", "libomp.dll", "LICENSE-LLVM-OpenMP" })
            Assert.Contains(need, kept);
        Assert.DoesNotContain("llama-cli.exe", kept);
        Assert.DoesNotContain("llama-connect.exe", kept);
        Assert.DoesNotContain("llama-cli-impl.dll", kept);
    }

    [Fact]
    public void 同梱の文書にllama_cppのMITが載っている()
    {
        var text = AboutWindow.LoadThirdPartyNotices();
        Assert.Contains("llama.cpp", text);
        Assert.Contains("MIT License", text);
        Assert.Contains("71bd2f346378356ce0bc47fad524d366e6a1e24b6d1d3271f88e5a58ea4143b0", text);
    }
}
