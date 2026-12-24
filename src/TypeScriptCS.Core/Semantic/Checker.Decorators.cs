using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private void CheckStandardParameterDecorators(IReadOnlyList<ClassElementSyntax> members)
    {
        foreach (var member in members)
        {
            IReadOnlyList<ParameterSyntax>? parameters = member switch
            {
                ConstructorDeclarationSyntax constructor => constructor.Parameters,
                MethodDeclarationSyntax method => method.Parameters,
                GetAccessorDeclarationSyntax getter => getter.Parameters,
                SetAccessorDeclarationSyntax setter => setter.Parameters,
                _ => null,
            };
            if (parameters is null)
            {
                continue;
            }

            foreach (var parameter in parameters)
            {
                foreach (var decorator in parameter.Decorators)
                {
                    Report(decorator.Span, 1206, DiagnosticMessages.Format(1206));
                }
            }
        }
    }

    private void CheckLegacyAccessorDecoratorConflicts(ClassDeclarationSyntax declaration)
    {
        if (Options?.EffectiveExperimentalDecorators != true)
        {
            return;
        }

        var getters = new Dictionary<(bool IsStatic, string Name), bool>();
        var setters = new Dictionary<(bool IsStatic, string Name), bool>();
        foreach (var member in declaration.Members.OrderBy(static member => member.Span.Start))
        {
            if (member is GetAccessorDeclarationSyntax getter)
            {
                var key = ((getter.Modifiers & SyntaxModifiers.Static) != 0, Unquote(getter.Name.Value));
                var decorated = getter.Decorators.Count > 0;
                if (decorated &&
                    setters.TryGetValue(key, out var setterDecorated) &&
                    setterDecorated)
                {
                    Report(getter.Decorators[0].Span, 1207, DiagnosticMessages.Format(1207));
                }

                getters.TryAdd(key, decorated);
            }
            else if (member is SetAccessorDeclarationSyntax setter)
            {
                var key = ((setter.Modifiers & SyntaxModifiers.Static) != 0, Unquote(setter.Name.Value));
                var decorated = setter.Decorators.Count > 0;
                if (decorated &&
                    getters.TryGetValue(key, out var getterDecorated) &&
                    getterDecorated)
                {
                    Report(setter.Decorators[0].Span, 1207, DiagnosticMessages.Format(1207));
                }

                setters.TryAdd(key, decorated);
            }
        }
    }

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

    private void CheckLegacyConstructorParameterDecorators(ClassDeclarationSyntax declaration)
    {
        if (Options?.EffectiveExperimentalDecorators != true)
        {
            return;
        }

        TsType targetType = PrimitiveType.Object;
        if (declaration.Name is { } className &&
            _values.TryGetValue(className.Value, out var classValue))
        {
            if (!classValue.IsTypeResolved)
            {
                ResolveValueSymbolType(classValue, topLevel: false);
            }

            targetType = TypeRelations.Materialize(classValue.Type);
        }

        var runtimeArguments = new TsType[]
        {
            targetType,
            PrimitiveType.Undefined,
            PrimitiveType.Number,
        };
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (!parameter.HasDecorators)
                {
                    continue;
                }

                foreach (var decorator in parameter.Decorators)
                {
                    CheckLegacyParameterDecorator(decorator, runtimeArguments);
                }
            }
        }
    }

    private void CheckLegacyParameterDecorator(DecoratorSyntax decorator, IReadOnlyList<TsType> runtimeArguments)
    {
        var decoratorType = TypeRelations.Materialize(CheckExpression(decorator.Expression));
        IReadOnlyList<FunctionType> signatures = decoratorType switch
        {
            FunctionType function => [function],
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
            _ => [],
        };
        if (signatures.Count == 0)
        {
            return;
        }

        RelationFailure? bestFailure = null;
        var bestFailureParameterCount = -1;
        foreach (var signature in signatures)
        {
            if (TryCheckLegacyParameterDecoratorSignature(
                    signature,
                    runtimeArguments,
                    out var failure,
                    out var matchedArguments))
            {
                return;
            }

            if (failure is not null && matchedArguments > bestFailureParameterCount)
            {
                bestFailure = failure;
                bestFailureParameterCount = matchedArguments;
            }
        }

        // bestFailure.Message carries the argument-level description produced by
        // TypeRelations.TryCheckAssignable; prepend the decorator diagnostic and indent
        // the full relation chain like the pinned checker.
        var inner = (bestFailure ?? RelationFailure.Simple(
            DiagnosticMessages.Format(2554, runtimeArguments.Count, runtimeArguments.Count))).Format();

        var message = DiagnosticMessages.Format(1239) + "\n  " +
            inner.Replace("\n", "\n  ", StringComparison.Ordinal);
        Report(decorator.Expression.Span, 1239, message);
    }

    private static bool TryCheckLegacyParameterDecoratorSignature(
        FunctionType signature,
        IReadOnlyList<TsType> runtimeArguments,
        out RelationFailure? failure,
        out int matchedArguments)
    {
        failure = null;
        matchedArguments = 0;
        var parameters = signature.Parameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        var hasRest = parameters.Length > 0 && parameters[^1].IsRest;
        for (var i = 0; i < runtimeArguments.Count; i++)
        {
            ParameterType? parameter = i < parameters.Length
                ? parameters[i]
                : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                matchedArguments = i;
                failure = RelationFailure.Simple(
                    DiagnosticMessages.Format(2554, parameters.Length, runtimeArguments.Count),
                    2554);
                return false;
            }

            var parameterType = parameter.IsRest
                ? GetDecoratorRestParameterType(parameter.Type)
                : TypeRelations.Materialize(parameter.Type);
            if (!TypeRelations.TryCheckAssignable(runtimeArguments[i], parameterType, out var relationFailure))
            {
                failure = new RelationFailure(
                    DiagnosticMessages.Format(2345, runtimeArguments[i].DisplayName, parameterType.DisplayName),
                    relationFailure.Chain,
                    2345);
                matchedArguments = i;
                return false;
            }

            matchedArguments = i + 1;
        }

        return true;
    }

    private static TsType GetDecoratorRestParameterType(TsType type)
    {
        var materialized = TypeRelations.Materialize(type);
        return materialized switch
        {
            ArrayType array => TypeRelations.Materialize(array.ElementType),
            TupleType tuple when tuple.ElementTypes.Count > 0 => TypeRelations.Materialize(tuple.ElementTypes[^1]),
            _ => materialized,
        };
    }
}
