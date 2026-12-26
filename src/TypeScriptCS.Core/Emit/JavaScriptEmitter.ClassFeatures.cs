using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record PrivateFieldPlan(string Name, bool IsStatic, string VariableName);

    // Downleveled private methods and accessors (TC39 standard decorators on
    // targets that lack private methods/accessors): accesses go through a
    // WeakSet/class-brand state and a synthesized helper function. Provenance:
    // matches the pinned typescript-go oracle's private accessor downlevel emit
    // (kind "a" for getter/setter/accessor helpers, kind "m" for raw methods).
    private sealed record PrivateAccessPlan(
        string Name,
        bool IsStatic,
        string? InstanceStateName,
        string? GetterName,
        string? SetterName,
        bool IsMethod,
        bool IsDescriptorBacked);

    private sealed class AutoAccessorPlan
    {
        public required PropertyDeclarationSyntax Property { get; init; }

        public required string StoragePrivateName { get; init; }

        public string? PrivateVariableName { get; init; }

        public bool IsStatic { get; init; }

        public string? KeyTempName { get; set; }
    }

    private sealed class ClassFieldPlan
    {
        public string? ClassName { get; init; }

        public string? ConstructorTempName { get; set; }

        public bool TransformPrivate { get; init; }

        public bool UseDefine { get; init; }

        public bool MovePublicInstanceFields { get; init; }

        public bool EmitStandardPublicFields { get; init; }

        public bool TransformPublicStaticFields { get; init; }

        public bool TransformStaticFieldsToBlocks { get; init; }

        public bool IncludeUninitializedPublicInstanceFields { get; init; }

        public bool SubstituteClassReferences { get; set; }

        public bool HasStandardDecorators { get; init; }

        public bool HasPrivateMember { get; init; }

        public bool HasAutoAccessor { get; init; }

        public bool HasClassDecorators { get; init; }

        public bool HasDecoratedMethodOrAccessor { get; init; }

        public bool HasDecoratedPrivateDescriptor { get; init; }

        public bool HasDecoratedPrivateMember { get; init; }
        public bool HasDecoratedStaticPrivateMember { get; init; }

        public bool HasStaticPrivateElement { get; init; }

        public bool HasStaticAutoAccessor { get; init; }

        public bool HasPublicAutoAccessor { get; init; }

        public bool HasPrivateBodyRead { get; init; }

        public bool HasPrivateBodyWrite { get; init; }

        public bool IsAnonymousClassExpression { get; init; }

        public bool NeedsPropKey { get; init; }

        public bool NeedsClassExpressionWrapper { get; set; }

        public string? ClassExpressionAssignedName { get; set; }

        public string? SuperClassTempName { get; set; }

        public bool ClassScopeTempsDeferred { get; set; }

        public bool RequiresConstructorTemp { get; set; }

        public bool RequiresSuperClassTemp { get; set; }

        public Dictionary<string, PrivateFieldPlan> PrivateFields { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, PrivateAccessPlan> PrivateAccesses { get; } = new(StringComparer.Ordinal);

        public Dictionary<PropertyDeclarationSyntax, string> ComputedPropertyKeyTemps { get; } = [];

        public Dictionary<SyntaxNode, string> LegacyDecoratorKeyTemps { get; } = [];

        public List<(ExpressionSyntax Expression, string? TempName)> PendingComputedKeyExpressions { get; } = [];

        public Dictionary<PropertyDeclarationSyntax, AutoAccessorPlan> AutoAccessors { get; } = [];

        public AutoAccessorPlan? WeakMapInjectionTarget { get; set; }

        public bool WeakMapsInjectedIntoAutoAccessor { get; set; }

        public Dictionary<AssignmentExpressionSyntax, string>? SuperValueTemps { get; set; }

        public Dictionary<AssignmentExpressionSyntax, string>? SuperKeyTemps { get; set; }

        public Dictionary<ExpressionSyntax, StaticBlockSuperUpdatePlan>? SuperUpdatePlans { get; set; }

        public Dictionary<object, List<string>>? SuperArrowTempDeclarations { get; set; }

        public Dictionary<AssignmentExpressionSyntax, string>? SuperNullishTemps { get; set; }
    }

    private Dictionary<SyntaxNode, ClassFieldPlan>? _classPlansStorage;
    private List<string>? _hoistedTempDeclarationsStorage;
    private HashSet<string>? _reservedIdentifiersStorage;
    private Dictionary<SyntaxNode, ClassFieldPlan> _classPlans => _classPlansStorage ??= [];
    private List<string> _hoistedTempDeclarations => _hoistedTempDeclarationsStorage ??= [];
    private HashSet<string> _reservedIdentifiers => _reservedIdentifiersStorage ??= new(StringComparer.Ordinal);
    private ClassFieldPlan? _currentClassPlan;
    private string? _replaceThisWith;
    private bool _suppressClassAliasSubstitution;
    private bool _suppressPrivateDestructuringAssignmentParens;
    private bool _forceCompactFunctionBodies;
    private int _classStaticBlockAwaitDepth;
    private int _deferClassScopeTemps;
    private int _nextTempIndex;
    private int _nextGeneratedPrivateStorageIndex;
    private (IReadOnlyList<ClassElementSyntax> Members, ClassFieldPlan Plan, IdentifierNameSyntax? Name)? _deferredClassPostStatements;

    private void PrepareClassFeatures(SourceFileSyntax sourceFile, PreAnalyzeFeatures features, bool resetState)
    {
        if (resetState)
        {
            _classPlansStorage?.Clear();
            _hoistedTempDeclarationsStorage?.Clear();
            _reservedIdentifiersStorage?.Clear();
            ResetPrivateOperationFeatures();
        }

        _nextTempIndex = 0;
        _nextGeneratedPrivateStorageIndex = 0;
        _deferredClassPostStatements = null;
        _needsAwaiterHelper = false;
        _asyncArgumentsIndex = 1;
        _asyncArgumentsCaptureName = null;
        _asyncAwaitDownlevelDepth = 0;
        _classStaticBlockAwaitDepth = 0;
        _deferClassScopeTemps = 0;

        if (features.NeedsReservedIdentifiers)
        {
            CollectReservedIdentifiers(sourceFile);
        }

        if (features.HasAsyncSyntax && ShouldDownlevelAsyncFunctions)
        {
            ScanForAwaiterHelper(sourceFile);
        }

        if (features.HasClassSyntax)
        {
            foreach (var statement in sourceFile.Statements)
            {
                ScanStatementForClasses(statement);
            }
        }
    }

    private void EmitHoistedTempDeclarations()
    {
        // Optional-chain/nullish/logical transforms hoist their file-level temporaries
        // before class-field storage/name temporaries in the pinned emitter.
        EmitLogicalTempDeclarations();
        if (_hoistedTempDeclarationsStorage is { Count: > 0 } declarations)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", declarations));
            _writer.WriteLine(";");
        }
    }

    private void CollectReservedIdentifiers(SourceFileSyntax sourceFile)
    {
        // Use the scanner rather than raw source bytes so identifiers mentioned only in comments,
        // strings, or other trivia do not force unnecessary temp-name suffixes.
        var scanner = new Scanner(sourceFile.Source, new DiagnosticBag());
        scanner.NextToken();
        var bytes = sourceFile.Source.Bytes;
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            var span = scanner.Token.Span;
            if (span.Length > 0 && span.Start >= 0 && span.End <= bytes.Length && IsIdentifierStart(bytes[span.Start]))
            {
                var isIdentifier = true;
                for (var index = span.Start + 1; index < span.End; index++)
                {
                    if (!IsIdentifierPart(bytes[index]))
                    {
                        isIdentifier = false;
                        break;
                    }
                }

                if (isIdentifier)
                {
                    _reservedIdentifiers.Add(sourceFile.Source.ToString(span));
                }
            }

            scanner.NextToken();
        }
    }

    private static bool IsIdentifierStart(byte value) =>
        value is (byte)'_' or (byte)'$' or >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z';

    private static bool IsIdentifierPart(byte value) => IsIdentifierStart(value) || value is >= (byte)'0' and <= (byte)'9';

    private void ScanStatementForClasses(StatementSyntax statement)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                RegisterClassPlan(classDeclaration, classDeclaration.Name?.Value, classDeclaration.Members);
                ScanClassMembersForClasses(classDeclaration);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null) ScanExpressionForClasses(declaration.Initializer);
                }

                break;
            case FunctionDeclarationSyntax function:
                if (function.Body is not null) ScanNestedClassStatements(function.Body.Statements);
                break;
            case ModuleDeclarationSyntax { Body: ModuleBlockSyntax block }:
                ScanStatementsForClasses(block.Statements);
                break;
            case BlockSyntax block:
                ScanStatementsForClasses(block.Statements);
                break;
            case ExpressionStatementSyntax expression:
                ScanExpressionForClasses(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                ScanExpressionForClasses(returnStatement.Expression);
                break;
            case IfStatementSyntax ifStatement:
                ScanExpressionForClasses(ifStatement.Condition);
                ScanStatementForClasses(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null) ScanStatementForClasses(ifStatement.ElseStatement);
                break;
            case WhileStatementSyntax whileStatement:
                ScanExpressionForClasses(whileStatement.Condition);
                ScanStatementForClasses(whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                ScanStatementForClasses(doStatement.Statement);
                ScanExpressionForClasses(doStatement.Condition);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forStatement.InitializerDeclaration.Declarations)
                    {
                        if (declaration.Initializer is not null) ScanExpressionForClasses(declaration.Initializer);
                    }
                }

                if (forStatement.InitializerExpression is not null) ScanExpressionForClasses(forStatement.InitializerExpression);
                if (forStatement.Condition is not null) ScanExpressionForClasses(forStatement.Condition);
                if (forStatement.Incrementor is not null) ScanExpressionForClasses(forStatement.Incrementor);
                ScanStatementForClasses(forStatement.Statement);
                break;
            case ForInStatementSyntax forIn:
                ScanExpressionForClasses(forIn.Expression);
                ScanStatementForClasses(forIn.Statement);
                break;
            case ForOfStatementSyntax forOf:
                ScanExpressionForClasses(forOf.Expression);
                ScanStatementForClasses(forOf.Statement);
                break;
            case SwitchStatementSyntax switchStatement:
                ScanExpressionForClasses(switchStatement.Expression);
                foreach (var clause in switchStatement.Clauses)
                {
                    ScanStatementsForClasses(clause.Statements);
                }

                break;
            case TryStatementSyntax tryStatement:
                ScanStatementsForClasses(tryStatement.TryBlock.Statements);
                if (tryStatement.CatchClause is not null) ScanStatementsForClasses(tryStatement.CatchClause.Block.Statements);
                if (tryStatement.FinallyBlock is not null) ScanStatementsForClasses(tryStatement.FinallyBlock.Statements);
                break;
            case ThrowStatementSyntax throwStatement:
                ScanExpressionForClasses(throwStatement.Expression);
                break;
            case ExportAssignmentSyntax assignment:
                ScanExpressionForClasses(assignment.Expression);
                break;
            case LabeledStatementSyntax labeled:
                ScanStatementForClasses(labeled.Statement);
                break;
        }
    }

    private void ScanStatementsForClasses(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            ScanStatementForClasses(statement);
        }
    }

    private void ScanNestedClassStatements(IReadOnlyList<StatementSyntax> statements)
    {
        _deferClassScopeTemps++;
        try
        {
            ScanStatementsForClasses(statements);
        }
        finally
        {
            _deferClassScopeTemps--;
        }
    }

    private void ScanNestedClassExpression(ExpressionSyntax expression)
    {
        _deferClassScopeTemps++;
        try
        {
            ScanExpressionForClasses(expression);
        }
        finally
        {
            _deferClassScopeTemps--;
        }
    }

    private void ScanClassMembersForClasses(ClassDeclarationSyntax declaration)
    {
        foreach (var clause in declaration.HeritageClauses)
        {
            foreach (var type in clause.Types)
            {
                ScanExpressionForClasses(type.Expression);
            }
        }

        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax { Initializer: not null } property:
                    if (IsStaticProperty(property))
                    {
                        ScanExpressionForClasses(property.Initializer);
                    }
                    else
                    {
                        ScanNestedClassExpression(property.Initializer);
                    }

                    break;
                case ConstructorDeclarationSyntax { Body: not null } constructor:
                    ScanNestedClassStatements(constructor.Body.Statements);
                    break;
                case MethodDeclarationSyntax { Body: not null } method:
                    ScanNestedClassStatements(method.Body.Statements);
                    break;
                case GetAccessorDeclarationSyntax { Body: not null } getter:
                    ScanNestedClassStatements(getter.Body.Statements);
                    break;
                case SetAccessorDeclarationSyntax { Body: not null } setter:
                    ScanNestedClassStatements(setter.Body.Statements);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    ScanNestedClassStatements(staticBlock.Body.Statements);
                    break;
            }
        }
    }

    private void ScanExpressionForClasses(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ClassExpressionSyntax classExpression:
                RegisterClassPlan(classExpression, classExpression.Name?.Value, classExpression.Members);
                foreach (var clause in classExpression.HeritageClauses)
                {
                    foreach (var type in clause.Types) ScanExpressionForClasses(type.Expression);
                }

                foreach (var member in classExpression.Members)
                {
                    switch (member)
                    {
                        case PropertyDeclarationSyntax { Initializer: not null } property:
                            if (IsStaticProperty(property))
                            {
                                ScanExpressionForClasses(property.Initializer);
                            }
                            else
                            {
                                ScanNestedClassExpression(property.Initializer);
                            }

                            break;
                        case ConstructorDeclarationSyntax { Body: not null } constructor:
                            ScanNestedClassStatements(constructor.Body.Statements);
                            break;
                        case MethodDeclarationSyntax { Body: not null } method:
                            ScanNestedClassStatements(method.Body.Statements);
                            break;
                        case GetAccessorDeclarationSyntax { Body: not null } getter:
                            ScanNestedClassStatements(getter.Body.Statements);
                            break;
                        case SetAccessorDeclarationSyntax { Body: not null } setter:
                            ScanNestedClassStatements(setter.Body.Statements);
                            break;
                        case ClassStaticBlockDeclarationSyntax staticBlock:
                            ScanNestedClassStatements(staticBlock.Body.Statements);
                            break;
                    }
                }

                break;
            case CallExpressionSyntax call:
                ScanExpressionForClasses(call.Expression);
                foreach (var argument in call.Arguments) ScanExpressionForClasses(argument);
                break;
            case NewExpressionSyntax newExpression:
                ScanExpressionForClasses(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) ScanExpressionForClasses(argument);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) ScanExpressionForClasses(element);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            ScanExpressionForClasses(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            ScanExpressionForClasses(shorthand.Initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            ScanExpressionForClasses(spread.Expression);
                            break;
                        case MethodDeclarationSyntax { Body: not null } method:
                            ScanStatementsForClasses(method.Body.Statements);
                            break;
                    }
                }

                break;
            case BinaryExpressionSyntax binary:
                ScanExpressionForClasses(binary.Left);
                ScanExpressionForClasses(binary.Right);
                break;
            case AssignmentExpressionSyntax assignment:
                ScanExpressionForClasses(assignment.Left);
                ScanExpressionForClasses(assignment.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                ScanExpressionForClasses(conditional.Condition);
                ScanExpressionForClasses(conditional.WhenTrue);
                ScanExpressionForClasses(conditional.WhenFalse);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                ScanExpressionForClasses(parenthesized.Expression);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                ScanExpressionForClasses(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                ScanExpressionForClasses(postfix.Operand);
                break;
            case PropertyAccessExpressionSyntax access:
                ScanExpressionForClasses(access.Expression);
                break;
            case ElementAccessExpressionSyntax element:
                ScanExpressionForClasses(element.Expression);
                ScanExpressionForClasses(element.ArgumentExpression);
                break;
            case SpreadElementSyntax spread:
                ScanExpressionForClasses(spread.Expression);
                break;
            case AsExpressionSyntax asExpression:
                ScanExpressionForClasses(asExpression.Expression);
                break;
            case TypeAssertionExpressionSyntax assertion:
                ScanExpressionForClasses(assertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                ScanExpressionForClasses(nonNull.Expression);
                break;
            case ArrowFunctionSyntax arrow:
                if (arrow.Body is ExpressionSyntax arrowExpression) ScanNestedClassExpression(arrowExpression);
                else if (arrow.Body is BlockSyntax arrowBlock) ScanNestedClassStatements(arrowBlock.Statements);
                break;
            case FunctionExpressionSyntax { Declaration.Body: not null } function:
                ScanNestedClassStatements(function.Declaration.Body.Statements);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) ScanExpressionForClasses(span.Expression);
                break;
            case TaggedTemplateExpressionSyntax tagged:
                ScanExpressionForClasses(tagged.Tag);
                ScanExpressionForClasses(tagged.Template);
                break;
            case YieldExpressionSyntax { Expression: not null } yield:
                ScanExpressionForClasses(yield.Expression);
                break;
        }
    }

    private void RegisterClassPlan(SyntaxNode node, string? className, IReadOnlyList<ClassElementSyntax> members)
    {
        var targetAtLeast2022 = IsTargetAtLeast(2022);
        var useDefine = _effectiveUseDefineForClassFields;
        var explicitUseDefine = _options.UseDefineForClassFields;
        var privateFields = members.OfType<PropertyDeclarationSyntax>().Where(static property => IsPrivateProperty(property)).ToArray();
        var publicFields = members.OfType<PropertyDeclarationSyntax>().Where(static property => !IsPrivateProperty(property)).ToArray();
        var staticBlocks = members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
        var autoAccessorProperties = members.OfType<PropertyDeclarationSyntax>()
            .Where(static property => (property.Modifiers & SyntaxModifiers.Accessor) != 0)
            .ToArray();
        var shouldTransformAutoAccessors = !_isTargetEsNext;
        var eligibleAutoAccessors = autoAccessorProperties
            .Where(static property =>
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0)
            .ToArray();
        var transformPrivate = !targetAtLeast2022 &&
            (privateFields.Length > 0 ||
             staticBlocks.Length > 0 ||
             (shouldTransformAutoAccessors && eligibleAutoAccessors.Length > 0));
        var hasDecorators = node.HasDecorators || members.Any(static member =>
            member is not ClassStaticBlockDeclarationSyntax &&
            (member.HasDecorators || ContainsParameterDecoratorsOnMember(member)));
        var preserveNativeDecoratedFields = hasDecorators && !_options.ExperimentalDecorators;
        var emitStandardPublicFields = preserveNativeDecoratedFields ||
            (targetAtLeast2022 && (explicitUseDefine != false || hasDecorators));
        var movePublicInstanceFields = !emitStandardPublicFields;
        var transformPublicStaticFields = !targetAtLeast2022;
        var transformStaticFieldsToBlocks = targetAtLeast2022 && explicitUseDefine == false;
        var hasPrivateMember = members.Any(static member => member switch
        {
            PropertyDeclarationSyntax property => IsPrivateProperty(property),
            MethodDeclarationSyntax method => IsPrivateName(method.Name),
            GetAccessorDeclarationSyntax getter => IsPrivateName(getter.Name),
            SetAccessorDeclarationSyntax setter => IsPrivateName(setter.Name),
            _ => false,
        });
        var hasAutoAccessor = autoAccessorProperties.Length > 0;
        var hasDecoratedMethodOrAccessor = members.Any(static member =>
            member.HasDecorators && member is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax);
        var hasDecoratedPrivateDescriptor = members.Any(static member =>
            member.HasDecorators &&
            (member is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax ||
             member is PropertyDeclarationSyntax { } accessorProperty && (accessorProperty.Modifiers & SyntaxModifiers.Accessor) != 0) &&
            member switch
            {
                PropertyDeclarationSyntax property => IsPrivateProperty(property),
                MethodDeclarationSyntax method => IsPrivateName(method.Name),
                GetAccessorDeclarationSyntax getter => IsPrivateName(getter.Name),
                SetAccessorDeclarationSyntax setter => IsPrivateName(setter.Name),
                _ => false,
            });
        var hasDecoratedPrivateMember = members.Any(static member =>
            member.HasDecorators &&
            member switch
            {
                PropertyDeclarationSyntax property => IsPrivateProperty(property),
                MethodDeclarationSyntax method => IsPrivateName(method.Name),
                GetAccessorDeclarationSyntax getter => IsPrivateName(getter.Name),
                SetAccessorDeclarationSyntax setter => IsPrivateName(setter.Name),
                _ => false,
            });
        var hasStaticPrivateElement = members.Any(static member =>
        {
            var isPrivate = member switch
            {
                PropertyDeclarationSyntax property => IsPrivateProperty(property),
                MethodDeclarationSyntax method => IsPrivateName(method.Name),
                GetAccessorDeclarationSyntax getter => IsPrivateName(getter.Name),
                SetAccessorDeclarationSyntax setter => IsPrivateName(setter.Name),
                _ => false,
            };
            if (!isPrivate)
            {
                return false;
            }

            return member switch
            {
                PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
                MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
                GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
                SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
                _ => false,
            };
        });
        var hasStaticAutoAccessor = members.OfType<PropertyDeclarationSyntax>().Any(static property =>
            (property.Modifiers & SyntaxModifiers.Accessor) != 0 && (property.Modifiers & SyntaxModifiers.Static) != 0);
        var hasPublicAutoAccessor = members.OfType<PropertyDeclarationSyntax>().Any(static property =>
            (property.Modifiers & SyntaxModifiers.Accessor) != 0 && !IsPrivateProperty(property));
        var hasPrivateBodyRead = false;
        var hasPrivateBodyWrite = false;
        if (hasPrivateMember)
        {
            var privateWriteNodes = new HashSet<PropertyAccessExpressionSyntax>();
            void ScanWriteNodes(SyntaxNode node)
            {
                Walk(node, current =>
                {
                    if (current is AssignmentExpressionSyntax assignment &&
                        assignment.Left is PropertyAccessExpressionSyntax left &&
                        IsPrivateName(left.Name))
                    {
                        privateWriteNodes.Add(left);
                    }

                    return true;
                });
            }

            foreach (var member in members)
            {
                foreach (var expression in EnumerateMemberExpressions(member))
                {
                    ScanWriteNodes(expression);
                }

                foreach (var decorator in member.Decorators)
                {
                    ScanWriteNodes(decorator.Expression);
                }
            }

            void ScanReadWriteNodes(SyntaxNode node)
            {
                Walk(node, current =>
                {
                    if (current is PropertyAccessExpressionSyntax access &&
                        IsPrivateName(access.Name) &&
                        !privateWriteNodes.Contains(access))
                    {
                        hasPrivateBodyRead = true;
                    }
                    else if (current is AssignmentExpressionSyntax assignment &&
                             assignment.Left is PropertyAccessExpressionSyntax left &&
                             IsPrivateName(left.Name))
                    {
                        hasPrivateBodyWrite = true;
                    }

                    return true;
                });
            }

            foreach (var member in members)
            {
                foreach (var expression in EnumerateMemberExpressions(member))
                {
                    ScanReadWriteNodes(expression);
                }

                foreach (var decorator in member.Decorators)
                {
                    ScanReadWriteNodes(decorator.Expression);
                }
            }
        }
        var plan = new ClassFieldPlan
        {
            ClassName = className,
            TransformPrivate = transformPrivate,
            UseDefine = useDefine,
            MovePublicInstanceFields = movePublicInstanceFields,
            EmitStandardPublicFields = emitStandardPublicFields,
            TransformPublicStaticFields = transformPublicStaticFields,
            TransformStaticFieldsToBlocks = transformStaticFieldsToBlocks,
            IncludeUninitializedPublicInstanceFields = !targetAtLeast2022 && useDefine,
            HasStandardDecorators = hasDecorators && !_options.ExperimentalDecorators,
            HasPrivateMember = hasPrivateMember,
            HasAutoAccessor = hasAutoAccessor,
            HasClassDecorators = node.HasDecorators,
            HasDecoratedMethodOrAccessor = hasDecoratedMethodOrAccessor,
            HasDecoratedPrivateDescriptor = hasDecoratedPrivateDescriptor,
            HasDecoratedPrivateMember = hasDecoratedPrivateMember,
            HasDecoratedStaticPrivateMember = members.Any(static member =>
                member.HasDecorators &&
                member switch
                {
                    PropertyDeclarationSyntax property => IsStaticProperty(property) && IsPrivateProperty(property),
                    MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0 && IsPrivateName(method.Name),
                    GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0 && IsPrivateName(getter.Name),
                    SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0 && IsPrivateName(setter.Name),
                    _ => false,
                }),
            HasStaticPrivateElement = hasStaticPrivateElement,
            HasStaticAutoAccessor = hasStaticAutoAccessor,
            HasPublicAutoAccessor = hasPublicAutoAccessor,
            HasPrivateBodyRead = hasPrivateBodyRead,
            HasPrivateBodyWrite = hasPrivateBodyWrite,
            IsAnonymousClassExpression = node is ClassExpressionSyntax && className is null,
            NeedsPropKey = members.Any(static member =>
                member.HasDecorators &&
                GetStandardMemberName(member) is ComputedPropertyNameSyntax computed &&
                !IsStandardPropertyNameLiteralExpression(computed.Expression)),
        };

        if (hasDecorators &&
            !_options.ExperimentalDecorators &&
            !(_isTargetEsNext && _effectiveUseDefineForClassFields))
        {
            _classPlans[node] = plan;
            return;
        }

        var isClassExpression = node is ClassExpressionSyntax;
        var hasStaticPublicFieldWork = transformPublicStaticFields &&
            publicFields.Any(property => IsStaticProperty(property) &&
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                (property.Initializer is not null || useDefine));
        var hasComputedFieldKeyWork = false;
        foreach (var member in members)
        {
            if (member is PropertyDeclarationSyntax property &&
                TryGetComputedFieldKeySpec(property, plan, out _))
            {
                hasComputedFieldKeyWork = true;
                break;
            }
        }

        var classExpressionNeedsEarlyWrapper = isClassExpression &&
            (hasStaticPublicFieldWork ||
             (transformPrivate &&
              (privateFields.Length > 0 ||
               staticBlocks.Length > 0 ||
               (shouldTransformAutoAccessors && eligibleAutoAccessors.Length > 0))));
        var classExpressionNeedsPendingWrapper = isClassExpression &&
            !targetAtLeast2022 &&
            hasComputedFieldKeyWork;
        var classExpressionNeedsWrapper = classExpressionNeedsEarlyWrapper || classExpressionNeedsPendingWrapper;
        var deferClassScopeTemps = _deferClassScopeTemps > 0;
        var needsSuperClassTemp = !targetAtLeast2022 && members.Any(member => member switch
        {
            ClassStaticBlockDeclarationSyntax staticBlock => ContainsLexicalSuperReference(staticBlock.Body),
            PropertyDeclarationSyntax property when IsStaticProperty(property) && property.Initializer is not null =>
                ContainsLexicalSuperReference(property.Initializer),
            _ => false,
        });
        var needsConstructorTemp = false;
        if (transformPrivate)
        {
            needsConstructorTemp = privateFields.Any(static property => IsStaticProperty(property)) ||
                (shouldTransformAutoAccessors && eligibleAutoAccessors.Any(static property => IsStaticProperty(property)));
            if (!needsConstructorTemp)
            {
                foreach (var staticBlock in staticBlocks)
                {
                    if (ContainsThisOrClassReference(staticBlock.Body, className))
                    {
                        needsConstructorTemp = true;
                        break;
                    }
                }
            }

            if (!needsConstructorTemp)
            {
                foreach (var field in publicFields.Where(static property => IsStaticProperty(property)))
                {
                    if (field.Initializer is not null && ContainsThisOrClassReference(field.Initializer, className))
                    {
                        needsConstructorTemp = true;
                        break;
                    }
                }
            }
        }

        if (!needsConstructorTemp && transformPublicStaticFields)
        {
            foreach (var field in publicFields)
            {
                if (IsStaticProperty(field) &&
                    field.Initializer is not null &&
                    ContainsThisOrClassReference(field.Initializer, className))
                {
                    needsConstructorTemp = true;
                    break;
                }
            }
        }

        if (classExpressionNeedsEarlyWrapper)
        {
            needsConstructorTemp = true;
        }

        plan.ClassScopeTempsDeferred = deferClassScopeTemps;
        plan.RequiresConstructorTemp = needsConstructorTemp;
        plan.RequiresSuperClassTemp = needsSuperClassTemp;
        if (needsConstructorTemp && !deferClassScopeTemps)
        {
            plan.ConstructorTempName = AllocateTempName();
            _hoistedTempDeclarations.Add(plan.ConstructorTempName);
        }

        if (needsSuperClassTemp && !deferClassScopeTemps)
        {
            plan.SuperClassTempName = AllocateTempName();
            _hoistedTempDeclarations.Add(plan.SuperClassTempName);
        }

        if (className is not null && (needsConstructorTemp || classExpressionNeedsWrapper))
        {
            plan.SubstituteClassReferences = ClassContainsIdentifierReference(members, className);
        }

        if (classExpressionNeedsWrapper)
        {
            plan.NeedsClassExpressionWrapper = true;
            if (className is not null)
            {
                plan.SubstituteClassReferences = ClassContainsIdentifierReference(members, className);
            }
            else if (classExpressionNeedsEarlyWrapper)
            {
                var assignedName = GetStandardClassExpressionAssignedName(node);
                if (!string.IsNullOrEmpty(assignedName))
                {
                    plan.ClassExpressionAssignedName = assignedName;
                    RequestHelper(EmitHelperKind.SetFunctionName);
                }
            }
        }

        if (transformPrivate)
        {
            foreach (var field in privateFields)
            {
                var privateName = field.Name.Value;
                var memberText = privateName.StartsWith('#') ? privateName[1..] : privateName;
                var storageOwnerName = className ?? plan.ClassExpressionAssignedName;
                var baseName = storageOwnerName is not null
                    ? "_" + SanitizeIdentifier(storageOwnerName) + "_" + SanitizeIdentifier(memberText)
                    : "_" + SanitizeIdentifier(memberText);
                var variableName = AllocateUniqueName(baseName);
                _hoistedTempDeclarations.Add(variableName);
                plan.PrivateFields[privateName] = new PrivateFieldPlan(privateName, IsStaticProperty(field), variableName);
            }

            if (!plan.NeedsClassExpressionWrapper && plan.ConstructorTempName is not null && className is not null)
            {
                plan.SubstituteClassReferences = ClassContainsIdentifierReference(members, className);
            }

            ScanClassPrivateAccessHelpers(members, plan);
        }

        if (_options.ExperimentalDecorators)
        {
            foreach (var member in members)
            {
                if (!member.HasDecorators ||
                    member is not (MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax))
                {
                    continue;
                }

                NameSyntax? memberName = member switch
                {
                    MethodDeclarationSyntax method => method.Name,
                    GetAccessorDeclarationSyntax getter => getter.Name,
                    SetAccessorDeclarationSyntax setter => setter.Name,
                    _ => null,
                };
                if (memberName is not ComputedPropertyNameSyntax computed ||
                    IsSimpleComputedFieldKey(computed.Expression))
                {
                    continue;
                }

                var tempName = AllocateTempName();
                _hoistedTempDeclarations.Add(tempName);
                plan.LegacyDecoratorKeyTemps[member] = tempName;
            }
        }

        List<AutoAccessorPlan> autoAccessorPlans = [];
        if (shouldTransformAutoAccessors && eligibleAutoAccessors.Length > 0)
        {
            var storageOwnerName = className ?? plan.ClassExpressionAssignedName;
            foreach (var property in eligibleAutoAccessors)
            {
                var storageBase = property.Name is IdentifierNameSyntax identifier
                    ? SanitizeIdentifier(identifier.Value)
                    : AllocateGeneratedPrivateStorageBase();
                var storagePrivateName = "#" + storageBase + "_accessor_storage";
                string? privateVariableName = null;
                if (!targetAtLeast2022)
                {
                    var storageMemberText = storageBase + "_accessor_storage";
                    var baseName = storageOwnerName is not null
                        ? "_" + SanitizeIdentifier(storageOwnerName) + "_" + SanitizeIdentifier(storageMemberText)
                        : "_" + SanitizeIdentifier(storageMemberText);
                    privateVariableName = AllocateUniqueName(baseName);
                    _hoistedTempDeclarations.Add(privateVariableName);
                    plan.PrivateFields[storagePrivateName] = new PrivateFieldPlan(
                        storagePrivateName,
                        IsStaticProperty(property),
                        privateVariableName);
                }

                var autoAccessorPlan = new AutoAccessorPlan
                {
                    Property = property,
                    StoragePrivateName = storagePrivateName,
                    PrivateVariableName = privateVariableName,
                    IsStatic = IsStaticProperty(property),
                };
                plan.AutoAccessors[property] = autoAccessorPlan;
                autoAccessorPlans.Add(autoAccessorPlan);
            }

            foreach (var autoAccessorPlan in autoAccessorPlans)
            {
                if (autoAccessorPlan.Property.Name is ComputedPropertyNameSyntax computed &&
                    !IsSimpleComputedFieldKey(computed.Expression))
                {
                    var keyTempName = AllocateTempName();
                    _hoistedTempDeclarations.Add(keyTempName);
                    autoAccessorPlan.KeyTempName = keyTempName;
                }
            }

            if (!targetAtLeast2022)
            {
                RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                if (plan.PrivateFields.Values.Any(static field => !field.IsStatic))
                {
                    var injectionTarget = autoAccessorPlans.FirstOrDefault(
                        static autoAccessor => autoAccessor.Property.Name is ComputedPropertyNameSyntax);
                    if (injectionTarget is not null)
                    {
                        plan.WeakMapInjectionTarget = injectionTarget;
                        plan.WeakMapsInjectedIntoAutoAccessor = true;
                    }
                }
            }
        }

        foreach (var member in members)
        {
            if (member is not PropertyDeclarationSyntax property ||
                !TryGetComputedFieldKeySpec(property, plan, out var needsCache))
            {
                continue;
            }

            var computed = (ComputedPropertyNameSyntax)property.Name;
            if (needsCache)
            {
                var tempName = AllocateTempName();
                _hoistedTempDeclarations.Add(tempName);
                plan.ComputedPropertyKeyTemps[property] = tempName;
                plan.PendingComputedKeyExpressions.Add((computed.Expression, tempName));
            }
            else
            {
                plan.PendingComputedKeyExpressions.Add((computed.Expression, null));
            }
        }

        if (transformPublicStaticFields &&
            plan.SuperClassTempName is not null &&
            plan.ConstructorTempName is not null)
        {
            foreach (var field in members.OfType<PropertyDeclarationSyntax>())
            {
                if (IsStaticProperty(field) &&
                    (field.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                    field.Initializer is not null &&
                    ContainsLexicalSuperReference(field.Initializer))
                {
                    PlanStaticFieldSuperRewrite(field.Initializer, plan, plan.ConstructorTempName);
                }
            }
        }

        PreparePrivateOperationTempsForClassStaticInitializers(plan, members);

        if (classExpressionNeedsPendingWrapper && plan.ConstructorTempName is null && !deferClassScopeTemps)
        {
            plan.ConstructorTempName = AllocateTempName();
            _hoistedTempDeclarations.Add(plan.ConstructorTempName);
        }

        if (className is not null && plan.ConstructorTempName is not null)
        {
            plan.SubstituteClassReferences = ClassContainsIdentifierReference(members, className);
        }

        _classPlans[node] = plan;
    }

    private void ScanClassPrivateAccessHelpers(IReadOnlyList<ClassElementSyntax> members, ClassFieldPlan plan)
    {
        if (!plan.TransformPrivate)
        {
            return;
        }

        // The class-fields transform visits constructors/methods/accessors during the
        // member pass, while property initializers and static blocks are lowered later
        // as constructor/post-class statements. Preserve that request order so helper
        // declarations match the pinned printer.
        void ScanMembers(bool deferred)
        {
            foreach (var member in members)
            {
                var isDeferred = member is PropertyDeclarationSyntax or ClassStaticBlockDeclarationSyntax;
                if (isDeferred != deferred)
                {
                    continue;
                }

                ScanMemberParameterHelpers(member, plan);
                switch (member)
                {
                    case PropertyDeclarationSyntax { Initializer: { } initializer }:
                        ScanExpressionForPrivateHelpers(initializer, plan);
                        break;
                    case MethodDeclarationSyntax { Body: { } body }:
                        foreach (var statement in body.Statements)
                        {
                            ScanStatementExpressionsForPrivateHelpers(statement, plan);
                        }

                        break;
                    case GetAccessorDeclarationSyntax { Body: { } body }:
                        foreach (var statement in body.Statements)
                        {
                            ScanStatementExpressionsForPrivateHelpers(statement, plan);
                        }

                        break;
                    case SetAccessorDeclarationSyntax { Body: { } body }:
                        foreach (var statement in body.Statements)
                        {
                            ScanStatementExpressionsForPrivateHelpers(statement, plan);
                        }

                        break;
                    case ConstructorDeclarationSyntax { Body: { } body }:
                        foreach (var statement in body.Statements)
                        {
                            ScanStatementExpressionsForPrivateHelpers(statement, plan);
                        }

                        break;
                    case ClassStaticBlockDeclarationSyntax staticBlock:
                        foreach (var statement in staticBlock.Body.Statements)
                        {
                            ScanStatementExpressionsForPrivateHelpers(statement, plan);
                        }

                        break;
                }
            }
        }

        ScanMembers(deferred: false);
        ScanMembers(deferred: true);
    }

    private void ScanMemberParameterHelpers(ClassElementSyntax member, ClassFieldPlan plan)
    {
        IReadOnlyList<ParameterSyntax>? parameters = member switch
        {
            MethodDeclarationSyntax method => method.Parameters,
            GetAccessorDeclarationSyntax getter => getter.Parameters,
            SetAccessorDeclarationSyntax setter => setter.Parameters,
            ConstructorDeclarationSyntax constructor => constructor.Parameters,
            _ => null,
        };
        if (parameters is null)
        {
            return;
        }

        ScanParametersForPrivateHelpers(parameters, plan);
    }

    private void ScanParametersForPrivateHelpers(IReadOnlyList<ParameterSyntax> parameters, ClassFieldPlan plan)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.Initializer is not null)
            {
                ScanExpressionForPrivateHelpers(parameter.Initializer, plan);
            }

            ScanBindingNameForPrivateHelpers(parameter.Name, plan);
        }
    }

    private void ScanBindingNameForPrivateHelpers(NameSyntax name, ClassFieldPlan plan)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    ScanBindingNameForPrivateHelpers(element.Name, plan);
                    if (element.Initializer is not null)
                    {
                        ScanExpressionForPrivateHelpers(element.Initializer, plan);
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    ScanBindingNameForPrivateHelpers(element.Name, plan);
                    if (element.Initializer is not null)
                    {
                        ScanExpressionForPrivateHelpers(element.Initializer, plan);
                    }
                }

                break;
        }
    }

    private void PreparePrivateOperationParameterHoists(IReadOnlyList<ClassElementSyntax> members)
    {
        if (_currentClassPlan?.TransformPrivate != true)
        {
            return;
        }

        void PrepareScope(object scopeKey, IReadOnlyList<ParameterSyntax> parameters) =>
            PreparePrivateOperationParameterHoistsForScope(scopeKey, parameters);

        var hasHoistedInstanceInitializers = members.Any(static member =>
            member is PropertyDeclarationSyntax property &&
            (property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
            (IsPrivateProperty(property) ||
             property.Initializer is not null ||
             (property.Modifiers & SyntaxModifiers.Accessor) != 0));

        void VisitNestedParameters(SyntaxNode node)
        {
            Walk(node, current =>
            {
                switch (current)
                {
                    case ClassDeclarationSyntax or ClassExpressionSyntax:
                        return false;
                    case ArrowFunctionSyntax arrow:
                        PrepareScope(arrow.Body is BlockSyntax arrowBlock ? arrowBlock : arrow, arrow.Parameters);
                        break;
                    case FunctionExpressionSyntax { Declaration.Body: { } body } function:
                        PrepareScope(body, function.Declaration.Parameters);
                        break;
                    case FunctionDeclarationSyntax { Body: { } body } function:
                        PrepareScope(body, function.Parameters);
                        break;
                    case MethodDeclarationSyntax { Body: { } body } method:
                        PrepareScope(body, method.Parameters);
                        break;
                    case GetAccessorDeclarationSyntax { Body: { } body } getter:
                        PrepareScope(body, getter.Parameters);
                        break;
                    case SetAccessorDeclarationSyntax { Body: { } body } setter:
                        PrepareScope(body, setter.Parameters);
                        break;
                }

                return true;
            });
        }

        foreach (var member in members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax { Body: { } body } constructor:
                    if (hasHoistedInstanceInitializers)
                    {
                        PreparePrivateOperationConstructorParametersInline(body, constructor.Parameters);
                    }
                    else
                    {
                        PrepareScope(body, constructor.Parameters);
                    }

                    VisitNestedParameters(body);
                    break;
                case MethodDeclarationSyntax { Body: { } body } method:
                    PrepareScope(body, method.Parameters);
                    VisitNestedParameters(body);
                    break;
                case GetAccessorDeclarationSyntax { Body: { } body } getter:
                    PrepareScope(body, getter.Parameters);
                    VisitNestedParameters(body);
                    break;
                case SetAccessorDeclarationSyntax { Body: { } body } setter:
                    PrepareScope(body, setter.Parameters);
                    VisitNestedParameters(body);
                    break;
                case PropertyDeclarationSyntax { Initializer: { } initializer }:
                    VisitNestedParameters(initializer);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    VisitNestedParameters(staticBlock.Body);
                    break;
            }
        }
    }

    private void PrepareAllPrivateOperationParameterHoists()
    {
        if (_classPlansStorage is not { Count: > 0 } plans)
        {
            return;
        }

        var previousPlan = _currentClassPlan;
        try
        {
            foreach (var (node, plan) in plans)
            {
                _currentClassPlan = plan;
                switch (node)
                {
                    case ClassDeclarationSyntax declaration:
                        PreparePrivateOperationParameterHoists(declaration.Members);
                        break;
                    case ClassExpressionSyntax expression:
                        PreparePrivateOperationParameterHoists(expression.Members);
                        break;
                }
            }
        }
        finally
        {
            _currentClassPlan = previousPlan;
        }
    }

    private void ScanExpressionForPrivateHelpers(ExpressionSyntax expression, ClassFieldPlan plan)
    {
        switch (expression)
        {
            case AssignmentExpressionSyntax assignment:
                {
                    var left = UnwrapPrivateAssignmentTarget(assignment.Left);
                    if (assignment.OperatorToken == SyntaxKind.EqualsToken &&
                        left is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax &&
                        plan.TransformPrivate)
                    {
                        var destructuringTargets = new List<PropertyAccessExpressionSyntax>();
                        var destructuringExpressions = new List<ExpressionSyntax>();
                        CollectPrivateDestructuringReferences(
                            left,
                            plan,
                            destructuringTargets,
                            destructuringExpressions);
                        if (destructuringTargets.Count > 0)
                        {
                            RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                            foreach (var target in destructuringTargets)
                            {
                                ScanExpressionForPrivateHelpers(target.Expression, plan);
                            }

                            foreach (var destructuringExpression in destructuringExpressions)
                            {
                                ScanExpressionForPrivateHelpers(destructuringExpression, plan);
                            }

                            ScanExpressionForPrivateHelpers(assignment.Right, plan);
                            break;
                        }
                    }

                    if (left is PropertyAccessExpressionSyntax privateAccess)
                    {
                        var isField = plan.PrivateFields.ContainsKey(privateAccess.Name.Value);
                        var isAccessor = plan.PrivateAccesses.TryGetValue(privateAccess.Name.Value, out var accessInfo) &&
                            accessInfo.SetterName is not null;
                        if (isField || isAccessor)
                        {
                            if (assignment.OperatorToken == SyntaxKind.EqualsToken)
                            {
                                RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                            }
                            else
                            {
                                RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                                RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                            }

                            ScanExpressionForPrivateHelpers(privateAccess.Expression, plan);
                            ScanExpressionForPrivateHelpers(assignment.Right, plan);
                            break;
                        }
                    }

                    ScanExpressionForPrivateHelpers(assignment.Left, plan);
                    ScanExpressionForPrivateHelpers(assignment.Right, plan);
                    break;
                }
            case PropertyAccessExpressionSyntax access:
                if (plan.PrivateFields.ContainsKey(access.Name.Value))
                {
                    RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                }

                ScanExpressionForPrivateHelpers(access.Expression, plan);
                break;
            case CallExpressionSyntax call:
                ScanExpressionForPrivateHelpers(call.Expression, plan);
                foreach (var argument in call.Arguments) ScanExpressionForPrivateHelpers(argument, plan);
                break;
            case NewExpressionSyntax newExpression:
                ScanExpressionForPrivateHelpers(newExpression.Expression, plan);
                foreach (var argument in newExpression.Arguments) ScanExpressionForPrivateHelpers(argument, plan);
                break;
            case BinaryExpressionSyntax binary:
                if (binary.OperatorToken == SyntaxKind.InKeyword &&
                    binary.Left is IdentifierExpressionSyntax { Kind: SyntaxKind.PrivateIdentifier } privateIdentifier &&
                    plan.PrivateFields.ContainsKey(privateIdentifier.Value))
                {
                    RequestHelper(EmitHelperKind.ClassPrivateFieldIn);
                    ScanExpressionForPrivateHelpers(binary.Right, plan);
                    break;
                }

                ScanExpressionForPrivateHelpers(binary.Left, plan);
                ScanExpressionForPrivateHelpers(binary.Right, plan);
                break;
            case ConditionalExpressionSyntax conditional:
                ScanExpressionForPrivateHelpers(conditional.Condition, plan);
                ScanExpressionForPrivateHelpers(conditional.WhenTrue, plan);
                ScanExpressionForPrivateHelpers(conditional.WhenFalse, plan);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                ScanExpressionForPrivateHelpers(parenthesized.Expression, plan);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken &&
                    UnwrapPrivateAssignmentTarget(prefix.Operand) is PropertyAccessExpressionSyntax prefixPrivate &&
                    IsPrivateOperationTarget(plan, prefixPrivate))
                {
                    RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                    RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                    ScanExpressionForPrivateHelpers(prefixPrivate.Expression, plan);
                }
                else
                {
                    ScanExpressionForPrivateHelpers(prefix.Operand, plan);
                }

                break;
            case PostfixUnaryExpressionSyntax postfix:
                if (postfix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken &&
                    UnwrapPrivateAssignmentTarget(postfix.Operand) is PropertyAccessExpressionSyntax postfixPrivate &&
                    IsPrivateOperationTarget(plan, postfixPrivate))
                {
                    RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                    RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                    ScanExpressionForPrivateHelpers(postfixPrivate.Expression, plan);
                }
                else
                {
                    ScanExpressionForPrivateHelpers(postfix.Operand, plan);
                }

                break;
            case ElementAccessExpressionSyntax element:
                ScanExpressionForPrivateHelpers(element.Expression, plan);
                ScanExpressionForPrivateHelpers(element.ArgumentExpression, plan);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) ScanExpressionForPrivateHelpers(element, plan);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            ScanExpressionForPrivateHelpers(assignment.Initializer, plan);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            ScanExpressionForPrivateHelpers(shorthand.Initializer, plan);
                            break;
                        case SpreadAssignmentSyntax spread:
                            ScanExpressionForPrivateHelpers(spread.Expression, plan);
                            break;
                    }
                }

                break;
            case SpreadElementSyntax spread:
                ScanExpressionForPrivateHelpers(spread.Expression, plan);
                break;
            case AsExpressionSyntax asExpression:
                ScanExpressionForPrivateHelpers(asExpression.Expression, plan);
                break;
            case TypeAssertionExpressionSyntax assertion:
                ScanExpressionForPrivateHelpers(assertion.Expression, plan);
                break;
            case NonNullExpressionSyntax nonNull:
                ScanExpressionForPrivateHelpers(nonNull.Expression, plan);
                break;
            case ArrowFunctionSyntax arrow:
                ScanParametersForPrivateHelpers(arrow.Parameters, plan);
                if (arrow.Body is ExpressionSyntax arrowExpression) ScanExpressionForPrivateHelpers(arrowExpression, plan);
                else if (arrow.Body is BlockSyntax arrowBlock)
                {
                    foreach (var statement in arrowBlock.Statements) ScanStatementExpressionsForPrivateHelpers(statement, plan);
                }

                break;
            case FunctionExpressionSyntax { Declaration.Body: not null } function:
                ScanParametersForPrivateHelpers(function.Declaration.Parameters, plan);
                foreach (var statement in function.Declaration.Body.Statements) ScanStatementExpressionsForPrivateHelpers(statement, plan);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) ScanExpressionForPrivateHelpers(span.Expression, plan);
                break;
            case TaggedTemplateExpressionSyntax tagged:
                ScanExpressionForPrivateHelpers(tagged.Tag, plan);
                ScanExpressionForPrivateHelpers(tagged.Template, plan);
                break;
        }
    }

    private void ScanStatementExpressionsForPrivateHelpers(StatementSyntax statement, ClassFieldPlan plan)
    {
        switch (statement)
        {
            case ExpressionStatementSyntax expression:
                ScanExpressionForPrivateHelpers(expression.Expression, plan);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                ScanExpressionForPrivateHelpers(returnStatement.Expression, plan);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null) ScanExpressionForPrivateHelpers(declaration.Initializer, plan);
                }

                break;
            case BlockSyntax block:
                foreach (var child in block.Statements) ScanStatementExpressionsForPrivateHelpers(child, plan);
                break;
            case IfStatementSyntax ifStatement:
                ScanExpressionForPrivateHelpers(ifStatement.Condition, plan);
                ScanStatementExpressionsForPrivateHelpers(ifStatement.ThenStatement, plan);
                if (ifStatement.ElseStatement is not null) ScanStatementExpressionsForPrivateHelpers(ifStatement.ElseStatement, plan);
                break;
            case WhileStatementSyntax whileStatement:
                ScanExpressionForPrivateHelpers(whileStatement.Condition, plan);
                ScanStatementExpressionsForPrivateHelpers(whileStatement.Statement, plan);
                break;
            case ThrowStatementSyntax throwStatement:
                ScanExpressionForPrivateHelpers(throwStatement.Expression, plan);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerExpression is not null) ScanExpressionForPrivateHelpers(forStatement.InitializerExpression, plan);
                if (forStatement.Condition is not null) ScanExpressionForPrivateHelpers(forStatement.Condition, plan);
                if (forStatement.Incrementor is not null) ScanExpressionForPrivateHelpers(forStatement.Incrementor, plan);
                ScanStatementExpressionsForPrivateHelpers(forStatement.Statement, plan);
                break;
            case TryStatementSyntax tryStatement:
                foreach (var child in tryStatement.TryBlock.Statements) ScanStatementExpressionsForPrivateHelpers(child, plan);
                if (tryStatement.CatchClause is not null)
                {
                    foreach (var child in tryStatement.CatchClause.Block.Statements) ScanStatementExpressionsForPrivateHelpers(child, plan);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    foreach (var child in tryStatement.FinallyBlock.Statements) ScanStatementExpressionsForPrivateHelpers(child, plan);
                }

                break;
        }
    }

    private static IEnumerable<ExpressionSyntax> EnumerateMemberExpressions(ClassElementSyntax member)
    {
        switch (member)
        {
            case PropertyDeclarationSyntax { Initializer: not null } property:
                yield return property.Initializer;
                break;
            case MethodDeclarationSyntax { Body: not null } method:
                foreach (var expression in EnumerateStatementsExpressions(method.Body.Statements)) yield return expression;
                break;
            case GetAccessorDeclarationSyntax { Body: not null } getter:
                foreach (var expression in EnumerateStatementsExpressions(getter.Body.Statements)) yield return expression;
                break;
            case SetAccessorDeclarationSyntax { Body: not null } setter:
                foreach (var expression in EnumerateStatementsExpressions(setter.Body.Statements)) yield return expression;
                break;
            case ConstructorDeclarationSyntax { Body: not null } constructor:
                foreach (var expression in EnumerateStatementsExpressions(constructor.Body.Statements)) yield return expression;
                break;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                foreach (var expression in EnumerateStatementsExpressions(staticBlock.Body.Statements)) yield return expression;
                break;
        }
    }

    private static IEnumerable<ExpressionSyntax> EnumerateStatementsExpressions(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ExpressionStatementSyntax expression:
                    yield return expression.Expression;
                    break;
                case ReturnStatementSyntax { Expression: not null } returnStatement:
                    yield return returnStatement.Expression;
                    break;
                case VariableStatementSyntax variable:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (declaration.Initializer is not null) yield return declaration.Initializer;
                    }

                    break;
                case BlockSyntax block:
                    foreach (var expression in EnumerateStatementsExpressions(block.Statements)) yield return expression;
                    break;
                case IfStatementSyntax ifStatement:
                    yield return ifStatement.Condition;
                    foreach (var expression in EnumerateStatementsExpressions([ifStatement.ThenStatement])) yield return expression;
                    if (ifStatement.ElseStatement is not null)
                    {
                        foreach (var expression in EnumerateStatementsExpressions([ifStatement.ElseStatement])) yield return expression;
                    }

                    break;
                case ThrowStatementSyntax throwStatement:
                    yield return throwStatement.Expression;
                    break;
            }
        }
    }

    private static bool IsPrivateProperty(PropertyDeclarationSyntax property) => IsPrivateName(property.Name);

    private static bool TryGetComputedFieldKeySpec(
        PropertyDeclarationSyntax property,
        ClassFieldPlan plan,
        out bool needsCache)
    {
        needsCache = false;
        if ((property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
            (property.Modifiers & SyntaxModifiers.Accessor) != 0 ||
            IsPrivateProperty(property) ||
            property.Name is not ComputedPropertyNameSyntax computed ||
            IsSimpleComputedFieldKey(computed.Expression))
        {
            return false;
        }

        if (IsStaticProperty(property))
        {
            if (!plan.TransformPublicStaticFields && !plan.TransformStaticFieldsToBlocks)
            {
                return false;
            }

            needsCache = property.Initializer is not null || plan.UseDefine;
            return true;
        }

        if (!plan.MovePublicInstanceFields)
        {
            return false;
        }

        needsCache = property.Initializer is not null || plan.IncludeUninitializedPublicInstanceFields;
        return true;
    }

    private static bool IsSimpleComputedFieldKey(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax literal &&
        literal.Kind is SyntaxKind.StringLiteralExpression
            or SyntaxKind.NumericLiteralExpression
            or SyntaxKind.BigIntLiteralExpression
            or SyntaxKind.NoSubstitutionTemplateLiteral
            or SyntaxKind.TrueLiteralExpression
            or SyntaxKind.FalseLiteralExpression
            or SyntaxKind.NullLiteralExpression;

    private static bool IsPrivateName(NameSyntax name) => name.Value.StartsWith('#');

    private static bool IsStaticProperty(PropertyDeclarationSyntax property) => (property.Modifiers & SyntaxModifiers.Static) != 0;

    private static string SanitizeIdentifier(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(char.IsLetterOrDigit(character) || character == '_' || character == '$' ? character : '_');
        }

        return builder.Length == 0 ? "x" : builder.ToString();
    }

    private string AllocateTempName()
    {
        while (true)
        {
            var index = _nextTempIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var name = FormatTempVariableName(index);
            if (_reservedIdentifiers.Add(name))
            {
                return name;
            }
        }
    }

    private string AllocateGeneratedPrivateStorageBase()
    {
        while (true)
        {
            var index = _nextGeneratedPrivateStorageIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            return FormatTempVariableName(index);
        }
    }

    // Mirrors NameGenerator.makeTempVariableName in internal/printer/namegenerator.go:
    // temp names use _a.._z, skip _i and _n, then continue with _0, _1, ... .
    private static string FormatTempVariableName(int index)
    {
        return index < 26
            ? "_" + (char)('a' + index)
            : "_" + (index - 26).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool IsReservedTempSlot(int index) => index is 8 or 13;

    private string AllocateUniqueName(string baseName)
    {
        if (_reservedIdentifiers.Add(baseName))
        {
            return baseName;
        }

        var suffix = 1;
        while (true)
        {
            var candidate = baseName + "_" + suffix++;
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool ContainsThisOrClassReference(SyntaxNode node, string? className)
    {
        var found = false;
        Walk(node, current =>
        {
            if (current is ThisExpressionSyntax or SuperExpressionSyntax ||
                (className is not null && current is IdentifierExpressionSyntax identifier && identifier.Value == className))
            {
                found = true;
                return false;
            }

            return true;
        });
        return found;
    }

    private static bool ContainsLexicalSuperReference(SyntaxNode node)
    {
        var found = false;
        Walk(node, current =>
        {
            if (current is SuperExpressionSyntax)
            {
                found = true;
                return false;
            }

            if (current is ClassDeclarationSyntax or ClassExpressionSyntax or
                FunctionDeclarationSyntax or FunctionExpressionSyntax)
            {
                return false;
            }

            return true;
        });
        return found;
    }

    private static bool ClassContainsIdentifierReference(IReadOnlyList<ClassElementSyntax> members, string className)
    {
        foreach (var member in members)
        {
            if (ContainsThisOrClassReference(member, className))
            {
                return true;
            }
        }

        return false;
    }

    private static void Walk(SyntaxNode node, Func<SyntaxNode, bool> visitor)
    {
        if (!visitor(node))
        {
            return;
        }

        switch (node)
        {
            case BlockSyntax block:
                foreach (var statement in block.Statements) Walk(statement, visitor);
                break;
            case ExpressionStatementSyntax expression:
                Walk(expression.Expression, visitor);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                Walk(returnStatement.Expression, visitor);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null) Walk(declaration.Initializer, visitor);
                }

                break;
            case ExpressionSyntax expression:
                switch (expression)
                {
                    case IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax:
                        break;
                    case PropertyAccessExpressionSyntax access:
                        Walk(access.Expression, visitor);
                        break;
                    case ElementAccessExpressionSyntax element:
                        Walk(element.Expression, visitor);
                        Walk(element.ArgumentExpression, visitor);
                        break;
                    case CallExpressionSyntax call:
                        Walk(call.Expression, visitor);
                        foreach (var argument in call.Arguments) Walk(argument, visitor);
                        break;
                    case NewExpressionSyntax newExpression:
                        Walk(newExpression.Expression, visitor);
                        foreach (var argument in newExpression.Arguments) Walk(argument, visitor);
                        break;
                    case BinaryExpressionSyntax binary:
                        Walk(binary.Left, visitor);
                        Walk(binary.Right, visitor);
                        break;
                    case AssignmentExpressionSyntax assignment:
                        Walk(assignment.Left, visitor);
                        Walk(assignment.Right, visitor);
                        break;
                    case ConditionalExpressionSyntax conditional:
                        Walk(conditional.Condition, visitor);
                        Walk(conditional.WhenTrue, visitor);
                        Walk(conditional.WhenFalse, visitor);
                        break;
                    case ParenthesizedExpressionSyntax parenthesized:
                        Walk(parenthesized.Expression, visitor);
                        break;
                    case PrefixUnaryExpressionSyntax prefix:
                        Walk(prefix.Operand, visitor);
                        break;
                    case PostfixUnaryExpressionSyntax postfix:
                        Walk(postfix.Operand, visitor);
                        break;
                    case ArrayLiteralExpressionSyntax array:
                        foreach (var element in array.Elements) Walk(element, visitor);
                        break;
                    case ObjectLiteralExpressionSyntax objectLiteral:
                        foreach (var property in objectLiteral.Properties)
                        {
                            switch (property)
                            {
                                case PropertyAssignmentSyntax assignment:
                                    Walk(assignment.Initializer, visitor);
                                    break;
                                case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                                    Walk(shorthand.Initializer, visitor);
                                    break;
                                case SpreadAssignmentSyntax spread:
                                    Walk(spread.Expression, visitor);
                                    break;
                                case MethodDeclarationSyntax method:
                                    Walk(method, visitor);
                                    break;
                                case GetAccessorDeclarationSyntax getter:
                                    Walk(getter, visitor);
                                    break;
                                case SetAccessorDeclarationSyntax setter:
                                    Walk(setter, visitor);
                                    break;
                            }
                        }

                        break;
                    case SpreadElementSyntax spread:
                        Walk(spread.Expression, visitor);
                        break;
                    case AsExpressionSyntax asExpression:
                        Walk(asExpression.Expression, visitor);
                        break;
                    case TypeAssertionExpressionSyntax assertion:
                        Walk(assertion.Expression, visitor);
                        break;
                    case NonNullExpressionSyntax nonNull:
                        Walk(nonNull.Expression, visitor);
                        break;
                    case ArrowFunctionSyntax arrow:
                        if (arrow.Body is BlockSyntax arrowBlock)
                        {
                            foreach (var statement in arrowBlock.Statements) Walk(statement, visitor);
                        }
                        else
                        {
                            Walk((ExpressionSyntax)arrow.Body, visitor);
                        }

                        break;
                    case FunctionExpressionSyntax { Declaration.Body: not null } function:
                        foreach (var statement in function.Declaration.Body.Statements) Walk(statement, visitor);
                        break;
                    case TemplateExpressionSyntax template:
                        foreach (var span in template.Spans) Walk(span.Expression, visitor);
                        break;
                    case ClassExpressionSyntax classExpression:
                        foreach (var member in classExpression.Members) Walk(member, visitor);
                        break;
                }

                break;
            case PropertyDeclarationSyntax property:
                if (property.Initializer is not null) Walk(property.Initializer, visitor);
                break;
            case MethodDeclarationSyntax { Body: not null } method:
                foreach (var statement in method.Body.Statements) Walk(statement, visitor);
                break;
            case GetAccessorDeclarationSyntax { Body: not null } getter:
                foreach (var statement in getter.Body.Statements) Walk(statement, visitor);
                break;
            case SetAccessorDeclarationSyntax { Body: not null } setter:
                foreach (var statement in setter.Body.Statements) Walk(statement, visitor);
                break;
            case ConstructorDeclarationSyntax { Body: not null } constructor:
                foreach (var statement in constructor.Body.Statements) Walk(statement, visitor);
                break;
            case FunctionDeclarationSyntax { Body: not null } function:
                foreach (var statement in function.Body.Statements) Walk(statement, visitor);
                break;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                foreach (var statement in staticBlock.Body.Statements) Walk(statement, visitor);
                break;
            case ClassDeclarationSyntax classDeclaration:
                foreach (var member in classDeclaration.Members) Walk(member, visitor);
                break;
            case IfStatementSyntax ifStatement:
                Walk(ifStatement.Condition, visitor);
                Walk(ifStatement.ThenStatement, visitor);
                if (ifStatement.ElseStatement is not null) Walk(ifStatement.ElseStatement, visitor);
                break;
            case WhileStatementSyntax whileStatement:
                Walk(whileStatement.Condition, visitor);
                Walk(whileStatement.Statement, visitor);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerExpression is not null) Walk(forStatement.InitializerExpression, visitor);
                if (forStatement.Condition is not null) Walk(forStatement.Condition, visitor);
                if (forStatement.Incrementor is not null) Walk(forStatement.Incrementor, visitor);
                Walk(forStatement.Statement, visitor);
                break;
            case ThrowStatementSyntax throwStatement:
                Walk(throwStatement.Expression, visitor);
                break;
        }
    }

    private void WriteClassDeclaration(ClassDeclarationSyntax declaration, bool suppressExport = false, string? nameOverride = null)
    {
        WriteClassCore(
            declaration,
            declaration.Name,
            declaration.Modifiers,
            declaration.HeritageClauses,
            declaration.Members,
            suppressExport,
            isExpression: false,
            nameOverride);
    }

    private void WriteClassExpression(ClassExpressionSyntax expression)
    {
        WriteClassCore(
            expression,
            expression.Name,
            expression.Modifiers,
            expression.HeritageClauses,
            expression.Members,
            suppressExport: true,
            isExpression: true,
            nameOverride: null);
    }

    private void WriteClassCore(
        SyntaxNode node,
        IdentifierNameSyntax? name,
        SyntaxModifiers modifiers,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        bool suppressExport,
        bool isExpression,
        string? nameOverride)
    {
        if (IsStandardDecoratedClass(node, members))
        {
            if (_standardDecoratorsTransform)
            {
                WriteStandardTransformedClassCore(node, name, modifiers, heritageClauses, members, suppressExport, isExpression, nameOverride);
            }
            else
            {
                WriteStandardPreservedClassCore(node, name, modifiers, heritageClauses, members, suppressExport, isExpression, nameOverride);
            }

            return;
        }

        var previousPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        var previousSuppressAlias = _suppressClassAliasSubstitution;
        var previousForceCompact = _forceCompactFunctionBodies;
        _classPlans.TryGetValue(node, out var plan);
        _currentClassPlan = plan;
        _replaceThisWith = null;
        _suppressClassAliasSubstitution = false;
        if (node.HasDecorators || members.Any(static member => member.HasDecorators || ContainsParameterDecoratorsOnMember(member)))
        {
            _forceCompactFunctionBodies = true;
        }
        EnterNode(node);
        try
        {
            var classDeclaration = node as ClassDeclarationSyntax;
            var legacyDecorated = _legacyDecorators && !isExpression && classDeclaration is not null && HasMemberOrClassDecorators(classDeclaration);
            var legacyClassAlias = legacyDecorated && classDeclaration is not null &&
                (classDeclaration.HasDecorators || classDeclaration.Members
                    .OfType<ConstructorDeclarationSyntax>()
                    .Any(static constructor => constructor.Parameters.Any(static parameter => parameter.HasDecorators)));
            string? legacyLocalName = null;
            if (legacyDecorated)
            {
                legacyLocalName = nameOverride ?? classDeclaration!.Name?.Value ?? AllocateLegacyDefaultName();
                if (legacyClassAlias)
                {
                    var declarationName = classDeclaration!.Name;
                    var classKeywordStart = declarationName is not null
                        ? SourceMapRanges.FindToken(
                            classDeclaration.Source,
                            classDeclaration.Span.Start,
                            declarationName.Span.Start,
                            "class")
                        : -1;
                    if (classKeywordStart < 0)
                    {
                        classKeywordStart = classDeclaration.Span.Start;
                    }

                    MapSourcePosition(classKeywordStart);
                    _writer.Write("let ");
                    if (declarationName is not null)
                    {
                        MapSourcePosition(declarationName.Span.Start);
                    }

                    _writer.Write(legacyLocalName);
                    if (declarationName is not null)
                    {
                        MapSourcePosition(declarationName.Span.End);
                    }

                    _writer.Write(" = ");
                    MapSourcePosition(classKeywordStart);
                }
            }
            else if (_preserveDecorators && !isExpression && node.HasDecorators)
            {
                EmitDecoratorSyntaxLines(node.Decorators);
            }

            if (!suppressExport && !isExpression && !legacyClassAlias)
            {
                EmitExportPrefix(modifiers, node);
            }

            if (_preserveDecorators && isExpression && node.HasDecorators)
            {
                foreach (var decorator in node.Decorators)
                {
                    _writer.Write('@');
                    WriteExpression(decorator.Expression);
                    _writer.Write(' ');
                }
            }

            var wrapClassExpression = isExpression &&
                !node.HasDecorators &&
                plan is { NeedsClassExpressionWrapper: true } &&
                plan.ConstructorTempName is not null;
            if (wrapClassExpression)
            {
                _writer.Write('(');
                _writer.Write(plan!.ConstructorTempName!);
                _writer.Write(" = ");
                _writer.Indent();
            }

            _writer.Write("class");
            var legacyClassNameSpan = legacyClassAlias ? classDeclaration?.Name?.Span : null;
            if (legacyDecorated && classDeclaration!.Name is null)
            {
            }
            else if (nameOverride is not null)
            {
                _writer.Write(' ');
                if (legacyClassNameSpan is { } mappedOverrideName)
                {
                    MapSourcePosition(mappedOverrideName.Start);
                }

                _writer.Write(nameOverride);
                if (legacyClassNameSpan is { } mappedOverrideNameEnd)
                {
                    MapSourcePosition(mappedOverrideNameEnd.End);
                }
            }
            else if (name is not null)
            {
                _writer.Write(' ');
                if (legacyClassNameSpan is { } mappedName)
                {
                    MapSourcePosition(mappedName.Start);
                }

                WriteIdentifier(name);
                if (legacyClassNameSpan is { } mappedNameEnd)
                {
                    MapSourcePosition(mappedNameEnd.End);
                }
            }

            _suppressClassAliasSubstitution = true;
            WriteHeritageClauses(heritageClauses, name?.Span.End ?? -1);
            _suppressClassAliasSubstitution = false;
            var isDerived = heritageClauses.Any(static clause => clause.Token == SyntaxKind.ExtendsKeyword);
            WriteClassBodyWithPlan(members, isDerived, plan, node);
            ExitNode(node);
            if (wrapClassExpression)
            {
                _writer.Write(',');
                _writer.WriteLine();
                WriteClassExpressionPostExpressions(members, plan!, plan!.ConstructorTempName!);
                _writer.Write(plan!.ConstructorTempName!);
                _writer.Write(')');
                _writer.Unindent();
            }

            if (!isExpression)
            {
                if (legacyClassAlias)
                {
                    _writer.Write(';');
                    MapSourcePosition(SourceMapRanges.GetEnd(classDeclaration!));
                    _writer.WriteLine();
                }
                else
                {
                    _writer.WriteLine();
                }

                var earlyLegacyMemberExport = legacyDecorated &&
                    _cjsPlan?.IsActive == true &&
                    classDeclaration is not null &&
                    !classDeclaration.HasDecorators &&
                    !classDeclaration.Members
                        .OfType<ConstructorDeclarationSyntax>()
                        .Any(static constructor => constructor.Parameters.Any(static parameter => parameter.HasDecorators))
                    ? GetDirectCjsClassExport(classDeclaration, legacyLocalName!)
                    : null;
                var emittedEarlyLegacyMemberExport = false;
                if (plan is not null)
                {
                    if (earlyLegacyMemberExport is not null)
                    {
                        _writer.Write(GetCjsExportAccess(earlyLegacyMemberExport));
                        _writer.Write(" = ");
                        _writer.Write(legacyLocalName!);
                        _writer.WriteLine(";");
                        _cjsPlan!.EmittedLegacyClassExports.Add(classDeclaration!);
                        emittedEarlyLegacyMemberExport = true;
                    }

                    if (_cjsPlan?.IsActive == true &&
                        !isExpression &&
                        classDeclaration is not null &&
                        !legacyDecorated &&
                        _cjsPlan.AttachedExports.ContainsKey(classDeclaration))
                    {
                        _deferredClassPostStatements = (members, plan, name);
                    }
                    else
                    {
                        EmitPostClassStatements(members, plan, name);
                    }
                }

                if (legacyDecorated)
                {
                var cjsClassExport = _cjsPlan?.IsActive == true && classDeclaration is not null
                    ? GetDirectCjsClassExport(classDeclaration, legacyLocalName!)
                    : null;
                if (cjsClassExport is not null &&
                    classDeclaration is not null &&
                    !emittedEarlyLegacyMemberExport)
                {
                    _writer.Write(GetCjsExportAccess(cjsClassExport));
                    _writer.Write(" = ");
                    _writer.Write(legacyLocalName!);
                    _writer.WriteLine(";");
                    _cjsPlan!.EmittedLegacyClassExports.Add(classDeclaration);
                }

                foreach (var member in members)
                {
                    EmitLegacyMemberDecorators(member, legacyLocalName!);
                }

                EmitLegacyClassDecorators(classDeclaration!, legacyLocalName!, cjsClassExport);
                if (legacyClassAlias &&
                    (modifiers & SyntaxModifiers.Export) != 0 &&
                    _cjsPlan?.IsActive != true)
                    {
                        _emittedEsmModuleIndicator = true;
                        if ((modifiers & SyntaxModifiers.Default) != 0)
                        {
                            _writer.Write("export default ");
                            _writer.Write(legacyLocalName!);
                            _writer.WriteLine(";");
                        }
                        else
                        {
                            _writer.Write("export { ");
                            _writer.Write(legacyLocalName!);
                            _writer.WriteLine(" };");
                        }
                    }
                }
            }
        }
        finally
        {
            _currentClassPlan = previousPlan;
            _replaceThisWith = previousReplaceThis;
            _suppressClassAliasSubstitution = previousSuppressAlias;
            _forceCompactFunctionBodies = previousForceCompact;
        }
    }

    private void WriteClassBodyWithPlan(IReadOnlyList<ClassElementSyntax> members, bool isDerived, ClassFieldPlan? plan, SyntaxNode classNode)
    {
        _writer.WriteLine(" {");
        _writer.Indent();

        var instanceInitializers = CollectInstanceFieldInitializers(members, plan);
        var constructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static member => member.Body is not null);
        if (constructor is null && instanceInitializers.Count > 0)
        {
            WriteSyntheticConstructorWithPlan(instanceInitializers, isDerived, plan, classNode);
        }

        if (IsTargetAtLeast(2022) &&
            plan is { PendingComputedKeyExpressions.Count: > 0 })
        {
            WritePendingComputedKeyStaticBlock(plan);
        }

        if (plan?.EmitStandardPublicFields == true && constructor is not null)
        {
            foreach (var parameter in constructor.Parameters)
            {
                if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
                {
                    continue;
                }

                WriteIdentifier(parameter.Name);
                _writer.WriteLine(";");
            }
        }

        foreach (var member in members)
        {
            if (member is ClassStaticBlockDeclarationSyntax && plan?.TransformPrivate == true)
            {
                // Lowered static blocks are emitted after the class, so their leading
                // comments must stay attached to the post-class IIFE as well.
                continue;
            }

            if (WillEmitClassMember(member, plan))
            {
                WriteLeadingLineComments(member);
            }
            if (_preserveDecorators && member.HasDecorators && WillEmitClassMember(member, plan))
            {
                EmitDecoratorSyntaxLines(member.Decorators);
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    if (plan?.AutoAccessors.TryGetValue(property, out var autoAccessorPlan) == true)
                    {
                        WriteLoweredAutoAccessor(autoAccessorPlan, plan);
                    }
                    else if (ShouldEmitPropertyInClassBody(property, plan))
                    {
                        WriteNativeField(property);
                    }
                    else if (IsStaticProperty(property) && plan?.TransformStaticFieldsToBlocks == true && property.Initializer is not null)
                    {
                        _writer.Write("static { this");
                        if (property.Name is ComputedPropertyNameSyntax computed)
                        {
                            _writer.Write('[');
                            if (plan.ComputedPropertyKeyTemps.TryGetValue(property, out var computedKeyTemp))
                            {
                                _writer.Write(computedKeyTemp);
                            }
                            else
                            {
                                WriteExpression(computed.Expression);
                            }

                            _writer.Write(']');
                        }
                        else
                        {
                            WriteMemberAccessName(property.Name);
                        }

                        _writer.Write(" = ");
                        WriteExpression(property.Initializer);
                        _writer.WriteLine("; }");
                    }

                    break;
                case SemicolonClassElementSyntax:
                    _writer.WriteLine(";");
                    break;
                case ClassIndexSignatureSyntax:
                    break;
                case ConstructorDeclarationSyntax constructorDeclaration when constructorDeclaration.Body is not null:
                    EnterNode(constructorDeclaration);
                    WriteConstructorWithPlan(
                        constructorDeclaration,
                        instanceInitializers,
                        isDerived,
                        plan,
                        ShouldHoistInitializersToConstructor(members, constructorDeclaration.Parameters));
                    break;
                case MethodDeclarationSyntax method when method.Body is not null:
                    WriteMethodDeclaration(method);
                    break;
                case GetAccessorDeclarationSyntax getter when getter.Body is not null:
                    WriteAccessor(getter, getter.Modifiers, "get", getter.Name, getter.Parameters, getter.Body);
                    break;
                case SetAccessorDeclarationSyntax setter when setter.Body is not null:
                    WriteAccessor(setter, setter.Modifiers, "set", setter.Name, setter.Parameters, setter.Body);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    if (plan?.TransformPrivate != true)
                    {
                        EnterNode(staticBlock);
                        _writer.Write("static ");
                        _classStaticBlockAwaitDepth++;
                        try
                        {
                            EmitFunctionBody(staticBlock.Body, allowCompact: true);
                        }
                        finally
                        {
                            _classStaticBlockAwaitDepth--;
                        }

                        ExitNode(staticBlock);
                        _writer.WriteLine();
                    }

                    break;
            }
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private bool WillEmitClassMember(ClassElementSyntax member, ClassFieldPlan? plan) => member switch
    {
        PropertyDeclarationSyntax property => ShouldEmitPropertyInClassBody(property, plan),
        ConstructorDeclarationSyntax constructor => constructor.Body is not null,
        MethodDeclarationSyntax method => method.Body is not null,
        SemicolonClassElementSyntax => true,
        GetAccessorDeclarationSyntax getter => getter.Body is not null,
        SetAccessorDeclarationSyntax setter => setter.Body is not null,
        ClassStaticBlockDeclarationSyntax => plan?.TransformPrivate != true,
        _ => false,
    };

    private bool ShouldEmitPropertyInClassBody(PropertyDeclarationSyntax property, ClassFieldPlan? plan)
    {
        if (plan?.AutoAccessors.ContainsKey(property) == true)
        {
            return true;
        }

        var isPrivate = IsPrivateProperty(property);
        var isStatic = IsStaticProperty(property);
        if (isPrivate)
        {
            return plan?.TransformPrivate != true;
        }

        if (plan is null)
        {
            return false;
        }

        if (plan.EmitStandardPublicFields)
        {
            return true;
        }

        if (isStatic)
        {
            if (plan.TransformStaticFieldsToBlocks)
            {
                return false;
            }

            if (plan.TransformPublicStaticFields)
            {
                return false;
            }

            return true;
        }

        return !plan.MovePublicInstanceFields;
    }

    private void WriteNativeField(PropertyDeclarationSyntax field)
    {
        var searchStart = field.Span.Start;
        if (IsStaticProperty(field))
        {
            searchStart = WriteMappedModifier(field, searchStart, field.Name.Span.Start, "static");
        }

        if ((field.Modifiers & SyntaxModifiers.Accessor) != 0)
        {
            WriteMappedModifier(field, searchStart, field.Name.Span.Start, "accessor");
        }

        WritePropertyName(field.Name, GetLegacyDecoratorKeyTemp(field));

        if (field.Initializer is not null)
        {
            _writer.Write(" = ");
            WriteExpression(field.Initializer);
        }

        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(field));
        _writer.WriteLine();
        WriteTrailingLineComment(field, skipSemicolon: true);
    }

    private string? GetLegacyDecoratorKeyTemp(SyntaxNode member) =>
        _currentClassPlan is { } plan &&
        plan.LegacyDecoratorKeyTemps.TryGetValue(member, out var tempName)
            ? tempName
            : null;

    private void WriteLoweredAutoAccessor(AutoAccessorPlan autoAccessorPlan, ClassFieldPlan classPlan)
    {
        var property = autoAccessorPlan.Property;
        if (IsTargetAtLeast(2022))
        {
            if (autoAccessorPlan.IsStatic)
            {
                _writer.Write("static ");
            }

            _writer.Write(autoAccessorPlan.StoragePrivateName);
            if (property.Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(property.Initializer);
            }

            _writer.WriteLine(";");
        }

        WriteLoweredAutoAccessorGetter(autoAccessorPlan, classPlan);
        WriteLoweredAutoAccessorSetter(autoAccessorPlan, classPlan);
    }

    private void WriteLoweredAutoAccessorGetter(AutoAccessorPlan autoAccessorPlan, ClassFieldPlan classPlan)
    {
        if (autoAccessorPlan.IsStatic)
        {
            _writer.Write("static ");
        }

        _writer.Write("get ");
        if (autoAccessorPlan.Property.Name is ComputedPropertyNameSyntax computed)
        {
            _writer.Write('[');
            var injectWeakMaps = classPlan.WeakMapsInjectedIntoAutoAccessor &&
                                 ReferenceEquals(classPlan.WeakMapInjectionTarget, autoAccessorPlan);
            if (injectWeakMaps)
            {
                _writer.Write('(');
                var wroteWeakMap = false;
                foreach (var privateField in classPlan.PrivateFields.Values)
                {
                    if (privateField.IsStatic)
                    {
                        continue;
                    }

                    if (wroteWeakMap)
                    {
                        _writer.Write(", ");
                    }

                    _writer.Write(privateField.VariableName);
                    _writer.Write(" = new WeakMap()");
                    wroteWeakMap = true;
                }

                if (wroteWeakMap)
                {
                    _writer.Write(", ");
                }
            }

            if (autoAccessorPlan.KeyTempName is not null)
            {
                _writer.Write(autoAccessorPlan.KeyTempName);
                _writer.Write(" = ");
                WriteAssignmentExpression(computed.Expression);
            }
            else
            {
                WriteExpression(computed.Expression);
            }

            if (injectWeakMaps)
            {
                _writer.Write(')');
            }

            _writer.Write(']');
        }
        else
        {
            WritePropertyName(autoAccessorPlan.Property.Name);
        }

        _writer.Write("() { return ");
        WriteLoweredAutoAccessorStorageGet(autoAccessorPlan, classPlan);
        _writer.WriteLine("; }");
    }

    private void WriteLoweredAutoAccessorSetter(AutoAccessorPlan autoAccessorPlan, ClassFieldPlan classPlan)
    {
        if (autoAccessorPlan.IsStatic)
        {
            _writer.Write("static ");
        }

        _writer.Write("set ");
        if (autoAccessorPlan.Property.Name is ComputedPropertyNameSyntax &&
            autoAccessorPlan.KeyTempName is not null)
        {
            _writer.Write('[');
            _writer.Write(autoAccessorPlan.KeyTempName);
            _writer.Write(']');
        }
        else
        {
            WritePropertyName(autoAccessorPlan.Property.Name);
        }

        _writer.Write("(value) { ");
        if (IsTargetAtLeast(2022))
        {
            WriteLoweredAutoAccessorNativeReceiver(autoAccessorPlan, classPlan);
            _writer.Write('.');
            _writer.Write(autoAccessorPlan.StoragePrivateName);
            _writer.Write(" = value; }");
        }
        else
        {
            WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
            _writer.Write('(');
            if (autoAccessorPlan.IsStatic)
            {
                var temp = classPlan.ConstructorTempName ?? classPlan.ClassName ?? "this";
                _writer.Write(temp);
                _writer.Write(", ");
                _writer.Write(temp);
            }
            else
            {
                _writer.Write("this");
                _writer.Write(", ");
                _writer.Write(autoAccessorPlan.PrivateVariableName!);
            }

            _writer.Write(", value, \"f\"");
            if (autoAccessorPlan.IsStatic)
            {
                _writer.Write(", ");
                _writer.Write(autoAccessorPlan.PrivateVariableName!);
            }

            _writer.Write("); }");
        }

        _writer.WriteLine();
    }

    private void WriteLoweredAutoAccessorStorageGet(
        AutoAccessorPlan autoAccessorPlan,
        ClassFieldPlan classPlan)
    {
        if (IsTargetAtLeast(2022))
        {
            WriteLoweredAutoAccessorNativeReceiver(autoAccessorPlan, classPlan);
            _writer.Write('.');
            _writer.Write(autoAccessorPlan.StoragePrivateName);
            return;
        }

        WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
        _writer.Write('(');
        if (autoAccessorPlan.IsStatic)
        {
            var temp = classPlan.ConstructorTempName ?? classPlan.ClassName ?? "this";
            _writer.Write(temp);
            _writer.Write(", ");
            _writer.Write(temp);
        }
        else
        {
            _writer.Write("this");
            _writer.Write(", ");
            _writer.Write(autoAccessorPlan.PrivateVariableName!);
        }

        _writer.Write(", \"f\"");
        if (autoAccessorPlan.IsStatic)
        {
            _writer.Write(", ");
            _writer.Write(autoAccessorPlan.PrivateVariableName!);
        }

        _writer.Write(')');
    }

    private void WriteLoweredAutoAccessorNativeReceiver(
        AutoAccessorPlan autoAccessorPlan,
        ClassFieldPlan classPlan)
    {
        if (!autoAccessorPlan.IsStatic)
        {
            _writer.Write("this");
        }
        else
        {
            _writer.Write(classPlan.ClassName ?? "this");
        }
    }

    private List<(PropertyDeclarationSyntax Field, bool IsPrivate)> CollectInstanceFieldInitializers(
        IReadOnlyList<ClassElementSyntax> members,
        ClassFieldPlan? plan)
    {
        var initializers = new List<(PropertyDeclarationSyntax, bool)>();
        foreach (var property in members.OfType<PropertyDeclarationSyntax>())
        {
            if (IsStaticProperty(property) || (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            if (plan?.AutoAccessors.ContainsKey(property) == true)
            {
                if (!IsTargetAtLeast(2022))
                {
                    initializers.Add((property, false));
                }

                continue;
            }

            var isPrivate = IsPrivateProperty(property);
            if (isPrivate)
            {
                if (plan?.TransformPrivate == true)
                {
                    initializers.Add((property, true));
                }

                continue;
            }

            if (plan is null)
            {
                if (property.Initializer is not null) initializers.Add((property, false));
                continue;
            }

            if (!plan.MovePublicInstanceFields)
            {
                continue;
            }

            if (property.Initializer is not null || plan.IncludeUninitializedPublicInstanceFields)
            {
                initializers.Add((property, false));
            }
        }

        return initializers;
    }

    // Mirrors classFieldsTransformer.getClassFacts / WillHoistInitializersToConstructor in the
    // pinned oracle. Parameter-property assignments take the class-fields source-map shape only
    // when the class actually hoists initializers into its constructor.
    private bool ShouldHoistInitializersToConstructor(
        IReadOnlyList<ClassElementSyntax> members,
        IReadOnlyList<ParameterSyntax> constructorParameters)
    {
        var targetAtLeast2022 = IsTargetAtLeast(2022);
        var useDefine = _effectiveUseDefineForClassFields;
        var shouldTransformUsingSet = !useDefine;
        var shouldTransformUsingDefine = useDefine && !targetAtLeast2022;
        var shouldTransformPrivateElements = !targetAtLeast2022;
        var shouldTransformAutoAccessors = !_isTargetEsNext;

        var containsPublicInstanceFields = constructorParameters.Any(static parameter =>
            (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0 &&
            parameter.Name is IdentifierNameSyntax);
        var containsInitializedPublicInstanceFields = false;
        var containsInstancePrivateElements = false;
        var containsInstanceAutoAccessors = false;

        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                    {
                        break;
                    }

                    if ((property.Modifiers & SyntaxModifiers.Accessor) != 0)
                    {
                        containsInstanceAutoAccessors = true;
                        if (IsPrivateProperty(property))
                        {
                            containsInstancePrivateElements = true;
                        }
                    }
                    else if (IsPrivateProperty(property))
                    {
                        containsInstancePrivateElements = true;
                    }
                    else
                    {
                        containsPublicInstanceFields = true;
                        if (property.Initializer is not null)
                        {
                            containsInitializedPublicInstanceFields = true;
                        }
                    }

                    break;
                case MethodDeclarationSyntax method:
                    if ((method.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                        IsPrivateName(method.Name))
                    {
                        containsInstancePrivateElements = true;
                    }

                    break;
                case GetAccessorDeclarationSyntax getter:
                    if ((getter.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                        IsPrivateName(getter.Name))
                    {
                        containsInstancePrivateElements = true;
                    }

                    break;
                case SetAccessorDeclarationSyntax setter:
                    if ((setter.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                        IsPrivateName(setter.Name))
                    {
                        containsInstancePrivateElements = true;
                    }

                    break;
            }
        }

        return (shouldTransformUsingDefine && containsPublicInstanceFields) ||
               (shouldTransformUsingSet && containsInitializedPublicInstanceFields) ||
               (shouldTransformPrivateElements && containsInstancePrivateElements) ||
               (shouldTransformPrivateElements && containsInstanceAutoAccessors && shouldTransformAutoAccessors);
    }

    private void WriteSyntheticConstructorWithPlan(
        IReadOnlyList<(PropertyDeclarationSyntax Field, bool IsPrivate)> initializers,
        bool isDerived,
        ClassFieldPlan? plan,
        SyntaxNode classNode)
    {
        EnterNode(classNode);
        _writer.Write("constructor(");
        _writer.WriteLine(") {");
        _writer.Indent();
        EmitDetachedLeadingClassComments(classNode);
        PreparePrivateOperationTempsForSyntheticConstructor(classNode, initializers);
        EmitScopeTempDeclarations(classNode);
        EmitHoistedParameterPrologues(classNode);
        if (isDerived)
        {
            _writer.WriteLine("super(...arguments);");
        }

        foreach (var (field, isPrivate) in initializers)
        {
            EmitInstanceFieldInitializer(field, isPrivate, plan);
        }

        _writer.Unindent();
        var closeBracePosition = SourceMapRanges.FindLastByte(
            classNode.Source,
            classNode.Span.Start,
            classNode.Span.End,
            (byte)'}');
        if (closeBracePosition >= 0)
        {
            MapSourcePosition(closeBracePosition);
            _writer.Write('}');
            MapSourcePosition(closeBracePosition + 1);
            _writer.WriteLine();
        }
        else
        {
            _writer.WriteLine("}");
        }
    }

    private void WriteConstructorParameterList(ConstructorDeclarationSyntax constructor)
    {
        var previousSuppressAliasSubstitution = _suppressClassAliasSubstitution;
        _suppressClassAliasSubstitution = true;
        try
        {
            WriteParameterListPreservingDecorators(constructor.Parameters, constructor);
        }
        finally
        {
            _suppressClassAliasSubstitution = previousSuppressAliasSubstitution;
        }
    }

    private void WriteConstructorWithPlan(
        ConstructorDeclarationSyntax constructor,
        IReadOnlyList<(PropertyDeclarationSyntax Field, bool IsPrivate)> instanceInitializers,
        bool isDerived,
        ClassFieldPlan? plan,
        bool hoistInitializers)
    {
        var body = constructor.Body!;
        var hasParameterProperties = constructor.Parameters.Any(static parameter =>
            (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0);
        if (body.Statements.Count == 0 && instanceInitializers.Count == 0 && !hasParameterProperties && !HasBlockComments(body))
        {
            _writer.Write("constructor");
            WriteConstructorParameterList(constructor);
            _writer.Write(' ');
            EmitFunctionBody(body, parameters: constructor.Parameters);
            _writer.WriteLine();
            return;
        }

        var firstBodyStatement = body.Statements.FirstOrDefault();
        var firstIsSuperCall = firstBodyStatement is ExpressionStatementSyntax
        {
            Expression: CallExpressionSyntax { Expression: SuperExpressionSyntax }
        };
        if (instanceInitializers.Count == 0 &&
            !hasParameterProperties &&
            !HasBlockComments(body) &&
            body.Statements.Count > 0 &&
            ShouldEmitFunctionBodyOnSingleLine(body) &&
            _classStaticBlockAwaitDepth > 0 &&
            (!isDerived || firstIsSuperCall))
        {
            _writer.Write("constructor");
            WriteConstructorParameterList(constructor);
            _writer.Write(' ');
            PushCjsShadowScope(constructor.Parameters);
            EmitFunctionBody(body, parameters: constructor.Parameters);
            PopCjsShadowScope();
            ExitNode(constructor);
            _writer.WriteLine();
            return;
        }

        _writer.Write("constructor");
        WriteConstructorParameterList(constructor);
        _writer.WriteLine(" {");
        _writer.Indent();
        var objectRestScope = PushObjectRestScopeForBlock(body);
        PreparePrivateOperationTempsForConstructor(body, instanceInitializers);
        EmitScopeTempDeclarations(body);
        if (_objectRestTransformActive)
        {
            PrepareObjectRestAssignmentsForBlock(body);
            EmitObjectRestHoistedTempDeclaration(GetObjectRestHoistedTemps(body));
        }

        EmitHoistedParameterPrologues(body);
        var objectRestPlan = GetObjectRestParameterPlanForBlock(body);
        if (objectRestPlan is not null)
        {
            EmitObjectRestParameterPrologues(objectRestPlan);
        }
        EmitDeferredClassScopeTempDeclarations(body.Statements);
        PushCjsShadowScope(constructor.Parameters);
        var firstStatement = firstBodyStatement;
        var superStatementIndex = -1;
        if (isDerived)
        {
            for (var i = 0; i < body.Statements.Count; i++)
            {
                if (body.Statements[i] is ExpressionStatementSyntax { Expression: CallExpressionSyntax { Expression: SuperExpressionSyntax } })
                {
                    superStatementIndex = i;
                    break;
                }
            }
        }

        if (superStatementIndex == 0)
        {
            EmitStatement(body.Statements[0]);
        }
        else if (superStatementIndex > 0)
        {
            for (var i = 0; i < superStatementIndex; i++)
            {
                WriteLeadingLineComments(body.Statements[i]);
                EmitStatement(body.Statements[i]);
                WriteTrailingLineComment(body.Statements[i]);
            }

            WriteLeadingLineComments(body.Statements[superStatementIndex]);
            EmitStatement(body.Statements[superStatementIndex]);
            WriteTrailingLineComment(body.Statements[superStatementIndex]);
        }

        foreach (var parameter in constructor.Parameters)
        {
            if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
            {
                continue;
            }

            if (hoistInitializers)
            {
                // Mirrors the class-fields transformer: parameter properties become hoisted property
                // assignments whose statement and member-access ranges both contribute mappings.
                MapSourcePosition(SourceMapRanges.GetStart(parameter.Name));
                _writer.Write("this.");
                _writer.WriteUtf8(parameter.Name.Source.Slice(parameter.Name.Span));
                MapSourcePosition(SourceMapRanges.GetEnd(parameter.Name));
                _writer.Write(" = ");
                WriteIdentifier(parameter.Name);
                _writer.Write(';');
                MapSourcePosition(SourceMapRanges.GetEnd(parameter));
            }
            else
            {
                // Mirrors the runtime-syntax transformer: the synthesized property name is marked
                // EFNoSourceMap so only the local-name reference maps.
                _writer.Write("this.");
                _writer.WriteUtf8(parameter.Name.Source.Slice(parameter.Name.Span));
                _writer.Write(" = ");
                WriteIdentifier(parameter.Name);
                _writer.Write(';');
            }

            _writer.WriteLine();
        }

        foreach (var (field, isPrivate) in instanceInitializers)
        {
            EmitInstanceFieldInitializer(field, isPrivate, plan);
        }

        var start = superStatementIndex >= 0 ? superStatementIndex + 1 : 0;
        for (var i = start; i < body.Statements.Count; i++)
        {
            WriteLeadingLineComments(body.Statements[i]);
            EmitStatement(body.Statements[i]);
            WriteTrailingLineComment(body.Statements[i]);
        }

        PopCjsShadowScope();
        PopObjectRestScope(objectRestScope);
        _writer.Unindent();
        var closeBracePosition = SourceMapRanges.FindLastByte(
            body.Source,
            body.Span.Start,
            body.Span.End,
            (byte)'}');
        if (closeBracePosition >= 0)
        {
            MapSourcePosition(closeBracePosition);
            _writer.Write('}');
            MapSourcePosition(closeBracePosition + 1);
            ExitNode(constructor);
            _writer.WriteLine();
        }
        else
        {
            _writer.WriteLine("}");
        }
    }

    private void EmitInstanceFieldInitializer(PropertyDeclarationSyntax field, bool isPrivate, ClassFieldPlan? plan)
    {
        string? computedKeyTemp = null;
        if (plan is not null)
        {
            plan.ComputedPropertyKeyTemps.TryGetValue(field, out computedKeyTemp);
        }

        if (plan?.AutoAccessors.TryGetValue(field, out var autoAccessorPlan) == true)
        {
            if (autoAccessorPlan.PrivateVariableName is not null)
            {
                _writer.Write(autoAccessorPlan.PrivateVariableName);
                _writer.Write(".set(this, ");
                if (field.Initializer is not null) WriteExpression(field.Initializer);
                else _writer.Write("void 0");
                _writer.WriteLine(");");
            }

            return;
        }

        WriteLeadingLineComments(field);
        MapSourcePosition(SourceMapRanges.GetStart(field.Name));
        if (isPrivate && plan is not null && plan.PrivateFields.TryGetValue(field.Name.Value, out var privateInfo))
        {
            _writer.Write(privateInfo.VariableName);
            _writer.Write(".set(this, ");
            if (field.Initializer is not null) WriteExpression(field.Initializer);
            else _writer.Write("void 0");
            _writer.Write(");");
            MapSourcePosition(SourceMapRanges.GetEnd(field));
            _writer.WriteLine();
            return;
        }

        if (plan?.UseDefine == true && !IsTargetAtLeast(2022))
        {
            EmitDefineProperty(
                "this",
                field.Name,
                field.Initializer,
                isStatic: false,
                computedKeyTemp: computedKeyTemp);
            return;
        }

        _writer.Write("this");
        if (field.Name is ComputedPropertyNameSyntax computed)
        {
            _writer.Write('[');
            if (computedKeyTemp is not null)
            {
                _writer.Write(computedKeyTemp);
            }
            else
            {
                WriteExpression(computed.Expression);
            }

            _writer.Write(']');
            MapSourcePosition(SourceMapRanges.GetEnd(field.Name));
        }
        else
        {
            WriteMemberAccessName(field.Name);
            MapSourcePosition(SourceMapRanges.GetEnd(field.Name));
        }

        _writer.Write(" = ");
        if (field.Initializer is not null) WriteExpression(field.Initializer);
        else _writer.Write("void 0");
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(field));
        _writer.WriteLine();
        WriteTrailingLineComment(field, skipSemicolon: true);
    }

    private void EmitDefineProperty(
        string receiver,
        NameSyntax name,
        ExpressionSyntax? initializer,
        bool isStatic,
        bool commaTerminated = false,
        string? computedKeyTemp = null)
    {
        _writer.Write("Object.defineProperty(");
        _writer.Write(receiver);
        _writer.Write(", ");
        if (name is ComputedPropertyNameSyntax computed)
        {
            if (computedKeyTemp is not null)
            {
                _writer.Write(computedKeyTemp);
            }
            else
            {
                WriteExpression(computed.Expression);
            }
        }
        else if (name is IdentifierNameSyntax identifier)
        {
            _writer.Write(QuoteJavaScriptString(identifier.Value));
        }
        else
        {
            _writer.WriteUtf8(name.Source.Slice(name.Span));
        }

        _writer.WriteLine(", {");
        _writer.Indent();
        _writer.WriteLine("enumerable: true,");
        _writer.WriteLine("configurable: true,");
        _writer.WriteLine("writable: true,");
        _writer.Write("value: ");
        if (initializer is not null) WriteExpression(initializer);
        else _writer.Write("void 0");
        _writer.WriteLine();
        _writer.Unindent();
        _writer.WriteLine(commaTerminated ? "})," : "});");
    }

    private void WritePendingComputedKeyStaticBlock(ClassFieldPlan plan)
    {
        _writer.Write("static { ");
        for (var i = 0; i < plan.PendingComputedKeyExpressions.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var pending = plan.PendingComputedKeyExpressions[i];
            if (pending.TempName is not null)
            {
                _writer.Write(pending.TempName);
                _writer.Write(" = ");
                WriteAssignmentExpression(pending.Expression);
            }
            else
            {
                WriteExpression(pending.Expression);
            }
        }

        _writer.WriteLine("; }");
    }

    private void EmitWithStaticInitializerContext(
        ClassFieldPlan plan,
        string? classTempName,
        string replaceThis,
        Action writeInitializer)
    {
        var previousSuperTempName = _staticBlockSuperTempName;
        var previousClassTempName = _staticBlockClassTempName;
        var previousValueTemps = _staticBlockSuperValueTemps;
        var previousKeyTemps = _staticBlockSuperKeyTemps;
        var previousUpdatePlans = _staticBlockSuperUpdatePlans;
        var previousReplaceThis = _replaceThisWith;
        _staticBlockSuperTempName = plan.SuperClassTempName;
        _staticBlockClassTempName = classTempName;
        _staticBlockSuperValueTemps = plan.SuperValueTemps;
        _staticBlockSuperKeyTemps = plan.SuperKeyTemps;
        _staticBlockSuperUpdatePlans = plan.SuperUpdatePlans;
        _replaceThisWith = replaceThis;
        try
        {
            writeInitializer();
        }
        finally
        {
            _staticBlockSuperKeyTemps = previousKeyTemps;
            _staticBlockSuperValueTemps = previousValueTemps;
            _staticBlockSuperUpdatePlans = previousUpdatePlans;
            _staticBlockClassTempName = previousClassTempName;
            _staticBlockSuperTempName = previousSuperTempName;
            _replaceThisWith = previousReplaceThis;
        }
    }

    private void EmitPostClassStatements(IReadOnlyList<ClassElementSyntax> members, ClassFieldPlan plan, IdentifierNameSyntax? className)
    {
        if (!plan.TransformPrivate && plan.TransformStaticFieldsToBlocks)
        {
            return;
        }

        var receiver = className?.Value ?? plan.ConstructorTempName;
        if (receiver is null)
        {
            return;
        }

        var wrotePendingExpression = false;
        if (plan.ConstructorTempName is not null && className is not null)
        {
            _writer.Write(plan.ConstructorTempName);
            _writer.Write(" = ");
            WriteIdentifier(className);
            wrotePendingExpression = true;
        }

        if (plan.TransformPrivate && !plan.WeakMapsInjectedIntoAutoAccessor)
        {
            foreach (var privateField in plan.PrivateFields.Values)
            {
                if (privateField.IsStatic) continue;
                if (wrotePendingExpression)
                {
                    _writer.Write(", ");
                }

                _writer.Write(privateField.VariableName);
                _writer.Write(" = new WeakMap()");
                wrotePendingExpression = true;
            }
        }

        if (!IsTargetAtLeast(2022))
        {
            foreach (var pending in plan.PendingComputedKeyExpressions)
            {
                if (wrotePendingExpression)
                {
                    _writer.Write(", ");
                }

                if (pending.TempName is not null)
                {
                    _writer.Write(pending.TempName);
                    _writer.Write(" = ");
                    WriteAssignmentExpression(pending.Expression);
                }
                else
                {
                    WriteExpression(pending.Expression);
                }

                wrotePendingExpression = true;
            }
        }

        if (wrotePendingExpression)
        {
            _writer.WriteLine(";");
        }

        var mapAssignmentEndToName = plan.RequiresConstructorTemp ||
            plan.RequiresSuperClassTemp ||
            plan.PrivateFields.Count > 0 ||
            plan.PrivateAccesses.Count > 0 ||
            members.Any(static member => member is PropertyDeclarationSyntax property &&
                (property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
                (property.Initializer is not null || (property.Modifiers & SyntaxModifiers.Accessor) != 0));

        foreach (var member in members)
        {
            if (member is ClassStaticBlockDeclarationSyntax staticBlock)
            {
                if (!plan.TransformPrivate) continue;
                EmitStaticBlockIife(staticBlock, plan);
                continue;
            }

            if (member is not PropertyDeclarationSyntax property ||
                !IsStaticProperty(property) ||
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            if (IsPrivateProperty(property))
            {
                if (!plan.TransformPrivate || !plan.PrivateFields.TryGetValue(property.Name.Value, out var privateInfo))
                {
                    continue;
                }

                EmitWithStaticInitializerContext(
                    plan,
                    plan.ConstructorTempName,
                    plan.ConstructorTempName ?? plan.ClassName ?? receiver,
                    () =>
                    {
                        WriteLeadingLineComments(property);
                        _writer.Write(privateInfo.VariableName);
                        _writer.Write(" = { value: ");
                        if (property.Initializer is not null) WriteExpression(property.Initializer);
                        else _writer.Write("void 0");
                        _writer.WriteLine(" };");
                    });
            }
            else if (plan.AutoAccessors.TryGetValue(property, out var autoAccessorPlan) &&
                     autoAccessorPlan.IsStatic &&
                     autoAccessorPlan.PrivateVariableName is not null)
            {
                EmitWithStaticInitializerContext(
                    plan,
                    plan.ConstructorTempName,
                    plan.ConstructorTempName ?? plan.ClassName ?? receiver,
                    () =>
                    {
                        _writer.Write(autoAccessorPlan.PrivateVariableName);
                        _writer.Write(" = { value: ");
                        if (property.Initializer is not null) WriteExpression(property.Initializer);
                        else _writer.Write("void 0");
                        _writer.WriteLine(" };");
                    });
            }
            else if (plan.TransformPublicStaticFields || plan.TransformStaticFieldsToBlocks)
            {
                if (!plan.TransformPublicStaticFields) continue;
                if (property.Initializer is null && !plan.UseDefine) continue;
                var previousSuperTempName = _staticBlockSuperTempName;
                var previousClassTempName = _staticBlockClassTempName;
                var previousValueTemps = _staticBlockSuperValueTemps;
                var previousKeyTemps = _staticBlockSuperKeyTemps;
                var previousUpdatePlans = _staticBlockSuperUpdatePlans;
                var previousReplaceThis = _replaceThisWith;
                _staticBlockSuperTempName = plan.SuperClassTempName;
                _staticBlockClassTempName = plan.ConstructorTempName;
                _staticBlockSuperValueTemps = plan.SuperValueTemps;
                _staticBlockSuperKeyTemps = plan.SuperKeyTemps;
                _staticBlockSuperUpdatePlans = plan.SuperUpdatePlans;
                _replaceThisWith = plan.ConstructorTempName ?? plan.ClassName;
                try
                {
                    plan.ComputedPropertyKeyTemps.TryGetValue(property, out var computedKeyTemp);
                    WriteLeadingLineComments(property);
                    if (plan.UseDefine)
                    {
                        EmitDefineProperty(
                            receiver,
                            property.Name,
                            property.Initializer,
                            isStatic: true,
                            computedKeyTemp: computedKeyTemp);
                    }
                    else
                    {
                        MapSourcePosition(SourceMapRanges.GetStart(property.Name));
                        _writer.Write(receiver);
                        if (property.Name is ComputedPropertyNameSyntax computed)
                        {
                            _writer.Write('[');
                            if (computedKeyTemp is not null)
                            {
                                _writer.Write(computedKeyTemp);
                            }
                            else
                            {
                                WriteExpression(computed.Expression);
                            }

                            _writer.Write(']');
                            MapSourcePosition(SourceMapRanges.GetEnd(property.Name));
                        }
                        else
                        {
                            WriteMemberAccessName(property.Name);
                            MapSourcePosition(SourceMapRanges.GetEnd(property.Name));
                        }

                        _writer.Write(" = ");
                        WriteExpression(property.Initializer!);
                        if (mapAssignmentEndToName)
                        {
                            MapSourcePosition(SourceMapRanges.GetEnd(property.Name));
                        }

                        _writer.Write(';');
                        MapSourcePosition(SourceMapRanges.GetEnd(property));
                        _writer.WriteLine();
                        WriteTrailingLineComment(property, skipSemicolon: true);
                    }
                }
                finally
                {
                    _staticBlockSuperKeyTemps = previousKeyTemps;
                    _staticBlockSuperValueTemps = previousValueTemps;
                    _staticBlockSuperUpdatePlans = previousUpdatePlans;
                    _staticBlockClassTempName = previousClassTempName;
                    _staticBlockSuperTempName = previousSuperTempName;
                    _replaceThisWith = previousReplaceThis;
                }
            }
        }
    }

    private void WriteMemberAccessName(NameSyntax name)
    {
        if (name is IdentifierNameSyntax ||
            name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier })
        {
            _writer.Write('.');
            _writer.WriteUtf8(name.Source.Slice(name.Span));
            return;
        }

        _writer.Write('[');
        _writer.WriteUtf8(name.Source.Slice(name.Span));
        _writer.Write(']');
    }

    private void WriteClassExpressionPostExpressions(IReadOnlyList<ClassElementSyntax> members, ClassFieldPlan plan, string receiver)
    {
        if (plan.TransformPrivate && !plan.WeakMapsInjectedIntoAutoAccessor)
        {
            foreach (var privateField in plan.PrivateFields.Values)
            {
                if (privateField.IsStatic) continue;
                _writer.Write(privateField.VariableName);
                _writer.WriteLine(" = new WeakMap(),");
            }
        }

        if (!IsTargetAtLeast(2022))
        {
            foreach (var pending in plan.PendingComputedKeyExpressions)
            {
                if (pending.TempName is not null)
                {
                    _writer.Write(pending.TempName);
                    _writer.Write(" = ");
                    WriteAssignmentExpression(pending.Expression);
                }
                else
                {
                    WriteExpression(pending.Expression);
                }

                _writer.WriteLine(",");
            }
        }

        if (plan.ClassExpressionAssignedName is not null)
        {
            WriteHelperReference(EmitHelperKind.SetFunctionName);
            _writer.Write('(');
            _writer.Write(receiver);
            _writer.Write(", ");
            _writer.Write(QuoteJavaScriptString(plan.ClassExpressionAssignedName));
            _writer.WriteLine("),");
        }

        foreach (var member in members)
        {
            if (member is ClassStaticBlockDeclarationSyntax staticBlock)
            {
                if (!plan.TransformPrivate) continue;
                EmitStaticBlockIife(staticBlock, plan, commaTerminated: true);
                continue;
            }

            if (member is not PropertyDeclarationSyntax property ||
                !IsStaticProperty(property) ||
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            if (IsPrivateProperty(property))
            {
                if (!plan.TransformPrivate || !plan.PrivateFields.TryGetValue(property.Name.Value, out var privateInfo))
                {
                    continue;
                }

                EmitWithStaticInitializerContext(plan, receiver, receiver, () =>
                {
                    _writer.Write(privateInfo.VariableName);
                    _writer.Write(" = { value: ");
                    if (property.Initializer is not null) WriteExpression(property.Initializer);
                    else _writer.Write("void 0");
                    _writer.WriteLine(" },");
                });
            }
            else if (plan.AutoAccessors.TryGetValue(property, out var autoAccessorPlan) &&
                     autoAccessorPlan.IsStatic &&
                     autoAccessorPlan.PrivateVariableName is not null)
            {
                EmitWithStaticInitializerContext(plan, receiver, receiver, () =>
                {
                    _writer.Write(autoAccessorPlan.PrivateVariableName);
                    _writer.Write(" = { value: ");
                    if (property.Initializer is not null) WriteExpression(property.Initializer);
                    else _writer.Write("void 0");
                    _writer.WriteLine(" },");
                });
            }
            else if (plan.TransformPublicStaticFields)
            {
                if (property.Initializer is null && !plan.UseDefine) continue;
                var previousSuperTempName = _staticBlockSuperTempName;
                var previousClassTempName = _staticBlockClassTempName;
                var previousValueTemps = _staticBlockSuperValueTemps;
                var previousKeyTemps = _staticBlockSuperKeyTemps;
                var previousUpdatePlans = _staticBlockSuperUpdatePlans;
                var previousReplaceThis = _replaceThisWith;
                _staticBlockSuperTempName = plan.SuperClassTempName;
                _staticBlockClassTempName = receiver;
                _staticBlockSuperValueTemps = plan.SuperValueTemps;
                _staticBlockSuperKeyTemps = plan.SuperKeyTemps;
                _staticBlockSuperUpdatePlans = plan.SuperUpdatePlans;
                _replaceThisWith = receiver;
                try
                {
                    plan.ComputedPropertyKeyTemps.TryGetValue(property, out var computedKeyTemp);
                    if (plan.UseDefine)
                    {
                        EmitDefineProperty(
                            receiver,
                            property.Name,
                            property.Initializer,
                            isStatic: true,
                            commaTerminated: true,
                            computedKeyTemp: computedKeyTemp);
                    }
                    else
                    {
                        _writer.Write(receiver);
                        if (property.Name is ComputedPropertyNameSyntax computed)
                        {
                            _writer.Write('[');
                            if (computedKeyTemp is not null)
                            {
                                _writer.Write(computedKeyTemp);
                            }
                            else
                            {
                                WriteExpression(computed.Expression);
                            }

                            _writer.Write(']');
                        }
                        else
                        {
                            _writer.Write('.');
                            WriteIdentifier(property.Name);
                        }

                        _writer.Write(" = ");
                        WriteExpression(property.Initializer!);
                        _writer.WriteLine(",");
                    }
                }
                finally
                {
                    _staticBlockSuperKeyTemps = previousKeyTemps;
                    _staticBlockSuperValueTemps = previousValueTemps;
                    _staticBlockSuperUpdatePlans = previousUpdatePlans;
                    _staticBlockClassTempName = previousClassTempName;
                    _staticBlockSuperTempName = previousSuperTempName;
                    _replaceThisWith = previousReplaceThis;
                }
            }
        }
    }

    private void EmitStaticBlockIife(ClassStaticBlockDeclarationSyntax staticBlock, ClassFieldPlan plan, bool commaTerminated = false)
    {
        WriteLeadingLineComments(staticBlock);
        var previousReplaceThis = _replaceThisWith;
        _replaceThisWith = plan.ConstructorTempName ?? plan.ClassName;
        var previousSuperTempName = _staticBlockSuperTempName;
        var previousClassTempName = _staticBlockClassTempName;
        var previousValueTemps = _staticBlockSuperValueTemps;
        var previousKeyTemps = _staticBlockSuperKeyTemps;
        var previousUpdatePlans = _staticBlockSuperUpdatePlans;
        var staticBlockTemps = PrepareStaticBlockSuperRewrite(
            staticBlock.Body,
            plan,
            plan.ConstructorTempName ?? plan.ClassName);
        PreparePrivateOperationTempsForScope(staticBlock.Body, null, staticBlock.Body.Statements);
        if (GetPrivateOperationTempDeclarationsForScope(staticBlock.Body) is { Count: > 0 } privateTemps)
        {
            staticBlockTemps.AddRange(privateTemps);
        }

        _writer.WriteLine("(() => {");
        _writer.Indent();
        if (staticBlockTemps.Count > 0)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", staticBlockTemps));
            _writer.WriteLine(";");
        }

        EmitScopeTempDeclarations(staticBlock.Body, includePrivate: false);
        _classStaticBlockAwaitDepth++;
        try
        {
        if (staticBlock.Body.Statements.Count == 0)
        {
            EmitBlockComments(staticBlock.Body);
        }
        else
        {
            EmitLoweredStaticBlockStatements(staticBlock.Body);
        }
        }
        finally
        {
            _classStaticBlockAwaitDepth--;
        }

        _writer.Unindent();
        _writer.WriteLine(commaTerminated ? "})()," : "})();");
        _staticBlockSuperKeyTemps = previousKeyTemps;
        _staticBlockSuperValueTemps = previousValueTemps;
        _staticBlockSuperUpdatePlans = previousUpdatePlans;
        _staticBlockClassTempName = previousClassTempName;
        _staticBlockSuperTempName = previousSuperTempName;
        _replaceThisWith = previousReplaceThis;
    }

    private void WriteIdentifierExpression(IdentifierExpressionSyntax identifier)
    {
        if (_asyncArgumentsCaptureName is not null && identifier.Value == "arguments")
        {
            _writer.Write(_asyncArgumentsCaptureName);
            return;
        }

        if (TryGetNamespaceQualifiedReference(identifier.Value, out var namespacePrefix))
        {
            _writer.Write(namespacePrefix);
            _writer.Write('.');
            _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
            return;
        }

        if (TryWriteCjsMappedIdentifier(identifier.Value))
        {
            return;
        }

        if (!_suppressClassAliasSubstitution &&
            _currentClassPlan?.SubstituteClassReferences == true &&
            _currentClassPlan.ConstructorTempName is not null &&
            identifier.Value == _currentClassPlan.ClassName)
        {
            _writer.Write(_currentClassPlan.ConstructorTempName);
            return;
        }

        _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
    }

    private void WriteThisExpression()
    {
        if (_replaceThisWith is not null)
        {
            _writer.Write(_replaceThisWith);
        }
        else
        {
            _writer.Write("this");
        }
    }

    private bool TryWritePrivateFieldAccess(PropertyAccessExpressionSyntax access)
    {
        if (_currentClassPlan?.TransformPrivate != true || !IsPrivateName(access.Name))
        {
            return false;
        }

        if (!_currentClassPlan.PrivateFields.TryGetValue(access.Name.Value, out var info))
        {
            if (_currentClassPlan.PrivateAccesses.TryGetValue(access.Name.Value, out var accessInfo))
            {
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
                _writer.Write("(");
                WriteExpression(access.Expression);
                _writer.Write(", ");
                WritePrivateAccessState(accessInfo);
                _writer.Write(", ");
                _writer.Write(accessInfo.IsMethod && !accessInfo.IsDescriptorBacked ? "\"m\"" : "\"a\"");
                if (accessInfo.GetterName is not null)
                {
                    _writer.Write(", ");
                    _writer.Write(accessInfo.GetterName);
                }

                _writer.Write(')');
                return true;
            }

            // Private identifiers from another class have no mapping in the current
            // transform; the oracle's printer emits the receiver access but drops
            // the private name.
            WriteExpression(access.Expression);
            _writer.Write('.');
            return true;
        }

        WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
        _writer.Write("(");
        WriteExpression(access.Expression);
        _writer.Write(", ");
        if (info.IsStatic)
        {
            _writer.Write(_currentClassPlan.ConstructorTempName ?? _currentClassPlan.ClassName ?? "void 0");
            _writer.Write(", \"f\", ");
            _writer.Write(info.VariableName);
        }
        else
        {
            _writer.Write(info.VariableName);
            _writer.Write(", \"f\"");
        }

        _writer.Write(')');
        return true;
    }

    private bool TryWritePrivateFieldIn(BinaryExpressionSyntax binary)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            binary.OperatorToken != SyntaxKind.InKeyword ||
            binary.Left is not IdentifierExpressionSyntax { Kind: SyntaxKind.PrivateIdentifier } privateIdentifier ||
            !_currentClassPlan.PrivateFields.TryGetValue(privateIdentifier.Value, out var info))
        {
            return false;
        }

        WriteHelperReference(EmitHelperKind.ClassPrivateFieldIn);
        _writer.Write("(");
        _writer.Write(info.VariableName);
        _writer.Write(", ");
        WriteExpression(binary.Right);
        _writer.Write(')');
        return true;
    }

    private bool TryWritePrivateFieldAssignment(AssignmentExpressionSyntax assignment)
    {
        if (_currentClassPlan?.TransformPrivate != true)
        {
            return false;
        }

        var assignmentAccess = UnwrapPrivateAssignmentTarget(assignment.Left) as PropertyAccessExpressionSyntax;
        if (assignment.OperatorToken != SyntaxKind.EqualsToken)
        {
            return assignmentAccess is not null &&
                   IsPrivateName(assignmentAccess.Name) &&
                   TryWritePrivateOperationCompoundAssignment(assignment);
        }

        if (assignmentAccess is null || !IsPrivateName(assignmentAccess.Name))
        {
            return false;
        }

        var access = assignmentAccess;

        if (!_currentClassPlan.PrivateFields.TryGetValue(access.Name.Value, out var info))
        {
            if (!_currentClassPlan.PrivateAccesses.TryGetValue(access.Name.Value, out var accessInfo) ||
                accessInfo.SetterName is null)
            {
                return false;
            }

            WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
            _writer.Write("(");
            WriteExpression(access.Expression);
            _writer.Write(", ");
            WritePrivateAccessState(accessInfo);
            _writer.Write(", ");
            WriteExpression(assignment.Right);
            _writer.Write(", \"a\", ");
            _writer.Write(accessInfo.SetterName!);
            _writer.Write(')');
            return true;
        }

        WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
        _writer.Write("(");
        WriteExpression(access.Expression);
        _writer.Write(", ");
        if (info.IsStatic)
        {
            _writer.Write(_currentClassPlan.ConstructorTempName ?? _currentClassPlan.ClassName ?? "void 0");
            _writer.Write(", ");
            WriteExpression(assignment.Right);
            _writer.Write(", \"f\", ");
            _writer.Write(info.VariableName);
        }
        else
        {
            _writer.Write(info.VariableName);
            _writer.Write(", ");
            WriteExpression(assignment.Right);
            _writer.Write(", \"f\"");
        }

        _writer.Write(')');
        return true;
    }

    private bool TryWritePrivateDestructuringAssignment(AssignmentExpressionSyntax assignment, bool needsValue)
    {
        if (assignment.OperatorToken != SyntaxKind.EqualsToken ||
            _currentClassPlan?.TransformPrivate != true ||
            _privateDestructuringPlansStorage is null ||
            !_privateDestructuringPlansStorage.TryGetValue(assignment, out var destructuringPlan) ||
            destructuringPlan.Targets.Count == 0)
        {
            return false;
        }

        var left = SkipParentheses(assignment.Left);
        var wrapInParentheses = needsValue && !_suppressPrivateDestructuringAssignmentParens;
        if (wrapInParentheses) _writer.Write('(');

        var firstReceiver = true;
        foreach (var targetPlan in destructuringPlan.Targets)
        {
            if (!firstReceiver) _writer.Write(", ");
            firstReceiver = false;
            _writer.Write(targetPlan.ReceiverTempName);
            _writer.Write(" = ");
            WriteExpression(targetPlan.Target.Expression);
        }

        if (!firstReceiver) _writer.Write(", ");
        WritePrivateDestructuringTarget(left, destructuringPlan);
        _writer.Write(" = ");
        WriteExpression(assignment.Right);
        if (wrapInParentheses) _writer.Write(')');
        return true;
    }

    private void WritePrivateDestructuringTarget(
        ExpressionSyntax target,
        PrivateDestructuringPlan destructuringPlan)
    {
        if (target is ParenthesizedExpressionSyntax parenthesized)
        {
            _writer.Write('(');
            WritePrivateDestructuringTarget(parenthesized.Expression, destructuringPlan);
            _writer.Write(')');
            return;
        }

        foreach (var targetPlan in destructuringPlan.Targets)
        {
            if (ReferenceEquals(targetPlan.Target, target))
            {
                WritePrivateDestructuringSetterWrapper(targetPlan);
                return;
            }
        }

        if (target is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } defaultAssignment)
        {
            WritePrivateDestructuringTarget(defaultAssignment.Left, destructuringPlan);
            _writer.Write(" = ");
            WriteExpression(defaultAssignment.Right);
            return;
        }

        if (target is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } defaultBinary)
        {
            WritePrivateDestructuringTarget(defaultBinary.Left, destructuringPlan);
            _writer.Write(" = ");
            WriteExpression(defaultBinary.Right);
            return;
        }

        switch (target)
        {
            case ArrayLiteralExpressionSyntax array:
                _writer.Write('[');
                for (var i = 0; i < array.Elements.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    var element = array.Elements[i];
                    if (element is OmittedExpressionSyntax)
                    {
                        continue;
                    }

                    if (element is SpreadElementSyntax spread)
                    {
                        _writer.Write("...");
                        WritePrivateDestructuringTarget(spread.Expression, destructuringPlan);
                    }
                    else
                    {
                        WritePrivateDestructuringTarget(element, destructuringPlan);
                    }
                }

                _writer.Write(']');
                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                _writer.Write("{ ");
                var wroteProperty = false;
                foreach (var property in objectLiteral.Properties)
                {
                    if (wroteProperty) _writer.Write(", ");
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            WritePropertyName(assignment.Name);
                            _writer.Write(": ");
                            WritePrivateDestructuringTarget(assignment.Initializer, destructuringPlan);
                            wroteProperty = true;
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            WriteIdentifier(shorthand.Name);
                            if (shorthand.Initializer is not null)
                            {
                                _writer.Write(" = ");
                                WriteExpression(shorthand.Initializer);
                            }

                            wroteProperty = true;
                            break;
                        case SpreadAssignmentSyntax spread:
                            _writer.Write("...");
                            WritePrivateDestructuringTarget(spread.Expression, destructuringPlan);
                            wroteProperty = true;
                            break;
                    }
                }

                _writer.Write(" }");
                return;
            default:
                WriteExpression(target);
                return;
        }
    }

    private void WritePrivateDestructuringSetterWrapper(PrivateDestructuringTargetPlan targetPlan)
    {
        var plan = _currentClassPlan!;
        var access = targetPlan.Target;
        _writer.Write("({ set value(");
        _writer.Write(targetPlan.ValueParamName);
        _writer.Write(") { ");
        WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
        _writer.Write("(");
        _writer.Write(targetPlan.ReceiverTempName);
        _writer.Write(", ");
        if (plan.PrivateFields.TryGetValue(access.Name.Value, out var info))
        {
            if (info.IsStatic)
            {
                _writer.Write(plan.ConstructorTempName ?? plan.ClassName ?? "void 0");
                _writer.Write(", ");
                _writer.Write(targetPlan.ValueParamName);
                _writer.Write(", \"f\", ");
                _writer.Write(info.VariableName);
            }
            else
            {
                _writer.Write(info.VariableName);
                _writer.Write(", ");
                _writer.Write(targetPlan.ValueParamName);
                _writer.Write(", \"f\"");
            }
        }
        else if (plan.PrivateAccesses.TryGetValue(access.Name.Value, out var accessInfo))
        {
            WritePrivateAccessState(accessInfo);
            _writer.Write(", ");
            _writer.Write(targetPlan.ValueParamName);
            _writer.Write(", \"a\", ");
            _writer.Write(accessInfo.SetterName!);
        }

        _writer.Write("); } }).value");
    }

    private void WritePrivateAccessState(PrivateAccessPlan info)
    {
        if (info.IsStatic)
        {
            _writer.Write(_currentClassPlan!.ConstructorTempName ?? _currentClassPlan.ClassName ?? "void 0");
        }
        else
        {
            _writer.Write(info.InstanceStateName!);
        }
    }

    private bool TryWritePrivateMethodCall(CallExpressionSyntax call)
    {
        if (call.IsOptional ||
            _currentClassPlan?.TransformPrivate != true ||
            call.Expression is not PropertyAccessExpressionSyntax access ||
            !IsPrivateName(access.Name) ||
            !_currentClassPlan.PrivateAccesses.TryGetValue(access.Name.Value, out var info) ||
            !info.IsMethod ||
            info.GetterName is null)
        {
            return false;
        }

        WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
        _writer.Write("(");
        WriteExpression(access.Expression);
        _writer.Write(", ");
        WritePrivateAccessState(info);
        _writer.Write(", ");
        _writer.Write(info.IsDescriptorBacked ? "\"a\"" : "\"m\"");
        _writer.Write(", ");
        _writer.Write(info.GetterName);
        _writer.Write(").call(");
        WriteExpression(access.Expression);
        if (call.Arguments.Count > 0)
        {
            _writer.Write(", ");
            WriteExpressionList(call.Arguments, call, rewriteDynamicImportLiteral: IsDynamicImportCall(call));
        }

        _writer.Write(')');
        return true;
    }
}
