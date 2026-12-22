using System.Security.Cryptography;
using TypeScriptCS.Bundled;

namespace TypeScriptCS.Tests;

public sealed class BundledLibsTests
{
    [Fact]
    public void EmbedsTheCompletePinnedLibrarySet()
    {
        Assert.Equal(108, BundledLibs.Count);
        Assert.Contains("lib.es5.d.ts", BundledLibs.Names);
        Assert.Contains("lib.dom.d.ts", BundledLibs.Names);
        Assert.Equal(
            "6388847232654D7FCBED7FE89EA511A65AD1F5104B41E905C43F90910E1408B6",
            Convert.ToHexString(SHA256.HashData(BundledLibs.GetBytes("lib.es5"))));
        Assert.Equal(
            "D6B1EBA8496BDD0EED6FC8A685768FE01B2DA4A0388B5FE7DF558290BFFCF32F",
            Convert.ToHexString(SHA256.HashData(BundledLibs.GetBytes("lib.dom.d.ts"))));
    }

    [Fact]
    public void OpensBundledFilesAsUtf8SourceText()
    {
        var source = BundledLibs.GetSourceText("lib.d.ts");

        Assert.Equal("<bundled>/lib.d.ts", source.FilePath);
        Assert.Contains("reference lib=", source.ToString(new TypeScriptCS.Text.TextSpan(0, source.Length)));
    }
}
