using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private enum DeclarationNameVisibility
    {
        Unknown,
        Visible,
        Private,
    }

    private sealed class DeclarationScopeVisibility(DeclarationScopeVisibility? outer)
    {
        public DeclarationScopeVisibility? Outer { get; } = outer;

        public HashSet<string> VisibleValues { get; } = new(StringComparer.Ordinal);

        public HashSet<string> PrivateValues { get; } = new(StringComparer.Ordinal);

        public bool HasPrivateValuesInChain { get; private set; }

        public void FinalizePrivateValues()
        {
            PrivateValues.ExceptWith(VisibleValues);
            HasPrivateValuesInChain = PrivateValues.Count > 0 || Outer?.HasPrivateValuesInChain == true;
        }

        public DeclarationNameVisibility Lookup(string name)
        {
            if (VisibleValues.Contains(name))
            {
                return DeclarationNameVisibility.Visible;
            }

            if (PrivateValues.Contains(name))
            {
                return DeclarationNameVisibility.Private;
            }

            return Outer?.Lookup(name) ?? DeclarationNameVisibility.Unknown;
        }
    }

    private DeclarationScopeVisibility? _currentDeclarationScope;

    /// <summary>
    /// Runs the declaration-visibility part of declaration emit without writing output. The
    /// pinned command-line pipeline reports declaration diagnostics for <c>--noEmit</c> when a
    /// declaration mode is enabled and the earlier phases found no errors.
    /// </summary>
    internal void ReportNoEmitDeclarationDiagnostics(SourceFileSyntax sourceFile)
    {
        if (_diagnostics is null)
        {
            return;
        }

        _sourceFile = sourceFile;
        var rootScope = CreateScopeVisibilityIfNeeded(
            sourceFile.Statements,
            isGlobalScript: !sourceFile.IsExternalModule,
            isAmbientScope: false,
            outer: null);

        if (!sourceFile.IsExternalModule)
        {
            for (var i = 0; i < sourceFile.Statements.Count; i++)
            {
                CheckEmittedStatementVisibility(sourceFile.Statements[i], rootScope, ambientNamespace: false);
            }

            return;
        }

        if (CanEmitExternalModuleDirectly(sourceFile))
        {
            for (var i = 0; i < sourceFile.Statements.Count; i++)
            {
                if (IsDeclarationStatement(sourceFile.Statements[i]))
                {
                    CheckEmittedStatementVisibility(sourceFile.Statements[i], rootScope, ambientNamespace: false);
                }
            }

            return;
        }

        SelectExternalModuleStatementsForVisibility(sourceFile);
        for (var i = 0; i < sourceFile.Statements.Count; i++)
        {
            var statement = sourceFile.Statements[i];
            if (_selectedStatements.Contains(statement) && IsDeclarationStatement(statement))
            {
                CheckEmittedStatementVisibility(statement, rootScope, ambientNamespace: false);
            }
        }
    }

    private static DeclarationScopeVisibility CreateScopeVisibility(
        IReadOnlyList<StatementSyntax> statements,
        bool isGlobalScript,
        bool isAmbientScope,
        DeclarationScopeVisibility? outer)
    {
        var scope = new DeclarationScopeVisibility(outer);
        var scopedVars = new List<ModuleScopedVarDeclaration>();
        ModuleScopeVarScanner.Collect(statements, isGlobalScript, isAmbientScope, scopedVars);
        for (var i = 0; i < scopedVars.Count; i++)
        {
            var item = scopedVars[i];
            AddBoundNames(item.Declaration.Name, item.IsDeclarationVisible ? scope.VisibleValues : scope.PrivateValues);
        }

        for (var i = 0; i < statements.Count; i++)
        {
            switch (statements[i])
            {
                case VariableStatementSyntax variable
                    when variable.DeclarationList.DeclarationKind != SyntaxKind.VarKeyword:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        AddBoundNames(declaration.Name, scope.VisibleValues);
                    }

                    break;
                case FunctionDeclarationSyntax function when function.Name.Span.Length > 0:
                    scope.VisibleValues.Add(function.Name.Value);
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    scope.VisibleValues.Add(className.Value);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    scope.VisibleValues.Add(enumDeclaration.Name.Value);
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax moduleName }:
                    scope.VisibleValues.Add(moduleName.Value);
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    scope.VisibleValues.Add(importEquals.Name.Value);
                    break;
                case ImportDeclarationSyntax import:
                    AddImportNames(import, scope.VisibleValues);
                    break;
            }
        }

        scope.FinalizePrivateValues();
        return scope;
    }

    private static DeclarationScopeVisibility? CreateScopeVisibilityIfNeeded(
        IReadOnlyList<StatementSyntax> statements,
        bool isGlobalScript,
        bool isAmbientScope,
        DeclarationScopeVisibility? outer)
    {
        if (outer is null &&
            !ModuleScopeVarScanner.HasPrivateVarDeclaration(statements, isGlobalScript, isAmbientScope))
        {
            return null;
        }

        var scope = CreateScopeVisibility(statements, isGlobalScript, isAmbientScope, outer);
        return scope.HasPrivateValuesInChain ? scope : null;
    }

    private static void AddImportNames(ImportDeclarationSyntax import, HashSet<string> names)
    {
        if (import.DefaultImport is { } defaultImport)
        {
            names.Add(defaultImport.Value);
        }

        if (import.NamespaceImport is { } namespaceImport)
        {
            names.Add(namespaceImport.Value);
        }

        for (var i = 0; i < import.NamedImports.Count; i++)
        {
            names.Add(import.NamedImports[i].LocalName.Value);
        }
    }

    private static void AddBoundNames(NameSyntax name, HashSet<string> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (!string.IsNullOrEmpty(identifier.Value))
                {
                    names.Add(identifier.Value);
                }

                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    AddBoundNames(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    AddBoundNames(element.Name, names);
                }

                break;
        }
    }

    private void SelectExternalModuleStatementsForVisibility(SourceFileSyntax sourceFile)
    {
        _selectedStatements.EnsureCapacity(Math.Max(16, sourceFile.Statements.Count));
        BuildDeclarationIndex(sourceFile);

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportEqualsDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    break;
                case ExportDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    _hasScopeMarker = true;
                    break;
                case ExportAssignmentSyntax:
                    _selectedStatements.Add(statement);
                    _hasScopeMarker = true;
                    break;
                case NamespaceExportDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    break;
                default:
                    if (HasExportModifier(statement) || IsAmbientModuleDeclaration(statement))
                    {
                        SelectStatement(statement);
                    }

                    break;
            }
        }

        if (_localExportNamesStorage is { } localExportNames)
        {
            foreach (var exportName in localExportNames)
            {
                SelectName(exportName);
            }
        }

        if (_hasScopeMarker)
        {
            foreach (var selected in _selectedStatements.ToArray())
            {
                if (selected is ExportAssignmentSyntax assignment &&
                    !(assignment.Expression is PropertyAccessExpressionSyntax &&
                      ShouldExpandDefaultExport(assignment.Expression, out _)))
                {
                    SelectNames(CollectExpressionReferences(assignment.Expression));
                }
                else if (selected is ExportDeclarationSyntax exportDeclaration && exportDeclaration.ModuleSpecifier is null)
                {
                    foreach (var specifier in exportDeclaration.NamedExports)
                    {
                        SelectName(specifier.LocalName.Value);
                    }
                }
            }
        }

        var needsReferenceClosure = _importBindingsByNameStorage is not null;
        if (!needsReferenceClosure)
        {
            foreach (var entry in _declarationsByName.Values)
            {
                if (!entry.AllStatementsSelectedAndPure(_selectedStatements))
                {
                    needsReferenceClosure = true;
                    break;
                }
            }
        }

        if (!needsReferenceClosure)
        {
            return;
        }

        var queue = new Queue<StatementSyntax>();
        _queuedStatements.Clear();
        foreach (var selected in _selectedStatements)
        {
            if (_queuedStatements.Add(selected))
            {
                queue.Enqueue(selected);
            }
        }

        var statementReferences = _statementReferences;
        while (queue.Count > 0)
        {
            var statement = queue.Dequeue();
            statementReferences.Clear();
            CollectStatementReferences(statement, statementReferences);
            foreach (var reference in statementReferences)
            {
                var before = _selectedStatements.Count;
                SelectName(reference);
                if (_selectedStatements.Count == before)
                {
                    continue;
                }

                foreach (var added in _selectedStatements)
                {
                    if (_queuedStatements.Add(added))
                    {
                        queue.Enqueue(added);
                    }
                }
            }
        }
    }

    private void CheckEmittedStatementVisibility(
        StatementSyntax statement,
        DeclarationScopeVisibility? scope,
        bool ambientNamespace)
    {
        switch (statement)
        {
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    ReportVariableDeclarationPrivateNames(declaration, scope);
                }

                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                CheckModuleDeclarationVisibility(moduleDeclaration, scope, ambientNamespace);
                break;
        }

        CheckEmittedStatementSerialization(statement);
    }

    private void CheckModuleDeclarationVisibility(
        ModuleDeclarationSyntax declaration,
        DeclarationScopeVisibility? outerScope,
        bool ambientNamespace)
    {
        var ambient = ambientNamespace ||
                      (declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
                      declaration.Keyword == SyntaxKind.GlobalKeyword ||
                      declaration.Name is not IdentifierNameSyntax;
        if (declaration.Body is ModuleDeclarationSyntax nested)
        {
            CheckModuleDeclarationVisibility(nested, outerScope, ambient);
            return;
        }

        if (declaration.Body is not ModuleBlockSyntax block)
        {
            return;
        }

        var blockScope = CreateScopeVisibilityIfNeeded(
            block.Statements,
            isGlobalScript: false,
            isAmbientScope: ambient,
            outer: outerScope);
        if (ambient)
        {
            foreach (var statement in block.Statements)
            {
                if (IsDeclarationStatement(statement))
                {
                    CheckEmittedStatementVisibility(statement, blockScope, ambientNamespace: true);
                }
            }

            return;
        }

        var selected = SelectNamespaceMembers(block.Statements, out _);
        foreach (var statement in block.Statements)
        {
            if (selected.Contains(statement) && IsDeclarationStatement(statement))
            {
                CheckEmittedStatementVisibility(statement, blockScope, ambientNamespace: false);
            }
        }
    }

    private void ReportVariableDeclarationPrivateNames(
        VariableDeclarationSyntax declaration,
        DeclarationScopeVisibility? scope)
    {
        if (_diagnostics is null ||
            scope is null ||
            declaration.Type is not { } declaredType ||
            !scope.HasPrivateValuesInChain)
        {
            return;
        }

        var declarationName = declaration.Name is IdentifierNameSyntax identifier
            ? identifier.Value
            : declaration.Name.Source.ToString(declaration.Name.Span);
        CheckTypeForPrivateNames(declaredType, scope, declarationName, localValues: null);
    }

    private void CheckTypeForPrivateNames(
        TypeSyntax type,
        DeclarationScopeVisibility scope,
        string declarationName,
        HashSet<string>? localValues)
    {
        switch (type)
        {
            case TypeQuerySyntax query:
                var root = GetRootIdentifier(query.ExpressionName);
                if (root is not null &&
                    !ContainsLocalValue(localValues, root.Value) &&
                    scope.Lookup(root.Value) == DeclarationNameVisibility.Private)
                {
                    _diagnostics!.ReportError(
                        _sourceFile.Source,
                        root.Span,
                        4025,
                        DiagnosticMessages.Format(4025, declarationName, root.Value));
                }

                foreach (var typeArgument in query.TypeArguments)
                {
                    CheckTypeForPrivateNames(typeArgument, scope, declarationName, localValues);
                }

                break;
            case TypeReferenceSyntax reference:
                foreach (var typeArgument in reference.TypeArguments)
                {
                    CheckTypeForPrivateNames(typeArgument, scope, declarationName, localValues);
                }

                break;
            case ArrayTypeSyntax array:
                CheckTypeForPrivateNames(array.ElementType, scope, declarationName, localValues);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                {
                    CheckTypeForPrivateNames(element, scope, declarationName, localValues);
                }

                break;
            case UnionTypeSyntax union:
                foreach (var constituent in union.Types)
                {
                    CheckTypeForPrivateNames(constituent, scope, declarationName, localValues);
                }

                break;
            case IntersectionTypeSyntax intersection:
                foreach (var constituent in intersection.Types)
                {
                    CheckTypeForPrivateNames(constituent, scope, declarationName, localValues);
                }

                break;
            case ParenthesizedTypeSyntax parenthesized:
                CheckTypeForPrivateNames(parenthesized.Type, scope, declarationName, localValues);
                break;
            case OptionalTypeSyntax optional:
                CheckTypeForPrivateNames(optional.Type, scope, declarationName, localValues);
                break;
            case RestTypeSyntax rest:
                CheckTypeForPrivateNames(rest.Type, scope, declarationName, localValues);
                break;
            case NamedTupleMemberSyntax namedTuple:
                CheckTypeForPrivateNames(namedTuple.Type, scope, declarationName, localValues);
                break;
            case TypeOperatorSyntax typeOperator:
                CheckTypeForPrivateNames(typeOperator.Type, scope, declarationName, localValues);
                break;
            case KeyOfTypeSyntax keyOf:
                CheckTypeForPrivateNames(keyOf.Type, scope, declarationName, localValues);
                break;
            case IndexedAccessTypeSyntax indexed:
                CheckTypeForPrivateNames(indexed.ObjectType, scope, declarationName, localValues);
                CheckTypeForPrivateNames(indexed.IndexType, scope, declarationName, localValues);
                break;
            case ConditionalTypeSyntax conditional:
                CheckTypeForPrivateNames(conditional.CheckType, scope, declarationName, localValues);
                CheckTypeForPrivateNames(conditional.ExtendsType, scope, declarationName, localValues);
                CheckTypeForPrivateNames(conditional.TrueType, scope, declarationName, localValues);
                CheckTypeForPrivateNames(conditional.FalseType, scope, declarationName, localValues);
                break;
            case InferTypeSyntax infer:
                if (infer.Constraint is not null)
                {
                    CheckTypeForPrivateNames(infer.Constraint, scope, declarationName, localValues);
                }

                break;
            case MappedTypeSyntax mapped:
                CheckTypeForPrivateNames(mapped.Constraint, scope, declarationName, localValues);
                if (mapped.NameType is not null)
                {
                    CheckTypeForPrivateNames(mapped.NameType, scope, declarationName, localValues);
                }

                if (mapped.Type is not null)
                {
                    CheckTypeForPrivateNames(mapped.Type, scope, declarationName, localValues);
                }

                break;
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    CheckTypeElementForPrivateNames(member, scope, declarationName, localValues);
                }

                break;
            case FunctionTypeSyntax function:
                CheckTypeParametersForPrivateNames(function.TypeParameters, scope, declarationName, localValues);
                foreach (var parameter in function.Parameters)
                {
                    if (parameter.Type is not null)
                    {
                        CheckTypeForPrivateNames(parameter.Type, scope, declarationName, localValues);
                    }
                }

                if (function.ReturnType is not null)
                {
                    var functionLocals = AddParameterNames(localValues, function.Parameters);
                    CheckTypeForPrivateNames(function.ReturnType, scope, declarationName, functionLocals);
                }

                break;
            case TypePredicateSyntax predicate:
                if (predicate.Type is not null)
                {
                    CheckTypeForPrivateNames(predicate.Type, scope, declarationName, localValues);
                }

                break;
            case ImportTypeSyntax importType:
                if (importType.Attributes is not null)
                {
                    CheckTypeForPrivateNames(importType.Attributes, scope, declarationName, localValues);
                }

                foreach (var typeArgument in importType.TypeArguments)
                {
                    CheckTypeForPrivateNames(typeArgument, scope, declarationName, localValues);
                }

                break;
            case TemplateLiteralTypeSyntax template:
                foreach (var span in template.Spans)
                {
                    CheckTypeForPrivateNames(span.Type, scope, declarationName, localValues);
                }

                break;
        }
    }

    private void CheckTypeElementForPrivateNames(
        TypeElementSyntax member,
        DeclarationScopeVisibility scope,
        string declarationName,
        HashSet<string>? localValues)
    {
        switch (member)
        {
            case PropertySignatureSyntax property:
                if (property.Type is not null)
                {
                    CheckTypeForPrivateNames(property.Type, scope, declarationName, localValues);
                }

                break;
            case MethodSignatureSyntax method:
                CheckSignatureForPrivateNames(
                    method.TypeParameters,
                    method.Parameters,
                    method.ReturnType,
                    scope,
                    declarationName,
                    localValues);
                break;
            case CallSignatureSyntax call:
                CheckSignatureForPrivateNames(
                    call.TypeParameters,
                    call.Parameters,
                    call.ReturnType,
                    scope,
                    declarationName,
                    localValues);
                break;
            case ConstructSignatureSyntax construct:
                CheckSignatureForPrivateNames(
                    construct.TypeParameters,
                    construct.Parameters,
                    construct.ReturnType,
                    scope,
                    declarationName,
                    localValues);
                break;
            case IndexSignatureSyntax index:
                CheckTypeForPrivateNames(index.KeyType, scope, declarationName, localValues);
                CheckTypeForPrivateNames(index.ValueType, scope, declarationName, localValues);
                break;
        }
    }

    private void CheckSignatureForPrivateNames(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        DeclarationScopeVisibility scope,
        string declarationName,
        HashSet<string>? localValues)
    {
        CheckTypeParametersForPrivateNames(typeParameters, scope, declarationName, localValues);
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].Type is { } parameterType)
            {
                CheckTypeForPrivateNames(parameterType, scope, declarationName, localValues);
            }
        }

        if (returnType is not null)
        {
            var signatureLocals = AddParameterNames(localValues, parameters);
            CheckTypeForPrivateNames(returnType, scope, declarationName, signatureLocals);
        }
    }

    private void CheckTypeParametersForPrivateNames(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        DeclarationScopeVisibility scope,
        string declarationName,
        HashSet<string>? localValues)
    {
        for (var i = 0; i < typeParameters.Count; i++)
        {
            var parameter = typeParameters[i];
            if (parameter.Constraint is not null)
            {
                CheckTypeForPrivateNames(parameter.Constraint, scope, declarationName, localValues);
            }

            if (parameter.Default is not null)
            {
                CheckTypeForPrivateNames(parameter.Default, scope, declarationName, localValues);
            }
        }
    }

    private static HashSet<string> AddParameterNames(
        HashSet<string>? localValues,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        var result = localValues is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(localValues, StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            AddBoundNames(parameters[i].Name, result);
        }

        return result;
    }

    private static bool ContainsLocalValue(HashSet<string>? localValues, string name) =>
        localValues is not null && localValues.Contains(name);

    private static IdentifierNameSyntax? GetRootIdentifier(NameSyntax name) =>
        name switch
        {
            IdentifierNameSyntax identifier => identifier,
            QualifiedNameSyntax qualified => GetRootIdentifier(qualified.Left),
            _ => null,
        };
}

