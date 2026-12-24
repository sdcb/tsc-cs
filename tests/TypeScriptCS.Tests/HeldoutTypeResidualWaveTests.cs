using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

/// <summary>
/// Regression coverage for the held-out v2 type-system residual gaps: mapped alias display
/// names survive Readonly/Partial materialization, readonly property writes emit TS2540
/// without poisoning assignment flow, and generic mapped indexed accesses participate in
/// inference with element-level array literal elaboration.
/// </summary>
public sealed class HeldoutTypeResidualWaveTests
{
    [Fact]
    public void MappedTypes5ReadonlyRelationDiagnosticsMatchOracle()
    {
        const string source = """
function f<T>(p: Partial<T>, r: Readonly<T>, pr: Partial<Readonly<T>>, rp: Readonly<Partial<T>>) {
    let a1: Partial<T> = p;
    let a2: Partial<T> = r;
    let a3: Partial<T> = pr;
    let a4: Partial<T> = rp;
    let b1: Readonly<T> = p;  // Error
    let b2: Readonly<T> = r;
    let b3: Readonly<T> = pr;  // Error
    let b4: Readonly<T> = rp;  // Error
    let c1: Partial<Readonly<T>> = p;
    let c2: Partial<Readonly<T>> = r;
    let c3: Partial<Readonly<T>> = pr;
    let c4: Partial<Readonly<T>> = rp;
    let d1: Readonly<Partial<T>> = p;
    let d2: Readonly<Partial<T>> = r;
    let d3: Readonly<Partial<T>> = pr;
    let d4: Readonly<Partial<T>> = rp;
}

// Repro from #17682

type State = {
    [key: string]: string | boolean | number | null;
};

type Args1<T extends State> = {
    readonly previous: Readonly<Partial<T>>;
    readonly current: Readonly<Partial<T>>;
};

type Args2<T extends State> = {
    readonly previous: Partial<Readonly<T>>;
    readonly current: Partial<Readonly<T>>;
};

function doit<T extends State>() {
    let previous: Partial<T> = Object.create(null);
    let current: Partial<T> = Object.create(null);
    let args1: Args1<T> = { previous, current };
    let args2: Args2<T> = { previous, current };
}

type State2 = { foo: number, bar: string };

type Args3 = {
    readonly previous: Readonly<Partial<State2>>;
    readonly current: Readonly<Partial<State2>>;
};

type Args4 = {
    readonly previous: Partial<Readonly<State2>>;
    readonly current: Partial<Readonly<State2>>;
};

function doit2() {
    let previous: Partial<State2> = Object.create(null);
    let current: Partial<State2> = Object.create(null);
    let args1: Args3 = { previous, current };
    let args2: Args4 = { previous, current };
}

""";

        Assert.Equal(
            [
                (6, 9, 2322, "Type 'Partial<T>' is not assignable to type 'Readonly<T>'."),
                (8, 9, 2322, "Type 'Partial<Readonly<T>>' is not assignable to type 'Readonly<T>'."),
                (9, 9, 2322, "Type 'Readonly<Partial<T>>' is not assignable to type 'Readonly<T>'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ReadonlyPropertyWritesReportTs2540()
    {
        const string source = """
type Bar = { a: number; readonly b: number; };
declare let x3: Bar;
x3.a = 1;
x3.b = 1;
declare let x4: Readonly<Bar>;
x4.a = 1;
x4.b = 1;
type Readwrite<T> = { -readonly [P in keyof T]: T[P] };
declare let x5: Readwrite<Bar>;
x5.a = 1;
x5.b = 1;
""";

        Assert.Equal(
            [
                (4, 4, 2540, "Cannot assign to 'b' because it is a read-only property."),
                (6, 4, 2540, "Cannot assign to 'a' because it is a read-only property."),
                (7, 4, 2540, "Cannot assign to 'b' because it is a read-only property."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void FailedMappedAssignmentsDoNotNarrowFlow()
    {
        const string source = """
function f1<T>(x: Required<T>, y: T, z: Partial<T>) {
    x = z;
    y = x;
    y = y;
    y = z;
    let a: Required<T> = x;
}
""";

        Assert.Equal(
            [
                (2, 5, 2322, "Type 'Partial<T>' is not assignable to type 'Required<T>'."),
                (
                    5,
                    5,
                    2322,
                    """
Type 'Partial<T>' is not assignable to type 'T'.
  'T' could be instantiated with an arbitrary type which could be unrelated to 'Partial<T>'.
"""
                ),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void MappedTypes6DiagnosticsMatchOracle()
    {
        const string source = """
type T00<T> = { [P in keyof T]: T[P] };
type T01<T> = { [P in keyof T]?: T[P] };
type T02<T> = { [P in keyof T]+?: T[P] };
type T03<T> = { [P in keyof T]-?: T[P] };

type T04<T> = { readonly [P in keyof T]: T[P] };
type T05<T> = { readonly [P in keyof T]?: T[P] };
type T06<T> = { readonly [P in keyof T]+?: T[P] };
type T07<T> = { readonly [P in keyof T]-?: T[P] };

type T08<T> = { +readonly [P in keyof T]: T[P] };
type T09<T> = { +readonly [P in keyof T]?: T[P] };
type T10<T> = { +readonly [P in keyof T]+?: T[P] };
type T11<T> = { +readonly [P in keyof T]-?: T[P] };

type T12<T> = { -readonly [P in keyof T]: T[P] };
type T13<T> = { -readonly [P in keyof T]?: T[P] };
type T14<T> = { -readonly [P in keyof T]+?: T[P] };
type T15<T> = { -readonly [P in keyof T]-?: T[P] };

function f1<T>(x: Required<T>, y: T, z: Partial<T>) {
    x = x;
    x = y;  // Error
    x = z;  // Error
    y = x;
    y = y;
    y = z;  // Error
    z = x;
    z = y;
    z = z;
}

type Denullified<T> = { [P in keyof T]-?: NonNullable<T[P]> };

function f2<T>(w: Denullified<T>, x: Required<T>, y: T, z: Partial<T>) {
    w = w;
    w = x;  // Error
    w = y;  // Error
    w = z;  // Error
    x = w;
    x = x;
    x = y;  // Error
    x = z;  // Error
    y = w;
    y = x;
    y = y;
    y = z;  // Error
    z = w;
    z = x;
    z = y;
    z = z;
}


function f3<T>(w: Denullified<T>, x: Required<T>, y: T, z: Partial<T>) {
    w = {};  // Error
    x = {};  // Error
    y = {};  // Error
    z = {};
}

type Readwrite<T> = {
    -readonly [P in keyof T]: T[P];
}

function f10<T>(x: Readonly<T>, y: T, z: Readwrite<T>) {
    x = x;
    x = y;
    x = z;
    y = x;
    y = y;
    y = z;
    z = x;
    z = y;
    z = z;
}

type Foo = {
    a: number;
    b: number | undefined;
    c?: number;
    d?: number | undefined;
}

declare let x1: Foo;

x1.a;  // number
x1.b;  // number | undefined
x1.c;  // number | undefined
x1.d;  // number | undefined

x1 = { a: 1 };  // Error
x1 = { a: 1, b: 1 };
x1 = { a: 1, b: 1, c: 1 };
x1 = { a: 1, b: 1, c: 1, d: 1 };

declare let x2: Required<Foo>;

x1.a;  // number
x1.b;  // number | undefined
x1.c;  // number
x1.d;  // number

x2 = { a: 1 };  // Error
x2 = { a: 1, b: 1 };  // Error
x2 = { a: 1, b: 1, c: 1 };  // Error
x2 = { a: 1, b: 1, c: 1, d: 1 };

type Bar = {
    a: number;
    readonly b: number;
}

declare let x3: Bar;
x3.a = 1;
x3.b = 1;  // Error

declare let x4: Readonly<Bar>;
x4.a = 1;  // Error
x4.b = 1;  // Error

declare let x5: Readwrite<Bar>;
x5.a = 1;
x5.b = 1;

""";

        Assert.Equal(
            [
                (23, 5, 2322, "Type 'T' is not assignable to type 'Required<T>'."),
                (24, 5, 2322, "Type 'Partial<T>' is not assignable to type 'Required<T>'."),
                (
                    27,
                    5,
                    2322,
                    """
Type 'Partial<T>' is not assignable to type 'T'.
  'T' could be instantiated with an arbitrary type which could be unrelated to 'Partial<T>'.
"""
                ),
                (
                    37,
                    5,
                    2322,
                    """
Type 'Required<T>' is not assignable to type 'Denullified<T>'.
  Type 'T[P]' is not assignable to type 'NonNullable<T[P]>'.
    Type 'T[keyof T]' is not assignable to type 'NonNullable<T[P]>'.
      Type 'T[string] | T[number] | T[symbol]' is not assignable to type 'NonNullable<T[P]>'.
        Type 'T[string]' is not assignable to type 'NonNullable<T[P]>'.
          Type 'T[string]' is not assignable to type 'T[P]'.
            Type 'string' is not assignable to type 'P'.
              'string' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                Type 'T[keyof T]' is not assignable to type 'T[P]'.
                  Type 'keyof T' is not assignable to type 'P'.
                    'keyof T' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                      Type 'string | number | symbol' is not assignable to type 'P'.
                        'string | number | symbol' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                          Type 'string' is not assignable to type 'P'.
                            'string' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                              Type 'T[P]' is not assignable to type '{}'.
                                Type 'T[keyof T]' is not assignable to type '{}'.
                                  Type 'T[string] | T[number] | T[symbol]' is not assignable to type '{}'.
                                    Type 'T[string]' is not assignable to type '{}'.
"""
                ),
                (38, 5, 2322, "Type 'T' is not assignable to type 'Denullified<T>'."),
                (39, 5, 2322, "Type 'Partial<T>' is not assignable to type 'Denullified<T>'."),
                (42, 5, 2322, "Type 'T' is not assignable to type 'Required<T>'."),
                (43, 5, 2322, "Type 'Partial<T>' is not assignable to type 'Required<T>'."),
                (
                    47,
                    5,
                    2322,
                    """
Type 'Partial<T>' is not assignable to type 'T'.
  'T' could be instantiated with an arbitrary type which could be unrelated to 'Partial<T>'.
"""
                ),
                (56, 5, 2322, "Type '{}' is not assignable to type 'Denullified<T>'."),
                (57, 5, 2322, "Type '{}' is not assignable to type 'Required<T>'."),
                (
                    58,
                    5,
                    2322,
                    """
Type '{}' is not assignable to type 'T'.
  'T' could be instantiated with an arbitrary type which could be unrelated to '{}'.
"""
                ),
                (92, 1, 2741, "Property 'b' is missing in type '{ a: number; }' but required in type 'Foo'."),
                (104, 1, 2739, "Type '{ a: number; }' is missing the following properties from type 'Required<Foo>': b, c, d"),
                (105, 1, 2739, "Type '{ a: number; b: number; }' is missing the following properties from type 'Required<Foo>': c, d"),
                (106, 1, 2741, "Property 'd' is missing in type '{ a: number; b: number; c: number; }' but required in type 'Required<Foo>'."),
                (116, 4, 2540, "Cannot assign to 'b' because it is a read-only property."),
                (119, 4, 2540, "Cannot assign to 'a' because it is a read-only property."),
                (120, 4, 2540, "Cannot assign to 'b' because it is a read-only property."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void InferenceShouldFailOnEvolvingArraysDiagnosticsMatchOracle()
    {
        const string source = """
// repro from https://github.com/Microsoft/TypeScript/issues/25675
// The type of `arg` blocks inference but simplifies to T.
function logLength<T extends string, U extends string>(arg: { [K in U]: T }[U]): T {
    console.log(arg.length);
    return arg;
}
logLength(42);  // error
let z;
z = logLength(42);  // no error; T is inferred as `any`

function logFirstLength<T extends string[], U extends string>(arg: { [K in U]: T }[U]): T {
    console.log(arg[0].length);
    return arg;
}
logFirstLength([42]);  // error
let zz = [];
zz.push(logLength(42));  // no error; T is inferred as `any`
zz = logFirstLength([42]);  // no error; T is inferred as `any[]`
""";

        Assert.Equal(
            [
                (7, 11, 2345, "Argument of type 'number' is not assignable to parameter of type 'string'."),
                (9, 15, 2345, "Argument of type 'number' is not assignable to parameter of type 'string'."),
                (15, 17, 2322, "Type 'number' is not assignable to type 'string'."),
                (17, 19, 2345, "Argument of type 'number' is not assignable to parameter of type 'string'."),
                (18, 22, 2322, "Type 'number' is not assignable to type 'string'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ArrayLiteralArgumentMismatchElaboratesAtElementLevel()
    {
        const string source = """
declare function f(values: string[]): void;
f([42]);
""";

        Assert.Equal(
            [
                (2, 4, 2322, "Type 'number' is not assignable to type 'string'."),
            ],
            CompileCheck(source));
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

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-type-residual", Guid.NewGuid().ToString("N"));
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
