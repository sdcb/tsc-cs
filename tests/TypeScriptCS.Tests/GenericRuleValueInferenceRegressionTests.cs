namespace TypeScriptCS.Tests;

public sealed class GenericRuleValueInferenceRegressionTests
{
    [Fact]
    public void InfersAliasedRuleUnionAcrossOptionalAndMissingArguments()
    {
        const string source = """
            type ValidationValue = boolean | number | string | RegExp;
            type ValidationRule<T extends ValidationValue> = T | { value: T | undefined; message: string };
            type ValidationValueMessage<T extends ValidationValue> = { value: T | undefined; message: string };
            declare function getRuleValue<T extends ValidationValue>(
              rule?: ValidationRule<T> | ValidationValueMessage<T>,
            ): T | undefined;
            declare const required: string | ValidationRule<boolean> | undefined;
            const truthy = !!getRuleValue(required);
            const inferred: string | boolean | undefined = getRuleValue(required);
            const omitted = getRuleValue();
            const explicitUndefined = getRuleValue(undefined);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void CombinesEveryUnionConstituentWhenInferringAliasedRuleValue()
    {
        const string source = """
            type ValidationValue = boolean | number | string | RegExp;
            type ValidationRule<T extends ValidationValue> = T | { value: T | undefined; message: string };
            type ValidationValueMessage<T extends ValidationValue> = { value: T | undefined; message: string };
            declare function getRuleValue<T extends ValidationValue>(
              rule?: ValidationRule<T> | ValidationValueMessage<T>,
            ): T | undefined;
            declare const required: string | ValidationRule<boolean> | undefined;
            const onlyBoolean: boolean | undefined = getRuleValue(required);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith(
            "Type 'string | boolean | undefined' is not assignable to type 'boolean | undefined'.",
            diagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void InfersRequiredAndAliasOnlyRuleParameters()
    {
        const string source = """
            type ValidationValue = boolean | number | string | RegExp;
            type ValidationRule<T extends ValidationValue> = T | { value: T | undefined; message: string };
            type ValidationValueMessage<T extends ValidationValue> = { value: T | undefined; message: string };
            declare function requiredRule<T extends ValidationValue>(
              rule: ValidationRule<T> | ValidationValueMessage<T>,
            ): T | undefined;
            declare function aliasOnly<T extends ValidationValue>(
              rule?: ValidationRule<T>,
            ): T | undefined;
            declare const present: string | ValidationRule<boolean>;
            declare const optionalArgument: string | ValidationRule<boolean> | undefined;
            const fromRequired = requiredRule(present);
            const fromAliasOnly = aliasOnly(optionalArgument);
            const requiredResult: string | boolean | undefined = fromRequired;
            const aliasOnlyResult: string | boolean | undefined = fromAliasOnly;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void KeepsConstraintArgumentAndArityBoundaries()
    {
        const string source = """
            type ValidationValue = boolean | number | string | RegExp;
            type ValidationRule<T extends ValidationValue> = T | { value: T | undefined; message: string };
            type ValidationValueMessage<T extends ValidationValue> = { value: T | undefined; message: string };
            declare const required: string | ValidationRule<boolean> | undefined;
            declare function getRuleValue<T extends ValidationValue>(rule?: ValidationRule<T> | ValidationValueMessage<T>): T | undefined;
            declare function booleanOnly<T extends boolean>(rule?: ValidationRule<T> | ValidationValueMessage<T>): T | undefined;
            const wrongConstraint = booleanOnly(required);
            declare const incompatible: symbol | ValidationRule<boolean> | undefined;
            const wrongArgument = getRuleValue(incompatible);
            declare function requiredValue<T extends ValidationValue>(rule: ValidationRule<T> | ValidationValueMessage<T>): T | undefined;
            const missing = requiredValue();
            const explicitUndefined = requiredValue(undefined);
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(7, 37, 2345), (9, 36, 2345), (11, 17, 2554), (12, 41, 2345)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("Argument of type", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("symbol", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("Expected 1 arguments, but got 0.", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.Contains("Argument of type 'undefined'", diagnostics[3].Message, StringComparison.Ordinal);
    }
}

