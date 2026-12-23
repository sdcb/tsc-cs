using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodInterfaceConflictWaveTests
{
    [Fact]
    public void AllowsSharedStructuredGenericRecursiveAndThisPropertyTypes()
    {
        const string source = """
            interface SharedA {
                value: { item: string };
            }
            interface SharedB {
                value: { item: string };
            }
            interface SharedCombined extends SharedA, SharedB {}

            interface RecursiveA<T> {
                value: { item: T; next?: RecursiveA<T> };
            }
            interface RecursiveB<U> {
                value: { item: U; next?: RecursiveB<U> };
            }
            interface RecursiveCombined<T> extends RecursiveA<T>, RecursiveB<T> {}

            interface FluentA {
                clone(): this;
            }
            interface FluentB {
                clone(): this;
            }
            interface FluentCombined extends FluentA, FluentB {}

            interface CallableA {
                value: { (): string };
            }
            interface CallableB {
                value: () => string;
            }
            interface CallableCombined extends CallableA, CallableB {}
            """;

        var diagnostics = CompileCheck(source, strict: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AllowsDerivedMembersToReconcileNonIdenticalBaseMembers()
    {
        const string source = """
            interface StringDef {
                type: "string";
            }
            interface CheckFormatDef {
                check: "format";
            }
            interface StringFormatDef extends StringDef, CheckFormatDef {
                type: "string";
                check: "format";
            }
            interface StringInternals {
                def: StringDef;
            }
            interface CheckFormatInternals {
                def: CheckFormatDef;
            }
            interface StringFormatInternals extends StringInternals, CheckFormatInternals {
                def: StringFormatDef;
            }

            interface GenericDefA<T> {
                kind: T;
            }
            interface GenericDefB<T> {
                tag: T;
            }
            interface GenericDefCombined<T> extends GenericDefA<T>, GenericDefB<T> {}
            interface GenericLeft<T> {
                def: GenericDefA<T>;
            }
            interface GenericRight<T> {
                def: GenericDefB<T>;
            }
            interface GenericCombined<T> extends GenericLeft<T>, GenericRight<T> {
                def: GenericDefCombined<T>;
            }

            interface ZodStringFormat<Format> {
                _zod: StringFormatInternals;
            }
            interface CustomStringFormatInternals<Format> extends StringFormatInternals {
                format: Format;
            }
            interface CoreCustomStringFormat<Format> {
                _zod: CustomStringFormatInternals<Format>;
            }
            interface ZodCustomStringFormat<Format>
                extends ZodStringFormat<Format>, CoreCustomStringFormat<Format> {
                _zod: CustomStringFormatInternals<Format>;
            }
            """;

        var diagnostics = CompileCheck(source, strict: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsTs2320WhenInheritedPropertyTypesAreNotIdentical()
    {
        const string source = """
            interface PrimitiveA { p: string; }
            interface PrimitiveB { p: number; }
            interface PrimitiveCombined extends PrimitiveA, PrimitiveB {}

            interface AnyA { p: any; }
            interface AnyB { p: string; }
            interface AnyCombined extends AnyA, AnyB {}

            interface AnyUnknownA { p: any; }
            interface AnyUnknownB { p: unknown; }
            interface AnyUnknownCombined extends AnyUnknownA, AnyUnknownB {}

            interface UnknownA { p: unknown; }
            interface UnknownB { p: string; }
            interface UnknownCombined extends UnknownA, UnknownB {}
            """;

        var diagnostics = CompileCheck(source, strict: true);

        Assert.Equal([2320, 2320, 2320, 2320], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Interface 'PrimitiveCombined'", diagnostics[0].Message);
        Assert.Contains("Named property 'p'", diagnostics[0].Message);
        Assert.Contains("Interface 'AnyCombined'", diagnostics[1].Message);
        Assert.Contains("Interface 'AnyUnknownCombined'", diagnostics[2].Message);
        Assert.Contains("Interface 'UnknownCombined'", diagnostics[3].Message);
    }

    [Fact]
    public void ReportsTs2320WhenOptionalityOrReadonlyDiffers()
    {
        const string source = """
            interface OptionalA { p?: string; }
            interface OptionalB { p: string; }
            interface OptionalCombined extends OptionalA, OptionalB {}

            interface ReadonlyA { readonly p: string; }
            interface ReadonlyB { p: string; }
            interface ReadonlyCombined extends ReadonlyA, ReadonlyB {}
            """;

        var diagnostics = CompileCheck(source, strict: true, exactOptionalPropertyTypes: true);

        Assert.Equal([2320, 2320], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Interface 'OptionalCombined'", diagnostics[0].Message);
        Assert.Contains("Interface 'ReadonlyCombined'", diagnostics[1].Message);
    }

    [Fact]
    public void ReportsTs2320WhenGenericMethodConstraintsDiffer()
    {
        const string source = """
            interface StringMethod {
                f<T extends string>(): void;
            }
            interface NumberMethod {
                f<T extends number>(): void;
            }
            interface CombinedMethod extends StringMethod, NumberMethod {}
            """;

        var diagnostics = CompileCheck(source, strict: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2320, diagnostic.Code);
        Assert.Contains("Interface 'CombinedMethod'", diagnostic.Message);
        Assert.Contains("Named property 'f'", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(
        string source,
        bool strict,
        bool exactOptionalPropertyTypes = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = strict,
            ["exactOptionalPropertyTypes"] = exactOptionalPropertyTypes,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });

        using var project = ZodTemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        return result.Diagnostics.OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class ZodTemporaryProject : IDisposable
    {
        private ZodTemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static ZodTemporaryProject Create(string config, params (string Path, string Content)[] files)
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

            return new ZodTemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
