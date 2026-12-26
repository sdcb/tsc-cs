using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private bool _legacyDecorators;
    private bool _preserveDecorators;
    private bool _standardDecoratorsTransform;
    private int _legacyDefaultCounter;
    private IReadOnlyDictionary<string, TypeSymbol>? _semanticTypes;

    private void PrepareDecoratorFeatures(SourceFileSyntax sourceFile)
    {
        _legacyDecorators = _options.ExperimentalDecorators;
        _standardDecoratorsTransform = !_legacyDecorators &&
            !(_isTargetEsNext && _effectiveUseDefineForClassFields);
        _preserveDecorators = !_legacyDecorators && !_standardDecoratorsTransform;
        _legacyDefaultCounter = 0;
        _standardOuterThisIndex = 0;
        if (!ContainsDecorators(sourceFile))
        {
            return;
        }

        if (_legacyDecorators)
        {
            RequestHelper(EmitHelperKind.Decorate);
            if (ContainsParameterDecorators(sourceFile))
            {
                RequestHelper(EmitHelperKind.Param);
            }

            if (_options.EmitDecoratorMetadata && NeedsLegacyDecoratorMetadata(sourceFile))
            {
                RequestHelper(EmitHelperKind.Metadata);
            }
        }
        else if (_standardDecoratorsTransform)
        {
            PrepareStandardDecoratorHelpers(sourceFile);
        }
    }

    private static bool ContainsDecorators(SyntaxNode node)
    {
        // Decorators on class index signatures are invalid and are ignored by the pinned
        // transform, so they do not require decorate helpers or legacy class aliases.
        if (node is ClassIndexSignatureSyntax)
        {
            return false;
        }

        if (node.HasDecorators)
        {
            return true;
        }

        switch (node)
        {
            case SourceFileSyntax sourceFile:
                return sourceFile.Statements.Any(ContainsDecorators);
            case ModuleDeclarationSyntax { Body: not null } module:
                return ContainsDecorators(module.Body);
            case ModuleBlockSyntax block:
                return block.Statements.Any(ContainsDecorators);
            case ClassDeclarationSyntax classDeclaration:
                return classDeclaration.Members.Any(ContainsDecorators) ||
                    classDeclaration.Members.Any(static member => member is ConstructorDeclarationSyntax constructor && constructor.Parameters.Any(static parameter => parameter.HasDecorators));
            case ClassExpressionSyntax classExpression:
                return classExpression.Members.Any(ContainsDecorators);
            case PropertyDeclarationSyntax property:
                return property.Initializer is not null && ContainsDecorators(property.Initializer);
            case MethodDeclarationSyntax method:
                return method.Parameters.Any(ContainsDecorators) || (method.Body is not null && ContainsDecorators(method.Body));
            case GetAccessorDeclarationSyntax getter:
                return getter.Parameters.Any(ContainsDecorators) || (getter.Body is not null && ContainsDecorators(getter.Body));
            case SetAccessorDeclarationSyntax setter:
                return setter.Parameters.Any(ContainsDecorators) || (setter.Body is not null && ContainsDecorators(setter.Body));
            case ConstructorDeclarationSyntax constructor:
                return constructor.Parameters.Any(ContainsDecorators) || (constructor.Body is not null && ContainsDecorators(constructor.Body));
            case BlockSyntax block:
                return block.Statements.Any(ContainsDecorators);
            case FunctionDeclarationSyntax function:
                return function.Parameters.Any(ContainsDecorators) || (function.Body is not null && ContainsDecorators(function.Body));
            case VariableStatementSyntax variable:
                return variable.DeclarationList.Declarations.Any(static declaration => declaration.Initializer is not null && ContainsDecorators(declaration.Initializer));
            case ParameterSyntax parameter:
                return parameter.Initializer is not null && ContainsDecorators(parameter.Initializer);
            case ExpressionStatementSyntax expression:
                return ContainsDecorators(expression.Expression);
            case CallExpressionSyntax call:
                return ContainsDecorators(call.Expression) || call.Arguments.Any(ContainsDecorators);
            case NewExpressionSyntax newExpression:
                return ContainsDecorators(newExpression.Expression) || newExpression.Arguments.Any(ContainsDecorators);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return objectLiteral.Properties.Any(ContainsDecorators);
            case PropertyAssignmentSyntax assignment:
                return ContainsDecorators(assignment.Initializer);
            case ArrayLiteralExpressionSyntax array:
                return array.Elements.Any(ContainsDecorators);
            case ParenthesizedExpressionSyntax parenthesized:
                return ContainsDecorators(parenthesized.Expression);
            case BinaryExpressionSyntax binary:
                return ContainsDecorators(binary.Left) || ContainsDecorators(binary.Right);
            case AssignmentExpressionSyntax assignment:
                return ContainsDecorators(assignment.Left) || ContainsDecorators(assignment.Right);
            case ConditionalExpressionSyntax conditional:
                return ContainsDecorators(conditional.Condition) || ContainsDecorators(conditional.WhenTrue) || ContainsDecorators(conditional.WhenFalse);
            case ReturnStatementSyntax returnStatement:
                return returnStatement.Expression is not null && ContainsDecorators(returnStatement.Expression);
            case IfStatementSyntax ifStatement:
                return ContainsDecorators(ifStatement.ThenStatement) || (ifStatement.ElseStatement is not null && ContainsDecorators(ifStatement.ElseStatement));
            case ForStatementSyntax forStatement:
                return ContainsDecorators(forStatement.Statement);
            case ForOfStatementSyntax forOf:
                return ContainsDecorators(forOf.Statement);
            case ForInStatementSyntax forIn:
                return ContainsDecorators(forIn.Statement);
            case WhileStatementSyntax whileStatement:
                return ContainsDecorators(whileStatement.Statement);
            case DoStatementSyntax doStatement:
                return ContainsDecorators(doStatement.Statement);
            case TryStatementSyntax tryStatement:
                return ContainsDecorators(tryStatement.TryBlock) ||
                    (tryStatement.CatchClause is not null && ContainsDecorators(tryStatement.CatchClause.Block)) ||
                    (tryStatement.FinallyBlock is not null && ContainsDecorators(tryStatement.FinallyBlock));
            case ArrowFunctionSyntax arrow:
                return ContainsDecorators(arrow.Body);
            case FunctionExpressionSyntax function:
                return ContainsDecorators(function.Declaration);
            case SpreadElementSyntax spread:
                return ContainsDecorators(spread.Expression);
            case SpreadAssignmentSyntax spreadAssignment:
                return ContainsDecorators(spreadAssignment.Expression);
            case AsExpressionSyntax asExpression:
                return ContainsDecorators(asExpression.Expression);
            case TypeAssertionExpressionSyntax assertion:
                return ContainsDecorators(assertion.Expression);
            case NonNullExpressionSyntax nonNull:
                return ContainsDecorators(nonNull.Expression);
            case PrefixUnaryExpressionSyntax prefix:
                return ContainsDecorators(prefix.Operand);
            case PostfixUnaryExpressionSyntax postfix:
                return ContainsDecorators(postfix.Operand);
            case PropertyAccessExpressionSyntax access:
                return ContainsDecorators(access.Expression);
            case ElementAccessExpressionSyntax element:
                return ContainsDecorators(element.Expression) || ContainsDecorators(element.ArgumentExpression);
            default:
                return false;
        }
    }

    private static bool NeedsLegacyDecoratorMetadata(SyntaxNode node)
    {
        switch (node)
        {
            case SourceFileSyntax sourceFile:
                return sourceFile.Statements.Any(NeedsLegacyDecoratorMetadata);
            case ModuleDeclarationSyntax { Body: not null } module:
                return NeedsLegacyDecoratorMetadata(module.Body);
            case ModuleBlockSyntax block:
                return block.Statements.Any(NeedsLegacyDecoratorMetadata);
            case ClassDeclarationSyntax classDeclaration:
                return ClassNeedsLegacyDecoratorMetadata(classDeclaration.HasDecorators, classDeclaration.Members) ||
                    classDeclaration.Members.Any(NeedsLegacyDecoratorMetadata);
            case ClassExpressionSyntax classExpression:
                return ClassNeedsLegacyDecoratorMetadata(classExpression.HasDecorators, classExpression.Members) ||
                    classExpression.Members.Any(NeedsLegacyDecoratorMetadata);
            case PropertyDeclarationSyntax property:
                return property.Initializer is not null && NeedsLegacyDecoratorMetadata(property.Initializer);
            case MethodDeclarationSyntax method:
                return method.Parameters.Any(NeedsLegacyDecoratorMetadata) ||
                    (method.Body is not null && NeedsLegacyDecoratorMetadata(method.Body));
            case GetAccessorDeclarationSyntax getter:
                return getter.Parameters.Any(NeedsLegacyDecoratorMetadata) ||
                    (getter.Body is not null && NeedsLegacyDecoratorMetadata(getter.Body));
            case SetAccessorDeclarationSyntax setter:
                return setter.Parameters.Any(NeedsLegacyDecoratorMetadata) ||
                    (setter.Body is not null && NeedsLegacyDecoratorMetadata(setter.Body));
            case ConstructorDeclarationSyntax constructor:
                return constructor.Parameters.Any(NeedsLegacyDecoratorMetadata) ||
                    (constructor.Body is not null && NeedsLegacyDecoratorMetadata(constructor.Body));
            case BlockSyntax block:
                return block.Statements.Any(NeedsLegacyDecoratorMetadata);
            case FunctionDeclarationSyntax function:
                return function.Parameters.Any(NeedsLegacyDecoratorMetadata) ||
                    (function.Body is not null && NeedsLegacyDecoratorMetadata(function.Body));
            case VariableStatementSyntax variable:
                return variable.DeclarationList.Declarations.Any(static declaration =>
                    declaration.Initializer is not null &&
                    NeedsLegacyDecoratorMetadata(declaration.Initializer));
            case ParameterSyntax parameter:
                return parameter.Initializer is not null &&
                    NeedsLegacyDecoratorMetadata(parameter.Initializer);
            case ExpressionStatementSyntax expression:
                return NeedsLegacyDecoratorMetadata(expression.Expression);
            case CallExpressionSyntax call:
                return NeedsLegacyDecoratorMetadata(call.Expression) ||
                    call.Arguments.Any(NeedsLegacyDecoratorMetadata);
            case NewExpressionSyntax newExpression:
                return NeedsLegacyDecoratorMetadata(newExpression.Expression) ||
                    newExpression.Arguments.Any(NeedsLegacyDecoratorMetadata);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return objectLiteral.Properties.Any(NeedsLegacyDecoratorMetadata);
            case PropertyAssignmentSyntax assignment:
                return NeedsLegacyDecoratorMetadata(assignment.Initializer);
            case ArrayLiteralExpressionSyntax array:
                return array.Elements.Any(NeedsLegacyDecoratorMetadata);
            case ParenthesizedExpressionSyntax parenthesized:
                return NeedsLegacyDecoratorMetadata(parenthesized.Expression);
            case BinaryExpressionSyntax binary:
                return NeedsLegacyDecoratorMetadata(binary.Left) ||
                    NeedsLegacyDecoratorMetadata(binary.Right);
            case AssignmentExpressionSyntax assignment:
                return NeedsLegacyDecoratorMetadata(assignment.Left) ||
                    NeedsLegacyDecoratorMetadata(assignment.Right);
            case ConditionalExpressionSyntax conditional:
                return NeedsLegacyDecoratorMetadata(conditional.Condition) ||
                    NeedsLegacyDecoratorMetadata(conditional.WhenTrue) ||
                    NeedsLegacyDecoratorMetadata(conditional.WhenFalse);
            case ReturnStatementSyntax returnStatement:
                return returnStatement.Expression is not null &&
                    NeedsLegacyDecoratorMetadata(returnStatement.Expression);
            case IfStatementSyntax ifStatement:
                return NeedsLegacyDecoratorMetadata(ifStatement.ThenStatement) ||
                    (ifStatement.ElseStatement is not null &&
                     NeedsLegacyDecoratorMetadata(ifStatement.ElseStatement));
            case ForStatementSyntax forStatement:
                return NeedsLegacyDecoratorMetadata(forStatement.Statement);
            case ForOfStatementSyntax forOf:
                return NeedsLegacyDecoratorMetadata(forOf.Statement);
            case ForInStatementSyntax forIn:
                return NeedsLegacyDecoratorMetadata(forIn.Statement);
            case WhileStatementSyntax whileStatement:
                return NeedsLegacyDecoratorMetadata(whileStatement.Statement);
            case DoStatementSyntax doStatement:
                return NeedsLegacyDecoratorMetadata(doStatement.Statement);
            case TryStatementSyntax tryStatement:
                return NeedsLegacyDecoratorMetadata(tryStatement.TryBlock) ||
                    (tryStatement.CatchClause is not null &&
                     NeedsLegacyDecoratorMetadata(tryStatement.CatchClause.Block)) ||
                    (tryStatement.FinallyBlock is not null &&
                     NeedsLegacyDecoratorMetadata(tryStatement.FinallyBlock));
            case ArrowFunctionSyntax arrow:
                return NeedsLegacyDecoratorMetadata(arrow.Body);
            case FunctionExpressionSyntax function:
                return NeedsLegacyDecoratorMetadata(function.Declaration);
            case SpreadElementSyntax spread:
                return NeedsLegacyDecoratorMetadata(spread.Expression);
            case SpreadAssignmentSyntax spreadAssignment:
                return NeedsLegacyDecoratorMetadata(spreadAssignment.Expression);
            case AsExpressionSyntax asExpression:
                return NeedsLegacyDecoratorMetadata(asExpression.Expression);
            case TypeAssertionExpressionSyntax assertion:
                return NeedsLegacyDecoratorMetadata(assertion.Expression);
            case NonNullExpressionSyntax nonNull:
                return NeedsLegacyDecoratorMetadata(nonNull.Expression);
            case PrefixUnaryExpressionSyntax prefix:
                return NeedsLegacyDecoratorMetadata(prefix.Operand);
            case PostfixUnaryExpressionSyntax postfix:
                return NeedsLegacyDecoratorMetadata(postfix.Operand);
            case PropertyAccessExpressionSyntax access:
                return NeedsLegacyDecoratorMetadata(access.Expression);
            case ElementAccessExpressionSyntax element:
                return NeedsLegacyDecoratorMetadata(element.Expression) ||
                    NeedsLegacyDecoratorMetadata(element.ArgumentExpression);
            default:
                return false;
        }
    }

    private static bool ClassNeedsLegacyDecoratorMetadata(
        bool hasClassDecorators,
        IReadOnlyList<ClassElementSyntax> members)
    {
        var hasBodyConstructor = false;
        var hasDecoratedConstructorParameter = false;
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property when property.HasDecorators:
                    return true;
                case MethodDeclarationSyntax method when
                    method.HasDecorators ||
                    method.Parameters.Any(static parameter => parameter.HasDecorators):
                    return true;
                case GetAccessorDeclarationSyntax getter when getter.HasDecorators:
                    return true;
                case SetAccessorDeclarationSyntax setter when
                    setter.HasDecorators ||
                    setter.Parameters.Any(static parameter => parameter.HasDecorators):
                    return true;
                case ConstructorDeclarationSyntax constructor when constructor.Body is not null:
                    hasBodyConstructor = true;
                    hasDecoratedConstructorParameter |=
                        constructor.Parameters.Any(static parameter => parameter.HasDecorators);
                    break;
            }
        }

        return hasBodyConstructor && (hasClassDecorators || hasDecoratedConstructorParameter);
    }

    private static bool ContainsParameterDecorators(SyntaxNode node)
    {
        switch (node)
        {
            case ClassDeclarationSyntax classDeclaration:
                return classDeclaration.Members.Any(ContainsParameterDecoratorsOnMember) || classDeclaration.Members.Any(ContainsParameterDecorators);
            case ClassExpressionSyntax classExpression:
                return classExpression.Members.Any(ContainsParameterDecoratorsOnMember) || classExpression.Members.Any(ContainsParameterDecorators);
            case SourceFileSyntax sourceFile:
                return sourceFile.Statements.Any(ContainsParameterDecorators);
            case ModuleDeclarationSyntax { Body: not null } module:
                return ContainsParameterDecorators(module.Body);
            case ModuleBlockSyntax block:
                return block.Statements.Any(ContainsParameterDecorators);
            case FunctionDeclarationSyntax function:
                return function.Parameters.Any(static parameter => parameter.HasDecorators);
            case MethodDeclarationSyntax method:
                return method.Parameters.Any(static parameter => parameter.HasDecorators);
            case ConstructorDeclarationSyntax constructor:
                return constructor.Parameters.Any(static parameter => parameter.HasDecorators);
            case GetAccessorDeclarationSyntax getter:
                return getter.Parameters.Any(static parameter => parameter.HasDecorators);
            case SetAccessorDeclarationSyntax setter:
                return setter.Parameters.Any(static parameter => parameter.HasDecorators);
            default:
                return false;
        }
    }

    private static bool ContainsParameterDecoratorsOnMember(ClassElementSyntax member)
    {
        static bool Check(IReadOnlyList<ParameterSyntax> parameters) => parameters.Any(static parameter => parameter.HasDecorators);
        return member switch
        {
            MethodDeclarationSyntax method => Check(method.Parameters),
            ConstructorDeclarationSyntax constructor => Check(constructor.Parameters),
            GetAccessorDeclarationSyntax getter => Check(getter.Parameters),
            SetAccessorDeclarationSyntax setter => Check(setter.Parameters),
            _ => false,
        };
    }

    private static bool HasMemberOrClassDecorators(ClassDeclarationSyntax declaration) =>
        declaration.HasDecorators || declaration.Members.Any(static member =>
            member is not ClassIndexSignatureSyntax &&
            (member.HasDecorators || ContainsParameterDecoratorsOnMember(member)));

    private static bool HasMemberOrClassDecorators(ClassExpressionSyntax expression) =>
        expression.HasDecorators || expression.Members.Any(static member =>
            member is not ClassIndexSignatureSyntax &&
            (member.HasDecorators || ContainsParameterDecoratorsOnMember(member)));

    private string AllocateLegacyDefaultName()
    {
        while (true)
        {
            var candidate = "default_" + (++_legacyDefaultCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private void EmitDecoratorSyntaxLines(IReadOnlyList<DecoratorSyntax> decorators)
    {
        foreach (var decorator in decorators)
        {
            MapSourcePosition(SourceMapRanges.GetStart(decorator));
            _writer.Write('@');
            WriteExpression(decorator.Expression);
            _writer.WriteLine();
        }
    }

    private void EmitParameterDecoratorLines(IReadOnlyList<ParameterSyntax> parameters, int index)
    {
        if (index < parameters.Count && parameters[index].HasDecorators)
        {
            EmitDecoratorSyntaxLines(parameters[index].Decorators);
        }
    }

    private bool HasDecoratedParameters(IReadOnlyList<ParameterSyntax> parameters) =>
        _preserveDecorators && parameters.Any(static parameter => parameter.HasDecorators);

    private void WriteParameterListPreservingDecorators(IReadOnlyList<ParameterSyntax> parameters, SyntaxNode? owner = null)
    {
        // A TypeScript `this` parameter is type-only and must never be emitted as a
        // JavaScript parameter. Filter it out before deciding on layout so a
        // leading `this` parameter does not leave a stray comma or break the
        // single-line parameter format.
        IReadOnlyList<ParameterSyntax> emittedParameters = parameters;
        if (parameters.Any(static parameter => IsTypeScriptThisParameter(parameter)))
        {
            var filtered = new List<ParameterSyntax>(parameters.Count);
            foreach (var parameter in parameters)
            {
                if (!IsTypeScriptThisParameter(parameter))
                {
                    filtered.Add(parameter);
                }
            }

            emittedParameters = filtered;
        }

        var source = owner?.Source;
        var openParen = source is not null && owner is not null && emittedParameters.Count > 0
            ? FindLastByteOutsideComments(source, owner.Span.Start, emittedParameters[0].Span.Start, (byte)'(')
            : -1;
        var closeParen = source is not null && owner is not null && emittedParameters.Count > 0
            ? FindFirstByteOutsideComments(source, emittedParameters[^1].Span.End, owner.Span.End, (byte)')')
            : -1;

        _writer.Write('(');
        if (source is not null && openParen >= 0 && !HasDecoratedParameters(emittedParameters))
        {
            EmitCommentsInRange(source, openParen + 1, emittedParameters[0].Span.Start);
        }

        if (HasDecoratedParameters(emittedParameters))
        {
            _writer.WriteLine();
            for (var i = 0; i < emittedParameters.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(',');
                    if (emittedParameters[i].HasDecorators)
                    {
                        _writer.WriteLine();
                    }
                    else
                    {
                        var wroteComment = source is not null &&
                            EmitCommentsInSiblingGap(source, emittedParameters[i - 1].Span.End, emittedParameters[i].Span.Start);
                        if (!wroteComment && !_writer.IsAtStartOfLine)
                        {
                            _writer.Write(' ');
                        }
                    }
                }

                EmitParameterDecoratorLines(emittedParameters, i);
                EmitParameter(emittedParameters[i]);
            }
        }
        else
        {
            for (var i = 0; i < emittedParameters.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(',');
                    var wroteComment = source is not null &&
                        EmitCommentsInSiblingGap(source, emittedParameters[i - 1].Span.End, emittedParameters[i].Span.Start);
                    if (!wroteComment && !_writer.IsAtStartOfLine)
                    {
                        _writer.Write(' ');
                    }
                }

                EmitParameter(emittedParameters[i]);
            }
        }

        if (source is not null && closeParen >= 0)
        {
            EmitCommentsInRange(
                source,
                emittedParameters[^1].Span.End,
                closeParen,
                pendingBlockSpace: false,
                preserveTrailingBlockCommentLineBreak: false);
        }

        _writer.Write(')');
    }

    private static bool IsTypeScriptThisParameter(ParameterSyntax parameter) =>
        parameter.Name is IdentifierNameSyntax { IsKeyword: true, Value: "this" };

    private void EmitLegacyMemberDecorators(ClassElementSyntax member, string localName)
    {
        if (member is ClassIndexSignatureSyntax)
        {
            return;
        }

        var expressions = new List<Action>();
        foreach (var decorator in member.Decorators)
        {
            var expression = decorator.Expression;
            expressions.Add(() => WriteExpression(expression));
        }

        IReadOnlyList<ParameterSyntax> parameters = member switch
        {
            MethodDeclarationSyntax method => method.Parameters,
            GetAccessorDeclarationSyntax getter => getter.Parameters,
            SetAccessorDeclarationSyntax setter => setter.Parameters,
            _ => [],
        };
        var runtimeParameterOffset = GetDecoratorRuntimeParameterOffset(parameters);
        for (var i = runtimeParameterOffset; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var index = i - runtimeParameterOffset;
            foreach (var decorator in parameter.Decorators)
            {
                var expression = decorator.Expression;
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Param);
                    _writer.Write("(");
                    _writer.Write(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    _writer.Write(", ");
                    WriteExpression(expression);
                    _writer.Write(')');
                });
            }
        }

        if (_options.EmitDecoratorMetadata && (expressions.Count > 0 || member.HasDecorators))
        {
            AddLegacyMemberMetadataExpressions(member, expressions);
        }

        if (expressions.Count == 0 || member is ConstructorDeclarationSyntax or ClassStaticBlockDeclarationSyntax)
        {
            return;
        }

        var memberNameForMap = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        if (memberNameForMap is not null)
        {
            MapSourcePosition(SourceMapRanges.GetStart(memberNameForMap));
        }

        WriteHelperReference(EmitHelperKind.Decorate);
        _writer.WriteLine("([");
        _writer.Indent();
        for (var i = 0; i < expressions.Count; i++)
        {
            expressions[i]();
            if (i + 1 < expressions.Count) _writer.Write(',');
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.Write("], ");
        _writer.Write(localName);
        var isStatic = member switch
        {
            PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
            MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
            GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
            SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
            _ => false,
        };
        if (!isStatic)
        {
            _writer.Write(".prototype");
        }

        _writer.Write(", ");
        var name = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        if (name is ComputedPropertyNameSyntax computed)
        {
            var keyTempName = _currentClassPlan?.LegacyDecoratorKeyTemps.GetValueOrDefault(member) ??
                (member is PropertyDeclarationSyntax propertyMember &&
                 _currentClassPlan?.AutoAccessors.GetValueOrDefault(propertyMember)?.KeyTempName is { } autoKeyTemp
                    ? autoKeyTemp
                    : null);
            if (keyTempName is not null)
            {
                _writer.Write(keyTempName);
            }
            else
            {
                WriteExpression(computed.Expression);
            }
        }
        else if (name is not null)
        {
            var rawName = name is LiteralNameSyntax ? UnquoteString(name.Value) : name.Value;
            _writer.Write(QuoteJavaScriptStringStatic(rawName));
        }
        else
        {
            _writer.Write("\"\"");
        }

        _writer.Write(", ");
        var isDataField = member is PropertyDeclarationSyntax propertyDeclaration &&
            (propertyDeclaration.Modifiers & SyntaxModifiers.Accessor) == 0;
        _writer.Write(isDataField ? "void 0" : "null");
        _writer.Write(')');
        MapSourcePosition(SourceMapRanges.GetEnd(member));
        _writer.WriteLine(";");
    }

    private void EmitLegacyClassDecorators(
        ClassDeclarationSyntax declaration,
        string localName,
        CjsAttachedExport? cjsExport = null)
    {
        var expressions = new List<Action>();
        foreach (var decorator in declaration.Decorators)
        {
            var expression = decorator.Expression;
            expressions.Add(() => WriteExpression(expression));
        }

        var constructor = declaration.Members
            .OfType<ConstructorDeclarationSyntax>()
            .FirstOrDefault(static candidate => candidate.Body is not null);
        if (constructor is not null)
        {
            var constructorParameterOffset = GetDecoratorRuntimeParameterOffset(constructor.Parameters);
            for (var i = constructorParameterOffset; i < constructor.Parameters.Count; i++)
            {
                var parameter = constructor.Parameters[i];
                var index = i - constructorParameterOffset;
                foreach (var decorator in parameter.Decorators)
                {
                    var expression = decorator.Expression;
                    expressions.Add(() =>
                    {
                        WriteHelperReference(EmitHelperKind.Param);
                        _writer.Write("(");
                        _writer.Write(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        _writer.Write(", ");
                        WriteExpression(expression);
                        _writer.Write(')');
                    });
                }
            }
        }

        if (_options.EmitDecoratorMetadata &&
            declaration.HasDecorators &&
            constructor is not null)
        {
            expressions.Add(() =>
            {
                WriteHelperReference(EmitHelperKind.Metadata);
                _writer.Write("(\"design:paramtypes\", [");
                if (constructor is not null)
                {
                    var constructorParameterOffset = GetDecoratorRuntimeParameterOffset(constructor.Parameters);
                    var emittedParameterIndex = 0;
                    for (var i = constructorParameterOffset; i < constructor.Parameters.Count; i++)
                    {
                        if (emittedParameterIndex++ > 0) _writer.Write(", ");
                        WriteDecoratorMetadataType(constructor.Parameters[i].Type);
                    }
                }

                _writer.Write("])");
            });
        }

        if (expressions.Count > 0)
        {
            if (cjsExport is not null)
            {
                _writer.Write(GetCjsExportAccess(cjsExport));
                _writer.Write(" = ");
            }

            if (declaration.Name is { } declarationName)
            {
                MapSourcePosition(declarationName.Span.Start);
            }

            _writer.Write(localName);
            if (declaration.Name is { } declarationNameEnd)
            {
                MapSourcePosition(declarationNameEnd.Span.End);
            }

            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.Decorate);
            _writer.WriteLine("([");
            _writer.Indent();
            for (var i = 0; i < expressions.Count; i++)
            {
                expressions[i]();
                if (i + 1 < expressions.Count) _writer.Write(',');
                _writer.WriteLine();
            }

            _writer.Unindent();
            _writer.Write("], ");
            if (declaration.Name is { } trailingName)
            {
                MapSourcePosition(trailingName.Span.Start);
            }

            _writer.Write(localName);
            if (declaration.Name is { } trailingNameEnd)
            {
                MapSourcePosition(trailingNameEnd.Span.End);
            }

            _writer.Write(')');
            MapSourcePosition(SourceMapRanges.GetEnd(declaration));
            _writer.WriteLine(";");
        }
    }

    private void AddLegacyMemberMetadataExpressions(ClassElementSyntax member, List<Action> expressions)
    {
        switch (member)
        {
            case MethodDeclarationSyntax method:
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:type\", Function)");
                });
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:paramtypes\", [");
                    var runtimeParameterOffset = GetDecoratorRuntimeParameterOffset(method.Parameters);
                    var emittedParameterIndex = 0;
                    for (var i = runtimeParameterOffset; i < method.Parameters.Count; i++)
                    {
                        if (emittedParameterIndex++ > 0) _writer.Write(", ");
                        WriteDecoratorMetadataType(method.Parameters[i].Type);
                    }

                    _writer.Write("])");
                });

                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:returntype\", ");
                    if (method.ReturnType is null) _writer.Write("void 0");
                    else WriteDecoratorMetadataType(method.ReturnType);
                    _writer.Write(')');
                });
                break;
            case GetAccessorDeclarationSyntax getter:
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:type\", ");
                    if (getter.ReturnType is null) _writer.Write("Object");
                    else WriteDecoratorMetadataType(getter.ReturnType);
                    _writer.Write(')');
                });
                break;
            case SetAccessorDeclarationSyntax setter:
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:type\", ");
                    WriteDecoratorMetadataType(setter.Parameters.Count > 0 ? setter.Parameters[0].Type : null);
                    _writer.Write(')');
                });
                break;
            case PropertyDeclarationSyntax property:
                expressions.Add(() =>
                {
                    WriteHelperReference(EmitHelperKind.Metadata);
                    _writer.Write("(\"design:type\", ");
                    if (property.Type is not null)
                    {
                        WriteDecoratorMetadataType(property.Type);
                    }
                    else if (property.Initializer is LiteralExpressionSyntax literal)
                    {
                        WriteDecoratorMetadataLiteralType(literal);
                    }
                    else
                    {
                        _writer.Write("Object");
                    }

                    _writer.Write(')');
                });
                break;
        }
    }

    private void WriteDecoratorMetadataType(TypeSyntax? type)
    {
        switch (type)
        {
            case null:
                _writer.Write("Object");
                break;
            case KeywordTypeSyntax keyword:
                _writer.Write(keyword.Keyword switch
                {
                    SyntaxKind.StringKeyword => "String",
                    SyntaxKind.NumberKeyword => "Number",
                    SyntaxKind.BooleanKeyword => "Boolean",
                    SyntaxKind.BigIntKeyword => "BigInt",
                    SyntaxKind.SymbolKeyword => "Symbol",
                    SyntaxKind.VoidKeyword or SyntaxKind.UndefinedKeyword or SyntaxKind.NeverKeyword => "void 0",
                    _ => "Object",
                });
                break;
            case TypeReferenceSyntax reference:
                if (TryWriteEnumDecoratorMetadataType(reference))
                {
                    break;
                }

                if (reference.TypeName is IdentifierNameSyntax identifier && TryWriteCjsMappedIdentifier(identifier.Value))
                {
                    break;
                }

                MapSourcePosition(SourceMapRanges.GetStart(reference.TypeName));
                _writer.WriteUtf8(reference.TypeName.Source.Slice(reference.TypeName.Span));
                MapSourcePosition(SourceMapRanges.GetEnd(reference.TypeName));
                break;
            case ArrayTypeSyntax or TupleTypeSyntax:
                _writer.Write("Array");
                break;
            case FunctionTypeSyntax:
                _writer.Write("Function");
                break;
            case ParenthesizedTypeSyntax parenthesized:
                WriteDecoratorMetadataType(parenthesized.Type);
                break;
            case LiteralTypeSyntax { Literal: LiteralExpressionSyntax literal }:
                WriteDecoratorMetadataLiteralType(literal);
                break;
            case UnionTypeSyntax union:
                var nonNullish = union.Types.Where(static member => member is not KeywordTypeSyntax { Keyword: SyntaxKind.UndefinedKeyword or SyntaxKind.NullKeyword }).ToArray();
                if (nonNullish.Length == 1)
                {
                    WriteDecoratorMetadataType(nonNullish[0]);
                }
                else
                {
                    _writer.Write("Object");
                }

                break;
            default:
                _writer.Write("Object");
                break;
        }
    }

    private static int GetDecoratorRuntimeParameterOffset(IReadOnlyList<ParameterSyntax> parameters) =>
        parameters.Count > 0 &&
        parameters[0].Name is IdentifierNameSyntax { Value: "this" or "new" }
            ? 1
            : 0;

    private bool TryWriteEnumDecoratorMetadataType(TypeReferenceSyntax reference)
    {
        if (_semanticTypes is null ||
            reference.TypeName is not IdentifierNameSyntax identifier ||
            !_semanticTypes.TryGetValue(identifier.Value, out var symbol))
        {
            return false;
        }

        var type = symbol switch
        {
            EnumSymbol enumSymbol => enumSymbol.Type,
            TypeAliasSymbol alias => TypeRelations.Materialize(alias.Type),
            _ => null,
        };
        if (type is not EnumType enumType)
        {
            return false;
        }

        _writer.Write(enumType.IsNumeric ? "Number" : "String");
        return true;
    }

    private void WriteDecoratorMetadataLiteralType(LiteralExpressionSyntax literal)
    {
        _writer.Write(literal.Kind switch
        {
            SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral => "String",
            SyntaxKind.NumericLiteralExpression => "Number",
            SyntaxKind.BigIntLiteralExpression => "BigInt",
            SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => "Boolean",
            _ => "Object",
        });
    }
}
