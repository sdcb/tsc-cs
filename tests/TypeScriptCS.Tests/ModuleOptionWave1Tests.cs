using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ModuleOptionWave1Tests
{
    [Fact]
    public void ProjectLoaderKeepsOmittedAndExplicitOptionsDistinguishable()
    {
        using var omittedProject = TemporaryProject.Create(
            """{"compilerOptions":{},"files":["index.ts"]}""",
            ("index.ts", "export const x = 1;\n"));

        var omitted = ProjectLoader.Load(omittedProject.Directory).Options;

        Assert.False(omitted.HasExplicitTarget);
        Assert.False(omitted.HasExplicitModule);
        Assert.False(omitted.HasExplicitModuleResolution);
        Assert.Equal("es2025", omitted.Target);
        Assert.Equal("es2022", omitted.Module);
        Assert.Equal("bundler", omitted.ModuleResolution);
        Assert.Null(omitted.Strict);
        Assert.Null(omitted.StrictNullChecks);
        Assert.True(omitted.EffectiveStrict);
        Assert.True(omitted.EffectiveStrictNullChecks);
        Assert.Null(omitted.ExactOptionalPropertyTypes);
        Assert.False(omitted.EffectiveExactOptionalPropertyTypes);
        Assert.Null(omitted.NoUncheckedSideEffectImports);
        Assert.True(omitted.EffectiveNoUncheckedSideEffectImports);
        Assert.False(omitted.EffectiveIsolatedModules);
        Assert.False(omitted.EffectiveVerbatimModuleSyntax);
        Assert.True(omitted.EffectiveAllowSyntheticDefaultImports);
        Assert.True(omitted.EffectiveEsModuleInterop);
        Assert.Null(omitted.UseDefineForClassFields);
        Assert.True(omitted.EffectiveUseDefineForClassFields);
        Assert.Null(omitted.SourceRoot);
        Assert.Null(omitted.MapRoot);

        using var explicitProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2017",
                "module": "node16",
                "strict": false,
                "strictNullChecks": true,
                "exactOptionalPropertyTypes": true,
                "noUncheckedSideEffectImports": false,
                "isolatedModules": true,
                "verbatimModuleSyntax": true,
                "allowSyntheticDefaultImports": true,
                "esModuleInterop": true,
                "useDefineForClassFields": false,
                "experimentalDecorators": true,
                "emitDecoratorMetadata": true,
                "resolveJsonModule": true,
                "sourceMap": true,
                "sourceRoot": "src/root",
                "mapRoot": "/maps"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "export const x = 1;\n"));

        var project = ProjectLoader.Load(explicitProject.Directory);
        var options = project.Options;

        Assert.True(options.HasExplicitTarget);
        Assert.True(options.HasExplicitModule);
        Assert.False(options.HasExplicitModuleResolution);
        Assert.Equal("node16", options.ModuleResolution);
        Assert.False(options.Strict);
        Assert.True(options.StrictNullChecks);
        Assert.False(options.EffectiveStrict);
        Assert.True(options.EffectiveStrictNullChecks);
        Assert.True(options.EffectiveExactOptionalPropertyTypes);
        Assert.False(options.EffectiveNoUncheckedSideEffectImports);
        Assert.True(options.EffectiveIsolatedModules);
        Assert.True(options.EffectiveVerbatimModuleSyntax);
        Assert.False(options.UseDefineForClassFields);
        Assert.False(options.EffectiveUseDefineForClassFields);
        Assert.True(options.EffectiveExperimentalDecorators);
        Assert.True(options.EffectiveEmitDecoratorMetadata);
        Assert.True(options.EffectiveResolveJsonModule);
        Assert.Equal("src/root", options.SourceRoot);
        Assert.Equal("/maps", options.MapRoot);
        Assert.Empty(Compiler.CompileProject(project, emit: false).ProjectDiagnostics);
    }

    [Fact]
    public void OmittedModuleFollowsTargetAndEmitsEsm()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es6",
                "isolatedModules": true,
                "sourceMap": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "export var x = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.False(loaded.Options.HasExplicitModule);
        Assert.Equal("es2015", loaded.Options.Module);
        Assert.False(loaded.Options.EffectiveUseDefineForClassFields);

        var result = Compiler.CompileProject(loaded);

        Assert.False(result.HasErrors);
        var javascript = File.ReadAllText(Path.Combine(project.Directory, "index.js"));
        Assert.DoesNotContain("\"use strict\"", javascript);
        Assert.Contains("export var x = 1;", javascript);
        Assert.EndsWith("//# sourceMappingURL=index.js.map", javascript);
        Assert.True(File.Exists(Path.Combine(project.Directory, "index.js.map")));
    }

    [Fact]
    public void StrictAndStrictNullChecksUsePinnedPrecedence()
    {
        Assert.False(ProjectLoader.Load(TemporaryProject.Create(
            """{"compilerOptions":{"strict":false}}""").Directory).Options.EffectiveStrictNullChecks);
        Assert.True(ProjectLoader.Load(TemporaryProject.Create(
            """{"compilerOptions":{"strict":false,"strictNullChecks":true}}""").Directory).Options.EffectiveStrictNullChecks);
        Assert.False(ProjectLoader.Load(TemporaryProject.Create(
            """{"compilerOptions":{"strict":true,"strictNullChecks":false}}""").Directory).Options.EffectiveStrictNullChecks);

        const string source = "let value: string | null = null; value.length;\n";
        using var strictDefault = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""",
            ("index.ts", source));
        using var strictOff = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"skipLibCheck":true,"strict":false},"files":["index.ts"]}""",
            ("index.ts", source));
        using var nullChecksOn = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"skipLibCheck":true,"strict":false,"strictNullChecks":true},"files":["index.ts"]}""",
            ("index.ts", source));

        Assert.Contains(Compiler.CompileProject(ProjectLoader.Load(strictDefault.Directory), emit: false).Diagnostics,
            diagnostic => diagnostic.Code is 18047 or 18048);
        Assert.DoesNotContain(Compiler.CompileProject(ProjectLoader.Load(strictOff.Directory), emit: false).Diagnostics,
            diagnostic => diagnostic.Code is 18047 or 18048);
        Assert.Contains(Compiler.CompileProject(ProjectLoader.Load(nullChecksOn.Directory), emit: false).Diagnostics,
            diagnostic => diagnostic.Code is 18047 or 18048);
    }

    [Fact]
    public void CompilerOptionValidationMatchesPinnedDiagnostics()
    {
        var exactOptional = CompileSingle(
            """{"compilerOptions":{"strict":false,"exactOptionalPropertyTypes":true,"noEmit":true},"files":["index.ts"]}""");
        var diagnostic = Assert.Single(exactOptional.Diagnostics);
        Assert.Equal(5052, diagnostic.Code);
        Assert.Equal("Option 'exactOptionalPropertyTypes' cannot be specified without specifying option 'strictNullChecks'.", diagnostic.Message);
        Assert.EndsWith("tsconfig.json", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);

        var removedInterop = CompileSingle(
            """{"compilerOptions":{"esModuleInterop":false,"allowSyntheticDefaultImports":false,"noEmit":true},"files":["index.ts"]}""");
        Assert.Equal([5108, 5108], removedInterop.Diagnostics.Select(static item => item.Code).ToArray());
        Assert.Contains(removedInterop.Diagnostics, item => item.Message.Contains("esModuleInterop=false", StringComparison.Ordinal));
        Assert.Contains(removedInterop.Diagnostics, item => item.Message.Contains("allowSyntheticDefaultImports=false", StringComparison.Ordinal));

        var metadata = CompileSingle(
            """{"compilerOptions":{"emitDecoratorMetadata":true,"noEmit":true},"files":["index.ts"]}""");
        Assert.Equal(5052, Assert.Single(metadata.Diagnostics).Code);

        var sourceRoot = CompileSingle(
            """{"compilerOptions":{"sourceRoot":"/src","noEmit":true},"files":["index.ts"]}""");
        Assert.Equal(5051, Assert.Single(sourceRoot.Diagnostics).Code);
        Assert.Contains("'sourceRoot", sourceRoot.Diagnostics.First().Message, StringComparison.Ordinal);

        var mapRoot = CompileSingle(
            """{"compilerOptions":{"mapRoot":"/maps","noEmit":true},"files":["index.ts"]}""");
        Assert.Equal(5069, Assert.Single(mapRoot.Diagnostics).Code);

        var declarationMap = CompileSingle(
            """{"compilerOptions":{"declarationMap":true,"noEmit":true},"files":["index.ts"]}""");
        Assert.Equal(5069, Assert.Single(declarationMap.Diagnostics).Code);

        var isolation = CompileSingle(
            """{"compilerOptions":{"isolatedModules":true,"preserveConstEnums":false,"noEmit":true},"files":["index.ts"]}""");
        Assert.Equal(5091, Assert.Single(isolation.Diagnostics).Code);
    }

    [Fact]
    public void ForwardsClassFieldDecoratorMetadataAndSourceMapRootsToEmit()
    {
        const string source =
            "function dec(value: any, key?: any): any { return value; }\n" +
            "@dec\n" +
            "export class Service {\n" +
            "  @dec value: number = 1;\n" +
            "}\n";

        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2017",
                "module": "esnext",
                "rootDir": "src",
                "outDir": "out",
                "skipLibCheck": true,
                "useDefineForClassFields": true,
                "experimentalDecorators": true,
                "emitDecoratorMetadata": true,
                "sourceMap": true,
                "declaration": true,
                "declarationMap": true,
                "sourceRoot": "src/root",
                "mapRoot": "/maps"
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", source));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, Format(result));
        var javascript = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.Contains("Object.defineProperty(this, \"value\"", javascript);
        Assert.Contains("__decorate(", javascript);
        Assert.Contains("__metadata(\"design:type\"", javascript);
        Assert.EndsWith("//# sourceMappingURL=/maps/index.js.map", javascript);

        using var sourceMap = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, "out", "index.js.map")));
        Assert.Equal("src/root/", sourceMap.RootElement.GetProperty("sourceRoot").GetString());
        Assert.EndsWith(
            "//# sourceMappingURL=/maps/index.d.ts.map",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
        using var declarationMap = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, "out", "index.d.ts.map")));
        Assert.Equal("src/root/", declarationMap.RootElement.GetProperty("sourceRoot").GetString());

        using var assignProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2017",
                "module": "esnext",
                "rootDir": "src",
                "outDir": "out",
                "skipLibCheck": true,
                "useDefineForClassFields": false
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", "export class Plain { value: number = 1; }\n"));

        var assignResult = Compiler.CompileProject(ProjectLoader.Load(assignProject.Directory));
        Assert.False(assignResult.HasErrors, Format(assignResult));
        var assignJavaScript = File.ReadAllText(Path.Combine(assignProject.Directory, "out", "index.js"));
        Assert.Contains("this.value = 1;", assignJavaScript);
        Assert.DoesNotContain("Object.defineProperty(this, \"value\"", assignJavaScript);
    }

    [Fact]
    public void EmitsMtsAndCtsWithNodeModuleFormats()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "outDir": "out",
                "declaration": true,
                "skipLibCheck": true
              },
              "files": ["index.mts", "index.cts"]
            }
            """,
            ("index.mts", "export const esm = 1;\n"),
            ("index.cts", "export const cjs = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, Format(result));
        Assert.Contains(Path.Combine(project.Directory, "out", "index.mjs"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "index.cjs"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "index.d.mts"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "index.d.cts"), result.EmittedFiles);
        Assert.Contains("export const esm = 1;", File.ReadAllText(Path.Combine(project.Directory, "out", "index.mjs")));
        var commonJs = File.ReadAllText(Path.Combine(project.Directory, "out", "index.cjs"));
        Assert.Contains("Object.defineProperty(exports, \"__esModule\"", commonJs);
        Assert.Contains("exports.cjs = 2;", commonJs);
    }

    [Fact]
    public void EmitsMjsAlongsideTsWithoutOutputCollision()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "allowJs": true,
                "skipLibCheck": true
              },
              "files": ["a.ts", "a.mjs"]
            }
            """,
            ("a.ts", "export const fromTs = 1;\n"),
            ("a.mjs", "export const fromMjs = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, Format(result));
        Assert.Contains(Path.Combine(project.Directory, "out", "a.js"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "a.mjs"), result.EmittedFiles);
    }

    [Fact]
    public void PreservesMjsAndCjsOutputAndDeclarationExtensions()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "nodenext",
                "outDir": "out",
                "allowJs": true,
                "declaration": true,
                "skipLibCheck": true
              },
              "files": ["a.mjs", "b.cjs"]
            }
            """,
            ("a.mjs", "export const esm = 1;\n"),
            ("b.cjs", "export const cjs = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, Format(result));
        Assert.Contains(Path.Combine(project.Directory, "out", "a.mjs"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "a.d.mts"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "b.cjs"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "b.d.cts"), result.EmittedFiles);
    }

    [Fact]
    public void ResolvesConditionalExportsPatternsAndBlocksUnexportedSubpaths()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.mts", "index.cts"]
            }
            """,
            ("package.json",
                """
                {
                  "name": "package",
                  "type": "module",
                  "exports": {
                    "./import": {
                      "import": "./esm.mjs",
                      "require": "./cjs.cjs"
                    },
                    "./esm-only": "./esm.mjs",
                    "./patterns/*": "./src/*.js",
                    ".": {
                      "types": "./root.d.ts",
                      "default": "./esm.mjs"
                    }
                  }
                }
                """),
            ("esm.mts", "export const esm: number = 1;\n"),
            ("cjs.cts", "export const cjs: number = 2;\n"),
            ("root.d.ts", "export declare const root: string;\n"),
            ("src/feature.ts", "export const feature: number = 3;\n"),
            ("hidden.ts", "export const hidden: number = 4;\n"),
            ("index.mts",
                "import { esm } from \"package/import\";\n" +
                "import { esm as fromEsm } from \"package/esm-only\";\n" +
                "import { feature } from \"package/patterns/feature\";\n" +
                "import { root } from \"package\";\n" +
                "const total: number = esm + fromEsm + feature;\n" +
                "const text: string = root;\n"),
            ("index.cts",
                "import { cjs } from \"package/import\";\n" +
                "const value: number = cjs;\n" +
                "import { missing } from \"package/hidden\";\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2307, diagnostic.Code);
        Assert.Contains("'package/hidden'", diagnostic.Message);
        Assert.EndsWith("index.cts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("node16", true)]
    [InlineData("node18", true)]
    [InlineData("node20", false)]
    [InlineData("nodenext", false)]
    public void ReportsTs1479ForCommonJsImportingEsmUnderNode16AndNode18(string moduleKind, bool expectError)
    {
        using var project = TemporaryProject.Create(
            $$"""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "{{moduleKind}}",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.cts"]
            }
            """,
            ("esm.mts", "export const x: number = 1;\n"),
            ("main.cts", "import { x } from \"./esm.mjs\";\nexport const y: number = x;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        if (expectError)
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(1479, diagnostic.Code);
            Assert.Contains("Consider writing a dynamic 'import(\"./esm.mjs\")' call instead.", diagnostic.Message);
        }
        else
        {
            Assert.Empty(result.Diagnostics);
        }
    }

    [Fact]
    public void SideEffectImportDiagnosticsFollowNoUncheckedSideEffectImports()
    {
        const string source = "import \"./missing\";\nimport \"missing-package\";\n";
        using var omitted = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""",
            ("index.ts", source));
        using var disabled = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2022","module":"esnext","noUncheckedSideEffectImports":false,"noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""",
            ("index.ts", source));

        var omittedResult = Compiler.CompileProject(ProjectLoader.Load(omitted.Directory), emit: false);
        Assert.Equal([2882, 2882], omittedResult.Diagnostics.Select(static item => item.Code).ToArray());
        Assert.Contains(omittedResult.Diagnostics, item => item.Message.Contains("'./missing'", StringComparison.Ordinal));
        Assert.Contains(omittedResult.Diagnostics, item => item.Message.Contains("'missing-package'", StringComparison.Ordinal));

        var disabledResult = Compiler.CompileProject(ProjectLoader.Load(disabled.Directory), emit: false);
        Assert.Empty(disabledResult.Diagnostics);
    }

    [Fact]
    public void ImportAttributesRequireSupportedModuleKinds()
    {
        const string source =
            "import pkg from \"./package.json\" with { type: \"json\" };\n" +
            "export const name: string = pkg.name;\n";
        using var node16 = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2022","module":"node16","resolveJsonModule":true,"noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""",
            ("package.json", "{\"name\":\"pkg\",\"version\":\"1.0.0\"}"),
            ("index.ts", source));
        using var node18 = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2022","module":"node18","resolveJsonModule":true,"noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""",
            ("package.json", "{\"name\":\"pkg\",\"version\":\"1.0.0\"}"),
            ("index.ts", source));

        var node16Result = Compiler.CompileProject(ProjectLoader.Load(node16.Directory), emit: false);
        var attributeDiagnostic = Assert.Single(node16Result.Diagnostics);
        Assert.Equal(2823, attributeDiagnostic.Code);

        var node18Result = Compiler.CompileProject(ProjectLoader.Load(node18.Directory), emit: false);
        Assert.Empty(node18Result.Diagnostics);
    }

    [Fact]
    public void NodeEsmDefaultImportOfCommonJsUsesModuleNamespaceWrapper()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["b.mts"]
            }
            """,
            ("mod.cts", "declare function fun(): void;\nexport default fun;\n"),
            ("b.mts",
                "import a from \"./mod.cjs\";\n" +
                "import { default as b } from \"./mod.cjs\";\n" +
                "import c, { default as d } from \"./mod.cjs\";\n" +
                "import * as self from \"./b.mjs\";\n" +
                "export { default } from \"./mod.cjs\";\n" +
                "export { default as def } from \"./mod.cjs\";\n" +
                "a === b;\n" +
                "b === c;\n" +
                "c === d;\n" +
                "d === self.default;\n" +
                "self.default === self.def;\n" +
                "a();\n" +
                "b();\n" +
                "c();\n" +
                "d();\n" +
                "self.default();\n" +
                "self.def();\n" +
                "a.default();\n" +
                "b.default();\n" +
                "c.default();\n" +
                "d.default();\n" +
                "self.default.default();\n" +
                "self.def.default();\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Equal(6, result.Diagnostics.Count());
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(2349, diagnostic.Code));
        Assert.All(result.Diagnostics, diagnostic =>
            Assert.Contains("has no call signatures.", diagnostic.Message));
        Assert.All(result.Diagnostics, diagnostic =>
            Assert.Contains("typeof import(", diagnostic.Message));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Message.Contains("a.default", StringComparison.Ordinal));
    }

    [Fact]
    public void IsolatedModulesAndVerbatimModuleSyntaxDiagnosticsMatchPinnedRules()
    {
        const string typesSource = "export interface PureType { value: number; }\n";
        const string consumerSource = "import { PureType } from \"./types\";\nexport const item: PureType = { value: 1 };\n";

        using var verbatimProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "isolatedModules": true,
                "verbatimModuleSyntax": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("types.ts", typesSource),
            ("main.ts", consumerSource));

        var verbatimResult = Compiler.CompileProject(ProjectLoader.Load(verbatimProject.Directory), emit: false);
        Assert.Contains(verbatimResult.Diagnostics, diagnostic => diagnostic.Code == 1295);
        Assert.Contains(verbatimResult.Diagnostics, diagnostic => diagnostic.Code == 1484 &&
            diagnostic.Message.Contains("'PureType' is a type", StringComparison.Ordinal));

        using var isolatedOnlyProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "isolatedModules": true,
                "verbatimModuleSyntax": false,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("types.ts", typesSource),
            ("main.ts", consumerSource));

        var isolatedOnlyResult = Compiler.CompileProject(ProjectLoader.Load(isolatedOnlyProject.Directory), emit: false);
        Assert.DoesNotContain(isolatedOnlyResult.Diagnostics,
            diagnostic => diagnostic.Code is 1295 or 1484 or 1485);

        using var typeOnlyProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "isolatedModules": true,
                "verbatimModuleSyntax": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("types.ts", typesSource),
            ("main.ts", "import type { PureType } from \"./types\";\nexport const item: PureType = { value: 1 };\n"));

        var typeOnlyResult = Compiler.CompileProject(ProjectLoader.Load(typeOnlyProject.Directory), emit: false);
        var typeOnlyVerbatimDiagnostic = Assert.Single(typeOnlyResult.Diagnostics);
        Assert.Equal(1287, typeOnlyVerbatimDiagnostic.Code);
    }

    [Fact]
    public void ResolvesPackageImportsSelfNamesPatternsJsonAndTypesFallback()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "resolveJsonModule": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("package.json",
                """
                {
                  "name": "app",
                  "imports": {
                    "#internal/*": {
                      "types": "./src/internal/*.ts",
                      "default": "./dist/*.js"
                    }
                  },
                  "exports": {
                    "./feature": "./src/feature.ts"
                  }
                }
                """),
            ("src/feature.ts", "export const feature: number = 1;\n"),
            ("src/internal/value.ts", "export const value: number = 2;\n"),
            ("src/data.json", "{\"label\":\"hello\",\"count\":3}"),
            ("node_modules/types-only/package.json", "{\"name\":\"types-only\",\"types\":\"index.d.ts\"}"),
            ("node_modules/types-only/index.d.ts", "export declare const typed: number;\n"),
            ("node_modules/patterned/package.json",
                "{\"name\":\"patterned\",\"exports\":{\"./*\":\"./lib/*.js\"}}"),
            ("node_modules/patterned/lib/item.ts", "export const item: number = 4;\n"),
            ("src/index.ts",
                "import { value } from \"#internal/value\";\n" +
                "import { feature } from \"app/feature\";\n" +
                "import data from \"./data.json\";\n" +
                "import { typed } from \"types-only\";\n" +
                "import { item } from \"patterned/item\";\n" +
                "export const total: number = value + feature + typed + item;\n" +
                "export const label: string = data.label;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors, Format(result));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void VerbatimModuleSyntaxTreatsTypeOnlyNamespaceAsType()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "isolatedModules": true,
                "verbatimModuleSyntax": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("types.ts", "export namespace Event { export type T = any; }\n"),
            ("main.ts", "import { Event } from \"./types\";\nexport type Value = Event.T;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == 1295);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == 1484 &&
            diagnostic.Message.Contains("'Event' is a type", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == 2866);
    }

    [Fact]
    public void PackageJsonImportsSupportConditionalExternalTargetsAndCustomConditions()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "customConditions": ["development"],
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.mts", "main.cts"]
            }
            """,
            ("package.json",
                """
                {
                  "name": "app",
                  "imports": {
                    "#dep": {
                      "development": "./dev.cts",
                      "import": "./esm.mts",
                      "require": "./cjs.cts",
                      "default": "./fallback.ts"
                    }
                  }
                }
                """),
            ("dev.cts", "export const dep: number = 1;\n"),
            ("esm.mts", "export const dep: number = 2;\n"),
            ("cjs.cts", "export const dep: number = 3;\n"),
            ("fallback.ts", "export const dep: number = 4;\n"),
            ("main.mts", "import { dep } from \"#dep\";\nexport const value: number = dep;\n"),
            ("main.cts", "import { dep } from \"#dep\";\nexport const value: number = dep;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors, Format(result));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ProjectLoaderDiscoversMtsAndCtsImplementationFiles()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true}}""",
            ("src/a.mts", "export const a = 1;\n"),
            ("src/b.cts", "export const b = 2;\n"),
            ("src/a.d.mts", "export interface A {}\n"),
            ("src/b.d.cts", "export interface B {}\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal(
            ["src/a.mts", "src/b.cts", "src/b.d.cts"],
            loaded.SourceFiles.Select(path => Path.GetRelativePath(project.Directory, path).Replace('\\', '/')).ToArray());
    }

    [Fact]
    public void Node16EsmRelativeExtensionDiagnosticsMatchPinnedRules()
    {
        using var suggestionProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["a.ts", "b.ts"]
            }
            """,
            ("package.json", "{\"type\":\"module\"}"),
            ("a.ts", "export const x: number = 1;\n"),
            ("b.ts", "import { x } from \"./a\";\nexport const y: number = x;\n"));

        var suggestionResult = Compiler.CompileProject(ProjectLoader.Load(suggestionProject.Directory), emit: false);
        var suggestion = Assert.Single(suggestionResult.Diagnostics);
        Assert.Equal(2835, suggestion.Code);
        Assert.Contains("Did you mean './a.js'?", suggestion.Message);
        Assert.EndsWith("b.ts", suggestion.FilePath, StringComparison.OrdinalIgnoreCase);

        using var noSuggestionProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["b.ts"]
            }
            """,
            ("package.json", "{\"type\":\"module\"}"),
            ("b.ts", "import { x } from \"./missing\";\nexport const y: number = x;\n"));

        var noSuggestionResult = Compiler.CompileProject(ProjectLoader.Load(noSuggestionProject.Directory), emit: false);
        var noSuggestion = Assert.Single(noSuggestionResult.Diagnostics);
        Assert.Equal(2834, noSuggestion.Code);
        Assert.Contains("Consider adding an extension", noSuggestion.Message);
    }

    [Fact]
    public void JsonImportWithoutResolveJsonModuleReportsTs2732()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("package.json", "{\"name\":\"pkg\"}"),
            ("data.json", "{\"label\":\"hello\"}"),
            ("index.ts", "import data from \"./data.json\";\nexport const label: string = data.label;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2732, diagnostic.Code);
        Assert.Contains("resolveJsonModule", diagnostic.Message);
    }

    [Fact]
    public void ReactNamespaceAndJsxOptionDefaultsFlowThroughCompilation()
    {
        using var omitted = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true}}""",
            ("index.tsx", "export const el = <div />;\n"));
        var omittedOptions = ProjectLoader.Load(omitted.Directory).Options;
        Assert.Equal("React", omittedOptions.ReactNamespace);
        Assert.Equal(string.Empty, omittedOptions.JsxFactory);
        Assert.Equal(string.Empty, omittedOptions.JsxFragmentFactory);
        Assert.Equal(string.Empty, omittedOptions.JsxImportSource);

        using var configured = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "jsx": "react",
                "reactNamespace": "Preact",
                "outDir": "out",
                "skipLibCheck": true
              },
              "files": ["index.tsx"]
            }
            """,
            ("index.tsx",
                "declare global { namespace JSX { interface IntrinsicElements { [name: string]: any; } } }\n" +
                "declare const Preact: any;\n" +
                "export const el = <div />;\n"));

        var configuredOptions = ProjectLoader.Load(configured.Directory).Options;
        Assert.Equal("Preact", configuredOptions.ReactNamespace);

        var result = Compiler.CompileProject(ProjectLoader.Load(configured.Directory));
        Assert.False(result.HasErrors, Format(result));
        Assert.Contains(
            "Preact.createElement(\"div\", null)",
            File.ReadAllText(Path.Combine(configured.Directory, "out", "index.js")));

        using var emptyNamespace = TemporaryProject.Create(
            """{"compilerOptions":{"reactNamespace":""},"files":["index.ts"]}""",
            ("index.ts", "export const x = 1;\n"));
        Assert.Equal(string.Empty, ProjectLoader.Load(emptyNamespace.Directory).Options.ReactNamespace);
    }

    [Fact]
    public void AmbientModulesWithDefaultAndExportEqualsResolveImports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "commonjs",
                "esModuleInterop": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts", "external.d.ts"]
            }
            """,
            ("main.ts", "import a from \"a\";\na();\n"),
            ("external.d.ts",
                """
                declare module "b" {
                    export function a(): void;
                    export namespace a {
                        var _a: typeof a;
                        export { _a as default };
                    }
                    export default a;
                }
                declare module "a" {
                    import { a } from "b";
                    export = a;
                }
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors, Format(result));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ExportEqualsNamespaceMembersAndImportedNamespaceTypesResolve()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["foo_0.ts", "foo_1.ts", "types.ts", "main.ts"]
            }
            """,
            ("foo_0.ts",
                "namespace Foo {\n" +
                "    export function a() { return 5; }\n" +
                "    export var b = true;\n" +
                "}\n" +
                "namespace Foo {\n" +
                "    export function c(a: number) { return a; }\n" +
                "    export namespace Test { export var answer = 42; }\n" +
                "}\n" +
                "export = Foo;\n"),
            ("foo_1.ts",
                "import foo = require(\"./foo_0\");\n" +
                "var a: number = foo.a();\n" +
                "if (!!foo.b) { foo.Test.answer = foo.c(42); }\n"),
            ("types.ts", "export namespace Event { export type T = number; }\n"),
            ("main.ts", "import { Event } from \"./types\";\nexport const value: Event.T = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors, Format(result));
        Assert.Empty(result.Diagnostics);
    }

    private static CompilationResult CompileSingle(string config)
    {
        using var project = TemporaryProject.Create(config, ("index.ts", "export const value: number = 1;\n"));
        return Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
    }

    private static string Format(CompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(diagnostic => $"TS{diagnostic.Code}: {diagnostic.Message} ({diagnostic.FilePath}:{diagnostic.Span.Start})"));

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-module-option-tests", Guid.NewGuid().ToString("N"));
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
