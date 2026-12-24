using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7DeclarationBindingUnusedTests
{
    [Fact]
    public void ReportsExactTs2842ForUnusedRenamesInBodylessSignatures()
    {
        const string source = """
            type Named = { name: string };

            function bodyDoesNotReport({ name: alias }: Named) {
                return alias;
            }

            let fnType: ({ name: alias }: Named) => void;
            let ctorType: new ({ name: alias }: Named) => void;

            interface I {
                ({ name: alias }: Named): void;
                new ({ name: alias }: Named): void;
                set x({ name: alias }: Named);
                m({ name: alias }: Named): void;
            }
            """;

        const string message = "'alias' is an unused renaming of 'name'. Did you intend to use it as a type annotation?";
        Assert.Equal(
            new (int Line, int Column, int Code, string Message)[]
            {
                (7, 22, 2842, message),
                (8, 28, 2842, message),
                (11, 14, 2842, message),
                (12, 18, 2842, message),
                (13, 19, 2842, message),
                (14, 15, 2842, message),
            },
            CompileWithDeclarations(source));
    }

    [Fact]
    public void ResolvesDestructuredAliasesAcrossSignatureFormsAndPropertyPaths()
    {
        const string source = """
            type Named = { name: string; nested: { flag: boolean } };

            declare function direct({ name: alias }: Named, p: typeof alias): typeof alias;
            declare function nested({ p: { name: alias } }: { p: Named }): typeof alias;
            declare function fromArray([a, b, { name: alias }]: Named[]): [typeof a, typeof b, typeof alias];
            declare function qualified({ nested: alias }: Named): typeof alias.flag;
            declare function nestedSignature({ name: alias }: Named): (p: typeof alias) => typeof alias;
            function directBody({ name: alias }: Named): typeof alias { return alias; }
            function nestedBody({ p: { name: alias } }: { p: Named }): typeof alias { return alias; }
            function arrayBody([a, b, { name: alias }]: Named[]): typeof alias { return alias; }

            class C {
                constructor({ name: alias }: Named, p: typeof alias) {}
                set value({ name: alias }: Named & { ref: typeof alias }) {}
                method({ name: alias }: Named, p: typeof alias): typeof alias { return p; }
            }

            interface I {
                ({ name: alias }: Named, p: typeof alias): typeof alias;
                new ({ name: alias }: Named, p: typeof alias): typeof alias;
                set value({ name: alias }: Named & { ref: typeof alias });
                method({ name: alias }: Named, p: typeof alias): typeof alias;
            }

            let fn: ({ name: alias }: Named, p: typeof alias) => typeof alias;
            let ctor: new ({ name: alias }: Named, p: typeof alias) => typeof alias;

            const directResult: string = direct({ name: "x", nested: { flag: true } }, "y");
            const nestedResult: string = nested({ p: { name: "x", nested: { flag: true } } });
            const arrayResult: [Named, Named, string] = fromArray([]);
            const qualifiedResult: boolean = qualified({ name: "x", nested: { flag: true } });
            const nestedSignatureResult: (p: string) => string = nestedSignature({ name: "x", nested: { flag: true } });
            const instance = new C({ name: "x", nested: { flag: true } }, "y");
            const methodResult: string = instance.method({ name: "x", nested: { flag: true } }, "z");
            declare const interfaceValue: I;
            const callResult: string = interfaceValue({ name: "x", nested: { flag: true } }, "y");
            const interfaceMethodResult: string = interfaceValue.method({ name: "x", nested: { flag: true } }, "z");
            """;

        Assert.Empty(CompileWithDeclarations(source));
    }

    [Fact]
    public void TypeQueryOnlyResolvesValueBindingsAndDoesNotResolveTypeParameters()
    {
        const string source = """
            type Named = { name: string };
            declare function invalidTypeUse({ name: alias }: Named, p: alias): void;
            declare function invalidTypeParam<T>(p: typeof T): void;
            """;

        Assert.Equal(
            new (int Line, int Column, int Code, string Message)[]
            {
                (2, 41, 2842, "'alias' is an unused renaming of 'name'. Did you intend to use it as a type annotation?"),
                (2, 60, 2749, "'alias' refers to a value, but is being used as a type here. Did you mean 'typeof alias'?"),
                (3, 48, 2693, "'T' only refers to a type, but is being used as a value here."),
            },
            CompileWithDeclarations(source));
    }

    [Fact]
    public void DoesNotLeakUnknownLocalAliasFromProvisionalReturnInference()
    {
        const string source = """
            type Named = { name: string };
            function inferred({ name: alias }: Named) {
                type Named2 = { name: typeof alias };
                return null! as Named2;
            }
            """;

        Assert.Empty(CompileWithDeclarations(source));
    }

    [Fact]
    public void DefaultInitializerUsesNonUndefinedDestructuredAliasType()
    {
        const string validSource = """
            type OptionalNamed = { nested: { flag?: boolean } };
            function withDefault(
                { nested: { flag: flagAlias = false } }: OptionalNamed,
                p: typeof flagAlias): typeof flagAlias {
                return p;
            }
            const valid: boolean = withDefault({ nested: {} }, true);
            """;
        Assert.Empty(CompileWithDeclarations(validSource, strict: true));

        const string invalidSource = validSource + "const invalid: number = withDefault({ nested: {} }, true);\n";
        var diagnostic = Assert.Single(CompileWithDeclarations(invalidSource, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'boolean' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void DeclarationEmitInfersDestructuredAliasTypesForReturnTypes()
    {
        const string source = """
            type Named = { name: string };
            type Wrapper = { p: Named };
            function direct({ name: alias }: Named) { return alias; }
            function nested({ p: { name: alias } }: Wrapper) { return alias; }
            function fromArray([a, b, { name: alias }]: Named[]) { return alias; }
            """;

        var emitted = EmitDeclaration(source);
        Assert.Contains("declare function direct({ name: alias }: Named): string;", emitted);
        Assert.Contains("declare function nested({ p: { name: alias } }: Wrapper): string;", emitted);
        Assert.Contains("declare function fromArray([a, b, { name: alias }]: Named[]): string;", emitted);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileWithDeclarations(
        string source,
        bool strict = false)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["strict"] = strict,
                ["declaration"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = false,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v7-declaration-binding",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string EmitDeclaration(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}

