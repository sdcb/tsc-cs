using System.Security.Cryptography;
using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SourceMapDeclarationEmitTests
{
    private const string ClassStaticBlock25Source = """
        const a = 1;
        const b = 2;

        class C {
            static {
                const a = 11;

                a;
                b;
            }

            static {
                const a = 11;

                a;
                b;
            }
        }
        """ + "\n";

    private const string ExpectedClassStaticBlock25JavaScript = """
        "use strict";
        const a = 1;
        const b = 2;
        class C {
            static {
                const a = 11;
                a;
                b;
            }
            static {
                const a = 11;
                a;
                b;
            }
        }
        //# sourceMappingURL=classStaticBlock25.js.map
        """;

    private const string ExpectedClassStaticBlock25JavaScriptMap = """
        {"version":3,"file":"classStaticBlock25.js","sourceRoot":"","sources":["classStaticBlock25.ts"],"names":[],"mappings":";AAAA,MAAM,CAAC,GAAG,CAAC,CAAC;AACZ,MAAM,CAAC,GAAG,CAAC,CAAC;AAEZ,MAAM,CAAC;IACH;QACI,MAAM,CAAC,GAAG,EAAE,CAAC;QAEb,CAAC,CAAC;QACF,CAAC,CAAC;IACN,CAAC;IAED;QACI,MAAM,CAAC,GAAG,EAAE,CAAC;QAEb,CAAC,CAAC;QACF,CAAC,CAAC;IACN,CAAC;CACJ"}
        """;

    private const string ExpectedClassStaticBlock25Declaration = """
        declare const a = 1;
        declare const b = 2;
        declare class C {
        }
        //# sourceMappingURL=classStaticBlock25.d.ts.map
        """;

    private const string ExpectedClassStaticBlock25DeclarationMap = """
        {"version":3,"file":"classStaticBlock25.d.ts","sourceRoot":"","sources":["classStaticBlock25.ts"],"names":[],"mappings":"AAAA,QAAA,MAAM,CAAC,IAAI,CAAC;AACZ,QAAA,MAAM,CAAC,IAAI,CAAC;AAEZ,cAAM,CAAC;CAcN"}
        """;

    [Theory]
    [InlineData("esnext")]
    [InlineData("es2022")]
    public void ClassStaticBlockDeclarationsMatchPinnedOracleMapsAndUrls(string target)
    {
        using var project = TemporaryProject.Create(
            $$"""
            {
              "compilerOptions": {
                "declaration": true,
                "declarationMap": true,
                "noErrorTruncation": true,
                "skipDefaultLibCheck": true,
                "sourceMap": true,
                "target": "{{target}}"
              },
              "files": ["classStaticBlock25.ts"]
            }
            """,
            ("classStaticBlock25.ts", ClassStaticBlock25Source));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.Equal(ExpectedClassStaticBlock25JavaScript, ReadText(project, "classStaticBlock25.js"));
        Assert.Equal(ExpectedClassStaticBlock25JavaScriptMap, ReadText(project, "classStaticBlock25.js.map"));
        Assert.Equal(ExpectedClassStaticBlock25Declaration, ReadText(project, "classStaticBlock25.d.ts"));
        Assert.Equal(ExpectedClassStaticBlock25DeclarationMap, ReadText(project, "classStaticBlock25.d.ts.map"));
        Assert.NotEqual('\n', ReadText(project, "classStaticBlock25.js")[^1]);
        Assert.NotEqual('\n', ReadText(project, "classStaticBlock25.d.ts")[^1]);
        Assert.Equal(
            "791955D1D03D6E6869EA6BBC767A29D463AC0A73611CCDE70BD717F9B737791D",
            Sha256(project, "classStaticBlock25.js"));
        Assert.Equal(
            "2CAAE1BD6DFCD2F1F0279DF0C0237E54E08CC53A4B7876B7BC53CDA99FDAD5C0",
            Sha256(project, "classStaticBlock25.js.map"));
        Assert.Equal(
            "B3F64FA6D152074EA532575B386E34D660A9FC65BF78D57D3EB3C4E7A5024A2A",
            Sha256(project, "classStaticBlock25.d.ts"));
        Assert.Equal(
            "84E5D286F1C3A1C69C2A4409C9B174CF2A207951393BDA14E7F781208237BE8E",
            Sha256(project, "classStaticBlock25.d.ts.map"));
    }

    [Fact]
    public void InlineSourcesOnlyAddsSourcesContentToJavaScriptMap()
    {
        const string source = "export const a = 1;\nexport const b: string = 'x';\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "declaration": true,
                "declarationMap": true,
                "inlineSources": true,
                "module": "esnext",
                "outDir": "out",
                "rootDir": "src",
                "sourceMap": true,
                "target": "esnext"
              },
              "files": ["src/input.ts"]
            }
            """,
            ("src/input.ts", source));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        using var jsMap = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, "out", "input.js.map")));
        Assert.Equal(source, jsMap.RootElement.GetProperty("sourcesContent")[0].GetString());
        Assert.Equal("../src/input.ts", jsMap.RootElement.GetProperty("sources")[0].GetString());
        Assert.Equal("input.js", jsMap.RootElement.GetProperty("file").GetString());

        using var declarationMap = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, "out", "input.d.ts.map")));
        Assert.False(declarationMap.RootElement.TryGetProperty("sourcesContent", out _));
        Assert.Equal("../src/input.ts", declarationMap.RootElement.GetProperty("sources")[0].GetString());
        Assert.Equal("input.d.ts", declarationMap.RootElement.GetProperty("file").GetString());

        Assert.EndsWith("//# sourceMappingURL=input.js.map", ReadText(project, "out/input.js"));
        Assert.EndsWith("//# sourceMappingURL=input.d.ts.map", ReadText(project, "out/input.d.ts"));
        Assert.EndsWith("}", ReadText(project, "out/input.js.map"));
        Assert.EndsWith("}", ReadText(project, "out/input.d.ts.map"));
    }

    [Fact]
    public void EmitDeclarationOnlyWithDeclarationMapSkipsJavaScript()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "declaration": true,
                "declarationMap": true,
                "emitDeclarationOnly": true,
                "module": "esnext",
                "outDir": "out",
                "rootDir": "src",
                "sourceMap": true,
                "target": "esnext"
              },
              "files": ["src/input.ts"]
            }
            """,
            ("src/input.ts", "export const a = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        var emitted = result.EmittedFiles
            .Select(path => Path.GetRelativePath(project.Directory, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["out/input.d.ts", "out/input.d.ts.map"], emitted);
        Assert.False(File.Exists(Path.Combine(project.Directory, "out", "input.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "out", "input.js.map")));
    }

    [Fact]
    public void SourceMapBuilderCoalescesPendingMappingsLikeOracleGenerator()
    {
        var map = new SourceMapBuilder();
        var source = map.AddSource("a.ts");
        map.AddMapping(0, 0, source, 0, 0);
        map.AddMapping(0, 0, source, 0, 2);
        map.AddMapping(0, 5, source, 0, 6);
        map.AddMapping(0, 5, source, 0, 3);

        Assert.Equal("AAAE,KAAI,AAAH", map.EncodeMappings());
    }

    [Fact]
    public void SourceMapBuilderSerializesMappingsWithoutEscapingBase64Plus()
    {
        var map = new SourceMapBuilder();
        var source = map.AddSource("a.ts");
        map.AddMapping(0, 0, source, 0, 0);
        map.AddMapping(0, 31, source, 0, 0);

        Assert.Equal("AAAA,+BAAA", map.EncodeMappings());
        var json = map.ToJson("a.js");
        Assert.Contains("\"mappings\":\"AAAA,+BAAA\"", json);
        Assert.DoesNotContain("\\u002B", json);
    }

    private static string ReadText(TemporaryProject project, string relativePath) =>
        File.ReadAllText(Path.Combine(project.Directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string Sha256(TemporaryProject project, string relativePath) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(project.Directory, relativePath))));

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
