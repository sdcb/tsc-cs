using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private int _standardOuterThisIndex;

    private enum StandardDecoratorMemberKind
    {
        Method,
        Getter,
        Setter,
        Field,
        Accessor,
    }

    private sealed class StandardMemberPlan
    {
        public required ClassElementSyntax Member { get; init; }
        public required StandardDecoratorMemberKind Kind { get; init; }
        public required bool IsStatic { get; init; }
        public required bool IsPrivate { get; init; }
        public required bool HasDecorators { get; init; }
        public required NameSyntax Name { get; init; }
        public required IReadOnlyList<DecoratorSyntax> Decorators { get; init; }
        public ExpressionSyntax? Initializer { get; init; }
        public string? DecoratorsName { get; set; }
        public string? InitializersName { get; set; }
        public string? ExtraInitializersName { get; set; }
        public string? DescriptorName { get; set; }
        public string? PrivateVarName { get; set; }
        public string? PrivateGetterName { get; set; }
        public string? PrivateSetterName { get; set; }
        public string? BackingPrivateName { get; set; }
        public string? BackingStorageVarName { get; set; }

        // True when the member's decorator array assignment is inlined into the
        // evaluation of a computed property name (or its downlevel cache) instead
        // of being emitted at the top of the decoration block.
        public bool DecoratorAssignmentConsumedInline { get; set; }

        public bool IsField => Kind == StandardDecoratorMemberKind.Field;
        public bool IsAccessor => Kind == StandardDecoratorMemberKind.Accessor;
        public bool IsFieldOrAccessor => Kind is StandardDecoratorMemberKind.Field or StandardDecoratorMemberKind.Accessor;
        public bool IsNonFieldDecoration => Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor;
        public bool TriggersMethodExtraInitializers => Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter;
    }

    private sealed class StandardPendingInitializer(string variableName, bool mapToClassName)
    {
        public string VariableName { get; } = variableName;
        public bool MapToClassName { get; } = mapToClassName;
    }

    private sealed class StandardPrivateHelperPlan
    {
        public required StandardMemberPlan Member { get; init; }
        public required bool IsGetter { get; init; }
        public required string Name { get; init; }
        public bool IsDescriptorBacked { get; init; }
    }

    private sealed class StandardDecoratorBinding
    {
        public PropertyAccessExpressionSyntax? PropertyAccess { get; init; }
        public ElementAccessExpressionSyntax? ElementAccess { get; init; }
        public string? TempName { get; init; }
        public bool IsSuperAccess { get; init; }
        public int OuterParentheses { get; init; }
    }

    private sealed class StandardComputedNamePlan
    {
        public required ClassElementSyntax Member { get; init; }
        public required ExpressionSyntax Expression { get; init; }
        public List<StandardMemberPlan> PendingDecorators { get; } = [];
        public string? TempName { get; set; }
        public string? ReferencedName { get; set; }
        public bool AbsorbWeakMaps { get; set; }
    }

    private readonly record struct StandardComment(int Start, int End, bool IsLine);

    private sealed class StandardClassPlan
    {
        public required SyntaxNode Node { get; init; }
        public required IdentifierNameSyntax? Name { get; init; }
        public string ClassName { get; set; } = string.Empty;
        public required bool HasClassDecorators { get; init; }
        public required bool Native2022 { get; init; }
        public bool IsClassExpression { get; set; }
        public string? AssignedName { get; set; }
        public string? ClassThisName { get; set; }
        public string? ClassDecoratorsName { get; set; }
        public string? ClassDescriptorName { get; set; }
        public string? ClassExtraInitializersName { get; set; }
        public string? StaticExtraInitializersName { get; set; }
        public string? InstanceExtraInitializersName { get; set; }
        public string? TempClassName { get; set; }
        public string? ClassSuperName { get; set; }
        public string? MetadataTempName { get; set; }
        public string? InstanceWeakSetName { get; set; }
        public ExpressionWithTypeArgumentsSyntax? ClassSuperExpression { get; set; }
        public string MemberCtorName { get; set; } = "this";
        public string StaticReceiverName { get; set; } = "this";
        public string MetadataTargetName { get; set; } = "this";
        public bool RequiresNamedEvaluation { get; set; }
        public List<string> HoistedVarNames { get; } = [];
        public List<string> DecoratorHoistedVarNames { get; } = [];
        public List<StandardMemberPlan> MemberPlans { get; } = [];
        public Dictionary<ClassElementSyntax, StandardMemberPlan> MemberPlanBySyntax { get; } = [];
        public List<StandardMemberPlan> WeakMapInitializerPlans { get; } = [];
        public List<ClassElementSyntax> StaticPostClassElements { get; } = [];
        public List<StandardMemberPlan> InstanceConstructorPlans { get; } = [];
        public List<StandardPrivateHelperPlan> PrivateHelperPlans { get; } = [];
        public List<StandardPendingInitializer> PendingStaticInitializers { get; } = [];
        public List<StandardPendingInitializer> PendingInstanceInitializers { get; } = [];
        public Dictionary<DecoratorSyntax, StandardDecoratorBinding> DecoratorBindings { get; } = [];
        public List<StandardComputedNamePlan> ComputedNamePlans { get; } = [];
        public Dictionary<ClassElementSyntax, StandardComputedNamePlan> ComputedNamePlanByMember { get; } = [];
        public string? OuterThisName { get; set; }
        public HashSet<string> GeneratedNames { get; } = new(StringComparer.Ordinal);
        public int NextTempIndex { get; set; }
        public int NextPrivateTempIndex { get; set; }
        public bool WeakMapsAbsorbedInline { get; set; }
        public ClassFieldPlan? PrivateRewritePlan { get; set; }
        public bool HasStaticInitializers { get; set; }
        public bool HasLeadingDecorationBlock { get; set; }
    }

    private static StandardDecoratorMemberKind? GetStandardMemberKind(ClassElementSyntax member) => member switch
    {
        MethodDeclarationSyntax => StandardDecoratorMemberKind.Method,
        GetAccessorDeclarationSyntax => StandardDecoratorMemberKind.Getter,
        SetAccessorDeclarationSyntax => StandardDecoratorMemberKind.Setter,
        PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Accessor) != 0 => StandardDecoratorMemberKind.Accessor,
        PropertyDeclarationSyntax => StandardDecoratorMemberKind.Field,
        _ => null,
    };

    private static NameSyntax? GetStandardMemberName(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Name,
        MethodDeclarationSyntax method => method.Name,
        GetAccessorDeclarationSyntax getter => getter.Name,
        SetAccessorDeclarationSyntax setter => setter.Name,
        _ => null,
    };

    private static bool IsStandardStaticMember(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
        MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
        GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
        SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
        _ => false,
    };

    private static string GetStandardDecoratorHelperBaseName(StandardMemberPlan plan)
    {
        var declarationName = plan.Name switch
        {
            IdentifierNameSyntax identifier => identifier.Value,
            LiteralNameSyntax literal when literal.Kind == SyntaxKind.PrivateIdentifier => literal.Value,
            LiteralNameSyntax literal when literal.Kind == SyntaxKind.StringLiteral => UnquoteString(literal.Value),
            LiteralNameSyntax literal => literal.Value,
            _ => "member",
        };
        if (declarationName.StartsWith('#'))
        {
            declarationName = declarationName[1..];
        }

        if (plan.Kind == StandardDecoratorMemberKind.Getter)
        {
            declarationName = "get_" + declarationName;
        }
        else if (plan.Kind == StandardDecoratorMemberKind.Setter)
        {
            declarationName = "set_" + declarationName;
        }

        if (plan.IsPrivate)
        {
            declarationName = "private_" + declarationName;
        }

        if (plan.IsStatic)
        {
            declarationName = "static_" + declarationName;
        }

        return "_" + declarationName;
    }

    private static string GetStandardPrivateBaseName(string className, string memberName)
    {
        var sanitizedMember = SanitizeIdentifier(memberName.StartsWith('#') ? memberName[1..] : memberName);
        return className.Length > 0
            ? "_" + SanitizeIdentifier(className) + "_" + sanitizedMember
            : "_" + sanitizedMember;
    }

    private bool IsStandardGeneratedNameTaken(StandardClassPlan plan, string name) =>
        _reservedIdentifiersStorage?.Contains(name) == true || plan.GeneratedNames.Contains(name);

    private string AllocateStandardName(StandardClassPlan plan, string baseName)
    {
        if (!IsStandardGeneratedNameTaken(plan, baseName))
        {
            plan.GeneratedNames.Add(baseName);
            return baseName;
        }

        var suffix = 1;
        while (true)
        {
            var candidate = baseName + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!IsStandardGeneratedNameTaken(plan, candidate))
            {
                plan.GeneratedNames.Add(candidate);
                return candidate;
            }

            suffix++;
        }
    }

    private string AllocateStandardTempName(StandardClassPlan plan)
    {
        while (true)
        {
            var index = plan.NextTempIndex++;
            var builder = new System.Text.StringBuilder();
            builder.Append('_');
            do
            {
                builder.Append((char)('a' + (index % 26)));
                index = (index / 26) - 1;
            }
            while (index >= 0);
            var name = builder.ToString();
            if (!IsStandardGeneratedNameTaken(plan, name))
            {
                plan.GeneratedNames.Add(name);
                return name;
            }
        }
    }

    private string AllocateStandardOuterThisName()
    {
        while (true)
        {
            var suffix = _standardOuterThisIndex++;
            var name = suffix == 0
                ? "_outerThis"
                : "_outerThis_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(name))
            {
                return name;
            }
        }
    }

    private static string AllocateGeneratedBackingPrivateName(
        string className,
        NameSyntax name,
        HashSet<string> usedPrivateNames)
    {
        var rawName = name is IdentifierNameSyntax identifier ? identifier.Value : name.Value;
        var baseName = rawName.StartsWith('#') ? rawName[1..] : rawName;
        baseName = SanitizeIdentifier(baseName);
        var suffix = 0;
        while (true)
        {
            var candidate = suffix == 0
                ? "#" + baseName + "_accessor_storage"
                : "#" + baseName + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_accessor_storage";
            if (usedPrivateNames.Add(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }

    private static string AllocateComputedBackingPrivateName(
        StandardClassPlan plan,
        HashSet<string> usedPrivateNames)
    {
        while (true)
        {
            var index = plan.NextPrivateTempIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var suffix = FormatTempVariableName(index) + "_accessor_storage";
            var candidate = "#" + suffix;
            if (usedPrivateNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string AllocateStandardBackingPrivateName(
        StandardClassPlan plan,
        NameSyntax name,
        HashSet<string> usedPrivateNames) =>
        name is ComputedPropertyNameSyntax
            ? AllocateComputedBackingPrivateName(plan, usedPrivateNames)
            : AllocateGeneratedBackingPrivateName(plan.ClassName, name, usedPrivateNames);

    private void PrepareStandardDecoratorHelpers(SourceFileSyntax sourceFile)
    {
        if (!_standardDecoratorsTransform)
        {
            return;
        }

        var anyDecoratedClass = false;
        var needsPropKey = false;
        var needsSetFunctionName = false;
        var needsRunInitializers = false;
        var runInitializersFirst = false;
        var needsPrivateIn = false;
        var needsPrivateGet = false;
        var needsPrivateSet = false;
        var publicAutoAccessorFirst = false;
        var privateBodyReadFirst = false;
        var privateBodyWriteFirst = false;
        var native2022 = IsTargetAtLeast(2022);
        var firstDecoratedPlanSeen = false;
        foreach (var plan in _classPlans.Values)
        {
            if (!plan.HasStandardDecorators)
            {
                continue;
            }

            anyDecoratedClass = true;
            needsPropKey |= plan.NeedsPropKey;
            needsRunInitializers = true;
            if (!firstDecoratedPlanSeen)
            {
                runInitializersFirst = plan.HasDecoratedMethodOrAccessor;
                firstDecoratedPlanSeen = true;
            }

            if (plan.HasDecoratedPrivateDescriptor ||
                (plan.HasClassDecorators && (!native2022 || plan.HasStaticPrivateElement || plan.HasStaticAutoAccessor || plan.IsAnonymousClassExpression)))
            {
                needsSetFunctionName = true;
            }

            if (plan.HasPrivateMember &&
                (!native2022 || (plan.HasClassDecorators && plan.HasStaticPrivateElement)))
            {
                needsPrivateGet = true;
                needsPrivateSet = true;
            }

            if (native2022
                    ? plan.HasClassDecorators && plan.HasDecoratedStaticPrivateMember
                    : plan.HasDecoratedPrivateMember)
            {
                needsPrivateIn = true;
            }

            if (plan.HasAutoAccessor &&
                (!native2022 || (plan.HasClassDecorators && plan.HasStaticAutoAccessor)))
            {
                needsPrivateGet = true;
                needsPrivateSet = true;
            }

            if (plan.HasPublicAutoAccessor)
            {
                publicAutoAccessorFirst = true;
            }

            if (plan.HasPrivateBodyRead)
            {
                privateBodyReadFirst = true;
            }

            if (plan.HasPrivateBodyWrite)
            {
                privateBodyWriteFirst = true;
            }
        }

        if (!anyDecoratedClass)
        {
            return;
        }

        if (runInitializersFirst)
        {
            if (needsRunInitializers)
            {
                RequestHelper(EmitHelperKind.RunInitializers);
            }

            RequestHelper(EmitHelperKind.EsDecorate);
        }
        else
        {
            RequestHelper(EmitHelperKind.EsDecorate);
            if (needsRunInitializers)
            {
                RequestHelper(EmitHelperKind.RunInitializers);
            }
        }

        if (needsPropKey)
        {
            RequestHelper(EmitHelperKind.PropKey);
        }

        if (needsSetFunctionName)
        {
            RequestHelper(EmitHelperKind.SetFunctionName);
        }

        if (IsTargetAtLeast(2022))
        {
            if (needsPrivateIn) RequestHelper(EmitHelperKind.ClassPrivateFieldIn);
            if (needsPrivateGet) RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
            if (needsPrivateSet) RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
        }
        else
        {
            if (publicAutoAccessorFirst)
            {
                if (needsPrivateGet) RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                if (needsPrivateSet) RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                if (needsPrivateIn) RequestHelper(EmitHelperKind.ClassPrivateFieldIn);
            }
            else if (privateBodyReadFirst || privateBodyWriteFirst)
            {
                if (privateBodyReadFirst && needsPrivateGet) RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                if (privateBodyWriteFirst && needsPrivateSet) RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
                if (needsPrivateIn) RequestHelper(EmitHelperKind.ClassPrivateFieldIn);
                if (!privateBodyReadFirst && needsPrivateGet) RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                if (!privateBodyWriteFirst && needsPrivateSet) RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
            }
            else
            {
                if (needsPrivateIn) RequestHelper(EmitHelperKind.ClassPrivateFieldIn);
                if (needsPrivateGet) RequestHelper(EmitHelperKind.ClassPrivateFieldGet);
                if (needsPrivateSet) RequestHelper(EmitHelperKind.ClassPrivateFieldSet);
            }
        }
    }

    private void PrepareStandardPrivateOperationPlans(
        StandardClassPlan plan,
        IReadOnlyList<ClassElementSyntax> members,
        bool native2022)
    {
        if (plan.PrivateRewritePlan is null)
        {
            return;
        }

        var previousPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        var previousHoistedSink = _privateOperationHoistedTempSink;
        _currentClassPlan = plan.PrivateRewritePlan;
        try
        {
            _replaceThisWith = null;
            PreparePrivateOperationParameterHoists(members);

            _replaceThisWith = plan.StaticReceiverName;
            _privateOperationHoistedTempSink = plan.HoistedVarNames;
            PreparePrivateOperationTempsForClassStaticInitializers(plan.PrivateRewritePlan, members);

            foreach (var staticBlock in members.OfType<ClassStaticBlockDeclarationSyntax>())
            {
                if (native2022)
                {
                    if (!_plannedPrivateOperationScopes.Add(staticBlock.Body))
                    {
                        continue;
                    }

                    foreach (var statement in staticBlock.Body.Statements)
                    {
                        PlanPrivateOperationStatement(ClassStaticPrivateOperationScope, statement);
                    }
                }
                else
                {
                    PreparePrivateOperationTempsForScope(
                        staticBlock.Body,
                        null,
                        staticBlock.Body.Statements);
                }
            }
        }
        finally
        {
            _privateOperationHoistedTempSink = previousHoistedSink;
            _replaceThisWith = previousReplaceThis;
            _currentClassPlan = previousPlan;
        }
    }

    private bool IsStandardDecoratedClass(SyntaxNode node, IReadOnlyList<ClassElementSyntax> members) =>
        !_options.ExperimentalDecorators &&
        (node.HasDecorators || members.Any(static member =>
            member is not ClassStaticBlockDeclarationSyntax &&
            (member.HasDecorators || ContainsParameterDecoratorsOnMember(member))));

    private static bool IsDerivedClass(SyntaxNode classNode) => classNode switch
    {
        ClassDeclarationSyntax declaration => declaration.HeritageClauses.Any(static clause => clause.Token == SyntaxKind.ExtendsKeyword),
        ClassExpressionSyntax expression => expression.HeritageClauses.Any(static clause => clause.Token == SyntaxKind.ExtendsKeyword),
        _ => false,
    };

    private static int GetStartPastDecorators(SyntaxNode node)
    {
        if (!node.HasDecorators)
        {
            return SourceMapRanges.GetStart(node);
        }

        var decoratorEnd = SourceMapRanges.GetEnd(node.Decorators[^1]);
        return SourceMapRanges.SkipTrivia(node.Source, decoratorEnd);
    }

    private static int GetElementNameStart(SyntaxNode node) => node switch
    {
        PropertyDeclarationSyntax property => property.Name.Span.Start,
        MethodDeclarationSyntax method => method.Name.Span.Start,
        GetAccessorDeclarationSyntax getter => getter.Name.Span.Start,
        SetAccessorDeclarationSyntax setter => setter.Name.Span.Start,
        _ => SourceMapRanges.GetStart(node),
    };

    private static int GetDecoratorSearchStart(SyntaxNode node) =>
        node.HasDecorators ? SourceMapRanges.GetEnd(node.Decorators[^1]) : SourceMapRanges.GetStart(node);

    private void WriteStandardMappedModifiers(
        SyntaxNode node,
        SyntaxModifiers modifiers,
        int searchStart,
        int nameStart,
        bool includeAccessor)
    {
        int FindKeyword(string keyword) => SourceMapRanges.FindToken(node.Source, searchStart, nameStart, keyword);

        if ((modifiers & SyntaxModifiers.Static) != 0)
        {
            var position = FindKeyword("static");
            if (position >= 0)
            {
                MapSourcePosition(position);
                _writer.Write("static");
                MapSourcePosition(position + 6);
                _writer.Write(' ');
            }
            else
            {
                _writer.Write("static ");
            }
        }

        if ((modifiers & SyntaxModifiers.Async) != 0)
        {
            var position = FindKeyword("async");
            if (position >= 0)
            {
                MapSourcePosition(position);
                _writer.Write("async");
                MapSourcePosition(position + 5);
                _writer.Write(' ');
            }
            else
            {
                _writer.Write("async ");
            }
        }

        if (includeAccessor && (modifiers & SyntaxModifiers.Accessor) != 0)
        {
            var position = FindKeyword("accessor");
            if (position >= 0)
            {
                MapSourcePosition(position);
                _writer.Write("accessor");
                MapSourcePosition(position + 8);
                _writer.Write(' ');
            }
            else
            {
                _writer.Write("accessor ");
            }
        }
    }

    private void EmitStandardFunctionBody(BlockSyntax block, bool allowCompact = false)
    {
        ObjectRestTempScope? objectRestScope = null;
        if (_objectRestTransformActive)
        {
            _objectRestScopesByBlock.TryGetValue(block, out var mappedScope);
            objectRestScope = PushObjectRestScope(mappedScope);
            PrepareObjectRestAssignmentsForBlock(block);
        }

        PreparePrivateOperationTempsForScope(block, null, block.Statements);

        EnterNamespaceFunctionBody();
        try
        {
            EmitStandardFunctionBodyCore(block, allowCompact);
        }
        finally
        {
            ExitNamespaceFunctionBody();
            PopObjectRestScope(objectRestScope);
        }
    }

    private void EmitStandardFunctionBodyCore(BlockSyntax block, bool allowCompact)
    {
        var objectRestPlan = GetObjectRestParameterPlanForBlock(block);
        var objectRestHoistedTemps = _objectRestTransformActive ? GetObjectRestHoistedTemps(block) : null;
        var hasObjectRestHoistedTemps = objectRestHoistedTemps is { Count: > 0 };
        if (block.Statements.Count == 0 &&
            !HasBlockComments(block) &&
            objectRestPlan is null &&
            !hasObjectRestHoistedTemps &&
            _hoistedParameterProloguesByScopeStorage?.ContainsKey(block) != true)
        {
            _writer.Write("{ ");
            WriteCloseBraceToken(block);
            return;
        }

        if ((allowCompact || _forceCompactFunctionBodies || !IsTargetAtLeast(2022)) &&
            ShouldEmitFunctionBodyOnSingleLine(block))
        {
            _writer.Write("{ ");
            EmitScopeTempDeclarations(block, singleLine: true);
            if (hasObjectRestHoistedTemps)
            {
                EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps, singleLine: true);
            }

            EmitHoistedParameterPrologues(block, singleLine: true);
            if (objectRestPlan is not null)
            {
                EmitObjectRestParameterPrologues(objectRestPlan, singleLine: true);
            }

            for (var i = 0; i < block.Statements.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(' ');
                }

                EmitStandardSingleLineStatement(block.Statements[i]);
            }

            if (block.Statements.Count > 0)
            {
                _writer.Write(' ');
            }

            WriteCloseBraceToken(block);
            return;
        }

        _writer.WriteLine("{");
        _writer.Indent();
        EmitScopeTempDeclarations(block);
        if (hasObjectRestHoistedTemps)
        {
            EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps);
        }

        EmitHoistedParameterPrologues(block);
        if (objectRestPlan is not null)
        {
            EmitObjectRestParameterPrologues(objectRestPlan);
        }

        EmitStatementList(block.Statements, isTopLevel: false);
        if (block.Statements.Count == 0)
        {
            EmitBlockComments(block);
        }

        _writer.Unindent();
        WriteCloseBraceToken(block);
    }

    private void EmitStandardSingleLineStatement(StatementSyntax statement)
    {
        EnterNode(statement);
        switch (statement)
        {
            case ReturnStatementSyntax returnStatement:
                _writer.Write("return");
                if (returnStatement.Expression is not null)
                {
                    _writer.Write(' ');
                    WriteExpression(returnStatement.Expression, parenthesizePrivateUpdateResult: false);
                }

                _writer.Write(';');
                break;
            case ExpressionStatementSyntax expression:
                WriteExpression(expression.Expression, needsValue: false);
                _writer.Write(';');
                break;
            case ThrowStatementSyntax throwStatement:
                _writer.Write("throw ");
                WriteExpression(throwStatement.Expression);
                _writer.Write(';');
                break;
            case BreakStatementSyntax breakStatement:
                _writer.Write("break");
                if (breakStatement.Label is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(breakStatement.Label);
                }

                _writer.Write(';');
                break;
            case ContinueStatementSyntax continueStatement:
                _writer.Write("continue");
                if (continueStatement.Label is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(continueStatement.Label);
                }

                _writer.Write(';');
                break;
            case EmptyStatementSyntax:
                _writer.Write(';');
                break;
            case VariableStatementSyntax variable:
                EmitExportPrefix(variable.Modifiers, variable);
                _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
                _writer.Write(' ');
                EmitVariableDeclarationsInline(variable.DeclarationList.Declarations);
                _writer.Write(';');
                break;
            default:
                EmitStandardFallbackSingleLineStatement(statement);
                return;
        }

        ExitNode(statement);
    }

    private void EmitStandardFallbackSingleLineStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case DebuggerStatementSyntax:
                _writer.Write("debugger;");
                break;
            default:
                EmitStatement(statement);
                return;
        }

        ExitNode(statement);
    }

    private void WriteStandardPreservedClassCore(
        SyntaxNode node,
        IdentifierNameSyntax? name,
        SyntaxModifiers modifiers,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        bool suppressExport,
        bool isExpression,
        string? nameOverride)
    {
        var previousPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        var previousSuppressAlias = _suppressClassAliasSubstitution;
        var previousForceCompact = _forceCompactFunctionBodies;
        _classPlans.TryGetValue(node, out var plan);
        _currentClassPlan = plan;
        _replaceThisWith = null;
        _suppressClassAliasSubstitution = false;
        _forceCompactFunctionBodies = true;
        EnterNode(node);
        try
        {
            if (!isExpression)
            {
                if (node.HasDecorators)
                {
                    EmitStandardPreservedDecorators(node, node.Decorators, leadingTriviaStart: null, classExpression: false);
                }

                if (!suppressExport)
                {
                    EmitExportPrefix(modifiers, node);
                }

                _writer.Write("class");
                if (nameOverride is not null)
                {
                    _writer.Write(' ');
                    _writer.Write(nameOverride);
                }
                else if (name is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(name);
                }

                WriteHeritageClauses(heritageClauses, name?.Span.End ?? -1);
                WriteStandardPreservedClassBody(members, plan, node);
                MapSourcePosition(SourceMapRanges.GetEnd(node));
                _writer.WriteLine();
            }
            else
            {
                if (node.HasDecorators)
                {
                    var leadingTriviaStart = FindStandardLeadingTriviaStart(node.Source, node.Decorators[0].Span.Start);
                    EmitStandardPreservedDecorators(node, node.Decorators, leadingTriviaStart, classExpression: true);
                }

                _writer.Write("class");
                if (name is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(name);
                }

                WriteHeritageClauses(heritageClauses, name?.Span.End ?? -1);
                WriteStandardPreservedClassBody(members, plan, node);
                MapSourcePosition(SourceMapRanges.GetEnd(node));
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

    private void WriteStandardPreservedClassBody(IReadOnlyList<ClassElementSyntax> members, ClassFieldPlan? plan, SyntaxNode classNode)
    {
        _writer.WriteLine(" {");
        _writer.Indent();
        var constructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static member => member.Body is not null);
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

        var isDerived = IsDerivedClass(classNode);
        foreach (var member in members)
        {
            WriteLeadingLineComments(member);
            if (member is SemicolonClassElementSyntax or ClassIndexSignatureSyntax)
            {
                continue;
            }

            MapSourcePosition(SourceMapRanges.GetStart(member));
            if (member.HasDecorators && WillEmitClassMember(member, plan))
            {
                EmitStandardPreservedDecorators(member, member.Decorators, leadingTriviaStart: null, classExpression: false);
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    if (WillEmitClassMember(property, plan))
                    {
                        WriteStandardPreservedProperty(property);
                    }

                    break;
                case ConstructorDeclarationSyntax constructorDeclaration when constructorDeclaration.Body is not null:
                    WriteConstructorWithPlan(
                        constructorDeclaration,
                        [],
                        isDerived,
                        plan,
                        ShouldHoistInitializersToConstructor(members, constructorDeclaration.Parameters));
                    break;
                case MethodDeclarationSyntax method when method.Body is not null:
                    WriteStandardPreservedMethod(method);
                    break;
                case GetAccessorDeclarationSyntax getter when getter.Body is not null:
                    WriteStandardPreservedAccessor(getter, getter.Modifiers, "get", getter.Name, getter.Parameters, getter.Body);
                    break;
                case SetAccessorDeclarationSyntax setter when setter.Body is not null:
                    WriteStandardPreservedAccessor(setter, setter.Modifiers, "set", setter.Name, setter.Parameters, setter.Body);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock when plan?.TransformPrivate != true:
                    WriteStandardStaticBlock(staticBlock);
                    break;
            }
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private void WriteStandardPreservedProperty(PropertyDeclarationSyntax property)
    {
        WriteStandardMappedModifiers(
            property,
            property.Modifiers,
            GetDecoratorSearchStart(property),
            property.Name.Span.Start,
            includeAccessor: true);
        WritePropertyName(property.Name);
        if (property.Initializer is not null)
        {
            _writer.Write(" = ");
            WriteExpression(property.Initializer);
        }

        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(property));
        _writer.WriteLine();
    }

    private void WriteStandardPreservedMethod(MethodDeclarationSyntax method)
    {
        var searchStart = GetDecoratorSearchStart(method);
        WriteStandardMappedModifiers(
            method,
            method.Modifiers,
            searchStart,
            method.Name.Span.Start,
            includeAccessor: false);
        if (method.IsGenerator)
        {
            var starPosition = SourceMapRanges.FindLastByte(method.Source, searchStart, method.Name.Span.Start, (byte)'*');
            if (starPosition >= 0)
            {
                MapSourcePosition(starPosition);
                _writer.Write('*');
                MapSourcePosition(starPosition + 1);
            }
            else
            {
                _writer.Write('*');
            }
        }

        WritePropertyName(method.Name);
        WriteParameterListPreservingDecorators(method.Parameters, method);
        _writer.Write(' ');
        PushCjsShadowScope(method.Parameters);
        EmitStandardFunctionBody(method.Body!);
        PopCjsShadowScope();
        MapSourcePosition(SourceMapRanges.GetEnd(method));
        _writer.WriteLine();
    }

    private void WriteStandardPreservedAccessor(
        SyntaxNode node,
        SyntaxModifiers modifiers,
        string keyword,
        NameSyntax name,
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax body)
    {
        WriteStandardMappedModifiers(
            node,
            modifiers & ~SyntaxModifiers.Async,
            GetDecoratorSearchStart(node),
            name.Span.Start,
            includeAccessor: false);
        _writer.Write(keyword);
        _writer.Write(' ');
        WritePropertyName(name);
        WriteParameterListPreservingDecorators(parameters, node);
        _writer.Write(' ');
        PushCjsShadowScope(parameters);
        EmitStandardFunctionBody(body);
        PopCjsShadowScope();
        MapSourcePosition(SourceMapRanges.GetEnd(node));
        _writer.WriteLine();
    }

    private void WriteStandardStaticBlock(ClassStaticBlockDeclarationSyntax staticBlock)
    {
        _writer.Write("static ");
        EmitStandardFunctionBody(staticBlock.Body, allowCompact: true);
        MapSourcePosition(SourceMapRanges.GetEnd(staticBlock));
        _writer.WriteLine();
    }

    private void WriteStandardTransformedClassCore(
        SyntaxNode node,
        IdentifierNameSyntax? name,
        SyntaxModifiers modifiers,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        bool suppressExport,
        bool isExpression,
        string? nameOverride)
    {
        var previousPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        var previousSuppressAlias = _suppressClassAliasSubstitution;
        var previousForceCompact = _forceCompactFunctionBodies;
        _currentClassPlan = null;
        _replaceThisWith = null;
        _suppressClassAliasSubstitution = false;
        _forceCompactFunctionBodies = true;
        _sourceMap?.RemoveMappingsAt(_writer.CurrentLine, _writer.NextWriteColumn);

        try
        {
            WriteStandardTransformedClassCoreWorker(node, name, modifiers, heritageClauses, members, suppressExport, isExpression, nameOverride);
        }
        finally
        {
            _currentClassPlan = previousPlan;
            _replaceThisWith = previousReplaceThis;
            _suppressClassAliasSubstitution = previousSuppressAlias;
            _forceCompactFunctionBodies = previousForceCompact;
        }
    }

    private void WriteStandardTransformedClassCoreWorker(
        SyntaxNode node,
        IdentifierNameSyntax? name,
        SyntaxModifiers modifiers,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        bool suppressExport,
        bool isExpression,
        string? nameOverride)
    {
        var native2022 = IsTargetAtLeast(2022);
        var hasClassDecorators = node.HasDecorators;
        var isAnonymousClassExpression = isExpression && (nameOverride ?? name?.Value) is null;
        var className = nameOverride ?? name?.Value ?? (isAnonymousClassExpression ? "class_anonymous" : AllocateTempName());
        var plan = new StandardClassPlan
        {
            Node = node,
            Name = name,
            ClassName = className,
            HasClassDecorators = hasClassDecorators,
            Native2022 = native2022,
            IsClassExpression = isExpression,
        };
        if (isAnonymousClassExpression)
        {
            var suffix = 1;
            var candidate = "class_1";
            while (IsStandardGeneratedNameTaken(plan, candidate))
            {
                suffix++;
                candidate = "class_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            plan.GeneratedNames.Add(candidate);
            plan.ClassName = candidate;
            plan.AssignedName = GetStandardClassExpressionAssignedName(node);
        }

        var usedPrivateNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            var kind = GetStandardMemberKind(member);
            var memberName = GetStandardMemberName(member);
            if (kind is null || memberName is null)
            {
                continue;
            }

            var isStatic = IsStandardStaticMember(member);
            var isPrivate = IsPrivateName(memberName);
            if (isPrivate)
            {
                usedPrivateNames.Add(memberName.Value);
            }

            var memberPlan = new StandardMemberPlan
            {
                Member = member,
                Kind = kind.Value,
                IsStatic = isStatic,
                IsPrivate = isPrivate,
                HasDecorators = member.HasDecorators,
                Name = memberName,
                Decorators = member.Decorators,
                Initializer = member is PropertyDeclarationSyntax property ? property.Initializer : null,
            };
            plan.MemberPlans.Add(memberPlan);
            plan.MemberPlanBySyntax[member] = memberPlan;
        }

        PrepareStandardDecoratorBindings(plan);

        if (hasClassDecorators)
        {
            plan.ClassDecoratorsName = AllocateStandardName(plan, "_classDecorators");
            plan.ClassDescriptorName = AllocateStandardName(plan, "_classDescriptor");
            plan.ClassExtraInitializersName = AllocateStandardName(plan, "_classExtraInitializers");
            plan.ClassThisName = AllocateStandardName(plan, "_classThis");
        }

        var heritageClause = heritageClauses.FirstOrDefault(static clause => clause.Token == SyntaxKind.ExtendsKeyword);
        if (heritageClause is not null && heritageClause.Types.Count > 0)
        {
            plan.ClassSuperName = AllocateStandardName(plan, "_classSuper");
            plan.ClassSuperExpression = heritageClause.Types[0];
            if (!IsTargetAtLeast(2020))
            {
                plan.MetadataTempName = AllocateStandardTempName(plan);
            }
        }

        var hasDecoratedStaticMethod = plan.MemberPlans.Any(static member =>
            member.HasDecorators && member.IsStatic && member.TriggersMethodExtraInitializers);
        var hasDecoratedInstanceMethod = plan.MemberPlans.Any(static member =>
            member.HasDecorators && !member.IsStatic && member.TriggersMethodExtraInitializers);
        if (hasDecoratedStaticMethod)
        {
            plan.StaticExtraInitializersName = AllocateStandardName(plan, "_staticExtraInitializers");
        }

        if (hasDecoratedInstanceMethod)
        {
            plan.InstanceExtraInitializersName = AllocateStandardName(plan, "_instanceExtraInitializers");
        }

        for (var pass = 0; pass < 2; pass++)
        {
            var wantStatic = pass == 0;
            foreach (var memberPlan in plan.MemberPlans)
            {
                if (!memberPlan.HasDecorators || memberPlan.IsStatic != wantStatic)
                {
                    continue;
                }

                var baseName = GetStandardDecoratorHelperBaseName(memberPlan);
                memberPlan.DecoratorsName = AllocateStandardName(plan, baseName + "_decorators");
                if (memberPlan.IsFieldOrAccessor)
                {
                    memberPlan.InitializersName = AllocateStandardName(plan, baseName + "_initializers");
                    memberPlan.ExtraInitializersName = AllocateStandardName(plan, baseName + "_extraInitializers");
                }

                if (memberPlan.IsPrivate && memberPlan.Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor)
                {
                    memberPlan.DescriptorName = AllocateStandardName(plan, baseName + "_descriptor");
                }
            }
        }

        var hasPrivateInstanceMethodOrAccessor = plan.MemberPlans.Any(static member =>
            member.IsPrivate && !member.IsStatic &&
            member.Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor);
        if (!native2022 && hasPrivateInstanceMethodOrAccessor)
        {
            plan.InstanceWeakSetName = AllocateStandardName(plan, GetStandardPrivateBaseName(plan.ClassName, "instances"));
            plan.HoistedVarNames.Add(plan.InstanceWeakSetName);
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (!memberPlan.IsPrivate)
            {
                continue;
            }

            if (memberPlan.IsStatic)
            {
                var privateBase = GetStandardPrivateBaseName(plan.ClassName, memberPlan.Name.Value);
                var requiresStaticPrivateTransform = !native2022 || plan.HasClassDecorators;
                switch (memberPlan.Kind)
                {
                    case StandardDecoratorMemberKind.Method:
                        if (requiresStaticPrivateTransform)
                        {
                            memberPlan.PrivateGetterName = AllocateStandardName(plan, memberPlan.HasDecorators ? privateBase + "_get" : privateBase);
                            plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        }
                        break;
                    case StandardDecoratorMemberKind.Getter:
                        if (requiresStaticPrivateTransform)
                        {
                            memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                            plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        }
                        break;
                    case StandardDecoratorMemberKind.Setter:
                        if (requiresStaticPrivateTransform)
                        {
                            memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                            plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
                        }
                        break;
                    case StandardDecoratorMemberKind.Field:
                        if (!native2022 || plan.HasClassDecorators)
                        {
                            memberPlan.PrivateVarName = AllocateStandardName(plan, privateBase);
                            plan.HoistedVarNames.Add(memberPlan.PrivateVarName);
                        }
                        break;
                    case StandardDecoratorMemberKind.Accessor:
                        memberPlan.BackingPrivateName = AllocateStandardBackingPrivateName(plan, memberPlan.Name, usedPrivateNames);
                        if (requiresStaticPrivateTransform)
                        {
                            memberPlan.BackingStorageVarName = AllocateStandardName(plan, GetStandardPrivateBaseName(plan.ClassName, memberPlan.BackingPrivateName[1..]));
                            plan.HoistedVarNames.Add(memberPlan.BackingStorageVarName);
                            memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                            plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                            memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                            plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
                        }
                        break;
                }
            }
            else if (!native2022)
            {
                var privateBase = GetStandardPrivateBaseName(plan.ClassName, memberPlan.Name.Value);
                switch (memberPlan.Kind)
                {
                    case StandardDecoratorMemberKind.Field:
                        memberPlan.PrivateVarName = AllocateStandardName(plan, privateBase);
                        plan.HoistedVarNames.Add(memberPlan.PrivateVarName);
                        plan.WeakMapInitializerPlans.Add(memberPlan);
                        break;
                    case StandardDecoratorMemberKind.Method:
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, memberPlan.HasDecorators ? privateBase + "_get" : privateBase);
                        plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        break;
                    case StandardDecoratorMemberKind.Getter:
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                        plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        break;
                    case StandardDecoratorMemberKind.Setter:
                        memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                        plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
                        break;
                    case StandardDecoratorMemberKind.Accessor:
                        memberPlan.BackingPrivateName = AllocateStandardBackingPrivateName(plan, memberPlan.Name, usedPrivateNames);
                        memberPlan.BackingStorageVarName = AllocateStandardName(plan, GetStandardPrivateBaseName(plan.ClassName, memberPlan.BackingPrivateName[1..]));
                        plan.HoistedVarNames.Add(memberPlan.BackingStorageVarName);
                        plan.WeakMapInitializerPlans.Add(memberPlan);
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                        plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                        plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
                        break;
                }
            }
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (!memberPlan.IsAccessor)
            {
                continue;
            }

            if (memberPlan.BackingPrivateName is null)
            {
                memberPlan.BackingPrivateName = AllocateStandardBackingPrivateName(plan, memberPlan.Name, usedPrivateNames);
            }

            var needsStorageVar = !native2022 || (memberPlan.IsStatic && plan.HasClassDecorators);
            if (needsStorageVar && memberPlan.BackingStorageVarName is null)
            {
                memberPlan.BackingStorageVarName = AllocateStandardName(plan, GetStandardPrivateBaseName(plan.ClassName, memberPlan.BackingPrivateName[1..]));
                plan.HoistedVarNames.Add(memberPlan.BackingStorageVarName);
            }

            if (!memberPlan.IsStatic && !native2022 && !plan.WeakMapInitializerPlans.Contains(memberPlan))
            {
                plan.WeakMapInitializerPlans.Add(memberPlan);
            }
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (!memberPlan.IsPrivate)
            {
                continue;
            }

            var isDescriptorBacked = memberPlan.HasDecorators && memberPlan.DescriptorName is not null;
            switch (memberPlan.Kind)
            {
                case StandardDecoratorMemberKind.Method when memberPlan.PrivateGetterName is not null:
                    plan.PrivateHelperPlans.Add(new StandardPrivateHelperPlan
                    {
                        Member = memberPlan,
                        IsGetter = true,
                        Name = memberPlan.PrivateGetterName,
                        IsDescriptorBacked = isDescriptorBacked,
                    });
                    break;
                case StandardDecoratorMemberKind.Getter when memberPlan.PrivateGetterName is not null:
                    plan.PrivateHelperPlans.Add(new StandardPrivateHelperPlan
                    {
                        Member = memberPlan,
                        IsGetter = true,
                        Name = memberPlan.PrivateGetterName,
                        IsDescriptorBacked = isDescriptorBacked,
                    });
                    break;
                case StandardDecoratorMemberKind.Setter when memberPlan.PrivateSetterName is not null:
                    plan.PrivateHelperPlans.Add(new StandardPrivateHelperPlan
                    {
                        Member = memberPlan,
                        IsGetter = false,
                        Name = memberPlan.PrivateSetterName,
                        IsDescriptorBacked = isDescriptorBacked,
                    });
                    break;
                case StandardDecoratorMemberKind.Accessor when memberPlan.PrivateGetterName is not null && memberPlan.PrivateSetterName is not null:
                    plan.PrivateHelperPlans.Add(new StandardPrivateHelperPlan
                    {
                        Member = memberPlan,
                        IsGetter = true,
                        Name = memberPlan.PrivateGetterName,
                        IsDescriptorBacked = isDescriptorBacked,
                    });
                    plan.PrivateHelperPlans.Add(new StandardPrivateHelperPlan
                    {
                        Member = memberPlan,
                        IsGetter = false,
                        Name = memberPlan.PrivateSetterName,
                        IsDescriptorBacked = isDescriptorBacked,
                    });
                    break;
            }
        }

        var hasPrivateFields = plan.MemberPlans.Any(static member =>
            member.IsPrivate && member.Kind == StandardDecoratorMemberKind.Field && member.PrivateVarName is not null);
        var mapPrivateFields = hasPrivateFields &&
            (!native2022 || (plan.HasClassDecorators && plan.MemberPlans.Any(static member =>
                member.IsPrivate && member.IsStatic && member.Kind == StandardDecoratorMemberKind.Field && member.PrivateVarName is not null)));
        var hasPrivateAccessHelpers = plan.MemberPlans.Any(static member =>
            member.IsPrivate &&
            (member.Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor) &&
            (member.PrivateGetterName is not null || member.PrivateSetterName is not null));
        if (mapPrivateFields || hasPrivateAccessHelpers)
        {
            var rewritePlan = new ClassFieldPlan
            {
                ClassName = plan.ClassName,
                ConstructorTempName = plan.StaticReceiverName,
                TransformPrivate = true,
            };
            foreach (var memberPlan in plan.MemberPlans)
            {
                if (memberPlan.IsPrivate &&
                    memberPlan.Kind == StandardDecoratorMemberKind.Field &&
                    memberPlan.PrivateVarName is not null &&
                    (!native2022 || memberPlan.IsStatic))
                {
                    rewritePlan.PrivateFields[memberPlan.Name.Value] = new PrivateFieldPlan(memberPlan.Name.Value, memberPlan.IsStatic, memberPlan.PrivateVarName);
                }

                if (!memberPlan.IsPrivate ||
                    memberPlan.Kind is not (StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor) ||
                    (memberPlan.PrivateGetterName is null && memberPlan.PrivateSetterName is null))
                {
                    continue;
                }

                var privateName = memberPlan.Name.Value;
                var isDescriptorBacked = memberPlan.HasDecorators && memberPlan.DescriptorName is not null;
                var isMethod = memberPlan.Kind == StandardDecoratorMemberKind.Method;
                string? getterName = memberPlan.Kind is StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Accessor or StandardDecoratorMemberKind.Method
                    ? memberPlan.PrivateGetterName
                    : null;
                string? setterName = memberPlan.Kind is StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Accessor
                    ? memberPlan.PrivateSetterName
                    : null;
                var instanceStateName = memberPlan.IsStatic ? null : plan.InstanceWeakSetName;
                if (rewritePlan.PrivateAccesses.TryGetValue(privateName, out var existing))
                {
                    rewritePlan.PrivateAccesses[privateName] = existing with
                    {
                        GetterName = getterName ?? existing.GetterName,
                        SetterName = setterName ?? existing.SetterName,
                        IsMethod = existing.IsMethod || isMethod,
                        IsDescriptorBacked = isMethod ? isDescriptorBacked : existing.IsDescriptorBacked,
                    };
                }
                else
                {
                    rewritePlan.PrivateAccesses[privateName] = new PrivateAccessPlan(
                        privateName,
                        memberPlan.IsStatic,
                        instanceStateName,
                        getterName,
                        setterName,
                        isMethod,
                        isDescriptorBacked);
                }
            }

            if (rewritePlan.PrivateFields.Count > 0 || rewritePlan.PrivateAccesses.Count > 0)
            {
                plan.PrivateRewritePlan = rewritePlan;
            }
        }

        // The class-fields wrapper temp is allocated before member visits, matching the
        // oracle's transform order and keeping generated computed-name temps after it.
        if (!native2022 && !hasClassDecorators)
        {
            plan.TempClassName = AllocateStandardTempName(plan);
            var tempInsertIndex = plan.InstanceWeakSetName is not null
                ? plan.HoistedVarNames.IndexOf(plan.InstanceWeakSetName) + 1
                : 0;
            plan.HoistedVarNames.Insert(tempInsertIndex, plan.TempClassName);
        }

        // Member decorator arrays and computed property names are evaluated in
        // source order. Pending decorator evaluations are therefore either folded
        // into the next non-trivial computed name (or its downlevel cache) or
        // flushed at the top of the decoration block.
        StandardComputedNamePlan GetOrCreateComputedNamePlan(StandardMemberPlan memberPlan, ComputedPropertyNameSyntax computed)
        {
            if (!plan.ComputedNamePlanByMember.TryGetValue(memberPlan.Member, out var existing))
            {
                existing = new StandardComputedNamePlan
                {
                    Member = memberPlan.Member,
                    Expression = computed.Expression,
                };
                plan.ComputedNamePlans.Add(existing);
                plan.ComputedNamePlanByMember[memberPlan.Member] = existing;
            }

            return existing;
        }

        var pendingDecoratorMembers = new List<StandardMemberPlan>();
        foreach (var memberPlan in plan.MemberPlans)
        {
            if (memberPlan.HasDecorators)
            {
                pendingDecoratorMembers.Add(memberPlan);
            }

            if (memberPlan.Name is not ComputedPropertyNameSyntax computed)
            {
                continue;
            }

            StandardComputedNamePlan? computedPlan = null;
            var needsReferencedName = memberPlan.HasDecorators &&
                !IsStandardPropertyNameLiteralExpression(computed.Expression);
            var hasUnconsumedWeakMaps = !plan.WeakMapsAbsorbedInline &&
                plan.WeakMapInitializerPlans.Count > 0;
            var shouldInjectPending = needsReferencedName ||
                (!IsSimpleInlineableStandardExpression(computed.Expression) &&
                 (pendingDecoratorMembers.Count > 0 || hasUnconsumedWeakMaps));
            if (shouldInjectPending)
            {
                computedPlan = GetOrCreateComputedNamePlan(memberPlan, computed);
                foreach (var pendingMember in pendingDecoratorMembers)
                {
                    computedPlan.PendingDecorators.Add(pendingMember);
                    pendingMember.DecoratorAssignmentConsumedInline = true;
                }

                pendingDecoratorMembers.Clear();
                if (hasUnconsumedWeakMaps)
                {
                    computedPlan.AbsorbWeakMaps = true;
                    plan.WeakMapsAbsorbedInline = true;
                }
            }

            if (needsReferencedName)
            {
                computedPlan ??= GetOrCreateComputedNamePlan(memberPlan, computed);
                if (computedPlan.ReferencedName is null)
                {
                    computedPlan.ReferencedName = AllocateStandardTempName(plan);
                    plan.DecoratorHoistedVarNames.Add(computedPlan.ReferencedName);
                }
            }

            if (!native2022 &&
                memberPlan.Kind == StandardDecoratorMemberKind.Field &&
                computedPlan?.ReferencedName is null)
            {
                computedPlan ??= GetOrCreateComputedNamePlan(memberPlan, computed);
                if (computedPlan.TempName is null)
                {
                    computedPlan.TempName = AllocateStandardTempName(plan);
                    plan.HoistedVarNames.Add(computedPlan.TempName);
                }
            }
        }

        if (pendingDecoratorMembers.Count > 0 &&
            pendingDecoratorMembers.Any(static member => member.Decorators.Any(StandardDecoratorNeedsOuterThis)))
        {
            plan.OuterThisName = AllocateStandardOuterThisName();
        }

        plan.HasStaticInitializers = members.Any(static member => member switch
        {
            ClassStaticBlockDeclarationSyntax => true,
            PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Static) != 0 => property.Initializer is not null || property.HasDecorators,
            _ => false,
        });
        plan.HasLeadingDecorationBlock = hasClassDecorators || plan.MemberPlans.Any(static member => member.HasDecorators);

        if (hasDecoratedInstanceMethod && plan.InstanceExtraInitializersName is not null)
        {
            plan.PendingInstanceInitializers.Add(new StandardPendingInitializer(plan.InstanceExtraInitializersName, plan.Name is not null || plan.IsClassExpression));
        }

        if (hasDecoratedStaticMethod && plan.StaticExtraInitializersName is not null)
        {
            plan.PendingStaticInitializers.Add(new StandardPendingInitializer(plan.StaticExtraInitializersName, plan.Name is not null || plan.IsClassExpression));
        }

        if (hasClassDecorators)
        {
            plan.MemberCtorName = native2022 ? "this" : plan.ClassThisName!;
            plan.StaticReceiverName = plan.ClassThisName!;
            plan.MetadataTargetName = plan.ClassThisName!;
            plan.RequiresNamedEvaluation = !native2022 || plan.MemberPlans.Any(static member =>
                member.IsStatic && (member.IsPrivate || member.IsAccessor)) ||
                (isAnonymousClassExpression && plan.AssignedName is not null);
        }
        else if (native2022)
        {
            plan.MemberCtorName = "this";
            plan.StaticReceiverName = "this";
            plan.MetadataTargetName = "this";
        }
        else
        {
            plan.MemberCtorName = plan.TempClassName!;
            plan.StaticReceiverName = plan.TempClassName!;
            plan.MetadataTargetName = plan.TempClassName!;
        }

        if (plan.PrivateRewritePlan is not null)
        {
            plan.PrivateRewritePlan.ConstructorTempName = plan.StaticReceiverName;
        }

        PrepareStandardPrivateOperationPlans(plan, members, native2022);

        if (isAnonymousClassExpression && plan.AssignedName is not null)
        {
            plan.RequiresNamedEvaluation = true;
        }

        if (!isExpression)
        {
            _writer.Write("let ");
            if (plan.Name is not null && (modifiers & SyntaxModifiers.Default) == 0)
            {
                MapSourcePosition(SourceMapRanges.GetStart(plan.Name));
                _writer.Write(plan.ClassName);
                MapSourcePosition(SourceMapRanges.GetEnd(plan.Name));
            }
            else
            {
                _writer.Write(plan.ClassName);
            }

            _writer.Write(" = (() => {");
            _writer.WriteLine();
        }
        else
        {
            _writer.Write("(() => {");
            _writer.WriteLine();
        }

        _writer.Indent();
        WriteStandardClassPlanDeclarations(plan);
        var isDerived = heritageClause is not null;
        var hasExistingConstructor = false;

        void WriteHeritage()
        {
            if (plan.ClassSuperName is not null && plan.ClassSuperExpression is not null)
            {
                var extendsPosition = SourceMapRanges.FindToken(
                    heritageClause!.Source,
                    heritageClause.Span.Start,
                    plan.ClassSuperExpression.Span.Start,
                    "extends");
                if (extendsPosition >= 0)
                {
                    MapSourcePosition(extendsPosition);
                }

                _writer.Write(" extends ");
                MapSourcePosition(SourceMapRanges.GetStart(plan.ClassSuperExpression));
                _writer.Write(plan.ClassSuperName);
                MapSourcePosition(SourceMapRanges.GetEnd(plan.ClassSuperExpression));
            }
        }

        void WriteClassTop()
        {
            if (!native2022)
            {
                return;
            }

            if (hasClassDecorators)
            {
                _writer.Write("static { ");
                _writer.Write(plan.ClassThisName!);
                _writer.WriteLine(" = this; }");
            }

            if (plan.RequiresNamedEvaluation)
            {
                _writer.Write("static { ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                _writer.Write(plan.IsClassExpression && plan.AssignedName is not null ? (plan.ClassThisName ?? "this") : "this");
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(plan.AssignedName ?? plan.ClassName));
                _writer.WriteLine("); }");
            }

            if (plan.PrivateHelperPlans.Count > 0)
            {
                _writer.Write("static { ");
                for (var i = 0; i < plan.PrivateHelperPlans.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteStandardPrivateHelperAssignment(plan, plan.PrivateHelperPlans[i]);
                }

                _writer.WriteLine("; }");
            }

            if (plan.HasLeadingDecorationBlock)
            {
                _writer.WriteLine("static {");
                _writer.Indent();
                WriteStandardLeadingDecorationContent(plan);
                if (!plan.HasStaticInitializers)
                {
                    WriteStandardTrailingInitializerStatements(plan);
                }

                _writer.Unindent();
                _writer.WriteLine("}");
            }
        }

        void WriteClassMembersAndConstructor()
        {
            hasExistingConstructor = members.OfType<ConstructorDeclarationSyntax>().Any(static member => member.Body is not null);
            if (native2022)
            {
                var parameterConstructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static member => member.Body is not null);
                if (parameterConstructor is not null)
                {
                    foreach (var parameter in parameterConstructor.Parameters)
                    {
                        if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
                        {
                            continue;
                        }

                        MapSourcePosition(SourceMapRanges.GetStart(parameter.Name));
                        _writer.WriteUtf8(parameter.Name.Source.Slice(parameter.Name.Span));
                        MapSourcePosition(SourceMapRanges.GetEnd(parameter.Name));
                        _writer.WriteLine(";");
                    }
                }
            }

            if (!native2022)
            {
                foreach (var member in members)
                {
                    if (!plan.MemberPlanBySyntax.TryGetValue(member, out var constructorMemberPlan) || constructorMemberPlan.IsStatic)
                    {
                        continue;
                    }

                    if (constructorMemberPlan.Kind is StandardDecoratorMemberKind.Field or StandardDecoratorMemberKind.Accessor)
                    {
                        if (constructorMemberPlan.Member is PropertyDeclarationSyntax declaredProperty &&
                            (declaredProperty.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                        {
                            continue;
                        }

                        plan.InstanceConstructorPlans.Add(constructorMemberPlan);
                    }
                }

                // The oracle places the synthesized constructor at the head of the class
                // when the last instance property is undecorated; otherwise the class-fields
                // transform has nothing to hoist and the decorator transform appends it.
                var lastInstanceProperty = members.OfType<PropertyDeclarationSyntax>().LastOrDefault(static property =>
                    (property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0);
                var hoistSyntheticConstructor = lastInstanceProperty is not null && !lastInstanceProperty.HasDecorators;
                if (!hasExistingConstructor && hoistSyntheticConstructor)
                {
                    WriteStandardSyntheticConstructor(plan, isDerived, mapClosingBraceToClass: true);
                    hasExistingConstructor = true;
                }
            }

            foreach (var member in members)
            {
                if (plan.MemberPlanBySyntax.TryGetValue(member, out var memberPlan))
                {
                    WriteStandardTransformedMember(plan, memberPlan, isDerived);
                }
                else if (member is ConstructorDeclarationSyntax constructor && constructor.Body is not null)
                {
                    WriteStandardExistingConstructor(plan, constructor, isDerived);
                }
                else if (member is ClassStaticBlockDeclarationSyntax staticBlock && native2022)
                {
                    MapSourcePosition(SourceMapRanges.GetStart(staticBlock));
                    _writer.Write("static ");
                    var previousReplaceThis = _replaceThisWith;
                    var previousClassPlan = _currentClassPlan;
                    _replaceThisWith = plan.StaticReceiverName;
                    if (plan.PrivateRewritePlan is not null)
                    {
                        _currentClassPlan = plan.PrivateRewritePlan;
                    }

                    try
                    {
                        if (plan.ClassSuperName is not null &&
                            plan.ClassThisName is not null &&
                            StandardStaticBlockNeedsSuperRewrite(staticBlock.Body))
                        {
                            EmitStandardStaticBlockBodyWithSuper(staticBlock.Body, plan);
                        }
                        else
                        {
                            EmitStandardFunctionBody(staticBlock.Body, allowCompact: true);
                        }
                    }
                    finally
                    {
                        _replaceThisWith = previousReplaceThis;
                        _currentClassPlan = previousClassPlan;
                    }

                    _writer.WriteLine();
                }
                else if (member is ClassStaticBlockDeclarationSyntax staticBlockToLower)
                {
                    plan.StaticPostClassElements.Add(staticBlockToLower);
                }
            }

            if (!hasExistingConstructor)
            {
                WriteStandardSyntheticConstructor(plan, isDerived, mapClosingBraceToClass: false);
            }

            if (native2022 && plan.HasStaticInitializers && HasStandardTrailingInitializerStatements(plan))
            {
                _writer.WriteLine("static {");
                _writer.Indent();
                WriteStandardTrailingInitializerStatements(plan);
                _writer.Unindent();
                _writer.WriteLine("}");
            }
        }

        void RunClassMembersAndConstructor()
        {
            var savedClassPlan = _currentClassPlan;
            if (plan.PrivateRewritePlan is not null)
            {
                _currentClassPlan = plan.PrivateRewritePlan;
            }

            try
            {
                WriteClassMembersAndConstructor();
            }
            finally
            {
                _currentClassPlan = savedClassPlan;
            }
        }

        if (hasClassDecorators)
        {
            _writer.Write("var ");
            _writer.Write(plan.ClassName);
            _writer.Write(" = ");
            if (!native2022)
            {
                _writer.Write(plan.ClassThisName!);
                _writer.Write(" = ");
            }

            _writer.Write("class");
            WriteHeritage();
            _writer.WriteLine(" {");
            _writer.Indent();
            WriteClassTop();
            RunClassMembersAndConstructor();
            _writer.Unindent();
            _writer.WriteLine("};");
            if (!native2022)
            {
                WriteStandardEs2015PostClassStatements(plan);
            }

            _writer.Write("return ");
            _writer.Write(plan.ClassName);
            _writer.Write(" = ");
            _writer.Write(plan.ClassThisName!);
            _writer.WriteLine(";");
            _writer.Unindent();
            _writer.Write("})()");
            if (!isExpression)
            {
                _writer.Write(';');
                _writer.WriteLine();
            }

            WriteStandardClassExportStatement(plan, modifiers, suppressExport, isExpression);
            return;
        }

        if (native2022)
        {
            _writer.Write("return class");
            if (plan.Name is not null)
            {
                _writer.Write(' ');
                WriteIdentifier(plan.Name);
            }

            WriteHeritage();
            _writer.WriteLine(" {");
            _writer.Indent();
            WriteClassTop();
            RunClassMembersAndConstructor();
            _writer.Unindent();
            _writer.WriteLine("};");
            _writer.Unindent();
            _writer.Write("})()");
            if (!isExpression)
            {
                _writer.Write(';');
                _writer.WriteLine();
            }

            WriteStandardClassExportStatement(plan, modifiers, suppressExport, isExpression);
            return;
        }

        _writer.Write("return ");
        _writer.Write(plan.TempClassName!);
        _writer.Write(" = class");
        if (plan.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(plan.Name);
        }

        WriteHeritage();
        _writer.WriteLine(" {");
        _writer.Indent();
        _writer.Indent();
        RunClassMembersAndConstructor();
        _writer.Unindent();
        _writer.WriteLine("},");
        WriteStandardComputedNameAssignments(plan, commaExpression: true);
        if (!plan.WeakMapsAbsorbedInline)
        {
            foreach (var weakMapPlan in plan.WeakMapInitializerPlans)
            {
                _writer.Write((weakMapPlan.BackingStorageVarName ?? weakMapPlan.PrivateVarName)!);
                _writer.WriteLine(" = new WeakMap(),");
            }
        }

        if (plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(" = new WeakSet(),");
        }

        foreach (var helper in plan.PrivateHelperPlans)
        {
            WriteStandardPrivateHelperAssignment(plan, helper);
            _writer.WriteLine(",");
        }

        if (plan.HasLeadingDecorationBlock)
        {
            _writer.WriteLine("(() => {");
            _writer.Indent();
            WriteStandardLeadingDecorationContent(plan);
            if (!plan.HasStaticInitializers)
            {
                WriteStandardTrailingInitializerStatements(plan);
            }

            _writer.Unindent();
            _writer.WriteLine("})(),");
        }

        foreach (var element in plan.StaticPostClassElements)
        {
            if (element is ClassStaticBlockDeclarationSyntax staticBlock)
            {
                MapSourcePosition(SourceMapRanges.GetStart(staticBlock));
                _writer.WriteLine("(() => {");
                _writer.Indent();
                var previousReplaceThis = _replaceThisWith;
                var previousClassPlan = _currentClassPlan;
                _replaceThisWith = plan.StaticReceiverName;
                if (plan.PrivateRewritePlan is not null)
                {
                    _currentClassPlan = plan.PrivateRewritePlan;
                }

                try
                {
                    EmitScopeTempDeclarations(staticBlock.Body);
                    if (plan.ClassSuperName is not null &&
                        plan.ClassThisName is not null &&
                        StandardStaticBlockNeedsSuperRewrite(staticBlock.Body))
                    {
                        EmitStandardStaticBlockStatements(staticBlock.Body, plan);
                    }
                    else
                    {
                        EmitStatementList(staticBlock.Body.Statements, isTopLevel: false);
                    }
                }
                finally
                {
                    _replaceThisWith = previousReplaceThis;
                    _currentClassPlan = previousClassPlan;
                }

                _writer.Unindent();
                _writer.WriteLine("})(),");
                continue;
            }

            if (!plan.MemberPlanBySyntax.TryGetValue(element, out var memberPlan))
            {
                continue;
            }

            if (memberPlan.IsPrivate)
            {
                WriteStandardStaticFieldAssignment(plan, memberPlan, commaExpression: true);
            }
            else if (memberPlan.IsField)
            {
                WriteStandardPublicStaticFieldAssignment(plan, memberPlan, commaExpression: true);
            }
            else if (memberPlan.IsAccessor)
            {
                WriteStandardStaticFieldAssignment(plan, memberPlan, commaExpression: true);
            }
        }

        if (plan.HasStaticInitializers && HasStandardTrailingInitializerStatements(plan))
        {
            _writer.WriteLine("(() => {");
            _writer.Indent();
            WriteStandardTrailingInitializerStatements(plan);
            _writer.Unindent();
            _writer.WriteLine("})(),");
        }

        _writer.Write(plan.TempClassName!);
        _writer.WriteLine(";");
        _writer.Unindent();
        _writer.Unindent();
        _writer.Write("})()");
        if (!isExpression)
        {
            _writer.Write(';');
            _writer.WriteLine();
        }

        WriteStandardClassExportStatement(plan, modifiers, suppressExport, isExpression);
    }

    private void WriteStandardClassExportStatement(
        StandardClassPlan plan,
        SyntaxModifiers modifiers,
        bool suppressExport,
        bool isExpression)
    {
        if (isExpression || suppressExport || (modifiers & SyntaxModifiers.Export) == 0)
        {
            return;
        }

        _emittedEsmModuleIndicator = true;
        if ((modifiers & SyntaxModifiers.Default) != 0)
        {
            var exportPosition = SourceMapRanges.FindToken(plan.Node.Source, plan.Node.Span.Start, plan.Node.Span.End, "export");
            if (exportPosition >= 0)
            {
                MapSourcePosition(exportPosition);
            }

            _writer.Write("export default ");
            _writer.Write(plan.ClassName);
            _writer.Write(';');
            MapSourcePosition(SourceMapRanges.GetEnd(plan.Node));
            _writer.WriteLine();
        }
        else
        {
            _writer.Write("export { ");
            if (plan.Name is not null)
            {
                MapSourcePosition(SourceMapRanges.GetStart(plan.Name));
            }

            _writer.Write(plan.ClassName);
            if (plan.Name is not null)
            {
                MapSourcePosition(SourceMapRanges.GetEnd(plan.Name));
            }

            _writer.WriteLine(" };");
        }
    }

    private void WriteStandardClassPlanDeclarations(StandardClassPlan plan)
    {
        if (plan.HoistedVarNames.Count > 0)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", plan.HoistedVarNames));
            _writer.WriteLine(";");
        }

        if (plan.DecoratorHoistedVarNames.Count > 0)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", plan.DecoratorHoistedVarNames));
            _writer.WriteLine(";");
        }

        if (plan.OuterThisName is not null)
        {
            _writer.Write("let ");
            _writer.Write(plan.OuterThisName);
            _writer.WriteLine(" = this;");
        }

        if (plan.HasClassDecorators)
        {
            _writer.Write("let ");
            _writer.Write(plan.ClassDecoratorsName!);
            _writer.Write(" = [");
            WriteStandardDecoratorExpressionList(plan, plan.Node.Decorators);
            _writer.WriteLine("];");
            _writer.WriteLine($"let {plan.ClassDescriptorName};");
            _writer.WriteLine($"let {plan.ClassExtraInitializersName} = [];");
            _writer.WriteLine($"let {plan.ClassThisName};");
        }

        if (plan.ClassSuperName is not null && plan.ClassSuperExpression is not null)
        {
            _writer.Write("let ");
            _writer.Write(plan.ClassSuperName);
            _writer.Write(" = ");
            WriteStandardClassSuperExpression(plan.ClassSuperExpression.Expression);
            _writer.WriteLine(";");
        }

        if (plan.StaticExtraInitializersName is not null)
        {
            _writer.WriteLine($"let {plan.StaticExtraInitializersName} = [];");
        }

        if (plan.InstanceExtraInitializersName is not null)
        {
            _writer.WriteLine($"let {plan.InstanceExtraInitializersName} = [];");
        }

        for (var pass = 0; pass < 2; pass++)
        {
            var wantStatic = pass == 0;
            foreach (var memberPlan in plan.MemberPlans)
            {
                if (!memberPlan.HasDecorators || memberPlan.IsStatic != wantStatic)
                {
                    continue;
                }

                _writer.WriteLine($"let {memberPlan.DecoratorsName};");
                if (memberPlan.InitializersName is not null)
                {
                    _writer.WriteLine($"let {memberPlan.InitializersName} = [];");
                }

                if (memberPlan.ExtraInitializersName is not null)
                {
                    _writer.WriteLine($"let {memberPlan.ExtraInitializersName} = [];");
                }

                if (memberPlan.DescriptorName is not null)
                {
                    _writer.WriteLine($"let {memberPlan.DescriptorName};");
                }
            }
        }
    }

    private void WriteStandardClassSuperExpression(ExpressionSyntax expression)
    {
        var unwrapped = SkipStandardOuterExpressions(expression);
        var needsGuard = unwrapped switch
        {
            ClassExpressionSyntax { Name: null } => true,
            FunctionExpressionSyntax function when string.IsNullOrEmpty(function.Declaration.Name.Value) => true,
            ArrowFunctionSyntax => true,
            _ => false,
        };

        if (!needsGuard)
        {
            WriteExpression(expression);
            return;
        }

        _writer.Write("(0, ");
        if (unwrapped is ArrowFunctionSyntax)
        {
            _writer.Write('(');
            WriteExpression(unwrapped);
            _writer.Write(')');
        }
        else
        {
            WriteExpression(unwrapped);
        }

        _writer.Write(')');
    }

    private static ExpressionSyntax SkipStandardOuterExpressions(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax asExpression:
                    expression = asExpression.Expression;
                    continue;
                case TypeAssertionExpressionSyntax typeAssertion:
                    expression = typeAssertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                default:
                    return expression;
            }
        }
    }

    private static bool IsSimpleInlineableStandardExpression(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax literal &&
        literal.Kind is SyntaxKind.StringLiteralExpression
            or SyntaxKind.NumericLiteralExpression
            or SyntaxKind.NoSubstitutionTemplateLiteral
            or SyntaxKind.TrueLiteralExpression
            or SyntaxKind.FalseLiteralExpression
            or SyntaxKind.NullLiteralExpression;

    private static bool IsStandardPropertyNameLiteralExpression(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax literal &&
        literal.Kind is SyntaxKind.StringLiteralExpression
            or SyntaxKind.NumericLiteralExpression
            or SyntaxKind.BigIntLiteralExpression
            or SyntaxKind.NoSubstitutionTemplateLiteral;

    private void WriteStandardComputedDefinition(
        StandardClassPlan plan,
        StandardComputedNamePlan computedPlan,
        bool includeReferencedAssignment)
    {
        var writeWeakMaps = computedPlan.AbsorbWeakMaps && plan.WeakMapInitializerPlans.Count > 0;
        var writeReferencedAssignment = includeReferencedAssignment && computedPlan.ReferencedName is not null;
        var writeCommaExpression = writeWeakMaps ||
            computedPlan.PendingDecorators.Count > 0 ||
            writeReferencedAssignment;
        if (writeCommaExpression)
        {
            _writer.Write('(');
        }

        var wroteExpression = false;
        void WriteSeparator()
        {
            if (wroteExpression)
            {
                _writer.Write(", ");
            }

            wroteExpression = true;
        }

        if (writeWeakMaps)
        {
            foreach (var weakMapPlan in plan.WeakMapInitializerPlans)
            {
                WriteSeparator();
                _writer.Write((weakMapPlan.BackingStorageVarName ?? weakMapPlan.PrivateVarName)!);
                _writer.Write(" = new WeakMap()");
            }
        }

        foreach (var pendingMember in computedPlan.PendingDecorators)
        {
            WriteSeparator();
            WriteStandardDecoratorAssignment(plan, pendingMember, applyOuterThis: false);
        }

        WriteSeparator();
        if (writeReferencedAssignment)
        {
            _writer.Write(computedPlan.ReferencedName!);
            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.PropKey);
            _writer.Write('(');
            WriteExpression(computedPlan.Expression);
            _writer.Write(')');
        }
        else
        {
            WriteExpression(computedPlan.Expression);
        }

        if (writeCommaExpression)
        {
            _writer.Write(')');
        }
    }

    private static bool StandardExpressionContainsLexicalThis(ExpressionSyntax expression)
    {
        var found = false;
        Walk(expression, current =>
        {
            if (current is ThisExpressionSyntax)
            {
                found = true;
                return false;
            }

            // Non-arrow functions and nested classes establish their own `this`.
            if (current is FunctionExpressionSyntax or FunctionDeclarationSyntax or ClassExpressionSyntax or ClassDeclarationSyntax)
            {
                return false;
            }

            return true;
        });
        return found;
    }

    private static bool StandardExpressionContainsLexicalSuper(ExpressionSyntax expression)
    {
        if (expression is TaggedTemplateExpressionSyntax taggedTemplate)
        {
            return StandardExpressionContainsLexicalSuper(taggedTemplate.Tag) ||
                StandardExpressionContainsLexicalSuper(taggedTemplate.Template);
        }

        var found = false;
        Walk(expression, current =>
        {
            if (current is SuperExpressionSyntax)
            {
                found = true;
                return false;
            }

            if (current is FunctionExpressionSyntax or FunctionDeclarationSyntax or ClassExpressionSyntax or ClassDeclarationSyntax)
            {
                return false;
            }

            return true;
        });
        return found;
    }

    private bool StandardStaticBlockNeedsSuperRewrite(BlockSyntax block) =>
        block.Statements.Any(statement =>
            statement is ExpressionStatementSyntax expression &&
            StandardExpressionContainsLexicalSuper(expression.Expression));

    private void EmitStandardStaticBlockStatements(BlockSyntax block, StandardClassPlan plan)
    {
        foreach (var statement in block.Statements)
        {
            WriteLeadingLineComments(statement);
            if (statement is ExpressionStatementSyntax expressionStatement &&
                plan.ClassSuperName is not null &&
                plan.ClassThisName is not null &&
                StandardExpressionContainsLexicalSuper(expressionStatement.Expression))
            {
                EnterNode(statement);
                _writer.Write(string.Empty);
                WriteStandardStaticSuperExpression(expressionStatement.Expression, plan);
                _writer.Write(';');
                ExitNode(statement);
                _writer.WriteLine();
            }
            else
            {
                EmitStatement(statement);
            }

            WriteTrailingLineComment(statement);
        }
    }

    private void EmitStandardStaticBlockBodyWithSuper(BlockSyntax block, StandardClassPlan plan)
    {
        EnterNamespaceFunctionBody();
        try
        {
            _writer.WriteLine("{");
            _writer.Indent();
            EmitStandardStaticBlockStatements(block, plan);
            _writer.Unindent();
            WriteCloseBraceToken(block);
        }
        finally
        {
            ExitNamespaceFunctionBody();
        }
    }

    private static bool IsStandardSuperProperty(ExpressionSyntax expression) =>
        expression is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } or
            ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax };

    private void WriteStandardReflectGet(StandardClassPlan plan, ExpressionSyntax expression, ExpressionSyntax? propertyName, string? nameText)
    {
        _writer.Write("Reflect.get(");
        _writer.Write(plan.ClassSuperName!);
        _writer.Write(", ");
        if (nameText is not null)
        {
            _writer.Write(QuoteJavaScriptString(nameText));
        }
        else
        {
            WriteExpression(propertyName!);
        }

        _writer.Write(", ");
        _writer.Write(plan.ClassThisName!);
        _writer.Write(')');
    }

    private void WriteStandardStaticSuperExpression(ExpressionSyntax expression, StandardClassPlan plan)
    {
        if (!StandardExpressionContainsLexicalSuper(expression))
        {
            WriteExpression(expression);
            return;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                _writer.Write('(');
                WriteStandardStaticSuperExpression(parenthesized.Expression, plan);
                _writer.Write(')');
                return;
            case AsExpressionSyntax asExpression:
                WriteStandardStaticSuperExpression(asExpression.Expression, plan);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                WriteStandardStaticSuperExpression(typeAssertion.Expression, plan);
                return;
            case NonNullExpressionSyntax nonNull:
                WriteStandardStaticSuperExpression(nonNull.Expression, plan);
                return;
            case PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } propertyAccess:
                WriteStandardReflectGet(plan, expression, null, propertyAccess.Name.Value);
                return;
            case ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } elementAccess:
                WriteStandardReflectGet(plan, expression, elementAccess.ArgumentExpression, null);
                return;
            case CallExpressionSyntax { Expression: PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } propertyAccess } call:
                WriteStandardReflectGet(plan, call.Expression, null, propertyAccess.Name.Value);
                _writer.Write(".call(");
                _writer.Write(plan.ClassThisName!);
                if (call.Arguments.Count > 0)
                {
                    _writer.Write(", ");
                    WriteStandardStaticSuperExpressionList(call.Arguments, plan);
                }

                _writer.Write(')');
                return;
            case CallExpressionSyntax { Expression: ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } elementAccess } call:
                WriteStandardReflectGet(plan, call.Expression, elementAccess.ArgumentExpression, null);
                _writer.Write(".call(");
                _writer.Write(plan.ClassThisName!);
                if (call.Arguments.Count > 0)
                {
                    _writer.Write(", ");
                    WriteStandardStaticSuperExpressionList(call.Arguments, plan);
                }

                _writer.Write(')');
                return;
            case TaggedTemplateExpressionSyntax tagged:
                if (tagged.Tag is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } tagProperty)
                {
                    WriteStandardReflectGet(plan, tagged.Tag, null, tagProperty.Name.Value);
                    _writer.Write(".bind(");
                    _writer.Write(plan.ClassThisName!);
                    _writer.Write(") ");
                    WriteExpression(tagged.Template);
                    return;
                }

                if (tagged.Tag is ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } tagElement)
                {
                    WriteStandardReflectGet(plan, tagged.Tag, tagElement.ArgumentExpression, null);
                    _writer.Write(".bind(");
                    _writer.Write(plan.ClassThisName!);
                    _writer.Write(") ");
                    WriteExpression(tagged.Template);
                    return;
                }

                break;
            case CallExpressionSyntax call:
                WriteStandardStaticSuperExpression(call.Expression, plan);
                _writer.Write(call.IsOptional ? "?.(" : "(");
                WriteStandardStaticSuperExpressionList(call.Arguments, plan);
                _writer.Write(')');
                return;
            case PropertyAccessExpressionSyntax access:
                WriteStandardStaticSuperExpression(access.Expression, plan);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                return;
            case ElementAccessExpressionSyntax element:
                WriteStandardStaticSuperExpression(element.Expression, plan);
                _writer.Write('[');
                WriteStandardStaticSuperExpression(element.ArgumentExpression, plan);
                _writer.Write(']');
                return;
            case BinaryExpressionSyntax binary:
                WriteStandardStaticSuperExpression(binary.Left, plan);
                _writer.Write(' ');
                _writer.Write(binary.OperatorToken.GetText());
                _writer.Write(' ');
                WriteStandardStaticSuperExpression(binary.Right, plan);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                _writer.Write(prefix.OperatorToken.GetText());
                WriteStandardStaticSuperExpression(prefix.Operand, plan);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                WriteStandardStaticSuperExpression(postfix.Operand, plan);
                _writer.Write(postfix.OperatorToken.GetText());
                return;
            case ConditionalExpressionSyntax conditional:
                WriteStandardStaticSuperExpression(conditional.Condition, plan);
                _writer.Write(" ? ");
                WriteStandardStaticSuperExpression(conditional.WhenTrue, plan);
                _writer.Write(" : ");
                WriteStandardStaticSuperExpression(conditional.WhenFalse, plan);
                return;
            case SpreadElementSyntax spread:
                _writer.Write("...");
                WriteStandardStaticSuperExpression(spread.Expression, plan);
                return;
            case ArrayLiteralExpressionSyntax array:
                _writer.Write('[');
                for (var i = 0; i < array.Elements.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    WriteStandardStaticSuperExpression(array.Elements[i], plan);
                }

                _writer.Write(']');
                return;
        }

        WriteExpression(expression);
    }

    private void WriteStandardStaticSuperExpressionList(IReadOnlyList<ExpressionSyntax> expressions, StandardClassPlan plan)
    {
        for (var i = 0; i < expressions.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteStandardStaticSuperExpression(expressions[i], plan);
        }
    }

    private static bool StandardDecoratorNeedsOuterThis(DecoratorSyntax decorator)
    {
        var inner = SkipStandardOuterExpressions(decorator.Expression);
        if (inner is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } or
            ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax })
        {
            // createCallBinding binds a super property access to the lexical `this`.
            return true;
        }

        return StandardExpressionContainsLexicalThis(decorator.Expression);
    }

    private static bool NeedsStandardTempCapture(ExpressionSyntax expression)
    {
        var target = SkipStandardOuterExpressions(expression);
        return target switch
        {
            ThisExpressionSyntax or SuperExpressionSyntax => false,
            LiteralExpressionSyntax literal when literal.Kind is SyntaxKind.NumericLiteralExpression or SyntaxKind.BigIntLiteralExpression or SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral => false,
            _ => true,
        };
    }

    private static string? GetStandardClassExpressionAssignedName(SyntaxNode node)
    {
        var bytes = node.Source.Bytes;
        var expressionStart = node.HasDecorators ? node.Decorators[0].Span.Start : node.Span.Start;
        var position = Math.Clamp(expressionStart, 0, bytes.Length);
        while (position > 0 && bytes[position - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            position--;
        }

        if (position == 0 || bytes[position - 1] != (byte)'=')
        {
            return null;
        }

        position--;
        if (position > 0 && bytes[position - 1] is (byte)'=' or (byte)'>' or (byte)'!' or (byte)'<' or (byte)'>' or (byte)'+')
        {
            return null;
        }

        while (position > 0 && bytes[position - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            position--;
        }

        var end = position;
        while (position > 0 && IsIdentifierPart(bytes[position - 1]))
        {
            position--;
        }

        if (position == end || !IsIdentifierStart(bytes[position]))
        {
            return null;
        }

        for (var i = position; i < end; i++)
        {
            if (bytes[i] >= 0x80)
            {
                return null;
            }
        }

        return System.Text.Encoding.UTF8.GetString(bytes[position..end]);
    }

    private void PrepareStandardDecoratorBindings(StandardClassPlan plan)
    {
        void PrepareDecorators(IReadOnlyList<DecoratorSyntax> decorators)
        {
            foreach (var decorator in decorators)
            {
                var outerParentheses = CountStandardOuterParentheses(decorator.Expression);
                var inner = SkipStandardOuterExpressions(decorator.Expression);
                if (inner is PropertyAccessExpressionSyntax propertyAccess)
                {
                    string? tempName = null;
                    if (NeedsStandardTempCapture(propertyAccess.Expression))
                    {
                        tempName = AllocateStandardTempName(plan);
                        plan.HoistedVarNames.Add(tempName);
                    }

                    plan.DecoratorBindings[decorator] = new StandardDecoratorBinding
                    {
                        PropertyAccess = propertyAccess,
                        TempName = tempName,
                        IsSuperAccess = SkipStandardOuterExpressions(propertyAccess.Expression) is SuperExpressionSyntax,
                        OuterParentheses = outerParentheses,
                    };
                }
                else if (inner is ElementAccessExpressionSyntax elementAccess)
                {
                    string? tempName = null;
                    if (NeedsStandardTempCapture(elementAccess.Expression))
                    {
                        tempName = AllocateStandardTempName(plan);
                        plan.HoistedVarNames.Add(tempName);
                    }

                    plan.DecoratorBindings[decorator] = new StandardDecoratorBinding
                    {
                        ElementAccess = elementAccess,
                        TempName = tempName,
                        IsSuperAccess = SkipStandardOuterExpressions(elementAccess.Expression) is SuperExpressionSyntax,
                        OuterParentheses = outerParentheses,
                    };
                }
            }
        }

        PrepareDecorators(plan.Node.Decorators);
        foreach (var memberPlan in plan.MemberPlans)
        {
            PrepareDecorators(memberPlan.Decorators);
        }
    }

    private void WriteStandardDecoratorExpressionList(StandardClassPlan plan, IReadOnlyList<DecoratorSyntax> decorators)
    {
        _writer.Indent();
        try
        {
            for (var i = 0; i < decorators.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                WriteStandardDecoratorExpression(plan, decorators[i]);
            }
        }
        finally
        {
            _writer.Unindent();
        }
    }

    private void WriteStandardDecoratorAssignment(StandardClassPlan plan, StandardMemberPlan memberPlan, bool applyOuterThis)
    {
        var previousReplaceThis = _replaceThisWith;
        var previousClassPlan = _currentClassPlan;
        _replaceThisWith = applyOuterThis ? plan.OuterThisName : null;
        if (plan.PrivateRewritePlan is not null)
        {
            _currentClassPlan = plan.PrivateRewritePlan;
        }

        try
        {
            _writer.Write(memberPlan.DecoratorsName!);
            _writer.Write(" = [");
            WriteStandardDecoratorExpressionList(plan, memberPlan.Decorators);
            _writer.Write(']');
        }
        finally
        {
            _replaceThisWith = previousReplaceThis;
            _currentClassPlan = previousClassPlan;
        }
    }

    private void WriteStandardDecoratorExpression(StandardClassPlan plan, DecoratorSyntax decorator)
    {
        if (!plan.DecoratorBindings.TryGetValue(decorator, out var binding))
        {
            WriteExpression(decorator.Expression);
            return;
        }

        for (var i = 0; i < binding.OuterParentheses; i++)
        {
            _writer.Write('(');
        }

        if (binding.PropertyAccess is { } propertyAccess)
        {
            if (binding.TempName is not null)
            {
                MapSourcePosition(SourceMapRanges.GetStart(propertyAccess.Expression));
                _writer.Write('(');
                MapSourcePosition(SourceMapRanges.GetStart(propertyAccess.Expression));
                _writer.Write(binding.TempName);
                _writer.Write(" = ");
                WriteExpression(propertyAccess.Expression);
                _writer.Write(").");
                WriteStandardDecoratorAccessName(propertyAccess.Name);
                _writer.Write(".bind(");
                _writer.Write(binding.TempName);
                _writer.Write(')');
            }
            else
            {
                WriteExpression(propertyAccess.Expression);
                _writer.Write('.');
                WriteStandardDecoratorAccessName(propertyAccess.Name);
                _writer.Write(".bind(");
                if (binding.IsSuperAccess)
                {
                    WriteThisExpression();
                }
                else
                {
                    WriteExpression(propertyAccess.Expression);
                }

                _writer.Write(')');
            }

            for (var i = 0; i < binding.OuterParentheses; i++)
            {
                _writer.Write(')');
            }

            return;
        }

        if (binding.ElementAccess is { } elementAccess)
        {
            if (binding.TempName is not null)
            {
                MapSourcePosition(SourceMapRanges.GetStart(elementAccess.Expression));
                _writer.Write('(');
                MapSourcePosition(SourceMapRanges.GetStart(elementAccess.Expression));
                _writer.Write(binding.TempName);
                _writer.Write(" = ");
                WriteExpression(elementAccess.Expression);
                _writer.Write(")[");
                WriteExpression(elementAccess.ArgumentExpression);
                _writer.Write("].bind(");
                _writer.Write(binding.TempName);
                _writer.Write(')');
            }
            else
            {
                WriteExpression(elementAccess.Expression);
                _writer.Write('[');
                WriteExpression(elementAccess.ArgumentExpression);
                _writer.Write("].bind(");
                if (binding.IsSuperAccess)
                {
                    WriteThisExpression();
                }
                else
                {
                    WriteExpression(elementAccess.Expression);
                }

                _writer.Write(')');
            }

            for (var i = 0; i < binding.OuterParentheses; i++)
            {
                _writer.Write(')');
            }

            return;
        }

        for (var i = 0; i < binding.OuterParentheses; i++)
        {
            _writer.Write(')');
        }

        WriteExpression(decorator.Expression);
    }

    private static int CountStandardOuterParentheses(ExpressionSyntax expression)
    {
        var count = 0;
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    count++;
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax asExpression:
                    expression = asExpression.Expression;
                    continue;
                case TypeAssertionExpressionSyntax typeAssertion:
                    expression = typeAssertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                default:
                    return count;
            }
        }
    }

    private void WriteStandardDecoratorAccessName(NameSyntax name)
    {
        MapSourcePosition(SourceMapRanges.GetStart(name));
        _writer.WriteUtf8(name.Source.Slice(name.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(name));
    }

    private static List<StandardComment> ScanStandardComments(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        var comments = new List<StandardComment>();
        var position = lower;
        while (position + 1 < upper)
        {
            if (bytes[position] != (byte)'/' || bytes[position + 1] is not ((byte)'/' or (byte)'*'))
            {
                position++;
                continue;
            }

            var commentStart = position;
            if (bytes[position + 1] == (byte)'/')
            {
                position += 2;
                while (position < upper && bytes[position] is not (byte)'\r' and not (byte)'\n')
                {
                    position++;
                }

                comments.Add(new StandardComment(commentStart, position, IsLine: true));
                continue;
            }

            position += 2;
            while (position + 1 < upper && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
            {
                position++;
            }

            position = Math.Min(upper, position + 2);
            comments.Add(new StandardComment(commentStart, position, IsLine: false));
        }

        return comments;
    }

    private static bool HasStandardNewline(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        for (var position = lower; position < upper; position++)
        {
            if (bytes[position] is (byte)'\r' or (byte)'\n')
            {
                return true;
            }
        }

        return false;
    }

    private static int FindStandardLeadingTriviaStart(SourceText source, int position)
    {
        var bytes = source.Bytes;
        var cursor = Math.Clamp(position, 0, bytes.Length);
        while (cursor > 0)
        {
            var value = bytes[cursor - 1];
            if (value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                cursor--;
                continue;
            }

            if (cursor >= 2 && bytes[cursor - 2] == (byte)'*' && bytes[cursor - 1] == (byte)'/')
            {
                var search = cursor - 2;
                while (search >= 2 && !(bytes[search - 2] == (byte)'/' && bytes[search - 1] == (byte)'*'))
                {
                    search--;
                }

                if (search >= 2)
                {
                    cursor = search - 2;
                    continue;
                }
            }

            var lineStart = cursor;
            while (lineStart > 0 && bytes[lineStart - 1] is not ((byte)'\n') and not ((byte)'\r'))
            {
                lineStart--;
            }

            var contentStart = lineStart;
            while (contentStart < cursor && bytes[contentStart] is (byte)' ' or (byte)'\t')
            {
                contentStart++;
            }

            if (contentStart + 1 < cursor && bytes[contentStart] == (byte)'/' && bytes[contentStart + 1] == (byte)'/')
            {
                cursor = lineStart;
                continue;
            }

            break;
        }

        return cursor;
    }

    private void WriteStandardComment(StandardComment comment, SyntaxNode owner)
    {
        if (!_emittedLeadingComments.Add(comment.Start))
        {
            return;
        }

        MapSourcePosition(comment.Start);
        _writer.Write(owner.Source.ToString(comment.Start, comment.End - comment.Start));
        MapSourcePosition(comment.End);
    }

    private void EmitStandardPreservedDecorators(
        SyntaxNode node,
        IReadOnlyList<DecoratorSyntax> decorators,
        int? leadingTriviaStart,
        bool classExpression)
    {
        if (decorators.Count == 0)
        {
            return;
        }

        var source = node.Source;
        var atLineStart = false;
        if (classExpression)
        {
            var leadingComments = leadingTriviaStart is int start
                ? ScanStandardComments(source, start, decorators[0].Span.Start)
                : [];
            if (leadingComments.Count == 0)
            {
                _writer.WriteLine();
                atLineStart = true;
            }
            else
            {
                var previousEnd = leadingTriviaStart!.Value;
                foreach (var comment in leadingComments)
                {
                    if (HasStandardNewline(source, previousEnd, comment.Start))
                    {
                        if (!atLineStart)
                        {
                            _writer.WriteLine();
                        }

                        WriteStandardComment(comment, node);
                    }
                    else
                    {
                        _writer.Write(' ');
                        WriteStandardComment(comment, node);
                    }

                    previousEnd = comment.End;
                    _writer.WriteLine();
                    atLineStart = true;
                }
            }
        }

        for (var i = 0; i < decorators.Count; i++)
        {
            var decorator = decorators[i];
            MapSourcePosition(SourceMapRanges.GetStart(decorator));
            _writer.Write('@');
            WriteStandardPreservedDecoratorExpression(decorator.Expression);
            atLineStart = false;

            var gapEnd = i + 1 < decorators.Count
                ? decorators[i + 1].Span.Start
                : GetStartPastDecorators(node);
            var comments = ScanStandardComments(source, decorator.Span.End, gapEnd);
            if (comments.Count == 0)
            {
                _writer.WriteLine();
                atLineStart = true;
                continue;
            }

            var previousEnd = decorator.Span.End;
            for (var j = 0; j < comments.Count; j++)
            {
                var comment = comments[j];
                if (HasStandardNewline(source, previousEnd, comment.Start))
                {
                    if (!atLineStart)
                    {
                        _writer.WriteLine();
                    }

                    WriteStandardComment(comment, node);
                }
                else
                {
                    _writer.Write(' ');
                    WriteStandardComment(comment, node);
                }

                atLineStart = false;
                previousEnd = comment.End;
                var nextStart = j + 1 < comments.Count ? comments[j + 1].Start : gapEnd;
                if (comment.IsLine || HasStandardNewline(source, comment.End, nextStart))
                {
                    _writer.WriteLine();
                    atLineStart = true;
                }
            }

            if (!atLineStart)
            {
                _writer.WriteLine();
                atLineStart = true;
            }
        }
    }

    private void WriteStandardPreservedDecoratorExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case CallExpressionSyntax call:
            {
                WriteStandardPreservedDecoratorExpression(call.Expression);
                _writer.Write(call.IsOptional ? "?.(" : "(");
                var previousEnd = SourceMapRanges.GetEnd(call.Expression);
                var openParen = SourceMapRanges.FindByteForward(call.Source, previousEnd, call.Span.End, (byte)'(');
                if (openParen >= 0)
                {
                    previousEnd = openParen + 1;
                }

                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var argument = call.Arguments[i];
                    if (i > 0)
                    {
                        _writer.Write(',');
                    }

                    WriteStandardInlineComments(call.Source, previousEnd, argument.Span.Start, expectLeadingSpace: i > 0);
                    WriteStandardPreservedDecoratorExpression(argument);
                    previousEnd = SourceMapRanges.GetEnd(argument);
                    if (i + 1 < call.Arguments.Count)
                    {
                        var comma = SourceMapRanges.FindByteForward(call.Source, previousEnd, call.Arguments[i + 1].Span.Start, (byte)',');
                        if (comma >= 0)
                        {
                            previousEnd = comma + 1;
                        }
                    }
                }

                WriteStandardInlineComments(call.Source, previousEnd, call.Span.End, expectLeadingSpace: false);
                _writer.Write(')');
                return;
            }
            case ParenthesizedExpressionSyntax parenthesized:
                _writer.Write('(');
                WriteStandardPreservedDecoratorExpression(parenthesized.Expression);
                _writer.Write(')');
                return;
            case AsExpressionSyntax asExpression:
                WriteStandardPreservedDecoratorExpression(asExpression.Expression);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                WriteStandardPreservedDecoratorExpression(typeAssertion.Expression);
                return;
            case NonNullExpressionSyntax nonNull:
                WriteStandardPreservedDecoratorExpression(nonNull.Expression);
                return;
            case PropertyAccessExpressionSyntax access:
                WriteStandardPreservedDecoratorExpression(access.Expression);
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                return;
            case ElementAccessExpressionSyntax element:
                WriteStandardPreservedDecoratorExpression(element.Expression);
                _writer.Write(element.IsOptional ? "?.[" : "[");
                WriteStandardPreservedDecoratorExpression(element.ArgumentExpression);
                _writer.Write(']');
                return;
        }

        WriteExpression(expression);
    }

    private void WriteStandardInlineComments(SourceText source, int start, int end, bool expectLeadingSpace)
    {
        var comments = ScanStandardComments(source, start, end);
        if (comments.Count == 0)
        {
            if (expectLeadingSpace)
            {
                _writer.Write(' ');
            }

            return;
        }

        var previousEnd = start;
        for (var i = 0; i < comments.Count; i++)
        {
            var comment = comments[i];
            if (HasStandardNewline(source, previousEnd, comment.Start))
            {
                _writer.WriteLine();
            }
            else if (i > 0 || expectLeadingSpace)
            {
                _writer.Write(' ');
            }

            MapSourcePosition(comment.Start);
            _writer.Write(source.ToString(comment.Start, comment.End - comment.Start));
            MapSourcePosition(comment.End);
            previousEnd = comment.End;
        }

        if (previousEnd < end && !HasStandardNewline(source, previousEnd, end))
        {
            _writer.Write(' ');
        }
    }

    private void WriteStandardLeadingDecorationContent(StandardClassPlan plan)
    {
        if (plan.MetadataTempName is not null)
        {
            _writer.Write("var ");
            _writer.Write(plan.MetadataTempName);
            _writer.WriteLine(";");
        }

        var metadataCreate = "null";
        if (plan.ClassSuperName is not null)
        {
            metadataCreate = plan.MetadataTempName is not null
                ? "(" + plan.MetadataTempName + " = " + plan.ClassSuperName + "[Symbol.metadata]) !== null && " + plan.MetadataTempName + " !== void 0 ? " + plan.MetadataTempName + " : null"
                : plan.ClassSuperName + "[Symbol.metadata] ?? null";
        }

        _writer.Write("const _metadata = typeof Symbol === \"function\" && Symbol.metadata ? Object.create(");
        _writer.Write(metadataCreate);
        _writer.WriteLine(") : void 0;");
        foreach (var memberPlan in plan.MemberPlans)
        {
            if (!memberPlan.HasDecorators || memberPlan.DecoratorAssignmentConsumedInline)
            {
                continue;
            }

            WriteStandardDecoratorAssignment(plan, memberPlan, applyOuterThis: true);
            _writer.WriteLine(";");
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (memberPlan.HasDecorators && memberPlan.IsStatic && memberPlan.IsNonFieldDecoration)
            {
                WriteStandardEsDecorateStatement(plan, memberPlan);
            }
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (memberPlan.HasDecorators && !memberPlan.IsStatic && memberPlan.IsNonFieldDecoration)
            {
                WriteStandardEsDecorateStatement(plan, memberPlan);
            }
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (memberPlan.HasDecorators && memberPlan.IsStatic && memberPlan.IsField)
            {
                WriteStandardEsDecorateStatement(plan, memberPlan);
            }
        }

        foreach (var memberPlan in plan.MemberPlans)
        {
            if (memberPlan.HasDecorators && !memberPlan.IsStatic && memberPlan.IsField)
            {
                WriteStandardEsDecorateStatement(plan, memberPlan);
            }
        }

        if (plan.HasClassDecorators)
        {
            WriteStandardEsDecorateClassStatement(plan);
            _writer.Write(plan.ClassName);
            _writer.Write(" = ");
            _writer.Write(plan.ClassThisName!);
            _writer.Write(" = ");
            _writer.Write(plan.ClassDescriptorName!);
            _writer.WriteLine(".value;");
        }

        _writer.Write("if (_metadata) Object.defineProperty(");
        _writer.Write(plan.MetadataTargetName);
        _writer.WriteLine(", Symbol.metadata, { enumerable: true, configurable: true, writable: true, value: _metadata });");
    }

    private void WriteStandardEsDecorateClassStatement(StandardClassPlan plan)
    {
        MapSourcePosition(GetStartPastDecorators(plan.Node));
        WriteHelperReference(EmitHelperKind.EsDecorate);
        _writer.Write("(null, ");
        _writer.Write(plan.ClassDescriptorName!);
        _writer.Write(" = { value: ");
        _writer.Write(plan.ClassThisName!);
        _writer.Write(" }, ");
        _writer.Write(plan.ClassDecoratorsName!);
        _writer.Write(", { kind: \"class\", name: ");
        _writer.Write(plan.ClassThisName!);
        _writer.Write(".name, metadata: _metadata }, null, ");
        _writer.Write(plan.ClassExtraInitializersName!);
        _writer.Write(");");
        MapSourcePosition(SourceMapRanges.GetEnd(plan.Node));
        _writer.WriteLine();
    }

    private void WriteStandardEsDecorateStatement(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
        WriteHelperReference(EmitHelperKind.EsDecorate);
        _writer.Write("(");
        if (memberPlan.IsField)
        {
            _writer.Write("null");
        }
        else
        {
            _writer.Write(plan.MemberCtorName);
        }

        _writer.Write(", ");
        if (memberPlan.IsPrivate && memberPlan.DescriptorName is not null)
        {
            WriteStandardPrivateDescriptor(plan, memberPlan);
        }
        else
        {
            _writer.Write("null");
        }

        _writer.Write(", ");
        _writer.Write(memberPlan.DecoratorsName!);
        _writer.Write(", ");
        WriteStandardDecorateContext(plan, memberPlan);
        _writer.Write(", ");
        if (memberPlan.IsFieldOrAccessor)
        {
            _writer.Write(memberPlan.InitializersName!);
        }
        else
        {
            _writer.Write("null");
        }

        _writer.Write(", ");
        if (memberPlan.TriggersMethodExtraInitializers)
        {
            _writer.Write((memberPlan.IsStatic ? plan.StaticExtraInitializersName : plan.InstanceExtraInitializersName)!);
        }
        else
        {
            _writer.Write(memberPlan.ExtraInitializersName!);
        }

        _writer.Write(");");
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardPrivateDescriptor(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        _writer.Write(memberPlan.DescriptorName!);
        _writer.Write(" = { ");
        switch (memberPlan.Kind)
        {
            case StandardDecoratorMemberKind.Method when memberPlan.Member is MethodDeclarationSyntax method:
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("value: ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(method.Parameters, method);
                _writer.Write(' ');
                _writer.Indent();
                EmitStandardDescriptorBody(plan, memberPlan, method.Body);
                _writer.Unindent();
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(')');
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Getter when memberPlan.Member is GetAccessorDeclarationSyntax getter:
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("get: ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(getter.Parameters, getter);
                _writer.Write(' ');
                _writer.Indent();
                EmitStandardDescriptorBody(plan, memberPlan, getter.Body);
                _writer.Unindent();
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"get\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Setter when memberPlan.Member is SetAccessorDeclarationSyntax setter:
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("set: ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(setter.Parameters, setter);
                _writer.Write(' ');
                _writer.Indent();
                EmitStandardDescriptorBody(plan, memberPlan, setter.Body);
                _writer.Unindent();
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"set\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Accessor:
                var useNativeBackingField = plan.Native2022 && (!memberPlan.IsStatic || !plan.HasClassDecorators);
                var isInstanceDownlevelPrivate = !plan.Native2022 && !memberPlan.IsStatic;
                var receiver = plan.Native2022 || !memberPlan.IsStatic ? "this" : plan.MemberCtorName;
                var state = plan.ClassThisName ?? plan.MemberCtorName;
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("get: ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                if (useNativeBackingField)
                {
                    _writer.Write("function () { return this.");
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write("; }");
                }
                else
                {
                    _writer.Write("function () { return ");
                    WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
                    _writer.Write("(");
                    _writer.Write(receiver);
                    _writer.Write(", ");
                    if (isInstanceDownlevelPrivate)
                    {
                        _writer.Write(memberPlan.BackingStorageVarName!);
                        _writer.Write(", \"f\"");
                    }
                    else
                    {
                        _writer.Write(state);
                        _writer.Write(", \"f\", ");
                        _writer.Write(memberPlan.BackingStorageVarName!);
                    }

                    _writer.Write("); }");
                }

                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"get\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("set: ");
                WriteHelperReference(EmitHelperKind.SetFunctionName);
                _writer.Write("(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                if (useNativeBackingField)
                {
                    _writer.Write("function (value) { this.");
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write(" = value; }");
                }
                else
                {
                    _writer.Write("function (value) { ");
                    WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
                    _writer.Write("(");
                    _writer.Write(receiver);
                    _writer.Write(", ");
                    if (isInstanceDownlevelPrivate)
                    {
                        _writer.Write(memberPlan.BackingStorageVarName!);
                        _writer.Write(", value, \"f\"");
                    }
                    else
                    {
                        _writer.Write(state);
                        _writer.Write(", value, \"f\", ");
                        _writer.Write(memberPlan.BackingStorageVarName!);
                    }

                    _writer.Write("); }");
                }

                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"set\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
        }
    }

    private void EmitStandardDescriptorBody(StandardClassPlan plan, StandardMemberPlan memberPlan, BlockSyntax? body)
    {
        if (body is null)
        {
            _writer.Write("{ }");
            return;
        }

        var previousReplaceThis = _replaceThisWith;
        var previousClassPlan = _currentClassPlan;
        _replaceThisWith = null;
        _currentClassPlan = plan.PrivateRewritePlan;
        try
        {
            EmitStandardFunctionBody(body);
        }
        finally
        {
            _replaceThisWith = previousReplaceThis;
            _currentClassPlan = previousClassPlan;
        }
    }

    private void WriteStandardDecorateContext(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        var kindText = memberPlan.Kind switch
        {
            StandardDecoratorMemberKind.Method => "method",
            StandardDecoratorMemberKind.Getter => "getter",
            StandardDecoratorMemberKind.Setter => "setter",
            StandardDecoratorMemberKind.Accessor => "accessor",
            _ => "field",
        };
        var nameText = memberPlan.Name is IdentifierNameSyntax identifier ? identifier.Value : memberPlan.Name.Value;
        var quotedName = QuoteJavaScriptString(nameText);
        var computedReferenceName = memberPlan.Name is ComputedPropertyNameSyntax &&
            plan.ComputedNamePlanByMember.TryGetValue(memberPlan.Member, out var computedNamePlan)
                ? computedNamePlan.ReferencedName
                : null;
        _writer.Write("{ kind: ");
        _writer.Write(QuoteJavaScriptString(kindText));
        _writer.Write(", name: ");
        if (computedReferenceName is not null)
        {
            _writer.Write(computedReferenceName);
        }
        else
        {
            _writer.Write(quotedName);
        }
        _writer.Write(", static: ");
        _writer.Write(memberPlan.IsStatic ? "true" : "false");
        _writer.Write(", private: ");
        _writer.Write(memberPlan.IsPrivate ? "true" : "false");
        _writer.Write(", access: { ");
        var isInstancePrivate = memberPlan.IsPrivate && !memberPlan.IsStatic;
        var useNativePrivateAccess = memberPlan.IsPrivate &&
            plan.Native2022 &&
            (!memberPlan.IsStatic || !plan.HasClassDecorators);
        var state = isInstancePrivate
            ? (memberPlan.IsField ? memberPlan.PrivateVarName : plan.InstanceWeakSetName) ?? (plan.ClassThisName ?? plan.MemberCtorName)
            : (plan.ClassThisName ?? plan.MemberCtorName);
        if (useNativePrivateAccess)
        {
            _writer.Write("has: obj => ");
            MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
            _writer.Write(nameText);
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
            _writer.Write(" in obj");
        }
        else if (memberPlan.IsPrivate)
        {
            _writer.Write("has: obj => ");
            WriteHelperReference(EmitHelperKind.ClassPrivateFieldIn);
            _writer.Write("(");
            _writer.Write(state);
            _writer.Write(", obj)");
        }
        else
        {
            _writer.Write("has: obj => ");
            if (computedReferenceName is not null)
            {
                _writer.Write(computedReferenceName);
                _writer.Write(" in obj");
            }
            else
            {
                _writer.Write(quotedName);
                _writer.Write(" in obj");
            }
        }

        var hasGet = memberPlan.Kind is StandardDecoratorMemberKind.Method or StandardDecoratorMemberKind.Getter or StandardDecoratorMemberKind.Field or StandardDecoratorMemberKind.Accessor;
        var hasSet = memberPlan.Kind is StandardDecoratorMemberKind.Setter or StandardDecoratorMemberKind.Field or StandardDecoratorMemberKind.Accessor;
        if (hasGet)
        {
            _writer.Write(", get: obj => ");
            if (useNativePrivateAccess)
            {
                _writer.Write("obj.");
                MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                _writer.Write(nameText);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
            }
            else if (memberPlan.IsPrivate)
            {
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
                _writer.Write("(obj, ");
                _writer.Write(state);
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.IsField ? "f" : "a"));
                if (isInstancePrivate && memberPlan.IsField)
                {
                    // WeakMap-backed instance field: state is the WeakMap itself.
                }
                else
                {
                    var helper = memberPlan.IsField ? memberPlan.PrivateVarName : memberPlan.PrivateGetterName ?? memberPlan.BackingStorageVarName;
                    _writer.Write(", ");
                    _writer.Write(helper!);
                }

                _writer.Write(')');
            }
            else
            {
                _writer.Write("obj");
                if (computedReferenceName is not null)
                {
                    _writer.Write('[');
                    _writer.Write(computedReferenceName);
                    _writer.Write(']');
                }
                else if (memberPlan.Name is IdentifierNameSyntax or LiteralNameSyntax { Kind: SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral })
                {
                    _writer.Write('.');
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                }
                else
                {
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                }
            }
        }

        if (hasSet)
        {
            _writer.Write(", set: (obj, value) => { ");
            if (useNativePrivateAccess)
            {
                _writer.Write("obj.");
                MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                _writer.Write(nameText);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                _writer.Write(" = value; }");
            }
            else if (memberPlan.IsPrivate)
            {
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
                _writer.Write("(obj, ");
                _writer.Write(state);
                _writer.Write(", value, ");
                _writer.Write(QuoteJavaScriptString(memberPlan.IsField ? "f" : "a"));
                if (isInstancePrivate && memberPlan.IsField)
                {
                    // WeakMap-backed instance field: state is the WeakMap itself.
                }
                else
                {
                    var helper = memberPlan.IsField ? memberPlan.PrivateVarName : memberPlan.PrivateSetterName ?? memberPlan.BackingStorageVarName;
                    _writer.Write(", ");
                    _writer.Write(helper!);
                }

                _writer.Write("); }");
            }
            else
            {
                _writer.Write("obj");
                if (computedReferenceName is not null)
                {
                    _writer.Write('[');
                    _writer.Write(computedReferenceName);
                    _writer.Write(']');
                }
                else if (memberPlan.Name is IdentifierNameSyntax or LiteralNameSyntax { Kind: SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral })
                {
                    _writer.Write('.');
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                }
                else
                {
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                }

                _writer.Write(" = value; }");
            }
        }

        _writer.Write(" }, metadata: _metadata }");
    }

    private void WriteStandardPendingInitializerExpression(StandardClassPlan plan, StandardPendingInitializer pending, string receiver)
    {
        if (pending.MapToClassName)
        {
            MapSourcePosition(plan.Name is not null
                ? SourceMapRanges.GetStart(plan.Name)
                : GetStartPastDecorators(plan.Node));
            WriteHelperReference(EmitHelperKind.RunInitializers);
            _writer.Write("(");
            _writer.Write(receiver);
            _writer.Write(", ");
            _writer.Write(pending.VariableName);
            _writer.Write(')');
            MapSourcePosition(plan.Name is not null
                ? SourceMapRanges.GetEnd(plan.Name)
                : SourceMapRanges.GetEnd(plan.Node));
        }
        else
        {
            WriteHelperReference(EmitHelperKind.RunInitializers);
            _writer.Write("(");
            _writer.Write(receiver);
            _writer.Write(", ");
            _writer.Write(pending.VariableName);
            _writer.Write(')');
        }
    }

    private void WriteStandardWrappedFieldInitializer(
        StandardClassPlan plan,
        StandardMemberPlan memberPlan,
        bool isStatic,
        string receiver)
    {
        void WriteInitializer()
        {
            var previousReplaceThis = _replaceThisWith;
            if (isStatic)
            {
                _replaceThisWith = plan.StaticReceiverName;
            }

            try
            {
                if (memberPlan.Initializer is null)
                {
                    _writer.Write("void 0");
                    return;
                }

                if (isStatic &&
                    plan.ClassSuperName is not null &&
                    plan.ClassThisName is not null &&
                    StandardExpressionContainsLexicalSuper(memberPlan.Initializer))
                {
                    WriteStandardStaticSuperExpression(memberPlan.Initializer, plan);
                }
                else
                {
                    WriteExpression(memberPlan.Initializer);
                }
            }
            finally
            {
                _replaceThisWith = previousReplaceThis;
            }
        }

        var pending = isStatic ? plan.PendingStaticInitializers : plan.PendingInstanceInitializers;
        var hasPending = pending.Count > 0;
        if (memberPlan.Initializer is null && memberPlan.InitializersName is null && hasPending)
        {
            // The oracle runs only the pending initializer chain for an
            // uninitialized field; the chain itself evaluates to undefined.
            if (pending.Count == 1)
            {
                WriteStandardPendingInitializerExpression(plan, pending[0], receiver);
            }
            else
            {
                _writer.Write('(');
                for (var i = 0; i < pending.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteStandardPendingInitializerExpression(plan, pending[i], receiver);
                }

                _writer.Write(')');
            }

            pending.Clear();
            if (memberPlan.ExtraInitializersName is not null)
            {
                pending.Add(new StandardPendingInitializer(memberPlan.ExtraInitializersName, mapToClassName: false));
            }

            return;
        }

        if (memberPlan.InitializersName is null && !hasPending)
        {
            WriteInitializer();
        }
        else
        {
            if (hasPending)
            {
                _writer.Write('(');
            }

            foreach (var item in pending)
            {
                WriteStandardPendingInitializerExpression(plan, item, receiver);
                _writer.Write(", ");
            }

            if (memberPlan.InitializersName is not null)
            {
                WriteHelperReference(EmitHelperKind.RunInitializers);
                _writer.Write("(");
                _writer.Write(receiver);
                _writer.Write(", ");
                _writer.Write(memberPlan.InitializersName);
                _writer.Write(", ");
                WriteInitializer();

                _writer.Write(')');
            }
            else
            {
                WriteInitializer();
            }

            if (hasPending)
            {
                _writer.Write(')');
            }
        }

        pending.Clear();
        if (memberPlan.ExtraInitializersName is not null)
        {
            pending.Add(new StandardPendingInitializer(memberPlan.ExtraInitializersName, mapToClassName: false));
        }
    }

    private void WriteStandardTransformedMember(StandardClassPlan plan, StandardMemberPlan memberPlan, bool isDerived)
    {
        if (memberPlan.Member is PropertyDeclarationSyntax declaredProperty &&
            (declaredProperty.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
        {
            return;
        }

        switch (memberPlan.Kind)
        {
            case StandardDecoratorMemberKind.Method:
            case StandardDecoratorMemberKind.Getter:
            case StandardDecoratorMemberKind.Setter:
                if (memberPlan.IsPrivate)
                {
                    if (!plan.Native2022)
                    {
                        return;
                    }

                    if (memberPlan.IsStatic && plan.HasClassDecorators)
                    {
                        return;
                    }

                    if (memberPlan.HasDecorators && memberPlan.DescriptorName is not null)
                    {
                        WriteStandardPrivateDescriptorForwarder(plan, memberPlan);
                        return;
                    }
                }

                WriteStandardInlineMember(plan, memberPlan);
                break;
            case StandardDecoratorMemberKind.Field:
                if (memberPlan.IsStatic)
                {
                    if (plan.Native2022)
                    {
                        if (memberPlan.IsPrivate && plan.HasClassDecorators)
                        {
                            EmitStandardStaticPrivateFieldBlock(plan, memberPlan);
                        }
                        else
                        {
                            WriteStandardNativeFieldMember(plan, memberPlan, isStatic: true);
                        }
                    }
                    else
                    {
                        plan.StaticPostClassElements.Add(memberPlan.Member);
                    }
                }
                else if (plan.Native2022)
                {
                    WriteStandardNativeFieldMember(plan, memberPlan, isStatic: false);
                }
                else
                {
                    // Non-native instance fields are collected into the synthetic or
                    // existing constructor before class members are emitted.
                }

                break;
            case StandardDecoratorMemberKind.Accessor:
                WriteStandardAccessorMembers(plan, memberPlan);
                break;
        }
    }

    private void WriteStandardInlineMember(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        var member = memberPlan.Member;
        WriteLeadingLineComments(member);
        MapSourcePosition(GetStartPastDecorators(member));
        var modifiers = member switch
        {
            MethodDeclarationSyntax method => method.Modifiers,
            GetAccessorDeclarationSyntax getter => getter.Modifiers,
            SetAccessorDeclarationSyntax setter => setter.Modifiers,
            PropertyDeclarationSyntax property => property.Modifiers,
            _ => SyntaxModifiers.None,
        };
        WriteStandardMappedModifiers(member, modifiers, GetDecoratorSearchStart(member), memberPlan.Name.Span.Start, includeAccessor: false);
        switch (member)
        {
            case MethodDeclarationSyntax method when method.Body is not null:
                if (method.IsGenerator)
                {
                    var searchStart = GetDecoratorSearchStart(method);
                    var starPosition = SourceMapRanges.FindLastByte(method.Source, searchStart, method.Name.Span.Start, (byte)'*');
                    if (starPosition >= 0)
                    {
                        MapSourcePosition(starPosition);
                        _writer.Write('*');
                        MapSourcePosition(starPosition + 1);
                    }
                    else
                    {
                        _writer.Write('*');
                    }
                }

                WriteStandardMemberPropertyName(plan, memberPlan);
                WriteParameterListPreservingDecorators(method.Parameters, method);
                _writer.Write(' ');
                PushCjsShadowScope(method.Parameters);
                EmitStandardFunctionBody(method.Body);
                PopCjsShadowScope();
                break;
            case GetAccessorDeclarationSyntax getter when getter.Body is not null:
                _writer.Write("get ");
                WriteStandardMemberPropertyName(plan, memberPlan);
                WriteParameterListPreservingDecorators(getter.Parameters, getter);
                _writer.Write(' ');
                PushCjsShadowScope(getter.Parameters);
                EmitStandardFunctionBody(getter.Body);
                PopCjsShadowScope();
                break;
            case SetAccessorDeclarationSyntax setter when setter.Body is not null:
                _writer.Write("set ");
                WriteStandardMemberPropertyName(plan, memberPlan);
                WriteParameterListPreservingDecorators(setter.Parameters, setter);
                _writer.Write(' ');
                PushCjsShadowScope(setter.Parameters);
                EmitStandardFunctionBody(setter.Body);
                PopCjsShadowScope();
                break;
        }

        MapSourcePosition(SourceMapRanges.GetEnd(member));
        _writer.WriteLine();
    }

    private void WriteStandardPrivateDescriptorForwarder(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        WriteLeadingLineComments(memberPlan.Member);
        MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
        if (memberPlan.IsStatic)
        {
            _writer.Write("static ");
        }

        _writer.Write(memberPlan.Kind == StandardDecoratorMemberKind.Setter ? "set " : "get ");
        WritePropertyName(memberPlan.Name);
        switch (memberPlan.Kind)
        {
            case StandardDecoratorMemberKind.Method:
                _writer.Write("() { return ");
                _writer.Write(memberPlan.DescriptorName!);
                _writer.Write(".value; }");
                break;
            case StandardDecoratorMemberKind.Getter:
                _writer.Write("() { return ");
                _writer.Write(memberPlan.DescriptorName!);
                _writer.Write(".get.call(this); }");
                break;
            case StandardDecoratorMemberKind.Setter:
                _writer.Write("(value) { return ");
                _writer.Write(memberPlan.DescriptorName!);
                _writer.Write(".set.call(this, value); }");
                break;
        }

        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardNativeFieldMember(StandardClassPlan plan, StandardMemberPlan memberPlan, bool isStatic)
    {
        var member = memberPlan.Member;
        WriteLeadingLineComments(member);
        MapSourcePosition(GetStartPastDecorators(member));
        var modifiers = member is PropertyDeclarationSyntax property ? property.Modifiers : SyntaxModifiers.None;
        WriteStandardMappedModifiers(member, modifiers, GetDecoratorSearchStart(member), memberPlan.Name.Span.Start, includeAccessor: false);
        WriteStandardMemberPropertyName(plan, memberPlan);
        var pending = isStatic ? plan.PendingStaticInitializers : plan.PendingInstanceInitializers;
        if (memberPlan.Initializer is not null || memberPlan.InitializersName is not null || pending.Count > 0)
        {
            _writer.Write(" = ");
            WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic, isStatic ? plan.StaticReceiverName : "this");
        }

        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(member));
        _writer.WriteLine();
    }

    private void WriteStandardMemberPropertyName(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        if (memberPlan.Name is ComputedPropertyNameSyntax computed)
        {
            if (plan.ComputedNamePlanByMember.TryGetValue(memberPlan.Member, out var computedPlan))
            {
                if (computedPlan.ReferencedName is not null)
                {
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.Write('[');
                    WriteStandardComputedDefinition(plan, computedPlan, includeReferencedAssignment: true);
                    _writer.Write(']');
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                    return;
                }

                if (computedPlan.PendingDecorators.Count > 0 || computedPlan.AbsorbWeakMaps)
                {
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.Write('[');
                    WriteStandardComputedDefinition(plan, computedPlan, includeReferencedAssignment: false);
                    _writer.Write(']');
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                    return;
                }

                if (!plan.Native2022 && computedPlan.TempName is not null)
                {
                    MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                    _writer.Write('[');
                    _writer.Write(computedPlan.TempName);
                    _writer.Write(']');
                    MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                    return;
                }
            }

            MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
            _writer.Write('[');
            WriteExpression(computed.Expression);
            _writer.Write(']');
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
            return;
        }

        WritePropertyName(memberPlan.Name);
    }

    private void EmitStandardStaticPrivateFieldBlock(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        _writer.WriteLine("static {");
        _writer.Indent();
        WriteStandardStaticFieldAssignment(plan, memberPlan);
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitStandardStaticPublicAccessorBlock(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        _writer.WriteLine("static {");
        _writer.Indent();
        _writer.Write(memberPlan.BackingStorageVarName!);
        _writer.Write(" = { value: ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        _writer.Write(" }");
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void WriteStandardStaticFieldAssignment(StandardClassPlan plan, StandardMemberPlan memberPlan, bool commaExpression = false)
    {
        if (memberPlan.Kind == StandardDecoratorMemberKind.Field)
        {
            WriteLeadingLineComments(memberPlan.Member);
        }

        var varName = memberPlan.IsAccessor ? memberPlan.BackingStorageVarName : memberPlan.PrivateVarName;
        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
        _writer.Write(varName!);
        _writer.Write(" = { value: ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        _writer.Write(" }");
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(commaExpression ? ',' : ';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardPublicStaticFieldAssignment(StandardClassPlan plan, StandardMemberPlan memberPlan, bool commaExpression = false)
    {
        WriteLeadingLineComments(memberPlan.Member);
        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
        _writer.Write(plan.StaticReceiverName);
        _writer.Write('.');
        _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(" = ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        if (commaExpression)
        {
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
            _writer.Write(',');
        }
        else
        {
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
            _writer.Write(';');
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        }

        _writer.WriteLine();
    }

    private void WriteStandardAccessorMembers(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        if (plan.Native2022)
        {
            if (memberPlan.IsStatic && memberPlan.IsPrivate)
            {
                if (plan.HasClassDecorators)
                {
                    EmitStandardStaticPrivateFieldBlock(plan, memberPlan);
                }
                else
                {
                    WriteStandardNativePrivateAccessorStorage(plan, memberPlan);
                    if (memberPlan.HasDecorators && memberPlan.DescriptorName is not null)
                    {
                        WriteStandardPrivateAccessorDescriptorForwarder(memberPlan, isGetter: true);
                        WriteStandardPrivateAccessorDescriptorForwarder(memberPlan, isGetter: false);
                    }
                }

                return;
            }

            if (memberPlan.IsStatic && !memberPlan.IsPrivate)
            {
                if (plan.HasClassDecorators)
                {
                    EmitStandardStaticPublicAccessorBlock(plan, memberPlan);
                }
                else
                {
                    WriteStandardNativePrivateAccessorStorage(plan, memberPlan);
                }

                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true, staticMember: true);
                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false, staticMember: true);

                return;
            }

            if (!memberPlan.IsStatic && !memberPlan.IsPrivate)
            {
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write(memberPlan.BackingPrivateName!);
                _writer.Write(" = ");
                WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
                _writer.Write(';');
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.WriteLine();
                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true);
                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false);
                return;
            }

            if (!memberPlan.IsStatic && memberPlan.IsPrivate)
            {
                MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
                _writer.Write(memberPlan.BackingPrivateName!);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
                _writer.Write(" = ");
                WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
                _writer.Write(';');
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.WriteLine();
                if (memberPlan.HasDecorators && memberPlan.DescriptorName is not null)
                {
                    WriteStandardPrivateAccessorDescriptorForwarder(memberPlan, isGetter: true);
                    WriteStandardPrivateAccessorDescriptorForwarder(memberPlan, isGetter: false);
                }
                else
                {
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true);
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false);
                }

                return;
            }

            return;
        }

        if (memberPlan.IsStatic)
        {
            plan.StaticPostClassElements.Add(memberPlan.Member);
            if (!memberPlan.IsPrivate)
            {
                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true, staticMember: true);
                WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false, staticMember: true);
            }

            return;
        }

        if (!memberPlan.IsPrivate)
        {
            WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true);
            WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false);
        }
    }

    private void WriteStandardPrivateAccessorDescriptorForwarder(StandardMemberPlan memberPlan, bool isGetter)
    {
        if (isGetter)
        {
            WriteLeadingLineComments(memberPlan.Member);
        }

        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Member));
        if (memberPlan.IsStatic)
        {
            _writer.Write("static ");
        }

        _writer.Write(isGetter ? "get " : "set ");
        WritePropertyName(memberPlan.Name);
        if (isGetter)
        {
            _writer.Write("() { return ");
            _writer.Write(memberPlan.DescriptorName!);
            _writer.Write(".get.call(this); }");
        }
        else
        {
            _writer.Write("(value) { return ");
            _writer.Write(memberPlan.DescriptorName!);
            _writer.Write(".set.call(this, value); }");
        }

        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardNativePrivateAccessorStorage(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
        _writer.Write("static ");
        _writer.Write(memberPlan.BackingPrivateName!);
        _writer.Write(" = ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardAccessorForwarder(StandardClassPlan plan, StandardMemberPlan memberPlan, bool isGetter, bool staticMember = false)
    {
        if (isGetter)
        {
            WriteLeadingLineComments(memberPlan.Member);
        }

        MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
        if (staticMember)
        {
            if (isGetter)
            {
                WriteStandardMappedModifiers(
                    memberPlan.Member,
                    SyntaxModifiers.Static,
                    GetDecoratorSearchStart(memberPlan.Member),
                    memberPlan.Name.Span.Start,
                    includeAccessor: false);
            }
            else
            {
                // The oracle synthesizes the setter modifier list, so its static keyword has no
                // trailing source-map position even though the accessor node itself does.
                _writer.Write("static ");
            }
        }

        _writer.Write(isGetter ? "get " : "set ");
        if (memberPlan.Name is ComputedPropertyNameSyntax &&
            plan.ComputedNamePlanByMember.TryGetValue(memberPlan.Member, out var computedPlan) &&
            computedPlan.ReferencedName is not null)
        {
            MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
            _writer.Write('[');
            if (isGetter)
            {
                WriteStandardComputedDefinition(plan, computedPlan, includeReferencedAssignment: true);
            }
            else
            {
                _writer.Write(computedPlan.ReferencedName);
            }

            _writer.Write(']');
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        }
        else
        {
            WritePropertyName(memberPlan.Name);
        }

        if (staticMember)
        {
            if (plan.Native2022 && !plan.HasClassDecorators)
            {
                var directReceiver = string.IsNullOrEmpty(plan.ClassName)
                    ? plan.StaticReceiverName
                    : plan.ClassName;
                if (isGetter)
                {
                    _writer.Write("() { return ");
                    _writer.Write(directReceiver);
                    _writer.Write('.');
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write("; }");
                }
                else
                {
                    _writer.Write("(value) { ");
                    _writer.Write(directReceiver);
                    _writer.Write('.');
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write(" = value; }");
                }

                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.WriteLine();
                return;
            }

            var receiver = plan.StaticReceiverName;
            if (isGetter)
            {
                _writer.Write("() { return ");
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
                _writer.Write("(");
                _writer.Write(receiver);
                _writer.Write(", ");
                _writer.Write(receiver);
                _writer.Write(", \"f\", ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write("); }");
            }
            else
            {
                _writer.Write("(value) { ");
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
                _writer.Write("(");
                _writer.Write(receiver);
                _writer.Write(", ");
                _writer.Write(receiver);
                _writer.Write(", value, \"f\", ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write("); }");
            }

            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
            _writer.WriteLine();
            return;
        }

        if (isGetter)
        {
            _writer.Write("() { return ");
            if (plan.Native2022)
            {
                _writer.Write("this.");
                _writer.Write(memberPlan.BackingPrivateName!);
            }
            else
            {
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
                _writer.Write("(this, ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write(", \"f\")");
            }

            _writer.Write("; }");
        }
        else
        {
            _writer.Write("(value) { ");
            if (plan.Native2022)
            {
                _writer.Write("this.");
                _writer.Write(memberPlan.BackingPrivateName!);
                _writer.Write(" = value;");
            }
            else
            {
                WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
                _writer.Write("(this, ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write(", value, \"f\");");
            }

            _writer.Write(" }");
        }

        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardPrivateHelperAssignment(StandardClassPlan plan, StandardPrivateHelperPlan helper)
    {
        var memberPlan = helper.Member;
        _writer.Write(helper.Name);
        _writer.Write(" = function ");
        _writer.Write(helper.Name);

        if (helper.IsDescriptorBacked)
        {
            switch (memberPlan.Kind)
            {
                case StandardDecoratorMemberKind.Method:
                    _writer.Write("() { return ");
                    _writer.Write(memberPlan.DescriptorName!);
                    _writer.Write(".value; }");
                    break;
                case StandardDecoratorMemberKind.Getter:
                case StandardDecoratorMemberKind.Accessor:
                    if (helper.IsGetter)
                    {
                        _writer.Write("() { return ");
                        _writer.Write(memberPlan.DescriptorName!);
                        _writer.Write(".get.call(this); }");
                    }
                    else
                    {
                        _writer.Write("(value) { return ");
                        _writer.Write(memberPlan.DescriptorName!);
                        _writer.Write(".set.call(this, value); }");
                    }

                    break;
                case StandardDecoratorMemberKind.Setter:
                    _writer.Write("(value) { return ");
                    _writer.Write(memberPlan.DescriptorName!);
                    _writer.Write(".set.call(this, value); }");
                    break;
            }

            return;
        }

        if (memberPlan.Kind == StandardDecoratorMemberKind.Accessor)
        {
            WriteStandardAccessorStorageHelperBody(plan, memberPlan, helper.IsGetter);
            return;
        }

        var previousClassPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        if (plan.PrivateRewritePlan is not null)
        {
            _currentClassPlan = plan.PrivateRewritePlan;
        }

        // Static private helpers are invoked with the receiver as `this`; the
        // class brand (state) is passed separately to the private-field helpers.
        _replaceThisWith = null;
        try
        {
            switch (memberPlan.Member)
            {
                case MethodDeclarationSyntax method:
                    WriteParameterListPreservingDecorators(method.Parameters, method);
                    _writer.Write(' ');
                    if (method.Body is not null) EmitStandardFunctionBody(method.Body);
                    else _writer.Write("{ }");
                    break;
                case GetAccessorDeclarationSyntax getter:
                    WriteParameterListPreservingDecorators(getter.Parameters, getter);
                    _writer.Write(' ');
                    if (getter.Body is not null) EmitStandardFunctionBody(getter.Body);
                    else _writer.Write("{ }");
                    break;
                case SetAccessorDeclarationSyntax setter:
                    WriteParameterListPreservingDecorators(setter.Parameters, setter);
                    _writer.Write(' ');
                    if (setter.Body is not null) EmitStandardFunctionBody(setter.Body);
                    else _writer.Write("{ }");
                    break;
                default:
                    _writer.Write("() { }");
                    break;
            }
        }
        finally
        {
            _currentClassPlan = previousClassPlan;
            _replaceThisWith = previousReplaceThis;
        }
    }

    private void WriteStandardAccessorStorageHelperBody(StandardClassPlan plan, StandardMemberPlan memberPlan, bool isGetter)
    {
        if (isGetter)
        {
            _writer.Write("() { return ");
            WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
            _writer.Write("(this, ");
            if (memberPlan.IsStatic)
            {
                _writer.Write(plan.StaticReceiverName);
                _writer.Write(", \"f\", ");
                _writer.Write(memberPlan.BackingStorageVarName!);
            }
            else
            {
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write(", \"f\"");
            }

            _writer.Write("); }");
        }
        else
        {
            _writer.Write("(value) { ");
            WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
            _writer.Write("(this, ");
            if (memberPlan.IsStatic)
            {
                _writer.Write(plan.StaticReceiverName);
                _writer.Write(", value, \"f\", ");
                _writer.Write(memberPlan.BackingStorageVarName!);
            }
            else
            {
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write(", value, \"f\"");
            }

            _writer.Write("); }");
        }
    }

    private bool HasStandardTrailingInitializerStatements(StandardClassPlan plan) =>
        plan.PendingStaticInitializers.Count > 0 || (plan.HasClassDecorators && plan.ClassExtraInitializersName is not null);

    private void WriteStandardTrailingInitializerStatements(StandardClassPlan plan)
    {
        var receiver = plan.StaticReceiverName;
        foreach (var pending in plan.PendingStaticInitializers)
        {
            WriteStandardPendingInitializerExpression(plan, pending, receiver);
            _writer.WriteLine(";");
        }

        plan.PendingStaticInitializers.Clear();
        if (plan.HasClassDecorators && plan.ClassExtraInitializersName is not null)
        {
            MapSourcePosition(plan.Name is not null
                ? SourceMapRanges.GetStart(plan.Name)
                : GetStartPastDecorators(plan.Node));
            WriteHelperReference(EmitHelperKind.RunInitializers);
            _writer.Write("(");
            _writer.Write(receiver);
            _writer.Write(", ");
            _writer.Write(plan.ClassExtraInitializersName);
            _writer.Write(");");
            MapSourcePosition(plan.Name is not null
                ? SourceMapRanges.GetEnd(plan.Name)
                : SourceMapRanges.GetEnd(plan.Node));
            _writer.WriteLine();
        }
    }

    private void WriteStandardSyntheticConstructor(
        StandardClassPlan plan,
        bool isDerived,
        bool mapClosingBraceToClass)
    {
        var needsConstructor = plan.Native2022
            ? plan.PendingInstanceInitializers.Count > 0
            : plan.InstanceConstructorPlans.Count > 0 || plan.PendingInstanceInitializers.Count > 0 || plan.InstanceWeakSetName is not null;
        if (!needsConstructor)
        {
            return;
        }

        _writer.WriteLine("constructor() {");
        _writer.Indent();
        if (isDerived)
        {
            _writer.WriteLine("super(...arguments);");
        }

        if (!plan.Native2022 && plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(".add(this);");
        }

        if (!plan.Native2022)
        {
            foreach (var memberPlan in plan.InstanceConstructorPlans)
            {
                WriteStandardInstanceFieldInitializer(plan, memberPlan);
            }
        }

        foreach (var pending in plan.PendingInstanceInitializers)
        {
            WriteStandardPendingInitializerExpression(plan, pending, "this");
            _writer.WriteLine(";");
        }

        plan.PendingInstanceInitializers.Clear();
        _writer.Unindent();
        var classCloseBrace = mapClosingBraceToClass
            ? SourceMapRanges.FindLastByte(
                plan.Node.Source,
                plan.Node.Span.Start,
                plan.Node.Span.End,
                (byte)'}')
            : -1;
        if (classCloseBrace >= 0)
        {
            MapSourcePosition(classCloseBrace);
            _writer.Write('}');
            MapSourcePosition(classCloseBrace + 1);
            _writer.WriteLine();
        }
        else
        {
            _writer.WriteLine("}");
        }
    }

    private void WriteStandardInstanceFieldInitializer(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        if (!memberPlan.IsAccessor)
        {
            if (memberPlan.Initializer is null &&
                memberPlan.InitializersName is null &&
                plan.PendingInstanceInitializers.Count == 0)
            {
                return;
            }

            WriteLeadingLineComments(memberPlan.Member);
        }

        if (memberPlan.IsAccessor)
        {
            if (!memberPlan.IsPrivate)
            {
                MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
            }

            _writer.Write(memberPlan.BackingStorageVarName!);
            _writer.Write(".set(this, ");
            WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
            _writer.Write(");");
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
            _writer.WriteLine();
            return;
        }

        if (memberPlan.IsPrivate)
        {
            MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
            _writer.Write(memberPlan.PrivateVarName!);
            _writer.Write(".set(this, ");
            WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
            _writer.Write(");");
            MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
            _writer.WriteLine();
            return;
        }

        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
        if (memberPlan.Name is ComputedPropertyNameSyntax computed)
        {
            _writer.Write("this[");
            if (plan.ComputedNamePlanByMember.TryGetValue(memberPlan.Member, out var computedPlan) &&
                (computedPlan.ReferencedName ?? computedPlan.TempName) is { } computedName)
            {
                _writer.Write(computedName);
            }
            else
            {
                WriteExpression(computed.Expression);
            }

            _writer.Write(']');
        }
        else
        {
            _writer.Write("this.");
            _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
        }

        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(" = ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardEs2015PostClassStatements(StandardClassPlan plan)
    {
        if (!plan.WeakMapsAbsorbedInline)
        {
            foreach (var memberPlan in plan.WeakMapInitializerPlans)
            {
                _writer.Write((memberPlan.BackingStorageVarName ?? memberPlan.PrivateVarName)!);
                _writer.WriteLine(" = new WeakMap();");
            }
        }

        if (plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(" = new WeakSet();");
        }

        foreach (var helper in plan.PrivateHelperPlans)
        {
            WriteStandardPrivateHelperAssignment(plan, helper);
            _writer.WriteLine(";");
        }

        WriteStandardComputedNameAssignments(plan, commaExpression: false);

        if (plan.RequiresNamedEvaluation)
        {
            WriteHelperReference(EmitHelperKind.SetFunctionName);
            _writer.Write("(");
            _writer.Write(plan.MetadataTargetName);
            _writer.Write(", ");
            _writer.Write(QuoteJavaScriptString(plan.AssignedName ?? plan.ClassName));
            _writer.WriteLine(");");
        }

        if (plan.HasLeadingDecorationBlock)
        {
            _writer.WriteLine("(() => {");
            _writer.Indent();
            WriteStandardLeadingDecorationContent(plan);
            if (!plan.HasStaticInitializers)
            {
                WriteStandardTrailingInitializerStatements(plan);
            }

            _writer.Unindent();
            _writer.WriteLine("})();");
        }

        foreach (var element in plan.StaticPostClassElements)
        {
            if (element is ClassStaticBlockDeclarationSyntax staticBlock)
            {
                MapSourcePosition(SourceMapRanges.GetStart(staticBlock));
                _writer.WriteLine("(() => {");
                _writer.Indent();
                var previousReplaceThis = _replaceThisWith;
                var previousClassPlan = _currentClassPlan;
                _replaceThisWith = plan.HasClassDecorators ? plan.StaticReceiverName : null;
                if (plan.PrivateRewritePlan is not null)
                {
                    _currentClassPlan = plan.PrivateRewritePlan;
                }

                try
                {
                    EmitScopeTempDeclarations(staticBlock.Body);
                    if (plan.ClassSuperName is not null &&
                        plan.ClassThisName is not null &&
                        StandardStaticBlockNeedsSuperRewrite(staticBlock.Body))
                    {
                        EmitStandardStaticBlockStatements(staticBlock.Body, plan);
                    }
                    else
                    {
                        EmitStatementList(staticBlock.Body.Statements, isTopLevel: false);
                    }
                }
                finally
                {
                    _replaceThisWith = previousReplaceThis;
                    _currentClassPlan = previousClassPlan;
                }

                _writer.Unindent();
                var closeBrace = SourceMapRanges.FindLastByte(
                    staticBlock.Body.Source,
                    staticBlock.Body.Span.Start,
                    staticBlock.Body.Span.End,
                    (byte)'}');
                if (closeBrace >= 0)
                {
                    MapSourcePosition(closeBrace);
                    _writer.Write('}');
                    MapSourcePosition(closeBrace + 1);
                    _writer.Write(")()");
                    MapSourcePosition(closeBrace + 1);
                    _writer.Write(';');
                    MapSourcePosition(closeBrace + 1);
                    _writer.WriteLine();
                }
                else
                {
                    _writer.WriteLine("})();");
                }

                continue;
            }

            if (!plan.MemberPlanBySyntax.TryGetValue(element, out var memberPlan))
            {
                continue;
            }

            var previousStaticReplaceThis = _replaceThisWith;
            var previousStaticClassPlan = _currentClassPlan;
            if (plan.PrivateRewritePlan is not null)
            {
                _currentClassPlan = plan.PrivateRewritePlan;
            }

            _replaceThisWith = plan.StaticReceiverName;
            try
            {
                if (memberPlan.IsPrivate)
                {
                    WriteStandardStaticFieldAssignment(plan, memberPlan);
                }
                else if (memberPlan.IsField)
                {
                    WriteStandardPublicStaticFieldAssignment(plan, memberPlan);
                }
                else if (memberPlan.IsAccessor)
                {
                    WriteStandardStaticFieldAssignment(plan, memberPlan);
                }
            }
            finally
            {
                _replaceThisWith = previousStaticReplaceThis;
                _currentClassPlan = previousStaticClassPlan;
            }
        }

        if (plan.HasStaticInitializers && HasStandardTrailingInitializerStatements(plan))
        {
            _writer.WriteLine("(() => {");
            _writer.Indent();
            WriteStandardTrailingInitializerStatements(plan);
            _writer.Unindent();
            _writer.WriteLine("})();");
        }
    }

    private void WriteStandardComputedNameAssignments(StandardClassPlan plan, bool commaExpression)
    {
        foreach (var computedPlan in plan.ComputedNamePlans)
        {
            if (computedPlan.TempName is null || computedPlan.ReferencedName is not null)
            {
                continue;
            }

            MapSourcePosition(SourceMapRanges.GetStart(computedPlan.Expression));
            _writer.Write(computedPlan.TempName);
            _writer.Write(" = ");
            WriteStandardComputedDefinition(plan, computedPlan, includeReferencedAssignment: false);
            _writer.WriteLine(commaExpression ? "," : ";");
        }
    }

    private void WriteStandardExistingConstructor(StandardClassPlan plan, ConstructorDeclarationSyntax constructor, bool isDerived)
    {
        MapSourcePosition(SourceMapRanges.GetStart(constructor));
        _writer.Write("constructor");
        WriteParameterListPreservingDecorators(constructor.Parameters, constructor);
        if (constructor.Body is null)
        {
            _writer.Write(';');
            _writer.WriteLine();
            return;
        }

        var body = constructor.Body;
        var hasSuperCall = isDerived && body.Statements.FirstOrDefault() is ExpressionStatementSyntax { Expression: CallExpressionSyntax { Expression: SuperExpressionSyntax } };
        _writer.WriteLine(" {");
        _writer.Indent();
        var objectRestScope = PushObjectRestScopeForBlock(body);
        if (_objectRestTransformActive)
        {
            PrepareObjectRestAssignmentsForBlock(body);
            EmitObjectRestHoistedTempDeclaration(GetObjectRestHoistedTemps(body));
        }

        var objectRestPlan = GetObjectRestParameterPlanForBlock(body);
        if (objectRestPlan is not null)
        {
            EmitObjectRestParameterPrologues(objectRestPlan);
        }

        var start = 0;
        if (hasSuperCall)
        {
            EmitStatement(body.Statements[0]);
            start = 1;
        }
        else if (isDerived)
        {
            _writer.WriteLine("super(...arguments);");
        }

        if (!plan.Native2022 && plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(".add(this);");
        }

        var parameterProperties = constructor.Parameters
            .Where(static parameter => (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
            .ToArray();

        if (!plan.Native2022)
        {
            foreach (var parameter in parameterProperties)
            {
                WriteStandardParameterPropertyInitializer(parameter, mapFieldName: true);
            }

            foreach (var memberPlan in plan.InstanceConstructorPlans)
            {
                WriteStandardInstanceFieldInitializer(plan, memberPlan);
            }
        }

        foreach (var pending in plan.PendingInstanceInitializers)
        {
            WriteStandardPendingInitializerExpression(plan, pending, "this");
            _writer.WriteLine(";");
        }

        plan.PendingInstanceInitializers.Clear();
        foreach (var parameter in parameterProperties)
        {
            WriteStandardParameterPropertyInitializer(parameter, mapFieldName: false);
        }

        for (var i = start; i < body.Statements.Count; i++)
        {
            WriteLeadingLineComments(body.Statements[i]);
            EmitStatement(body.Statements[i]);
            WriteTrailingLineComment(body.Statements[i]);
        }

        PopObjectRestScope(objectRestScope);
        _writer.Unindent();
        if (!HasBlockComments(body))
        {
            MapSourcePosition(FindCloseBracePosition(body));
        }

        _writer.Write('}');
        MapSourcePosition(SourceMapRanges.GetEnd(constructor));
        _writer.WriteLine();
    }

    private void WriteStandardParameterPropertyInitializer(ParameterSyntax parameter, bool mapFieldName)
    {
        if (mapFieldName)
        {
            MapSourcePosition(SourceMapRanges.GetStart(parameter.Name));
        }

        _writer.Write("this.");
        _writer.WriteUtf8(parameter.Name.Source.Slice(parameter.Name.Span));
        if (mapFieldName)
        {
            MapSourcePosition(SourceMapRanges.GetEnd(parameter.Name));
        }

        _writer.Write(" = ");
        WriteExpression(parameter.Name);
        _writer.Write(';');
        if (mapFieldName)
        {
            MapSourcePosition(SourceMapRanges.GetEnd(parameter));
        }

        _writer.WriteLine();
    }
}
