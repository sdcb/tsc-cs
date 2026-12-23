using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class OverloadRelationWave12Tests
{
    [Fact]
    public void AcceptsSingleAnyFunctionForOverloadedTarget()
    {
        const string source = """
            type Overloaded = { (x: string): number; (x: number): string };
            declare const singleAny: (x: any) => any;
            export const good: Overloaded = singleAny;
            """;

        Assert.Empty(CompileCheck(source));

        var target = OverloadedCallTarget();
        var sourceFunction = Function(PrimitiveType.Any, PrimitiveType.Any);
        Assert.True(TypeRelations.IsAssignableTo(sourceFunction, target));
    }

    [Fact]
    public void RejectsSingleSignatureObjectForOverloadedTarget()
    {
        const string source = """
            type Overloaded = { (x: string): number; (x: number): string };
            declare const singleSignatureObject: { (x: string): number };
            export const badObject: Overloaded = singleSignatureObject;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type '(x: string) => number' is not assignable to type '(x: number) => string'.", diagnostic.Message);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostic.Message);

        var target = OverloadedCallTarget();
        var singleObject = new ObjectType(
            null,
            callSignatures: [Function(PrimitiveType.String, PrimitiveType.Number)]);
        Assert.False(TypeRelations.IsAssignableTo(singleObject, target));

        var singleConstructObject = new ObjectType(
            null,
            constructSignatures: [Constructor(PrimitiveType.String, PrimitiveType.Number)]);
        Assert.False(TypeRelations.IsAssignableTo(singleConstructObject, OverloadedConstructTarget()));
        Assert.False(TypeRelations.IsAssignableTo(
            singleConstructObject,
            new ObjectType(
                "SingleConstruct",
                constructSignatures: [Constructor(PrimitiveType.Number, PrimitiveType.String)])));
    }

    [Fact]
    public void AcceptsGenuinelyOverloadedSourceObject()
    {
        const string source = """
            type Overloaded = { (x: string): number; (x: number): string };
            declare const overloadedSource: { (x: string): number; (x: number): string };
            export const goodSource: Overloaded = overloadedSource;
            """;

        Assert.Empty(CompileCheck(source));

        var target = OverloadedCallTarget();
        var sourceObject = new ObjectType(
            null,
            callSignatures:
            [
                Function(PrimitiveType.String, PrimitiveType.Number),
                Function(PrimitiveType.Number, PrimitiveType.String),
            ]);
        Assert.True(TypeRelations.IsAssignableTo(sourceObject, target));

        var constructSourceObject = new ObjectType(
            null,
            constructSignatures:
            [
                Constructor(PrimitiveType.String, PrimitiveType.Number),
                Constructor(PrimitiveType.Number, PrimitiveType.String),
            ]);
        Assert.True(TypeRelations.IsAssignableTo(constructSourceObject, OverloadedConstructTarget()));
    }

    [Fact]
    public void IntersectionSourceRequiresMatchForEveryTargetOverload()
    {
        const string source = """
            type Overloaded = { (x: string): number; (x: number): string };
            declare const both: ((x: string) => number) & ((x: number) => string);
            export const good: Overloaded = both;
            declare const onlyOne: ((x: string) => number) & { readonly tag: "partial" };
            export const bad: Overloaded = onlyOne;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type '(x: string) => number' is not assignable to type '(x: number) => string'.", diagnostic.Message);

        var target = OverloadedCallTarget();
        var both = new IntersectionType(
            [
                Function(PrimitiveType.String, PrimitiveType.Number),
                Function(PrimitiveType.Number, PrimitiveType.String),
            ]);
        var onlyOne = new IntersectionType(
            [
                Function(PrimitiveType.String, PrimitiveType.Number),
                new ObjectType("Tagged", () => [new TsProperty("tag", PrimitiveType.String, false, false)]),
            ]);
        Assert.True(TypeRelations.IsAssignableTo(both, target));
        Assert.False(TypeRelations.IsAssignableTo(onlyOne, target));

        var constructTarget = OverloadedConstructTarget();
        var bothConstruct = new IntersectionType(
            [
                Constructor(PrimitiveType.String, PrimitiveType.Number),
                Constructor(PrimitiveType.Number, PrimitiveType.String),
            ]);
        var onlyOneConstruct = new IntersectionType(
            [
                Constructor(PrimitiveType.String, PrimitiveType.Number),
                new ObjectType("Tagged", () => [new TsProperty("tag", PrimitiveType.String, false, false)]),
            ]);
        Assert.True(TypeRelations.IsAssignableTo(bothConstruct, constructTarget));
        Assert.False(TypeRelations.IsAssignableTo(onlyOneConstruct, constructTarget));
    }

    [Fact]
    public void ComparableRelationRequiresMatchForEveryTargetOverload()
    {
        var sourceCall = Function(PrimitiveType.String, PrimitiveType.Number);
        var targetCall = new ObjectType(
            "OverloadedCall",
            callSignatures:
            [
                Function(PrimitiveType.Boolean, PrimitiveType.Void),
                Function(PrimitiveType.Number, PrimitiveType.String),
            ]);
        Assert.False(TypeRelations.AreComparable(sourceCall, targetCall));

        var sourceConstruct = new ConstructorType(
            [new ParameterType("x", PrimitiveType.String, false, false)],
            PrimitiveType.Number);
        var targetConstruct = new ObjectType(
            "OverloadedConstruct",
            constructSignatures:
            [
                new ConstructorType([new ParameterType("x", PrimitiveType.Boolean, false, false)], PrimitiveType.Void),
                new ConstructorType([new ParameterType("x", PrimitiveType.Number, false, false)], PrimitiveType.String),
            ]);
        Assert.False(TypeRelations.AreComparable(sourceConstruct, targetConstruct));
    }

    [Fact]
    public void PreservesReceiverThisBindingForCallableObjectSignatures()
    {
        const string source = """
            interface CallSource { (): this; }
            interface CallTarget { (): CallSource; }
            declare const callSource: CallSource;
            export const goodCall: CallTarget = callSource;

            interface ReverseCallSource { (): ReverseCallSource; }
            interface ReverseCallTarget { (): this; }
            declare const reverseCallSource: ReverseCallSource;
            export const goodReverseCall: ReverseCallTarget = reverseCallSource;

            interface ConstructSource { new (): this; }
            interface ConstructTarget { new (): ConstructSource; }
            declare const constructSource: ConstructSource;
            export const goodConstruct: ConstructTarget = constructSource;

            interface ReverseConstructSource { new (): ReverseConstructSource; }
            interface ReverseConstructTarget { new (): this; }
            declare const reverseConstructSource: ReverseConstructSource;
            export const goodReverseConstruct: ReverseConstructTarget = reverseConstructSource;
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static FunctionType Function(TsType parameterType, TsType returnType) =>
        new([new ParameterType("x", parameterType, false, false)], returnType);

    private static ConstructorType Constructor(TsType parameterType, TsType instanceType) =>
        new([new ParameterType("x", parameterType, false, false)], instanceType);

    private static ObjectType OverloadedCallTarget() =>
        new(
            "Overloaded",
            callSignatures:
            [
                Function(PrimitiveType.String, PrimitiveType.Number),
                Function(PrimitiveType.Number, PrimitiveType.String),
            ]);

    private static ObjectType OverloadedConstructTarget() =>
        new(
            "OverloadedConstruct",
            constructSignatures:
            [
                Constructor(PrimitiveType.String, PrimitiveType.Number),
                Constructor(PrimitiveType.Number, PrimitiveType.String),
            ]);

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-overload-relation-wave12", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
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
