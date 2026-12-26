using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    // Shared read-only empty set for reference-closure traversal. Passing [] to a
    // HashSet<string> parameter allocates a fresh set at every recursive type node.
    private static readonly HashSet<string> EmptyNameSet = new(StringComparer.Ordinal);

    private static HashSet<string> CreateTypeParameterBound(IReadOnlyList<TypeParameterSyntax> typeParameters)
    {
        if (typeParameters.Count == 0)
        {
            return EmptyNameSet;
        }

        var bound = new HashSet<string>(typeParameters.Count, StringComparer.Ordinal);
        foreach (var parameter in typeParameters)
        {
            bound.Add(parameter.Name.Value);
        }

        return bound;
    }

    private HashSet<string> CollectStatementReferences(StatementSyntax statement)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectStatementReferences(statement, references);
        return references;
    }

    private void CollectStatementReferences(StatementSyntax statement, HashSet<string> references)
    {
        switch (statement)
        {
            case InterfaceDeclarationSyntax interfaceDeclaration:
                CollectInterfaceReferences(interfaceDeclaration, references);
                break;
            case TypeAliasDeclarationSyntax alias:
                CollectTypeAliasReferences(alias, references);
                break;
            case ClassDeclarationSyntax classDeclaration:
                CollectClassReferences(classDeclaration, references);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    if (member.Initializer is not null)
                    {
                        CollectExpressionReferences(member.Initializer, references, EmptyNameSet, EmptyNameSet);
                    }
                }

                break;
            case FunctionDeclarationSyntax function:
                CollectFunctionReferences(function, references);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Type is { } declaredType)
                    {
                        var owner = SourceFileForNode(declaration) ?? _sourceFile;
                        if (owner is not null && _sourceFile is not null && IsSameSourceFile(owner, _sourceFile))
                        {
                            CollectTypeReferences(declaredType, references, EmptyNameSet, EmptyNameSet);
                            continue;
                        }
                    }

                    var type = InferVariableDeclarationType(declaration, scope: null);
                    CollectDeclaredTypeReferences(type, references, EmptyNameSet, EmptyNameSet);
                }

                break;
            case ModuleDeclarationSyntax module when module.Body is ModuleBlockSyntax block:
                foreach (var member in block.Statements)
                {
                    if (IsDeclarationStatement(member))
                    {
                        CollectStatementReferences(member, references);
                    }
                }

                break;
            case ExportAssignmentSyntax assignment:
                if (!(assignment.Expression is PropertyAccessExpressionSyntax &&
                      ShouldExpandDefaultExport(assignment.Expression, out _)))
                {
                    CollectExpressionReferences(assignment.Expression, references, EmptyNameSet, EmptyNameSet);
                }

                break;
            case ExportDeclarationSyntax exportDeclaration when exportDeclaration.ModuleSpecifier is null:
                foreach (var specifier in exportDeclaration.NamedExports)
                {
                    references.Add(specifier.LocalName.Value);
                }

                break;
        }
    }

    private void CollectInterfaceReferences(InterfaceDeclarationSyntax declaration, HashSet<string> references)
    {
        var bound = CreateTypeParameterBound(declaration.TypeParameters);
        foreach (var parameter in declaration.TypeParameters)
        {
            if (parameter.Constraint is not null) CollectTypeReferences(parameter.Constraint, references, bound, EmptyNameSet);
            if (parameter.Default is not null) CollectTypeReferences(parameter.Default, references, bound, EmptyNameSet);
        }

        foreach (var extension in declaration.Extends)
        {
            CollectTypeReferences(extension, references, bound, EmptyNameSet);
        }

        foreach (var member in declaration.Members)
        {
            CollectTypeElementReferences(member, references, bound);
        }
    }

    private void CollectTypeAliasReferences(TypeAliasDeclarationSyntax declaration, HashSet<string> references)
    {
        var bound = CreateTypeParameterBound(declaration.TypeParameters);
        foreach (var parameter in declaration.TypeParameters)
        {
            if (parameter.Constraint is not null) CollectTypeReferences(parameter.Constraint, references, bound, EmptyNameSet);
            if (parameter.Default is not null) CollectTypeReferences(parameter.Default, references, bound, EmptyNameSet);
        }

        CollectTypeReferences(declaration.Type, references, bound, EmptyNameSet);
    }

    private void CollectClassReferences(ClassDeclarationSyntax declaration, HashSet<string> references)
    {
        var bound = CreateTypeParameterBound(declaration.TypeParameters);
        foreach (var parameter in declaration.TypeParameters)
        {
            if (parameter.Constraint is not null) CollectTypeReferences(parameter.Constraint, references, bound, EmptyNameSet);
            if (parameter.Default is not null) CollectTypeReferences(parameter.Default, references, bound, EmptyNameSet);
        }

        foreach (var clause in declaration.HeritageClauses)
        {
            foreach (var type in clause.Types)
            {
                CollectExpressionReferences(type.Expression, references, EmptyNameSet, EmptyNameSet);
                foreach (var typeArgument in type.TypeArguments)
                {
                    CollectTypeReferences(typeArgument, references, bound, EmptyNameSet);
                }
            }
        }

        var classScope = new InferenceScope
        {
            ClassDeclaration = declaration,
            SourceFile = SourceFileForNode(declaration) ?? _sourceFile,
        };
        foreach (var member in declaration.Members)
        {
            if (IsPrivateIdentifierMember(member))
            {
                continue;
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    if (property.Name is ComputedPropertyNameSyntax computed)
                    {
                        CollectExpressionReferences(computed.Expression, references, EmptyNameSet, EmptyNameSet);
                    }

                    if (property.Type is not null)
                    {
                        CollectTypeReferences(property.Type, references, bound, EmptyNameSet);
                    }
                    else if (property.Initializer is not null)
                    {
                        CollectDeclaredTypeReferences(InferExpressionType(property.Initializer, classScope), references, bound, EmptyNameSet);
                    }

                    break;
                case ConstructorDeclarationSyntax constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        CollectParameterNameReferences(parameter.Name, references, bound, EmptyNameSet);
                        if (parameter.Type is not null)
                        {
                            CollectTypeReferences(parameter.Type, references, bound, EmptyNameSet);
                        }
                        else if (parameter.Initializer is not null)
                        {
                            CollectExpressionReferences(parameter.Initializer, references, EmptyNameSet, EmptyNameSet);
                        }
                    }

                    break;
                case MethodDeclarationSyntax method:
                    var methodBound = new HashSet<string>(bound, StringComparer.Ordinal);
                    if (method.Name is ComputedPropertyNameSyntax methodComputed)
                    {
                        CollectExpressionReferences(methodComputed.Expression, references, EmptyNameSet, EmptyNameSet);
                    }

                    foreach (var parameter in method.TypeParameters)
                    {
                        methodBound.Add(parameter.Name.Value);
                        if (parameter.Constraint is not null) CollectTypeReferences(parameter.Constraint, references, methodBound, EmptyNameSet);
                        if (parameter.Default is not null) CollectTypeReferences(parameter.Default, references, methodBound, EmptyNameSet);
                    }

                    var localValues = method.Parameters
                        .Where(static parameter => parameter.Name is IdentifierNameSyntax)
                        .Select(static parameter => ((IdentifierNameSyntax)parameter.Name).Value)
                        .ToHashSet(StringComparer.Ordinal);
                    foreach (var parameter in method.Parameters)
                    {
                        CollectParameterNameReferences(parameter.Name, references, methodBound, localValues);
                        if (parameter.Type is not null) CollectTypeReferences(parameter.Type, references, methodBound, EmptyNameSet);
                    }

                    var methodReturn = method.ReturnType is not null
                        ? new SyntaxDeclaredType(method.ReturnType)
                        : method.Body is not null
                            ? InferMethodReturnType(method, classScope)
                            : new KeywordDeclaredType("any");
                    CollectDeclaredTypeReferences(methodReturn, references, methodBound, localValues);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    if (getter.Name is ComputedPropertyNameSyntax getterComputed)
                    {
                        CollectExpressionReferences(getterComputed.Expression, references, EmptyNameSet, EmptyNameSet);
                    }

                    if (getter.ReturnType is not null)
                    {
                        CollectTypeReferences(getter.ReturnType, references, bound, EmptyNameSet);
                    }
                    else if (getter.Body is not null)
                    {
                        CollectDeclaredTypeReferences(InferAccessorReturnType(getter.Body, classScope), references, bound, EmptyNameSet);
                    }

                    break;
                case SetAccessorDeclarationSyntax setter:
                    if (setter.Name is ComputedPropertyNameSyntax setterComputed)
                    {
                        CollectExpressionReferences(setterComputed.Expression, references, EmptyNameSet, EmptyNameSet);
                    }

                    foreach (var parameter in setter.Parameters)
                    {
                        CollectParameterNameReferences(parameter.Name, references, bound, EmptyNameSet);
                        if (parameter.Type is not null) CollectTypeReferences(parameter.Type, references, bound, EmptyNameSet);
                    }

                    break;
                case ClassIndexSignatureSyntax index:
                    CollectTypeReferences(index.KeyType, references, bound, EmptyNameSet);
                    CollectTypeReferences(index.ValueType, references, bound, EmptyNameSet);
                    break;
            }
        }
    }

    private void CollectFunctionReferences(FunctionDeclarationSyntax declaration, HashSet<string> references)
    {
        var bound = new HashSet<string>(declaration.TypeParameters.Select(static parameter => parameter.Name.Value), StringComparer.Ordinal);
        foreach (var parameter in declaration.TypeParameters)
        {
            if (parameter.Constraint is not null) CollectTypeReferences(parameter.Constraint, references, bound, EmptyNameSet);
            if (parameter.Default is not null) CollectTypeReferences(parameter.Default, references, bound, EmptyNameSet);
        }

        var localValues = new HashSet<string>(StringComparer.Ordinal)
        {
            "arguments",
        };
        foreach (var parameter in declaration.Parameters)
        {
            CollectParameterNameReferences(parameter.Name, references, bound, localValues);
            if (parameter.Name is IdentifierNameSyntax identifier)
            {
                localValues.Add(identifier.Value);
            }

            if (parameter.Type is not null)
            {
                CollectTypeReferences(parameter.Type, references, bound, EmptyNameSet);
            }
        }

        if (declaration.Body is not null)
        {
            var locals = new List<VariableDeclarationSyntax>();
            CollectLocalVariableDeclarations(declaration.Body.Statements, locals);
            foreach (var local in locals)
            {
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    localValues.Add(identifier.Value);
                    if (local.Type is not null)
                    {
                        CollectTypeReferences(local.Type, references, bound, EmptyNameSet);
                    }
                }
            }
        }

        var returnType = declaration.ReturnType is not null
            ? new SyntaxDeclaredType(declaration.ReturnType)
            : InferFunctionReturnTypeWithBindingPatterns(declaration);
        CollectDeclaredTypeReferences(returnType, references, bound, localValues);
    }

    private void CollectTypeElementReferences(TypeElementSyntax member, HashSet<string> references, HashSet<string> bound)
    {
        switch (member)
        {
            case PropertySignatureSyntax property:
                if (property.Name is ComputedPropertyNameSyntax computedProperty)
                {
                    CollectExpressionReferences(computedProperty.Expression, references, EmptyNameSet, bound);
                }

                if (property.Type is not null) CollectTypeReferences(property.Type, references, bound, EmptyNameSet);
                break;
            case IndexSignatureSyntax index:
                CollectTypeReferences(index.KeyType, references, bound, EmptyNameSet);
                CollectTypeReferences(index.ValueType, references, bound, EmptyNameSet);
                break;
            case MethodSignatureSyntax method:
                if (method.Name is ComputedPropertyNameSyntax computedMethod)
                {
                    CollectExpressionReferences(computedMethod.Expression, references, EmptyNameSet, bound);
                }

                CollectSignatureReferences(method.TypeParameters, method.Parameters, method.ReturnType, references, bound);
                break;
            case CallSignatureSyntax call:
                CollectSignatureReferences(call.TypeParameters, call.Parameters, call.ReturnType, references, bound);
                break;
            case ConstructSignatureSyntax construct:
                CollectSignatureReferences(construct.TypeParameters, construct.Parameters, construct.ReturnType, references, bound);
                break;
        }
    }

    private void CollectSignatureReferences(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        HashSet<string> references,
        HashSet<string> outerBound)
    {
        var bound = typeParameters.Count == 0
            ? outerBound
            : new HashSet<string>(outerBound, StringComparer.Ordinal);
        foreach (var typeParameter in typeParameters)
        {
            bound.Add(typeParameter.Name.Value);
            if (typeParameter.Constraint is not null) CollectTypeReferences(typeParameter.Constraint, references, bound, EmptyNameSet);
            if (typeParameter.Default is not null) CollectTypeReferences(typeParameter.Default, references, bound, EmptyNameSet);
        }

        foreach (var parameter in parameters)
        {
            CollectParameterNameReferences(parameter.Name, references, bound, EmptyNameSet);
            if (parameter.Type is not null) CollectTypeReferences(parameter.Type, references, bound, EmptyNameSet);
        }

        if (returnType is not null)
        {
            CollectTypeReferences(returnType, references, bound, EmptyNameSet);
        }
    }

    private void CollectParameterNameReferences(
        NameSyntax name,
        HashSet<string> references,
        HashSet<string> bound,
        HashSet<string> localValues)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computed:
                CollectExpressionReferences(computed.Expression, references, EmptyNameSet, bound);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is ComputedPropertyNameSyntax computedProperty)
                    {
                        CollectExpressionReferences(computedProperty.Expression, references, EmptyNameSet, bound);
                    }

                    CollectParameterNameReferences(element.Name, references, bound, localValues);
                    if (element.Initializer is not null)
                    {
                        CollectExpressionReferences(element.Initializer, references, localValues, bound);
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CollectParameterNameReferences(element.Name, references, bound, localValues);
                    if (element.Initializer is not null)
                    {
                        CollectExpressionReferences(element.Initializer, references, localValues, bound);
                    }
                }

                break;
        }
    }

    private void CollectDeclaredTypeReferences(
        DeclaredType type,
        HashSet<string> references,
        HashSet<string> bound,
        HashSet<string> localValues)
    {
        switch (type)
        {
            case SyntaxDeclaredType syntax:
                CollectTypeReferences(syntax.Syntax, references, bound, localValues);
                break;
            case NamedDeclaredType named:
                if (bound.Contains(named.Name))
                {
                    break;
                }

                if (_sourceFile is not null &&
                    named.SourceFile is not null &&
                    !IsSameSourceFile(_sourceFile, named.SourceFile))
                {
                    if (TryResolveLocalTypeReference(named, _sourceFile, out var localReference, out _))
                    {
                        references.Add(localReference);
                    }
                }
                else
                {
                    references.Add(named.Name);
                    var qualifierEnd = named.Name.IndexOf('.');
                    if (qualifierEnd > 0)
                    {
                        references.Add(named.Name[..qualifierEnd]);
                    }
                }

                break;
            case ModuleNamespaceDeclaredType moduleNamespace:
                if (_sourceFile is not null &&
                    TryResolveModuleNamespaceAlias(_sourceFile, moduleNamespace.File, out var namespaceAlias))
                {
                    references.Add(namespaceAlias);
                }

                break;
            case ArrayDeclaredType array:
                CollectDeclaredTypeReferences(array.ElementType, references, bound, localValues);
                break;
            case PromiseDeclaredType promise:
                CollectDeclaredTypeReferences(promise.ElementType, references, bound, localValues);
                break;
            case ObjectDeclaredType objectType:
                foreach (var property in objectType.Properties)
                {
                    if (property.NameNode is ComputedPropertyNameSyntax computedName)
                    {
                        var owner = SourceFileForNode(computedName);
                        if (owner is not null &&
                            _sourceFile is not null &&
                            IsSameSourceFile(owner, _sourceFile))
                        {
                            CollectExpressionReferences(computedName.Expression, references, localValues, bound);
                        }
                        else if (owner is not null &&
                                 TryResolveExternalComputedKeyReference(
                                     owner,
                                     computedName.Expression,
                                     out _,
                                     out _,
                                     out var accessibleName) &&
                                 accessibleName is not null &&
                                 !localValues.Contains(accessibleName) &&
                                 !bound.Contains(accessibleName))
                        {
                            references.Add(accessibleName);
                        }
                    }

                    CollectDeclaredTypeReferences(property.Type, references, bound, localValues);
                }

                break;
            case UnionDeclaredType union:
                foreach (var constituent in union.Types)
                {
                    CollectDeclaredTypeReferences(constituent, references, bound, localValues);
                }

                break;
            case IntersectionDeclaredType intersection:
                foreach (var constituent in intersection.Types)
                {
                    CollectDeclaredTypeReferences(constituent, references, bound, localValues);
                }

                break;
            case FunctionDeclaredType function:
                var functionBound = new HashSet<string>(bound, StringComparer.Ordinal);
                foreach (var typeParameter in function.TypeParameters) functionBound.Add(typeParameter.Name.Value);
                foreach (var parameter in function.Parameters)
                {
                    if (parameter.Type is not null) CollectTypeReferences(parameter.Type, references, functionBound, localValues);
                }

                CollectDeclaredTypeReferences(function.ReturnType, references, functionBound, localValues);
                break;
        }
    }

    private void CollectTypeReferences(
        TypeSyntax type,
        HashSet<string> references,
        HashSet<string> bound,
        HashSet<string> localValues)
    {
        switch (type)
        {
            case TypeReferenceSyntax reference:
                AddTypeNameReference(reference.TypeName, references, bound);
                foreach (var typeArgument in reference.TypeArguments)
                {
                    CollectTypeReferences(typeArgument, references, bound, localValues);
                }

                break;
            case ArrayTypeSyntax array:
                CollectTypeReferences(array.ElementType, references, bound, localValues);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements) CollectTypeReferences(element, references, bound, localValues);
                break;
            case UnionTypeSyntax union:
                foreach (var constituent in union.Types) CollectTypeReferences(constituent, references, bound, localValues);
                break;
            case IntersectionTypeSyntax intersection:
                foreach (var constituent in intersection.Types) CollectTypeReferences(constituent, references, bound, localValues);
                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectTypeReferences(parenthesized.Type, references, bound, localValues);
                break;
            case OptionalTypeSyntax optional:
                CollectTypeReferences(optional.Type, references, bound, localValues);
                break;
            case RestTypeSyntax rest:
                CollectTypeReferences(rest.Type, references, bound, localValues);
                break;
            case NamedTupleMemberSyntax named:
                CollectTypeReferences(named.Type, references, bound, localValues);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectTypeReferences(typeOperator.Type, references, bound, localValues);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectTypeReferences(keyOf.Type, references, bound, localValues);
                break;
            case IndexedAccessTypeSyntax indexed:
                CollectTypeReferences(indexed.ObjectType, references, bound, localValues);
                CollectTypeReferences(indexed.IndexType, references, bound, localValues);
                break;
            case ConditionalTypeSyntax conditional:
            {
                CollectTypeReferences(conditional.CheckType, references, bound, localValues);
                HashSet<string>? inferNames = null;
                CollectInferNames(conditional.ExtendsType, ref inferNames);
                CollectTypeReferences(conditional.ExtendsType, references, bound, localValues);
                var trueBound = inferNames is null
                    ? bound
                    : new HashSet<string>(bound, StringComparer.Ordinal);
                if (inferNames is not null)
                {
                    trueBound.UnionWith(inferNames);
                }

                CollectTypeReferences(conditional.TrueType, references, trueBound, localValues);
                CollectTypeReferences(conditional.FalseType, references, bound, localValues);
                break;
            }
            case InferTypeSyntax infer:
                if (infer.Constraint is not null) CollectTypeReferences(infer.Constraint, references, bound, localValues);
                break;
            case MappedTypeSyntax mapped:
            {
                var mappedBound = new HashSet<string>(bound, StringComparer.Ordinal) { mapped.TypeParameterName.Value };
                CollectTypeReferences(mapped.Constraint, references, mappedBound, localValues);
                if (mapped.NameType is not null) CollectTypeReferences(mapped.NameType, references, mappedBound, localValues);
                if (mapped.Type is not null) CollectTypeReferences(mapped.Type, references, mappedBound, localValues);
                break;
            }
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    CollectTypeElementReferences(member, references, bound);
                }

                break;
            case TypeQuerySyntax query:
                if (!localValues.Contains(query.ExpressionName.Value) && !bound.Contains(query.ExpressionName.Value))
                {
                    references.Add(query.ExpressionName.Value);
                }

                foreach (var typeArgument in query.TypeArguments) CollectTypeReferences(typeArgument, references, bound, localValues);
                break;
            case TypePredicateSyntax predicate:
                if (predicate.Type is not null) CollectTypeReferences(predicate.Type, references, bound, localValues);
                break;
            case ImportTypeSyntax importType:
                foreach (var typeArgument in importType.TypeArguments) CollectTypeReferences(typeArgument, references, bound, localValues);
                break;
            case TemplateLiteralTypeSyntax template:
                foreach (var span in template.Spans) CollectTypeReferences(span.Type, references, bound, localValues);
                break;
            case FunctionTypeSyntax function:
            {
                var functionBound = function.TypeParameters.Count == 0
                    ? bound
                    : new HashSet<string>(bound, StringComparer.Ordinal);
                foreach (var typeParameter in function.TypeParameters)
                {
                    functionBound.Add(typeParameter.Name.Value);
                    if (typeParameter.Constraint is not null) CollectTypeReferences(typeParameter.Constraint, references, functionBound, localValues);
                    if (typeParameter.Default is not null) CollectTypeReferences(typeParameter.Default, references, functionBound, localValues);
                }

                foreach (var parameter in function.Parameters)
                {
                    if (parameter.Type is not null) CollectTypeReferences(parameter.Type, references, functionBound, localValues);
                }

                if (function.ReturnType is not null) CollectTypeReferences(function.ReturnType, references, functionBound, localValues);
                break;
            }
        }
    }

    private static void CollectInferNames(TypeSyntax type, ref HashSet<string>? names)
    {
        switch (type)
        {
            case InferTypeSyntax infer:
                (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(infer.Name.Value);
                break;
            case ArrayTypeSyntax array:
                CollectInferNames(array.ElementType, ref names);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements) CollectInferNames(element, ref names);
                break;
            case UnionTypeSyntax union:
                foreach (var constituent in union.Types) CollectInferNames(constituent, ref names);
                break;
            case IntersectionTypeSyntax intersection:
                foreach (var constituent in intersection.Types) CollectInferNames(constituent, ref names);
                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectInferNames(parenthesized.Type, ref names);
                break;
            case OptionalTypeSyntax optional:
                CollectInferNames(optional.Type, ref names);
                break;
            case RestTypeSyntax rest:
                CollectInferNames(rest.Type, ref names);
                break;
            case NamedTupleMemberSyntax named:
                CollectInferNames(named.Type, ref names);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectInferNames(typeOperator.Type, ref names);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectInferNames(keyOf.Type, ref names);
                break;
            case IndexedAccessTypeSyntax indexed:
                CollectInferNames(indexed.ObjectType, ref names);
                CollectInferNames(indexed.IndexType, ref names);
                break;
            case TypeReferenceSyntax reference:
                foreach (var typeArgument in reference.TypeArguments) CollectInferNames(typeArgument, ref names);
                break;
        }
    }

    private static void AddTypeNameReference(NameSyntax name, HashSet<string> references, HashSet<string> bound)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (!bound.Contains(identifier.Value)) references.Add(identifier.Value);
                break;
            case QualifiedNameSyntax qualified:
                AddTypeNameReference(qualified.Left, references, bound);
                break;
        }
    }

    private HashSet<string> CollectExpressionReferences(ExpressionSyntax expression)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectExpressionReferences(expression, references, EmptyNameSet, EmptyNameSet);
        return references;
    }

    private void CollectExpressionReferences(
        ExpressionSyntax expression,
        HashSet<string> references,
        HashSet<string> boundValues,
        HashSet<string> boundTypes)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                if (!boundValues.Contains(identifier.Value)) references.Add(identifier.Value);
                break;
            case PropertyAccessExpressionSyntax access:
                CollectExpressionReferences(access.Expression, references, boundValues, boundTypes);
                break;
            case ElementAccessExpressionSyntax element:
                CollectExpressionReferences(element.Expression, references, boundValues, boundTypes);
                CollectExpressionReferences(element.ArgumentExpression, references, boundValues, boundTypes);
                break;
            case CallExpressionSyntax call:
                CollectExpressionReferences(call.Expression, references, boundValues, boundTypes);
                foreach (var argument in call.Arguments) CollectExpressionReferences(argument, references, boundValues, boundTypes);
                foreach (var typeArgument in call.TypeArguments) CollectTypeReferences(typeArgument, references, boundTypes, EmptyNameSet);
                break;
            case NewExpressionSyntax newExpression:
                CollectExpressionReferences(newExpression.Expression, references, boundValues, boundTypes);
                foreach (var argument in newExpression.Arguments) CollectExpressionReferences(argument, references, boundValues, boundTypes);
                foreach (var typeArgument in newExpression.TypeArguments) CollectTypeReferences(typeArgument, references, boundTypes, EmptyNameSet);
                break;
            case BinaryExpressionSyntax binary:
                CollectExpressionReferences(binary.Left, references, boundValues, boundTypes);
                CollectExpressionReferences(binary.Right, references, boundValues, boundTypes);
                break;
            case AssignmentExpressionSyntax assignment:
                CollectExpressionReferences(assignment.Left, references, boundValues, boundTypes);
                CollectExpressionReferences(assignment.Right, references, boundValues, boundTypes);
                break;
            case ConditionalExpressionSyntax conditional:
                CollectExpressionReferences(conditional.Condition, references, boundValues, boundTypes);
                CollectExpressionReferences(conditional.WhenTrue, references, boundValues, boundTypes);
                CollectExpressionReferences(conditional.WhenFalse, references, boundValues, boundTypes);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                CollectExpressionReferences(prefix.Operand, references, boundValues, boundTypes);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                CollectExpressionReferences(postfix.Operand, references, boundValues, boundTypes);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectExpressionReferences(parenthesized.Expression, references, boundValues, boundTypes);
                break;
            case NonNullExpressionSyntax nonNull:
                CollectExpressionReferences(nonNull.Expression, references, boundValues, boundTypes);
                break;
            case AsExpressionSyntax asExpression:
                CollectExpressionReferences(asExpression.Expression, references, boundValues, boundTypes);
                if (asExpression.Kind != SyntaxKind.SatisfiesExpression) CollectTypeReferences(asExpression.Type, references, boundTypes, EmptyNameSet);
                break;
            case TypeAssertionExpressionSyntax assertion:
                CollectExpressionReferences(assertion.Expression, references, boundValues, boundTypes);
                CollectTypeReferences(assertion.Type, references, boundTypes, EmptyNameSet);
                break;
            case SpreadElementSyntax spread:
                CollectExpressionReferences(spread.Expression, references, boundValues, boundTypes);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) CollectExpressionReferences(element, references, boundValues, boundTypes);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax propertyAssignment:
                            if (propertyAssignment.Name is ComputedPropertyNameSyntax computed)
                            {
                                CollectExpressionReferences(computed.Expression, references, boundValues, boundTypes);
                            }

                            CollectExpressionReferences(propertyAssignment.Initializer, references, boundValues, boundTypes);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            if (!boundValues.Contains(shorthand.Name.Value)) references.Add(shorthand.Name.Value);
                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            CollectExpressionReferences(spreadAssignment.Expression, references, boundValues, boundTypes);
                            break;
                    }
                }

                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) CollectExpressionReferences(span.Expression, references, boundValues, boundTypes);
                break;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                CollectExpressionReferences(taggedTemplate.Tag, references, boundValues, boundTypes);
                CollectExpressionReferences(taggedTemplate.Template, references, boundValues, boundTypes);
                break;
            case ArrowFunctionSyntax arrow:
            {
                var innerBound = new HashSet<string>(boundValues, StringComparer.Ordinal);
                foreach (var parameter in arrow.Parameters)
                {
                    if (parameter.Name is IdentifierNameSyntax identifier) innerBound.Add(identifier.Value);
                    if (parameter.Initializer is not null) CollectExpressionReferences(parameter.Initializer, references, boundValues, boundTypes);
                }

                if (arrow.Body is ExpressionSyntax bodyExpression) CollectExpressionReferences(bodyExpression, references, innerBound, boundTypes);
                break;
            }
            case FunctionExpressionSyntax functionExpression:
            {
                var innerBound = new HashSet<string>(boundValues, StringComparer.Ordinal);
                foreach (var parameter in functionExpression.Declaration.Parameters)
                {
                    if (parameter.Name is IdentifierNameSyntax identifier) innerBound.Add(identifier.Value);
                }

                if (functionExpression.Declaration.Body is not null)
                {
                    foreach (var statement in functionExpression.Declaration.Body.Statements)
                    {
                        CollectStatementExpressionReferences(statement, references, innerBound, boundTypes);
                    }
                }

                break;
            }
        }
    }

    private void CollectStatementExpressionReferences(
        StatementSyntax statement,
        HashSet<string> references,
        HashSet<string> boundValues,
        HashSet<string> boundTypes)
    {
        switch (statement)
        {
            case ExpressionStatementSyntax expressionStatement:
                CollectExpressionReferences(expressionStatement.Expression, references, boundValues, boundTypes);
                break;
            case ReturnStatementSyntax returnStatement when returnStatement.Expression is not null:
                CollectExpressionReferences(returnStatement.Expression, references, boundValues, boundTypes);
                break;
            case BlockSyntax block:
                foreach (var child in block.Statements) CollectStatementExpressionReferences(child, references, boundValues, boundTypes);
                break;
        }
    }
}
