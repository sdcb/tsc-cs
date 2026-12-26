using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class MapperInstantiationWave11Tests
{
    [Fact]
    public void MapperSubstitutionPreservesIdentityForClonedTypeParameters()
    {
        var source = new TypeParameterType("T");
        var clone = source.WithConstraint(PrimitiveType.Object);
        var mapper = TypeMapper.Simple(source, PrimitiveType.String);

        Assert.Same(PrimitiveType.String, TypeRelations.Substitute(clone, mapper));
        var substituted = Assert.IsType<ArrayType>(TypeRelations.Substitute(new ArrayType(clone), mapper));
        Assert.Same(PrimitiveType.String, substituted.ElementType);
    }

    [Fact]
    public void MapperSubstitutionEvaluatesBareDeferredTargetsOnce()
    {
        var source = new TypeParameterType("T");
        var clone = source.WithConstraint(PrimitiveType.Object);
        var exactCalls = 0;
        var identityMapper = TypeMapper.Deferred([source], [() =>
        {
            exactCalls++;
            return source;
        }]);

        Assert.Same(source, TypeRelations.Substitute(source, identityMapper));
        Assert.Equal(1, exactCalls);

        var cloneCalls = 0;
        var cloneMapper = TypeMapper.Deferred([source], [() =>
        {
            cloneCalls++;
            return PrimitiveType.String;
        }]);
        Assert.Same(PrimitiveType.String, TypeRelations.Substitute(clone, cloneMapper));
        Assert.Equal(1, cloneCalls);
    }

    [Fact]
    public void CompositeAndDeferredMappersInstantiateMappedAndIndexedAccessAliases()
    {
        const string source = """
            type Box<T> = { value: T };
            type Project<T> = { [K in keyof T]: Box<T[K]> };
            type At<T extends { a: unknown }> = T["a"];
            type ExpectedProject = { a: Box<string>; b: Box<number> };
            type WrongProject = { a: Box<number>; b: Box<number> };
            """;

        var model = ParseAndCheck(source);
        var project = Assert.IsType<TypeAliasSymbol>(model.Types["Project"]);
        var at = Assert.IsType<TypeAliasSymbol>(model.Types["At"]);
        var expected = GetAliasType(model, "ExpectedProject");
        var wrong = GetAliasType(model, "WrongProject");
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var deferredCalls = 0;

        var first = TypeMapper.Deferred([t], [() =>
        {
            deferredCalls++;
            return new ObjectType(null, () =>
            [
                new TsProperty("a", u, false, false),
                new TsProperty("b", PrimitiveType.Number, false, false),
            ]);
        }]);
        var second = TypeMapper.Simple(u, PrimitiveType.String);
        var composite = TypeMapper.Composite(first, second);

        var substitutedProject = TypeRelations.Substitute(project.Instantiate([t]), composite);
        Assert.True(deferredCalls > 0);
        Assert.True(TypeRelations.AreEqual(substitutedProject, expected));
        Assert.False(TypeRelations.AreEqual(substitutedProject, wrong));

        var substitutedAccess = TypeRelations.Substitute(at.Instantiate([t]), composite);
        Assert.True(TypeRelations.AreEqual(substitutedAccess, PrimitiveType.String));
    }

    [Fact]
    public void ConditionalDistributionAndInferBranchesInstantiateThroughMappers()
    {
        const string source = """
            interface Box<T> { value: T }
            type Match<T> = T extends string ? { kind: "s"; value: T } : { kind: "n" };
            type ExpectedMatch = { kind: "s"; value: string } | { kind: "n" };
            type Unwrap<T> = T extends Box<infer U> ? Box<U> : never;
            type ExpectedUnwrap = Box<number>;
            """;

        var model = ParseAndCheck(source);
        var match = Assert.IsType<TypeAliasSymbol>(model.Types["Match"]);
        var unwrap = Assert.IsType<TypeAliasSymbol>(model.Types["Unwrap"]);
        var expectedMatch = GetAliasType(model, "ExpectedMatch");
        var expectedUnwrap = GetAliasType(model, "ExpectedUnwrap");
        var t = new TypeParameterType("T");
        var deferredCalls = 0;
        var unionMapper = TypeMapper.Deferred([t], [() =>
        {
            deferredCalls++;
            return new UnionType([PrimitiveType.String, PrimitiveType.Number]);
        }]);

        var matchType = match.Instantiate([t]);
        var distributed = TypeRelations.Substitute(matchType, unionMapper);
        Assert.True(deferredCalls > 0);
        Assert.True(TypeRelations.AreEqual(distributed, expectedMatch));

        var unwrapped = TypeRelations.Substitute(unwrap.Instantiate([t]), TypeMapper.Simple(t, expectedUnwrap));
        Assert.True(TypeRelations.AreEqual(unwrapped, expectedUnwrap));
    }

    [Fact]
    public void RecursiveAliasArgumentsSubstituteThroughDeferredMapper()
    {
        const string source = "type Chain<T> = T | Chain<T[]>;";

        var model = ParseAndCheck(source);
        var chain = Assert.IsType<TypeAliasSymbol>(model.Types["Chain"]);
        var t = new TypeParameterType("T");
        var calls = 0;
        var mapper = TypeMapper.Deferred([t], [() =>
        {
            calls++;
            return PrimitiveType.String;
        }]);

        var before = chain.Instantiate([t]);
        var substituted = TypeRelations.Substitute(before, mapper);

        Assert.True(calls > 0);
        var union = Assert.IsType<UnionType>(substituted);
        Assert.Same(PrimitiveType.String, Assert.Single(union.Types, static member => member is PrimitiveType));
        Assert.Contains(
            union.Types,
            static member => member.GetType().Name == "TypeAliasReference" && member.DisplayName == "Chain<string[]>");
    }

    [Fact]
    public void UnmatchedInferPlaceholdersUseBackreferenceDefaults()
    {
        const string source = "type Pair<T> = T extends { a: infer A; b?: infer B } ? [A, B] : never;";

        var model = ParseAndCheck(source);
        var pair = Assert.IsType<TypeAliasSymbol>(model.Types["Pair"]);
        var input = new ObjectType(null, () => [new TsProperty("a", PrimitiveType.String, false, false)]);

        var resolved = pair.Instantiate([input]);

        Assert.True(TypeRelations.AreEqual(resolved, new TupleType([PrimitiveType.String, PrimitiveType.Unknown])));
    }

    [Fact]
    public void CompilerSemanticsRemainUnchangedAcrossMappedConditionalAndInferredTypes()
    {
        const string source = """
            interface Box<T> { value: T }
            type Project<T> = { [K in keyof T]: Box<T[K]> };
            type Match<T> = T extends string ? { kind: "s"; value: T } : { kind: "n" };
            type Unwrap<T> = T extends Box<infer U> ? U : never;
            type Json<T> = T | Json<T>[];

            interface Source { a: string; b: number }
            declare const projected: Project<Source>;
            const a: Box<string> = projected.a;
            const b: Box<number> = projected.b;
            const wrongA: Box<number> = projected.a;

            declare const matched: Match<string | number>;
            const wrongKind: "s" = matched.kind;

            declare const unwrapped: Unwrap<Box<boolean>>;
            const boolValue: boolean = unwrapped;
            const wrongValue: string = unwrapped;

            declare const json: Json<string>;
            const jsonValue: string | Json<string>[] = json;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type 'Box<string>' is not assignable to type 'Box<number>'.", diagnostics[0].Message);
        Assert.Contains("not assignable to type '\"s\"'", diagnostics[1].Message);
        Assert.Contains("Type 'boolean' is not assignable to type 'string'.", diagnostics[2].Message);
    }

    private static SemanticModel ParseAndCheck(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        var model = new Checker(file, diagnostics).Check();
        Assert.Empty(model.Diagnostics.Diagnostics);
        return model;
    }

    private static TsType GetAliasType(SemanticModel model, string name) =>
        Assert.IsType<TypeAliasSymbol>(model.Types[name]).Instantiate([]);

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapper-instantiation-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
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
