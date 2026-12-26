using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ProjectLoaderConfigWaveTests
{
    [Fact]
    public void ExtendsInheritsOptionsAndResolvesRelativePathsPerLayer()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.base.json", """
                    {
                      "compilerOptions": {
                        "target": "es2020",
                        "strict": true,
                        "baseUrl": ".",
                        "paths": { "@lib/*": ["lib/*"] },
                        "rootDir": ".",
                        "outDir": "${configDir}/out"
                      }
                    }
                    """),
                ("app/tsconfig.json", """
                    {
                      "extends": "../tsconfig.base.json",
                      "compilerOptions": { "strict": false, "module": "esnext" }
                    }
                    """),
                ("lib/value.ts", "export const value = 1;\n"),
                ("app/src/index.ts", "import { value } from '@lib/value';\nvoid value;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "app"));

        Assert.Equal("es2020", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
        Assert.Equal(project.Directory, loaded.Options.BaseUrl);
        Assert.Equal(project.Directory, loaded.Options.PathsBasePath);
        Assert.Equal(project.Directory, loaded.Options.RootDir);
        Assert.Equal(Path.Combine(project.Directory, "app", "out"), loaded.Options.OutDir);
        Assert.Equal([Path.Combine(project.Directory, "app", "src", "index.ts")], loaded.SourceFiles);

        var containing = loaded.SourceFiles[0];
        var resolved = new ModuleResolver(loaded.Options).Resolve(containing, "@lib/value");
        Assert.NotNull(resolved);
        Assert.Equal(Path.Combine(project.Directory, "lib", "value.ts"), resolved.FilePath);
    }

    [Fact]
    public void ExtendsRebasesInheritedIncludePatternsAgainstTheOriginatingConfig()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.base.json", """
                    { "include": ["shared/**/*.ts"] }
                    """),
                ("app/tsconfig.json", """
                    { "extends": "../tsconfig.base.json" }
                    """),
                ("shared/a.ts", "export const a = 1;\n"),
                ("app/src/ignored.ts", "export const b = 2;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "app"));

        Assert.Equal([Path.Combine(project.Directory, "shared", "a.ts")], loaded.SourceFiles);
    }

    [Fact]
    public void IncludeDirectoryImplicitlyRecursesAndExcludeMatchesSubtrees()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.json", """
                    { "include": ["src"], "exclude": ["dist"] }
                    """),
                ("src/a.ts", "export const a = 1;\n"),
                ("src/deep/b.ts", "export const b = 2;\n"),
                ("src/dist/nested.ts", "export const nested = 3;\n"),
                ("src/node_modules/pkg/index.ts", "export const pkg = 4;\n"),
                ("src/.hidden/secret.ts", "export const secret = 5;\n"),
                ("dist/output.ts", "export const output = 6;\n"),
                ("other/outside.ts", "export const outside = 7;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal(
            [
                Path.Combine(project.Directory, "src", "a.ts"),
                Path.Combine(project.Directory, "src", "deep", "b.ts"),
                Path.Combine(project.Directory, "src", "dist", "nested.ts"),
            ],
            loaded.SourceFiles);
    }

    [Fact]
    public void ExplicitFilesUnionWithIncludeAndEmptyFilesYieldNoSources()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.json", """
                    { "files": ["one.ts"], "include": ["more"] }
                    """),
                ("one.ts", "export const one = 1;\n"),
                ("more/two.ts", "export const two = 2;\n"),
                ("empty.json", """{ "files": [] }"""),
                ("other.ts", "export const other = 3;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Equal(
            [
                Path.Combine(project.Directory, "more", "two.ts"),
                Path.Combine(project.Directory, "one.ts"),
            ],
            loaded.SourceFiles);

        var empty = ProjectLoader.Load(Path.Combine(project.Directory, "empty.json"));
        Assert.Empty(empty.SourceFiles);
    }

    [Fact]
    public void ExtendsArrayAppliesLaterConfigsAndOwnOptionsLast()
    {
        using var project = TemporaryProject.Create(
            [
                ("a.json", """{ "compilerOptions": { "target": "es2020", "strict": true } }"""),
                ("b.json", """{ "compilerOptions": { "target": "es2022", "strict": false } }"""),
                ("tsconfig.json", """{ "extends": ["./a.json", "./b.json"], "compilerOptions": { "module": "esnext" } }"""),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal("es2022", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
    }

    [Fact]
    public void CircularExtendsReportsConfigDiagnostics()
    {
        using var project = TemporaryProject.Create(
            [
                ("a.json", """{ "extends": "./b.json" }"""),
                ("b.json", """{ "extends": "./a.json" }"""),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "a.json"));

        Assert.Equal(
            [18000, 18003],
            loaded.ConfigDiagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            "Circularity detected while resolving configuration: {0}",
            loaded.ConfigDiagnostics[0].Message);
    }

    [Fact]
    public void ConfigDirTemplateWorksInFilesAndOutDirOutsideProjectIsExcluded()
    {
        using var project = TemporaryProject.Create(
            [
                ("base.json", """
                    { "include": ["shared"] }
                    """),
                ("packages/app/tsconfig.json", """
                    {
                      "extends": "../../base.json",
                      "compilerOptions": { "outDir": "../../shared/out" },
                      "files": ["${configDir}/extra.ts"]
                    }
                    """),
                ("shared/a.ts", "export const a = 1;\n"),
                ("shared/out/generated.ts", "export const generated = 2;\n"),
                ("packages/app/extra.ts", "export const extra = 3;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "packages", "app"));

        Assert.Equal(
            [
                Path.Combine(project.Directory, "packages", "app", "extra.ts"),
                Path.Combine(project.Directory, "shared", "a.ts"),
            ],
            loaded.SourceFiles);
    }

    [Fact]
    public void ExtendsResolvesPackageExportsFromNodeModules()
    {
        using var project = TemporaryProject.Create(
            [
                ("node_modules/@scope/tsconfig/package.json", """
                    { "name": "@scope/tsconfig", "exports": { ".": "./base.json" } }
                    """),
                ("node_modules/@scope/tsconfig/base.json", """
                    { "compilerOptions": { "target": "es2021", "strict": false } }
                    """),
                ("tsconfig.json", """
                    { "extends": "@scope/tsconfig", "compilerOptions": { "module": "esnext" } }
                    """),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal("es2021", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
    }

    [Fact]
    public void ExtendsResolvesPackageTsconfigFieldFromNodeModules()
    {
        using var project = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./base.json" }
                    """),
                ("node_modules/cfg/base.json", """
                    { "compilerOptions": { "strict": true, "target": "es2021" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value: number = 1;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.True(loaded.Options.EffectiveStrict);
        Assert.Equal("es2021", loaded.Options.Target);
    }

    [Fact]
    public void ExtendsPrefersPackageFieldAndExportsBeforeDefaultConfig()
    {
        using var fieldProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./field.json" }
                    """),
                ("node_modules/cfg/field.json", """
                    { "compilerOptions": { "strict": false, "target": "es2021" } }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "strict": true, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var fieldLoaded = ProjectLoader.Load(fieldProject.Directory);

        Assert.False(fieldLoaded.Options.EffectiveStrict);
        Assert.Equal("es2021", fieldLoaded.Options.Target);

        using var exportsProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "exports": "./export.json", "tsconfig": "./field.json" }
                    """),
                ("node_modules/cfg/export.json", """
                    { "compilerOptions": { "strict": false, "target": "esnext" } }
                    """),
                ("node_modules/cfg/field.json", """
                    { "compilerOptions": { "strict": true, "target": "es2021" } }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "strict": true, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var exportsLoaded = ProjectLoader.Load(exportsProject.Directory);

        Assert.False(exportsLoaded.Options.EffectiveStrict);
        Assert.Equal("esnext", exportsLoaded.Options.Target);
    }

    [Fact]
    public void ExtendsActivePackageExportsMismatchBlocksFieldAndDefaultFallbacks()
    {
        using var project = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "exports": { "./other": "./other.json" }, "tsconfig": "./field.json" }
                    """),
                ("node_modules/cfg/other.json", """
                    { "compilerOptions": { "strict": true, "target": "es2023" } }
                    """),
                ("node_modules/cfg/field.json", """
                    { "compilerOptions": { "strict": false, "target": "es2021" } }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "strict": false, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.NotEmpty(loaded.ConfigDiagnostics);
        Assert.NotEqual("es2021", loaded.Options.Target);
        Assert.NotEqual("es2022", loaded.Options.Target);
        Assert.NotEqual("es2023", loaded.Options.Target);
    }

    [Fact]
    public void ExtendsPackageTsconfigFieldFallsBackToDefaultAndRequiresLowercaseJson()
    {
        using var missingFieldProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./missing.json" }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "strict": true, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var missingFieldLoaded = ProjectLoader.Load(missingFieldProject.Directory);

        Assert.True(missingFieldLoaded.Options.EffectiveStrict);
        Assert.Equal("es2022", missingFieldLoaded.Options.Target);

        using var uppercaseFieldProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./BASE.JSON" }
                    """),
                ("node_modules/cfg/BASE.JSON", """
                    { "compilerOptions": { "strict": false, "target": "es2021" } }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "strict": true, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var uppercaseFieldLoaded = ProjectLoader.Load(uppercaseFieldProject.Directory);

        Assert.True(uppercaseFieldLoaded.Options.EffectiveStrict);
        Assert.Equal("es2022", uppercaseFieldLoaded.Options.Target);
    }

    [Fact]
    public void ExtendsPackageTsconfigResolvesExtensionlessAndDirectoryTargets()
    {
        using var extensionlessProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./field" }
                    """),
                ("node_modules/cfg/field.json", """
                    { "compilerOptions": { "strict": false, "target": "es2021" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("es2021", ProjectLoader.Load(extensionlessProject.Directory).Options.Target);

        using var directoryProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./config" }
                    """),
                ("node_modules/cfg/config/tsconfig.json", """
                    { "compilerOptions": { "strict": false, "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("es2022", ProjectLoader.Load(directoryProject.Directory).Options.Target);
    }

    [Fact]
    public void ExtendsPackageConfigIgnoresMainAndUsesSubpathPackageConfig()
    {
        using var mainOnlyProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "main": "./main.json" }
                    """),
                ("node_modules/cfg/main.json", """
                    { "compilerOptions": { "target": "es2021" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        var mainOnlyLoaded = ProjectLoader.Load(mainOnlyProject.Directory);
        Assert.NotEmpty(mainOnlyLoaded.ConfigDiagnostics);
        Assert.NotEqual("es2021", mainOnlyLoaded.Options.Target);

        using var subpathProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./root-field.json" }
                    """),
                ("node_modules/cfg/root-field.json", """
                    { "compilerOptions": { "target": "es2021" } }
                    """),
                ("node_modules/cfg/sub/package.json", """
                    { "name": "cfg-sub", "tsconfig": "./nested.json" }
                    """),
                ("node_modules/cfg/sub/nested.json", """
                    { "compilerOptions": { "strict": false, "target": "es2022" } }
                    """),
                ("node_modules/cfg/sub/tsconfig.json", """
                    { "compilerOptions": { "strict": false, "target": "es2023" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg/sub", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("es2022", ProjectLoader.Load(subpathProject.Directory).Options.Target);
    }

    [Fact]
    public void ExtendsPackageExportsSupportsConfigConditionsArraysAndSiblingPriority()
    {
        using var conditionsProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "exports": { "require": "./req.json", "types": "./types.json", "default": "./default.json" } }
                    """),
                ("node_modules/cfg/req.json", """
                    { "compilerOptions": { "target": "es2021" } }
                    """),
                ("node_modules/cfg/types.json", """
                    { "compilerOptions": { "target": "es2022" } }
                    """),
                ("node_modules/cfg/default.json", """
                    { "compilerOptions": { "target": "es2023" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("es2021", ProjectLoader.Load(conditionsProject.Directory).Options.Target);

        using var arrayProject = TemporaryProject.Create(
            [
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "exports": ["./missing.json", "./second.json"] }
                    """),
                ("node_modules/cfg/second.json", """
                    { "compilerOptions": { "target": "es2023" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("es2023", ProjectLoader.Load(arrayProject.Directory).Options.Target);

        using var siblingProject = TemporaryProject.Create(
            [
                ("node_modules/cfg.json", """
                    { "compilerOptions": { "target": "esnext" } }
                    """),
                ("node_modules/cfg/package.json", """
                    { "name": "cfg", "tsconfig": "./field.json" }
                    """),
                ("node_modules/cfg/field.json", """
                    { "compilerOptions": { "target": "es2021" } }
                    """),
                ("node_modules/cfg/tsconfig.json", """
                    { "compilerOptions": { "target": "es2022" } }
                    """),
                ("tsconfig.json", """
                    { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                    """),
                ("main.ts", "export const value = 1;\n"),
            ]);

        Assert.Equal("esnext", ProjectLoader.Load(siblingProject.Directory).Options.Target);
    }

    [Fact]
    public void GlobMatchingHonorsHiddenFilesRunesAndExcludeTraversal()
    {
        using var hidden = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*.ts"]}"""),
            (".hidden.ts", "const hidden = 1;\n"),
            ("visible.ts", "const visible = 1;\n"));
        Assert.Equal(
            [Path.Combine(hidden.Directory, "visible.ts")],
            ProjectLoader.Load(hidden.Directory).SourceFiles);

        using var hiddenOnly = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*.ts"]}"""),
            (".hidden.ts", "const hidden = 1;\n"));
        var hiddenOnlyProject = ProjectLoader.Load(hiddenOnly.Directory);
        Assert.Empty(hiddenOnlyProject.SourceFiles);
        Assert.Contains(hiddenOnlyProject.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18003);

        if (OperatingSystem.IsWindows())
        {
            using var caseInclude = TemporaryProject.Create(
                ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*.TS"]}"""),
                ("a.ts", "const a = 1;\n"));
            Assert.Equal(
                [Path.Combine(caseInclude.Directory, "a.ts")],
                ProjectLoader.Load(caseInclude.Directory).SourceFiles);

            using var caseDirectory = TemporaryProject.Create(
                ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["SRC/**/*.ts"]}"""),
                ("src/a.ts", "const a = 1;\n"));
            Assert.Equal(
                [Path.Combine(caseDirectory.Directory, "src", "a.ts")],
                ProjectLoader.Load(caseDirectory.Directory).SourceFiles);

            using var caseExclude = TemporaryProject.Create(
                ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*.ts"],"exclude":["A.TS"]}"""),
                ("a.ts", "const a = 1;\n"));
            var caseExcludeProject = ProjectLoader.Load(caseExclude.Directory);
            Assert.Empty(caseExcludeProject.SourceFiles);
            Assert.Contains(caseExcludeProject.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18003);
        }

        using var astral = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["?.ts"]}"""),
            ("😀.ts", "const emoji = 1;\n"));
        Assert.Equal(
            [Path.Combine(astral.Directory, "😀.ts")],
            ProjectLoader.Load(astral.Directory).SourceFiles);

        using var hiddenDirectory = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":[".cache/**/*.ts"],"exclude":["**/skip.ts"]}"""),
            (".cache/keep.ts", "const keep = 1;\n"),
            (".cache/skip.ts", "const skip = 1;\n"));
        Assert.Equal(
            [Path.Combine(hiddenDirectory.Directory, ".cache", "keep.ts")],
            ProjectLoader.Load(hiddenDirectory.Directory).SourceFiles);
    }

    [Fact]
    public void CommandLineOverridesAffectDiscoveryBeforeFileSelection()
    {
        using var output = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*.ts"]}"""),
            ("src/main.ts", "export const main = 1;\n"),
            ("dist/stale.ts", "export const stale = 1;\n"));
        var outputProject = ProjectLoader.Load(
            output.Directory,
            options => options.OutDir = Path.Combine(output.Directory, "dist"));
        Assert.Equal(
            [Path.Combine(output.Directory, "src", "main.ts")],
            outputProject.SourceFiles);

        using var mixed = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["**/*"]}"""),
            ("src/a.ts", "export const a = 1;\n"),
            ("src/b.js", "export const b = 2;\n"),
            ("data.json", "{\"value\":1}"));
        var mixedProject = ProjectLoader.Load(
            mixed.Directory,
            options =>
            {
                options.AllowJs = true;
                options.ResolveJsonModule = true;
            });
        Assert.Equal(
            [
                Path.Combine(mixed.Directory, "src", "a.ts"),
                Path.Combine(mixed.Directory, "src", "b.js"),
            ],
            mixedProject.SourceFiles);

        using var explicitJson = TemporaryProject.Create(
            ("tsconfig.json", """{"compilerOptions":{"noEmit":true},"include":["data/*.json"]}"""),
            ("data/value.json", "{\"value\":1}"));
        var jsonProject = ProjectLoader.Load(
            explicitJson.Directory,
            options => options.ResolveJsonModule = true);
        Assert.Equal(
            [Path.Combine(explicitJson.Directory, "data", "value.json")],
            jsonProject.SourceFiles);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.0")]
    public void ExtendsTreatsNumericZeroExportsAsActive(string number)
    {
        using var project = TemporaryProject.Create(
            ("node_modules/cfg/package.json", $$"""
                { "name": "cfg", "exports": {{number}}, "tsconfig": "./field.json" }
                """),
            ("node_modules/cfg/field.json", """
                { "compilerOptions": { "strict": false, "target": "es2021" } }
                """),
            ("node_modules/cfg/tsconfig.json", """
                { "compilerOptions": { "strict": true, "target": "es2022" } }
                """),
            ("tsconfig.json", """
                { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const value = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.NotEmpty(loaded.ConfigDiagnostics);
        Assert.NotEqual("es2021", loaded.Options.Target);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("\"\"")]
    public void ExtendsInactiveRootExportsSkipNestedPackageTsconfigField(string exportsLiteral)
    {
        using var project = TemporaryProject.Create(
            ("node_modules/cfg/package.json", $$"""
                { "name": "cfg", "exports": {{exportsLiteral}}, "tsconfig": "./root-field.json" }
                """),
            ("node_modules/cfg/root-field.json", """
                { "compilerOptions": { "strict": false, "target": "es2021" } }
                """),
            ("node_modules/cfg/sub/package.json", """
                { "name": "cfg-sub", "tsconfig": "./nested.json" }
                """),
            ("node_modules/cfg/sub/nested.json", """
                { "compilerOptions": { "strict": false } }
                """),
            ("node_modules/cfg/sub/tsconfig.json", """
                { "compilerOptions": { "strict": true, "target": "es2022" } }
                """),
            ("tsconfig.json", """
                { "extends": "cfg/sub", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const value = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.True(loaded.Options.EffectiveStrict);
        Assert.Equal("es2022", loaded.Options.Target);
    }

    [Fact]
    public void ExtendsActiveExportsMismatchContinuesSearchingAncestorNodeModules()
    {
        using var project = TemporaryProject.Create(
            ("node_modules/cfg/package.json", """
                { "name": "cfg", "exports": "./root.json" }
                """),
            ("node_modules/cfg/root.json", """
                { "compilerOptions": { "strict": false, "target": "es2021" } }
                """),
            ("app/node_modules/cfg/package.json", """
                { "name": "cfg", "exports": { "./other": "./other.json" } }
                """),
            ("app/node_modules/cfg/other.json", """
                { "compilerOptions": { "strict": true, "target": "es2022" } }
                """),
            ("app/tsconfig.json", """
                { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                """),
            ("app/main.ts", "export const value = 1;\n"));

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "app"));
        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("es2021", loaded.Options.Target);
    }

    [Fact]
    public void ExtendsTrailingSlashDoesNotMatchExactExportsSubpath()
    {
        using var project = TemporaryProject.Create(
            ("node_modules/cfg/package.json", """
                { "name": "cfg", "exports": { "./sub": "./sub.json" } }
                """),
            ("node_modules/cfg/sub.json", """
                { "compilerOptions": { "target": "es2021" } }
                """),
            ("tsconfig.json", """
                { "extends": "cfg/sub/", "compilerOptions": { "noEmit": true, "target": "esnext" }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const value = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.NotEmpty(loaded.ConfigDiagnostics);
        Assert.NotEqual("es2021", loaded.Options.Target);
    }

    [Fact]
    public void ExtendsMixedRootObjectPrefersDotExportKey()
    {
        using var project = TemporaryProject.Create(
            ("node_modules/cfg/package.json", """
                { "name": "cfg", "exports": { ".": "./dot.json", "default": "./default.json" } }
                """),
            ("node_modules/cfg/dot.json", """
                { "compilerOptions": { "strict": false, "target": "es2021" } }
                """),
            ("node_modules/cfg/default.json", """
                { "compilerOptions": { "strict": true, "target": "es2022" } }
                """),
            ("tsconfig.json", """
                { "extends": "cfg", "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const value = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("es2021", loaded.Options.Target);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("123")]
    public void ScalarPackageJsonRootIsIgnoredWithoutCrashing(string packageJson)
    {
        using var project = TemporaryProject.Create(
            ("package.json", packageJson),
            ("tsconfig.json", """
                { "compilerOptions": { "module": "nodenext", "moduleResolution": "nodenext", "noEmit": true, "skipLibCheck": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const x = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.False(result.HasErrors);
    }

    [Theory]
    [InlineData("watch", "true")]
    [InlineData("help", "true")]
    [InlineData("locale", "\"en\"")]
    [InlineData("runExternalCode", "true")]
    [InlineData("showConfig", "true")]
    [InlineData("listFilesOnly", "true")]
    [InlineData("ignoreConfig", "true")]
    public void CommandLineOnlyOptionsInTsconfigReportTs6266(string option, string value)
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", $$"""
                { "compilerOptions": { "{{option}}": {{value}}, "noEmit": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const x = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        var diagnostic = Assert.Single(loaded.ConfigDiagnostics, static diagnostic => diagnostic.Code == 6266);
        Assert.Equal($"Option '{option}' can only be specified on command line.", diagnostic.Message);
    }

    [Fact]
    public void DeepPackageJsonPreservesTypeModuleScope()
    {
        string nested = new string('[', 70) + "0" + new string(']', 70);
        using var project = TemporaryProject.Create(
            ("package.json", $$"""{ "deep": {{nested}}, "type": "module" }"""),
            ("tsconfig.json", """
                { "compilerOptions": { "module": "nodenext", "moduleResolution": "nodenext", "outDir": "out", "skipLibCheck": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const x = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.Equal("export const x = 1;\n", File.ReadAllText(Path.Combine(project.Directory, "out", "main.js")));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-project-loader", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
