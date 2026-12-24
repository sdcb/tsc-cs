using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class ThisSubstitutionCacheRegressionTests
{
    [Fact]
    public void BindsThisAcrossOverloadedCallAndConstructSignatures()
    {
        const string source = """
            interface SelfCallable {
              (x: string): this;
              (x: number): this;
            }
            interface TargetCallable {
              (x: string): SelfCallable;
              (x: number): SelfCallable;
            }
            declare const callable: SelfCallable;
            const okCallable: TargetCallable = callable;

            interface SelfConstructable {
              new (x: string): this;
              new (x: number): this;
            }
            interface TargetConstructable {
              new (x: string): SelfConstructable;
              new (x: number): SelfConstructable;
            }
            declare const constructable: SelfConstructable;
            const okConstructable: TargetConstructable = constructable;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void BindsThisThroughDeferredConditionalAndMappedSignatures()
    {
        const string source = """
            type Select<T> = T extends { tag: string } ? { value: T } : { value: never };
            type Mirror<T> = { [K in keyof T]: T[K] };
            interface DeferredSource {
              tag: string;
              getSelected(): Select<this>;
              getMapped(): Mirror<this>;
            }
            interface DeferredTarget {
              tag: string;
              getSelected(): { value: DeferredSource };
              getMapped(): Mirror<DeferredSource>;
            }
            declare const deferred: DeferredSource;
            const okDeferred: DeferredTarget = deferred;
            const badDeferred: {
              tag: string;
              getSelected(): { value: never };
              getMapped(): Mirror<DeferredSource>;
            } = deferred;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((19, 2322), diagnostic);
    }

    [Fact]
    public void PreservesIndexedAccessBoundaryDuringRelation()
    {
        const string source = """
            interface TypeLambda {
              readonly Target: string;
              readonly Out1: string;
            }
            interface Box<A> {
              readonly value: A;
            }
            interface EitherTypeLambda extends TypeLambda {
              readonly type: Box<this["Out1"]>;
            }
            interface LiteralConcrete {
              readonly Target: string;
              readonly Out1: "x";
              readonly type: Box<"x">;
            }
            declare const literal: LiteralConcrete;
            const asLambda: EitherTypeLambda = literal;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DoesNotReuseThisBindingAcrossMutableGraphChanges()
    {
        var signatures = new List<FunctionType>
        {
            new([], PrimitiveType.String),
        };
        var owner = new ObjectType("MutableCallable", callSignatures: signatures);
        var target = new ObjectType(
            "MutableCallableTarget",
            callSignatures: [new FunctionType([], owner)]);

        Assert.False(TypeRelations.IsAssignableTo(owner, target));

        signatures[0] = new FunctionType([], owner);

        Assert.True(TypeRelations.IsAssignableTo(owner, target));
    }

    private static (int Line, int Code)[] CompileCheck(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-this-substitution",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "esnext",
                    ["module"] = "esnext",
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["skipLibCheck"] = true,
                },
                ["files"] = new[] { "index.ts" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, diagnostic.Code);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

