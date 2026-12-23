using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodV3EnumConstructorWaveTests
{
    [Fact]
    public void ResolvesForwardQualifiedStringEnumMemberTypes()
    {
        var diagnostics = CompileCheck("""
            interface Box { typeName: Kind.First; }
            enum Kind { First = "first", Second = "second" }
            type Selected = Kind.First;
            const box: Box = { typeName: Kind.First };
            const selected: Selected = Kind.First;
            const whole: Kind = Kind.First;
            const text: string = Kind.First;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RejectsWrongStringEnumMemberAndRawString()
    {
        var diagnostics = CompileCheck("""
            enum Kind { First = "first", Second = "second" }
            const wrong: Kind.First = Kind.Second;
            const raw: Kind.First = "first";
            """);

        Assert.Equal(
            [(2322, "Type 'Kind.Second' is not assignable to type 'Kind.First'."),
             (2322, "Type '\"first\"' is not assignable to type 'Kind.First'.")],
            diagnostics.Select(static item => (item.Code, item.Message)).ToArray());
    }

    [Fact]
    public void ResolvesConstAndRegularNumericEnumMemberLiteralTypes()
    {
        var diagnostics = CompileCheck("""
            const enum Direction { Up = 0, Down = 2 }
            enum Status { Ready, Busy = 2 }
            type Up = Direction.Up;
            const up: Up = Direction.Up;
            const zero: Up = 0;
            const wholeDirection: Direction = Direction.Up;
            const directionNumber: number = Direction.Up;
            const ready: Status.Ready = Status.Ready;
            const readyZero: Status.Ready = 0;
            const wholeStatus: Status = Status.Ready;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RejectsWrongNumericEnumMemberAndValue()
    {
        var diagnostics = CompileCheck("""
            const enum Direction { Up = 0, Down = 2 }
            enum Status { Ready, Busy = 2 }
            const wrongConst: Direction.Up = Direction.Down;
            const wrongValue: Status.Ready = 1;
            const wrongRegular: Status.Ready = Status.Busy;
            """);

        Assert.Equal(
            [(2322, "Type 'Direction.Down' is not assignable to type 'Direction.Up'."),
             (2322, "Type '1' is not assignable to type 'Status.Ready'."),
             (2322, "Type 'Status.Busy' is not assignable to type 'Status.Ready'.")],
            diagnostics.Select(static item => (item.Code, item.Message)).ToArray());
    }

    [Fact]
    public void ResolvesEnumMemberTypesThroughImportsAndNamespaces()
    {
        var diagnostics = CompileProject(
            ("src/models.ts", """
                export enum Color { Red = "red", Blue = "blue" }
                export namespace Nested { export enum Mode { Fast = 1, Slow = 2 } }
                """),
            ("src/index.ts", """
                import { Color, Color as Renamed, Nested } from "./models";
                import * as Models from "./models";
                namespace Local { export enum Level { Low = "low", High = "high" } }
                type Red = Color.Red;
                type Blue = Renamed.Blue;
                type NSRed = Models.Color.Red;
                type Fast = Models.Nested.Mode.Fast;
                type Low = Local.Level.Low;
                const red: Red = Color.Red;
                const blue: Blue = Renamed.Blue;
                const nsRed: NSRed = Models.Color.Red;
                const fast: Fast = Models.Nested.Mode.Fast;
                const low: Low = Local.Level.Low;
                const whole: Color = Color.Red;
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RejectsWrongEnumMembersThroughImportsAndNamespaces()
    {
        var diagnostics = CompileProject(
            ("src/models.ts", "export enum Color { Red = \"red\", Blue = \"blue\" }\n"),
            ("src/index.ts", """
                import { Color } from "./models";
                import * as Models from "./models";
                namespace Local { export enum Level { Low = "low", High = "high" } }
                type Red = Color.Red;
                type NSRed = Models.Color.Red;
                type Low = Local.Level.Low;
                const wrongImport: Red = Color.Blue;
                const wrongNamespace: NSRed = Models.Color.Blue;
                const wrongLocal: Low = Local.Level.High;
                """));

        Assert.Equal(
            [(2322, "Type 'Color.Blue' is not assignable to type 'Color.Red'."),
             (2322, "Type 'Color.Blue' is not assignable to type 'Color.Red'."),
             (2322, "Type 'Level.High' is not assignable to type 'Level.Low'.")],
            diagnostics.Select(static item => (item.Code, item.Message)).ToArray());
    }

    [Fact]
    public void PreservesMergedEnumNamespaceAndReportsMissingMember()
    {
        var diagnostics = CompileCheck("""
            enum Kind { First = "first" }
            namespace Kind { export type Extra = number; }
            type First = Kind.First;
            type Extra = Kind.Extra;
            const first: First = Kind.First;
            const extra: Extra = 1;
            type Missing = Kind.Absent;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2694, diagnostic.Code);
        Assert.Equal("Namespace 'Kind' has no exported member 'Absent'.", diagnostic.Message);
    }

    [Fact]
    public void DiscoversInheritedGenericConstructorSignature()
    {
        var diagnostics = CompileCheck("""
            type Def = { kind: string };
            abstract class Base<Out, D extends Def = Def, In = Out> {
                constructor(def: D) {}
            }
            class Derived extends Base<string, { kind: "derived" }> {}
            new Derived({ kind: "derived" });
            const Ctor = Derived;
            new Ctor({ kind: "derived" });
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void InheritsGenericConstructorArgumentsAcrossMultipleLevels()
    {
        var diagnostics = CompileCheck("""
            class Base<T> { value!: T; constructor(value: T) {} }
            class Middle<U> extends Base<U[]> {}
            class Derived extends Middle<string> {}
            new Derived(["ok"]);
            const Ctor = Derived;
            new Ctor(["ok"]);
            class GenericDerived<U> extends Base<U> {}
            const instance = new GenericDerived("ok");
            const value: string = instance.value;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ExplicitConstructorTakesPriorityOverInheritedSignature()
    {
        var diagnostics = CompileCheck("""
            class Base { constructor(value: string) {} }
            class Middle extends Base { constructor(value: number) { super(""); } }
            class Leaf extends Middle {}
            new Middle(1);
            new Leaf(1);
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StillReportsWrongInheritedConstructorArguments()
    {
        var diagnostics = CompileCheck("""
            class Base<T> { constructor(value: T) {} }
            class Middle<U> extends Base<U> {}
            class Derived extends Middle<string> {}
            new Derived();
            new Derived("ok", 1);
            new Derived(42);
            const Ctor = Derived;
            new Ctor();
            new Ctor(42);
            """);

        Assert.Equal([2554, 2554, 2345, 2554, 2345], diagnostics.Select(static item => item.Code).ToArray());
        Assert.Contains("not assignable", diagnostics[2].Message);
        Assert.Contains("not assignable", diagnostics[4].Message);
    }

    [Fact]
    public void InheritsConstructorSignatureFromImportedBaseClass()
    {
        var diagnostics = CompileProject(
            ("src/base.ts", "export class Base<T> { constructor(value: T) {} }\n"),
            ("src/index.ts", """
                import { Base } from "./base";
                class Middle<U> extends Base<U[]> {}
                class Derived extends Middle<string> {}
                new Derived(["ok"]);
                new Derived();
                new Derived([42]);
                """));

        Assert.Equal([2554, 2345], diagnostics.Select(static item => item.Code).ToArray());
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        CompileProject([("index.ts", source)], new Dictionary<string, object?>());

    private static (int Line, int Column, int Code, string Message)[] CompileProject(
        (string Path, string Content) first,
        (string Path, string Content) second) =>
        CompileProject([first, second]);

    private static (int Line, int Column, int Code, string Message)[] CompileProject(
        (string Path, string Content)[] files,
        IReadOnlyDictionary<string, object?>? settings = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["module"] = "esnext",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
        };
        foreach (var pair in settings ?? new Dictionary<string, object?>())
        {
            compilerOptions[pair.Key] = pair.Value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        using var project = TemporaryProject.Create(config, files);
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-zodv3-wave", Guid.NewGuid().ToString("N"));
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

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
