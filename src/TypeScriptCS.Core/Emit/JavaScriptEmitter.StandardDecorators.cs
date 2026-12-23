using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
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

    private sealed class StandardDecoratorBinding
    {
        public PropertyAccessExpressionSyntax? PropertyAccess { get; init; }
        public ElementAccessExpressionSyntax? ElementAccess { get; init; }
        public string? TempName { get; init; }
    }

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
        public List<StandardMemberPlan> MemberPlans { get; } = [];
        public Dictionary<ClassElementSyntax, StandardMemberPlan> MemberPlanBySyntax { get; } = [];
        public List<StandardMemberPlan> WeakMapInitializerPlans { get; } = [];
        public List<ClassElementSyntax> StaticPostClassElements { get; } = [];
        public List<StandardMemberPlan> InstanceConstructorPlans { get; } = [];
        public List<string> HoistedStaticHelperAssignments { get; } = [];
        public List<StandardPendingInitializer> PendingStaticInitializers { get; } = [];
        public List<StandardPendingInitializer> PendingInstanceInitializers { get; } = [];
        public Dictionary<DecoratorSyntax, StandardDecoratorBinding> DecoratorBindings { get; } = [];
        public HashSet<string> GeneratedNames { get; } = new(StringComparer.Ordinal);
        public int NextTempIndex { get; set; }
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
        _reservedIdentifiers.Contains(name) || plan.GeneratedNames.Contains(name);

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

    private void PrepareStandardDecoratorHelpers(SourceFileSyntax sourceFile)
    {
        if (!_standardDecoratorsTransform)
        {
            return;
        }

        var anyDecoratedClass = false;
        var needsSetFunctionName = false;
        var needsRunInitializers = false;
        var runInitializersFirst = false;
        var needsPrivateIn = false;
        var needsPrivateGet = false;
        var needsPrivateSet = false;
        var publicAutoAccessorFirst = false;
        var privateBodyReadFirst = false;
        var privateBodyWriteFirst = false;
        var native2022 = _options.IsTargetAtLeast(2022);
        foreach (var plan in _classPlans.Values)
        {
            if (!plan.HasStandardDecorators)
            {
                continue;
            }

            anyDecoratedClass = true;
            needsRunInitializers = true;
            if (plan.HasDecoratedMethodOrAccessor)
            {
                runInitializersFirst = true;
            }

            if (plan.HasDecoratedPrivateDescriptor ||
                (plan.HasClassDecorators && (!native2022 || plan.HasStaticPrivateElement || plan.HasStaticAutoAccessor || plan.IsAnonymousClassExpression)))
            {
                needsSetFunctionName = true;
            }

            if (plan.HasPrivateMember && (!native2022 || plan.HasStaticPrivateElement))
            {
                needsPrivateIn = true;
                needsPrivateGet = true;
                needsPrivateSet = true;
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

        if (needsSetFunctionName)
        {
            RequestHelper(EmitHelperKind.SetFunctionName);
        }

        if (_options.IsTargetAtLeast(2022))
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

    private bool IsStandardDecoratedClass(SyntaxNode node, IReadOnlyList<ClassElementSyntax> members) =>
        !_options.ExperimentalDecorators &&
        (node.HasDecorators || members.Any(static member => member.HasDecorators || ContainsParameterDecoratorsOnMember(member)));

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
        EnterNamespaceFunctionBody();
        try
        {
            EmitStandardFunctionBodyCore(block, allowCompact);
        }
        finally
        {
            ExitNamespaceFunctionBody();
        }
    }

    private void EmitStandardFunctionBodyCore(BlockSyntax block, bool allowCompact)
    {
        if (block.Statements.Count == 0 && !HasBlockComments(block))
        {
            _writer.Write("{ ");
            WriteCloseBraceToken(block);
            return;
        }

        if ((allowCompact || _forceCompactFunctionBodies || !_options.IsTargetAtLeast(2022)) &&
            ShouldEmitFunctionBodyOnSingleLine(block))
        {
            _writer.Write("{ ");
            for (var i = 0; i < block.Statements.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(' ');
                }

                EmitStandardSingleLineStatement(block.Statements[i]);
            }

            _writer.Write(' ');
            WriteCloseBraceToken(block);
            return;
        }

        _writer.WriteLine("{");
        _writer.Indent();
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
                    WriteExpression(returnStatement.Expression);
                }

                _writer.Write(';');
                break;
            case ExpressionStatementSyntax expression:
                WriteExpression(expression.Expression);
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
                    EmitDecoratorSyntaxLines(node.Decorators);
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

                WriteHeritageClauses(heritageClauses);
                WriteStandardPreservedClassBody(members, plan, node);
                MapSourcePosition(SourceMapRanges.GetEnd(node));
                _writer.WriteLine();
            }
            else
            {
                if (node.HasDecorators)
                {
                    foreach (var decorator in node.Decorators)
                    {
                        MapSourcePosition(SourceMapRanges.GetStart(decorator));
                        _writer.Write('@');
                        WriteExpression(decorator.Expression);
                        _writer.Write(' ');
                    }
                }

                _writer.Write("class");
                if (name is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(name);
                }

                WriteHeritageClauses(heritageClauses);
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
                EmitDecoratorSyntaxLines(member.Decorators);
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
                    WriteConstructorWithPlan(constructorDeclaration, [], isDerived, plan);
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
        WriteParameterListPreservingDecorators(method.Parameters);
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
        WriteParameterListPreservingDecorators(parameters);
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
        var native2022 = _options.IsTargetAtLeast(2022);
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
            if (!_options.IsTargetAtLeast(2020))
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
                switch (memberPlan.Kind)
                {
                    case StandardDecoratorMemberKind.Method:
                    case StandardDecoratorMemberKind.Getter:
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                        plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        break;
                    case StandardDecoratorMemberKind.Setter:
                        memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                        plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
                        break;
                    case StandardDecoratorMemberKind.Field:
                        memberPlan.PrivateVarName = AllocateStandardName(plan, privateBase);
                        plan.HoistedVarNames.Add(memberPlan.PrivateVarName);
                        break;
                    case StandardDecoratorMemberKind.Accessor:
                        memberPlan.BackingPrivateName = AllocateGeneratedBackingPrivateName(plan.ClassName, memberPlan.Name, usedPrivateNames);
                        memberPlan.BackingStorageVarName = AllocateStandardName(plan, GetStandardPrivateBaseName(plan.ClassName, memberPlan.BackingPrivateName[1..]));
                        plan.HoistedVarNames.Add(memberPlan.BackingStorageVarName);
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
                        plan.HoistedVarNames.Add(memberPlan.PrivateGetterName);
                        memberPlan.PrivateSetterName = AllocateStandardName(plan, privateBase + "_set");
                        plan.HoistedVarNames.Add(memberPlan.PrivateSetterName);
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
                        memberPlan.PrivateGetterName = AllocateStandardName(plan, privateBase + "_get");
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
                        memberPlan.BackingPrivateName = AllocateGeneratedBackingPrivateName(plan.ClassName, memberPlan.Name, usedPrivateNames);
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
                memberPlan.BackingPrivateName = AllocateGeneratedBackingPrivateName(plan.ClassName, memberPlan.Name, usedPrivateNames);
            }

            var needsStorageVar = !native2022 || (memberPlan.IsStatic && (memberPlan.IsPrivate || hasClassDecorators));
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
            if (!memberPlan.IsPrivate || (!memberPlan.IsStatic && native2022))
            {
                continue;
            }

            switch (memberPlan.Kind)
            {
                case StandardDecoratorMemberKind.Method when memberPlan.PrivateGetterName is not null && memberPlan.DescriptorName is not null:
                    plan.HoistedStaticHelperAssignments.Add($"{memberPlan.PrivateGetterName} = function {memberPlan.PrivateGetterName}() {{ return {memberPlan.DescriptorName}.value; }};");
                    break;
                case StandardDecoratorMemberKind.Getter when memberPlan.PrivateGetterName is not null && memberPlan.DescriptorName is not null:
                    plan.HoistedStaticHelperAssignments.Add($"{memberPlan.PrivateGetterName} = function {memberPlan.PrivateGetterName}() {{ return {memberPlan.DescriptorName}.get.call(this); }};");
                    break;
                case StandardDecoratorMemberKind.Setter when memberPlan.PrivateSetterName is not null && memberPlan.DescriptorName is not null:
                    plan.HoistedStaticHelperAssignments.Add($"{memberPlan.PrivateSetterName} = function {memberPlan.PrivateSetterName}(value) {{ return {memberPlan.DescriptorName}.set.call(this, value); }};");
                    break;
                case StandardDecoratorMemberKind.Accessor when memberPlan.PrivateGetterName is not null && memberPlan.PrivateSetterName is not null && memberPlan.DescriptorName is not null:
                    plan.HoistedStaticHelperAssignments.Add($"{memberPlan.PrivateGetterName} = function {memberPlan.PrivateGetterName}() {{ return {memberPlan.DescriptorName}.get.call(this); }};");
                    plan.HoistedStaticHelperAssignments.Add($"{memberPlan.PrivateSetterName} = function {memberPlan.PrivateSetterName}(value) {{ return {memberPlan.DescriptorName}.set.call(this, value); }};");
                    break;
            }
        }

        if (!native2022)
        {
            var hasPrivateFields = plan.MemberPlans.Any(static member =>
                member.IsPrivate && member.Kind == StandardDecoratorMemberKind.Field && member.PrivateVarName is not null);
            if (hasPrivateFields)
            {
                var rewritePlan = new ClassFieldPlan
                {
                    ClassName = plan.ClassName,
                    ConstructorTempName = plan.StaticReceiverName,
                    TransformPrivate = true,
                };
                foreach (var memberPlan in plan.MemberPlans)
                {
                    if (memberPlan.IsPrivate && memberPlan.Kind == StandardDecoratorMemberKind.Field && memberPlan.PrivateVarName is not null)
                    {
                        rewritePlan.PrivateFields[memberPlan.Name.Value] = new PrivateFieldPlan(memberPlan.Name.Value, memberPlan.IsStatic, memberPlan.PrivateVarName);
                    }
                }

                plan.PrivateRewritePlan = rewritePlan;
            }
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
            plan.TempClassName = AllocateStandardTempName(plan);
            var tempInsertIndex = plan.InstanceWeakSetName is not null
                ? plan.HoistedVarNames.IndexOf(plan.InstanceWeakSetName) + 1
                : 0;
            plan.HoistedVarNames.Insert(tempInsertIndex, plan.TempClassName);
            plan.MemberCtorName = plan.TempClassName;
            plan.StaticReceiverName = plan.TempClassName;
            plan.MetadataTargetName = plan.TempClassName;
        }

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
                _writer.Write("static { __setFunctionName(");
                _writer.Write(plan.IsClassExpression && plan.AssignedName is not null ? (plan.ClassThisName ?? "this") : "this");
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(plan.AssignedName ?? plan.ClassName));
                _writer.WriteLine("); }");
            }

            if (plan.HoistedStaticHelperAssignments.Count > 0)
            {
                _writer.Write("static { ");
                for (var i = 0; i < plan.HoistedStaticHelperAssignments.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    _writer.Write(plan.HoistedStaticHelperAssignments[i][..^1]);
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

            foreach (var member in members)
            {
                if (plan.MemberPlanBySyntax.TryGetValue(member, out var memberPlan))
                {
                    WriteStandardTransformedMember(plan, memberPlan, isDerived);
                }
                else if (member is ConstructorDeclarationSyntax constructor && constructor.Body is not null)
                {
                    hasExistingConstructor = true;
                    WriteStandardExistingConstructor(plan, constructor, isDerived);
                }
                else if (member is ClassStaticBlockDeclarationSyntax staticBlock && native2022)
                {
                    MapSourcePosition(SourceMapRanges.GetStart(staticBlock));
                    _writer.Write("static ");
                    EmitStandardFunctionBody(staticBlock.Body, allowCompact: true);
                    _writer.WriteLine();
                }
                else if (member is ClassStaticBlockDeclarationSyntax staticBlockToLower)
                {
                    plan.StaticPostClassElements.Add(staticBlockToLower);
                }
            }

            if (!hasExistingConstructor)
            {
                WriteStandardSyntheticConstructor(plan, isDerived);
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
        foreach (var weakMapPlan in plan.WeakMapInitializerPlans)
        {
            _writer.Write((weakMapPlan.BackingStorageVarName ?? weakMapPlan.PrivateVarName)!);
            _writer.WriteLine(" = new WeakMap(),");
        }

        if (plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(" = new WeakSet(),");
        }

        foreach (var assignment in plan.HoistedStaticHelperAssignments)
        {
            _writer.Write(assignment[..^1]);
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
            WriteExpression(plan.ClassSuperExpression.Expression);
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
        for (var i = 0; i < decorators.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteStandardDecoratorExpression(plan, decorators[i]);
        }
    }

    private void WriteStandardDecoratorExpression(StandardClassPlan plan, DecoratorSyntax decorator)
    {
        if (!plan.DecoratorBindings.TryGetValue(decorator, out var binding))
        {
            WriteExpression(decorator.Expression);
            return;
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
                WriteExpression(propertyAccess.Expression);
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
                WriteExpression(elementAccess.Expression);
                _writer.Write(')');
            }

            return;
        }

        WriteExpression(decorator.Expression);
    }

    private void WriteStandardDecoratorAccessName(NameSyntax name)
    {
        MapSourcePosition(SourceMapRanges.GetStart(name));
        _writer.WriteUtf8(name.Source.Slice(name.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(name));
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
            if (!memberPlan.HasDecorators)
            {
                continue;
            }

            _writer.Write(memberPlan.DecoratorsName!);
            _writer.Write(" = [");
            WriteStandardDecoratorExpressionList(plan, memberPlan.Decorators);
            _writer.WriteLine("];");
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
        _writer.Write("__esDecorate(null, ");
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
        _writer.Write("__esDecorate(");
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
                _writer.Write("value: __setFunctionName(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(method.Parameters);
                _writer.Write(' ');
                EmitStandardDescriptorBody(plan, memberPlan, method.Body);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(')');
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Getter when memberPlan.Member is GetAccessorDeclarationSyntax getter:
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("get: __setFunctionName(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(getter.Parameters);
                _writer.Write(' ');
                EmitStandardDescriptorBody(plan, memberPlan, getter.Body);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"get\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Setter when memberPlan.Member is SetAccessorDeclarationSyntax setter:
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("set: __setFunctionName(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("function ");
                WriteParameterListPreservingDecorators(setter.Parameters);
                _writer.Write(' ');
                EmitStandardDescriptorBody(plan, memberPlan, setter.Body);
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(", ");
                _writer.Write(QuoteJavaScriptString(memberPlan.Name.Value));
                _writer.Write(", \"set\")");
                MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
                _writer.Write(" }");
                break;
            case StandardDecoratorMemberKind.Accessor:
                var isInstanceNativePrivate = plan.Native2022 && !memberPlan.IsStatic;
                var isInstanceDownlevelPrivate = !plan.Native2022 && !memberPlan.IsStatic;
                var receiver = plan.Native2022 || !memberPlan.IsStatic ? "this" : plan.MemberCtorName;
                var state = plan.ClassThisName ?? plan.MemberCtorName;
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                _writer.Write("get: __setFunctionName(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                if (isInstanceNativePrivate)
                {
                    _writer.Write("function () { return this.");
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write("; }");
                }
                else
                {
                    _writer.Write("function () { return __classPrivateFieldGet(");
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
                _writer.Write("set: __setFunctionName(");
                MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
                if (isInstanceNativePrivate)
                {
                    _writer.Write("function (value) { this.");
                    _writer.Write(memberPlan.BackingPrivateName!);
                    _writer.Write(" = value; }");
                }
                else
                {
                    _writer.Write("function (value) { __classPrivateFieldSet(");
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
        _replaceThisWith = !plan.Native2022 && memberPlan.IsStatic ? (plan.ClassThisName ?? "this") : null;
        try
        {
            EmitStandardFunctionBody(body);
        }
        finally
        {
            _replaceThisWith = previousReplaceThis;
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
        _writer.Write("{ kind: ");
        _writer.Write(QuoteJavaScriptString(kindText));
        _writer.Write(", name: ");
        _writer.Write(quotedName);
        _writer.Write(", static: ");
        _writer.Write(memberPlan.IsStatic ? "true" : "false");
        _writer.Write(", private: ");
        _writer.Write(memberPlan.IsPrivate ? "true" : "false");
        _writer.Write(", access: { ");
        var isInstancePrivate = memberPlan.IsPrivate && !memberPlan.IsStatic;
        var useNativePrivateAccess = isInstancePrivate && plan.Native2022;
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
            _writer.Write("has: obj => __classPrivateFieldIn(");
            _writer.Write(state);
            _writer.Write(", obj)");
        }
        else
        {
            _writer.Write("has: obj => ");
            _writer.Write(quotedName);
            _writer.Write(" in obj");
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
                _writer.Write("__classPrivateFieldGet(obj, ");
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
                if (memberPlan.Name is IdentifierNameSyntax or LiteralNameSyntax { Kind: SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral })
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
                _writer.Write("__classPrivateFieldSet(obj, ");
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
                if (memberPlan.Name is IdentifierNameSyntax or LiteralNameSyntax { Kind: SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral })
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
            _writer.Write("__runInitializers(");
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
            _writer.Write("__runInitializers(");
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
        var pending = isStatic ? plan.PendingStaticInitializers : plan.PendingInstanceInitializers;
        var hasPending = pending.Count > 0;
        if (memberPlan.InitializersName is null && !hasPending)
        {
            if (memberPlan.Initializer is not null)
            {
                WriteExpression(memberPlan.Initializer);
            }
            else
            {
                _writer.Write("void 0");
            }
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
                _writer.Write("__runInitializers(");
                _writer.Write(receiver);
                _writer.Write(", ");
                _writer.Write(memberPlan.InitializersName);
                _writer.Write(", ");
                if (memberPlan.Initializer is not null)
                {
                    WriteExpression(memberPlan.Initializer);
                }
                else
                {
                    _writer.Write("void 0");
                }

                _writer.Write(')');
            }
            else if (memberPlan.Initializer is not null)
            {
                WriteExpression(memberPlan.Initializer);
            }
            else
            {
                _writer.Write("void 0");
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
        switch (memberPlan.Kind)
        {
            case StandardDecoratorMemberKind.Method:
            case StandardDecoratorMemberKind.Getter:
            case StandardDecoratorMemberKind.Setter:
                if (memberPlan.IsPrivate)
                {
                    if (memberPlan.IsStatic || !plan.Native2022)
                    {
                        return;
                    }

                    if (memberPlan.HasDecorators && memberPlan.DescriptorName is not null)
                    {
                        WriteStandardPrivateDescriptorForwarder(plan, memberPlan);
                        return;
                    }
                }

                WriteStandardInlineMember(memberPlan);
                break;
            case StandardDecoratorMemberKind.Field:
                if (memberPlan.IsStatic)
                {
                    if (plan.Native2022)
                    {
                        if (memberPlan.IsPrivate)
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
                    plan.InstanceConstructorPlans.Add(memberPlan);
                }

                break;
            case StandardDecoratorMemberKind.Accessor:
                WriteStandardAccessorMembers(plan, memberPlan);
                break;
        }
    }

    private void WriteStandardInlineMember(StandardMemberPlan memberPlan)
    {
        var member = memberPlan.Member;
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

                WritePropertyName(method.Name);
                WriteParameterListPreservingDecorators(method.Parameters);
                _writer.Write(' ');
                PushCjsShadowScope(method.Parameters);
                EmitStandardFunctionBody(method.Body);
                PopCjsShadowScope();
                break;
            case GetAccessorDeclarationSyntax getter when getter.Body is not null:
                _writer.Write("get ");
                WritePropertyName(getter.Name);
                WriteParameterListPreservingDecorators(getter.Parameters);
                _writer.Write(' ');
                PushCjsShadowScope(getter.Parameters);
                EmitStandardFunctionBody(getter.Body);
                PopCjsShadowScope();
                break;
            case SetAccessorDeclarationSyntax setter when setter.Body is not null:
                _writer.Write("set ");
                WritePropertyName(setter.Name);
                WriteParameterListPreservingDecorators(setter.Parameters);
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
        MapSourcePosition(GetStartPastDecorators(memberPlan.Member));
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
        MapSourcePosition(GetStartPastDecorators(member));
        var modifiers = member is PropertyDeclarationSyntax property ? property.Modifiers : SyntaxModifiers.None;
        WriteStandardMappedModifiers(member, modifiers, GetDecoratorSearchStart(member), memberPlan.Name.Span.Start, includeAccessor: false);
        WritePropertyName(memberPlan.Name);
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

    private void WriteStandardStaticFieldAssignment(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        var varName = memberPlan.IsAccessor ? memberPlan.BackingStorageVarName : memberPlan.PrivateVarName;
        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
        _writer.Write(varName!);
        _writer.Write(" = { value: ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        _writer.Write(" }");
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardPublicStaticFieldAssignment(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Name));
        _writer.Write(plan.StaticReceiverName);
        _writer.Write('.');
        _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(" = ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: true, plan.StaticReceiverName);
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardAccessorMembers(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
        if (plan.Native2022)
        {
            if (memberPlan.IsStatic && memberPlan.IsPrivate)
            {
                EmitStandardStaticPrivateFieldBlock(plan, memberPlan);
                return;
            }

            if (memberPlan.IsStatic && !memberPlan.IsPrivate)
            {
                if (plan.HasClassDecorators)
                {
                    EmitStandardStaticPublicAccessorBlock(plan, memberPlan);
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true, staticMember: true);
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false, staticMember: true);
                }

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
            if (memberPlan.IsPrivate || plan.HasClassDecorators)
            {
                plan.StaticPostClassElements.Add(memberPlan.Member);
                if (!memberPlan.IsPrivate)
                {
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true, staticMember: true);
                    WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false, staticMember: true);
                }
            }

            return;
        }

        plan.InstanceConstructorPlans.Add(memberPlan);
        if (!memberPlan.IsPrivate)
        {
            WriteStandardAccessorForwarder(plan, memberPlan, isGetter: true);
            WriteStandardAccessorForwarder(plan, memberPlan, isGetter: false);
        }
    }

    private void WriteStandardPrivateAccessorDescriptorForwarder(StandardMemberPlan memberPlan, bool isGetter)
    {
        MapSourcePosition(SourceMapRanges.GetStart(memberPlan.Member));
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

    private void WriteStandardAccessorForwarder(StandardClassPlan plan, StandardMemberPlan memberPlan, bool isGetter, bool staticMember = false)
    {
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
        WritePropertyName(memberPlan.Name);
        if (staticMember)
        {
            var receiver = plan.StaticReceiverName;
            if (isGetter)
            {
                _writer.Write("() { return __classPrivateFieldGet(");
                _writer.Write(receiver);
                _writer.Write(", ");
                _writer.Write(receiver);
                _writer.Write(", \"f\", ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write("); }");
            }
            else
            {
                _writer.Write("(value) { __classPrivateFieldSet(");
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
                _writer.Write("__classPrivateFieldGet(this, ");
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
                _writer.Write("__classPrivateFieldSet(this, ");
                _writer.Write(memberPlan.BackingStorageVarName!);
                _writer.Write(", value, \"f\");");
            }

            _writer.Write(" }");
        }

        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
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
            _writer.Write("__runInitializers(");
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

    private void WriteStandardSyntheticConstructor(StandardClassPlan plan, bool isDerived)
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
        _writer.WriteLine("}");
    }

    private void WriteStandardInstanceFieldInitializer(StandardClassPlan plan, StandardMemberPlan memberPlan)
    {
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
        _writer.Write("this.");
        _writer.WriteUtf8(memberPlan.Name.Source.Slice(memberPlan.Name.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Name));
        _writer.Write(" = ");
        WriteStandardWrappedFieldInitializer(plan, memberPlan, isStatic: false, "this");
        _writer.Write(';');
        MapSourcePosition(SourceMapRanges.GetEnd(memberPlan.Member));
        _writer.WriteLine();
    }

    private void WriteStandardEs2015PostClassStatements(StandardClassPlan plan)
    {
        foreach (var memberPlan in plan.WeakMapInitializerPlans)
        {
            _writer.Write((memberPlan.BackingStorageVarName ?? memberPlan.PrivateVarName)!);
            _writer.WriteLine(" = new WeakMap();");
        }

        if (plan.InstanceWeakSetName is not null)
        {
            _writer.Write(plan.InstanceWeakSetName);
            _writer.WriteLine(" = new WeakSet();");
        }

        foreach (var assignment in plan.HoistedStaticHelperAssignments)
        {
            _writer.WriteLine(assignment);
        }

        if (plan.RequiresNamedEvaluation)
        {
            _writer.Write("__setFunctionName(");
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
                EmitStatementList(staticBlock.Body.Statements, isTopLevel: false);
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

        if (plan.HasStaticInitializers && HasStandardTrailingInitializerStatements(plan))
        {
            _writer.WriteLine("(() => {");
            _writer.Indent();
            WriteStandardTrailingInitializerStatements(plan);
            _writer.Unindent();
            _writer.WriteLine("})();");
        }
    }

    private void WriteStandardExistingConstructor(StandardClassPlan plan, ConstructorDeclarationSyntax constructor, bool isDerived)
    {
        MapSourcePosition(SourceMapRanges.GetStart(constructor));
        _writer.Write("constructor");
        WriteParameterListPreservingDecorators(constructor.Parameters);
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

        _writer.Unindent();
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
