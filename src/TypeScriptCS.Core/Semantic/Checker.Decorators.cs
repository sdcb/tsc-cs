using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private void CheckClassDecorators(IReadOnlyList<DecoratorSyntax> decorators)
    {
        if (Options?.EffectiveExperimentalDecorators == true)
        {
            return;
        }

        foreach (var decorator in decorators)
        {
            var decoratorType = TypeRelations.Materialize(CheckExpression(decorator.Expression));
            IReadOnlyList<FunctionType> signatures = decoratorType switch
            {
                FunctionType function => [function],
                ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
                _ => [],
            };
            if (signatures.Count == 0 || signatures.Any(IsClassDecoratorApplicable))
            {
                continue;
            }

            ReportClassDecoratorSignatureError(decorator, signatures[0]);
        }
    }

    private static bool IsClassDecoratorApplicable(FunctionType signature)
    {
        var (minimum, maximum, _, effectiveArguments) = GetClassDecoratorArity(signature);
        return effectiveArguments >= minimum && effectiveArguments <= maximum;
    }

    private void ReportClassDecoratorSignatureError(DecoratorSyntax decorator, FunctionType signature)
    {
        var (minimum, maximum, hasRest, effectiveArguments) = GetClassDecoratorArity(signature);
        var expected = hasRest
            ? minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : minimum == maximum
                ? minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minimum}-{maximum}";
        var runtimeArguments = 2;
        var chain = hasRest
            ? DiagnosticMessages.Format(1279, expected, runtimeArguments)
            : DiagnosticMessages.Format(1278, expected, runtimeArguments);
        var span = effectiveArguments > maximum
            ? decorator.Expression.Span
            : decorator.Span;
        Report(
            span,
            1238,
            DiagnosticMessages.Format(1238) + "\n  " + chain);
    }

    private static (int Minimum, int Maximum, bool HasRest, int EffectiveArguments) GetClassDecoratorArity(
        FunctionType signature)
    {
        var parameters = signature.Parameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        var hasRest = parameters.Any(static parameter => parameter.IsRest);
        var minimum = parameters.Count(static parameter => !parameter.IsRest && !parameter.IsOptional);
        var maximum = hasRest ? int.MaxValue : parameters.Length;
        // Standard decorators clamp the candidate argument count to one or two arguments
        // when checking whether a callable signature can be used as a decorator.
        var effectiveArguments = Math.Min(Math.Max(parameters.Length, 1), 2);
        return (minimum, maximum, hasRest, effectiveArguments);
    }
}
