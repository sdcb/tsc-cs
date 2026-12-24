using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class TypeRelationsAllocationWaveTests
{
    [Fact]
    public void RelatesOutOfOrderPropertiesAndPreservesMissingPropertyDiagnostics()
    {
        var source = new ObjectType("Source", () =>
        [
            new TsProperty("second", PrimitiveType.String, false, false),
            new TsProperty("first", PrimitiveType.Number, false, false),
        ]);
        var reorderedTarget = new ObjectType("Target", () =>
        [
            new TsProperty("first", PrimitiveType.Number, false, false),
            new TsProperty("second", PrimitiveType.String, false, false),
            new TsProperty("optional", PrimitiveType.Boolean, true, false),
        ]);

        Assert.True(TypeRelations.IsAssignableTo(source, reorderedTarget));

        var singleMissingTarget = new ObjectType("Target", () =>
        [
            new TsProperty("first", PrimitiveType.Number, false, false),
            new TsProperty("onlyMissing", PrimitiveType.Boolean, false, false),
        ]);
        Assert.False(TypeRelations.TryCheckAssignable(source, singleMissingTarget, out var singleFailure));
        Assert.Equal(2741, singleFailure.PreferredCode);
        Assert.Equal(
            "Property 'onlyMissing' is missing in type 'Source' but required in type 'Target'.",
            singleFailure.Message);

        var manyMissingTarget = new ObjectType("Target", () =>
        [
            new TsProperty("a", PrimitiveType.Boolean, false, false),
            new TsProperty("b", PrimitiveType.Boolean, false, false),
            new TsProperty("c", PrimitiveType.Boolean, false, false),
            new TsProperty("d", PrimitiveType.Boolean, false, false),
            new TsProperty("e", PrimitiveType.Boolean, false, false),
            new TsProperty("f", PrimitiveType.Boolean, false, false),
            new TsProperty("optional", PrimitiveType.Boolean, true, false),
        ]);
        Assert.False(TypeRelations.TryCheckAssignable(source, manyMissingTarget, out var manyFailure));
        Assert.Equal(2740, manyFailure.PreferredCode);
        Assert.Equal(
            "Type 'Source' is missing the following properties from type 'Target': a, b, c, d, and 2 more.",
            manyFailure.Message);
    }

    [Fact]
    public void PreservesTargetIndexSignatureOrderingAndNumericSourceFallback()
    {
        var propertySource = new ObjectType("Source", () =>
        [
            new TsProperty("value", PrimitiveType.Number, false, false),
        ]);
        var duplicateTarget = new ObjectType("Target", indexSignatures:
        [
            new IndexSignatureType(PrimitiveType.String, PrimitiveType.Number),
            new IndexSignatureType(PrimitiveType.String, PrimitiveType.String),
        ]);
        Assert.True(TypeRelations.IsAssignableTo(propertySource, duplicateTarget));

        var numericSource = new ObjectType("NumericSource", indexSignatures:
        [
            new IndexSignatureType(PrimitiveType.Number, PrimitiveType.Number),
        ]);
        var compatibleStringTarget = new ObjectType("StringTarget", indexSignatures:
        [
            new IndexSignatureType(PrimitiveType.String, PrimitiveType.Number),
        ]);
        var incompatibleStringTarget = new ObjectType("StringTarget", indexSignatures:
        [
            new IndexSignatureType(PrimitiveType.String, PrimitiveType.String),
        ]);

        Assert.True(TypeRelations.IsAssignableTo(numericSource, compatibleStringTarget));
        Assert.False(TypeRelations.IsAssignableTo(numericSource, incompatibleStringTarget));
    }

    [Fact]
    public void RelatesOverloadedSignaturesWhenOnlySomeAreGeneric()
    {
        var typeParameter = new TypeParameterType("T");
        var genericCall = new FunctionType(
            [new ParameterType("value", typeParameter, false, false)],
            typeParameter,
            typeParameters: [typeParameter]);
        var stringCall = new FunctionType(
            [new ParameterType("value", PrimitiveType.String, false, false)],
            PrimitiveType.String);
        var numberCall = new FunctionType(
            [new ParameterType("value", PrimitiveType.Number, false, false)],
            PrimitiveType.Number);
        var callableSource = new ObjectType("CallSource", callSignatures: [genericCall, stringCall]);
        var callableTarget = new ObjectType("CallTarget", callSignatures: [stringCall, numberCall]);

        Assert.True(TypeRelations.IsAssignableTo(callableSource, callableTarget));

        var genericConstructor = new ConstructorType(
            [new ParameterType("value", typeParameter, false, false)],
            typeParameter,
            typeParameters: [typeParameter]);
        var stringConstructor = new ConstructorType(
            [new ParameterType("value", PrimitiveType.String, false, false)],
            PrimitiveType.String);
        var numberConstructor = new ConstructorType(
            [new ParameterType("value", PrimitiveType.Number, false, false)],
            PrimitiveType.Number);
        var constructableSource = new ObjectType(
            "ConstructSource",
            constructSignatures: [genericConstructor, stringConstructor]);
        var constructableTarget = new ObjectType(
            "ConstructTarget",
            constructSignatures: [stringConstructor, numberConstructor]);

        Assert.True(TypeRelations.IsAssignableTo(constructableSource, constructableTarget));
    }

    [Fact]
    public void DetectsConditionalTypesNestedInGenericFunctionReturns()
    {
        const string source = """
            interface PlainSource<F> {
                map: <X, Y>(value: X) => Y;
                tag: F;
            }
            interface PlainTarget<F> {
                map: <X, Y>(value: X) => Y;
                tag: F;
            }
            declare const plain: PlainSource<string>;
            const plainTarget: PlainTarget<string> = plain;

            interface ConditionalSource<F> {
                map: <X, Y>(value: X) => [X extends string ? number : boolean];
                tag: F;
            }
            interface ConditionalTarget<F> {
                map: <X, Y>(value: X) => [X extends string ? number : boolean];
                tag: F;
            }
            declare const conditional: ConditionalSource<string>;
            const conditionalTarget: ConditionalTarget<string> = conditional;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-relations-allocation-wave", Guid.NewGuid().ToString("N"));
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
