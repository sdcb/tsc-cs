using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LitConditionalLibraryRegressionTests
{
    [Fact]
    public void EvaluatesDecoratorMetadataConditionalAcrossLibraryIntersectionsAndGlobalThis()
    {
        const string globals = """
            export {};
            declare global {
              var metadataRegistry: WeakMap<object, number>;
              var optionalGlobal: { value: number } | undefined;
            }
            """;
        const string source = """
            declare const metadata: DecoratorMetadata;
            declare const directMap: WeakMap<object, number>;
            directMap.get(metadata);

            type StandardContext<C, V> =
              (ClassAccessorDecoratorContext<C, V> | ClassSetterDecoratorContext<C, V>) & { metadata: object };

            declare const context: StandardContext<{}, unknown>;
            const {metadata: propertyMetadata} = context;
            metadataRegistry.get(propertyMetadata);

            declare const globalIntersection: { marker: 1 } & typeof globalThis;
            globalIntersection.metadataRegistry.get(metadata);
            if (globalIntersection.optionalGlobal !== undefined) {
              const value: number = globalIntersection.optionalGlobal.value;
            }

            window.metadataRegistry.get(metadata);
            if (window.optionalGlobal !== undefined) {
              const value: number = window.optionalGlobal.value;
            }

            type HasMetadata = typeof globalThis extends { Symbol: { readonly metadata: symbol } } ? true : false;
            const hasMetadata: HasMetadata = true;
            """;

        var diagnostics = CompileProject(true, ("globals.d.ts", globals), ("index.ts", source));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void InfersParametersFromNonNullableGenericIndexedAccess()
    {
        const string source = """
            interface TrustedTypePolicyOptions {
              createHTML?: ((input: string, ...arguments: any[]) => string) | undefined;
            }

            type FnNames = keyof TrustedTypePolicyOptions;
            type Args<Options extends TrustedTypePolicyOptions, K extends FnNames> =
              Parameters<NonNullable<Options[K]>>;

            declare class TrustedTypePolicy<
              Options extends TrustedTypePolicyOptions = TrustedTypePolicyOptions
            > {
              createHTML(...args: Args<Options, "createHTML">): string;
            }

            declare const policy: TrustedTypePolicy;
            policy.createHTML("template");
            policy.createHTML("template", 1, true);

            const concreteArgs: Args<TrustedTypePolicyOptions, "createHTML"> = ["template", 1];
            """;

        var diagnostics = CompileProject(false, ("index.ts", source));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StillRejectsIncompatibleTrustedPolicyArguments()
    {
        const string source = """
            interface TrustedTypePolicyOptions {
              createHTML?: ((input: string, ...arguments: any[]) => string) | undefined;
            }

            type FnNames = keyof TrustedTypePolicyOptions;
            type Args<Options extends TrustedTypePolicyOptions, K extends FnNames> =
              Parameters<NonNullable<Options[K]>>;

            declare class TrustedTypePolicy<
              Options extends TrustedTypePolicyOptions = TrustedTypePolicyOptions
            > {
              createHTML(...args: Args<Options, "createHTML">): string;
            }

            declare const policy: TrustedTypePolicy;
            policy.createHTML(123);
            """;

        var diagnostic = Assert.Single(CompileProject(false, ("index.ts", source)));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Equal("Argument of type 'number' is not assignable to parameter of type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void AllowsArrayAssignableToAnyValuedStringIndexSignature()
    {
        const string source = """
            const entries: any[] = [];
            const values: Record<string, any> = entries;
            """;

        Assert.Empty(CompileProject(false, ("index.ts", source)));
    }

    private static Diagnostic[] CompileProject(
        bool includeDomLibrary,
        params (string Path, string Content)[] files)
    {
        var libraries = includeDomLibrary
            ? new[] { "es2021", "esnext.decorators", "dom" }
            : new[] { "es2021" };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2021",
                ["lib"] = libraries,
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-lit-conditional-library-regression", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (path, content) in files)
            {
                var fullPath = Path.Combine(directory, path);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            var project = ProjectLoader.Load(directory);
            var result = Compiler.CompileProject(project, emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
