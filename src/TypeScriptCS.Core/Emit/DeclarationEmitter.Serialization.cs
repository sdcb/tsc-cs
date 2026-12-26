using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private const int SerializationDiagnosticDepthLimit = 32;

    private void CheckEmittedStatementSerialization(StatementSyntax statement)
    {
        if (_diagnostics is null)
        {
            return;
        }

        switch (statement)
        {
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    CheckVariableDeclarationSerialization(variableStatement, declaration);
                }

                break;
            case FunctionDeclarationSyntax function:
                CheckFunctionDeclarationSerialization(function);
                break;
            case ClassDeclarationSyntax classDeclaration:
                CheckClassDeclarationSerialization(classDeclaration);
                break;
        }
    }

    private void CheckVariableDeclarationSerialization(
        VariableStatementSyntax statement,
        VariableDeclarationSyntax declaration)
    {
        if (_diagnostics is null ||
            declaration.Type is not null ||
            declaration.Name is not IdentifierNameSyntax)
        {
            return;
        }

        var inferred = InferVariableDeclarationType(declaration, scope: null);
        string? exportedVariableName = null;
        if (_sourceFile is { IsExternalModule: true } &&
            (statement.Modifiers & SyntaxModifiers.Export) != 0 &&
            declaration.Name is IdentifierNameSyntax identifier)
        {
            exportedVariableName = identifier.Value;
        }

        CheckSerializedType(inferred, declaration.Name.Span, exportedVariableName);
    }

    private void CheckFunctionDeclarationSerialization(FunctionDeclarationSyntax declaration)
    {
        if (_diagnostics is null ||
            declaration.ReturnType is not null ||
            declaration.Body is null)
        {
            return;
        }

        var returnType = InferFunctionReturnTypeWithBindingPatterns(declaration);
        var span = declaration.Name.Span.Length > 0 ? declaration.Name.Span : declaration.Span;
        CheckSerializedType(returnType, span);
    }

    private void CheckClassDeclarationSerialization(ClassDeclarationSyntax declaration)
    {
        if (_diagnostics is null)
        {
            return;
        }

        var classScope = new InferenceScope { ClassDeclaration = declaration };
        foreach (var member in declaration.Members)
        {
            if (IsPrivateIdentifierMember(member))
            {
                continue;
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Private) == 0:
                    if (property.Type is null)
                    {
                        var propertyType = property.Initializer is not null
                            ? InferExpressionType(property.Initializer, classScope)
                            : new KeywordDeclaredType("any");
                        CheckSerializedType(propertyType, property.Name.Span);
                    }

                    break;
                case MethodDeclarationSyntax method when (method.Modifiers & SyntaxModifiers.Private) == 0:
                    if (method.ReturnType is null)
                    {
                        CheckSerializedType(InferMethodReturnType(method, classScope), method.Name.Span);
                    }

                    break;
                case GetAccessorDeclarationSyntax getter when (getter.Modifiers & SyntaxModifiers.Private) == 0:
                    if (getter.ReturnType is null)
                    {
                        CheckSerializedType(InferGetterReturnType(declaration, getter, classScope), getter.Name.Span);
                    }

                    break;
            }
        }
    }

    private void CheckSerializedType(
        DeclaredType type,
        TextSpan span,
        string? exportedVariableName = null) =>
        CheckSerializedType(type, span, depth: 0, exportedVariableName);

    private void CheckSerializedType(
        DeclaredType type,
        TextSpan span,
        int depth,
        string? exportedVariableName)
    {
        if (_diagnostics is null || depth > SerializationDiagnosticDepthLimit)
        {
            return;
        }

        switch (type)
        {
            case ObjectDeclaredType objectType:
                foreach (var property in objectType.Properties)
                {
                    if (property.NonSerializablePropertyName is { } propertyName)
                    {
                        _diagnostics.ReportError(
                            _sourceFile.Source,
                            span,
                            4118,
                            DiagnosticMessages.Format(4118, propertyName));
                    }

                    if (exportedVariableName is not null &&
                        property.NameNode is ComputedPropertyNameSyntax computedName &&
                        SourceFileForNode(computedName) is { } owner &&
                        TryResolveExternalComputedKeyReference(
                            owner,
                            computedName.Expression,
                            out var rootName,
                            out var symbol,
                            out var accessibleName) &&
                        symbol is not null &&
                        accessibleName is null)
                    {
                        var moduleName = "\"" + GetExternalModuleDiagnosticName(symbol.File) + "\"";
                        _diagnostics.ReportError(
                            _sourceFile.Source,
                            span,
                            4023,
                            DiagnosticMessages.Format(4023, exportedVariableName, rootName, moduleName));
                    }

                    CheckSerializedType(property.Type, span, depth + 1, exportedVariableName);
                }

                break;
            case ArrayDeclaredType array:
                CheckSerializedType(array.ElementType, span, depth + 1, exportedVariableName);
                break;
            case PromiseDeclaredType promise:
                CheckSerializedType(promise.ElementType, span, depth + 1, exportedVariableName);
                break;
            case TupleDeclaredType tuple:
                foreach (var element in tuple.Types)
                {
                    CheckSerializedType(element, span, depth + 1, exportedVariableName);
                }

                break;
            case UnionDeclaredType union:
                foreach (var constituent in union.Types)
                {
                    CheckSerializedType(constituent, span, depth + 1, exportedVariableName);
                }

                break;
            case IntersectionDeclaredType intersection:
                foreach (var constituent in intersection.Types)
                {
                    CheckSerializedType(constituent, span, depth + 1, exportedVariableName);
                }

                break;
            case FunctionDeclaredType function:
                CheckSerializedType(function.ReturnType, span, depth + 1, exportedVariableName);
                break;
            case SyntaxDeclaredType { Syntax: TypeQuerySyntax query }:
            {
                var owner = SourceFileForNode(query) ?? _sourceFile;
                var resolved = ConvertExternalTypeQuery(query, owner);
                if (resolved is SyntaxDeclaredType { Syntax: var resolvedSyntax } &&
                    ReferenceEquals(resolvedSyntax, query))
                {
                    return;
                }

                CheckSerializedType(resolved, span, depth + 1, exportedVariableName);
                break;
            }
        }
    }
}
