using System.Collections;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    // Static members are a symbol table in the upstream checker. Keep the same shape here:
    // all member names are visible while individual member types are still being resolved,
    // so a static initializer such as `static EMPTY = C.make()` can look up `make` without
    // restarting the whole member table and recursing until the stack overflows.
    internal void EnsureClassStaticMemberCache(ClassDeclarationSyntax declaration)
    {
        if (!_classStaticMemberCache.ContainsKey(declaration))
        {
            _classStaticMemberCache[declaration] = new ClassStaticMemberProperties(this, declaration);
        }
    }

    private void EnsureAllClassStaticMemberCaches()
    {
        if (_classHeritageDeclarationOrder is null)
        {
            return;
        }

        foreach (var declaration in _classHeritageDeclarationOrder)
        {
            EnsureClassStaticMemberCache(declaration);
        }
    }

    private sealed class ClassStaticMemberProperties : IReadOnlyList<TsProperty>
    {
        private readonly Checker _checker;
        private readonly ClassDeclarationSyntax _declaration;
        private List<ClassStaticMemberSlot>? _slots;
        private List<int>? _activeSlots;
        private IReadOnlyDictionary<string, TsType>? _environment;
        private bool _resolvingAll;
        private bool _resolvedAll;

        internal ClassStaticMemberProperties(Checker checker, ClassDeclarationSyntax declaration)
        {
            _checker = checker;
            _declaration = declaration;
        }

        public int Count
        {
            get
            {
                EnsureResolvedAll();
                return _slots!.Count;
            }
        }

        public TsProperty this[int index]
        {
            get
            {
                EnsureResolvedAll();
                return GetSlotProperty(index);
            }
        }

        public IEnumerator<TsProperty> GetEnumerator()
        {
            EnsureResolvedAll();
            for (var i = 0; i < _slots!.Count; i++)
            {
                yield return GetSlotProperty(i);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private void EnsureSlots()
        {
            if (_slots is not null)
            {
                return;
            }

            var slots = new List<ClassStaticMemberSlot>();
            var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            var staticSetterNames = _declaration.Members
                .OfType<SetAccessorDeclarationSyntax>()
                .Where(static setter => (setter.Modifiers & SyntaxModifiers.Static) != 0)
                .Select(static setter => Unquote(setter.Name.Value))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var member in _declaration.Members)
            {
                string? name;
                bool isOptional;
                bool isReadonly;
                CheckFlags checkFlags;
                switch (member)
                {
                    case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Static) != 0:
                        name = Unquote(property.Name.Value);
                        isOptional = property.IsOptional;
                        isReadonly = (property.Modifiers & SyntaxModifiers.Readonly) != 0;
                        checkFlags = TypeResolver.GetAccessibilityCheckFlags(property.Modifiers);
                        break;
                    case MethodDeclarationSyntax method when (method.Modifiers & SyntaxModifiers.Static) != 0:
                        name = Unquote(method.Name.Value);
                        isOptional = method.IsOptional;
                        isReadonly = (method.Modifiers & SyntaxModifiers.Readonly) != 0;
                        checkFlags = TypeResolver.GetAccessibilityCheckFlags(method.Modifiers);
                        break;
                    case GetAccessorDeclarationSyntax getter when (getter.Modifiers & SyntaxModifiers.Static) != 0:
                        name = Unquote(getter.Name.Value);
                        isOptional = false;
                        isReadonly = !staticSetterNames.Contains(name);
                        checkFlags = TypeResolver.GetAccessibilityCheckFlags(getter.Modifiers);
                        break;
                    case SetAccessorDeclarationSyntax setter when (setter.Modifiers & SyntaxModifiers.Static) != 0:
                        name = Unquote(setter.Name.Value);
                        isOptional = false;
                        isReadonly = false;
                        checkFlags = TypeResolver.GetAccessibilityCheckFlags(setter.Modifiers);
                        break;
                    default:
                        continue;
                }

                if (!indexes.TryGetValue(name, out var index))
                {
                    index = slots.Count;
                    indexes[name] = index;
                    var slot = new ClassStaticMemberSlot();
                    slots.Add(slot);
                    slot.Shell = new TsProperty(
                        name,
                        new ClassStaticPropertyDeferredType(this, index),
                        isOptional,
                        isReadonly,
                        CheckFlags: checkFlags,
                        Declaration: member);
                }
                else
                {
                    slots[index].Shell = slots[index].Shell with
                    {
                        IsOptional = isOptional,
                        IsReadonly = isReadonly,
                        CheckFlags = checkFlags,
                        Declaration = member,
                    };
                }

                slots[index].Members.Add(member);
            }

            _slots = slots;
        }

        private void EnsureResolvedAll()
        {
            if (_resolvedAll || _resolvingAll)
            {
                return;
            }

            EnsureSlots();
            _resolvingAll = true;
            try
            {
                for (var i = 0; i < _slots!.Count; i++)
                {
                    _ = ResolveSlot(i);
                }

                _resolvedAll = true;
            }
            finally
            {
                _resolvingAll = false;
            }
        }

        private TsProperty GetSlotProperty(int index)
        {
            EnsureSlots();
            var slot = _slots![index];
            if (slot.Resolving)
            {
                return slot.Shell;
            }

            return slot.Resolved ?? slot.Shell;
        }

        internal TsType ResolveSlotType(int index)
        {
            EnsureSlots();
            var slot = _slots![index];
            if (slot.Resolving)
            {
                return MarkResolutionCycle(index);
            }

            if (slot.Resolved is not null)
            {
                return slot.Resolved.Type;
            }

            return ResolveSlot(index).Type;
        }

        private TsProperty ResolveSlot(int index)
        {
            EnsureSlots();
            var slot = _slots![index];
            if (slot.Resolved is not null)
            {
                return slot.Resolved;
            }

            if (slot.Resolving)
            {
                _ = MarkResolutionCycle(index);
                return slot.Shell;
            }

            slot.Resolving = true;
            (_activeSlots ??= []).Add(index);
            try
            {
                _environment ??= _checker._resolver.CreateTypeArgumentMap(_declaration.TypeParameters);
                var properties = new List<TsProperty>(1);
                foreach (var member in slot.Members)
                {
                    AddOrMergeStaticProperty(properties, ResolveClassStaticMember(member, _environment));
                }

                slot.Resolved = properties[0];
                MaterializeOwnStaticDependencies(slot.Resolved.Type);
                if (slot.HasCircularType)
                {
                    slot.Resolved = slot.Resolved with { Type = ResolveCircularPropertyType(slot) };
                }

                return slot.Resolved;
            }
            finally
            {
                _activeSlots.RemoveAt(_activeSlots.Count - 1);
                slot.Resolving = false;
            }
        }

        private TsType MarkResolutionCycle(int index)
        {
            if (_activeSlots is not null)
            {
                var cycleStart = _activeSlots.LastIndexOf(index);
                if (cycleStart >= 0)
                {
                    for (var i = cycleStart; i < _activeSlots.Count; i++)
                    {
                        _slots![_activeSlots[i]].HasCircularType = true;
                    }
                }
            }

            return PrimitiveType.Any;
        }

        private void MaterializeOwnStaticDependencies(TsType type, HashSet<TsType>? active = null, int depth = 0)
        {
            if (depth > 8)
            {
                return;
            }

            active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance);
            if (!active.Add(type))
            {
                return;
            }

            switch (type)
            {
                case ClassStaticPropertyDeferredType deferred when ReferenceEquals(deferred.Owner, this):
                    _ = TypeRelations.Materialize(deferred);
                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        MaterializeOwnStaticDependencies(member, active, depth + 1);
                    }

                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        MaterializeOwnStaticDependencies(member, active, depth + 1);
                    }

                    break;
                case ArrayType array:
                    MaterializeOwnStaticDependencies(array.ElementType, active, depth + 1);
                    break;
                case TupleType tuple:
                    foreach (var element in tuple.ElementTypes)
                    {
                        MaterializeOwnStaticDependencies(element, active, depth + 1);
                    }

                    break;
                case FunctionType function:
                    foreach (var parameter in function.Parameters)
                    {
                        MaterializeOwnStaticDependencies(parameter.Type, active, depth + 1);
                    }

                    MaterializeOwnStaticDependencies(function.ReturnType, active, depth + 1);
                    break;
                case ConstructorType constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        MaterializeOwnStaticDependencies(parameter.Type, active, depth + 1);
                    }

                    MaterializeOwnStaticDependencies(constructor.InstanceType, active, depth + 1);
                    break;
            }
        }

        private TsType ResolveCircularPropertyType(ClassStaticMemberSlot slot)
        {
            if (_checker.NoImplicitAny && !slot.CircularityReported)
            {
                foreach (var member in slot.Members)
                {
                    if (member is PropertyDeclarationSyntax { Type: null, Initializer: not null } property)
                    {
                        slot.CircularityReported = true;
                        _checker.Report(
                            property.Name.Span,
                            7022,
                            DiagnosticMessages.Format(7022, Unquote(property.Name.Value)));
                        break;
                    }
                }
            }

            return PrimitiveType.Any;
        }

        private TsProperty ResolveClassStaticMember(
            SyntaxNode member,
            IReadOnlyDictionary<string, TsType> environment)
        {
            // Mirrors the per-member type extraction in ResolveClassStaticProperties, while
            // this list owns caching and cycle handling so in-progress members stay visible.
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    TsType propertyType;
                    if (property.Type is not null)
                    {
                        propertyType = _checker._resolver.ResolveType(property.Type, environment);
                    }
                    else if (property.Initializer is not null)
                    {
                        propertyType = _checker.InferClassStaticInitializerType(property.Initializer, environment);
                    }
                    else
                    {
                        propertyType = _checker.TryInferStaticBlockPropertyType(_declaration, property, environment) ??
                            PrimitiveType.Any;
                    }

                    return new TsProperty(
                        Unquote(property.Name.Value),
                        propertyType,
                        property.IsOptional,
                        (property.Modifiers & SyntaxModifiers.Readonly) != 0,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(property.Modifiers),
                        Declaration: property);

                case MethodDeclarationSyntax method:
                    var methodEnvironment = _checker._resolver.CreateTypeArgumentMap(method.TypeParameters, environment);
                    var methodValueBindings = TypeResolver.CreateTypeQueryBindings();
                    var runtimeParameters = TypeResolver.GetRuntimeParameters(method.Parameters);
                    var parameters = new ParameterType[runtimeParameters.Count];
                    for (var i = 0; i < runtimeParameters.Count; i++)
                    {
                        parameters[i] = _checker._resolver.ResolveParameterWithTypeQueryBindings(
                            runtimeParameters[i],
                            methodEnvironment,
                            methodValueBindings,
                            reportUnusedRenames: method.Body is null);
                    }

                    TypePredicateInfo? methodPredicate = null;
                    TsType returnType;
                    if (method.ReturnType is TypePredicateSyntax typePredicate)
                    {
                        methodPredicate = TypePredicateInfo.FromSyntax(
                            typePredicate,
                            typePredicate.Type is null
                                ? null
                                : _checker._resolver.ResolveTypeWithTypeQueryBindings(
                                    typePredicate.Type,
                                    methodEnvironment,
                                    methodValueBindings));
                        returnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
                    }
                    else
                    {
                        returnType = method.ReturnType is null
                            ? PrimitiveType.Any
                            : _checker._resolver.ResolveTypeWithTypeQueryBindings(
                                method.ReturnType,
                                methodEnvironment,
                                methodValueBindings);
                    }

                    return new TsProperty(
                        Unquote(method.Name.Value),
                        new FunctionType(
                            parameters,
                            returnType,
                            typeParameters: TypeResolver.GetTypeParameters(methodEnvironment, method.TypeParameters),
                            typePredicate: methodPredicate),
                        method.IsOptional,
                        (method.Modifiers & SyntaxModifiers.Readonly) != 0,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(method.Modifiers),
                        Declaration: method);

                case GetAccessorDeclarationSyntax getter:
                    var getterName = Unquote(getter.Name.Value);
                    var hasStaticSetter = _declaration.Members
                        .OfType<SetAccessorDeclarationSyntax>()
                        .Any(setter =>
                            (setter.Modifiers & SyntaxModifiers.Static) != 0 &&
                            Unquote(setter.Name.Value) == getterName);
                    var getterType = getter.ReturnType is not null
                        ? _checker._resolver.ResolveType(getter.ReturnType, environment)
                        : getter.Body is { Statements.Count: 1 } getterBody &&
                          getterBody.Statements[0] is ReturnStatementSyntax { Expression: { } getterExpression }
                            ? _checker._resolver.InferSimpleExpressionReturnType(getterExpression, environment)
                            : PrimitiveType.Any;
                    return new TsProperty(
                        getterName,
                        getterType,
                        IsOptional: false,
                        IsReadonly: !hasStaticSetter,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(getter.Modifiers),
                        Declaration: getter);

                case SetAccessorDeclarationSyntax setter:
                    TsType setterType = PrimitiveType.Any;
                    if (setter.Parameters.Count > 0)
                    {
                        var setterBindings = TypeResolver.CreateTypeQueryBindings();
                        setterType = _checker._resolver.ResolveParameterWithTypeQueryBindings(
                            setter.Parameters[0],
                            environment,
                            setterBindings,
                            reportUnusedRenames: setter.Body is null).Type;
                    }

                    return new TsProperty(
                        Unquote(setter.Name.Value),
                        setterType,
                        IsOptional: false,
                        IsReadonly: false,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(setter.Modifiers),
                        Declaration: setter);

                default:
                    throw new InvalidOperationException($"Unexpected class static member: {member.GetType().Name}");
            }
        }

        private sealed class ClassStaticMemberSlot
        {
            internal List<SyntaxNode> Members { get; } = [];

            internal TsProperty Shell { get; set; } = null!;

            internal TsProperty? Resolved { get; set; }

            internal bool Resolving { get; set; }

            internal bool HasCircularType { get; set; }

            internal bool CircularityReported { get; set; }
        }

        private sealed class ClassStaticPropertyDeferredType : DeferredType
        {
            private readonly ClassStaticMemberProperties _owner;
            private readonly int _index;
            private bool _materializing;

            internal ClassStaticPropertyDeferredType(ClassStaticMemberProperties owner, int index)
            {
                _owner = owner;
                _index = index;
            }

            internal ClassStaticMemberProperties Owner => _owner;

            public override string DisplayName => _materializing
                ? PrimitiveType.Any.DisplayName
                : Materialize().DisplayName;

            public override bool IsAny => _materializing ? true : Materialize().IsAny;

            public override bool IsNever => _materializing ? false : Materialize().IsNever;

            public override bool IsObjectLike => _materializing ? false : Materialize().IsObjectLike;

            internal override TsType Materialize()
            {
                if (_materializing)
                {
                    return PrimitiveType.Any;
                }

                _materializing = true;
                try
                {
                    var resolved = _owner.ResolveSlotType(_index);
                    return ReferenceEquals(resolved, this) ? PrimitiveType.Any : resolved;
                }
                finally
                {
                    _materializing = false;
                }
            }

            internal override TsType Substitute(TypeRelations.TypeSubstituter substituter) =>
                substituter.Apply(Materialize());
        }
    }

    private bool IsBlockScopedUsedBeforeDeclaration(ValueSymbol symbol, TextSpan useSpan)
    {
        if (symbol.DeclarationKind is not (
                SyntaxKind.LetKeyword or
                SyntaxKind.ConstKeyword or
                SyntaxKind.UsingKeyword or
                SyntaxKind.ClassKeyword) ||
            symbol.Span.Start <= useSpan.Start ||
            !_lexicalDeclarationScopes.TryGetValue(symbol, out var declarationScope))
        {
            return false;
        }

        foreach (var scope in _localScopes)
        {
            if (ReferenceEquals(scope, declarationScope))
            {
                return true;
            }

            if (_functionBodyValueScopes.Contains(scope))
            {
                return false;
            }
        }

        return false;
    }

    private void ReportRestrictedLexicalBindingNames(VariableDeclarationListSyntax list)
    {
        if (list.DeclarationKind is not (
                SyntaxKind.LetKeyword or
                SyntaxKind.ConstKeyword or
                SyntaxKind.UsingKeyword))
        {
            return;
        }

        var reportStrictModeReserved = list.DeclarationKind is SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword;
        var isUsing = list.DeclarationKind == SyntaxKind.UsingKeyword;
        var usingDeclarationName = list.IsAwaitUsing ? "await using" : "using";
        foreach (var declaration in list.Declarations)
        {
            if (isUsing && declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
            {
                Report(
                    declaration.Span,
                    1492,
                    DiagnosticMessages.Format(1492, usingDeclarationName));
                continue;
            }

            ReportRestrictedLexicalBindingName(declaration.Name, reportStrictModeReserved);
        }
    }

    private void ReportRestrictedLexicalBindingName(NameSyntax name, bool reportStrictModeReserved)
    {
        if (name is ObjectBindingPatternSyntax objectPattern)
        {
            foreach (var element in objectPattern.Elements)
            {
                ReportRestrictedLexicalBindingName(element.Name, reportStrictModeReserved);
            }

            return;
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            foreach (var element in arrayPattern.Elements)
            {
                if (IsOmittedArrayBindingElement(element))
                {
                    continue;
                }

                ReportRestrictedLexicalBindingName(element.Name, reportStrictModeReserved);
            }

            return;
        }

        if (name is IdentifierNameSyntax { Value: "let" } identifier &&
            _reportedRestrictedLexicalNames.Add(identifier.Span.Start))
        {
            if (reportStrictModeReserved)
            {
                Report(identifier.Span, 1212, DiagnosticMessages.Format(1212, "let"));
            }

            Report(identifier.Span, 2480, DiagnosticMessages.Format(2480));
        }
    }

    private bool ValidateReferenceExpression(ExpressionSyntax expression, int invalidCode, int optionalCode)
    {
        // Provenance: internal/checker/checker.go checkReferenceExpression. References are
        // identifiers, element/property accesses, and their parenthesized/asserted forms.
        // Optional-chain accesses are rejected with the dedicated optional message.
        var reportSpan = expression.Span;
        var target = expression;
        while (true)
        {
            target = target switch
            {
                ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                AsExpressionSyntax assertion when assertion.Kind == SyntaxKind.AsExpression => assertion.Expression,
                TypeAssertionExpressionSyntax assertion => assertion.Expression,
                NonNullExpressionSyntax nonNull => nonNull.Expression,
                _ => target,
            };
            if (ReferenceEquals(target, expression))
            {
                break;
            }

            expression = target;
        }

        if (target is not IdentifierExpressionSyntax and
            not PropertyAccessExpressionSyntax and
            not ElementAccessExpressionSyntax)
        {
            Report(reportSpan, invalidCode, DiagnosticMessages.Format(invalidCode));
            return false;
        }

        if (IsOptionalChainParticipant(target))
        {
            Report(reportSpan, optionalCode, DiagnosticMessages.Format(optionalCode));
            return false;
        }

        return true;
    }

    private TsType CheckPrefixUnaryOrChain(PrefixUnaryExpressionSyntax expression, TsType? contextualType = null)
    {
        if (!IsSimplePrefixUnaryOperator(expression.OperatorToken))
        {
            return CheckPrefixUnary(expression, contextualType);
        }

        var operators = new List<PrefixUnaryExpressionSyntax>();
        ExpressionSyntax current = expression;
        while (current is PrefixUnaryExpressionSyntax prefix &&
               IsSimplePrefixUnaryOperator(prefix.OperatorToken))
        {
            operators.Add(prefix);
            current = prefix.Operand;
        }

        var operand = current is PrefixUnaryExpressionSyntax inner
            ? CheckPrefixUnary(inner)
            : CheckExpression(current);
        var operandExpression = current;
        for (var i = operators.Count - 1; i >= 0; i--)
        {
            var prefix = operators[i];
            if (prefix.OperatorToken == SyntaxKind.ExclamationToken)
            {
                ReportVoidTruthiness(operand, prefix.Operand);
            }
            else if (prefix.OperatorToken is SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken)
            {
                operand = CheckUnknownTypeWithReporter(operandExpression, operand);
                if (prefix.OperatorToken == SyntaxKind.PlusToken)
                {
                    ReportUnaryPlusBigIntIfNeeded(operandExpression, operand);
                }
            }

            if (prefix.OperatorToken == SyntaxKind.TypeOfKeyword &&
                ReferenceEquals(prefix, _capturedTypeofSwitchExpression))
            {
                _capturedTypeofSwitchExpression = null;
                _capturedTypeofSwitchOperandType = operand;
            }

            operand = ApplySimplePrefixUnary(prefix.OperatorToken, operand);
            operandExpression = prefix;
        }

        return operand;
    }

    private static bool IsSimplePrefixUnaryOperator(SyntaxKind kind) =>
        kind is SyntaxKind.ExclamationToken or
            SyntaxKind.PlusToken or
            SyntaxKind.MinusToken or
            SyntaxKind.TildeToken or
            SyntaxKind.TypeOfKeyword or
            SyntaxKind.VoidKeyword;

    private static TsType ApplySimplePrefixUnary(SyntaxKind operatorToken, TsType operand)
    {
        if (operatorToken is SyntaxKind.MinusToken or SyntaxKind.TildeToken &&
            MaybeTypeOfKind(operand, TypeFlags.BigIntLike))
        {
            return MaybeTypeOfKind(operand, TypeFlags.NumberLike)
                ? NumberOrBigIntType
                : PrimitiveType.BigInt;
        }

        return operatorToken switch
        {
            SyntaxKind.ExclamationToken => PrimitiveType.Boolean,
            SyntaxKind.TypeOfKeyword => TypeResolver.TypeOfType,
            SyntaxKind.VoidKeyword => PrimitiveType.Undefined,
            SyntaxKind.MinusToken when TypeRelations.Materialize(operand) is
                LiteralType { BaseType.DisplayName: "number", Value: var numericValue } =>
                new LiteralType(
                    new ExpressionSyntaxValue(numericValue.StartsWith('-') ? numericValue[1..] : "-" + numericValue),
                    PrimitiveType.Number,
                    isFresh: true),
            _ => PrimitiveType.Number,
        };
    }
}
