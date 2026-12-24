using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

// Expectations frozen against pinned typescript-go 89d5d5b / tsgo 7.1 and the upstream
// TypeScript baselines for the held-out v3 boolean-literal/control-flow cluster.
public sealed class FlowBooleanLiteralWaveTests
{
    [Fact]
    public void ForContinueMergesIncrementorPaths()
    {
        const string source = """
            {
              let iNext;
              for (let i = 0; i < 10; i = iNext) {
                if (i == 5) {
                  iNext = "bad";
                  continue;
                }
                iNext = i + 1;
              }
            }

            {
              let iNext: string | number = "";
              for (let i = 0; i < 10; i = iNext) {
                if (i == 5) {
                  iNext = "bad";
                  continue;
                }
                iNext = i + 1;
              }
            }
            """;

        const string message =
            "Type 'string | number' is not assignable to type 'number'.\n  Type 'string' is not assignable to type 'number'.";
        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (3, 27, 2322, message),
                (14, 27, 2322, message),
            },
            diagnostics);
    }

    [Fact]
    public void InstanceofInterfacePreservesFalseLiteralAndChecksRightOperand()
    {
        const string source = """
            interface C1 { (): C1; prototype: C1; p1: string; }
            interface C2 { (): C2; prototype: C2; p2: number; }
            interface D1 extends C1 { prototype: D1; p3: number; }
            var num: number;
            var str: string;
            var c1: C1;
            var c2: C2;
            var d1: D1;
            var c1Orc2: C1 | C2;
            var c2Ord1: C2 | D1;
            str = c1Orc2 instanceof c1 && c1Orc2.p1;
            num = c1Orc2 instanceof c2 && c1Orc2.p2;
            num = c2Ord1 instanceof d1 && c2Ord1.p3;
            var r2: D1 | C2 = c2Ord1 instanceof c1 && c2Ord1;
            """;

        const string stringFalse =
            "Type 'string | false' is not assignable to type 'string'.\n  Type 'boolean' is not assignable to type 'string'.";
        const string numberFalse =
            "Type 'number | false' is not assignable to type 'number'.\n  Type 'boolean' is not assignable to type 'number'.";
        const string falseD1 =
            "Type 'false | D1' is not assignable to type 'C2 | D1'.\n  Type 'boolean' is not assignable to type 'C2 | D1'.";
        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (11, 1, 2322, stringFalse),
                (11, 7, 2454, "Variable 'c1Orc2' is used before being assigned."),
                (11, 25, 2454, "Variable 'c1' is used before being assigned."),
                (12, 1, 2322, numberFalse),
                (12, 7, 2454, "Variable 'c1Orc2' is used before being assigned."),
                (12, 25, 2454, "Variable 'c2' is used before being assigned."),
                (13, 1, 2322, numberFalse),
                (13, 7, 2454, "Variable 'c2Ord1' is used before being assigned."),
                (13, 25, 2454, "Variable 'd1' is used before being assigned."),
                (14, 5, 2322, falseD1),
                (14, 19, 2454, "Variable 'c2Ord1' is used before being assigned."),
                (14, 37, 2454, "Variable 'c1' is used before being assigned."),
            },
            diagnostics);
    }

    [Fact]
    public void ClassAccessorsRunFlowAnalysis()
    {
        const string source = """
            var num: number;
            var var1: string | number;
            class ClassWithAccessors {
              get p1() {
                num = typeof var1 === "string" && var1.length;
                var var2: string | number;
                num = typeof var2 === "string" && var2.length;
                return var1;
              }
              set p1(param: string | number) {
                num = typeof var1 === "string" && var1.length;
                num = typeof param === "string" && param.length;
              }
              static get s1() {
                num = typeof var1 === "string" && var1.length;
                return 1;
              }
            }
            """;

        const string numberFalse =
            "Type 'number | false' is not assignable to type 'number'.\n  Type 'boolean' is not assignable to type 'number'.";
        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (5, 5, 2322, numberFalse),
                (7, 5, 2322, numberFalse),
                (7, 18, 2454, "Variable 'var2' is used before being assigned."),
                (11, 5, 2322, numberFalse),
                (12, 5, 2322, numberFalse),
                (15, 5, 2322, numberFalse),
            },
            diagnostics);
    }

    [Fact]
    public void AccessorSettersUsePairedGetterTypesAndReportImplicitAny()
    {
        const string paired = """
            class C {
              get x(): number { return 1; }
              set x(v) { const s: string = v; }
            }
            """;

        Assert.Equal(
            new[]
            {
                (3, 20, 2322, "Type 'number' is not assignable to type 'string'."),
            },
            CompileCheck(paired));

        const string setterOnly = """
            class C {
              set x(v) {}
            }
            """;

        Assert.Equal(
            new[]
            {
                (2, 7, 7032, "Property 'x' implicitly has type 'any', because its set accessor lacks a parameter type annotation."),
                (2, 9, 7006, "Parameter 'v' implicitly has an 'any' type."),
            },
            CompileCheck(setterOnly));
    }

    [Fact]
    public void UnreachableConditionalBranchSkipsUsedBeforeAssigned()
    {
        const string source = """
            class Base { foo: string = ""; }
            class Derived extends Base { bar: string = ""; }
            class Derived2 extends Base { baz: string = ""; }
            var derived: Derived;
            var derived2: Derived2;
            var r9 = true ? derived : derived2;
            """;

        Assert.Equal(
            new[]
            {
                (6, 17, 2454, "Variable 'derived' is used before being assigned."),
            },
            CompileCheck(source));
    }

    [Fact]
    public void EvolvingAnyAssignmentsNarrowInsideFunctions()
    {
        const string source = """
            function evolve(c: boolean) {
              let x;
              x = "a";
              const n: number = x;
              let y;
              if (c) { y = "a"; } else { y = 1; }
              const m: number = y;
              let z: any;
              z = "a";
              const ok: number = z;
            }
            """;

        Assert.Equal(
            new[]
            {
                (4, 9, 2322, "Type 'string' is not assignable to type 'number'."),
                (7, 9, 2322, "Type 'string | number' is not assignable to type 'number'.\n  Type 'string' is not assignable to type 'number'."),
            },
            CompileCheck(source));
    }

    [Fact]
    public void BooleanTruthinessNarrowsLiteralsAndLogicalAndPreservesFalse()
    {
        const string source = """
            declare let b: boolean;
            declare let t: string;
            declare let s: string;
            if (b) { const yes: true = b; } else { const no: false = b; }
            s = b && t;
            """;

        Assert.Equal(
            new[]
            {
                (5, 1, 2322, "Type 'string | false' is not assignable to type 'string'.\n  Type 'boolean' is not assignable to type 'string'."),
            },
            CompileCheck(source));
    }

    [Fact]
    public void TopLevelConditionReadsReportUsedBeforeAssignedWhenReachable()
    {
        const string source = """
            interface C1 { (): C1; prototype: C1; p1: string; }
            var c1: C1;
            if (false && c1 instanceof c1) {}
            if (false || c1 instanceof c1) {}
            """;

        Assert.Equal(
            new[]
            {
                (4, 14, 2454, "Variable 'c1' is used before being assigned."),
                (4, 28, 2454, "Variable 'c1' is used before being assigned."),
            },
            CompileCheck(source));
    }

    [Fact]
    public void CapturedOuterNamedBindingInMethodConditionIsNotReportedUnassigned()
    {
        const string source = """
            class C {}
            let cached: C;
            class Holder {
              get(): C {
                if (!cached) cached = new C();
                return cached;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-flow-boolean-literal-wave", Guid.NewGuid().ToString("N"));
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
}

