using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    [Flags]
    private enum UnusedPrivateMemberSymbolKind
    {
        None = 0,
        Property = 1,
        Method = 2,
        GetAccessor = 4,
        SetAccessor = 8,
    }

    private readonly record struct UnusedPrivateMemberKey(bool IsPrivateIdentifier, string Name);

    private readonly record struct PrivateMemberReference(
        SyntaxNode Declaration,
        SyntaxNode? ContainingMember,
        bool WriteOnly,
        bool CountsForInferredReturnSelf);

    private readonly record struct PrivateMemberNameReference(
        SyntaxNode ClassBody,
        bool IsStatic,
        string Name,
        SyntaxNode? ContainingMember,
        bool WriteOnly,
        bool CountsForInferredReturnSelf);

    private readonly record struct PrivateIdentifierInReference(SyntaxNode ClassBody, string Name);

    private readonly record struct ClassMemberCheckFrame(
        SyntaxNode Member,
        int FunctionNestingDepth,
        int NonArrowFunctionDepth);

    private sealed class UnusedPrivateMemberGroup(UnusedPrivateMemberSymbolKind flags)
    {
        public UnusedPrivateMemberSymbolKind Flags { get; set; } = flags;
        public string? MemberModifierSignature { get; set; }
        public bool Referenced { get; set; }
    }

    private sealed class UnusedPrivateMemberEntry
    {
        public required SyntaxNode Declaration { get; init; }
        public required TextSpan NameSpan { get; init; }
        public required string DisplayName { get; init; }
        public required UnusedPrivateMemberKey Key { get; init; }
        public required bool HasTableKey { get; init; }
        public required bool IsStatic { get; init; }
        public required bool IsReportable { get; init; }
        public required bool IsParameterProperty { get; init; }
        public required UnusedPrivateMemberSymbolKind SymbolKind { get; init; }
        public required UnusedPrivateMemberGroup Group { get; init; }
    }

    private sealed class UnusedPrivateClassInfo(SyntaxNode body)
    {
        public SyntaxNode Body { get; } = body;
        public IReadOnlyList<ClassElementSyntax> Members { get; init; } = [];
        public Dictionary<UnusedPrivateMemberKey, UnusedPrivateMemberGroup> InstanceTable { get; } = new();
        public Dictionary<UnusedPrivateMemberKey, UnusedPrivateMemberGroup> StaticTable { get; } = new();
        public List<UnusedPrivateMemberEntry> Entries { get; } = [];
        public Dictionary<SyntaxNode, UnusedPrivateMemberEntry> EntriesByDeclaration { get; } =
            new(ReferenceEqualityComparer.Instance);
    }

    private readonly HashSet<PrivateMemberReference> _privateMemberReferences = [];
    private readonly HashSet<PrivateMemberNameReference> _privateMemberNameReferences = [];
    private readonly HashSet<PrivateIdentifierInReference> _privateIdentifierInReferences = [];
    private readonly List<SyntaxNode> _checkedUnusedPrivateMemberClasses = [];
    private readonly HashSet<SyntaxNode> _checkedUnusedPrivateMemberClassSet =
        new(ReferenceEqualityComparer.Instance);
    private readonly Stack<ClassMemberCheckFrame> _classMemberCheckStack = new();
    private readonly Dictionary<ComputedPropertyNameSyntax, string> _unusedPrivateComputedMemberKeys =
        new(SyntaxIdentityComparer<ComputedPropertyNameSyntax>.Instance);

    private void RegisterClassForUnusedPrivateMemberCheck(SyntaxNode classBody, bool inAmbientContext)
    {
        if (!NoUnusedLocals ||
            inAmbientContext ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var modifiers = classBody switch
        {
            ClassDeclarationSyntax declaration => declaration.Modifiers,
            ClassExpressionSyntax expression => expression.Modifiers,
            _ => SyntaxModifiers.None,
        };
        if ((modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        CaptureUnusedPrivateComputedMemberKeys(classBody);
        if (_checkedUnusedPrivateMemberClassSet.Add(classBody))
        {
            _checkedUnusedPrivateMemberClasses.Add(classBody);
        }
    }

    private void CaptureUnusedPrivateComputedMemberKeys(SyntaxNode classBody)
    {
        IReadOnlyList<ClassElementSyntax>? members = classBody switch
        {
            ClassDeclarationSyntax declaration => declaration.Members,
            ClassExpressionSyntax expression => expression.Members,
            _ => null,
        };
        if (members is null)
        {
            return;
        }

        var namespacePath = GetUnusedPrivateNamespacePath(classBody);
        foreach (var member in members)
        {
            NameSyntax? name = member switch
            {
                PropertyDeclarationSyntax property => property.Name,
                MethodDeclarationSyntax method => method.Name,
                GetAccessorDeclarationSyntax getter => getter.Name,
                SetAccessorDeclarationSyntax setter => setter.Name,
                _ => null,
            };
            if (name is not ComputedPropertyNameSyntax computed ||
                _unusedPrivateComputedMemberKeys.ContainsKey(computed))
            {
                continue;
            }

            if (TryResolveUnusedPrivateComputedPropertyKey(computed, namespacePath, out var key))
            {
                _unusedPrivateComputedMemberKeys[computed] = key;
            }
        }
    }

    private void PushClassMemberCheckFrame(SyntaxNode member) =>
        _classMemberCheckStack.Push(
            new ClassMemberCheckFrame(member, _functionNestingDepth, _nonArrowFunctionDepth));

    private void PopClassMemberCheckFrame() => _classMemberCheckStack.Pop();

    private SyntaxNode? GetDirectContainingClassMemberForSelfAccess()
    {
        if (_classMemberCheckStack.Count == 0)
        {
            return null;
        }

        var frame = _classMemberCheckStack.Peek();
        // A nested arrow/function creates a new function-like ancestor. Pinned Go only
        // suppresses a self-reference when the nearest FunctionLikeDeclaration is the
        // referenced member itself.
        return _functionNestingDepth <= frame.FunctionNestingDepth + 1 ? frame.Member : null;
    }

    // Provenance: pinned typescript-go internal/checker/checker.go isSelfTypeAccess.
    // In the checker's familiar cases this is `this.x` or an entity-name receiver
    // (`other.x` / `C.x`); a parenthesized or non-null receiver is not an entity name.
    private static bool IsSelfTypeAccessReceiver(ExpressionSyntax receiver) =>
        receiver is ThisExpressionSyntax or IdentifierExpressionSyntax;

    private void RecordPrivateIdentifierInReference(IdentifierExpressionSyntax identifier)
    {
        if (!NoUnusedLocals)
        {
            return;
        }

        for (var i = _enclosingClassBodies.Count - 1; i >= 0; i--)
        {
            var classBody = _enclosingClassBodies[i];
            if (ClassBodyDeclaresPrivateIdentifier(classBody, identifier.Value))
            {
                _privateIdentifierInReferences.Add(
                    new PrivateIdentifierInReference(classBody, identifier.Value));
                return;
            }
        }
    }

    private static bool ClassBodyDeclaresPrivateIdentifier(SyntaxNode classBody, string name)
    {
        var members = classBody switch
        {
            ClassDeclarationSyntax declaration => declaration.Members,
            ClassExpressionSyntax expression => expression.Members,
            _ => null,
        };
        if (members is null)
        {
            return false;
        }

        foreach (var member in members)
        {
            var memberName = member switch
            {
                PropertyDeclarationSyntax property => property.Name,
                MethodDeclarationSyntax method => method.Name,
                GetAccessorDeclarationSyntax getter => getter.Name,
                SetAccessorDeclarationSyntax setter => setter.Name,
                _ => null,
            };
            if (memberName is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } privateName &&
                string.Equals(privateName.Value, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private SyntaxNode? FindEnclosingClassDeclaringPrivateIdentifier(string name)
    {
        for (var i = _enclosingClassBodies.Count - 1; i >= 0; i--)
        {
            var classBody = _enclosingClassBodies[i];
            if (ClassBodyDeclaresPrivateIdentifier(classBody, name))
            {
                return classBody;
            }
        }

        return null;
    }

    private void RecordPrivatePropertyRead(
        TsType rawType,
        string propertyName,
        SyntaxNode? accessNode = null,
        ExpressionSyntax? receiver = null,
        bool writeOnly = false,
        bool allowPrivateIdentifierName = true)
    {
        if (!NoUnusedLocals)
        {
            return;
        }

        if (receiver is ThisExpressionSyntax &&
            _classMemberCheckStack.Count > 0 &&
            _nonArrowFunctionDepth > _classMemberCheckStack.Peek().NonArrowFunctionDepth + 1)
        {
            // A regular nested function has its own `this` binding; the pinned checker
            // reports TS2683 there and does not resolve `this.member` to the enclosing class.
            return;
        }

        SyntaxNode? lexicalPrivateClass = null;
        if (propertyName.StartsWith('#'))
        {
            lexicalPrivateClass = FindEnclosingClassDeclaringPrivateIdentifier(propertyName);
            if (!allowPrivateIdentifierName || lexicalPrivateClass is null)
            {
                // Element access/destructuring never resolves a private name through a
                // string key, and a private identifier outside its lexical class scope
                // does not resolve to (or reference) another class's declaration.
                return;
            }
        }

        SyntaxNode? containingMember = null;
        var countsForInferredReturnSelf = false;
        if (receiver is not null && IsSelfTypeAccessReceiver(receiver))
        {
            ClassMemberCheckFrame? frame = _classMemberCheckStack.Count > 0
                ? _classMemberCheckStack.Peek()
                : null;
            if (frame is { } memberFrame &&
                IsWithinMemberParameterInitializer(accessNode, memberFrame.Member))
            {
                if (_functionNestingDepth > memberFrame.FunctionNestingDepth)
                {
                    // A nested arrow/function inside a default initializer has its own
                    // function-like ancestor and therefore counts as a reference.
                }
                else if (receiver is IdentifierExpressionSyntax)
                {
                    // The parameter binding is not yet linked while its default is checked;
                    // pinned Go treats an entity receiver there as a non-self reference.
                }
                else if (receiver is ThisExpressionSyntax)
                {
                    containingMember = memberFrame.Member;
                }
            }
            else
            {
                containingMember = GetDirectContainingClassMemberForSelfAccess();
                countsForInferredReturnSelf = containingMember is not null &&
                    receiver is not ThisExpressionSyntax &&
                    !IsThisTypeReceiver(rawType);
            }
        }

        var visited = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TsType>();
        pending.Push(rawType);
        var recorded = false;
        var blockedReference = false;
        while (pending.Count > 0 && visited.Count < 256)
        {
            var type = TypeRelations.Materialize(pending.Pop());
            if (!visited.Add(type))
            {
                continue;
            }

            switch (type)
            {
                case ObjectType objectType:
                    var property = objectType.Properties.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, propertyName, StringComparison.Ordinal));
                    if (lexicalPrivateClass is not null &&
                        property?.Declaration is { } privateDeclaration &&
                        TryGetUnusedPrivateMemberOwnerClass(privateDeclaration, out var ownerClass) &&
                        !ReferenceEquals(ownerClass, lexicalPrivateClass))
                    {
                        // The private name resolves lexically to the inner class; an access
                        // on another class with the same spelling is shadowed and does not
                        // mark either declaration as read.
                        blockedReference = true;
                        break;
                    }

                    if (property?.Declaration is { } declaration &&
                        IsClassMemberOrParameterPropertyDeclaration(declaration))
                    {
                        _privateMemberReferences.Add(
                            new PrivateMemberReference(
                                declaration,
                                containingMember,
                                writeOnly,
                                countsForInferredReturnSelf));
                        recorded = true;
                    }
                    else if (property is null &&
                             TryGetClassSymbolForUnusedPrivateLookup(
                                 objectType,
                                 out var classSymbol,
                                 out var isStatic) &&
                             classSymbol.Declaration is { } classDeclaration)
                    {
                        // A late-bound computed member can be present in the class symbol
                        // table while the reduced object type still uses its bracketed name.
                        // Retain a class/name lookup so the report pass can resolve the
                        // constant property key against the binder table.
                        _privateMemberNameReferences.Add(
                            new PrivateMemberNameReference(
                                classDeclaration,
                                isStatic,
                                propertyName,
                                containingMember,
                                writeOnly,
                                countsForInferredReturnSelf));
                        recorded = true;
                    }

                    break;
                case UnionType union:
                    for (var i = 0; i < union.Types.Count; i++)
                    {
                        pending.Push(union.Types[i]);
                    }

                    break;
                case IntersectionType intersection:
                    for (var i = 0; i < intersection.Types.Count; i++)
                    {
                        pending.Push(intersection.Types[i]);
                    }

                    break;
                case TypeParameterType { Constraint: not null } parameter:
                    pending.Push(parameter.Constraint);
                    break;
            }
        }

        if (!recorded && !blockedReference &&
            receiver is IdentifierExpressionSyntax identifier &&
            RecordClassExpressionStaticPrivateMemberRead(
                identifier,
                propertyName,
                accessNode,
                containingMember,
                writeOnly,
                countsForInferredReturnSelf))
        {
            return;
        }
    }

    private bool RecordClassExpressionStaticPrivateMemberRead(
        IdentifierExpressionSyntax receiver,
        string propertyName,
        SyntaxNode? accessNode,
        SyntaxNode? containingMember,
        bool writeOnly,
        bool countsForInferredReturnSelf)
    {
        if (accessNode is null)
        {
            return false;
        }

        var targetExpression = ResolveClassExpressionReceiverTarget(receiver, accessNode);

        if (targetExpression is null)
        {
            return false;
        }

        var isPrivateIdentifier = propertyName.StartsWith('#');
        if (isPrivateIdentifier &&
            !ReferenceEquals(
                targetExpression,
                FindEnclosingClassDeclaringPrivateIdentifier(propertyName)))
        {
            return false;
        }

        foreach (var member in targetExpression.Members)
        {
            var (name, modifiers) = member switch
            {
                PropertyDeclarationSyntax property => (property.Name, property.Modifiers),
                MethodDeclarationSyntax method => (method.Name, method.Modifiers),
                GetAccessorDeclarationSyntax getter => (getter.Name, getter.Modifiers),
                SetAccessorDeclarationSyntax setter => (setter.Name, setter.Modifiers),
                _ => (null!, SyntaxModifiers.None),
            };
            if (name is null || (modifiers & SyntaxModifiers.Static) == 0)
            {
                continue;
            }

            var matches = isPrivateIdentifier
                ? name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } privateName &&
                  string.Equals(privateName.Value, propertyName, StringComparison.Ordinal)
                : (modifiers & SyntaxModifiers.Private) != 0 &&
                  string.Equals(GetPropertyName(name), propertyName, StringComparison.Ordinal);
            if (!matches)
            {
                continue;
            }

            _privateMemberReferences.Add(
                new PrivateMemberReference(
                    member,
                    containingMember,
                    writeOnly,
                    countsForInferredReturnSelf));
            return true;
        }

        return false;
    }

    private ClassExpressionSyntax? ResolveClassExpressionReceiverTarget(
        IdentifierExpressionSyntax receiver,
        SyntaxNode accessNode)
    {
        var visitedNames = new HashSet<string>(StringComparer.Ordinal);
        var currentName = receiver.Value;
        for (var depth = 0; depth < 8 && visitedNames.Add(currentName); depth++)
        {
            ValueSymbol? symbol = null;
            ValueSymbol resolved;
            if (TryLookupLocalValue(currentName, out resolved) ||
                TryLookupValueIncludingGlobals(currentName, out resolved))
            {
                symbol = resolved;
            }

            if (symbol?.VariableDeclaration?.Initializer is { } initializer)
            {
                var target = ResolveClassExpressionFromInitializer(initializer, out var aliasName);
                if (target is not null)
                {
                    return IsNodeWithin(accessNode, target) ? target : null;
                }

                if (aliasName is not null)
                {
                    currentName = aliasName;
                    continue;
                }
            }

            for (var i = _enclosingClassBodies.Count - 1; i >= 0; i--)
            {
                if (_enclosingClassBodies[i] is ClassExpressionSyntax enclosingExpression &&
                    enclosingExpression.Name?.Value == currentName &&
                    IsNodeWithin(accessNode, enclosingExpression))
                {
                    return enclosingExpression;
                }
            }

            return null;
        }

        return null;
    }

    private static ClassExpressionSyntax? ResolveClassExpressionFromInitializer(
        ExpressionSyntax expression,
        out string? aliasName)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case ClassExpressionSyntax classExpression:
                aliasName = null;
                return classExpression;
            case IdentifierExpressionSyntax identifier:
                aliasName = identifier.Value;
                return null;
            case AsExpressionSyntax assertion when assertion.Type.Text.Trim() == "const":
                return ResolveClassExpressionFromInitializer(assertion.Expression, out aliasName);
            case CallExpressionSyntax call:
                var callee = UnwrapParentheses(call.Expression);
                if (callee is ArrowFunctionSyntax arrow)
                {
                    if (arrow.Body is ExpressionSyntax arrowExpression)
                    {
                        return ResolveClassExpressionFromInitializer(arrowExpression, out aliasName);
                    }

                    if (arrow.Body is BlockSyntax arrowBlock)
                    {
                        aliasName = null;
                        return FindReturnedClassExpression(arrowBlock);
                    }
                }
                else if (callee is FunctionExpressionSyntax function &&
                         function.Declaration.Body is { } functionBlock)
                {
                    aliasName = null;
                    return FindReturnedClassExpression(functionBlock);
                }

                break;
        }

        aliasName = null;
        return null;
    }

    private static ClassExpressionSyntax? FindReturnedClassExpression(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            if (statement is ReturnStatementSyntax { Expression: { } expression } &&
                UnwrapParentheses(expression) is ClassExpressionSyntax classExpression)
            {
                return classExpression;
            }
        }

        return null;
    }

    private static bool IsNodeWithin(SyntaxNode node, SyntaxNode container) =>
        ReferenceEquals(node.Source, container.Source) &&
        node.Span.Start >= container.Span.Start &&
        node.Span.End <= container.Span.End;

    private static bool IsWithinMemberParameterInitializer(SyntaxNode? accessNode, SyntaxNode? member)
    {
        if (accessNode is null || member is null)
        {
            return false;
        }

        IReadOnlyList<ParameterSyntax>? parameters = member switch
        {
            MethodDeclarationSyntax method => method.Parameters,
            ConstructorDeclarationSyntax constructor => constructor.Parameters,
            GetAccessorDeclarationSyntax getter => getter.Parameters,
            SetAccessorDeclarationSyntax setter => setter.Parameters,
            _ => null,
        };
        if (parameters is null)
        {
            return false;
        }

        foreach (var parameter in parameters)
        {
            if (parameter.Initializer is { } initializer &&
                IsNodeWithin(accessNode, initializer))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryGetUnusedPrivateMemberOwnerClass(SyntaxNode declaration, out SyntaxNode classBody)
    {
        if (_classBodiesByMember.TryGetValue(declaration, out classBody!))
        {
            return true;
        }

        foreach (var candidate in _checkedUnusedPrivateMemberClasses)
        {
            var members = candidate switch
            {
                ClassDeclarationSyntax classDeclaration => classDeclaration.Members,
                ClassExpressionSyntax classExpression => classExpression.Members,
                _ => null,
            };
            if (members is not null &&
                members.Any(member => ReferenceEquals(member, declaration)))
            {
                classBody = candidate;
                return true;
            }
        }

        classBody = null!;
        return false;
    }

    private static bool IsClassMemberOrParameterPropertyDeclaration(SyntaxNode declaration) =>
        declaration is PropertyDeclarationSyntax or
            MethodDeclarationSyntax or
            GetAccessorDeclarationSyntax or
            SetAccessorDeclarationSyntax or
            ParameterSyntax;

    private static bool IsThisTypeReceiver(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return TypeMapper.IsThisTypeParameter(type) ||
               type is TypeParameterType parameter &&
               ReferenceEquals(parameter.Identity, TypeResolver.ThisTypeIdentity);
    }

    private static bool IsInferredReturnInstanceMember(SyntaxNode declaration) =>
        declaration switch
        {
            MethodDeclarationSyntax { ReturnType: null } method =>
                (method.Modifiers & SyntaxModifiers.Static) == 0,
            GetAccessorDeclarationSyntax { ReturnType: null } getter =>
                (getter.Modifiers & SyntaxModifiers.Static) == 0,
            _ => false,
        };

    private static bool TryGetClassSymbolForUnusedPrivateLookup(
        ObjectType objectType,
        out ClassSymbol classSymbol,
        out bool isStatic)
    {
        if (objectType.GenericSymbol is ClassSymbol instanceClass)
        {
            classSymbol = instanceClass;
            isStatic = false;
            return true;
        }

        foreach (var signature in objectType.ConstructSignatures)
        {
            if (TypeRelations.Materialize(signature.InstanceType) is ObjectType instance &&
                instance.GenericSymbol is ClassSymbol staticClass)
            {
                classSymbol = staticClass;
                isStatic = true;
                return true;
            }
        }

        classSymbol = null!;
        isStatic = false;
        return false;
    }

    private void RecordPrivateElementAccessReads(
        TsType rawReceiverType,
        TsType rawIndexType,
        SyntaxNode accessNode,
        ExpressionSyntax receiver,
        bool writeOnly)
    {
        if (!NoUnusedLocals)
        {
            return;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        _ = TryCollectPrivatePropertyLiteralKeys(
            rawIndexType,
            keys,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            depth: 0);
        if (accessNode is ElementAccessExpressionSyntax elementAccess &&
            TryResolveUnusedPrivatePropertyKeyExpression(
                elementAccess.ArgumentExpression,
                [],
                new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance),
                out var syntaxKey))
        {
            keys.Add(syntaxKey);
        }

        if (keys.Count == 0)
        {
            return;
        }

        foreach (var key in keys)
        {
            if (key.StartsWith('#'))
            {
                continue;
            }

            RecordPrivatePropertyRead(
                rawReceiverType,
                key,
                accessNode,
                receiver,
                writeOnly,
                allowPrivateIdentifierName: false);
        }
    }

    private bool TryResolveUnusedPrivateComputedPropertyKey(
        ComputedPropertyNameSyntax computed,
        IReadOnlyList<string> namespacePath,
        out string key)
    {
        if (TryResolveUnusedPrivatePropertyKeyExpression(
                computed.Expression,
                namespacePath,
                new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance),
                out key))
        {
            return true;
        }

        return TryResolveConstantEntityPropertyKey(
            computed.Expression,
            Array.Empty<Dictionary<string, LocalConstantBinding>>(),
            CurrentTypeEnvironment,
            namespacePath,
            new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
            out key);
    }

    private bool TryResolveUnusedPrivatePropertyKeyExpression(
        ExpressionSyntax expression,
        IReadOnlyList<string> namespacePath,
        HashSet<ValueSymbol> activeSymbols,
        out string key)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return TryGetLiteralExpressionPropertyKey(literal, out key);
            case PrefixUnaryExpressionSyntax
            {
                OperatorToken: SyntaxKind.MinusToken or SyntaxKind.PlusToken,
                Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } numeric,
            } prefix when numeric.Text is not null:
                var rawNumber = (prefix.OperatorToken == SyntaxKind.MinusToken ? "-" : string.Empty) +
                    numeric.Text;
                key = TemplateLiteralFormatting.FormatNumberLiteral(rawNumber);
                return true;
            case IdentifierExpressionSyntax identifier:
                ValueSymbol? symbol = null;
                ValueSymbol resolved;
                if (TryLookupLocalValue(identifier.Value, out resolved) ||
                    TryLookupValueIncludingGlobals(identifier.Value, out resolved))
                {
                    symbol = resolved;
                }

                if (symbol is null || !activeSymbols.Add(symbol))
                {
                    key = string.Empty;
                    return false;
                }

                try
                {
                    return TryResolveUnusedPrivateSymbolPropertyKey(
                        symbol,
                        namespacePath,
                        activeSymbols,
                        out key);
                }
                finally
                {
                    activeSymbols.Remove(symbol);
                }
            case AsExpressionSyntax assertion when assertion.Type.Text.Trim() == "const":
                return TryResolveUnusedPrivatePropertyKeyExpression(
                    assertion.Expression,
                    namespacePath,
                    activeSymbols,
                    out key);
            case PropertyAccessExpressionSyntax:
                return TryResolveConstantEntityPropertyKey(
                    expression,
                    Array.Empty<Dictionary<string, LocalConstantBinding>>(),
                    CurrentTypeEnvironment,
                    namespacePath,
                    new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                    out key);
            default:
                key = string.Empty;
                return false;
        }
    }

    private bool TryResolveUnusedPrivateSymbolPropertyKey(
        ValueSymbol symbol,
        IReadOnlyList<string> namespacePath,
        HashSet<ValueSymbol> activeSymbols,
        out string key)
    {
        key = string.Empty;
        if (!symbol.IsConst || symbol.VariableDeclaration is not { } declaration)
        {
            return false;
        }

        if (IsUniqueSymbolConstantDeclaration(declaration))
        {
            key = "\0unique_symbol:" + declaration.Source.FilePath + ":" + symbol.Span.Start;
            return true;
        }

        if (declaration.Type is not null)
        {
            if (TryGetLiteralKeyFromTypeSyntax(declaration.Type, out key))
            {
                return true;
            }

            return TryResolveNamedConstantPropertyKey(symbol, out key);
        }

        if (TryResolveNamedConstantPropertyKey(symbol, out key))
        {
            return true;
        }

        return declaration.Initializer is { } initializer &&
            TryResolveUnusedPrivatePropertyKeyExpression(
                initializer,
                namespacePath,
                activeSymbols,
                out key);
    }

    private static bool TryCollectPrivatePropertyLiteralKeys(
        TsType rawType,
        HashSet<string> keys,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            switch (type)
            {
                case LiteralType literal when literal.BaseType.DisplayName is "string" or "number":
                    keys.Add(TypeOperations.Unquote(literal.UnderlyingValue ?? literal.Value));
                    return true;
                case UnionType union:
                    if (union.Types.Count == 0)
                    {
                        return false;
                    }

                    var collected = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 0; i < union.Types.Count; i++)
                    {
                        if (!TryCollectPrivatePropertyLiteralKeys(
                                union.Types[i],
                                collected,
                                active,
                                depth + 1))
                        {
                            return false;
                        }
                    }

                    keys.UnionWith(collected);
                    return true;
                default:
                    return false;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private void ReportUnusedPrivateProperties()
    {
        if (!NoUnusedLocals ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            _checkedUnusedPrivateMemberClasses.Count == 0)
        {
            return;
        }

        var infos = new List<UnusedPrivateClassInfo>(_checkedUnusedPrivateMemberClasses.Count);
        var infoByBody = new Dictionary<SyntaxNode, UnusedPrivateClassInfo>(ReferenceEqualityComparer.Instance);
        var entryByDeclaration = new Dictionary<SyntaxNode, (UnusedPrivateClassInfo Info, UnusedPrivateMemberEntry Entry)>(
            ReferenceEqualityComparer.Instance);
        foreach (var classBody in _checkedUnusedPrivateMemberClasses)
        {
            var info = BuildUnusedPrivateClassInfo(classBody);
            infos.Add(info);
            infoByBody[classBody] = info;
            foreach (var entry in info.Entries)
            {
                entryByDeclaration[entry.Declaration] = (info, entry);
            }
        }

        foreach (var info in infos)
        {
            RecordUnusedPrivateMemberReadsInInitializers(info);
        }

        bool KeepsReference(
            UnusedPrivateMemberGroup targetGroup,
            SyntaxNode? containingMember,
            bool writeOnly,
            bool countsForInferredReturnSelf)
        {
            if (writeOnly &&
                (targetGroup.Flags & UnusedPrivateMemberSymbolKind.SetAccessor) == 0)
            {
                return false;
            }

            if (containingMember is not null &&
                entryByDeclaration.TryGetValue(containingMember, out var containingTarget) &&
                ReferenceEquals(containingTarget.Entry.Group, targetGroup))
            {
                // Provenance: pinned typescript-go checker.go markPropertyAsReferenced.
                // A member's own direct self-type access does not keep it alive; an access
                // in a nested arrow/function records ContainingMember = null instead. The
                // pinned checker also marks concrete `other.member` references while an
                // instance method/getter return type is being inferred without an annotation.
                return countsForInferredReturnSelf &&
                    IsInferredReturnInstanceMember(containingTarget.Entry.Declaration);
            }

            return true;
        }

        foreach (var reference in _privateMemberReferences)
        {
            if (!entryByDeclaration.TryGetValue(reference.Declaration, out var target))
            {
                continue;
            }

            var targetGroup = ResolveUnusedPrivateTargetGroup(target.Info, target.Entry);
            if (!KeepsReference(
                    targetGroup,
                    reference.ContainingMember,
                    reference.WriteOnly,
                    reference.CountsForInferredReturnSelf))
            {
                continue;
            }

            targetGroup.Referenced = true;
            if (!reference.WriteOnly)
            {
                PropagateUnusedPrivateParameterAccessorReference(
                    target.Info,
                    target.Entry,
                    targetGroup);
            }
        }

        foreach (var reference in _privateMemberNameReferences)
        {
            if (!infoByBody.TryGetValue(reference.ClassBody, out var info))
            {
                continue;
            }

            var key = new UnusedPrivateMemberKey(false, reference.Name);
            var table = reference.IsStatic ? info.StaticTable : info.InstanceTable;
            if (!table.TryGetValue(key, out var targetGroup) ||
                !KeepsReference(
                    targetGroup,
                    reference.ContainingMember,
                    reference.WriteOnly,
                    reference.CountsForInferredReturnSelf))
            {
                continue;
            }

            targetGroup.Referenced = true;
        }

        foreach (var marker in _privateIdentifierInReferences)
        {
            if (!infoByBody.TryGetValue(marker.ClassBody, out var info))
            {
                continue;
            }

            var key = new UnusedPrivateMemberKey(IsPrivateIdentifier: true, marker.Name);
            if (info.InstanceTable.TryGetValue(key, out var group) ||
                info.StaticTable.TryGetValue(key, out group))
            {
                group.Referenced = true;
            }
        }

        foreach (var info in infos)
        {
            foreach (var entry in info.Entries)
            {
                if (!entry.IsReportable || entry.Group.Referenced)
                {
                    continue;
                }

                if (entry.IsParameterProperty)
                {
                    Report(entry.NameSpan, 6138, DiagnosticMessages.Format(6138, entry.DisplayName));
                    continue;
                }

                // Provenance: pinned typescript-go checker.go checkUnusedClassMembers.
                // A getter and setter share one symbol, and only the getter reports.
                if (entry.SymbolKind == UnusedPrivateMemberSymbolKind.SetAccessor &&
                    (entry.Group.Flags & UnusedPrivateMemberSymbolKind.GetAccessor) != 0)
                {
                    continue;
                }

                Report(entry.NameSpan, 6133, DiagnosticMessages.Format(6133, entry.DisplayName));
            }
        }
    }

    private UnusedPrivateClassInfo BuildUnusedPrivateClassInfo(SyntaxNode classBody)
    {
        var members = classBody switch
        {
            ClassDeclarationSyntax declaration => declaration.Members,
            ClassExpressionSyntax expression => expression.Members,
            _ => Array.Empty<ClassElementSyntax>(),
        };
        var info = new UnusedPrivateClassInfo(classBody)
        {
            Members = members,
        };
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    AddUnusedPrivateClassMember(
                        info,
                        property,
                        property.Name,
                        property.Modifiers,
                        (property.Modifiers & SyntaxModifiers.Accessor) != 0
                            ? UnusedPrivateMemberSymbolKind.GetAccessor |
                              UnusedPrivateMemberSymbolKind.SetAccessor
                            : UnusedPrivateMemberSymbolKind.Property,
                        isParameterProperty: false);
                    break;
                case MethodDeclarationSyntax method:
                    AddUnusedPrivateClassMember(
                        info,
                        method,
                        method.Name,
                        method.Modifiers,
                        UnusedPrivateMemberSymbolKind.Method,
                        isParameterProperty: false);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    AddUnusedPrivateClassMember(
                        info,
                        getter,
                        getter.Name,
                        getter.Modifiers,
                        UnusedPrivateMemberSymbolKind.GetAccessor,
                        isParameterProperty: false);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    AddUnusedPrivateClassMember(
                        info,
                        setter,
                        setter.Name,
                        setter.Modifiers,
                        UnusedPrivateMemberSymbolKind.SetAccessor,
                        isParameterProperty: false);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        if ((parameter.Modifiers & ParameterPropertyModifiers) != 0)
                        {
                            AddUnusedPrivateParameterProperty(info, constructor, parameter);
                        }
                    }

                    break;
            }
        }

        return info;
    }

    private void AddUnusedPrivateClassMember(
        UnusedPrivateClassInfo info,
        SyntaxNode declaration,
        NameSyntax name,
        SyntaxModifiers modifiers,
        UnusedPrivateMemberSymbolKind symbolKind,
        bool isParameterProperty)
    {
        var isStatic = (modifiers & SyntaxModifiers.Static) != 0;
        var isAmbient = (modifiers & SyntaxModifiers.Declare) != 0;
        var isPrivateIdentifier = name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier };
        var isReportable = !isAmbient &&
            (isPrivateIdentifier || (modifiers & SyntaxModifiers.Private) != 0);
        var namespacePath = GetUnusedPrivateNamespacePath(info.Body);
        var hasTableKey = TryGetUnusedPrivateMemberKey(name, namespacePath, out var key, out _);
        var propertyModifierSignature = symbolKind is UnusedPrivateMemberSymbolKind.Property or
            UnusedPrivateMemberSymbolKind.Method
            ? GetUnusedPrivateMemberModifierSignature(modifiers)
            : null;
        var group = hasTableKey
            ? AddUnusedPrivateMemberSymbol(info, isStatic, key, symbolKind, propertyModifierSignature)
            : new UnusedPrivateMemberGroup(symbolKind)
            {
                MemberModifierSignature = propertyModifierSignature,
            };
        var entry = new UnusedPrivateMemberEntry
        {
            Declaration = declaration,
            NameSpan = name.Span,
            DisplayName = name.Source.ToString(name.Span),
            Key = key,
            HasTableKey = hasTableKey,
            IsStatic = isStatic,
            IsReportable = isReportable,
            IsParameterProperty = isParameterProperty,
            SymbolKind = symbolKind,
            Group = group,
        };
        info.Entries.Add(entry);
        info.EntriesByDeclaration[declaration] = entry;
    }

    private void AddUnusedPrivateParameterProperty(
        UnusedPrivateClassInfo info,
        ConstructorDeclarationSyntax constructor,
        ParameterSyntax parameter)
    {
        var isAmbient = (constructor.Modifiers & SyntaxModifiers.Declare) != 0;
        var isReportable = !isAmbient && (parameter.Modifiers & SyntaxModifiers.Private) != 0;
        var propertyModifierSignature = GetUnusedPrivateMemberModifierSignature(parameter.Modifiers);
        var hasTableKey = false;
        var memberKey = new UnusedPrivateMemberKey(false, parameter.Name.Value);
        if (parameter.Name is IdentifierNameSyntax identifier)
        {
            hasTableKey = TryGetUnusedPrivateMemberKey(identifier, [], out memberKey, out _);
        }

        var group = hasTableKey
            ? AddUnusedPrivateMemberSymbol(
                info,
                isStatic: false,
                memberKey,
                UnusedPrivateMemberSymbolKind.Property,
                propertyModifierSignature)
            : new UnusedPrivateMemberGroup(UnusedPrivateMemberSymbolKind.Property)
            {
                MemberModifierSignature = propertyModifierSignature,
            };
        var entry = new UnusedPrivateMemberEntry
        {
            Declaration = parameter,
            NameSpan = parameter.Name.Span,
            DisplayName = parameter.Name is IdentifierNameSyntax parameterName
                ? parameterName.Value
                : parameter.Name.Source.ToString(parameter.Name.Span),
            Key = memberKey,
            HasTableKey = hasTableKey,
            IsStatic = false,
            IsReportable = isReportable,
            IsParameterProperty = true,
            SymbolKind = UnusedPrivateMemberSymbolKind.Property,
            Group = group,
        };
        info.Entries.Add(entry);
        info.EntriesByDeclaration[parameter] = entry;
    }

    private IReadOnlyList<string> GetUnusedPrivateNamespacePath(SyntaxNode classBody) =>
        classBody is ClassDeclarationSyntax declaration &&
        _classDeclarationNamespacePaths.TryGetValue(declaration, out var namespacePath)
            ? namespacePath
            : [];

    private bool TryGetUnusedPrivateMemberKey(
        NameSyntax name,
        IReadOnlyList<string> namespacePath,
        out UnusedPrivateMemberKey key,
        out bool isDynamic)
    {
        if (name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } privateName)
        {
            key = new UnusedPrivateMemberKey(true, privateName.Value);
            isDynamic = false;
            return true;
        }

        if (name is ComputedPropertyNameSyntax computed &&
            (_unusedPrivateComputedMemberKeys.TryGetValue(computed, out var computedKey) ||
             TryResolveUnusedPrivateComputedPropertyKey(computed, namespacePath, out computedKey)))
        {
            key = new UnusedPrivateMemberKey(false, computedKey);
            isDynamic = false;
            return true;
        }

        if (TryGetDuplicateMemberName(name, out var propertyName))
        {
            key = new UnusedPrivateMemberKey(false, propertyName);
            isDynamic = false;
            return true;
        }

        key = new UnusedPrivateMemberKey(false, name.Value);
        isDynamic = true;
        return false;
    }

    private static UnusedPrivateMemberGroup AddUnusedPrivateMemberSymbol(
        UnusedPrivateClassInfo info,
        bool isStatic,
        UnusedPrivateMemberKey key,
        UnusedPrivateMemberSymbolKind symbolKind,
        string? propertyModifierSignature)
    {
        var table = isStatic ? info.StaticTable : info.InstanceTable;
        if (!table.TryGetValue(key, out var existing))
        {
            var created = new UnusedPrivateMemberGroup(symbolKind)
            {
                MemberModifierSignature = propertyModifierSignature,
            };
            table[key] = created;
            return created;
        }

        var modifierConflict = symbolKind is UnusedPrivateMemberSymbolKind.Property or
            UnusedPrivateMemberSymbolKind.Method &&
            existing.MemberModifierSignature is not null &&
            !string.Equals(
                existing.MemberModifierSignature,
                propertyModifierSignature,
                StringComparison.Ordinal);
        if (modifierConflict || HasUnusedPrivateMemberConflict(existing.Flags, symbolKind))
        {
            // Provenance: pinned typescript-go binder.go declareSymbolEx. A conflicting
            // declaration receives a new symbol that is not stored back into the table; the
            // table keeps the first compatible symbol for later lookups.
            var existingAccessor = existing.Flags &
                (UnusedPrivateMemberSymbolKind.GetAccessor | UnusedPrivateMemberSymbolKind.SetAccessor);
            var incomingAccessor = symbolKind &
                (UnusedPrivateMemberSymbolKind.GetAccessor | UnusedPrivateMemberSymbolKind.SetAccessor);
            if (existingAccessor != UnusedPrivateMemberSymbolKind.None &&
                existingAccessor != incomingAccessor)
            {
                existing.Flags |= UnusedPrivateMemberSymbolKind.GetAccessor |
                                  UnusedPrivateMemberSymbolKind.SetAccessor;
            }

            return new UnusedPrivateMemberGroup(symbolKind)
            {
                MemberModifierSignature = propertyModifierSignature,
            };
        }

        existing.Flags |= symbolKind;
        existing.MemberModifierSignature ??= propertyModifierSignature;
        return existing;
    }

    private static string GetUnusedPrivateMemberModifierSignature(SyntaxModifiers modifiers)
    {
        return (modifiers & SyntaxModifiers.Private) != 0
            ? "private"
            : (modifiers & SyntaxModifiers.Protected) != 0
                ? "protected"
                : "public";
    }

    private static void PropagateUnusedPrivateParameterAccessorReference(
        UnusedPrivateClassInfo info,
        UnusedPrivateMemberEntry targetEntry,
        UnusedPrivateMemberGroup targetGroup)
    {
        if (!targetEntry.HasTableKey)
        {
            return;
        }

        var hasParameterProperty = false;
        var hasAccessor = false;
        foreach (var entry in info.Entries)
        {
            if (!entry.HasTableKey ||
                entry.IsStatic != targetEntry.IsStatic ||
                entry.Key != targetEntry.Key)
            {
                continue;
            }

            hasParameterProperty |= entry.IsParameterProperty;
            hasAccessor |= !entry.IsParameterProperty &&
                entry.SymbolKind is UnusedPrivateMemberSymbolKind.GetAccessor or
                    UnusedPrivateMemberSymbolKind.SetAccessor;
        }

        if (!hasParameterProperty || !hasAccessor)
        {
            return;
        }

        // Parameter-property/accessor duplicate declarations remain independently checked
        // in the pinned binder, but a resolved property access marks their shared name as
        // referenced for both diagnostics.
        foreach (var entry in info.Entries)
        {
            if (entry.HasTableKey &&
                entry.IsStatic == targetEntry.IsStatic &&
                entry.Key == targetEntry.Key)
            {
                entry.Group.Referenced = true;
            }
        }

        targetGroup.Referenced = true;
    }

    private static bool HasUnusedPrivateMemberConflict(
        UnusedPrivateMemberSymbolKind existing,
        UnusedPrivateMemberSymbolKind incoming)
    {
        var incomingAccessor = incoming &
            (UnusedPrivateMemberSymbolKind.GetAccessor | UnusedPrivateMemberSymbolKind.SetAccessor);
        if (incomingAccessor == (UnusedPrivateMemberSymbolKind.GetAccessor | UnusedPrivateMemberSymbolKind.SetAccessor))
        {
            return (existing & (UnusedPrivateMemberSymbolKind.Method |
                                UnusedPrivateMemberSymbolKind.GetAccessor |
                                UnusedPrivateMemberSymbolKind.SetAccessor)) != 0;
        }

        if (incomingAccessor == UnusedPrivateMemberSymbolKind.GetAccessor)
        {
            return (existing & (UnusedPrivateMemberSymbolKind.Method |
                                UnusedPrivateMemberSymbolKind.GetAccessor)) != 0;
        }

        if (incomingAccessor == UnusedPrivateMemberSymbolKind.SetAccessor)
        {
            return (existing & (UnusedPrivateMemberSymbolKind.Method |
                                UnusedPrivateMemberSymbolKind.SetAccessor)) != 0;
        }

        if ((incoming & UnusedPrivateMemberSymbolKind.Method) != 0)
        {
            return (existing & (UnusedPrivateMemberSymbolKind.Property |
                                UnusedPrivateMemberSymbolKind.GetAccessor |
                                UnusedPrivateMemberSymbolKind.SetAccessor)) != 0;
        }

        return (incoming & UnusedPrivateMemberSymbolKind.Property) != 0 &&
            (existing & UnusedPrivateMemberSymbolKind.Method) != 0;
    }

    private static UnusedPrivateMemberGroup ResolveUnusedPrivateTargetGroup(
        UnusedPrivateClassInfo info,
        UnusedPrivateMemberEntry entry)
    {
        if (entry.HasTableKey)
        {
            var table = entry.IsStatic ? info.StaticTable : info.InstanceTable;
            if (table.TryGetValue(entry.Key, out var tableGroup))
            {
                return tableGroup;
            }
        }

        return entry.Group;
    }

    private static void RecordUnusedPrivateMemberReadsInInitializers(UnusedPrivateClassInfo info)
    {
        var className = info.Body switch
        {
            ClassDeclarationSyntax declaration => declaration.Name?.Value,
            ClassExpressionSyntax expression => expression.Name?.Value,
            _ => null,
        };
        foreach (var owner in info.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (owner.Initializer is not { } initializer)
            {
                continue;
            }

            var ownerIsStatic = (owner.Modifiers & SyntaxModifiers.Static) != 0;
            var expression = UnwrapParentheses(initializer);
            while (expression is ArrowFunctionSyntax { Body: ExpressionSyntax arrowBody })
            {
                expression = UnwrapParentheses(arrowBody);
            }

            foreach (var access in EnumerateImmediatePropertyAccesses(expression))
            {
                var receiver = UnwrapParentheses(access.Expression);
                var targetsThis = receiver is ThisExpressionSyntax;
                var targetsClass = className is not null &&
                    receiver is IdentifierExpressionSyntax identifier &&
                    string.Equals(identifier.Value, className, StringComparison.Ordinal);
                if (!targetsThis && !targetsClass)
                {
                    continue;
                }

                var isPrivateIdentifier = access.Name.Value.StartsWith('#');
                var name = isPrivateIdentifier ? access.Name.Value : GetPropertyName(access.Name);
                var key = new UnusedPrivateMemberKey(isPrivateIdentifier, name);
                var table = targetsThis
                    ? ownerIsStatic ? info.StaticTable : info.InstanceTable
                    : info.StaticTable;
                if (table.TryGetValue(key, out var group))
                {
                    group.Referenced = true;
                }
            }
        }
    }
}

