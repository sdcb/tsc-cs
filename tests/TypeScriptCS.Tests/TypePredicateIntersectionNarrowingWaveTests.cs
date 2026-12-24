using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypePredicateIntersectionNarrowingWaveTests
{
    [Fact]
    public void IntersectsNestedTokenAndTransformDescriptors()
    {
        const string source = """
            export interface TokenDescriptor {
              token: InjectionToken<any>;
              multiple: boolean;
              isOptional?: boolean;
            }
            export interface TransformDescriptor {
              token: InjectionToken<any>;
              transform: InjectionToken<any>;
              transformArgs: any[];
            }
            type InjectionToken<T = any> = (new (...args: any[]) => T) | string | symbol;
            type ParamInfo = TokenDescriptor | InjectionToken<any>;
            declare function isTokenDescriptor(x: any): x is TokenDescriptor;
            declare function isTransformDescriptor(x: any): x is TransformDescriptor;
            function f(param: ParamInfo) {
              if (isTokenDescriptor(param)) {
                if (isTransformDescriptor(param)) {
                  return param.multiple ? param.transform : param.isOptional;
                } else {
                  return param.multiple ? param.token : param.isOptional;
                }
              } else if (isTransformDescriptor(param)) {
                return param.transformArgs;
              }
              return param;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void IntersectsUnrelatedObjectPredicateAndKeepsFalseBranch()
    {
        const string source = """
            interface A { a: number }
            interface B { b: string }
            declare function isB(x: unknown): x is B;
            function f(x: A) {
              if (isB(x)) {
                x.a;
                x.b;
              } else {
                x.b;
              }
            }
            """;

        Assert.Equal(
            [(9, 2339, "Property 'b' does not exist on type 'A'.")],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)));
    }

    [Fact]
    public void FallsBackToIntersectionForUnionAndUnrelatedPredicate()
    {
        const string source = """
            interface A { a: number }
            interface B { b: string }
            interface C { c: boolean }
            declare function isC(x: unknown): x is C;
            function f(x: A | B) {
              if (isC(x)) {
                x.a;
                x.b;
                x.c;
              } else {
                x.nope;
              }
            }
            """;

        Assert.Equal(
            [(7, 2339), (8, 2339), (11, 2339)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void PreservesMoreSpecificUnionMemberWhenPredicateNamesBaseInterface()
    {
        const string source = """
            interface Configuration {}
            interface Base { configuration: Configuration }
            interface ParsedBase { configuration: Configuration; parsed: true }
            interface Builder extends Base { packageName?: string }
            interface Parsed extends ParsedBase { packageNameExcerpt?: string }
            declare function isParsed(parameters: Base | ParsedBase): parameters is ParsedBase;
            function f(parameters: Builder | Parsed) {
              if (isParsed(parameters)) {
                parameters.packageNameExcerpt;
                parameters.packageName;
                parameters.parsed;
              } else {
                parameters.packageName;
                parameters.packageNameExcerpt;
              }
            }
            """;

        Assert.Equal(
            [
                (10, 2339, "Property 'packageName' does not exist on type 'Parsed'."),
                (14, 2339, "Property 'packageNameExcerpt' does not exist on type 'Builder'."),
            ],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)));
    }

    [Fact]
    public void KeepsMoreSpecificExistingSubtypeWhenPredicateMatchesBase()
    {
        const string source = """
            interface Base { id: string }
            interface Sub extends Base { extra: number }
            declare function isBase(x: unknown): x is Base;
            function f(x: Sub) {
              if (isBase(x)) {
                x.extra;
              } else {
                x.id;
              }
            }
            """;

        Assert.Equal(
            [(8, 2339, "Property 'id' does not exist on type 'never'.")],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)));
    }

    [Fact]
    public void ReportsIncompatiblePredicateCallsAndBranches()
    {
        const string source = """
            declare function isNumber(x: unknown): x is number;
            declare function isString(x: string): x is string;
            function f(x: string) {
              if (isNumber(x)) {
                x.missing;
              } else {
                x.missing;
              }
            }
            declare const n: number;
            isString(n);
            """;

        Assert.Equal(
            [
                (5, 2339, "Property 'missing' does not exist on type 'never'."),
                (7, 2339, "Property 'missing' does not exist on type 'string'."),
                (11, 2345, "Argument of type 'number' is not assignable to parameter of type 'string'."),
            ],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)));
    }

    [Fact]
    public void PreservesIntrinsicAnyUnknownAndNeverSemantics()
    {
        const string source = """
            interface A { a: number }
            declare function isA(x: unknown): x is A;
            function fromAny(x: any) {
              if (isA(x)) {
                x.a;
                x.nope;
              } else {
                x.nope;
              }
            }
            function fromUnionAny(x: any | string) {
              if (isA(x)) {
                x.nope;
              } else {
                x.nope;
              }
            }
            function fromUnknown(x: unknown) {
              if (isA(x)) {
                x.a;
              } else {
                const wrongA: A = x;
                const badNever: never = x;
              }
            }
            function fromNever(x: never) {
              if (isA(x)) {
                x.a;
              } else {
                x.a;
              }
            }
            """;

        Assert.Equal(
            [(6, 2339), (13, 2339), (22, 2322), (23, 2322), (28, 2339), (30, 2339)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void NarrowsGenericTypeParameterUnionConstraintAndExclusivity()
    {
        const string source = """
            interface A { a: number }
            interface B { b: string }
            interface C { c: boolean }
            declare function isA(x: unknown): x is A;
            declare function isC(x: unknown): x is C;
            function nested<T extends A | B>(x: T) {
              if (isC(x)) {
                x.c;
                x.a;
                x.nope;
              } else {
                x.nope;
              }
            }
            function exclusive<T extends A | B>(x: T) {
              if (isA(x)) {
                x.a;
              } else {
                x.b;
                x.a;
              }
            }
            """;

        Assert.Equal(
            [(9, 2339), (10, 2339), (12, 2339), (20, 2339)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void RetainsOuterTypeParameterIdentityWhenNegatingPredicate()
    {
        const string source = """
            interface Box<T> { item: T }
            declare function isBox(x: unknown): x is Box<unknown>;
            declare function unbox<T>(x: Box<T>): T;
            function negated<T extends Box<T> | undefined>(x: T) {
              if (!isBox(x)) {
                unbox(x);
              }
            }
            function asserted<T extends Box<T> | undefined>(x: T) {
              if (isBox(x)) {
                unbox(x);
              }
            }
            """;

        Assert.Equal(
            [(6, 2345, "Argument of type 'undefined' is not assignable to parameter of type 'Box<T>'.")],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-type-predicate-intersection", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var file = result.Files.First(static candidate => candidate.Source.FilePath.EndsWith("index.ts", StringComparison.Ordinal));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

}
