using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class CallConstructAssignmentWaveTests
{
    [Fact]
    public void ReportsNoMatchWhenCallableAndConstructableObjectsDiffer()
    {
        var callable = new ObjectType(null, callSignatures:
        [
            new FunctionType([], PrimitiveType.Void),
        ]);
        var constructable = new ObjectType(null, constructSignatures:
        [
            new ConstructorType([], PrimitiveType.Any),
        ]);

        Assert.False(TypeRelations.TryCheckAssignable(constructable, callable, out var forward));
        Assert.Equal(
            "Type 'new () => any' is not assignable to type '() => void'.\n" +
            "  Type 'new () => any' provides no match for the signature '(): void'.",
            forward.Format());

        Assert.False(TypeRelations.TryCheckAssignable(callable, constructable, out var reverse));
        Assert.Equal(
            "Type '() => void' is not assignable to type 'new () => any'.\n" +
            "  Type '() => void' provides no match for the signature 'new (): any'.",
            reverse.Format());
    }
}
