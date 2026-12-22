using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private void CheckClassDeclarations()
    {
        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassDeclarationStatement(statement);
        }
    }

    private void CheckClassDeclarationStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                CheckClassDeclaration(classDeclaration);
                break;
            case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                foreach (var nested in moduleBlock.Statements)
                {
                    CheckClassDeclarationStatement(nested);
                }

                break;
        }
    }

    private void CheckClassDeclaration(ClassDeclarationSyntax declaration)
    {
        if ((declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
        {
            return;
        }

        var assignedInConstructor = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Body is not null)
            {
                CollectThisAssignments(constructor.Body, assignedInConstructor);
            }
        }

        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                property.IsOptional ||
                property.HasExclamation ||
                property.Initializer is not null ||
                property.Type is null)
            {
                continue;
            }

            var propertyType = TypeRelations.Materialize(_resolver.ResolveType(property.Type, typeEnvironment));
            if (propertyType.IsAny || propertyType is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            var propertyName = Unquote(property.Name.Value);
            if (assignedInConstructor.Contains(propertyName))
            {
                continue;
            }

            Report(property.Name.Span, 2564, DiagnosticMessages.Format(2564, propertyName));
        }

        CheckAbstractMemberImplementations(declaration);

        foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.Body is null ||
                (method.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            var methodName = method.Name is IdentifierNameSyntax identifierName
                ? identifierName
                : new IdentifierNameSyntax(method.Source, method.Name.Span);
            var function = new FunctionDeclarationSyntax(
                method.Source,
                method.Span,
                method.Modifiers,
                method.IsGenerator,
                methodName,
                method.TypeParameters,
                method.Parameters,
                method.ReturnType,
                method.Body);
            CheckFunctionDeclaration(function, typeEnvironment);
        }
    }

    private void CheckAbstractMemberImplementations(ClassDeclarationSyntax declaration)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            return;
        }

        var baseHeritage = declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (baseHeritage?.Expression is not IdentifierExpressionSyntax baseIdentifier ||
            !_types.TryGetValue(baseIdentifier.Value, out var baseTypeSymbol) ||
            baseTypeSymbol is not ClassSymbol baseClassSymbol ||
            (baseClassSymbol.Declaration.Modifiers & SyntaxModifiers.Abstract) == 0)
        {
            return;
        }

        var abstractMembers = new List<string>();
        CollectAbstractMembers(baseClassSymbol.Declaration, abstractMembers, new HashSet<ClassDeclarationSyntax>(ReferenceEqualityComparer.Instance));
        if (abstractMembers.Count == 0)
        {
            return;
        }

        var implemented = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method when (method.Modifiers & SyntaxModifiers.Abstract) == 0:
                    implemented.Add(Unquote(method.Name.Value));
                    break;
                case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Abstract) == 0:
                    implemented.Add(Unquote(property.Name.Value));
                    break;
                case GetAccessorDeclarationSyntax getter:
                    implemented.Add(Unquote(getter.Name.Value));
                    break;
                case SetAccessorDeclarationSyntax setter:
                    implemented.Add(Unquote(setter.Name.Value));
                    break;
            }
        }

        var missing = abstractMembers.Where(member => !implemented.Contains(member)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        var classDisplay = FormatClassDisplayName(declaration);
        var baseDisplay = FormatBaseDisplayName(baseClassSymbol, baseHeritage, declaration);
        var reportsSpan = declaration.Name?.Span ?? declaration.Span;
        var hasAnyImplementation = abstractMembers.Any(implemented.Contains);
        if (!hasAnyImplementation && missing.Length == abstractMembers.Count)
        {
            var memberList = string.Join(", ", missing.Select(static member => $"'{member}'"));
            Report(reportsSpan, 2654, DiagnosticMessages.Format(2654, classDisplay, baseDisplay, memberList));
            return;
        }

        foreach (var member in missing)
        {
            Report(reportsSpan, 2515, DiagnosticMessages.Format(2515, classDisplay, member, baseDisplay));
        }
    }

    private void CollectAbstractMembers(
        ClassDeclarationSyntax declaration,
        List<string> abstractMembers,
        HashSet<ClassDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return;
        }

        var baseHeritage = declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (baseHeritage?.Expression is IdentifierExpressionSyntax baseIdentifier &&
            _types.TryGetValue(baseIdentifier.Value, out var baseSymbol) &&
            baseSymbol is ClassSymbol baseClass)
        {
            CollectAbstractMembers(baseClass.Declaration, abstractMembers, visited);
        }

        foreach (var member in declaration.Members)
        {
            var name = member switch
            {
                MethodDeclarationSyntax method => Unquote(method.Name.Value),
                PropertyDeclarationSyntax property => Unquote(property.Name.Value),
                GetAccessorDeclarationSyntax getter => Unquote(getter.Name.Value),
                SetAccessorDeclarationSyntax setter => Unquote(setter.Name.Value),
                _ => null,
            };
            if (name is null)
            {
                continue;
            }

            var isAbstract = (member switch
            {
                MethodDeclarationSyntax method => method.Modifiers,
                PropertyDeclarationSyntax property => property.Modifiers,
                GetAccessorDeclarationSyntax getter => getter.Modifiers,
                SetAccessorDeclarationSyntax setter => setter.Modifiers,
                _ => SyntaxModifiers.None,
            } & SyntaxModifiers.Abstract) != 0;
            if (isAbstract)
            {
                if (!abstractMembers.Contains(name, StringComparer.Ordinal))
                {
                    abstractMembers.Add(name);
                }
            }
            else
            {
                abstractMembers.Remove(name);
            }
        }
    }

    private static string FormatClassDisplayName(ClassDeclarationSyntax declaration)
    {
        var name = declaration.Name?.Value ?? "default";
        return declaration.TypeParameters.Count == 0
            ? name
            : $"{name}<{string.Join(", ", declaration.TypeParameters.Select(static parameter => parameter.Name.Value))}>";
    }

    private string FormatBaseDisplayName(
        ClassSymbol baseClass,
        ExpressionWithTypeArgumentsSyntax heritage,
        ClassDeclarationSyntax derived)
    {
        var environment = _resolver.CreateTypeArgumentMap(derived.TypeParameters);
        var arguments = heritage.TypeArguments
            .Select(argument => _resolver.ResolveType(argument, environment).DisplayName)
            .ToArray();
        return arguments.Length == 0 ? baseClass.Name : $"{baseClass.Name}<{string.Join(", ", arguments)}>";
    }

    private static void CollectThisAssignments(StatementSyntax statement, HashSet<string> assigned)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    CollectThisAssignments(child, assigned);
                }

                break;
            case ExpressionStatementSyntax expressionStatement:
                CollectThisAssignments(expressionStatement.Expression, assigned);
                break;
            case IfStatementSyntax ifStatement:
                CollectThisAssignments(ifStatement.ThenStatement, assigned);
                if (ifStatement.ElseStatement is not null)
                {
                    CollectThisAssignments(ifStatement.ElseStatement, assigned);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectThisAssignments(whileStatement.Statement, assigned);
                break;
            case DoStatementSyntax doStatement:
                CollectThisAssignments(doStatement.Statement, assigned);
                break;
            case ForStatementSyntax forStatement:
                CollectThisAssignments(forStatement.Statement, assigned);
                break;
            case ReturnStatementSyntax { Expression: { } expression }:
                CollectThisAssignments(expression, assigned);
                break;
        }
    }

    private static void CollectThisAssignments(ExpressionSyntax expression, HashSet<string> assigned)
    {
        switch (expression)
        {
            case AssignmentExpressionSyntax assignment:
                if (assignment.Left is PropertyAccessExpressionSyntax
                    {
                        Expression: ThisExpressionSyntax,
                        Name.Value: var propertyName,
                    })
                {
                    assigned.Add(propertyName);
                }

                CollectThisAssignments(assignment.Left, assigned);
                CollectThisAssignments(assignment.Right, assigned);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectThisAssignments(parenthesized.Expression, assigned);
                break;
            case BinaryExpressionSyntax binary:
                CollectThisAssignments(binary.Left, assigned);
                CollectThisAssignments(binary.Right, assigned);
                break;
            case ConditionalExpressionSyntax conditional:
                CollectThisAssignments(conditional.Condition, assigned);
                CollectThisAssignments(conditional.WhenTrue, assigned);
                CollectThisAssignments(conditional.WhenFalse, assigned);
                break;
            case CallExpressionSyntax call:
                CollectThisAssignments(call.Expression, assigned);
                foreach (var argument in call.Arguments)
                {
                    CollectThisAssignments(argument, assigned);
                }

                break;
        }
    }
}
