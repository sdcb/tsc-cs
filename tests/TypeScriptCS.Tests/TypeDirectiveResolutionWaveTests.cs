using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeDirectiveResolutionWaveTests
{
    private const string GlobalValueDeclaration = """
        declare global {
            var selectedValue: number;
        }
        export {};
        """;

    [Fact]
    public void ExplicitTypesListLoadsOnlySelectedTypePackages()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["selected"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = selectedValue;\n"),
            ("node_modules/@types/selected/package.json", """
                { "name": "@types/selected", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/selected/index.d.ts", GlobalValueDeclaration),
            ("node_modules/@types/unselected/package.json", """
                { "name": "@types/unselected", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/unselected/index.d.ts", """
                declare global {
                    var unselectedValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.True(loaded.Options.HasExplicitTypes);
        Assert.Equal(["selected"], loaded.Options.Types);
        Assert.False(loaded.Options.HasExplicitTypeRoots);
        Assert.Contains(
            project.PathOf("node_modules/@types/selected/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            loaded.SourceFiles,
            static path => path.Contains("unselected", StringComparison.OrdinalIgnoreCase));

        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void EmptyTypesListExcludesAvailableTypePackages()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": [] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = selectedValue;\n"),
            ("node_modules/@types/selected/package.json", """
                { "name": "@types/selected", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/selected/index.d.ts", GlobalValueDeclaration));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.True(loaded.Options.HasExplicitTypes);
        Assert.Empty(loaded.Options.Types);
        Assert.Equal([project.PathOf("main.ts")], loaded.SourceFiles);

        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2304);
    }

    [Fact]
    public void OmittedTypesListKeepsExistingNoAutoInclusionBehavior()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                { "compilerOptions": { "strict": true, "noEmit": true }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const value: number = selectedValue;\n"),
            ("node_modules/@types/selected/package.json", """
                { "name": "@types/selected", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/selected/index.d.ts", GlobalValueDeclaration));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.False(loaded.Options.HasExplicitTypes);
        Assert.Empty(loaded.Options.Types);
        Assert.Equal([project.PathOf("main.ts")], loaded.SourceFiles);
    }

    [Fact]
    public void NestedConfigPrefersNearestNodeModulesTypesPackage()
    {
        using var project = TemporaryProject.Create(
            ("packages/app/tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["shared"] },
                  "files": ["main.ts"]
                }
                """),
            ("packages/app/main.ts", "export const value: number = sharedValue;\n"),
            ("node_modules/@types/shared/index.d.ts", """
                declare global {
                    var sharedValue: string;
                }
                export {};
                """),
            ("packages/app/node_modules/@types/shared/package.json", """
                { "name": "@types/shared", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("packages/app/node_modules/@types/shared/index.d.ts", """
                declare global {
                    var sharedValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.PathOf("packages/app"));
        var nearest = project.PathOf("packages/app/node_modules/@types/shared/index.d.ts");
        var ancestor = project.PathOf("node_modules/@types/shared/index.d.ts");

        Assert.Contains(nearest, loaded.SourceFiles, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(ancestor, loaded.SourceFiles, StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void NestedConfigFallsBackToAncestorNodeModulesTypesPackage()
    {
        using var project = TemporaryProject.Create(
            ("packages/app/tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["shared"] },
                  "files": ["main.ts"]
                }
                """),
            ("packages/app/main.ts", "export const value: number = sharedValue;\n"),
            ("node_modules/@types/shared/package.json", """
                { "name": "@types/shared", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/shared/index.d.ts", """
                declare global {
                    var sharedValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.PathOf("packages/app"));
        var ancestor = project.PathOf("node_modules/@types/shared/index.d.ts");

        Assert.Contains(ancestor, loaded.SourceFiles, StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void TypeRootsResolvePackagesAndReplaceDefaultNodeModulesLookup()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["custom"],
                    "typeRoots": ["custom-types"]
                  },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = customValue;\n"),
            ("custom-types/custom/index.d.ts", """
                declare global {
                    var customValue: number;
                }
                export {};
                """),
            ("node_modules/@types/custom/index.d.ts", """
                declare global {
                    var customValue: string;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.True(loaded.Options.HasExplicitTypeRoots);
        Assert.Equal([project.PathOf("custom-types")], loaded.Options.TypeRoots);
        Assert.Contains(
            project.PathOf("custom-types/custom/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            loaded.SourceFiles,
            static path => path.Contains("node_modules", StringComparison.OrdinalIgnoreCase));
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void ExtendsInheritsRelativeTypeRootsFromDeclaringConfig()
    {
        using var project = TemporaryProject.Create(
            ("base/tsconfig.base.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["shared"],
                    "typeRoots": ["types"]
                  }
                }
                """),
            ("app/tsconfig.json", """
                { "extends": "../base/tsconfig.base.json", "files": ["main.ts"] }
                """),
            ("app/main.ts", "export const value: number = sharedValue;\n"),
            ("base/types/shared/index.d.ts", """
                declare global {
                    var sharedValue: number;
                }
                export {};
                """),
            ("app/types/shared/index.d.ts", """
                declare global {
                    var sharedValue: string;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.PathOf("app"));

        Assert.Equal(["shared"], loaded.Options.Types);
        Assert.Equal([project.PathOf("base/types")], loaded.Options.TypeRoots);
        Assert.Contains(
            project.PathOf("base/types/shared/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void ExtendsSubstitutesConfigDirAndOverridesInheritedTypeOptions()
    {
        using var project = TemporaryProject.Create(
            ("base/tsconfig.base.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["base"],
                    "typeRoots": ["${configDir}/base-types"]
                  }
                }
                """),
            ("app/tsconfig.json", """
                {
                  "extends": "../base/tsconfig.base.json",
                  "compilerOptions": {
                    "types": ["child"],
                    "typeRoots": ["${configDir}/child-types"]
                  },
                  "files": ["main.ts"]
                }
                """),
            ("app/main.ts", "export const value: number = childValue;\n"),
            ("app/base-types/base/index.d.ts", """
                declare global {
                    var baseValue: number;
                }
                export {};
                """),
            ("app/child-types/child/index.d.ts", """
                declare global {
                    var childValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.PathOf("app"));

        Assert.Equal(["child"], loaded.Options.Types);
        Assert.Equal([project.PathOf("app/child-types")], loaded.Options.TypeRoots);
        Assert.Contains(
            project.PathOf("app/child-types/child/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            project.PathOf("app/base-types/base/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void ExtendsChildCanClearInheritedTypes()
    {
        using var project = TemporaryProject.Create(
            ("base/tsconfig.base.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["shared"],
                    "typeRoots": ["types"]
                  }
                }
                """),
            ("app/tsconfig.json", """
                {
                  "extends": "../base/tsconfig.base.json",
                  "compilerOptions": { "types": [] },
                  "files": ["main.ts"]
                }
                """),
            ("app/main.ts", "export const value: number = sharedValue;\n"),
            ("base/types/shared/package.json", """
                { "name": "shared", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("base/types/shared/index.d.ts", """
                declare global {
                    var sharedValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.PathOf("app"));

        Assert.True(loaded.Options.HasExplicitTypes);
        Assert.Empty(loaded.Options.Types);
        Assert.Equal([project.PathOf("app/main.ts")], loaded.SourceFiles);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2304);
    }

    [Fact]
    public void PackageJsonTypesFieldResolvesDeclarationTarget()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["custom"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = customValue;\n"),
            ("node_modules/@types/custom/package.json", """
                { "name": "@types/custom", "version": "1.0.0", "types": "lib/main.d.ts" }
                """),
            ("node_modules/@types/custom/lib/main.d.ts", """
                declare global {
                    var customValue: number;
                }
                export {};
                """),
            ("node_modules/@types/custom/index.d.ts", """
                declare global {
                    var customValue: string;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Contains(
            project.PathOf("node_modules/@types/custom/lib/main.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            project.PathOf("node_modules/@types/custom/index.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void PackageJsonTypingsAndExportsResolveDeclarationTargets()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["typings-pkg", "exports-pkg"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = typingsValue + exportsValue;\n"),
            ("node_modules/@types/typings-pkg/package.json", """
                { "name": "@types/typings-pkg", "version": "1.0.0", "typings": "types/alt.d.ts" }
                """),
            ("node_modules/@types/typings-pkg/types/alt.d.ts", """
                declare global {
                    var typingsValue: number;
                }
                export {};
                """),
            ("node_modules/@types/exports-pkg/package.json", """
                {
                  "name": "@types/exports-pkg",
                  "version": "1.0.0",
                  "exports": { ".": { "types": "./exports/main.d.ts", "default": "./index.js" } }
                }
                """),
            ("node_modules/@types/exports-pkg/exports/main.d.ts", """
                declare global {
                    var exportsValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Contains(
            project.PathOf("node_modules/@types/typings-pkg/types/alt.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        Assert.Contains(
            project.PathOf("node_modules/@types/exports-pkg/exports/main.d.ts"),
            loaded.SourceFiles,
            StringComparer.OrdinalIgnoreCase);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void DuplicateTypeDirectivesAndExplicitFilesYieldUniqueSortedRoots()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["node", "node", "@scope/pkg", "@scope/pkg"]
                  },
                  "files": ["main.ts", "node_modules/@types/node/index.d.ts"]
                }
                """),
            ("main.ts", "export const value: number = nodeValue; export const scoped: string = scopedValue;\n"),
            ("node_modules/@types/node/index.d.ts", """
                declare global {
                    var nodeValue: number;
                }
                export {};
                """),
            ("node_modules/@types/scope__pkg/package.json", """
                { "name": "@types/scope__pkg", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/scope__pkg/index.d.ts", """
                declare global {
                    var scopedValue: string;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        var nodeRoot = project.PathOf("node_modules/@types/node/index.d.ts");
        var scopedRoot = project.PathOf("node_modules/@types/scope__pkg/index.d.ts");
        Assert.Equal(1, loaded.SourceFiles.Count(path => string.Equals(path, nodeRoot, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, loaded.SourceFiles.Count(path => string.Equals(path, scopedRoot, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(loaded.SourceFiles.Order(StringComparer.Ordinal).ToArray(), loaded.SourceFiles);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Theory]
    [InlineData("pkg", "index.d.ts")]
    [InlineData("pkg/sub", "sub.d.ts")]
    public void ActivePackageExportsBlockLegacyTypesFallbackForAutomaticTypes(
        string typeName,
        string legacyFile)
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["TYPENAME"]
                  },
                  "files": ["main.ts"]
                }
                """.Replace("TYPENAME", typeName, StringComparison.Ordinal)),
            ("main.ts", "export {};\n"),
            ("node_modules/pkg/package.json", """
                {
                  "name": "pkg",
                  "exports": { "./other": "./other.d.ts" },
                  "types": "./index.d.ts"
                }
                """),
            ("node_modules/pkg/index.d.ts", "declare const legacyRoot: string;\n"),
            ("node_modules/pkg/sub.d.ts", "declare const legacySubpath: string;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Empty(loaded.TypeDirectiveFiles);
        Assert.DoesNotContain(
            loaded.SourceFiles,
            path => path.EndsWith(legacyFile, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == 2688 &&
                          diagnostic.Message.Contains($"'{typeName}'", StringComparison.Ordinal));
    }

    [Fact]
    public void WildcardTypesExpandsConfiguredTypeRootsDeterministically()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "noEmit": true,
                    "types": ["*"],
                    "typeRoots": ["types"]
                  },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = alphaValue + betaValue;\n"),
            ("types/beta/index.d.ts", """
                declare global {
                    var betaValue: number;
                }
                export {};
                """),
            ("types/alpha/index.d.ts", """
                declare global {
                    var alphaValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Contains(project.PathOf("types/alpha/index.d.ts"), loaded.SourceFiles, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(project.PathOf("types/beta/index.d.ts"), loaded.SourceFiles, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(loaded.SourceFiles.Order(StringComparer.Ordinal).ToArray(), loaded.SourceFiles);
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void ResolvedTypeDeclarationRootsAreNotEmitted()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "strict": true,
                    "outDir": "out",
                    "types": ["node"]
                  },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const value: number = nodeValue;\n"),
            ("node_modules/@types/node/package.json", """
                { "name": "@types/node", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/node/index.d.ts", """
                declare global {
                    var nodeValue: number;
                }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);

        Assert.False(result.HasErrors);
        var emittedMain = project.PathOf("out/main.js");
        Assert.Contains(emittedMain, result.EmittedFiles, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            result.EmittedFiles,
            static path => path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
                           path.Contains("node_modules", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(project.PathOf("out/node_modules/@types/node/index.d.ts")));
        Assert.False(File.Exists(project.PathOf("out/node_modules/@types/node/index.js")));
    }

    [Fact]
    public void AutoTypesFilesDoNotMaskNoInputFilesDiagnostic()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] },
                  "include": []
                }
                """),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/pkg/index.d.ts", "declare const ONLY_TYPES: string;\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        var diagnostic = Assert.Single(loaded.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18003);
        Assert.Contains("Specified 'include' paths were '[]'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(project.PathOf("node_modules/@types/pkg/index.d.ts"), loaded.TypeDirectiveFiles);
        Assert.Contains(project.PathOf("node_modules/@types/pkg/index.d.ts"), loaded.SourceFiles);
        Assert.Contains(
            Compiler.CompileProject(loaded, emit: false).Diagnostics,
            static diagnostic => diagnostic.Code == 18003);

        using var control = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] },
                  "include": ["main.ts"]
                }
                """),
            ("main.ts", "const value: string = ONLY_TYPES;\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "types": "index.d.ts" }
                """),
            ("node_modules/@types/pkg/index.d.ts", "declare const ONLY_TYPES: string;\n"));

        var controlResult = Compiler.CompileProject(ProjectLoader.Load(control.Directory), emit: false);
        Assert.DoesNotContain(controlResult.Diagnostics, static diagnostic => diagnostic.Code == 18003);
        Assert.False(controlResult.HasErrors);
    }

    [Fact]
    public void AutomaticTypesExportsTrailingSlashPrefixResolvesExplicitDeclaration()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg/sub/foo.d.ts"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "const value: string = pkgValue;\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "exports": { "./sub/": "./types/" } }
                """),
            ("node_modules/@types/pkg/types/foo.d.ts", """
                declare global { var pkgValue: string; }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 2688);
        Assert.False(result.HasErrors);
        Assert.Contains(project.PathOf("node_modules/@types/pkg/types/foo.d.ts"), loaded.TypeDirectiveFiles);
    }

    [Fact]
    public void AutomaticTypesExportsExtensionlessTargetIsNotImplicitlyResolved()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "const value: string = pkgValue;\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "exports": { ".": "./types" } }
                """),
            ("node_modules/@types/pkg/types.d.ts", """
                declare global { var pkgValue: string; }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2688);
        Assert.DoesNotContain(project.PathOf("node_modules/@types/pkg/types.d.ts"), loaded.TypeDirectiveFiles);
    }

    [Fact]
    public void AutomaticTypesExportsExplicitNullBlocksArrayFallback()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "const value: string = pkgValue;\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "exports": { ".": [null, "./types.d.ts"] } }
                """),
            ("node_modules/@types/pkg/types.d.ts", """
                declare global { var pkgValue: string; }
                export {};
                """));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2688);
        Assert.DoesNotContain(project.PathOf("node_modules/@types/pkg/types.d.ts"), loaded.TypeDirectiveFiles);
    }

    [Fact]
    public void AutomaticTypesExportsAppliesVersionedTypesCondition()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                { "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] }, "files": ["main.ts"] }
                """),
            ("main.ts", "export const x: number = modern;\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "exports": { "types@>=7.0.0": "./modern.d.ts", "default": "./legacy.d.ts" } }
                """),
            ("node_modules/@types/pkg/modern.d.ts", "declare const modern: number;\n"),
            ("node_modules/@types/pkg/legacy.d.ts", "declare const legacy: number;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.False(result.HasErrors);
        Assert.Contains(project.PathOf("node_modules/@types/pkg/modern.d.ts"), loaded.TypeDirectiveFiles);
    }

    [Theory]
    [InlineData("../outside.d.ts")]
    [InlineData("./node_modules/index.d.ts")]
    public void AutomaticTypesExportsRejectsInvalidTarget(string target)
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                { "compilerOptions": { "strict": true, "noEmit": true, "types": ["pkg"] }, "files": ["main.ts"] }
                """),
            ("main.ts", "export {};\n"),
            ("node_modules/@types/pkg/package.json", """
                { "name": "@types/pkg", "version": "1.0.0", "exports": { "types": "TARGET" } }
                """.Replace("TARGET", target, StringComparison.Ordinal)),
            ("node_modules/@types/outside.d.ts", "export {};\n"),
            ("node_modules/@types/pkg/node_modules/index.d.ts", "export {};\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2688);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public string PathOf(string relativePath) =>
            Path.Combine(Directory, relativePath.Replace('/', Path.DirectorySeparatorChar));

        public static TemporaryProject Create(params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-type-directives", Guid.NewGuid().ToString("N"));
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
