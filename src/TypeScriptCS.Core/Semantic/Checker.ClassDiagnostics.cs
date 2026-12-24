using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    internal enum DuplicateMemberKind
    {
        Property,
        Method,
        Accessor,
    }

    internal readonly record struct DuplicateMemberDeclaration(
        string Name,
        TextSpan NameSpan,
        DuplicateMemberKind Kind,
        bool IsStatic,
        AccessorKind AccessorKind = AccessorKind.None);

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkObjectTypeForDuplicateDeclarations /
    // reportDuplicateMemberErrors and internal/binder/binder.go declareSymbolEx.
    internal static void ReportDuplicateMembers(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<DuplicateMemberDeclaration> members)
    {
        var groups = new Dictionary<(bool IsStatic, string Name), List<DuplicateMemberDeclaration>>();
        var keys = new List<(bool IsStatic, string Name)>();
        foreach (var member in members)
        {
            var key = (member.IsStatic, member.Name);
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups[key] = group;
                keys.Add(key);
            }

            group.Add(member);
        }

        foreach (var key in keys)
        {
            var group = groups[key];
            if (group.Count < 2 || IsCompatibleMemberGroup(group))
            {
                continue;
            }

            var message = DiagnosticMessages.Format(2300, key.Name);
            foreach (var member in group)
            {
                diagnostics.ReportError(source, member.NameSpan, 2300, message);
            }
        }
    }

    private static bool IsCompatibleMemberGroup(List<DuplicateMemberDeclaration> group)
    {
        // Methods merge as overloads; a single getter/setter pair is also legal.
        if (group.All(static member => member.Kind == DuplicateMemberKind.Method))
        {
            return true;
        }

        return group.Count == 2 &&
               group.All(static member => member.Kind == DuplicateMemberKind.Accessor) &&
               group.Any(static member => member.AccessorKind == AccessorKind.Get) &&
               group.Any(static member => member.AccessorKind == AccessorKind.Set);
    }

    private void CheckClassMemberDuplicates(ClassDeclarationSyntax declaration)
    {
        var members = new List<DuplicateMemberDeclaration>();
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property when TryGetDuplicateMemberName(property.Name, out var propertyName):
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        (property.Modifiers & SyntaxModifiers.Accessor) != 0
                            ? DuplicateMemberKind.Accessor
                            : DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodDeclarationSyntax method when TryGetDuplicateMemberName(method.Name, out var methodName):
                    members.Add(new DuplicateMemberDeclaration(
                        methodName,
                        method.Name.Span,
                        DuplicateMemberKind.Method,
                        (method.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case GetAccessorDeclarationSyntax getter when TryGetDuplicateMemberName(getter.Name, out var getterName):
                    members.Add(new DuplicateMemberDeclaration(
                        getterName,
                        getter.Name.Span,
                        DuplicateMemberKind.Accessor,
                        (getter.Modifiers & SyntaxModifiers.Static) != 0,
                        AccessorKind.Get));
                    break;
                case SetAccessorDeclarationSyntax setter when TryGetDuplicateMemberName(setter.Name, out var setterName):
                    members.Add(new DuplicateMemberDeclaration(
                        setterName,
                        setter.Name.Span,
                        DuplicateMemberKind.Accessor,
                        (setter.Modifiers & SyntaxModifiers.Static) != 0,
                        AccessorKind.Set));
                    break;
                case ConstructorDeclarationSyntax constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        if (parameter.Name is not IdentifierNameSyntax parameterName ||
                            (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
                        {
                            continue;
                        }

                        members.Add(new DuplicateMemberDeclaration(
                            parameterName.Value,
                            parameterName.Span,
                            DuplicateMemberKind.Property,
                            IsStatic: false));
                    }

                    break;
            }
        }

        ReportDuplicateMembers(declaration.Source, _diagnostics, members);
    }

    private void CheckInterfaceMemberDuplicates(InterfaceDeclarationSyntax declaration)
    {
        var members = new List<DuplicateMemberDeclaration>();
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property when TryGetDuplicateMemberName(property.Name, out var propertyName):
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodSignatureSyntax method when TryGetDuplicateMemberName(method.Name, out var methodName):
                    var kind = method.AccessorKind is AccessorKind.Get or AccessorKind.Set
                        ? DuplicateMemberKind.Accessor
                        : DuplicateMemberKind.Method;
                    members.Add(new DuplicateMemberDeclaration(
                        methodName,
                        method.Name.Span,
                        kind,
                        (method.Modifiers & SyntaxModifiers.Static) != 0,
                        method.AccessorKind));
                    break;
            }
        }

        ReportDuplicateMembers(declaration.Source, _diagnostics, members);
    }

    private static bool TryGetDuplicateMemberName(NameSyntax name, out string propertyName)
    {
        if (name is ComputedPropertyNameSyntax computed &&
            computed.Expression is not LiteralExpressionSyntax)
        {
            propertyName = string.Empty;
            return false;
        }

        propertyName = GetPropertyName(name);
        return true;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkFunctionOrConstructorSymbolWorker /
    // reportImplementationExpectedError.
    private void CheckClassMemberImplementations(ClassDeclarationSyntax declaration, bool inAmbientContext)
    {
        if (inAmbientContext ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var constructors = new List<ConstructorDeclarationSyntax>();
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if ((constructor.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            constructors.Add(constructor);
        }

        if (constructors.Count > 0 && constructors.All(static constructor => constructor.Body is null))
        {
            var missing = constructors[^1];
            Report(missing.Span, 2390, DiagnosticMessages.Format(2390));
        }

        var methodsByName = new Dictionary<string, List<MethodDeclarationSyntax>>(StringComparer.Ordinal);
        var methodOrder = new List<string>();
        foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (!TryGetDuplicateMemberName(method.Name, out var methodName) ||
                (method.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            if (!methodsByName.TryGetValue(methodName, out var group))
            {
                group = [];
                methodsByName[methodName] = group;
                methodOrder.Add(methodName);
            }

            group.Add(method);
        }

        foreach (var methodName in methodOrder)
        {
            var group = methodsByName[methodName];
            if (group.Any(static method => method.Body is not null))
            {
                continue;
            }

            var missing = group.LastOrDefault(static method => !method.IsOptional);
            if (missing is not null)
            {
                Report(missing.Name.Span, 2391, DiagnosticMessages.Format(2391));
            }
        }
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkClassLikeDeclaration / issueMemberSpecificError and
    // internal/checker/relater.go propertyRelatedTo.
    private void CheckClassImplementsInterfaces(
        ClassDeclarationSyntax declaration,
        ClassSymbol? classSymbol,
        TsType? rawInstanceType,
        IReadOnlyDictionary<string, TsType> environment)
    {
        ObjectType? instanceType = null;
        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ImplementsKeyword)
            {
                continue;
            }

            foreach (var implemented in clause.Types)
            {
                var resolved = TypeRelations.Materialize(_resolver.ResolveClassHeritageType(implemented, environment));
                if (resolved is not ObjectType targetType)
                {
                    continue;
                }

                instanceType ??= rawInstanceType is null
                    ? null
                    : TypeRelations.Materialize(rawInstanceType) as ObjectType;
                if (instanceType is null)
                {
                    continue;
                }

                var className = classSymbol?.Name ?? declaration.Name?.Value ?? "default";
                var interfaceName = targetType.DisplayName;
                var diagnosticSpan = declaration.Name?.Span ?? declaration.Span;

                if (TryGetPrivatePropertyMismatch(instanceType, targetType, className, interfaceName, out var privateMessage))
                {
                    Report(diagnosticSpan, 2420, privateMessage);
                    continue;
                }

                if (!TypeRelations.TryCheckAssignable(instanceType, targetType, out var failure))
                {
                    Report(diagnosticSpan, 2420, FormatClassImplementationFailure(className, interfaceName, failure));
                }
            }
        }
    }

    private static bool TryGetPrivatePropertyMismatch(
        ObjectType source,
        ObjectType target,
        string className,
        string interfaceName,
        out string message)
    {
        var sourceProperties = source.Properties;
        foreach (var targetProperty in target.Properties)
        {
            var sourceProperty = sourceProperties.FirstOrDefault(property => property.Name == targetProperty.Name);
            if (sourceProperty is null)
            {
                continue;
            }

            var sourcePrivate = sourceProperty.CheckFlags.HasAny(CheckFlags.ContainsPrivate);
            var targetPrivate = targetProperty.CheckFlags.HasAny(CheckFlags.ContainsPrivate);
            if (!sourcePrivate && !targetPrivate)
            {
                continue;
            }

            var propertyName = targetProperty.DeclarationName ?? targetProperty.Name;
            if (sourcePrivate && targetPrivate)
            {
                if (SameMemberDeclaration(sourceProperty, targetProperty))
                {
                    continue;
                }

                message = DiagnosticMessages.Format(2420, className, interfaceName) +
                    "\n  " + DiagnosticMessages.Format(2442, propertyName);
                return true;
            }

            var privateOwner = sourcePrivate ? className : interfaceName;
            var otherOwner = sourcePrivate ? interfaceName : className;
            message = DiagnosticMessages.Format(2420, className, interfaceName) +
                "\n  " + DiagnosticMessages.Format(2325, propertyName, privateOwner, otherOwner);
            return true;
        }

        message = string.Empty;
        return false;
    }

    private static bool SameMemberDeclaration(TsProperty left, TsProperty right)
    {
        if (left.Declaration is not null && right.Declaration is not null)
        {
            return ReferenceEquals(left.Declaration, right.Declaration);
        }

        // Synthetic members carry no syntax declaration; retain the conservative span fallback
        // only when neither side has a real declaration identity.
        if (left.Declaration is null && right.Declaration is null &&
            left.NameSpan is { } leftSpan && right.NameSpan is { } rightSpan)
        {
            return leftSpan == rightSpan;
        }

        return true;
    }

    private static string FormatClassImplementationFailure(
        string className,
        string interfaceName,
        RelationFailure failure)
    {
        var message = DiagnosticMessages.Format(2420, className, interfaceName);
        if (failure.Chain.Count > 0)
        {
            message += "\n" + string.Join("\n", failure.Chain);
        }
        else if (!string.IsNullOrEmpty(failure.Message) &&
                 !failure.Message.StartsWith("Type '", StringComparison.Ordinal))
        {
            message += "\n  " + failure.Message;
        }

        return message;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkPropertyAccessExpression /
    // errorIfWritingToReadonlyIndex and checkIndexedAccess.
    private bool TryGetReadonlyIndexSignatureForPropertyWrite(
        TsType rawBaseType,
        string propertyName,
        out string ownerDisplayName)
    {
        ownerDisplayName = string.Empty;
        var type = TypeRelations.Materialize(rawBaseType);
        if (type is not ObjectType objectType)
        {
            return false;
        }

        if (objectType.Properties.Any(property => property.Name == propertyName) ||
            propertyName == "prototype" && objectType.ConstructSignatures.Count > 0 ||
            (objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                TryGetFunctionLikePropertyType(propertyName, out _) ||
            TryGetObjectPrototypePropertyType(propertyName, out _))
        {
            return false;
        }

        var signature = LookupApplicableIndexForUnionOrIntersection(objectType, propertyName);
        if (signature?.IsReadonly != true)
        {
            return false;
        }

        ownerDisplayName = type.DisplayName;
        return true;
    }

    private bool TryGetReadonlyIndexSignatureForElementAccess(
        TsType rawBaseType,
        TsType rawIndexType,
        out string ownerDisplayName)
    {
        ownerDisplayName = string.Empty;
        var type = TypeRelations.Materialize(rawBaseType);
        switch (type)
        {
            case ObjectType objectType:
            {
                var indexType = TypeRelations.Materialize(rawIndexType);
                if (TypeOperations.TryGetLiteralKey(indexType, out var keyName) &&
                    objectType.Properties.Any(property => property.Name == keyName))
                {
                    return false;
                }

                var signature = FindApplicableIndexSignature(objectType, indexType);
                if (signature?.IsReadonly != true)
                {
                    return false;
                }

                ownerDisplayName = type.DisplayName;
                return true;
            }
            case ArrayType { IsReadonly: true }:
            case TupleType { IsReadonly: true }:
                ownerDisplayName = type.DisplayName;
                return true;
            case UnionType union:
            {
                var displayName = type.DisplayName;
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" } or ErrorType)
                    {
                        continue;
                    }

                    if (!TryGetReadonlyIndexSignatureForElementAccess(member, rawIndexType, out _))
                    {
                        return false;
                    }
                }

                ownerDisplayName = displayName;
                return true;
            }
            default:
                return false;
        }
    }

    private static IndexSignatureType? FindApplicableIndexSignature(ObjectType objectType, TsType indexType)
    {
        var keyKind = GetIndexKeyKind(indexType);
        if (keyKind is null)
        {
            return null;
        }

        // Prefer an exact numeric key over the string fallback for B[2].
        foreach (var signature in objectType.IndexSignatures)
        {
            if (TypeRelations.Materialize(signature.KeyType).DisplayName == keyKind)
            {
                return signature;
            }
        }

        if (keyKind == "number")
        {
            foreach (var signature in objectType.IndexSignatures)
            {
                if (TypeRelations.Materialize(signature.KeyType).DisplayName == "string")
                {
                    return signature;
                }
            }
        }

        return null;
    }

    private static string? GetIndexKeyKind(TsType indexType) => indexType switch
    {
        LiteralType { BaseType.DisplayName: "string" } => "string",
        LiteralType { BaseType.DisplayName: "number" } => "number",
        PrimitiveType { DisplayName: "string" or "number" or "symbol" } primitive => primitive.DisplayName,
        _ => null,
    };

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go class static index signatures are exposed on the
    // constructor/static side (typeof Class), not on the instance type.
    private IReadOnlyList<IndexSignatureType> ResolveClassStaticIndexSignatures(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment) =>
        _resolver.ResolveClassStaticIndexSignatures(declaration, environment);
}


