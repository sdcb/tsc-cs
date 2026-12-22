using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticWave3ConformanceTests
{
    [Fact]
    public void AllowsSyntheticDefaultImportFromDeclarationModule()
    {
        var (_, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["a.ts"] = "import Namespace from \"./b\";\nexport var x = new Namespace.Foo();\n",
                ["b.d.ts"] = "export class Foo {\n\tmember: string;\n}\n",
            },
            new Dictionary<string, object?>
            {
                ["module"] = "commonjs",
                ["allowSyntheticDefaultImports"] = true,
            });

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StillReportsMissingDefaultExportFromSourceModule()
    {
        var (_, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["a.ts"] = "import Namespace from \"./b\";\nexport var x = new Namespace.Foo();\n",
                ["b.ts"] = "export class Foo {\n}\n",
            });

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2613, diagnostic.Code);
        Assert.Contains("has no default export", diagnostic.Message);
        Assert.Contains("Foo", diagnostic.Message);
    }

    [Fact]
    public void ReportsIterativeWhileLoopArgumentAndOverloadErrors()
    {
        const string source = """
            let cond: boolean;

            function len(s: string) {
                return s.length;
            }

            function f() {
                let x: string | number | boolean;
                x = "";
                while (cond) {
                    x = len(x);
                }
            }

            declare function foo(x: string): number;
            declare function foo(x: number): string;

            function g() {
                let x: string | number | boolean;
                x = "";
                while (cond) {
                    x;
                    x = foo(x);
                }
            }
            """;

        var (result, diagnostics) = CompileCheck(new Dictionary<string, string> { ["index.ts"] = source });
        var described = diagnostics.Select(diagnostic => Describe(result, diagnostic)).ToArray();

        const string argumentError = """
            Argument of type 'string | number' is not assignable to parameter of type 'string'.
              Type 'number' is not assignable to type 'string'.
            """;
        const string overloadError = """
            No overload matches this call.
              The last overload gave the following error.
                Argument of type 'string | number' is not assignable to parameter of type 'number'.
                  Type 'string' is not assignable to type 'number'.
            """;

        Assert.Equal(
            new[]
            {
                ("index.ts", 11, 17, 2345, argumentError),
                ("index.ts", 23, 17, 2769, overloadError),
            },
            described);
    }

    [Fact]
    public void ChecksGenericControlFlowNarrowingAndNullableConstraints()
    {
        const string source = """
            interface Box<T> { item: T; }
            declare function isBox(x: any): x is Box<unknown>;
            declare function isUndefined(x: unknown): x is undefined;
            declare function unbox<T>(x: Box<T>): T;
            function g1<T extends Box<T> | undefined>(x: T) {
                if (isBox(x)) { unbox(x); }
            }
            function g2<T extends Box<T> | undefined>(x: T) {
                if (!isUndefined(x)) { unbox(x); }
            }
            function g3<T extends Box<T> | undefined>(x: T) {
                if (!isBox(x)) { unbox(x);  /* g3 */ }
            }
            function g4<T extends Box<T> | undefined>(x: T) {
                if (isUndefined(x)) { unbox(x);  /* g4 */ }
            }
            type AA = { tag: 'A', id: number };
            type BB = { tag: 'B', id: number, foo: number };
            type MyUnion = AA | BB;
            const fn2 = <T extends MyUnion>(value: T): MyUnion => {
                value.foo;  /* union-foo */
                if ('foo' in value) { value.foo; }
                if (value.tag === 'B') { value.foo; }
            };
            type A1 = { testable: true, doTest: () => void };
            type B1 = { testable: false };
            type Union = A1 | B1;
            function notWorking<T extends Union>(object: T) {
                if (!object.testable) return;
                object.doTest();
            }
            function fx3<T extends Record<keyof T, string> | undefined, K extends keyof T>(obj: T, key: K) {
                const x1 = obj[key];  /* fx3-error */
                const x2 = obj && obj[key];
            }
            class TableBaseEnum<
                PublicSpec extends Record<keyof InternalSpec, any>,
                InternalSpec extends Record<keyof PublicSpec, any> | undefined = undefined> {
                m() {
                    let iSpec = null! as InternalSpec;
                    iSpec[null! as keyof InternalSpec];  /* iSpec-error */
                    if (iSpec === undefined) { return; }
                    iSpec[null! as keyof InternalSpec];  /* iSpec-ok */
                }
            }
            class EventEmitter<ET> {
                off<K extends keyof ET>(...args: [K, number] | [unknown, string]): void {}
            }
            function once<ET, T extends EventEmitter<ET>>(emittingObject: T, eventName: keyof ET): void {
                emittingObject.off(eventName, 0);
                emittingObject.off(eventName as typeof eventName, 0);
            }
            """;

        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true });
        var described = diagnostics.Select(diagnostic => Describe(result, diagnostic)).ToArray();

        var g3 = PositionOf(source, "unbox(x);  /* g3 */", "x);  /* g3 */");
        var g4 = PositionOf(source, "unbox(x);  /* g4 */", "x);  /* g4 */");
        var unionFoo = PositionOf(source, "value.foo;  /* union-foo */", "foo;");
        var arrowReturn = PositionOf(source, "): MyUnion => {", "MyUnion");
        var fx3Error = PositionOf(source, "const x1 = obj[key];  /* fx3-error */", "obj[key]");
        var iSpecError = PositionOf(source, "iSpec[null! as keyof InternalSpec];  /* iSpec-error */", "iSpec");

        const string unionProperty = """
            Property 'foo' does not exist on type 'MyUnion'.
              Property 'foo' does not exist on type 'AA'.
            """;

        Assert.Equal(
            new[]
            {
                ("index.ts", g3.Line, g3.Column, 2345, "Argument of type 'undefined' is not assignable to parameter of type 'Box<T>'."),
                ("index.ts", g4.Line, g4.Column, 2345, "Argument of type 'undefined' is not assignable to parameter of type 'Box<unknown>'."),
                ("index.ts", arrowReturn.Line, arrowReturn.Column, 2355, "A function whose declared type is neither 'undefined', 'void', nor 'any' must return a value."),
                ("index.ts", unionFoo.Line, unionFoo.Column, 2339, unionProperty),
                ("index.ts", fx3Error.Line, fx3Error.Column, 18048, "'obj' is possibly 'undefined'."),
                ("index.ts", iSpecError.Line, iSpecError.Column, 18048, "'iSpec' is possibly 'undefined'."),
            },
            described);
    }

    [Fact]
    public void ReportsRecursiveMappedTypeCircularityDiagnostics()
    {
        const string source = """
            type Recurse = {
                [K in keyof Recurse]: Recurse[K]
            }
            type Recurse1 = {
                [K in keyof Recurse2]: Recurse2[K]
            }
            type Recurse2 = {
                [K in keyof Recurse1]: Recurse1[K]
            }
            export type Circular<T> = {[P in keyof T]: Circular<T>};
            type tup = [number, number, number, number];
            function foo(arg: Circular<tup>): tup {
                return arg;
            }
            type NonOptionalKeys<T> = { [P in keyof T]: undefined extends T[P] ? never : P }[keyof T];
            type Child<T> = { [P in NonOptionalKeys<T>]: T[P] };
            export interface ListWidget {
                "type": "list",
                "minimum_count": number,
                "maximum_count": number,
                "collapsable"?: boolean,
                "each": Child<ListWidget>;
            }
            type ListChild = Child<ListWidget>;
            declare let x: ListChild;
            x.type;
            export type Foo<T> = T extends { [P in infer E]: any } ? E : never;
            """;

        var (result, diagnostics) = CompileCheck(new Dictionary<string, string> { ["index.ts"] = source });
        var described = diagnostics.Select(diagnostic => Describe(result, diagnostic)).ToArray();

        var recurse = PositionOf(source, "type Recurse =", "Recurse");
        var recurseConstraint = PositionOf(source, "[K in keyof Recurse]", "keyof Recurse");
        var recurse1 = PositionOf(source, "type Recurse1 =", "Recurse1");
        var recurse1Constraint = PositionOf(source, "[K in keyof Recurse2]", "keyof Recurse2");
        var recurse2 = PositionOf(source, "type Recurse2 =", "Recurse2");
        var recurse2Constraint = PositionOf(source, "[K in keyof Recurse1]", "keyof Recurse1");
        var circular = PositionOf(source, "function foo(arg: Circular<tup>): tup {", "Circular<tup>");
        var eachName = PositionOf(source, "\"each\": Child<ListWidget>;", "\"each\"");
        var eachType = PositionOf(source, "\"each\": Child<ListWidget>;", "Child<ListWidget>");

        const string eachSelfReference = """
            '"each"' is referenced directly or indirectly in its own type annotation.
            """;
        const string eachMappedCircularity = """
            Type of property '"each"' circularly references itself in mapped type '{ [P in keyof ListWidget]: undefined extends ListWidget[P] ? never : P; }'.
            """;

        Assert.Equal(
            new[]
            {
                ("index.ts", recurse.Line, recurse.Column, 2456, "Type alias 'Recurse' circularly references itself."),
                ("index.ts", recurseConstraint.Line, recurseConstraint.Column, 2313, "Type parameter 'K' has a circular constraint."),
                ("index.ts", recurse1.Line, recurse1.Column, 2456, "Type alias 'Recurse1' circularly references itself."),
                ("index.ts", recurse1Constraint.Line, recurse1Constraint.Column, 2313, "Type parameter 'K' has a circular constraint."),
                ("index.ts", recurse2.Line, recurse2.Column, 2456, "Type alias 'Recurse2' circularly references itself."),
                ("index.ts", recurse2Constraint.Line, recurse2Constraint.Column, 2313, "Type parameter 'K' has a circular constraint."),
                ("index.ts", circular.Line, circular.Column, 2589, "Type instantiation is excessively deep and possibly infinite."),
                ("index.ts", eachName.Line, eachName.Column, 2502, eachSelfReference),
                ("index.ts", eachType.Line, eachType.Column, 2615, eachMappedCircularity),
            },
            described);
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(
        IReadOnlyDictionary<string, string> files,
        Dictionary<string, object?>? extraOptions = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (extraOptions is not null)
        {
            foreach (var pair in extraOptions)
            {
                compilerOptions[pair.Key] = pair.Value;
            }
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.ToArray(),
        });
        using var project = TemporaryProject.Create(
            config,
            files.Select(static pair => (pair.Key, pair.Value)).ToArray());
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
        return (result, diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message) Describe(
        CompilationResult result,
        Diagnostic diagnostic)
    {
        var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
    }

    private static (int Line, int Column) PositionOf(string source, string marker, string token)
    {
        var markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, $"Marker not found: {marker}");
        var tokenIndex = source.IndexOf(token, markerIndex, StringComparison.Ordinal);
        Assert.True(tokenIndex >= 0, $"Token not found: {token}");

        var line = 1;
        var column = 1;
        for (var index = 0; index < tokenIndex; index++)
        {
            if (source[index] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return (line, column);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-wave3-tests", Guid.NewGuid().ToString("N"));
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
