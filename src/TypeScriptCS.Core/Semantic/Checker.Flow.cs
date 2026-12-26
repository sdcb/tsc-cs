using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;
using System.Runtime.CompilerServices;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private const char FlowPathSeparator = '\u001F';
    private const char FlowPathPropertyEscape = '\u001E';
    private const string OptionalFlowPathProperty = "$optional";

    private enum InPropertyPresence
    {
        Unknown,
        Possible,
        Required,
    }

    private readonly Dictionary<EnumSymbol, Dictionary<string, double>> _flowEnumNumericValueCache =
        new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<TsType, ValueSymbol> _flowThisSymbols = new(ReferenceEqualityComparer.Instance);

    private readonly Stack<ExpressionSyntax> _pendingThisTypePredicateCallCallees = new();

    private CallExpressionSyntax? _currentExpressionStatementCall;

    private readonly ValueSymbol _optionalFlowSymbol = new("$optional", default)
    {
        Type = PrimitiveType.Any,
        IsTypeResolved = true,
    };

    private sealed class DestructuredBindingGroup(TsType sourceType)
    {
        public TsType SourceType { get; } = sourceType;

        public ValueSymbol? SourceSymbol { get; set; }

        public string? SourcePropertyPath { get; set; }

        public List<DestructuredBindingAlias> Aliases { get; } = [];
    }

    private sealed class DestructuredBindingAlias(
        DestructuredBindingGroup group,
        ValueSymbol symbol,
        string propertyPath,
        bool isConst)
    {
        public DestructuredBindingGroup Group { get; } = group;

        public ValueSymbol Symbol { get; } = symbol;

        public string PropertyPath { get; } = propertyPath;

        public bool IsConst { get; } = isConst;
    }

    private readonly Dictionary<ValueSymbol, DestructuredBindingAlias> _destructuredBindingAliases = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, ExpressionSyntax> _narrowingConditionAliases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _resolvingAliasRootSymbols = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _activeNarrowingConditionAliases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _activeDiscriminantAliasPropagation = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, List<FlowAssignmentSite>> _flowAssignmentSitesBySymbol = new(ReferenceEqualityComparer.Instance);
    private Dictionary<VariableDeclarationSyntax, SyntaxKind>? _flowVariableDeclarationKinds;
    private readonly Dictionary<ValueSymbol, string> _flowElementKeyTokens = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, ValueSymbol> _flowElementKeySymbols = new(StringComparer.Ordinal);
    private int _nextFlowElementKeyToken;

    // Arrow checks allocate their own FlowState; this thread-local bridge lets the
    // constructor seed it with the enclosing checker's already-narrowed const bindings.
    [ThreadStatic]
    private static Checker? t_activeFlowChecker;

    private long _flowMutationEpoch;
    private long _lastNarrowStateEpoch = -1;
    private ExpressionSyntax? _lastNarrowCondition;
    private bool _lastNarrowWhenTrue;
    private FlowState? _lastNarrowInput;
    private PendingFalseBranch? _pendingFalseBranch;
    private int _withinReportedUnreachableCodeDepth;

    // CheckForStatement checks its incrementor once per normal/continue state. TypeScript
    // merges those paths at the loop's continue target, so the first enumeration of the
    // loop body's Normals/Continues pair after the for-level FlowResult is created collapses
    // both lists into one merged state. Only the immediately following enumeration window
    // (between the for FlowResult constructor and its incrementor loop) is intercepted.
    [ThreadStatic]
    private static FlowResult? t_pendingForIncrementorFlowResult;

    [ThreadStatic]
    private static FlowResult? t_lastConstructedFlowResult;

    // Track which conditional branch owns a state so a while header's final merge can
    // discard normal backedge states instead of letting them widen the exit state.
    private readonly record struct ConditionOrigin(ExpressionSyntax Condition, bool WhenTrue);

    private readonly record struct PendingFalseBranch(ExpressionSyntax Condition, FlowState State, bool IsConsecutivePair);

    private enum FlowJumpKind
    {
        None,
        Break,
        Continue,
    }

    private sealed class FlowState
    {
        public Dictionary<ValueSymbol, bool> Assigned { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<ValueSymbol>? OuterVariables { get; set; }

        public Dictionary<ValueSymbol, TsType> Narrowed { get; } = new(ReferenceEqualityComparer.Instance);

        public FlowPathMap Paths { get; } = new();

        public HashSet<FlowPath> UnionFilteredPaths { get; } = [];

        public List<ConditionOrigin> Conditions { get; } = [];

        public FlowJumpKind JumpKind { get; set; }

        public string? JumpLabel { get; set; }

        public Checker? Owner { get; set; }

        public bool IsUnreachable { get; set; }

        public bool PreserveLabelReferencesWhenUnreachable { get; set; }

        public FlowState([CallerMemberName] string? caller = null)
        {
            if (caller == nameof(InitializeTopLevelFlow))
            {
                t_activeFlowChecker = null;
                return;
            }

        }

        public FlowState Clone()
        {
            var clone = new FlowState
            {
                IsUnreachable = IsUnreachable,
                PreserveLabelReferencesWhenUnreachable = PreserveLabelReferencesWhenUnreachable,
                JumpKind = JumpKind,
                JumpLabel = JumpLabel,
                Owner = Owner,
                OuterVariables = OuterVariables,
            };
            foreach (var pair in Assigned)
            {
                clone.Assigned[pair.Key] = pair.Value;
            }

            foreach (var pair in Narrowed)
            {
                clone.Narrowed[pair.Key] = pair.Value;
            }

            clone.Paths.CopyFrom(Paths, static path => path.Property != OptionalFlowPathProperty);

            foreach (var path in UnionFilteredPaths)
            {
                if (path.Property != OptionalFlowPathProperty)
                {
                    clone.UnionFilteredPaths.Add(path);
                }
            }

            clone.Conditions.AddRange(Conditions);
            Owner?.OnFlowStateCloned();

            return clone;
        }
    }

    private readonly record struct FlowPath(ValueSymbol Root, string? Property);

    // Tracks whether a property path's current flow type came from an assignment
    // (a mutation of the path) rather than from narrowing produced by a condition.
    // Assignment writes reach this map through the indexer; condition narrowing
    // writes go through SetNarrowed so they remain eligible for accumulated
    // discriminant narrowing.
    private sealed class FlowPathMap : IEnumerable<KeyValuePair<FlowPath, TsType>>
    {
        private readonly Dictionary<FlowPath, TsType> _entries = new();
        private readonly HashSet<FlowPath> _assignedPaths = [];

        public int Count => _entries.Count;

        public Dictionary<FlowPath, TsType>.KeyCollection Keys => _entries.Keys;

        public Dictionary<FlowPath, TsType>.ValueCollection Values => _entries.Values;

        public TsType this[FlowPath path]
        {
            get => _entries[path];
            set
            {
                _entries[path] = value;
                _assignedPaths.Add(path);
            }
        }

        public void SetNarrowed(FlowPath path, TsType type)
        {
            _entries[path] = type;
            _assignedPaths.Remove(path);
        }

        public void SetWithOrigin(FlowPath path, TsType type, bool assigned)
        {
            _entries[path] = type;
            if (assigned)
            {
                _assignedPaths.Add(path);
            }
            else
            {
                _assignedPaths.Remove(path);
            }
        }

        public bool IsAssigned(FlowPath path) => _assignedPaths.Contains(path);

        public void MarkAssigned(FlowPath path)
        {
            if (_entries.ContainsKey(path))
            {
                _assignedPaths.Add(path);
            }
        }

        public bool TryGetValue(FlowPath path, out TsType type) => _entries.TryGetValue(path, out type!);

        public bool ContainsKey(FlowPath path) => _entries.ContainsKey(path);

        public bool Remove(FlowPath path)
        {
            _assignedPaths.Remove(path);
            return _entries.Remove(path);
        }

        public void Clear()
        {
            _entries.Clear();
            _assignedPaths.Clear();
        }

        public void CopyFrom(FlowPathMap source, Func<FlowPath, bool>? include = null)
        {
            _entries.Clear();
            _assignedPaths.Clear();
            foreach (var pair in source._entries)
            {
                if (include is not null && !include(pair.Key))
                {
                    continue;
                }

                _entries[pair.Key] = pair.Value;
                if (source._assignedPaths.Contains(pair.Key))
                {
                    _assignedPaths.Add(pair.Key);
                }
            }
        }

        public Dictionary<FlowPath, TsType>.Enumerator GetEnumerator() => _entries.GetEnumerator();

        IEnumerator<KeyValuePair<FlowPath, TsType>> IEnumerable<KeyValuePair<FlowPath, TsType>>.GetEnumerator() =>
            _entries.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            _entries.GetEnumerator();
    }

    private sealed record FlowAssignmentSite(
        TextSpan Span,
        ExpressionSyntax? Right,
        SyntaxKind Operator,
        bool InNestedFunction);

    private sealed record RawFlowAssignmentSite(
        TextSpan Span,
        ExpressionSyntax? Right,
        SyntaxKind Operator,
        SyntaxNode? Container);

    /// <summary>
    /// Preserves the widened right-hand type written to an <c>any</c>-typed target so
    /// <see cref="SetFlowType"/> can evolve bindings declared without a type (<c>let x;</c>),
    /// while explicit <c>any</c> bindings and property-path writes keep materializing to
    /// <c>any</c>. Mirrors autoType assignment evolution in pinned typescript-go
    /// internal/checker/flow.go getTypeAtFlowAssignment.
    /// </summary>
    private sealed class AnyTargetAssignmentValue(TsType source) : DeferredType
    {
        public TsType Source { get; } = source;

        public override string DisplayName => PrimitiveType.Any.DisplayName;

        internal override TsType Materialize() => PrimitiveType.Any;

        internal override TsType Substitute(TypeRelations.TypeSubstituter substituter) => this;
    }

    /// <summary>
    /// Tracks the element types accumulated by an empty-array binding before they escape
    /// flow analysis. Mirrors evolving array types in pinned typescript-go
    /// internal/checker/flow.go getEvolvingArrayType / finalizeEvolvingArrayType:
    /// an untouched array finalizes to the existing <c>any[]</c> fallback, while pushed
    /// elements form a manifest array type once the binding is read normally.
    /// </summary>
    private sealed class EvolvingArrayFlowType(TsType elementType) : DeferredType
    {
        public TsType ElementType { get; } = elementType;

        private TsType? _finalArrayType;

        public override string DisplayName => Materialize().DisplayName;

        internal override TsType Materialize() =>
            _finalArrayType ??= CreateFinalEvolvingArrayType(ElementType);

        internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
        {
            var elementType = substituter.Apply(ElementType);
            return ReferenceEquals(elementType, ElementType)
                ? this
                : new EvolvingArrayFlowType(elementType);
        }
    }

    private static EvolvingArrayFlowType CreateEvolvingArrayFlowType(TsType elementType) =>
        new(elementType);

    private static TsType CreateFinalEvolvingArrayType(TsType rawElementType)
    {
        var elementType = TypeRelations.Materialize(rawElementType);
        if (elementType.IsNever)
        {
            return new ArrayType(PrimitiveType.Any);
        }

        if (elementType is UnionType union)
        {
            elementType = new UnionType((IEnumerable<TsType>)union.Types);
        }

        return new ArrayType(elementType);
    }

    private static TsType CombineEvolvingArrayElements(TsType rawLeft, TsType rawRight)
    {
        var left = TypeRelations.Materialize(rawLeft);
        var right = TypeRelations.Materialize(rawRight);
        if (left.IsNever)
        {
            return right;
        }

        if (right.IsNever || FlowTypesMatch(left, right))
        {
            return left;
        }

        var union = UnionType.CreateFromResolvedTypes([left, right]);
        return union.Types.Count == 1 ? union.Types[0] : union;
    }

    private void AddEvolvingArrayElement(
        FlowState state,
        ValueSymbol symbol,
        TsType rawNewElementType)
    {
        if (!state.Narrowed.TryGetValue(symbol, out var existingFlowType) ||
            existingFlowType is not EvolvingArrayFlowType evolving)
        {
            return;
        }

        var newElementType = TypeRelations.Materialize(rawNewElementType);
        if (newElementType is ErrorType || newElementType.IsNever)
        {
            return;
        }

        // Evolving arrays record widened, context-free element types. Subtype reduction
        // is deferred until the array is finalized into a manifest array type.
        newElementType = WidenType(newElementType);
        var combinedElementType = CombineEvolvingArrayElements(evolving.ElementType, newElementType);
        if (FlowTypesMatch(combinedElementType, evolving.ElementType))
        {
            return;
        }

        SetFlowType(state, symbol, CreateEvolvingArrayFlowType(combinedElementType));
    }

    private bool TryGetIdentifierSymbol(ExpressionSyntax expression, out ValueSymbol symbol)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out symbol))
        {
            return true;
        }

        symbol = null!;
        return false;
    }

    private bool IsCurrentEvolvingArraySymbol(ValueSymbol symbol) =>
        _flow.Narrowed.TryGetValue(symbol, out var flowType) && flowType is EvolvingArrayFlowType;

    private TsType CheckExpressionWithEvolvingArrayOperationTarget(
        ExpressionSyntax expression,
        ValueSymbol symbol)
    {
        var previous = _evolvingArrayOperationTargetSymbol;
        _evolvingArrayOperationTargetSymbol = symbol;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _evolvingArrayOperationTargetSymbol = previous;
        }
    }

    private TsType CheckCallCallee(ExpressionSyntax expression)
    {
        if (expression is PropertyAccessExpressionSyntax access &&
            access.Name.Value is "push" or "unshift" &&
            TryGetIdentifierSymbol(access.Expression, out var symbol) &&
            IsCurrentEvolvingArraySymbol(symbol))
        {
            return CheckExpressionWithEvolvingArrayOperationTarget(expression, symbol);
        }

        var callee = CheckExpression(expression);
        if (HasThisTypePredicateSignature(callee))
        {
            _pendingThisTypePredicateCallCallees.Push(expression);
        }

        return callee;
    }

    private static bool HasThisTypePredicateSignature(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        return TypeRelations.Materialize(rawType) switch
        {
            FunctionType direct => direct.TypePredicate?.Kind is TypePredicateKind.This or TypePredicateKind.AssertsThis,
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures.Any(signature =>
                HasThisTypePredicateSignature(signature, depth + 1)),
            UnionType union => union.Types.Any(member => HasThisTypePredicateSignature(member, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member =>
                HasThisTypePredicateSignature(member, depth + 1)),
            _ => false,
        };
    }

    private void RecordEvolvingArrayCallMutation(CallExpressionSyntax call, TsType[] argumentTypes)
    {
        if (call.Expression is not PropertyAccessExpressionSyntax access ||
            access.Name.Value is not ("push" or "unshift") ||
            !TryGetIdentifierSymbol(access.Expression, out var symbol) ||
            !_flow.Narrowed.TryGetValue(symbol, out var flowType) ||
            flowType is not EvolvingArrayFlowType)
        {
            return;
        }

        foreach (var argumentType in argumentTypes)
        {
            AddEvolvingArrayElement(_flow, symbol, argumentType);
        }
    }

    private void AddEvolvingArrayElementFromAssignment(ExpressionSyntax left, TsType rightType)
    {
        while (left is ParenthesizedExpressionSyntax parenthesized)
        {
            left = parenthesized.Expression;
        }

        if (left is not ElementAccessExpressionSyntax element ||
            !IsNumericLikeEvolvingArrayIndexExpression(element.ArgumentExpression) ||
            !TryGetIdentifierSymbol(element.Expression, out var symbol) ||
            !_flow.Narrowed.TryGetValue(symbol, out var flowType) ||
            flowType is not EvolvingArrayFlowType)
        {
            return;
        }

        AddEvolvingArrayElement(_flow, symbol, rightType);
    }

    private bool IsNumericLikeEvolvingArrayIndexExpression(ExpressionSyntax expression, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return literal.Kind == SyntaxKind.NumericLiteralExpression;
            case PrefixUnaryExpressionSyntax prefix when
                prefix.OperatorToken is SyntaxKind.PlusToken or SyntaxKind.MinusToken:
                return IsNumericLikeEvolvingArrayIndexExpression(prefix.Operand, depth + 1);
            case PropertyAccessExpressionSyntax { Name.Value: "length" }:
                return true;
            case IdentifierExpressionSyntax identifier:
                if (identifier.Value == "undefined")
                {
                    return true;
                }

                if (!TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
                {
                    return false;
                }

                return IsNumberLikeEvolvingArrayIndexType(GetFlowType(symbol));
            case BinaryExpressionSyntax binary when IsArithmeticBinaryOperator(binary.OperatorToken):
                return true;
            case BinaryExpressionSyntax { OperatorToken: SyntaxKind.PlusToken } binary:
                return IsNumericLikeEvolvingArrayIndexExpression(binary.Left, depth + 1) &&
                    IsNumericLikeEvolvingArrayIndexExpression(binary.Right, depth + 1);
            default:
                return false;
        }
    }

    private static bool IsNumberLikeEvolvingArrayIndexType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny)
        {
            return true;
        }

        return type switch
        {
            PrimitiveType { DisplayName: "number" or "undefined" } => true,
            LiteralType { BaseType.DisplayName: "number" } => true,
            EnumType { IsNumeric: true } => true,
            UnionType union => union.Types.Any(IsNumberLikeEvolvingArrayIndexType),
            TypeParameterType { Constraint: { } constraint } =>
                IsNumberLikeEvolvingArrayIndexType(constraint),
            _ => false,
        };
    }

    private enum FlowStateListKind
    {
        Normals,
        Breaks,
        Continues,
        Terminating,
    }

    private enum FlowOwnerKind
    {
        Other,
        While,
        Do,
        For,
    }

    private sealed class FlowStateList(FlowResult owner, FlowStateListKind kind) : IReadOnlyList<FlowState>
    {
        public FlowStateListKind Kind { get; } = kind;

        private readonly List<FlowState> _states = [];

        public IReadOnlyList<FlowState> RawStates => _states;

        public int Count => _states.Count;

        public FlowState this[int index] => _states[index];

        public IEnumerator<FlowState> GetEnumerator()
        {
            if (TryGetForIncrementorStates(out var merged))
            {
                return merged.GetEnumerator();
            }

            return _states.GetEnumerator();
        }

        private bool TryGetForIncrementorStates(out List<FlowState> merged)
        {
            merged = null!;
            if (Kind is not (FlowStateListKind.Normals or FlowStateListKind.Continues))
            {
                return false;
            }

            if (owner.ForIncrementorMergeConsumed)
            {
                // The companion list was already collapsed into the merged state below.
                merged = [];
                return true;
            }

            var pending = t_pendingForIncrementorFlowResult;
            if (pending is null ||
                !ReferenceEquals(pending, t_lastConstructedFlowResult) ||
                ReferenceEquals(owner, pending))
            {
                return false;
            }

            var checker = FirstStateOwner(pending) ?? FirstStateOwner(owner);
            if (checker is null)
            {
                return false;
            }

            t_pendingForIncrementorFlowResult = null;
            owner.ForIncrementorMergeConsumed = true;
            merged = checker.MergeForIncrementorStates(owner);
            return true;
        }

        private static Checker? FirstStateOwner(FlowResult result)
        {
            foreach (var state in result.Normals.RawStates)
            {
                if (state.Owner is not null)
                {
                    return state.Owner;
                }
            }

            foreach (var state in result.Continues.RawStates)
            {
                if (state.Owner is not null)
                {
                    return state.Owner;
                }
            }

            return null;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(FlowState state)
        {
            if (ShouldIgnoreBackedge(state))
            {
                return;
            }

            _states.Add(state);
        }

        public void AddLoopExit(FlowState state) => _states.Add(state);

        public void AddRange(IEnumerable<FlowState> states)
        {
            if (Kind == FlowStateListKind.Normals && states is FlowStateList source)
            {
                if (owner.OwnerKind == FlowOwnerKind.While && source.Kind == FlowStateListKind.Normals)
                {
                    // A completed iteration is a loop backedge, never a normal exit.
                    return;
                }

                if (owner.IsLoopOwner && source.Kind == FlowStateListKind.Breaks)
                {
                    // Break states are explicit exits from the enclosing loop.
                    foreach (var state in source)
                    {
                        _states.Add(state);
                    }

                    return;
                }
            }

            foreach (var state in states)
            {
                Add(state);
            }
        }

        public void Clear() => _states.Clear();

        private bool ShouldIgnoreBackedge(FlowState state)
        {
            if (Kind != FlowStateListKind.Normals)
            {
                return false;
            }

            return owner.IsLoopOwner && !IsPendingFalseBranchExit(state);
        }

        private static bool IsPendingFalseBranchExit(FlowState state) =>
            t_activeFlowChecker?._pendingFalseBranch is { } pending &&
            ReferenceEquals(pending.State, state);
    }

    private sealed class FlowResult
    {
        public FlowOwnerKind OwnerKind { get; }

        public bool IsLoopOwner => OwnerKind is FlowOwnerKind.While or FlowOwnerKind.Do or FlowOwnerKind.For;

        public bool ForIncrementorMergeConsumed { get; set; }

        public FlowStateList Normals { get; }

        public FlowStateList Breaks { get; }

        public FlowStateList Continues { get; }

        public FlowStateList Terminating { get; }

        public FlowResult([CallerMemberName] string? ownerName = null)
        {
            OwnerKind = ownerName switch
            {
                nameof(CheckWhileStatement) => FlowOwnerKind.While,
                nameof(CheckDoStatement) => FlowOwnerKind.Do,
                nameof(CheckForStatement) => FlowOwnerKind.For,
                _ => FlowOwnerKind.Other,
            };
            t_lastConstructedFlowResult = this;
            t_pendingForIncrementorFlowResult = OwnerKind == FlowOwnerKind.For ? this : null;
            Normals = new FlowStateList(this, FlowStateListKind.Normals);
            Breaks = new FlowStateList(this, FlowStateListKind.Breaks);
            Continues = new FlowStateList(this, FlowStateListKind.Continues);
            Terminating = new FlowStateList(this, FlowStateListKind.Terminating);
        }

        public static FlowResult FallThrough(FlowState state) => new() { Normals = { state } };

        public static FlowResult Terminate(FlowState state) => new() { Terminating = { state } };

        public void AddBranches(FlowResult other)
        {
            Normals.AddRange(other.Normals);
            Breaks.AddRange(other.Breaks);
            Continues.AddRange(other.Continues);
            Terminating.AddRange(other.Terminating);
        }
    }

    private void ActivateFlowChecker()
    {
        t_activeFlowChecker = this;
    }

    private void OnFlowStateCloned()
    {
        ActivateFlowChecker();
        _flowMutationEpoch++;
    }

    private void CopyCapturedArrowFlow(TextSpan closureSpan, FlowState target)
    {
        ActivateFlowChecker();
        var outerVariables = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        var skipArrowScope = true;
        foreach (var scope in _localScopes)
        {
            if (skipArrowScope)
            {
                skipArrowScope = false;
                continue;
            }

            foreach (var symbol in scope.Values)
            {
                outerVariables.Add(symbol);
            }
        }

        foreach (var symbol in _values.Values)
        {
            outerVariables.Add(symbol);
        }

        target.OuterVariables = outerVariables;

        foreach (var pair in _flow.Narrowed)
        {
            if (pair.Key.IsEvolvingAny)
            {
                if (_localScopes.Count > 0 &&
                    !_localScopes.Peek().ContainsKey(pair.Key.Name) &&
                    CanCaptureEvolvingAnyFlow(pair.Key, pair.Value))
                {
                    var capturedSymbol = new ValueSymbol(pair.Key.Name, pair.Key.Span)
                    {
                        Type = pair.Value,
                        IsTypeResolved = true,
                        IsConst = true,
                    };
                    _localScopes.Peek()[pair.Key.Name] = capturedSymbol;
                    target.Narrowed[capturedSymbol] = pair.Value;
                    target.Assigned[capturedSymbol] = true;
                }

                continue;
            }

            if (pair.Key.IsConst && pair.Key.VariableDeclaration is not null ||
                IsCapturedMutableLocalSymbol(pair.Key) &&
                CanCaptureMutableLocalNarrowing(pair.Key, closureSpan))
            {
                target.Narrowed[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in _flow.Paths)
        {
            if (pair.Key.Root.IsConst && pair.Key.Property != OptionalFlowPathProperty)
            {
                target.Paths.SetWithOrigin(pair.Key, pair.Value, _flow.Paths.IsAssigned(pair.Key));
            }
        }

        foreach (var path in _flow.UnionFilteredPaths)
        {
            if (path.Root.IsConst && path.Property != OptionalFlowPathProperty)
            {
                target.UnionFilteredPaths.Add(path);
            }
        }
    }

    private bool IsCapturedMutableLocalSymbol(ValueSymbol symbol)
    {
        if (symbol.IsConst || symbol.VariableDeclaration is not { } declaration)
        {
            return false;
        }

        if (symbol.DeclarationKind == SyntaxKind.VarKeyword ||
            GetVariableDeclarationKind(declaration) == SyntaxKind.VarKeyword ||
            (symbol.Modifiers & SyntaxModifiers.Export) != 0)
        {
            return false;
        }

        return !(_values.TryGetValue(symbol.Name, out var topLevel) &&
            ReferenceEquals(topLevel, symbol) &&
            !_sourceFile.IsExternalModule);
    }

    private bool CanCaptureEvolvingAnyFlow(ValueSymbol symbol, TsType narrowedType)
    {
        var sites = GetFlowAssignmentSites(symbol);
        if (sites.Count == 0 || sites.Any(static site => site.InNestedFunction))
        {
            return false;
        }

        var typedSites = new List<(int Start, TsType Type)>();
        foreach (var site in sites)
        {
            if (site.Right is null ||
                !TryInferLiteralAssignmentType(site.Right, out var assignedType))
            {
                return false;
            }

            typedSites.Add((site.Span.Start, assignedType));
        }

        var lastSite = typedSites.OrderByDescending(static site => site.Start).First();
        if (!MatchesWidenedAssignmentType(narrowedType, lastSite.Type))
        {
            return false;
        }

        return typedSites.Count(site => MatchesWidenedAssignmentType(narrowedType, site.Type)) == 1;
    }

    private static bool TryInferLiteralAssignmentType(ExpressionSyntax expression, out TsType type)
    {
        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                switch (literal.Kind)
                {
                    case SyntaxKind.StringLiteralExpression:
                    case SyntaxKind.NoSubstitutionTemplateLiteral:
                        type = PrimitiveType.String;
                        return true;
                    case SyntaxKind.NumericLiteralExpression:
                        type = PrimitiveType.Number;
                        return true;
                    case SyntaxKind.TrueLiteralExpression:
                    case SyntaxKind.FalseLiteralExpression:
                        type = PrimitiveType.Boolean;
                        return true;
                    case SyntaxKind.BigIntLiteralExpression:
                        type = PrimitiveType.BigInt;
                        return true;
                    case SyntaxKind.NullLiteralExpression:
                        type = PrimitiveType.Null;
                        return true;
                    default:
                        type = PrimitiveType.Any;
                        return false;
                }

            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken is SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken &&
                    UnwrapParentheses(prefix.Operand) is LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression })
                {
                    type = PrimitiveType.Number;
                    return true;
                }

                if (prefix.OperatorToken == SyntaxKind.ExclamationToken)
                {
                    type = PrimitiveType.Boolean;
                    return true;
                }

                break;
            case IdentifierExpressionSyntax { Value: "undefined" }:
                type = PrimitiveType.Undefined;
                return true;
            case IdentifierExpressionSyntax { Value: "null" }:
                type = PrimitiveType.Null;
                return true;
        }

        type = PrimitiveType.Any;
        return false;
    }

    private static bool MatchesWidenedAssignmentType(TsType rawActual, TsType rawAssigned)
    {
        var actual = TypeRelations.Materialize(rawActual);
        if (actual is LiteralType literal)
        {
            actual = literal.BaseType;
        }

        var assigned = TypeRelations.Materialize(rawAssigned);
        return actual is PrimitiveType actualPrimitive &&
            assigned is PrimitiveType assignedPrimitive &&
            actualPrimitive.DisplayName == assignedPrimitive.DisplayName ||
            FlowTypesMatch(actual, assigned);
    }

    private static bool HasConditionOrigin(FlowState? state, ExpressionSyntax condition, bool whenTrue)
    {
        if (state is null)
        {
            return false;
        }

        foreach (var origin in state.Conditions)
        {
            if (origin.WhenTrue == whenTrue && ReferenceEquals(origin.Condition, condition))
            {
                return true;
            }
        }

        return false;
    }

    private static void RemoveConditionOrigins(FlowState state, ExpressionSyntax condition)
    {
        state.Conditions.RemoveAll(origin => ReferenceEquals(origin.Condition, condition));
    }

    private static bool IsWhileCondition(ExpressionSyntax condition)
    {
        // The condition AST has no parent link; verify the immediately preceding header
        // token (`while (...)`) so ordinary if/conditional exits keep normal branch merging.
        var bytes = condition.Source.Bytes;
        var index = SkipTriviaBackward(bytes, condition.Span.Start);
        if (index <= 0 || bytes[index - 1] != (byte)'(')
        {
            return false;
        }

        index = SkipTriviaBackward(bytes, index - 1);
        const int keywordLength = 5;
        if (index < keywordLength ||
            bytes[index - keywordLength] != (byte)'w' ||
            bytes[index - keywordLength + 1] != (byte)'h' ||
            bytes[index - keywordLength + 2] != (byte)'i' ||
            bytes[index - keywordLength + 3] != (byte)'l' ||
            bytes[index - keywordLength + 4] != (byte)'e')
        {
            return false;
        }

        if (index != keywordLength && IsIdentifierPart(bytes[index - keywordLength - 1]))
        {
            return false;
        }

        var suffixIndex = SkipTriviaForward(bytes, condition.Span.End);
        return suffixIndex < bytes.Length && bytes[suffixIndex] == (byte)')';
    }

    private static int SkipTriviaForward(ReadOnlySpan<byte> bytes, int index)
    {
        while (index < bytes.Length)
        {
            if (bytes[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                index++;
                continue;
            }

            if (index + 1 < bytes.Length && bytes[index] == (byte)'/' && bytes[index + 1] == (byte)'/')
            {
                index += 2;
                while (index < bytes.Length && bytes[index] is not (byte)'\r' and not (byte)'\n')
                {
                    index++;
                }

                continue;
            }

            if (index + 1 < bytes.Length && bytes[index] == (byte)'/' && bytes[index + 1] == (byte)'*')
            {
                index += 2;
                while (index + 1 < bytes.Length && !(bytes[index] == (byte)'*' && bytes[index + 1] == (byte)'/'))
                {
                    index++;
                }

                index = Math.Min(index + 2, bytes.Length);
                continue;
            }

            break;
        }

        return index;
    }

    private static int SkipTriviaBackward(ReadOnlySpan<byte> bytes, int index)
    {
        while (index > 0)
        {
            var previous = bytes[index - 1];
            if (previous is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0x0B or 0x0C)
            {
                index--;
                continue;
            }

            if (index >= 2 && bytes[index - 2] == (byte)'*' && previous == (byte)'/')
            {
                var commentStart = index - 2;
                while (commentStart >= 2 &&
                    !(bytes[commentStart - 2] == (byte)'/' && bytes[commentStart - 1] == (byte)'*'))
                {
                    commentStart--;
                }

                if (commentStart >= 2)
                {
                    index = commentStart - 2;
                    continue;
                }
            }

            break;
        }

        return index;
    }

    private static bool IsIdentifierPart(byte value) =>
        value is (>= (byte)'a' and <= (byte)'z') or
            (>= (byte)'A' and <= (byte)'Z') or
            (>= (byte)'0' and <= (byte)'9') or
            (byte)'_' or
            (byte)'$' or
            (>= 0x80);

    private FlowState[]? TryGetLoopExitStates(FlowState[] states)
    {
        var pending = _pendingFalseBranch;
        if (pending is not { IsConsecutivePair: false } branch ||
            !IsWhileCondition(branch.Condition) ||
            HasConditionOrigin(_flow, branch.Condition, whenTrue: false) ||
            !states.Any(state => ReferenceEquals(state, branch.State)))
        {
            return null;
        }

        var exits = new List<FlowState>(states.Length);
        foreach (var state in states)
        {
            if (ReferenceEquals(state, branch.State) ||
                !HasConditionOrigin(state, branch.Condition, whenTrue: true))
            {
                RemoveConditionOrigins(state, branch.Condition);
                state.JumpKind = FlowJumpKind.None;
                exits.Add(state);
                continue;
            }

            switch (state.JumpKind)
            {
                case FlowJumpKind.Break:
                    RemoveConditionOrigins(state, branch.Condition);
                    state.JumpKind = FlowJumpKind.None;
                    exits.Add(state);
                    break;
                case FlowJumpKind.Continue:
                    RemoveConditionOrigins(state, branch.Condition);
                    state.JumpKind = FlowJumpKind.None;
                    ApplyNarrowing(state, branch.Condition, whenTrue: false);
                    exits.Add(state);
                    break;
                default:
                    // A normal body state is the loop backedge. It must not contribute
                    // to the flow after the loop exits through a false condition.
                    state.IsUnreachable = true;
                    break;
            }
        }

        return exits.ToArray();
    }

    private FlowState? MergeStates(IEnumerable<FlowState> states)
    {
        ActivateFlowChecker();
        _flowMutationEpoch++;
        var list = states.Where(static state => !state.IsUnreachable).ToArray();
        var pending = _pendingFalseBranch;
        if (pending is not null && !list.Any(state => ReferenceEquals(state, pending.Value.State)))
        {
            _pendingFalseBranch = null;
            pending = null;
        }

        if (list.Length == 0)
        {
            return null;
        }

        var loopExits = TryGetLoopExitStates(list);
        var inputs = loopExits ?? list;
        if (inputs.Length == 0)
        {
            return null;
        }

        if (loopExits is null && pending is not null)
        {
            _pendingFalseBranch = null;
        }

        var merged = inputs[0].Clone();
        merged.Owner = this;
        for (var i = 1; i < inputs.Length; i++)
        {
            var other = inputs[i];
            MergeFlowStateMaps(merged, other);
        }

        merged.JumpKind = inputs.All(state => state.JumpKind == inputs[0].JumpKind)
            ? inputs[0].JumpKind
            : FlowJumpKind.None;
        merged.Owner = this;
        return merged;
    }

    // CheckForStatement visits the incrementor once per normal/continue body state. The
    // pinned checker merges those paths at the continue target, so combine them before the
    // incrementor expression is checked to keep the flow type a union of every incoming path.
    private List<FlowState> MergeForIncrementorStates(FlowResult owner)
    {
        var inputs = new List<FlowState>(owner.Normals.RawStates.Count + owner.Continues.RawStates.Count);
        foreach (var state in owner.Normals.RawStates)
        {
            if (!state.IsUnreachable)
            {
                inputs.Add(state);
            }
        }

        foreach (var state in owner.Continues.RawStates)
        {
            if (!state.IsUnreachable)
            {
                inputs.Add(state);
            }
        }

        if (inputs.Count == 0)
        {
            return [];
        }

        var merged = inputs[0].Clone();
        for (var i = 1; i < inputs.Count; i++)
        {
            MergeFlowStateMaps(merged, inputs[i]);
        }

        merged.JumpKind = inputs.All(state => state.JumpKind == inputs[0].JumpKind)
            ? inputs[0].JumpKind
            : FlowJumpKind.None;
        merged.Owner = this;
        ActivateFlowChecker();
        _flowMutationEpoch++;
        return [merged];
    }

    private void MergeFlowStateMaps(FlowState merged, FlowState other)
    {
        merged.Conditions.RemoveAll(origin => !other.Conditions.Contains(origin));
        merged.UnionFilteredPaths.RemoveWhere(path => !other.UnionFilteredPaths.Contains(path));
        MergeNarrowedState(merged, other);
        MergeAssignedState(merged, other);
        MergeNarrowedPaths(merged, other);
    }

    private static void MergeAssignedState(FlowState merged, FlowState other)
    {
        var assignedSymbols = new List<ValueSymbol>(merged.Assigned.Keys);
        foreach (var symbol in other.Assigned.Keys)
        {
            if (!assignedSymbols.Any(existing => ReferenceEquals(existing, symbol)))
            {
                assignedSymbols.Add(symbol);
            }
        }

        foreach (var symbol in assignedSymbols)
        {
            var hasLeft = merged.Assigned.TryGetValue(symbol, out var leftValue);
            var hasRight = other.Assigned.TryGetValue(symbol, out var rightValue);
            if (hasLeft && hasRight)
            {
                merged.Assigned[symbol] = leftValue && rightValue;
            }
            else if (merged.OuterVariables?.Contains(symbol) == true)
            {
                // Captured outer variables are not part of the closure's own
                // definite-assignment graph. An assignment in one branch must not
                // turn the variable into a locally-unassigned variable after merge.
                merged.Assigned.Remove(symbol);
            }
            else
            {
                merged.Assigned[symbol] = false;
            }
        }
    }

    private void MergeNarrowedState(FlowState merged, FlowState other)
    {
        var narrowedSymbols = new List<ValueSymbol>(merged.Narrowed.Keys);
        foreach (var symbol in other.Narrowed.Keys)
        {
            if (!narrowedSymbols.Any(existing => ReferenceEquals(existing, symbol)))
            {
                narrowedSymbols.Add(symbol);
            }
        }

        foreach (var symbol in merged.Assigned.Keys.Concat(other.Assigned.Keys))
        {
            if (symbol.IsEvolvingAny &&
                !narrowedSymbols.Any(existing => ReferenceEquals(existing, symbol)))
            {
                narrowedSymbols.Add(symbol);
            }
        }

        foreach (var symbol in narrowedSymbols)
        {
            var hasLeft = merged.Narrowed.TryGetValue(symbol, out var leftType);
            var hasRight = other.Narrowed.TryGetValue(symbol, out var rightType);
            if (symbol.IsEvolvingAny)
            {
                // Provenance: pinned typescript-go flow analysis starts an uninitialized
                // evolving-any binding at `undefined` (or `any` without strict null checks)
                // and unions that initial type with assigned branch types. A branch assigned
                // `any` has no narrowed entry because it equals the declared type, so inspect
                // the pre-merge assigned map to distinguish it from a genuinely unassigned path.
                TsType BranchType(FlowState state, bool hasNarrowed, TsType? narrowed)
                {
                    if (hasNarrowed)
                    {
                        return narrowed!;
                    }

                    if (state.Assigned.TryGetValue(symbol, out var assigned))
                    {
                        if (assigned)
                        {
                            return PrimitiveType.Any;
                        }

                        return StrictNullChecks ? PrimitiveType.Undefined : PrimitiveType.Any;
                    }

                    return symbol.Type;
                }

                var combined = new UnionType((IEnumerable<TsType>)new[]
                {
                    BranchType(merged, hasLeft, leftType),
                    BranchType(other, hasRight, rightType),
                });
                merged.Narrowed[symbol] = combined;
                continue;
            }

            if (hasLeft && hasRight &&
                leftType is ReducedIntersectionNeverType && ReferenceEquals(leftType, rightType))
            {
                merged.Narrowed[symbol] = leftType;
                continue;
            }

            if (hasLeft)
            {
                leftType = CanonicalizeReducedNever(leftType!);
            }

            if (hasRight)
            {
                rightType = CanonicalizeReducedNever(rightType!);
            }

            if (hasLeft && hasRight &&
                (leftType is EvolvingArrayFlowType || rightType is EvolvingArrayFlowType))
            {
                if (leftType is EvolvingArrayFlowType leftEvolving &&
                    rightType is EvolvingArrayFlowType rightEvolving)
                {
                    if (FlowTypesMatch(leftEvolving, rightEvolving))
                    {
                        merged.Narrowed[symbol] = leftEvolving;
                        continue;
                    }

                    var combinedElementType = CombineEvolvingArrayElements(
                        leftEvolving.ElementType,
                        rightEvolving.ElementType);
                    var combined = CreateEvolvingArrayFlowType(combinedElementType);
                    if (FlowTypesMatch(combined, symbol.Type))
                    {
                        merged.Narrowed.Remove(symbol);
                    }
                    else
                    {
                        merged.Narrowed[symbol] = combined;
                    }
                }
                else
                {
                    var leftFinal = TypeRelations.Materialize(leftType!);
                    var rightFinal = TypeRelations.Materialize(rightType!);
                    if (FlowTypesMatch(leftFinal, symbol.Type) ||
                        FlowTypesMatch(rightFinal, symbol.Type))
                    {
                        merged.Narrowed.Remove(symbol);
                    }
                    else
                    {
                        var combined = FlowTypesMatch(leftFinal, rightFinal)
                            ? leftFinal
                            : new UnionType((IEnumerable<TsType>)new[] { leftFinal, rightFinal });
                        if (FlowTypesMatch(combined, symbol.Type))
                        {
                            merged.Narrowed.Remove(symbol);
                        }
                        else
                        {
                            merged.Narrowed[symbol] = combined;
                        }
                    }
                }

                continue;
            }

            if (hasLeft && hasRight && FlowTypesMatch(leftType!, rightType!))
            {
                merged.Narrowed[symbol] = leftType!;
                continue;
            }

            if (hasLeft && hasRight &&
                TypeRelations.Materialize(leftType!) is TypeParameterType leftParameter &&
                TypeRelations.Materialize(rightType!) is TypeParameterType rightParameter &&
                ReferenceEquals(leftParameter.Identity, rightParameter.Identity))
            {
                if (leftParameter.Constraint is not null && rightParameter.Constraint is not null)
                {
                    var combined = new UnionType([leftParameter.Constraint, rightParameter.Constraint]);
                    if (FlowTypesMatch(combined, symbol.Type))
                    {
                        merged.Narrowed.Remove(symbol);
                    }
                    else
                    {
                        merged.Narrowed[symbol] = leftParameter.Narrow(combined);
                    }
                }
                else
                {
                    merged.Narrowed.Remove(symbol);
                }

                continue;
            }

            if (hasLeft && hasRight && (symbol.Type is not PrimitiveType { IsAny: true } || symbol.IsEvolvingAny))
            {
                var union = CombineFlowTypes([leftType!, rightType!]);
                if (!FlowTypesMatch(union, symbol.Type))
                {
                    merged.Narrowed[symbol] = union;
                }
                else
                {
                    merged.Narrowed.Remove(symbol);
                }

                continue;
            }

            if (hasLeft != hasRight)
            {
                var narrowedType = hasLeft ? leftType! : rightType!;
                var combined = CombineFlowTypes([narrowedType, symbol.Type]);
                if (FlowTypesMatch(combined, symbol.Type))
                {
                    merged.Narrowed.Remove(symbol);
                }
                else
                {
                    merged.Narrowed[symbol] = combined;
                }

                continue;
            }

            merged.Narrowed.Remove(symbol);
        }
    }

    private void MergeNarrowedPaths(FlowState merged, FlowState other)
    {
        foreach (var path in merged.Paths.Keys.ToArray())
        {
            if (!other.Paths.TryGetValue(path, out var rightPathType))
            {
                merged.Paths.Remove(path);
                continue;
            }

            var leftPathType = merged.Paths[path];
            if (leftPathType is ReducedIntersectionNeverType && ReferenceEquals(leftPathType, rightPathType))
            {
                if (other.Paths.IsAssigned(path))
                {
                    merged.Paths.MarkAssigned(path);
                }

                continue;
            }

            leftPathType = CanonicalizeReducedNever(leftPathType);
            rightPathType = CanonicalizeReducedNever(rightPathType);
            if (FlowTypesMatch(leftPathType, rightPathType))
            {
                if (other.Paths.IsAssigned(path))
                {
                    merged.Paths.MarkAssigned(path);
                }

                continue;
            }

            var combinedPathType = new UnionType([leftPathType, rightPathType]);
            var rootType = GetFlowType(merged, path.Root);
            var originalPathType = path.Property is null
                ? rootType
                : GetPropertyPathTypeForNarrowing(rootType, path.Property, out _);
            if (FlowTypesMatch(combinedPathType, originalPathType))
            {
                merged.Paths.Remove(path);
            }
            else
            {
                merged.Paths.SetWithOrigin(
                    path,
                    combinedPathType,
                    merged.Paths.IsAssigned(path) || other.Paths.IsAssigned(path));
            }
        }
    }

    private FlowResult CheckTryStatement(TryStatementSyntax tryStatement)
    {
        ActivateFlowChecker();
        _flowMutationEpoch++;
        var tryEntry = _flow.Clone();
        var tryResult = CheckStatement(tryStatement.TryBlock);
        var result = new FlowResult();
        result.AddBranches(tryResult);

        if (tryStatement.CatchClause is { } catchClause)
        {
            // A catch may be entered after any prefix of the try block. Starting from the
            // merged entry and visible normal state stays conservative while accounting for
            // catch returns/throws when deciding whether the function has a normal exit.
            _flow = MergeStates(
                [
                    tryEntry,
                    .. tryResult.Normals,
                    .. tryResult.Terminating,
                    .. tryResult.Breaks,
                    .. tryResult.Continues,
                ]) ?? tryEntry.Clone();
            _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
            try
            {
                if (catchClause.VariableDeclaration is { } catchVariable)
                {
                    var catchType = catchVariable.Type is not null
                        ? _resolver.ResolveType(catchVariable.Type, CurrentTypeEnvironment)
                        : StrictNullChecks ? PrimitiveType.Unknown : PrimitiveType.Any;
                    BindParameterPattern(
                        catchVariable.Name,
                        catchType,
                        _localScopes.Peek(),
                        _flow,
                        hasExplicitTypeAnnotation:
                            catchVariable.Type is not null &&
                            catchVariable.Name is IdentifierNameSyntax);
                    if (catchVariable.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                    {
                        CheckBindingPatternExpressions(
                            catchVariable.Name,
                            catchVariable.Type is not null ? catchType : null,
                            checkDefaults: true);
                    }
                }

                var catchResult = CheckStatement(catchClause.Block);
                result.AddBranches(catchResult);
            }
            finally
            {
                _localScopes.Pop();
            }
        }

        if (tryStatement.FinallyBlock is { } finallyBlock)
        {
            var pendingExits = result.Normals
                .Concat(result.Terminating)
                .Concat(result.Breaks)
                .Concat(result.Continues)
                .ToArray();
            var preFinallyResult = new FlowResult();
            preFinallyResult.Normals.AddRange(result.Normals.Select(static state => state.Clone()));
            preFinallyResult.Terminating.AddRange(result.Terminating.Select(static state => state.Clone()));
            preFinallyResult.Breaks.AddRange(result.Breaks.Select(static state => state.Clone()));
            preFinallyResult.Continues.AddRange(result.Continues.Select(static state => state.Clone()));

            var diagnosticEntry = MergeStates(
                pendingExits.Select(static state => state.Clone())) ?? tryEntry.Clone();
            _ = CheckFinallyBlock(finallyBlock, diagnosticEntry, reportDiagnostics: true);

            if (pendingExits.Length == 0)
            {
                result = new FlowResult();
            }
            else
            {
                // Provenance: pinned typescript-go internal/binder/binder.go
                // bindTryStatement and internal/checker/flow.go ReduceLabel. Each pending
                // exit category passes through the finally block and resumes in that same
                // category when finally completes normally.
                var transformed = new FlowResult();

                void ApplyFinallyToCategory(
                    IReadOnlyList<FlowState> states,
                    Action<FlowState> addNormalExit)
                {
                    if (states.Count == 0)
                    {
                        return;
                    }

                    var entry = MergeStates(
                        states.Select(static state => state.Clone())) ?? states[0].Clone();
                    var finallyResult = CheckFinallyBlock(
                        finallyBlock,
                        entry,
                        reportDiagnostics: false);
                    foreach (var normal in finallyResult.Normals)
                    {
                        addNormalExit(normal);
                    }

                    transformed.Terminating.AddRange(finallyResult.Terminating);
                    transformed.Breaks.AddRange(finallyResult.Breaks);
                    transformed.Continues.AddRange(finallyResult.Continues);
                }

                ApplyFinallyToCategory(
                    preFinallyResult.Normals,
                    state =>
                    {
                        state.JumpKind = FlowJumpKind.None;
                        transformed.Normals.Add(state);
                    });
                ApplyFinallyToCategory(
                    preFinallyResult.Terminating,
                    transformed.Terminating.Add);
                // Provenance: pinned typescript-go binder.go bindTryStatement only
                // replays finally for normal/return/exception paths. Break and continue
                // destinations are sent directly to their exact labels.
                transformed.Breaks.AddRange(preFinallyResult.Breaks);
                transformed.Continues.AddRange(preFinallyResult.Continues);

                result = transformed;
            }
        }

        _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
        return result;
    }

    private FlowResult CheckFinallyBlock(
        BlockSyntax finallyBlock,
        FlowState entry,
        bool reportDiagnostics)
    {
        var previousFlow = _flow;
        var previousSuppression = _diagnostics.SuppressFurtherReports;
        _flow = entry.Clone();
        if (!reportDiagnostics)
        {
            _diagnostics.SuppressFurtherReports = true;
        }

        try
        {
            return CheckStatement(finallyBlock);
        }
        finally
        {
            _diagnostics.SuppressFurtherReports = previousSuppression;
            _flow = previousFlow;
        }
    }

    private TsType GetFlowType(ValueSymbol symbol)
    {
        var type = GetFlowTypeCore(_flow, symbol);
        return type is EvolvingArrayFlowType ? TypeRelations.Materialize(type) : type;
    }

    private TsType GetFlowType(FlowState state, ValueSymbol symbol)
    {
        var type = GetFlowTypeCore(state, symbol);
        return type is ReducedIntersectionNeverType ? PrimitiveType.Never : type;
    }

    private TsType GetFlowTypeCore(FlowState state, ValueSymbol symbol)
    {
        ActivateFlowChecker();
        state.Owner ??= this;
        if (state.IsUnreachable)
        {
            // Provenance: pinned typescript-go internal/checker/flow.go
            // getTypeAtFlowNode default branch: unreachable flow returns the declared
            // type (auto converts to any) instead of carrying branch-local narrowings.
            return symbol.IsEvolvingAny ? PrimitiveType.Any : symbol.Type;
        }

        if (StrictNullChecks &&
            _nonNullOperandDepth == 0 &&
            _decoratorOuterFlowDepth == 0 &&
            state.Assigned.TryGetValue(symbol, out var flowAssigned) &&
            !flowAssigned &&
            !IsBenignUnassigned(symbol))
        {
            // Mirror checkIdentifier: a read that still contains the unassigned state
            // reports TS2454 and returns the declared type to avoid follow-on errors.
            return symbol.Type;
        }

        if (state.Narrowed.TryGetValue(symbol, out var narrowed))
        {
            return HasImpossibleRequiredPropertyPath(state, symbol, narrowed)
                ? new UnionType([narrowed])
                : narrowed;
        }

        if (symbol.IsEvolvingAny && (!state.Assigned.TryGetValue(symbol, out var assigned) || !assigned))
        {
            return StrictNullChecks ? PrimitiveType.Undefined : PrimitiveType.Any;
        }

        // Checker.CheckIdentifier turns a root object into `never` when any required property
        // path on it narrowed to `never`. Keep the path narrow for reads, but present the root
        // as a single-member union so identifiers remain usable for reads of sibling properties
        // and for assignment targets, whose declared property type must not become `never`.
        return HasImpossibleRequiredPropertyPath(state, symbol, symbol.Type)
            ? new UnionType([symbol.Type])
            : symbol.Type;
    }

    private static bool HasImpossibleRequiredPropertyPath(
        FlowState state,
        ValueSymbol symbol,
        TsType rawType)
    {
        if (state.Paths.Count == 0)
        {
            return false;
        }

        if (TypeRelations.Materialize(rawType) is not ObjectType objectType)
        {
            return false;
        }

        foreach (var pair in state.Paths)
        {
            if (!ReferenceEquals(pair.Key.Root, symbol) ||
                pair.Key.Property is not { Length: > 0 } propertyPath ||
                !TypeRelations.Materialize(pair.Value).IsNever)
            {
                continue;
            }

            var firstSeparator = propertyPath.IndexOf(FlowPathSeparator);
            var firstProperty = DecodeFlowPathProperty(
                firstSeparator < 0 ? propertyPath : propertyPath[..firstSeparator]);
            var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == firstProperty);
            if (property is { IsOptional: false })
            {
                return true;
            }
        }

        return false;
    }

    private void SetFlowType(FlowState state, ValueSymbol symbol, TsType type)
    {
        ActivateFlowChecker();
        state.Owner ??= this;
        _flowMutationEpoch++;
        if (state.UnionFilteredPaths.Count != 0)
        {
            state.UnionFilteredPaths.RemoveWhere(path => ReferenceEquals(path.Root, symbol));
        }

        if (type is AnyTargetAssignmentValue anyTargetAssignment)
        {
            // Evolving-any bindings adopt the assigned type; explicit any targets and
            // property paths keep their previous any behavior.
            type = symbol.IsEvolvingAny ? anyTargetAssignment.Source : symbol.Type;
        }

        if (type is EvolvingArrayFlowType)
        {
            state.Narrowed[symbol] = type;
            return;
        }

        if (type is DeferredType)
        {
            type = TypeRelations.Materialize(type);
        }

        if (type.IsNever)
        {
            state.Narrowed[symbol] = type;
            return;
        }

        if (FlowTypesMatch(type, symbol.Type))
        {
            state.Narrowed.Remove(symbol);
        }
        else
        {
            state.Narrowed[symbol] = type;
        }
    }

    private static bool FlowTypesMatch(TsType left, TsType right)
    {
        left = TypeRelations.Materialize(left);
        right = TypeRelations.Materialize(right);
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is TypeParameterType leftParameter && right is TypeParameterType rightParameter)
        {
            if (!ReferenceEquals(leftParameter.Identity, rightParameter.Identity))
            {
                return false;
            }

            if (leftParameter.Constraint is null || rightParameter.Constraint is null)
            {
                return leftParameter.Constraint is null && rightParameter.Constraint is null;
            }

            return FlowTypesMatch(leftParameter.Constraint, rightParameter.Constraint);
        }

        if (left is EnumType leftEnum && right is EnumType rightEnum)
        {
            if (leftEnum.Name != rightEnum.Name ||
                leftEnum.IsNumeric != rightEnum.IsNumeric ||
                leftEnum.HasUnknownValues != rightEnum.HasUnknownValues ||
                leftEnum.KnownNumericValues.Count != rightEnum.KnownNumericValues.Count)
            {
                return false;
            }

            for (var i = 0; i < leftEnum.KnownNumericValues.Count; i++)
            {
                if (Math.Abs(leftEnum.KnownNumericValues[i] - rightEnum.KnownNumericValues[i]) >= double.Epsilon)
                {
                    return false;
                }
            }

            return true;
        }

        if (left is UnionType leftUnion && right is UnionType rightUnion)
        {
            return leftUnion.Types.Count == rightUnion.Types.Count &&
                leftUnion.Types.All(leftMember =>
                    rightUnion.Types.Any(rightMember => FlowTypesMatch(leftMember, rightMember))) &&
                rightUnion.Types.All(rightMember =>
                    leftUnion.Types.Any(leftMember => FlowTypesMatch(leftMember, rightMember)));
        }

        if (left is IntersectionType leftIntersection && right is IntersectionType rightIntersection)
        {
            return leftIntersection.Types.Count == rightIntersection.Types.Count &&
                leftIntersection.Types.All(leftMember =>
                    rightIntersection.Types.Any(rightMember => FlowTypesMatch(leftMember, rightMember))) &&
                rightIntersection.Types.All(rightMember =>
                    leftIntersection.Types.Any(leftMember => FlowTypesMatch(leftMember, rightMember)));
        }

        return left.DisplayName == right.DisplayName;
    }

    private FlowState NarrowState(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        var consecutivePair = !whenTrue &&
            _lastNarrowWhenTrue &&
            _lastNarrowStateEpoch == _flowMutationEpoch &&
            _lastNarrowInput is not null &&
            ReferenceEquals(_lastNarrowInput, state) &&
            ReferenceEquals(_lastNarrowCondition, condition);
        if (whenTrue)
        {
            ReportSyntacticTruthiness(condition);
        }

        var narrowed = state.Clone();
        var conditionForNarrowing = UnwrapParentheses(condition);
        if (conditionForNarrowing is AssignmentExpressionSyntax
            {
                OperatorToken: SyntaxKind.EqualsToken,
                Right: var assignedCondition,
            })
        {
            ApplyNarrowing(narrowed, assignedCondition, whenTrue);
        }

        ApplyNarrowing(narrowed, condition, whenTrue);
        // Literal boolean conditions determine reachability without changing the separate
        // syntactic-truthiness diagnostics (which intentionally accept true/false literals).
        if (TryEvaluateConstantCondition(condition, out var constantCondition) && constantCondition != whenTrue)
        {
            narrowed.IsUnreachable = true;
            // Unreachable flow carries no definite-assignment facts; reports such as TS2454
            // are suppressed for identifiers inside statically unreachable branches.
            narrowed.Assigned.Clear();
        }

        var origin = new ConditionOrigin(condition, whenTrue);
        if (!narrowed.Conditions.Contains(origin))
        {
            narrowed.Conditions.Add(origin);
        }

        narrowed.Owner = this;
        if (!whenTrue)
        {
            _pendingFalseBranch = new PendingFalseBranch(condition, narrowed, consecutivePair);
        }

        _lastNarrowStateEpoch = ++_flowMutationEpoch;
        _lastNarrowCondition = condition;
        _lastNarrowWhenTrue = whenTrue;
        _lastNarrowInput = state;
        return narrowed;
    }

    private FlowState ComputeForLoopEntry(FlowState entryState, ForStatementSyntax forStatement)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go checkForStatement.
        // The loop condition and body may be reached again after the incrementor assigns
        // loop-carried variables, so compute a bounded fixed point before checking the body
        // with real diagnostics.
        var probeEntry = entryState.Clone();
        var savedFlow = _flow;
        var savedHasReturnValue = _hasReturnValue;
        var savedReturnType = _currentReturnType;
        _diagnosticSuppressionDepth++;
        try
        {
            for (var iteration = 0; iteration < 8; iteration++)
            {
                _flow = probeEntry.Clone();
                if (forStatement.Condition is not null)
                {
                    CheckExpression(forStatement.Condition);
                }

                var afterCondition = _flow.Clone();
                _flow = forStatement.Condition is null
                    ? afterCondition
                    : NarrowCheckerStateForCondition(afterCondition, forStatement.Condition, true);
                var bodyResult = CheckStatement(forStatement.Statement);
                var backStates = new List<FlowState>();
                foreach (var state in bodyResult.Normals.Concat(
                             bodyResult.Continues.Where(IsContinueConsumedByCurrentIteration)))
                {
                    if (state.IsUnreachable)
                    {
                        continue;
                    }

                    _flow = state.Clone();
                    ClearJumpTarget(_flow);
                    if (forStatement.Incrementor is not null)
                    {
                        CheckExpression(forStatement.Incrementor);
                    }

                    backStates.Add(_flow.Clone());
                }

                if (backStates.Count == 0)
                {
                    break;
                }

                var nextEntry = JoinLoopFlowStates(probeEntry, backStates);
                var converged = FlowStatesEquivalent(probeEntry, nextEntry);
                probeEntry = nextEntry;
                if (converged)
                {
                    break;
                }
            }
        }
        finally
        {
            _flow = savedFlow;
            _hasReturnValue = savedHasReturnValue;
            _currentReturnType = savedReturnType;
            _diagnosticSuppressionDepth--;
        }

        return probeEntry;
    }

    private static bool TryEvaluateConstantCondition(ExpressionSyntax expression, out bool value)
    {
        // Provenance: pinned typescript-go internal/binder/binder.go createFlowCondition
        // recognizes direct boolean literal tokens only. Parenthesized literals are ordinary
        // narrowing expressions and must not make a branch statically unreachable.
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.TrueLiteralExpression:
                value = true;
                return true;
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.FalseLiteralExpression:
                value = false;
                return true;
            case BinaryExpressionSyntax binary when
                binary.OperatorToken is SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken:
                if (TryEvaluateConstantCondition(binary.Left, out var leftValue))
                {
                    if (binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken)
                    {
                        if (!leftValue)
                        {
                            value = false;
                            return true;
                        }

                        if (TryEvaluateConstantCondition(binary.Right, out value))
                        {
                            return true;
                        }
                    }
                    else
                    {
                        if (leftValue)
                        {
                            value = true;
                            return true;
                        }

                        if (TryEvaluateConstantCondition(binary.Right, out value))
                        {
                            return true;
                        }
                    }
                }
                else if (TryEvaluateConstantCondition(binary.Right, out var rightValue))
                {
                    if (binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken && !rightValue)
                    {
                        value = false;
                        return true;
                    }

                    if (binary.OperatorToken == SyntaxKind.BarBarToken && rightValue)
                    {
                        value = true;
                        return true;
                    }
                }

                break;
        }

        value = false;
        return false;
    }

    [Flags]
    private enum SyntacticTruthiness
    {
        Sometimes = 0,
        Always = 1 << 0,
        Never = 1 << 1,
    }

    private void ReportSyntacticTruthiness(ExpressionSyntax expression)
    {
        if (TryGetConstantEnumMemberTruthiness(expression, out var enumTruthy))
        {
            if (_reportedConstantEnumConditions.Add((expression.Span.Start, expression.Span.Length)))
            {
                Report(
                    expression.Span,
                    2845,
                    DiagnosticMessages.Format(2845, enumTruthy ? "true" : "false"));
            }

            return;
        }

        var semantics = GetSyntacticTruthiness(expression);
        if (semantics == SyntacticTruthiness.Always)
        {
            Report(expression.Span, 2872, DiagnosticMessages.Format(2872));
        }
        else if (semantics == SyntacticTruthiness.Never)
        {
            Report(expression.Span, 2873, DiagnosticMessages.Format(2873));
        }
    }

    private bool TryGetConstantEnumMemberTruthiness(ExpressionSyntax expression, out bool isTruthy)
    {
        while (true)
        {
            expression = expression switch
            {
                ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                AsExpressionSyntax assertion => assertion.Expression,
                TypeAssertionExpressionSyntax assertion => assertion.Expression,
                NonNullExpressionSyntax nonNull => nonNull.Expression,
                _ => expression,
            };
            if (expression is not (ParenthesizedExpressionSyntax or AsExpressionSyntax or TypeAssertionExpressionSyntax or NonNullExpressionSyntax))
            {
                break;
            }
        }

        if (expression is PropertyAccessExpressionSyntax
            {
                Expression: IdentifierExpressionSyntax enumIdentifier,
                Name: var member,
            } &&
            _types.TryGetValue(enumIdentifier.Value, out var enumTypeSymbol) &&
            enumTypeSymbol is EnumSymbol enumSymbol &&
            _resolver.TryGetEnumMemberTruthiness(enumSymbol, member.Value, out isTruthy))
        {
            return true;
        }

        isTruthy = false;
        return false;
    }

    private SyntacticTruthiness GetSyntacticTruthiness(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case TypeAssertionExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case InstantiationExpressionSyntax instantiation:
                    expression = instantiation.Expression;
                    continue;
            }

            break;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                switch (literal.Kind)
                {
                    case SyntaxKind.NumericLiteralExpression:
                        return literal.Text is "0" or "1" ? SyntacticTruthiness.Sometimes : SyntacticTruthiness.Always;
                    case SyntaxKind.BigIntLiteralExpression:
                        return SyntacticTruthiness.Always;
                    case SyntaxKind.StringLiteralExpression:
                    case SyntaxKind.NoSubstitutionTemplateLiteral:
                        return literal.CookedValue.Length == 0 ? SyntacticTruthiness.Never : SyntacticTruthiness.Always;
                    case SyntaxKind.NullLiteralExpression:
                        return SyntacticTruthiness.Never;
                    default:
                        return SyntacticTruthiness.Sometimes;
                }
            case ArrayLiteralExpressionSyntax or ArrowFunctionSyntax or ClassExpressionSyntax or FunctionExpressionSyntax:
            case ObjectLiteralExpressionSyntax or RegularExpressionLiteralSyntax or JsxElementSyntax or JsxSelfClosingElementSyntax:
                return SyntacticTruthiness.Always;
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.VoidKeyword }:
                return SyntacticTruthiness.Never;
            case ConditionalExpressionSyntax conditional:
                var whenTrueTruthiness = GetSyntacticTruthiness(conditional.WhenTrue);
                var whenFalseTruthiness = GetSyntacticTruthiness(conditional.WhenFalse);
                return whenTrueTruthiness == whenFalseTruthiness &&
                    whenTrueTruthiness != SyntacticTruthiness.Sometimes
                    ? whenTrueTruthiness
                    : SyntacticTruthiness.Sometimes;
            case IdentifierExpressionSyntax identifier when identifier.Value == "undefined" &&
                (!TryLookupValueIncludingGlobals(identifier.Value, out var symbol) ||
                 TypeRelations.Materialize(symbol.Type) is PrimitiveType { DisplayName: "undefined" }):
                return SyntacticTruthiness.Never;
            default:
                return SyntacticTruthiness.Sometimes;
        }
    }

    private FlowState NarrowToNullish(FlowState state, ExpressionSyntax expression)
    {
        var narrowed = state.Clone();
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            NarrowFlowPath(narrowed, path, KeepNullish);
        }

        return narrowed;
    }

    private FlowState NarrowToNonNullish(FlowState state, ExpressionSyntax expression)
    {
        var narrowed = state.Clone();
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            NarrowFlowPath(narrowed, path, RemoveNullish);
        }

        return narrowed;
    }

    private static TsType KeepNullish(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is UnionType union)
        {
            var kept = union.Types.Where(IsNullishType).ToArray();
            return kept.Length switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        return IsNullishType(type) ? type : PrimitiveType.Never;
    }

    private void ApplyNarrowing(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Expression;
        }

        MarkExecutedAssignments(state, condition, whenTrue);

        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            ApplyNarrowing(state, negated.Operand, !whenTrue);
            return;
        }

        if (condition is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var aliasSymbol) &&
            _narrowingConditionAliases.TryGetValue(aliasSymbol, out var aliasedCondition) &&
            _activeNarrowingConditionAliases.Add(aliasSymbol))
        {
            try
            {
                if (AreNarrowingConditionAliasTargetsStable(aliasedCondition))
                {
                    ApplyNarrowing(state, aliasedCondition, whenTrue);
                }
            }
            finally
            {
                _activeNarrowingConditionAliases.Remove(aliasSymbol);
            }
        }

        if (condition is CallExpressionSyntax predicateCall &&
            TryGetTypePredicateCall(state, predicateCall, out var predicateArgument, out var assertedType))
        {
            if (TryGetStructuralFlowPath(predicateArgument, out var predicatePath) && predicatePath.Root is not null)
            {
                NarrowFlowPath(state, predicatePath, type => NarrowTypeForTypePredicate(type, assertedType, whenTrue));
            }

            return;
        }

        if (condition is BinaryExpressionSyntax binary)
        {
            switch (binary.OperatorToken)
            {
                case SyntaxKind.AmpersandAmpersandToken:
                    if (whenTrue)
                    {
                        var operands = CollectLogicalOperands(binary, SyntaxKind.AmpersandAmpersandToken);
                        if (operands.Any(static operand =>
                                TryEvaluateConstantCondition(operand, out var constantValue) && !constantValue))
                        {
                            state.IsUnreachable = true;
                            state.Assigned.Clear();
                            state.Narrowed.Clear();
                            return;
                        }

                        foreach (var operand in operands)
                        {
                            if (TryEvaluateConstantCondition(operand, out _))
                            {
                                continue;
                            }

                            ApplyNarrowing(state, operand, true);
                        }
                    }
                    else
                    {
                        ApplyLogicalAlternatives(state, binary, SyntaxKind.AmpersandAmpersandToken, whenTrue: false);
                    }

                    return;
                case SyntaxKind.BarBarToken:
                    if (!whenTrue)
                    {
                        var operands = CollectLogicalOperands(binary, SyntaxKind.BarBarToken);
                        if (operands.Any(static operand =>
                                TryEvaluateConstantCondition(operand, out var constantValue) && constantValue))
                        {
                            state.IsUnreachable = true;
                            state.Assigned.Clear();
                            state.Narrowed.Clear();
                            return;
                        }

                        foreach (var operand in operands)
                        {
                            if (TryEvaluateConstantCondition(operand, out _))
                            {
                                continue;
                            }

                            ApplyNarrowing(state, operand, false);
                        }
                    }
                    else
                    {
                        ApplyLogicalAlternatives(state, binary, SyntaxKind.BarBarToken, whenTrue: true);
                    }

                    return;
                case SyntaxKind.QuestionQuestionToken:
                    if (!whenTrue)
                    {
                        // Provenance: pinned typescript-go internal/binder/binder.go
                        // bindLogicalLikeExpression and internal/checker/flow.go narrowType.
                        // The true branch of a coalesce condition does not prove the left
                        // operand non-nullish because the right operand may also be truthy.
                        // The false branch takes the nullish-left path, where the right
                        // operand definitely executes.
                        MarkExecutedAssignments(state, binary.Right, mustBeTruthy: false);
                        ApplyNarrowingToPath(
                            state,
                            binary.Left,
                            (type, _) => KeepNullish(type),
                            truthy: false);
                    }

                    return;
                case SyntaxKind.InKeyword:
                    ApplyInNarrowing(state, binary, whenTrue);
                    return;
                case SyntaxKind.InstanceOfKeyword:
                    ApplyInstanceofNarrowing(state, binary, whenTrue);
                    return;
                case SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                    SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken:
                    ApplyEqualityNarrowing(state, binary, whenTrue);
                    return;
            }

            // Relational and arithmetic binary expressions do not narrow their operands.
            // In particular `value?.length > 0` leaves both the optional-chain receiver and
            // the nullable property value un-narrowed, even when the comparison appears in a
            // larger logical condition.
            return;

        }

        if (TryApplyOptionalChainNarrowing(state, condition, whenTrue))
        {
            return;
        }

        ApplyNarrowingToPath(state, condition, NarrowTypeForTruthy, truthy: whenTrue);
    }

    private void MergeLogicalAlternativeStates(FlowState target, FlowState first, FlowState second)
    {
        target.IsUnreachable = first.IsUnreachable;
        target.JumpKind = first.JumpKind;
        target.Owner = this;
        target.Assigned.Clear();
        foreach (var pair in first.Assigned)
        {
            target.Assigned[pair.Key] = pair.Value;
        }

        target.Narrowed.Clear();
        foreach (var pair in first.Narrowed)
        {
            target.Narrowed[pair.Key] = pair.Value;
        }

        target.Paths.CopyFrom(first.Paths);

        target.Conditions.Clear();
        target.Conditions.AddRange(first.Conditions);
        target.UnionFilteredPaths.Clear();
        target.UnionFilteredPaths.UnionWith(first.UnionFilteredPaths);
        MergeFlowStateMaps(target, second);
        if (target.IsUnreachable)
        {
            target.Assigned.Clear();
        }

        ActivateFlowChecker();
        _flowMutationEpoch++;
    }

    private static bool IsFalseLiteral(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax { Kind: SyntaxKind.FalseLiteralExpression };

    private static List<ExpressionSyntax> CollectLogicalOperands(
        BinaryExpressionSyntax binary,
        SyntaxKind operatorToken)
    {
        var operands = new List<ExpressionSyntax>();
        var pending = new Stack<ExpressionSyntax>();
        pending.Push(binary);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is BinaryExpressionSyntax nested &&
                nested.OperatorToken == operatorToken)
            {
                pending.Push(nested.Right);
                pending.Push(nested.Left);
            }
            else
            {
                operands.Add(current);
            }
        }

        return operands;
    }

    private void ApplyLogicalAlternatives(
        FlowState state,
        BinaryExpressionSyntax binary,
        SyntaxKind operatorToken,
        bool whenTrue)
    {
        var operands = CollectLogicalOperands(binary, operatorToken);
        var prefix = state.Clone();
        var alternatives = new List<FlowState>(operands.Count);
        for (var i = 0; i < operands.Count; i++)
        {
            var operand = operands[i];
            var isLast = i + 1 == operands.Count;
            var hasConstantValue = TryEvaluateConstantCondition(operand, out var constantValue);
            if (whenTrue && operatorToken == SyntaxKind.BarBarToken)
            {
                if (hasConstantValue && !constantValue)
                {
                    continue;
                }

                var alternative = prefix.Clone();
                if (!hasConstantValue)
                {
                    ApplyNarrowing(alternative, operand, whenTrue: true);
                }

                alternatives.Add(alternative);
                if (hasConstantValue && constantValue)
                {
                    break;
                }
            }
            else if (!whenTrue && operatorToken == SyntaxKind.AmpersandAmpersandToken)
            {
                if (hasConstantValue && constantValue)
                {
                    continue;
                }

                var alternative = prefix.Clone();
                if (!hasConstantValue)
                {
                    ApplyNarrowing(alternative, operand, whenTrue: false);
                }

                alternatives.Add(alternative);
                if (hasConstantValue && !constantValue)
                {
                    break;
                }
            }
            else
            {
                if (whenTrue && operatorToken == SyntaxKind.BarBarToken && IsFalseLiteral(operand))
                {
                    continue;
                }

                var alternative = prefix.Clone();
                ApplyNarrowing(alternative, operand, whenTrue);
                alternatives.Add(alternative);
            }

            if (!isLast && !(hasConstantValue &&
                    ((operatorToken == SyntaxKind.BarBarToken && constantValue) ||
                     (operatorToken == SyntaxKind.AmpersandAmpersandToken && !constantValue))))
            {
                ApplyNarrowing(prefix, operand, whenTrue: !whenTrue);
            }
        }

        alternatives.RemoveAll(static alternative => alternative.IsUnreachable);
        if (alternatives.Count == 0)
        {
            state.IsUnreachable = true;
            state.Assigned.Clear();
            state.Narrowed.Clear();
            return;
        }

        MergeLogicalAlternatives(state, alternatives);
    }

    private void MergeLogicalAlternatives(FlowState target, IReadOnlyList<FlowState> alternatives)
    {
        if (alternatives.Count == 0)
        {
            return;
        }

        var accumulated = alternatives[0];
        for (var i = 1; i < alternatives.Count; i++)
        {
            var merged = new FlowState();
            merged.OuterVariables = accumulated.OuterVariables;
            MergeLogicalAlternativeStates(merged, accumulated, alternatives[i]);
            accumulated = merged;
        }

        target.IsUnreachable = accumulated.IsUnreachable;
        target.JumpKind = accumulated.JumpKind;
        target.Owner = accumulated.Owner;
        target.OuterVariables = accumulated.OuterVariables;
        target.Conditions.Clear();
        target.Conditions.AddRange(accumulated.Conditions);
        target.UnionFilteredPaths.Clear();
        target.UnionFilteredPaths.UnionWith(accumulated.UnionFilteredPaths);
        target.Assigned.Clear();
        foreach (var pair in accumulated.Assigned)
        {
            target.Assigned[pair.Key] = pair.Value;
        }

        target.Narrowed.Clear();
        foreach (var pair in accumulated.Narrowed)
        {
            target.Narrowed[pair.Key] = pair.Value;
        }

        target.Paths.CopyFrom(accumulated.Paths);

        if (target.IsUnreachable)
        {
            target.Assigned.Clear();
        }
    }

    private void MarkExecutedAssignments(FlowState state, ExpressionSyntax expression, bool mustBeTruthy)
    {
        // A short-circuit condition checked in its true branch has evaluated its RHS.
        // Recover definite-assignment facts lost when CheckLogicalAnd/Or merged branches.
        var pending = new Stack<(ExpressionSyntax Expression, bool MustBeTruthy)>();
        pending.Push((expression, mustBeTruthy));

        bool CanProveOtherOperandNonNullish(ExpressionSyntax other)
        {
            if (TryEvalComparisonValue(other, out var value) && !CouldBeNullishChecker(value))
            {
                return true;
            }

            return IsExpressionDefinitelyNonNull(state, other);
        }

        while (pending.Count > 0)
        {
            var (rawCurrent, currentMustBeTruthy) = pending.Pop();
            var current = UnwrapParentheses(rawCurrent);
            switch (current)
            {
                case AssignmentExpressionSyntax assignment:
                    if (assignment.OperatorToken == SyntaxKind.EqualsToken)
                    {
                        MarkAssignmentTarget(state, assignment.Left);
                    }

                    pending.Push((assignment.Right, false));
                    if (UnwrapParentheses(assignment.Left) is not IdentifierExpressionSyntax)
                    {
                        pending.Push((assignment.Left, false));
                    }

                    break;
                case BinaryExpressionSyntax binary:
                    if (binary.OperatorToken is
                        SyntaxKind.AmpersandAmpersandToken or
                        SyntaxKind.BarBarToken or
                        SyntaxKind.QuestionQuestionToken)
                    {
                        pending.Push((binary.Left, currentMustBeTruthy));
                        break;
                    }

                    var leftMustBeTruthy = false;
                    var rightMustBeTruthy = false;
                    if (binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or
                        SyntaxKind.ExclamationEqualsEqualsToken or
                        SyntaxKind.EqualsEqualsToken or
                        SyntaxKind.ExclamationEqualsToken)
                    {
                        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
                        var comparisonTrue = isEquality == currentMustBeTruthy;
                        if (comparisonTrue)
                        {
                            leftMustBeTruthy = CanProveOtherOperandNonNullish(binary.Right);
                            rightMustBeTruthy = CanProveOtherOperandNonNullish(binary.Left);
                        }
                    }

                    pending.Push((binary.Right, rightMustBeTruthy));
                    pending.Push((binary.Left, leftMustBeTruthy));
                    break;
                case ConditionalExpressionSyntax conditional:
                    pending.Push((conditional.Condition, false));
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    var prefixOperandMustBeTruthy = prefix.OperatorToken == SyntaxKind.ExclamationToken
                        ? !currentMustBeTruthy
                        : false;
                    pending.Push((prefix.Operand, prefixOperandMustBeTruthy));
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    pending.Push((postfix.Operand, false));
                    break;
                case CallExpressionSyntax call:
                    var callMayShortCircuit = call.IsOptional || IsOptionalChainParticipant(call.Expression);
                    if (!callMayShortCircuit || currentMustBeTruthy)
                    {
                        for (var i = call.Arguments.Count - 1; i >= 0; i--)
                        {
                            pending.Push((call.Arguments[i], false));
                        }
                    }

                    pending.Push((call.Expression, currentMustBeTruthy));
                    break;
                case PropertyAccessExpressionSyntax access:
                    pending.Push((access.Expression, currentMustBeTruthy));
                    break;
                case ElementAccessExpressionSyntax element:
                    var elementMayShortCircuit = element.IsOptional || IsOptionalChainParticipant(element.Expression);
                    if (!elementMayShortCircuit || currentMustBeTruthy)
                    {
                        pending.Push((element.ArgumentExpression, false));
                    }

                    pending.Push((element.Expression, currentMustBeTruthy));
                    break;
                case NewExpressionSyntax creation:
                    for (var i = creation.Arguments.Count - 1; i >= 0; i--)
                    {
                        pending.Push((creation.Arguments[i], false));
                    }

                    pending.Push((creation.Expression, false));
                    break;
                case TemplateExpressionSyntax template:
                    for (var i = template.Spans.Count - 1; i >= 0; i--)
                    {
                        pending.Push((template.Spans[i].Expression, false));
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    pending.Push((taggedTemplate.Template, false));
                    pending.Push((taggedTemplate.Tag, false));
                    break;
                case ArrayLiteralExpressionSyntax array:
                    for (var i = array.Elements.Count - 1; i >= 0; i--)
                    {
                        pending.Push((array.Elements[i], false));
                    }

                    break;
                case SpreadElementSyntax spread:
                    pending.Push((spread.Expression, false));
                    break;
                case AsExpressionSyntax assertion:
                    pending.Push((assertion.Expression, false));
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    pending.Push((typeAssertion.Expression, false));
                    break;
                case NonNullExpressionSyntax nonNull:
                    pending.Push((nonNull.Expression, currentMustBeTruthy));
                    break;
                case InstantiationExpressionSyntax instantiation:
                    pending.Push((instantiation.Expression, false));
                    break;
                case YieldExpressionSyntax { Expression: { } yielded }:
                    pending.Push((yielded, false));
                    break;
            }
        }
    }

    private void MarkAssignmentTarget(FlowState state, ExpressionSyntax target)
    {
        if (TryGetStructuralFlowPath(target, out var path) && path.Property is null)
        {
            state.Assigned[path.Root] = true;
            state.Narrowed.Remove(path.Root);
            ClearFlowPathsForSymbol(state, path.Root);
        }
    }

    private static void ClearFlowPathsForSymbol(FlowState state, ValueSymbol symbol)
    {
        ClearFlowPathAndDescendants(state, new FlowPath(symbol, null), includeSelf: true);
    }

    private static void ClearFlowPathAndDescendants(FlowState state, FlowPath ancestor, bool includeSelf)
    {
        if (state.Paths.Count == 0)
        {
            return;
        }

        List<FlowPath>? stalePaths = null;
        var descendantPrefix = ancestor.Property is null
            ? null
            : ancestor.Property + FlowPathSeparator;
        foreach (var candidate in state.Paths.Keys)
        {
            if (!ReferenceEquals(candidate.Root, ancestor.Root))
            {
                continue;
            }

            var isSame = candidate.Property == ancestor.Property;
            var isDescendant = ancestor.Property is null
                ? candidate.Property is not null
                : candidate.Property is not null &&
                  candidate.Property.StartsWith(descendantPrefix!, StringComparison.Ordinal);
            if (includeSelf && isSame || isDescendant)
            {
                (stalePaths ??= []).Add(candidate);
            }
        }

        if (stalePaths is not null)
        {
            foreach (var path in stalePaths)
            {
                state.Paths.Remove(path);
            }
        }
    }

    private bool TryApplyOptionalChainNarrowing(FlowState state, ExpressionSyntax expression, bool whenTrue)
    {
        expression = UnwrapParentheses(expression);
        if (expression is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax) ||
            !TryFindFirstOptionalAccess(expression, out var receiver))
        {
            return false;
        }

        if (!whenTrue)
        {
            if (!TryGetFlowExpressionType(state, receiver, out var receiverType) || ContainsNullish(receiverType))
            {
                return true;
            }

            if (TryGetStructuralFlowPath(expression, out var falsyPath) && falsyPath.Root is not null)
            {
                NarrowFlowPath(state, falsyPath, type => NarrowTypeForTruthy(type, truthy: false));
            }

            return true;
        }

        NarrowOptionalChainReceivers(state, expression);
        if (TryGetStructuralFlowPath(expression, out var truthyPath) && truthyPath.Root is not null)
        {
            NarrowFlowPath(state, truthyPath, type => NarrowTypeForTruthy(type, truthy: true));
        }

        return true;
    }

    private void NarrowOptionalChainReceivers(FlowState state, ExpressionSyntax expression)
    {
        while (TryFindFirstOptionalAccess(expression, out var receiver))
        {
            if (TryGetStructuralFlowPath(receiver, out var receiverPath) && receiverPath.Root is not null)
            {
                NarrowFlowPath(state, receiverPath, RemoveNullish);
            }

            expression = receiver;
        }
    }

    private static bool TryFindFirstOptionalAccess(
        ExpressionSyntax expression,
        out ExpressionSyntax receiver)
    {
        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case PropertyAccessExpressionSyntax access:
                if (access.IsOptional)
                {
                    receiver = access.Expression;
                    return true;
                }

                return TryFindFirstOptionalAccess(access.Expression, out receiver);
            case ElementAccessExpressionSyntax element:
                if (element.IsOptional)
                {
                    receiver = element.Expression;
                    return true;
                }

                return TryFindFirstOptionalAccess(element.Expression, out receiver);
            case CallExpressionSyntax call:
                if (call.IsOptional)
                {
                    receiver = call.Expression;
                    return true;
                }

                return TryFindFirstOptionalAccess(call.Expression, out receiver);
            default:
                receiver = null!;
                return false;
        }
    }

    private bool TryGetFlowExpressionType(FlowState state, ExpressionSyntax expression, out TsType type)
    {
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            var rootType = GetFlowType(state, path.Root);
            if (path.Property is null)
            {
                type = rootType;
                return true;
            }

            type = GetPropertyPathTypeForNarrowing(state, path, rootType, out var exists);
            return exists;
        }

        type = null!;
        return false;
    }

    private static bool ContainsNullish(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "null" or "undefined" } => true,
            UnionType union => union.Types.Any(ContainsNullish),
            TypeParameterType { Constraint: not null } parameter => ContainsNullish(parameter.Constraint),
            _ => false,
        };
    }

    private static bool ContainsVoid(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "void" } => true,
            UnionType union => union.Types.Any(ContainsVoid),
            TypeParameterType { Constraint: not null } parameter => ContainsVoid(parameter.Constraint),
            _ => false,
        };
    }

    private void ApplyEqualityNarrowing(FlowState state, BinaryExpressionSyntax binary, bool conditionTrue)
    {
        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        var equal = conditionTrue == isEquality;
        var leftIsBoolean = TryGetBooleanComparisonLiteral(binary.Left, out var leftBoolean);
        var rightIsBoolean = TryGetBooleanComparisonLiteral(binary.Right, out var rightBoolean);
        if ((leftIsBoolean &&
             IsBooleanComparisonTarget(binary.Right) &&
             ContainsNarrowingConditionAlias(binary.Right)) ||
            (rightIsBoolean &&
             IsBooleanComparisonTarget(binary.Left) &&
             ContainsNarrowingConditionAlias(binary.Left)))
        {
            var literalValue = leftIsBoolean ? leftBoolean : rightBoolean;
            var targetExpression = leftIsBoolean ? binary.Right : binary.Left;
            // Provenance: pinned typescript-go internal/checker/flow.go
            // narrowTypeByBooleanComparison delegates to narrowType on the non-literal operand,
            // which inlines stable const conditional aliases before applying the original condition.
            var targetBranchTrue = conditionTrue != literalValue != isEquality;
            ApplyNarrowing(state, targetExpression, targetBranchTrue);
            return;
        }

        if (TryApplyConstructorNarrowing(state, binary, isEquality, conditionTrue))
        {
            return;
        }

        if (TryUnwrapTypeof(binary.Left, out var typeofOperand))
        {
            if (TryGetTypeofLiteral(binary.Right, out var kind))
            {
                ApplyNarrowingToPath(state, typeofOperand, (type, keep) => NarrowTypeForTypeof(type, kind, keep), equal);
            }

            return;
        }

        if (TryUnwrapTypeof(binary.Right, out typeofOperand))
        {
            if (TryGetTypeofLiteral(binary.Left, out var kind))
            {
                ApplyNarrowingToPath(state, typeofOperand, (type, keep) => NarrowTypeForTypeof(type, kind, keep), equal);
            }

            return;
        }

        var loose = binary.OperatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        var leftIsValue = TryEvalComparisonValue(binary.Left, out var leftValue);
        var rightIsValue = TryEvalComparisonValue(binary.Right, out var rightValue);
        if (leftIsValue && !rightIsValue)
        {
            var rightIsOptionalChain = IsOptionalChainParticipant(binary.Right);
            var removesOptionalNullish = rightIsOptionalChain &&
                OptionalChainContainmentRemovesNullish(binary.OperatorToken, conditionTrue, leftValue);
            if (removesOptionalNullish)
            {
                NarrowOptionalChainReceivers(state, binary.Right);
            }

            if (!rightIsOptionalChain || !IsNullishType(leftValue) || removesOptionalNullish)
            {
                ApplyNarrowingToPath(state, binary.Right, (type, keep) => NarrowTypeForEquality(type, leftValue, keep, loose), equal);
            }

            return;
        }

        if (rightIsValue && !leftIsValue)
        {
            var leftIsOptionalChain = IsOptionalChainParticipant(binary.Left);
            var removesOptionalNullish = leftIsOptionalChain &&
                OptionalChainContainmentRemovesNullish(binary.OperatorToken, conditionTrue, rightValue);
            if (removesOptionalNullish)
            {
                NarrowOptionalChainReceivers(state, binary.Left);
            }

            if (!leftIsOptionalChain || !IsNullishType(rightValue) || removesOptionalNullish)
            {
                ApplyNarrowingToPath(state, binary.Left, (type, keep) => NarrowTypeForEquality(type, rightValue, keep, loose), equal);
            }

            return;
        }

        if (equal &&
            TryGetFlowExpressionType(state, binary.Left, out var leftType) &&
            TryGetFlowExpressionType(state, binary.Right, out var rightType))
        {
            var leftOptionalChain = IsOptionalChainParticipant(binary.Left);
            var rightOptionalChain = IsOptionalChainParticipant(binary.Right);
            if (!leftOptionalChain || (!rightOptionalChain && !ContainsNullish(rightType)))
            {
                ApplyNarrowingToPath(
                    state,
                    binary.Left,
                    (type, _) => NarrowTypeAgainstOtherType(type, rightType, loose),
                    truthy: true);
            }

            if (!rightOptionalChain || (!leftOptionalChain && !ContainsNullish(leftType)))
            {
                ApplyNarrowingToPath(
                    state,
                    binary.Right,
                    (type, _) => NarrowTypeAgainstOtherType(type, leftType, loose),
                    truthy: true);
            }

            return;
        }

        // Equality with a value whose type is definitely non-nullish narrows the other
        // flow-tracked operand in the equal branch, including non-literal comparisons such
        // as `getDocumentElement(element) === rawOffsetParent`.
        if (equal &&
            TryGetStructuralFlowPath(binary.Left, out var leftPath) &&
            leftPath.Root is not null &&
            !TryGetStructuralFlowPath(binary.Right, out _) &&
            IsExpressionDefinitelyNonNull(state, binary.Right))
        {
            ApplyNarrowingToPath(state, binary.Left, (type, _) => RemoveNullish(type), truthy: true);
        }

        if (equal &&
            TryGetStructuralFlowPath(binary.Right, out var rightPath) &&
            rightPath.Root is not null &&
            !TryGetStructuralFlowPath(binary.Left, out _) &&
            IsExpressionDefinitelyNonNull(state, binary.Left))
        {
            ApplyNarrowingToPath(state, binary.Right, (type, _) => RemoveNullish(type), truthy: true);
        }
    }

    private static bool TryGetBooleanComparisonLiteral(ExpressionSyntax expression, out bool value)
    {
        expression = UnwrapParentheses(expression);
        if (expression is LiteralExpressionSyntax literal &&
            literal.Kind is SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression)
        {
            value = literal.Kind == SyntaxKind.TrueLiteralExpression;
            return true;
        }

        value = false;
        return false;
    }

    private static bool IsBooleanComparisonTarget(ExpressionSyntax expression) =>
        UnwrapParentheses(expression) is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax);

    private bool ContainsNarrowingConditionAlias(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                return TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                    _narrowingConditionAliases.ContainsKey(symbol);
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated:
                return ContainsNarrowingConditionAlias(negated.Operand);
            case BinaryExpressionSyntax binary:
                return ContainsNarrowingConditionAlias(binary.Left) ||
                    ContainsNarrowingConditionAlias(binary.Right);
            default:
                return false;
        }
    }

    // Provenance: pinned typescript-go internal/checker/flow.go
    // isMatchingConstructorReference / narrowTypeByConstructor / isConstructedBy.
    // Comparing `value.constructor` with a constructor narrows the value in the branch where
    // the comparison is definitely true; an inequality does not exclude the constructor.
    private bool TryApplyConstructorNarrowing(
        FlowState state,
        BinaryExpressionSyntax binary,
        bool isEquality,
        bool conditionTrue)
    {
        if (conditionTrue != isEquality)
        {
            return false;
        }

        ExpressionSyntax? target = null;
        ExpressionSyntax? constructorExpression = null;
        if (TryGetConstructorAccessTarget(binary.Left, out var leftTarget))
        {
            target = leftTarget;
            constructorExpression = binary.Right;
        }
        else if (TryGetConstructorAccessTarget(binary.Right, out var rightTarget))
        {
            target = rightTarget;
            constructorExpression = binary.Left;
        }

        if (target is null ||
            constructorExpression is null ||
            !TryGetStructuralFlowPath(target, out var path) ||
            path.Root is null ||
            !TryGetConstructorPrototypeType(state, constructorExpression, out var candidate))
        {
            return false;
        }

        var rootType = GetFlowType(state, path.Root);
        if (path.Property is not null)
        {
            var pathType = GetPropertyPathTypeForNarrowing(state, path, rootType, out var exists);
            if (!exists)
            {
                return false;
            }

            state.Paths.SetNarrowed(path, FilterConstructedBy(pathType, candidate));
            return true;
        }

        var narrowed = FilterConstructedBy(rootType, candidate);
        SetFlowType(state, path.Root, narrowed);
        if (StrictNullChecks &&
            !ContainsUndefined(narrowed) &&
            state.Assigned.TryGetValue(path.Root, out var rootAssigned) &&
            !rootAssigned)
        {
            state.Assigned[path.Root] = true;
        }

        return true;
    }

    private static bool TryGetConstructorAccessTarget(ExpressionSyntax expression, out ExpressionSyntax target)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is PropertyAccessExpressionSyntax propertyAccess &&
            propertyAccess.Name.Value == "constructor")
        {
            target = propertyAccess.Expression;
            return true;
        }

        if (expression is ElementAccessExpressionSyntax elementAccess &&
            elementAccess.ArgumentExpression is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } literal &&
            literal.CookedValue == "constructor")
        {
            target = elementAccess.Expression;
            return true;
        }

        target = expression;
        return false;
    }

    private bool TryGetConstructorPrototypeType(
        FlowState state,
        ExpressionSyntax constructorExpression,
        out TsType candidateType)
    {
        candidateType = PrimitiveType.Any;
        var previousFlow = _flow;
        _flow = state.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            var constructorType = TypeRelations.Materialize(CheckExpression(constructorExpression));
            if (constructorType is PrimitiveType { DisplayName: "any" or "unknown" } or ErrorType ||
                !IsFunctionOrConstructorLikeType(constructorType))
            {
                return false;
            }

            if (!TryGetPropertyType(constructorType, "prototype", out var prototypeType))
            {
                return false;
            }

            candidateType = TypeRelations.Materialize(prototypeType);
            return !candidateType.IsAny &&
                candidateType is not PrimitiveType { DisplayName: "object" } &&
                !IsGlobalObjectOrFunctionInstance(candidateType);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go isFunctionType and
    // isConstructorType. A callable intersection is not a function type for constructor
    // narrowing unless it also supplies a construct signature.
    private static bool IsFunctionOrConstructorLikeType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            FunctionType or ConstructorType => true,
            ObjectType objectType =>
                objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0,
            IntersectionType intersection =>
                TryCollectConstructSignatures(intersection, out _),
            _ => false,
        };
    }

    private TsType FilterConstructedBy(TsType rawType, TsType candidateType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny)
        {
            return candidateType;
        }

        if (type is UnionType union)
        {
            var kept = new List<TsType>();
            foreach (var member in FlattenUnionMembers(union))
            {
                if (IsConstructedBy(member, candidateType))
                {
                    kept.Add(member);
                }
            }

            return kept.Count switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        return IsConstructedBy(type, candidateType) ? type : PrimitiveType.Never;
    }

    private bool IsConstructedBy(TsType rawType, TsType candidateType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny)
        {
            return true;
        }

        var sourceClass = GetExplicitClassSymbol(type);
        var candidateClass = GetExplicitClassSymbol(candidateType);
        if (sourceClass is not null || candidateClass is not null)
        {
            return sourceClass is not null &&
                candidateClass is not null &&
                AreSameClassSymbol(sourceClass, candidateClass);
        }

        if (TypeRelations.IsAssignableTo(type, candidateType))
        {
            return true;
        }

        var wrapperName = type is PrimitiveType { DisplayName: "string" or "number" or "boolean" or "symbol" or "bigint" or "object" } primitive
            ? primitive.DisplayName switch
            {
                "string" => "String",
                "number" => "Number",
                "boolean" => "Boolean",
                "symbol" => "Symbol",
                "bigint" => "BigInt",
                _ => "Object",
            }
            : null;
        return wrapperName is not null &&
            (candidateType.DisplayName == wrapperName || candidateType.DisplayName.StartsWith(wrapperName + "<", StringComparison.Ordinal));
    }

    private bool IsExpressionDefinitelyNonNull(FlowState state, ExpressionSyntax expression)
    {
        var previousFlow = _flow;
        _flow = state.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            var type = TypeRelations.Materialize(CheckExpression(expression));
            return type is not ErrorType and not PrimitiveType { IsAny: true } &&
                type is not PrimitiveType { DisplayName: "unknown" } &&
                !ContainsNullish(type);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private void ApplyInstanceofNarrowing(FlowState state, BinaryExpressionSyntax binary, bool conditionTrue)
    {
        if (!TryGetInstanceofTargetType(state, binary.Right, out var instanceType))
        {
            return;
        }

        instanceType = TypeRelations.Materialize(instanceType);
        if (!IsUsableInstanceofTarget(instanceType) ||
            !conditionTrue && !CanNarrowInstanceofFalseBranch(instanceType))
        {
            return;
        }

        ApplyNarrowingToPath(
            state,
            binary.Left,
            (type, keep) => NarrowTypeForInstanceof(type, instanceType, keep),
            conditionTrue);
    }

    private bool TryGetInstanceofTargetType(FlowState state, ExpressionSyntax expression, out TsType instanceType)
    {
        expression = UnwrapParentheses(expression);
        TsType? constructorType;
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            constructorType = symbol.Type;
        }
        else
        {
            // The condition was already checked normally. Reuse the expression checker for
            // qualified constructors while keeping flow and diagnostics untouched by this probe.
            var previousFlow = _flow;
            _flow = state.Clone();
            _diagnosticSuppressionDepth++;
            try
            {
                constructorType = CheckExpression(expression);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
                _flow = previousFlow;
            }
        }

        return TryGetInstanceofInstanceType(constructorType, out instanceType);
    }

    // Provenance: pinned typescript-go internal/checker/flow.go getInstanceType and mapType.
    // mapType distributes over union constructors, so each constituent first takes its non-any
    // apparent prototype and only falls back to that constituent's construct signatures.
    private bool TryGetInstanceofInstanceType(TsType rawConstructor, out TsType instanceType)
    {
        var constructorType = TypeRelations.Materialize(rawConstructor);
        if (constructorType is UnionType constructorUnion)
        {
            var mapped = new List<TsType>(constructorUnion.Types.Count);
            foreach (var member in constructorUnion.Types)
            {
                if (!TryGetInstanceofInstanceType(member, out var memberInstance))
                {
                    instanceType = null!;
                    return false;
                }

                mapped.Add(memberInstance);
            }

            if (mapped.Count == 0)
            {
                instanceType = null!;
                return false;
            }

            instanceType = CombineFlowTypes(mapped);
            return IsUsableInstanceofTarget(instanceType);
        }

        if (TryGetPropertyType(constructorType, "prototype", out var prototypeType))
        {
            prototypeType = TypeRelations.Materialize(prototypeType);
            if (!prototypeType.IsAny)
            {
                instanceType = prototypeType;
                return IsUsableInstanceofTarget(prototypeType);
            }
        }

        if (constructorType is TypeParameterType { Constraint: not null } constrained)
        {
            return TryGetInstanceofInstanceType(constrained.Constraint, out instanceType);
        }

        if (TryCollectConstructSignatures(constructorType, out var signatures))
        {
            var constructed = signatures
                .Select(GetErasedConstructorInstanceType)
                .Where(IsUsableInstanceofTarget)
                .ToArray();
            if (constructed.Length > 0)
            {
                instanceType = CombineFlowTypes(constructed);
                return true;
            }
        }

        instanceType = null!;
        return false;
    }

    private static TsType GetErasedConstructorInstanceType(ConstructorType constructor)
    {
        if (constructor.TypeParameters.Count == 0)
        {
            return constructor.InstanceType;
        }

        var substitutions = new Dictionary<object, TsType>(constructor.TypeParameters.Count);
        foreach (var parameter in constructor.TypeParameters)
        {
            substitutions[parameter.Identity] = PrimitiveType.Any;
        }

        return TypeRelations.Substitute(constructor.InstanceType, substitutions);
    }

    private static bool IsUsableInstanceofTarget(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ErrorType or DeferredType => false,
            PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" or "never" } => false,
            TypeParameterType { Constraint: not null } constrained => IsUsableInstanceofTarget(constrained.Constraint),
            TypeParameterType => false,
            UnionType union => union.Types.Any(IsUsableInstanceofTarget),
            IntersectionType intersection => intersection.Types.Count > 0 && intersection.Types.Any(IsUsableInstanceofTarget),
            _ => type.IsObjectLike,
        };
    }

    private static bool CanNarrowInstanceofFalseBranch(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType obj => obj.Name is not null || obj.AliasDisplayName is not null ||
                obj.Properties.Count > 0 || obj.IndexSignatures.Count > 0 ||
                obj.CallSignatures.Count > 0 || obj.ConstructSignatures.Count > 0,
            ArrayType or TupleType or FunctionType => true,
            TypeParameterType { Constraint: not null } constrained => CanNarrowInstanceofFalseBranch(constrained.Constraint),
            _ => false,
        };
    }

    // Mirrors narrowTypeByInstanceof in the pinned typescript-go flow checker: keep the most
    // specific directly related union constituent in the true branch, and exclude constituents
    // derived from the instance type in the false branch. Class identity comes first so a base
    // class or an equally shaped class is not structurally misclassified as a subclass.
    private TsType NarrowTypeForInstanceof(TsType rawType, TsType rawInstanceType, bool whenTrue)
    {
        var type = TypeRelations.Materialize(rawType);
        var instanceType = TypeRelations.Materialize(rawInstanceType);
        if (!IsUsableInstanceofTarget(instanceType) || type is ErrorType or DeferredType)
        {
            return type;
        }

        // Provenance: pinned typescript-go internal/checker/flow.go narrowTypeByInstanceof.
        // The false branch only filters when the candidate is a non-empty object type; unions
        // (including optional-prototype P | undefined) do not filter the false branch.
        if (!whenTrue && !CanNarrowInstanceofFalseBranch(instanceType))
        {
            return type;
        }

        if (type.IsNever)
        {
            return type;
        }

        if (type.IsAny)
        {
            if (!whenTrue || IsGlobalObjectOrFunctionInstance(instanceType))
            {
                return type;
            }

            return instanceType;
        }

        if (type is PrimitiveType { DisplayName: "unknown" })
        {
            return whenTrue ? instanceType : type;
        }

        if (type is UnionType union)
        {
            if (!whenTrue)
            {
                var remaining = new List<TsType>();
                foreach (var member in union.Types)
                {
                    var narrowedMember = NarrowTypeForInstanceof(member, instanceType, whenTrue: false);
                    if (!narrowedMember.IsNever)
                    {
                        remaining.Add(narrowedMember);
                    }
                }

                return CombineFlowTypes(remaining);
            }

            var matched = new List<TsType>();
            var parameterFallback = new List<TsType>();
            IReadOnlyList<TsType> targetMembers = instanceType is UnionType targetUnion
                ? targetUnion.Types
                : [instanceType];
            foreach (var targetMember in targetMembers)
            {
                if (!IsUsableInstanceofTarget(targetMember))
                {
                    continue;
                }

                foreach (var member in union.Types)
                {
                    if (member is UnionType)
                    {
                        var narrowedMember = NarrowTypeForInstanceof(member, targetMember, whenTrue: true);
                        if (!narrowedMember.IsNever)
                        {
                            matched.Add(narrowedMember);
                        }

                        continue;
                    }

                    switch (GetInstanceofRelation(member, targetMember))
                    {
                        case InstanceofRelation.MemberDerivedFromTarget:
                            matched.Add(member);
                            break;
                        case InstanceofRelation.TargetDerivedFromMember:
                        case InstanceofRelation.Equivalent:
                            matched.Add(targetMember);
                            break;
                        default:
                            if (member is TypeParameterType)
                            {
                                var narrowedMember = NarrowTypeForInstanceof(member, targetMember, whenTrue: true);
                                if (!narrowedMember.IsNever)
                                {
                                    parameterFallback.Add(narrowedMember);
                                }
                            }

                            break;
                    }
                }
            }

            return matched.Count > 0
                ? CombineFlowTypes(matched)
                : parameterFallback.Count > 0
                    ? CombineFlowTypes(parameterFallback)
                    : PrimitiveType.Never;
        }

        if (type is TypeParameterType parameter)
        {
            if (parameter.Constraint is not null)
            {
                var narrowedConstraint = NarrowTypeForInstanceof(parameter.Constraint, instanceType, whenTrue);
                if (narrowedConstraint.IsNever)
                {
                    return narrowedConstraint;
                }

                return FlowTypesMatch(narrowedConstraint, parameter.Constraint)
                    ? type
                    : parameter.Narrow(narrowedConstraint);
            }

            return whenTrue ? CreateInstanceofIntersection(type, instanceType) : type;
        }

        if (instanceType is UnionType instanceUnion)
        {
            var matched = new List<TsType>();
            var parameterFallback = new List<TsType>();
            foreach (var targetMember in instanceUnion.Types)
            {
                if (!IsUsableInstanceofTarget(targetMember))
                {
                    continue;
                }

                switch (GetInstanceofRelation(type, targetMember))
                {
                    case InstanceofRelation.MemberDerivedFromTarget:
                        matched.Add(type);
                        break;
                    case InstanceofRelation.TargetDerivedFromMember:
                    case InstanceofRelation.Equivalent:
                        matched.Add(targetMember);
                        break;
                    default:
                        if (type is TypeParameterType)
                        {
                            var narrowedMember = NarrowTypeForInstanceof(type, targetMember, whenTrue: true);
                            if (!narrowedMember.IsNever)
                            {
                                parameterFallback.Add(narrowedMember);
                            }
                        }

                        break;
                }
            }

            if (matched.Count > 0)
            {
                return CombineFlowTypes(matched);
            }

            if (parameterFallback.Count > 0)
            {
                return CombineFlowTypes(parameterFallback);
            }

            return CreateInstanceofIntersection(type, instanceType);
        }

        var relation = GetInstanceofRelation(type, instanceType);
        if (!whenTrue)
        {
            return relation == InstanceofRelation.MemberDerivedFromTarget ? PrimitiveType.Never : type;
        }

        return relation switch
        {
            InstanceofRelation.MemberDerivedFromTarget => type,
            InstanceofRelation.TargetDerivedFromMember or InstanceofRelation.Equivalent => instanceType,
            _ => CreateInstanceofIntersection(type, instanceType),
        };
    }

    private static TsType CreateInstanceofIntersection(TsType left, TsType right)
    {
        var intersection = IntersectFlowTypes(left, right);
        if (intersection is IntersectionType normalized &&
            TryGetConflictingRequiredProperty(normalized, out var conflictingPropertyName))
        {
            return new ReducedIntersectionNeverType(normalized, conflictingPropertyName);
        }

        return intersection;
    }

    /// <summary>
    /// Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    /// internal/checker/checker.go getReducedType / isDiscriminantWithNeverType /
    /// elaborateNeverIntersection. Carries the unreduced intersection and conflicting property
    /// when an instanceof intersection has to behave as <c>never</c>, while keeping all existing
    /// IsNever flow and relation behavior.
    /// </summary>
    private sealed class ReducedIntersectionNeverType(
        IntersectionType intersection,
        string conflictingPropertyName) : TsType
    {
        public IntersectionType Intersection { get; } = intersection;

        public string ConflictingPropertyName { get; } = conflictingPropertyName;

        public override string DisplayName => PrimitiveType.Never.DisplayName;

        public override bool IsNever => true;
    }

    private static TsType CanonicalizeReducedNever(TsType type) =>
        type is ReducedIntersectionNeverType ? PrimitiveType.Never : type;

    private static bool TryGetConflictingRequiredProperty(
        IntersectionType intersection,
        out string conflictingPropertyName)
    {
        var constituents = intersection.Types
            .Select(TypeRelations.Materialize)
            .OfType<ObjectType>()
            .ToArray();
        for (var i = 0; i < constituents.Length; i++)
        {
            foreach (var property in constituents[i].Properties)
            {
                if (property.IsOptional)
                {
                    continue;
                }

                for (var j = i + 1; j < constituents.Length; j++)
                {
                    var other = constituents[j].Properties.FirstOrDefault(
                        candidate => candidate.Name == property.Name);
                    if (other is not null &&
                        !other.IsOptional &&
                        AreDisjointFlowPropertyTypes(property.Type, other.Type))
                    {
                        conflictingPropertyName = property.Name;
                        return true;
                    }
                }
            }
        }

        conflictingPropertyName = string.Empty;
        return false;
    }

    private static bool AreDisjointFlowPropertyTypes(TsType left, TsType right)
    {
        var leftType = TypeRelations.Materialize(left);
        var rightType = TypeRelations.Materialize(right);
        if (FlowTypesMatch(leftType, rightType))
        {
            return false;
        }

        var combined = IntersectFlowTypes(leftType, rightType);
        return IsFlowNeverType(combined) ||
            combined is IntersectionType intersection &&
            IsDisjointPredicateIntersection(intersection.Types);
    }

    private enum InstanceofRelation
    {
        Unrelated,
        MemberDerivedFromTarget,
        TargetDerivedFromMember,
        Equivalent,
    }

    private InstanceofRelation GetInstanceofRelation(TsType rawMember, TsType rawTarget)
    {
        var member = TypeRelations.Materialize(rawMember);
        var target = TypeRelations.Materialize(rawTarget);
        var memberClass = GetObjectClassSymbol(member);
        var targetClass = GetObjectClassSymbol(target);
        if (memberClass is not null && targetClass is not null)
        {
            if (AreSameClassSymbol(memberClass, targetClass))
            {
                // Generic instantiations of the same class are instances of that constructor.
                return InstanceofRelation.MemberDerivedFromTarget;
            }

            var memberDerivation = GetClassDerivation(
                memberClass,
                targetClass,
                new HashSet<ClassDeclarationSyntax>(ReferenceEqualityComparer.Instance));
            if (memberDerivation == ClassDerivation.Derived)
            {
                return InstanceofRelation.MemberDerivedFromTarget;
            }

            var targetDerivation = GetClassDerivation(
                targetClass,
                memberClass,
                new HashSet<ClassDeclarationSyntax>(ReferenceEqualityComparer.Instance));
            if (targetDerivation == ClassDerivation.Derived)
            {
                return InstanceofRelation.TargetDerivedFromMember;
            }

            // Only definite derivation results establish the relation here. When either
            // heritage graph contains an unmodeled/dynamic base, retain the structural
            // assignability fallback used for those declarations.
            if (memberDerivation != ClassDerivation.Unknown &&
                targetDerivation != ClassDerivation.Unknown)
            {
                return InstanceofRelation.Unrelated;
            }
        }

        var memberInterface = GetObjectInterfaceSymbol(member);
        var targetInterface = GetObjectInterfaceSymbol(target);
        if (memberInterface is not null && targetInterface is not null)
        {
            if (AreSameInterfaceSymbol(memberInterface, targetInterface))
            {
                return InstanceofRelation.MemberDerivedFromTarget;
            }

            var memberDerivation = GetInterfaceDerivation(
                memberInterface,
                member,
                targetInterface,
                new HashSet<InterfaceDeclarationSyntax>(ReferenceEqualityComparer.Instance));
            if (memberDerivation == ClassDerivation.Derived)
            {
                return InstanceofRelation.MemberDerivedFromTarget;
            }

            var targetDerivation = GetInterfaceDerivation(
                targetInterface,
                target,
                memberInterface,
                new HashSet<InterfaceDeclarationSyntax>(ReferenceEqualityComparer.Instance));
            if (targetDerivation == ClassDerivation.Derived)
            {
                return InstanceofRelation.TargetDerivedFromMember;
            }

            if (memberDerivation != ClassDerivation.Unknown &&
                targetDerivation != ClassDerivation.Unknown)
            {
                return InstanceofRelation.Unrelated;
            }
        }

        if (memberClass is null && targetClass is null &&
            memberInterface is null && targetInterface is null)
        {
            var memberBaseName = GetInstanceofBaseName(member);
            var targetBaseName = GetInstanceofBaseName(target);
            if (memberBaseName is not null &&
                string.Equals(memberBaseName, targetBaseName, StringComparison.Ordinal))
            {
                return InstanceofRelation.MemberDerivedFromTarget;
            }
        }

        var memberToTarget = TypeRelations.IsAssignableTo(member, target);
        var targetToMember = TypeRelations.IsAssignableTo(target, member);
        if (memberToTarget && !targetToMember)
        {
            return InstanceofRelation.MemberDerivedFromTarget;
        }

        if (targetToMember && !memberToTarget)
        {
            return InstanceofRelation.TargetDerivedFromMember;
        }

        return memberToTarget ? InstanceofRelation.Equivalent : InstanceofRelation.Unrelated;
    }

    private enum ClassDerivation
    {
        Unknown,
        Derived,
        Unrelated,
    }

    private ClassSymbol? GetObjectClassSymbol(TsType type)
    {
        return GetExplicitClassSymbol(type);
    }

    private static InterfaceSymbol? GetObjectInterfaceSymbol(TsType rawType)
    {
        if (TypeRelations.Materialize(rawType) is not ObjectType objectType)
        {
            return null;
        }

        return objectType.InstantiationIdentity?.Symbol as InterfaceSymbol ??
            objectType.GenericSymbol as InterfaceSymbol;
    }

    private ClassDerivation GetInterfaceDerivation(
        InterfaceSymbol interfaceSymbol,
        TsType instanceType,
        InterfaceSymbol targetInterface,
        HashSet<InterfaceDeclarationSyntax> active)
    {
        // Provenance: pinned typescript-go internal/checker/relater.go isTypeDerivedFrom.
        // Object `instanceof` narrowing follows declared symbol inheritance instead of a bare
        // display name, which otherwise collides across namespaces.
        if (AreSameInterfaceSymbol(interfaceSymbol, targetInterface))
        {
            return ClassDerivation.Derived;
        }

        if (!active.Add(interfaceSymbol.Declaration))
        {
            return ClassDerivation.Unknown;
        }

        var environment = TypeRelations.Materialize(instanceType) is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : interfaceSymbol.Resolver.CreateTypeArgumentMap(interfaceSymbol.EffectiveTypeParameters);
        var hasUnknownClause = false;
        foreach (var heritage in interfaceSymbol.Declaration.Extends)
        {
            var resolvedBase = TypeRelations.Materialize(
                interfaceSymbol.Resolver.ResolveInterfaceHeritageType(
                    interfaceSymbol.Declaration,
                    heritage,
                    environment));
            if (resolvedBase is IntersectionType intersection)
            {
                foreach (var member in intersection.Types)
                {
                    var memberInterface = GetObjectInterfaceSymbol(member);
                    if (memberInterface is null)
                    {
                        hasUnknownClause = true;
                        continue;
                    }

                    var memberDerivation = GetInterfaceDerivation(
                        memberInterface,
                        member,
                        targetInterface,
                        active);
                    if (memberDerivation == ClassDerivation.Derived)
                    {
                        return ClassDerivation.Derived;
                    }

                    if (memberDerivation == ClassDerivation.Unknown)
                    {
                        hasUnknownClause = true;
                    }
                }

                continue;
            }

            var baseInterface = GetObjectInterfaceSymbol(resolvedBase);
            if (baseInterface is null)
            {
                hasUnknownClause = true;
                continue;
            }

            var baseDerivation = GetInterfaceDerivation(
                baseInterface,
                resolvedBase,
                targetInterface,
                active);
            if (baseDerivation == ClassDerivation.Derived)
            {
                return ClassDerivation.Derived;
            }

            if (baseDerivation == ClassDerivation.Unknown)
            {
                hasUnknownClause = true;
            }
        }

        return hasUnknownClause ? ClassDerivation.Unknown : ClassDerivation.Unrelated;
    }

    private ClassDerivation GetClassDerivation(
        ClassSymbol classSymbol,
        ClassSymbol targetClass,
        HashSet<ClassDeclarationSyntax> active)
    {
        return GetClassDerivation(classSymbol.Declaration, targetClass.Declaration, active);
    }

    private ClassDerivation GetClassDerivation(
        ClassDeclarationSyntax declaration,
        ClassDeclarationSyntax targetDeclaration,
        HashSet<ClassDeclarationSyntax> active)
    {
        if (ReferenceEquals(declaration, targetDeclaration))
        {
            return ClassDerivation.Derived;
        }

        if (!active.Add(declaration))
        {
            return ClassDerivation.Unknown;
        }

        if (!TryGetClassHeritageDeclarationInfo(declaration, out _, out var info))
        {
            return declaration.HeritageClauses.Any(static clause =>
                clause.Token == SyntaxKind.ExtendsKeyword && clause.Types.Count > 0)
                ? ClassDerivation.Unknown
                : ClassDerivation.Unrelated;
        }

        var hasUnknownClause = false;
        foreach (var baseInfo in info.Bases)
        {
            var baseDeclaration = baseInfo.TargetClass ?? baseInfo.TargetClassSymbol?.Declaration;
            if (baseDeclaration is null)
            {
                hasUnknownClause = true;
                continue;
            }

            var baseDerivation = GetClassDerivation(baseDeclaration, targetDeclaration, active);
            if (baseDerivation == ClassDerivation.Derived)
            {
                return ClassDerivation.Derived;
            }

            if (baseDerivation == ClassDerivation.Unknown)
            {
                hasUnknownClause = true;
            }
        }

        return hasUnknownClause ? ClassDerivation.Unknown : ClassDerivation.Unrelated;
    }

    private bool TryGetClassHeritageDeclarationInfo(
        ClassDeclarationSyntax declaration,
        out Checker owner,
        out ClassHeritageDeclarationInfo info)
    {
        owner = GetClassDeclarationOwnerChecker(declaration);
        owner.PrepareClassHeritageDeclarations();
        if (owner._classHeritageDeclarations?.TryGetValue(declaration, out info!) == true)
        {
            return true;
        }

        if (!ReferenceEquals(owner, this))
        {
            owner = this;
            PrepareClassHeritageDeclarations();
            if (_classHeritageDeclarations?.TryGetValue(declaration, out info!) == true)
            {
                return true;
            }
        }

        info = null!;
        return false;
    }

    private Checker GetClassDeclarationOwnerChecker(ClassDeclarationSyntax declaration)
    {
        if (_linkContext?.GetModule(declaration.Source.FilePath)?.Checker is { } moduleChecker)
        {
            return moduleChecker;
        }

        return this;
    }

    private static bool AreSameClassSymbol(ClassSymbol left, ClassSymbol right) =>
        ReferenceEquals(left, right) || ReferenceEquals(left.Declaration, right.Declaration);

    private static bool AreSameInterfaceSymbol(InterfaceSymbol left, InterfaceSymbol right) =>
        ReferenceEquals(left, right) || ReferenceEquals(left.Declaration, right.Declaration);

    private static ClassSymbol? GetExplicitClassSymbol(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is not ObjectType objectType)
        {
            return null;
        }

        if (objectType.InstantiationIdentity?.Symbol is ClassSymbol identityClass)
        {
            return identityClass;
        }

        return objectType.GenericSymbol as ClassSymbol;
    }

    private static string? GetInstanceofBaseName(TsType type) =>
        TypeRelations.Materialize(type) switch
        {
            ObjectType { Name: { } name } => GetGenericBaseName(name),
            ObjectType { AliasDisplayName: { } alias } => GetGenericBaseName(alias),
            _ => null,
        };

    private static string GetGenericBaseName(string name)
    {
        var genericStart = name.IndexOf('<');
        return genericStart < 0 ? name : name[..genericStart];
    }

    private bool IsGlobalObjectOrFunctionInstance(TsType type)
    {
        if (TypeRelations.Materialize(type) is not ObjectType objectType ||
            GetExplicitClassSymbol(objectType) is not null ||
            objectType.GenericSymbol is not TypeSymbol typeSymbol)
        {
            return false;
        }

        return IsGlobalLibraryBuiltinSymbol(typeSymbol, "Object") ||
            IsGlobalLibraryBuiltinSymbol(typeSymbol, "Function");
    }

    private bool IsGlobalLibraryBuiltinSymbol(TypeSymbol symbol, string name)
    {
        symbol = UnwrapImportedTypeSymbolForFlow(symbol);
        // Avoid touching the lazy bundled-library cache from parallel read-only module
        // workers. Bundled provenance is only a safety gate; the identity check below still
        // compares the resolved global built-in symbol/declarations.
        if (!HasBundledLibraryDeclaration(symbol) ||
            _libraries is null ||
            !_libraries.TryGetType(name, out var builtin))
        {
            return false;
        }

        builtin = UnwrapImportedTypeSymbolForFlow(builtin);
        if (ReferenceEquals(symbol, builtin))
        {
            return true;
        }

        if (symbol is InterfaceSymbol symbolInterface && builtin is InterfaceSymbol builtinInterface)
        {
            foreach (var symbolDeclaration in symbolInterface.AllDeclarations)
            {
                foreach (var builtinDeclaration in builtinInterface.AllDeclarations)
                {
                    if (ReferenceEquals(symbolDeclaration.Declaration, builtinDeclaration.Declaration))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        return symbol is ClassSymbol symbolClass &&
            builtin is ClassSymbol builtinClass &&
            ReferenceEquals(symbolClass.Declaration, builtinClass.Declaration);
    }

    private static bool HasBundledLibraryDeclaration(TypeSymbol symbol) => symbol switch
    {
        InterfaceSymbol interfaceSymbol => interfaceSymbol.AllDeclarations.Any(static declaration =>
            declaration.Declaration.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal)),
        ClassSymbol classSymbol => classSymbol.Declaration.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal),
        _ => false,
    };

    private static TypeSymbol UnwrapImportedTypeSymbolForFlow(TypeSymbol symbol)
    {
        for (var depth = 0; depth < 16 && symbol is ImportedTypeSymbol imported; depth++)
        {
            var result = imported.LookupTarget();
            if (result.Status != ExportLookupStatus.Found ||
                result.Binding?.TypeSymbol is not { } resolved)
            {
                break;
            }

            symbol = resolved;
        }

        return symbol;
    }

    private static TsType CombineFlowTypes(IReadOnlyList<TsType> types)
    {
        if (types.Count == 1)
        {
            return types[0];
        }

        var nonNever = types
            .Where(static type => !type.IsNever)
            .Select(CanonicalizeReducedNever)
            .ToArray();
        if (nonNever.Length > 1)
        {
            var hasBoolean = false;
            var hasTrue = false;
            var hasFalse = false;
            foreach (var member in nonNever)
            {
                var materialized = TypeRelations.Materialize(member);
                if (materialized is PrimitiveType { DisplayName: "boolean" })
                {
                    hasBoolean = true;
                }
                else if (materialized is LiteralType { BaseType.DisplayName: "boolean" } literal)
                {
                    hasTrue |= literal.DisplayName == "true";
                    hasFalse |= literal.DisplayName == "false";
                }
            }

            if (hasBoolean || hasTrue && hasFalse)
            {
                var collapsed = new List<TsType>(nonNever.Length);
                var addedBoolean = false;
                foreach (var member in nonNever)
                {
                    var materialized = TypeRelations.Materialize(member);
                    if (materialized is PrimitiveType { DisplayName: "boolean" } ||
                        materialized is LiteralType { BaseType.DisplayName: "boolean" })
                    {
                        if (!addedBoolean)
                        {
                            collapsed.Add(PrimitiveType.Boolean);
                            addedBoolean = true;
                        }

                        continue;
                    }

                    collapsed.Add(member);
                }

                nonNever = collapsed.ToArray();
            }
        }

        return nonNever.Length switch
        {
            0 => PrimitiveType.Never,
            1 => nonNever[0],
            _ => new UnionType(nonNever),
        };
    }

    private void ApplySwitchCaseNarrowing(
        FlowState state,
        ExpressionSyntax discriminant,
        TsType caseValue,
        bool equal,
        ExpressionSyntax? caseExpression = null)
    {
        if (caseExpression is not null &&
            TryUnwrapTypeof(discriminant, out var typeofOperand) &&
            TryGetTypeofLiteral(caseExpression, out var typeofKind))
        {
            ApplyNarrowingToPath(
                state,
                typeofOperand,
                (type, keep) => NarrowTypeForTypeof(type, typeofKind, keep),
                equal);
            return;
        }

        var enumMemberSymbol = caseExpression is null
            ? null
            : TryResolveEnumSymbolForSwitchCase(caseExpression);
        ApplyNarrowingToPath(
            state,
            discriminant,
            (type, keep) => NarrowTypeForEquality(type, caseValue, keep, loose: false, enumMemberSymbol),
            equal,
            enumMemberSymbol);
    }

    private EnumSymbol? TryResolveEnumSymbolForSwitchCase(ExpressionSyntax expression)
    {
        var segments = new List<string>();
        if (!TryCollectSwitchCaseReferenceSegments(expression, segments) || segments.Count < 2)
        {
            return null;
        }

        segments.Reverse();
        return TryResolveEnumSymbolFromReferenceSegments(segments, segments.Count - 1);
    }

    private EnumSymbol? TryResolveEnumSymbolForEntityName(ExpressionSyntax expression)
    {
        var segments = new List<string>();
        if (!TryCollectSwitchCaseReferenceSegments(expression, segments) || segments.Count == 0)
        {
            return null;
        }

        segments.Reverse();
        return TryResolveEnumSymbolFromReferenceSegments(segments, segments.Count);
    }

    private EnumSymbol? TryResolveEnumSymbolFromReferenceSegments(
        List<string> segments,
        int containerLength)
    {
        if (containerLength <= 0 || containerLength > segments.Count)
        {
            return null;
        }

        if (containerLength == 1)
        {
            if (TryLookupValueIncludingGlobals(segments[0], out var directValue) &&
                ResolveEnumSymbolFromValue(directValue) is { } directEnum)
            {
                return directEnum;
            }

            if (TryLookupTypeIncludingGlobals(segments[0], out var directType) &&
                TryResolveEnumSymbolFromTypeSymbol(directType) is { } directTypeEnum)
            {
                return directTypeEnum;
            }

            return null;
        }

        if (_linkContext is not null &&
            TryLookupValueIncludingGlobals(segments[0], out var rootValue))
        {
            if (!rootValue.IsTypeResolved)
            {
                ResolveValueSymbolType(rootValue, topLevel: false);
            }

            var currentBinder = GetModuleNamespaceBinder(rootValue);
            for (var i = 1; currentBinder is not null && i < containerLength; i++)
            {
                var lookup = _linkContext.LookupExport(currentBinder, segments[i]);
                if (lookup.Status != ExportLookupStatus.Found ||
                    lookup.Binding is not { Owner: { } owner, ValueSymbol: { } valueSymbol })
                {
                    break;
                }

                if (i == containerLength - 1)
                {
                    if (owner.Module.Checker.ResolveEnumSymbolFromValue(valueSymbol) is { } namespaceEnum)
                    {
                        return namespaceEnum;
                    }

                    break;
                }

                owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
                currentBinder = GetModuleNamespaceBinder(valueSymbol);
            }
        }

        var namespaceScope = _resolver.FindGlobalNamespaceScope(segments, containerLength - 1);
        if (namespaceScope is null)
        {
            return null;
        }

        var enumName = segments[containerLength - 1];
        if (namespaceScope.ExportedTypes.TryGetValue(enumName, out var exportedType) &&
            TryResolveEnumSymbolFromTypeSymbol(exportedType) is { } typeEnum)
        {
            return typeEnum;
        }

        return namespaceScope.ExportedValues.TryGetValue(enumName, out var exportedValue)
            ? ResolveEnumSymbolFromValue(exportedValue)
            : null;
    }

    private bool TryCollectSwitchCaseReferenceSegments(ExpressionSyntax expression, List<string> segments)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                segments.Add(identifier.Value);
                return true;
            case PropertyAccessExpressionSyntax { IsOptional: false } access when access.Name.Value.Length > 0:
                segments.Add(access.Name.Value);
                return TryCollectSwitchCaseReferenceSegments(access.Expression, segments);
            case ElementAccessExpressionSyntax { IsOptional: false } element when
                TryEvalPropertyKey(element.ArgumentExpression, out var propertyName):
                segments.Add(propertyName);
                return TryCollectSwitchCaseReferenceSegments(element.Expression, segments);
            default:
                return false;
        }
    }

    private EnumSymbol? TryResolveEnumSymbolFromTypeSymbol(TypeSymbol? typeSymbol)
    {
        var visited = new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
        var current = typeSymbol;
        while (current is not null && visited.Add(current))
        {
            if (current is EnumSymbol enumSymbol)
            {
                return enumSymbol;
            }

            if (current is ImportedTypeSymbol imported)
            {
                var lookup = imported.LookupTarget();
                if (lookup.Status == ExportLookupStatus.Found && lookup.Binding is { } binding)
                {
                    if (binding.TypeSymbol is { } targetType)
                    {
                        current = targetType;
                        continue;
                    }

                    if (binding.ValueSymbol is { } targetValue)
                    {
                        return ResolveEnumSymbolFromValue(targetValue);
                    }
                }
            }

            break;
        }

        return null;
    }

    private bool TryEvalComparisonValue(ExpressionSyntax expression, out TsType value)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                value = ResolveLiteral(literal);
                return true;
            case IdentifierExpressionSyntax identifier when identifier.Value == "undefined":
                value = PrimitiveType.Undefined;
                return true;
            case IdentifierExpressionSyntax identifier when identifier.Value == "null":
                value = PrimitiveType.Null;
                return true;
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.VoidKeyword }:
                value = PrimitiveType.Undefined;
                return true;
            case IdentifierExpressionSyntax identifier when TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                symbol.IsConst && symbol.VariableDeclaration?.Initializer is { } initializer:
                if (symbol.Type is LiteralType { BaseType.DisplayName: "symbol" } uniqueSymbolType)
                {
                    value = uniqueSymbolType;
                    return true;
                }

                if (initializer is LiteralExpressionSyntax literalInitializer)
                {
                    value = ResolveLiteral(literalInitializer);
                    return true;
                }

                break;
            case PropertyAccessExpressionSyntax access:
                if (TryResolveEnumMemberComparisonValue(access, access.Name.Value, out value) ||
                    (CanBeEnumContainer(access.Expression) &&
                    TryCheckNominalEnumMemberValue(access, out value)) ||
                    (IsConstObjectReceiver(access.Expression) &&
                    TryCheckConstantLiteralValue(access, out value)))
                {
                    return true;
                }

                break;
            case ElementAccessExpressionSyntax element when
                TryEvalPropertyKey(element.ArgumentExpression, out var memberName):
                if (TryResolveEnumMemberComparisonValue(element, memberName, out value) ||
                    (CanBeEnumContainer(element.Expression) &&
                    TryCheckNominalEnumMemberValue(element, out value)) ||
                    (IsConstObjectReceiver(element.Expression) &&
                    TryCheckConstantLiteralValue(element, out value)))
                {
                    return true;
                }

                break;
        }

        value = PrimitiveType.Any;
        return false;
    }

    private bool TryResolveEnumMemberComparisonValue(
        ExpressionSyntax access,
        string memberName,
        out TsType value)
    {
        var receiver = access switch
        {
            PropertyAccessExpressionSyntax propertyAccess => propertyAccess.Expression,
            ElementAccessExpressionSyntax elementAccess => elementAccess.Expression,
            _ => access,
        };
        receiver = UnwrapParentheses(receiver);
        if (receiver is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
            TryResolveEnumComparisonMember(symbol, memberName, out value))
        {
            return true;
        }

        value = PrimitiveType.Any;
        return false;
    }

    private bool TryResolveEnumComparisonMember(
        ValueSymbol symbol,
        string memberName,
        out TsType value)
    {
        if (symbol.DeclarationTypeSymbol is EnumSymbol enumSymbol)
        {
            var memberType = _resolver.GetEnumValueMemberType(enumSymbol, memberName);
            if (memberType is LiteralType literal && IsNominalEnumMemberLiteral(literal))
            {
                value = literal;
                return true;
            }
        }

        if (symbol is ImportedValueSymbol or NamespaceValueSymbol)
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            if (TryGetPropertyType(symbol.Type, memberName, out var propertyType))
            {
                var memberType = TypeRelations.Materialize(propertyType);
                if (memberType is LiteralType literal && IsNominalEnumMemberLiteral(literal))
                {
                    value = literal;
                    return true;
                }
            }
        }

        value = PrimitiveType.Any;
        return false;
    }

    private bool CanBeEnumContainer(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            return symbol.DeclarationTypeSymbol is EnumSymbol ||
                symbol is ImportedValueSymbol or NamespaceValueSymbol;
        }

        return expression is (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax) &&
            CanBeEnumContainer(expression is PropertyAccessExpressionSyntax access
                ? access.Expression
                : ((ElementAccessExpressionSyntax)expression).Expression);
    }

    private bool TryCheckNominalEnumMemberValue(ExpressionSyntax expression, out TsType value)
    {
        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        TsType checkedType;
        try
        {
            checkedType = TypeRelations.Materialize(CheckExpression(expression));
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }

        if (checkedType is LiteralType literal && IsNominalEnumMemberLiteral(literal))
        {
            value = literal;
            return true;
        }

        value = PrimitiveType.Any;
        return false;
    }

    private bool TryCheckConstantLiteralValue(ExpressionSyntax expression, out TsType value)
    {
        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        TsType checkedType;
        try
        {
            checkedType = TypeRelations.Materialize(CheckExpression(expression));
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }

        if (checkedType is LiteralType literal &&
            literal.BaseType.DisplayName is "string" or "number" or "boolean" or "symbol")
        {
            value = literal;
            return true;
        }

        value = PrimitiveType.Any;
        return false;
    }

    private bool IsConstObjectReceiver(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        if (expression is not IdentifierExpressionSyntax identifier ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            return false;
        }

        var visited = new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance);
        while (symbol is ImportedValueSymbol imported)
        {
            if (_linkContext is null || !visited.Add(imported))
            {
                return false;
            }

            var resolution = _linkContext.ResolveImportedValue(imported);
            if (resolution.Symbol is not { } resolved)
            {
                return false;
            }

            symbol = resolved;
        }

        if (!symbol.IsConst ||
            symbol.VariableDeclaration?.Initializer is not { } initializer)
        {
            return false;
        }

        initializer = UnwrapParentheses(initializer);
        while (initializer is AsExpressionSyntax assertion)
        {
            initializer = UnwrapParentheses(assertion.Expression);
        }

        return initializer is ObjectLiteralExpressionSyntax;
    }

    private static bool IsNominalEnumMemberLiteral(LiteralType literal)
    {
        if (literal.Value.Length == 0 ||
            literal.Value[0] is '\'' or '"' or '`' ||
            !literal.Value.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        return literal.BaseType.DisplayName switch
        {
            "string" => true,
            "number" => !double.TryParse(
                literal.Value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out _),
            _ => false,
        };
    }

    private static bool TryUnwrapTypeof(ExpressionSyntax expression, out ExpressionSyntax operand)
    {
        if (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            return TryUnwrapTypeof(parenthesized.Expression, out operand);
        }

        if (expression is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.TypeOfKeyword } typeOf)
        {
            operand = typeOf.Operand;
            return true;
        }

        operand = expression;
        return false;
    }

    private static bool TryGetTypeofLiteral(ExpressionSyntax expression, out string kind)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } literal)
        {
            kind = literal.CookedValue;
            return true;
        }

        kind = string.Empty;
        return false;
    }

    private void ApplyNarrowingToPath(
        FlowState state,
        ExpressionSyntax expression,
        Func<TsType, bool, TsType> narrow,
        bool truthy,
        EnumSymbol? enumMemberSymbol = null)
    {
        if (TryGetStructuralFlowPath(expression, out var path, out var rootNonNullAsserted) &&
            path is { Root: not null } targetPath)
        {
            NarrowFlowPath(
                state,
                targetPath,
                type => narrow(type, truthy),
                enumMemberSymbol,
                rootNonNullAsserted,
                allowPartialUnionPropertyPath: IsOptionalChainParticipant(expression));
            return;
        }

        if (TryGetDiscriminantTarget(expression, out var discriminantPath))
        {
            NarrowByDiscriminant(state, discriminantPath, type => narrow(type, truthy), enumMemberSymbol);
        }
    }

    private void NarrowFlowPath(
        FlowState state,
        FlowPath path,
        Func<TsType, TsType> narrow,
        EnumSymbol? enumMemberSymbol = null,
        bool rootNonNullAsserted = false,
        bool allowPartialUnionPropertyPath = false)
    {
        var propertyPath = path.Property;
        if (propertyPath is null)
        {
            var current = GetFlowType(state, path.Root);
            if (StrictNullChecks &&
                state.Assigned.TryGetValue(path.Root, out var assigned) &&
                !assigned &&
                !ContainsUndefined(narrow(AddOptionalUndefined(
                    current is EvolvingArrayFlowType ? TypeRelations.Materialize(current) : current))))
            {
                state.Assigned[path.Root] = true;
            }

            var narrowed = narrow(current);
            if (current is EvolvingArrayFlowType && FlowTypesMatch(narrowed, current))
            {
                // Preserve the evolving-array marker when a condition leaves its
                // finalized manifest type unchanged; later pushes can still evolve it.
                PropagateDestructuredBindingAliasNarrowing(state, path.Root, narrowed);
                return;
            }

            SetFlowType(state, path.Root, narrowed);
            if (!FlowTypesMatch(narrowed, current))
            {
                PropagateNarrowedThisProperties(state, path.Root, narrowed);
            }

            PropagateDestructuredBindingAliasNarrowing(state, path.Root, narrowed);
            PropagateDiscriminantAliasNarrowing(state, path.Root, narrow);
            return;
        }

        if (ReferenceEquals(path.Root, _globalThisFlowSymbol))
        {
            TsType globalPathType;
            if (!state.Paths.TryGetValue(path, out globalPathType))
            {
                globalPathType = GetGlobalThisPathTypeForNarrowing(propertyPath, out var globalPathExists);
                if (!globalPathExists)
                {
                    return;
                }
            }

            state.Paths.SetNarrowed(path, narrow(globalPathType));
            return;
        }

        var rootType = state.Narrowed.TryGetValue(path.Root, out var narrowedRoot) ? narrowedRoot : path.Root.Type;
        var effectiveRootType = TypeRelations.Materialize(rootType);
        if (effectiveRootType is TypeParameterType { Constraint: not null } parameterRoot)
        {
            effectiveRootType = TypeRelations.Materialize(parameterRoot.Constraint);
        }

        // A non-null assertion on the receiver of a discriminant access (for example
        // `if (value!.kind === Kind.A)`) removes nullish constituents while determining the
        // discriminant and narrowing property reads through `value!`. The original nullish
        // constituents remain on the root so an unasserted `value.branch` read still reports
        // a possible-nullish error, matching the oracle.
        var discriminantRootType = effectiveRootType;
        TsType[]? preservedNullish = null;
        if (rootNonNullAsserted &&
            effectiveRootType is UnionType rawRootUnion)
        {
            var nonNullRoot = RemoveNullish(rawRootUnion);
            if (!nonNullRoot.IsNever)
            {
                discriminantRootType = nonNullRoot;
                var nullishMembers = new List<TsType>();
                foreach (var member in FlattenUnionMembers(rawRootUnion))
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        nullishMembers.Add(member);
                    }
                }

                if (nullishMembers.Count > 0)
                {
                    preservedNullish = nullishMembers.ToArray();
                }
            }
        }

        if (discriminantRootType is UnionType rootUnion)
        {
            var leafPropertyName = GetLeafFlowPropertyName(propertyPath);
            var isDiscriminantProperty =
                IsDiscriminantKeyProperty(discriminantRootType, leafPropertyName) ||
                IsTupleOrArrayLengthProperty(discriminantRootType, leafPropertyName);
            TsType? narrowedPrefixPathType = null;
            if (propertyPath.Contains(FlowPathSeparator))
            {
                var candidatePathType = GetPropertyPathTypeForNarrowing(
                    state,
                    path,
                    effectiveRootType,
                    out var candidateExists,
                    out var usedNarrowedPrefix);
                if (candidateExists && usedNarrowedPrefix)
                {
                    narrowedPrefixPathType = candidatePathType;
                }
            }

            var kept = new List<TsType>();
            var narrowedPaths = new List<TsType>();
            // Provenance: pinned typescript-go internal/checker/flow.go narrowTypeByDiscriminant.
            // Earlier condition narrowings of the same property path (for example a preceding
            // `!== undefined` guard followed by switch-case exclusions) have already removed
            // values from the current path type. Restrict each constituent's raw property type
            // to that accumulated narrowing instead of recomputing from the untouched declared
            // property type, which would resurrect excluded values. Assignments to a discriminant
            // property (for example `obj.kind = { x: 1 }`) only replace the property value; the
            // oracle's narrowTypeByDiscriminant filters the root union from the declared
            // constituent property types, so assigned path types must not be intersected into
            // that filter.
            var hasPreviousPathType =
                state.Paths.TryGetValue(path, out var previousPathType) &&
                (!isDiscriminantProperty || !state.Paths.IsAssigned(path));
            var previousPathMembers = hasPreviousPathType
                ? FlattenUnionMembers(previousPathType!).ToArray()
                : null;
            foreach (var constituent in FlattenUnionMembers(rootUnion))
            {
                var propertyType = GetPropertyPathTypeForNarrowing(constituent, propertyPath, out var hasProperty);
                if (!hasProperty)
                {
                    if (propertyPath.Contains(FlowPathSeparator))
                    {
                        return;
                    }

                    var currentMissingType = hasPreviousPathType
                        ? IntersectNarrowedPathTypes(
                            PrimitiveType.Undefined,
                            previousPathType!,
                            previousPathMembers,
                            enumMemberSymbol)
                        : PrimitiveType.Undefined;
                    var missingNarrowed = narrow(currentMissingType);
                    if (!missingNarrowed.IsNever)
                    {
                        kept.Add(constituent);
                        narrowedPaths.Add(missingNarrowed);
                    }

                    continue;
                }

                if (narrowedPrefixPathType is not null)
                {
                    propertyType = IntersectNarrowedPathTypes(
                        propertyType,
                        narrowedPrefixPathType,
                        enumMemberSymbol: enumMemberSymbol);
                }

                var currentPropertyType = hasPreviousPathType
                    ? IntersectNarrowedPathTypes(
                        propertyType,
                        previousPathType!,
                        previousPathMembers,
                        enumMemberSymbol)
                    : propertyType;
                var narrowedProperty = narrow(currentPropertyType);
                if (!narrowedProperty.IsNever)
                {
                    kept.Add(constituent);
                    narrowedPaths.Add(narrowedProperty);
                }
            }

            if (!isDiscriminantProperty)
            {
                if ((kept.Count == rootUnion.Types.Count || allowPartialUnionPropertyPath) &&
                    narrowedPaths.Count > 0)
                {
                    state.Paths.SetNarrowed(
                        path,
                        narrowedPaths.Count == 1
                            ? narrowedPaths[0]
                            : UnionType.CreateFromResolvedTypes(narrowedPaths.ToArray()));
                }

                return;
            }

            TsType result = kept.Count switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => UnionType.CreateFromResolvedTypes(kept.ToArray()),
            };
            if (preservedNullish is not null)
            {
                var resultMembers = new TsType[kept.Count + preservedNullish.Length];
                kept.CopyTo(resultMembers, 0);
                preservedNullish.CopyTo(resultMembers, kept.Count);
                result = CreateNarrowedUnion(new List<TsType>(resultMembers));
            }

            SetFlowType(state, path.Root, result);

            if (narrowedPaths.Count > 0)
            {
                state.Paths.SetNarrowed(
                    path,
                    narrowedPaths.Count == 1
                        ? narrowedPaths[0]
                        : UnionType.CreateFromResolvedTypes(narrowedPaths.ToArray()));
            }
            else
            {
                state.Paths.SetNarrowed(path, PrimitiveType.Never);
            }

            state.UnionFilteredPaths.Add(path);
            return;
        }

        if (effectiveRootType is DeferredType)
        {
            return;
        }

        TsType currentPathType;
        bool exists;
        if (state.Paths.TryGetValue(path, out var narrowedPath))
        {
            currentPathType = narrowedPath;
            exists = true;
        }
        else
        {
            currentPathType = GetPropertyPathTypeForNarrowing(state, path, effectiveRootType, out exists);
        }
        if (!exists && rootType is not UnionType)
        {
            return;
        }

        var nextPathType = narrow(currentPathType);
        if (nextPathType.IsNever && rootType is PrimitiveType { IsAny: true })
        {
            return;
        }

        if (nextPathType.IsNever &&
            state.Narrowed.ContainsKey(path.Root) &&
            state.UnionFilteredPaths.Contains(path))
        {
            // Once a property-driven union refinement leaves only one constituent, an
            // impossible exclusion of that same discriminant exhausts the root itself.
            // Keep this provenance separate from ordinary property guards: those narrow
            // reads of the property to `never` without poisoning sibling access or writes.
            state.Paths.SetNarrowed(path, nextPathType);
            SetFlowType(state, path.Root, PrimitiveType.Never);
            return;
        }

        state.Paths.SetNarrowed(path, nextPathType);
    }

    private TsType GetGlobalThisPathTypeForNarrowing(string propertyPath, out bool exists)
    {
        var segments = propertyPath.Split(FlowPathSeparator);
        var name = DecodeFlowPathProperty(segments[0]);
        if (!_resolver.TryGetGlobalThisValue(name, out var symbol))
        {
            exists = false;
            return PrimitiveType.Undefined;
        }

        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        var current = symbol.Type;
        for (var i = 1; i < segments.Length; i++)
        {
            current = GetFlowPathSegmentTypeForNarrowing(current, segments[i], out var segmentExists);
            if (!segmentExists)
            {
                exists = false;
                return PrimitiveType.Undefined;
            }
        }

        exists = true;
        return current;
    }

    private void PropagateNarrowedThisProperties(FlowState state, ValueSymbol root, TsType narrowedType)
    {
        if (TryGetThisFlowSymbol() is not { } thisSymbol || !ReferenceEquals(root, thisSymbol))
        {
            return;
        }

        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        CollectAccessibleFlowPropertyNames(
            narrowedType,
            propertyNames,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance));
        foreach (var propertyName in propertyNames)
        {
            var path = new FlowPath(root, EncodeFlowPathProperty(propertyName));
            if (state.Paths.ContainsKey(path))
            {
                continue;
            }

            var propertyType = GetPropertyTypeForNarrowing(narrowedType, propertyName, out var exists);
            if (exists)
            {
                state.Paths.SetNarrowed(path, propertyType);
            }
        }
    }

    private static void CollectAccessibleFlowPropertyNames(
        TsType rawType,
        HashSet<string> names,
        HashSet<TsType> active)
    {
        var type = TypeRelations.Materialize(rawType);
        if (!active.Add(type))
        {
            return;
        }

        try
        {
            switch (type)
            {
                case TypeParameterType { Constraint: not null } parameter:
                    CollectAccessibleFlowPropertyNames(parameter.Constraint, names, active);
                    return;
                case UnionType union:
                    HashSet<string>? commonNames = null;
                    foreach (var member in FlattenUnionMembers(union))
                    {
                        var memberNames = new HashSet<string>(StringComparer.Ordinal);
                        CollectAccessibleFlowPropertyNames(member, memberNames, active);
                        if (commonNames is null)
                        {
                            commonNames = memberNames;
                        }
                        else
                        {
                            commonNames.IntersectWith(memberNames);
                        }

                        if (commonNames.Count == 0)
                        {
                            return;
                        }
                    }

                    if (commonNames is not null)
                    {
                        names.UnionWith(commonNames);
                    }

                    return;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectAccessibleFlowPropertyNames(member, names, active);
                    }

                    return;
                case ObjectType obj:
                    foreach (var property in obj.Properties)
                    {
                        names.Add(property.Name);
                    }

                    return;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static string GetLeafFlowPropertyName(string propertyPath)
    {
        var separatorIndex = propertyPath.LastIndexOf(FlowPathSeparator);
        var leaf = separatorIndex < 0 ? propertyPath : propertyPath[(separatorIndex + 1)..];
        return DecodeFlowPathProperty(leaf);
    }

    private TsType IntersectNarrowedPathTypes(
        TsType rawSourceType,
        TsType rawFilterType,
        TsType[]? precomputedFilterMembers = null,
        EnumSymbol? enumMemberSymbol = null)
    {
        var sourceMembers = FlattenUnionMembers(rawSourceType).ToArray();
        var filterMembers = precomputedFilterMembers ?? FlattenUnionMembers(rawFilterType).ToArray();
        if (sourceMembers.Length + filterMembers.Length >= 32 &&
            TryIntersectLiteralMembers(sourceMembers, filterMembers, enumMemberSymbol) is { } literalKept)
        {
            return CreateNarrowedUnion(literalKept);
        }

        var kept = new List<TsType>(filterMembers.Length);
        foreach (var filterMember in filterMembers)
        {
            if (filterMember.IsNever)
            {
                continue;
            }

            for (var i = 0; i < sourceMembers.Length; i++)
            {
                if (FlowTypesOverlap(filterMember, sourceMembers[i]))
                {
                    kept.Add(filterMember);
                    break;
                }
            }
        }

        return CreateNarrowedUnion(kept);
    }

    private List<TsType>? TryIntersectLiteralMembers(
        TsType[] sourceMembers,
        TsType[] filterMembers,
        EnumSymbol? enumMemberSymbol = null)
    {
        var sourceKeys = new HashSet<(string BaseType, string Value)>();
        HashSet<double>? sourcePlainNumbers = null;
        HashSet<double>? sourceEnumNumbers = null;
        foreach (var member in sourceMembers)
        {
            if (member is not LiteralType literal)
            {
                return null;
            }

            sourceKeys.Add((literal.BaseType.DisplayName, literal.Value));
            if (literal.BaseType.DisplayName != "number")
            {
                continue;
            }

            if (TryParseNumericLiteralValue(literal.Value, out var plainNumber))
            {
                (sourcePlainNumbers ??= []).Add(plainNumber);
            }
            else if (TryResolveEnumMemberNumericValue(literal.Value, enumMemberSymbol, out var enumNumber))
            {
                (sourceEnumNumbers ??= []).Add(enumNumber);
            }
        }

        var kept = new List<TsType>(filterMembers.Length);
        foreach (var member in filterMembers)
        {
            if (member is not LiteralType literal)
            {
                return null;
            }

            if (sourceKeys.Contains((literal.BaseType.DisplayName, literal.Value)))
            {
                kept.Add(member);
                continue;
            }

            if (literal.BaseType.DisplayName != "number")
            {
                continue;
            }

            if (TryParseNumericLiteralValue(literal.Value, out var filterPlainNumber))
            {
                if (sourcePlainNumbers?.Contains(filterPlainNumber) == true ||
                    sourceEnumNumbers?.Contains(filterPlainNumber) == true)
                {
                    kept.Add(member);
                }

                continue;
            }

            if (sourcePlainNumbers is not null &&
                TryResolveEnumMemberNumericValue(literal.Value, enumMemberSymbol, out var filterEnumNumber) &&
                sourcePlainNumbers.Contains(filterEnumNumber))
            {
                kept.Add(member);
            }
        }

        return kept;
    }

    private static TsType CreateNarrowedUnion(List<TsType> members) => members.Count switch
    {
        0 => PrimitiveType.Never,
        1 => members[0],
        _ => UnionType.CreateFromResolvedTypes(members.ToArray()),
    };

    private void NarrowByDiscriminant(
        FlowState state,
        FlowPath path,
        Func<TsType, TsType> narrow,
        EnumSymbol? enumMemberSymbol = null)
    {
        NarrowFlowPath(state, path, narrow, enumMemberSymbol);
    }

    private DestructuredBindingGroup? CreateDestructuredBindingGroup(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is UnionType && FlattenUnionMembers(type).Skip(1).Any()
            ? new DestructuredBindingGroup(type)
            : null;
    }

    private void RegisterDestructuredBindingAlias(
        DestructuredBindingGroup? group,
        ValueSymbol symbol,
        string propertyPath,
        bool isConst)
    {
        if (group is null)
        {
            return;
        }

        if (group.SourceSymbol is null &&
            symbol.VariableDeclaration?.Initializer is { } initializer &&
            TryGetStructuralFlowPath(initializer, out var sourcePath) &&
            sourcePath.Root is not null)
        {
            group.SourceSymbol = sourcePath.Root;
            group.SourcePropertyPath = sourcePath.Property;
        }

        var alias = new DestructuredBindingAlias(group, symbol, propertyPath, isConst);
        group.Aliases.Add(alias);
        _destructuredBindingAliases[symbol] = alias;
    }

    private void RecordNarrowingConditionAlias(ValueSymbol symbol, ExpressionSyntax? initializer, bool isConst)
    {
        if (!isConst ||
            initializer is null ||
            symbol.VariableDeclaration is not { Type: null } ||
            !IsNarrowingConditionAliasExpression(initializer))
        {
            return;
        }

        if ((ContainsTypeofNarrowingCondition(initializer) ||
             ContainsPropertyReference(initializer)) &&
            !AreNarrowingConditionAliasTargetsStable(initializer))
        {
            return;
        }

        _narrowingConditionAliases[symbol] = initializer;
    }

    private static bool IsNarrowingConditionAliasExpression(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            IdentifierExpressionSyntax => true,
            PropertyAccessExpressionSyntax => true,
            ElementAccessExpressionSyntax => true,
            CallExpressionSyntax => true,
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated =>
                IsNarrowingConditionAliasExpression(negated.Operand),
            BinaryExpressionSyntax binary when binary.OperatorToken is
                SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken =>
                IsNarrowingConditionAliasExpression(binary.Left) &&
                IsNarrowingConditionAliasExpression(binary.Right),
            BinaryExpressionSyntax binary when binary.OperatorToken is
                SyntaxKind.InstanceOfKeyword or SyntaxKind.InKeyword or
                SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken => true,
            _ => false,
        };
    }

    private static bool ContainsPropertyReference(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            PropertyAccessExpressionSyntax => true,
            ElementAccessExpressionSyntax => true,
            NonNullExpressionSyntax nonNull => ContainsPropertyReference(nonNull.Expression),
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated =>
                ContainsPropertyReference(negated.Operand),
            BinaryExpressionSyntax binary =>
                ContainsPropertyReference(binary.Left) || ContainsPropertyReference(binary.Right),
            CallExpressionSyntax call => call.Arguments.Any(ContainsPropertyReference),
            _ => false,
        };
    }

    private static bool ContainsTypeofNarrowingCondition(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.TypeOfKeyword } => true,
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated =>
                ContainsTypeofNarrowingCondition(negated.Operand),
            BinaryExpressionSyntax binary =>
                ContainsTypeofNarrowingCondition(binary.Left) ||
                ContainsTypeofNarrowingCondition(binary.Right),
            CallExpressionSyntax call =>
                call.Arguments.Any(ContainsTypeofNarrowingCondition),
            _ => false,
        };
    }

    private bool AreNarrowingConditionAliasTargetsStable(ExpressionSyntax condition)
    {
        condition = UnwrapParentheses(condition);
        switch (condition)
        {
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated:
                return AreNarrowingConditionAliasTargetsStable(negated.Operand);
            case BinaryExpressionSyntax binary:
                switch (binary.OperatorToken)
                {
                    case SyntaxKind.AmpersandAmpersandToken:
                    case SyntaxKind.BarBarToken:
                        return AreNarrowingConditionAliasTargetsStable(binary.Left) &&
                            AreNarrowingConditionAliasTargetsStable(binary.Right);
                    case SyntaxKind.InstanceOfKeyword:
                        return IsAliasTargetStableIfReference(binary.Left, allowMutableDiscriminantLeaf: false);
                    case SyntaxKind.InKeyword:
                        return IsAliasTargetStableIfReference(binary.Right, allowMutableDiscriminantLeaf: false);
                    case SyntaxKind.EqualsEqualsEqualsToken:
                    case SyntaxKind.ExclamationEqualsEqualsToken:
                    case SyntaxKind.EqualsEqualsToken:
                    case SyntaxKind.ExclamationEqualsToken:
                        if (TryUnwrapTypeof(binary.Left, out var leftTypeofOperand))
                        {
                            return IsAliasTargetStableIfReference(leftTypeofOperand, allowMutableDiscriminantLeaf: false);
                        }

                        if (TryUnwrapTypeof(binary.Right, out var rightTypeofOperand))
                        {
                            return IsAliasTargetStableIfReference(rightTypeofOperand, allowMutableDiscriminantLeaf: false);
                        }

                        var leftIsConstant = IsStaticComparisonLiteral(binary.Left);
                        var rightIsConstant = IsStaticComparisonLiteral(binary.Right);
                        if (rightIsConstant && !leftIsConstant)
                        {
                            return IsAliasTargetStableIfReference(binary.Left, allowMutableDiscriminantLeaf: true);
                        }

                        if (leftIsConstant && !rightIsConstant)
                        {
                            return IsAliasTargetStableIfReference(binary.Right, allowMutableDiscriminantLeaf: true);
                        }

                        return IsAliasTargetStableIfReference(binary.Left, allowMutableDiscriminantLeaf: false) &&
                            IsAliasTargetStableIfReference(binary.Right, allowMutableDiscriminantLeaf: false);
                    default:
                        return true;
                }

            case CallExpressionSyntax call:
                foreach (var argument in call.Arguments)
                {
                    if (!IsAliasTargetStableIfReference(argument, allowMutableDiscriminantLeaf: false))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return IsAliasTargetStableIfReference(condition, allowMutableDiscriminantLeaf: false);
        }
    }

    private static bool IsStaticComparisonLiteral(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            LiteralExpressionSyntax => true,
            IdentifierExpressionSyntax { Value: "undefined" or "null" } => true,
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.MinusToken or SyntaxKind.PlusToken } unary =>
                UnwrapParentheses(unary.Operand) is LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression },
            _ => false,
        };
    }

    private bool IsAliasTargetStableIfReference(
        ExpressionSyntax expression,
        bool allowMutableDiscriminantLeaf)
    {
        expression = UnwrapParentheses(expression);
        while (expression is NonNullExpressionSyntax nonNull)
        {
            expression = UnwrapParentheses(nonNull.Expression);
        }

        if (!TryGetAliasReferencePath(expression, out var rootSymbol, out var isThis, out var segments))
        {
            return true;
        }

        return IsAliasReferencePathStable(
            rootSymbol,
            isThis,
            segments,
            allowMutableDiscriminantLeaf);
    }

    private bool TryGetAliasReferencePath(
        ExpressionSyntax expression,
        out ValueSymbol? rootSymbol,
        out bool isThis,
        out string[] segments)
    {
        var propertySegments = new List<string>();
        while (true)
        {
            expression = UnwrapParentheses(expression);
            while (expression is NonNullExpressionSyntax nonNull)
            {
                expression = UnwrapParentheses(nonNull.Expression);
            }

            if (expression is PropertyAccessExpressionSyntax propertyAccess)
            {
                propertySegments.Add(propertyAccess.Name.Value);
                expression = propertyAccess.Expression;
                continue;
            }

            if (expression is ElementAccessExpressionSyntax elementAccess)
            {
                if (!TryEvalPropertyKey(elementAccess.ArgumentExpression, out var propertyKey))
                {
                    rootSymbol = null;
                    isThis = false;
                    segments = [];
                    return false;
                }

                propertySegments.Add(propertyKey);
                expression = elementAccess.Expression;
                continue;
            }

            break;
        }

        propertySegments.Reverse();
        segments = propertySegments.ToArray();
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            rootSymbol = symbol;
            isThis = false;
            return true;
        }

        if (expression is ThisExpressionSyntax)
        {
            rootSymbol = TryGetThisFlowSymbol();
            isThis = true;
            return rootSymbol is not null;
        }

        rootSymbol = null;
        isThis = false;
        return false;
    }

    private bool IsAliasReferencePathStable(
        ValueSymbol? rootSymbol,
        bool isThis,
        string[] segments,
        bool allowMutableDiscriminantLeaf)
    {
        if (!isThis && rootSymbol is not null && !rootSymbol.IsTypeResolved)
        {
            if (!_resolvingAliasRootSymbols.Add(rootSymbol))
            {
                return false;
            }

            try
            {
                ResolveValueSymbolType(rootSymbol, topLevel: false);
            }
            finally
            {
                _resolvingAliasRootSymbols.Remove(rootSymbol);
            }
        }

        var rootType = isThis ? _currentThisType : rootSymbol?.Type;
        if (rootType is null)
        {
            return false;
        }

        if (!isThis && (rootSymbol is null || !IsStableFlowReferenceSymbol(rootSymbol)))
        {
            return false;
        }

        var allowMutableLeaf = false;
        if (allowMutableDiscriminantLeaf && segments.Length > 0)
        {
            var prefixType = rootType;
            for (var i = 0; i + 1 < segments.Length; i++)
            {
                if (!TryAdvanceAliasPropertyType(prefixType, segments[i], out prefixType, out _, out _))
                {
                    return false;
                }
            }

            allowMutableLeaf = IsDiscriminantKeyProperty(prefixType, segments[^1]);
        }

        var currentType = rootType;
        for (var i = 0; i < segments.Length; i++)
        {
            if (!TryAdvanceAliasPropertyType(
                    currentType,
                    segments[i],
                    out var nextType,
                    out var isReadonly,
                    out var exists))
            {
                return false;
            }

            if (!exists)
            {
                return false;
            }

            var isLeaf = i + 1 == segments.Length;
            if ((!isLeaf || !allowMutableLeaf) && !isReadonly)
            {
                return false;
            }

            currentType = nextType;
        }

        return true;
    }

    private bool TryAdvanceAliasPropertyType(
        TsType rawType,
        string propertyName,
        out TsType nextType,
        out bool isReadonly,
        out bool exists)
    {
        if (TryGetPropertyMetadataForWrite(rawType, propertyName, out var property))
        {
            nextType = property.Type;
            isReadonly = property.IsReadonly;
            exists = true;
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType union)
        {
            var nextTypes = new List<TsType>();
            var allReadonly = true;
            var hasExisting = false;
            foreach (var member in FlattenUnionMembers(union))
            {
                if (!TryAdvanceAliasPropertyType(
                        member,
                        propertyName,
                        out var memberType,
                        out var memberReadonly,
                        out var memberExists))
                {
                    continue;
                }

                if (!memberExists)
                {
                    continue;
                }

                hasExisting = true;
                allReadonly &= memberReadonly;
                nextTypes.Add(memberType);
            }

            if (hasExisting)
            {
                nextType = nextTypes.Count == 1
                    ? nextTypes[0]
                    : UnionType.CreateFromResolvedTypes(nextTypes.ToArray());
                isReadonly = allReadonly;
                exists = true;
                return true;
            }
        }

        if (type is TupleType tuple &&
            TryParseCanonicalTupleIndex(propertyName, out var tupleIndex) &&
            tupleIndex >= 0 &&
            tupleIndex < tuple.ElementTypes.Count)
        {
            nextType = tuple.ElementTypes[tupleIndex];
            isReadonly = tuple.IsReadonly;
            exists = true;
            return true;
        }

        if (type is ArrayType array &&
            TryParseCanonicalTupleIndex(propertyName, out _))
        {
            nextType = array.ElementType;
            isReadonly = array.IsReadonly;
            exists = true;
            return true;
        }

        nextType = PrimitiveType.Any;
        isReadonly = false;
        exists = false;
        return false;
    }

    // Provenance: pinned typescript-go internal/checker/relater.go isDiscriminantProperty with
    // internal/checker/checker.go createUnionOrIntersectionProperty. A union property is a
    // discriminant when its constituent property types are non-uniform, at least one constituent
    // property type is a literal type (a unit type, boolean, or a union of unit types), and the
    // property type is not generic. Optional declarations contribute undefined to their property
    // type exactly as getTypeOfSymbol does when building the synthetic union property, so
    // `err?: never` participates as undefined while `err?: { a: 1 }` stays a non-literal union.
    private bool IsDiscriminantKeyProperty(TsType rawType, string propertyName)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is not UnionType union || union.Types.Count < 2)
        {
            return false;
        }

        TsType? firstType = null;
        var hasNonUniformType = false;
        var hasLiteralType = false;
        var hasGenericType = false;
        foreach (var member in FlattenUnionMembers(union))
        {
            if (TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                continue;
            }

            if (!TryGetDiscriminantKeyPropertyType(member, propertyName, out var propertyType))
            {
                return false;
            }

            propertyType = TypeRelations.Materialize(propertyType);
            if (firstType is null)
            {
                firstType = propertyType;
            }
            else if (!AreSameDiscriminantType(firstType, propertyType))
            {
                hasNonUniformType = true;
            }

            if (IsDiscriminantLiteralFlowType(propertyType))
            {
                hasLiteralType = true;
            }

            hasGenericType |= ContainsUnresolvedTypeParameter(propertyType);
        }

        return hasNonUniformType && hasLiteralType && !hasGenericType;
    }

    private bool TryGetDiscriminantKeyPropertyType(TsType rawMember, string propertyName, out TsType propertyType)
    {
        if (TryGetPropertyMetadataForWrite(rawMember, propertyName, out var property))
        {
            propertyType = property.IsOptional
                ? AddOptionalUndefinedForDiscriminant(property.Type)
                : property.Type;
            return true;
        }

        var type = TypeRelations.Materialize(rawMember);
        if (type is TupleType tuple &&
            TryParseCanonicalTupleIndex(propertyName, out var tupleIndex) &&
            tupleIndex >= 0 &&
            tupleIndex < tuple.ElementTypes.Count)
        {
            propertyType = tuple.ElementTypes[tupleIndex];
            return true;
        }

        if (type is ArrayType array &&
            TryParseCanonicalTupleIndex(propertyName, out _))
        {
            propertyType = array.ElementType;
            return true;
        }

        propertyType = PrimitiveType.Undefined;
        return false;
    }

    private static TsType AddOptionalUndefinedForDiscriminant(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "undefined" or "never" })
        {
            return PrimitiveType.Undefined;
        }

        var union = new UnionType([type, PrimitiveType.Undefined]);
        return union.Types.Count == 1 ? union.Types[0] : union;
    }

    // Provenance: pinned typescript-go internal/checker/checker.go isLiteralType/isUnitType.
    // C# enum member types keep their nominal and numeric literal spellings in an aliased
    // union (for example `BarEnum.bar1 | 1`), and optionality can wrap that union with
    // undefined, so literal-ness is evaluated recursively across union constituents.
    private static bool IsDiscriminantLiteralFlowType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & TypeFlags.Boolean) != 0)
        {
            return true;
        }

        if (type is UnionType union)
        {
            return (flags & TypeFlags.EnumLiteral) != 0 ||
                union.Types.Count > 0 &&
                union.Types.All(static member => IsDiscriminantLiteralFlowType(member));
        }

        return (flags & (TypeFlags.Unit | TypeFlags.EnumLiteral)) != 0;
    }

    private static bool IsTupleOrArrayLengthProperty(TsType rawType, string propertyName)
    {
        if (propertyName != "length")
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type is UnionType union &&
            union.Types.Count >= 2 &&
            FlattenUnionMembers(union).All(static member =>
                TypeRelations.Materialize(member) is TupleType or ArrayType);
    }

    private bool IsStableFlowReferenceSymbol(ValueSymbol symbol)
    {
        if (symbol.IsConst && symbol.VariableDeclaration is not null)
        {
            return true;
        }

        if (symbol.VariableDeclaration is not null)
        {
            if (symbol.DeclarationKind == SyntaxKind.VarKeyword ||
                GetVariableDeclarationKind(symbol.VariableDeclaration) == SyntaxKind.VarKeyword ||
                (symbol.Modifiers & SyntaxModifiers.Export) != 0)
            {
                return false;
            }

            if (_values.TryGetValue(symbol.Name, out var topLevel) &&
                ReferenceEquals(topLevel, symbol) &&
                !_sourceFile.IsExternalModule)
            {
                return false;
            }

            return !IsSymbolAssignedInDeclaringFunction(symbol);
        }

        if (symbol.DeclarationKind is null &&
            (symbol.Span.Start != 0 || symbol.Span.Length != 0) &&
            symbol.FunctionDeclaration is null &&
            symbol.ClassDeclaration is null &&
            symbol.EnumDeclaration is null &&
            symbol.ExportExpressionDeclaration is null)
        {
            return !IsSymbolAssignedInDeclaringFunction(symbol);
        }

        return false;
    }

    private void PropagateDiscriminantAliasNarrowing(
        FlowState state,
        ValueSymbol aliasSymbol,
        Func<TsType, TsType> narrow)
    {
        if (!_activeDiscriminantAliasPropagation.Add(aliasSymbol))
        {
            return;
        }

        try
        {
            ValueSymbol? sourceRoot = null;
            string? propertyPath = null;
            if (aliasSymbol.IsConst &&
                aliasSymbol.VariableDeclaration is { Type: null, Initializer: { } initializer })
            {
                var unwrapped = UnwrapParentheses(initializer);
                if (unwrapped is PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax &&
                    TryGetStructuralFlowPath(unwrapped, out var initializerPath) &&
                    initializerPath.Root is not null &&
                    initializerPath.Property is not null)
                {
                    sourceRoot = initializerPath.Root;
                    propertyPath = initializerPath.Property;
                }
            }

            if (sourceRoot is null &&
                _destructuredBindingAliases.TryGetValue(aliasSymbol, out var destructuredAlias) &&
                destructuredAlias.IsConst &&
                destructuredAlias.Group.SourceSymbol is { } destructuredSource)
            {
                sourceRoot = destructuredSource;
                propertyPath = string.IsNullOrEmpty(destructuredAlias.Group.SourcePropertyPath)
                    ? destructuredAlias.PropertyPath
                    : destructuredAlias.Group.SourcePropertyPath + FlowPathSeparator + destructuredAlias.PropertyPath;
            }

            if (sourceRoot is null ||
                propertyPath is null ||
                ReferenceEquals(sourceRoot, aliasSymbol) ||
                !IsStableFlowReferenceSymbol(sourceRoot))
            {
                return;
            }

            var segments = propertyPath.Split(FlowPathSeparator).Select(DecodeFlowPathProperty).ToArray();
            if (segments.Length == 0)
            {
                return;
            }

            var referenceType = sourceRoot.Type;
            for (var i = 0; i + 1 < segments.Length; i++)
            {
                if (!TryAdvanceAliasPropertyType(referenceType, segments[i], out referenceType, out var isReadonly, out var exists) ||
                    !exists ||
                    !isReadonly)
                {
                    return;
                }
            }

            if (!IsDiscriminantKeyProperty(referenceType, segments[^1]))
            {
                return;
            }

            NarrowFlowPath(state, new FlowPath(sourceRoot, propertyPath), narrow);
        }
        finally
        {
            _activeDiscriminantAliasPropagation.Remove(aliasSymbol);
        }
    }

    private void PropagateDestructuredBindingAliasNarrowing(
        FlowState state,
        ValueSymbol sourceSymbol,
        TsType narrowedType)
    {
        if (!_destructuredBindingAliases.TryGetValue(sourceSymbol, out var sourceAlias) ||
            !sourceAlias.IsConst)
        {
            return;
        }

        var branches = FlattenUnionMembers(sourceAlias.Group.SourceType).ToArray();
        if (branches.Length < 2)
        {
            return;
        }

        var keptBranches = new List<TsType>();
        foreach (var branch in branches)
        {
            var branchPathType = GetPropertyPathTypeForNarrowing(branch, sourceAlias.PropertyPath, out var exists);
            if (exists && FlowTypesOverlap(branchPathType, narrowedType))
            {
                keptBranches.Add(branch);
            }
        }

        if (keptBranches.Count == 0 || keptBranches.Count == branches.Length)
        {
            return;
        }

        foreach (var alias in sourceAlias.Group.Aliases)
        {
            if (!alias.IsConst || ReferenceEquals(alias.Symbol, sourceSymbol))
            {
                continue;
            }

            var narrowedParts = new List<TsType>();
            foreach (var branch in keptBranches)
            {
                var part = GetPropertyPathTypeForNarrowing(branch, alias.PropertyPath, out var exists);
                if (exists)
                {
                    narrowedParts.Add(part);
                }
            }

            var aliasType = narrowedParts.Count == 0
                ? PrimitiveType.Never
                : narrowedParts.Count == 1
                    ? narrowedParts[0]
                    : new UnionType(narrowedParts);
            SetFlowType(state, alias.Symbol, aliasType);
        }
    }

    private bool FlowTypesOverlap(TsType rawLeft, TsType rawRight)
    {
        var left = TypeRelations.Materialize(rawLeft);
        var right = TypeRelations.Materialize(rawRight);
        if (left.IsAny || right.IsAny ||
            left is PrimitiveType { DisplayName: "unknown" } ||
            right is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        if (left is UnionType leftUnion)
        {
            return leftUnion.Types.Any(member => FlowTypesOverlap(member, right));
        }

        if (right is UnionType rightUnion)
        {
            return rightUnion.Types.Any(member => FlowTypesOverlap(left, member));
        }

        if (left is LiteralType leftLiteral && right is LiteralType rightLiteral)
        {
            return LiteralTypesMatchForNarrowing(leftLiteral, rightLiteral);
        }

        return TypeRelations.IsAssignableTo(left, right) || TypeRelations.IsAssignableTo(right, left);
    }

    private TsType GetPropertyTypeForNarrowing(TsType type, string propertyName, out bool exists)
    {
        type = TypeRelations.Materialize(type);
        switch (type)
        {
            case ObjectType obj:
                var property = obj.GetProperty(propertyName);
                if (property is not null)
                {
                    exists = true;
                    return property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
                }

                if (obj.GetIndexValueType(PrimitiveType.String) is { } indexType)
                {
                    exists = true;
                    return indexType;
                }

                exists = false;
                return PrimitiveType.Undefined;
            // Provenance: pinned typescript-go internal/checker/flow.go
            // getFlowTypeOfReference/isMatchingReference narrow dotted names rooted at
            // imported or ambient namespaces; resolve each namespace segment through its
            // export binding so property paths across namespace chains share that behavior.
            case ModuleNamespaceType namespaceType:
                if (!namespaceType.IsCjsModuleExports &&
                    propertyName == "default" &&
                    ShouldTreatDefaultNamespacePropertyAsCjsExports(namespaceType))
                {
                    exists = true;
                    return new ModuleNamespaceType(
                        namespaceType.Target,
                        namespaceType.IsTypeOnlyImport,
                        isCjsModuleExports: true);
                }

                if (TryGetNamespaceMemberType(namespaceType, propertyName, out var namespaceMemberType))
                {
                    exists = true;
                    return namespaceMemberType;
                }

                exists = false;
                return PrimitiveType.Undefined;
            case TypeParameterType { Constraint: not null } parameter:
                return GetPropertyTypeForNarrowing(parameter.Constraint, propertyName, out exists);
            case ArrayType array when propertyName == "length":
                exists = true;
                return PrimitiveType.Number;
            case ArrayType array:
                if (TryParseCanonicalTupleIndex(propertyName, out _))
                {
                    exists = true;
                    return array.ElementType;
                }

                exists = TryGetPropertyType(array, propertyName, out var arrayPropertyType);
                return exists ? arrayPropertyType : PrimitiveType.Undefined;
            case TupleType tuple when propertyName == "length":
                exists = true;
                return tuple.OptionalElements is null &&
                    (tuple.ElementTypes.Count == 0 || tuple.ElementTypes[^1] is not ArrayType)
                    ? NumericLiteralType(tuple.ElementTypes.Count)
                    : PrimitiveType.Number;
            case TupleType tuple:
                if (TryParseCanonicalTupleIndex(propertyName, out var position))
                {
                    var elementType = GetTupleFlowElementTypeAtPosition(tuple, position, out exists);
                    return exists ? elementType : PrimitiveType.Undefined;
                }

                exists = TryGetPropertyType(tuple, propertyName, out var tuplePropertyType);
                return exists ? tuplePropertyType : PrimitiveType.Undefined;
            case PrimitiveType { IsAny: true }:
                exists = true;
                return PrimitiveType.Any;
            case PrimitiveType { DisplayName: "string" } when propertyName == "length":
                exists = true;
                return PrimitiveType.Number;
            case PrimitiveType { DisplayName: "string" }:
                if (TryParseCanonicalTupleIndex(propertyName, out _))
                {
                    exists = true;
                    return PrimitiveType.String;
                }

                exists = TryGetPropertyType(type, propertyName, out var stringPropertyType);
                return exists ? stringPropertyType : PrimitiveType.Undefined;
            case PrimitiveType { DisplayName: "null" or "undefined" }:
                exists = false;
                return PrimitiveType.Undefined;
            case IntersectionType intersection:
                var intersectionParts = new List<TsType>();
                foreach (var member in intersection.Types)
                {
                    var memberType = GetPropertyTypeForNarrowing(member, propertyName, out var memberHasProperty);
                    if (memberHasProperty)
                    {
                        intersectionParts.Add(memberType);
                    }
                }

                exists = intersectionParts.Count > 0;
                if (!exists)
                {
                    return PrimitiveType.Undefined;
                }

                var meaningfulParts = intersectionParts
                    .Where(static member => TypeRelations.Materialize(member) is not PrimitiveType { DisplayName: "unknown" })
                    .ToArray();
                if (meaningfulParts.Length == 0)
                {
                    return PrimitiveType.Unknown;
                }

                if (meaningfulParts.Any(static member => TypeRelations.Materialize(member).IsAny))
                {
                    return PrimitiveType.Any;
                }

                return meaningfulParts.Length == 1
                    ? meaningfulParts[0]
                    : meaningfulParts.All(member => FlowTypesMatch(member, meaningfulParts[0]))
                        ? meaningfulParts[0]
                        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
                        // internal/checker/flow.go intersection/union narrowing consumes the
                        // normalized runtime type. Keep collapsing property intersections as
                        // their actual primitive, union, or never result so downstream
                        // nullish/discriminant checks can recognize the narrowed constituent.
                        : IntersectionType.CreateNormalized(meaningfulParts);
            case UnionType union:
                var parts = new List<TsType>();
                var sawProperty = false;
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        continue;
                    }

                    var memberType = GetPropertyTypeForNarrowing(member, propertyName, out var memberHasProperty);
                    if (memberHasProperty)
                    {
                        sawProperty = true;
                        parts.Add(memberType);
                    }
                }

                exists = sawProperty;
                return sawProperty ? new UnionType(parts) : PrimitiveType.Undefined;
            default:
                exists = false;
                return PrimitiveType.Undefined;
        }
    }

    private readonly record struct FlowTupleLayoutItem(TsType Type, bool IsVariable);

    private static TsType GetTupleFlowElementTypeAtPosition(
        TupleType tuple,
        int position,
        out bool exists)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getTupleElementTypeOutOfStartCount/getRestTypeOfTupleType. Tuple normalization
        // flattens tuple rest carriers; once a variable rest is reached, numeric indexing
        // uses the union of the rest slice rather than the syntactic carrier slot.
        var layouts = BuildFlowTupleLayouts(tuple, depth: 0);
        var resultTypes = new List<TsType>();
        var sawPosition = false;
        foreach (var layout in layouts)
        {
            var firstVariable = layout.FindIndex(static item => item.IsVariable);
            if (firstVariable >= 0)
            {
                if (position < firstVariable)
                {
                    sawPosition = true;
                    resultTypes.Add(layout[position].Type);
                    continue;
                }

                sawPosition = true;
                var tailTypes = new TsType[layout.Count - firstVariable];
                for (var i = firstVariable; i < layout.Count; i++)
                {
                    tailTypes[i - firstVariable] = layout[i].Type;
                }

                resultTypes.Add(tailTypes.Length == 1
                    ? tailTypes[0]
                    : UnionType.CreateFromResolvedTypes(tailTypes));
                continue;
            }

            if (position >= 0 && position < layout.Count)
            {
                sawPosition = true;
                resultTypes.Add(layout[position].Type);
            }
            else if (sawPosition)
            {
                resultTypes.Add(PrimitiveType.Undefined);
            }
        }

        exists = sawPosition;
        if (!exists)
        {
            return PrimitiveType.Undefined;
        }

        // A union of rest carriers can normalize into alternatives where one branch
        // is out of range while another has a value; preserve that implicit undefined.
        if (resultTypes.Count < layouts.Count)
        {
            resultTypes.Add(PrimitiveType.Undefined);
        }

        return resultTypes.Count == 1
            ? resultTypes[0]
            : UnionType.CreateFromResolvedTypes(resultTypes.ToArray());
    }

    private static List<List<FlowTupleLayoutItem>> BuildFlowTupleLayouts(TupleType tuple, int depth)
    {
        var layouts = new List<List<FlowTupleLayoutItem>> { new() };
        if (depth > 16)
        {
            foreach (var layout in layouts)
            {
                for (var i = 0; i < tuple.ElementTypes.Count; i++)
                {
                    var element = tuple.ElementTypes[i];
                    layout.Add(tuple.IsRestElement(i)
                        ? new FlowTupleLayoutItem(TypeRelations.ProjectTupleRestCarrierElementType(element), IsVariable: true)
                        : new FlowTupleLayoutItem(element, IsVariable: false));
                }
            }

            return layouts;
        }

        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            var element = tuple.ElementTypes[i];
            if (!tuple.IsRestElement(i))
            {
                foreach (var layout in layouts)
                {
                    layout.Add(new FlowTupleLayoutItem(element, IsVariable: false));
                }

                continue;
            }

            var segments = BuildFlowRestCarrierLayouts(element, depth + 1);
            var combined = new List<List<FlowTupleLayoutItem>>(layouts.Count * segments.Count);
            foreach (var layout in layouts)
            {
                foreach (var segment in segments)
                {
                    if (combined.Count >= 64)
                    {
                        break;
                    }

                    var next = new List<FlowTupleLayoutItem>(layout.Count + segment.Count);
                    next.AddRange(layout);
                    next.AddRange(segment);
                    combined.Add(next);
                }
            }

            layouts = combined;
        }

        return layouts;
    }

    private static List<List<FlowTupleLayoutItem>> BuildFlowRestCarrierLayouts(TsType rawCarrier, int depth)
    {
        var carrier = TypeRelations.Materialize(rawCarrier);
        if (carrier is TypeParameterType parameter &&
            (parameter.ActualConstraint ?? parameter.Constraint) is { } constraint)
        {
            return BuildFlowRestCarrierLayouts(constraint, depth + 1);
        }

        if (carrier is TupleType nestedTuple)
        {
            return BuildFlowTupleLayouts(nestedTuple, depth + 1);
        }

        if (carrier is UnionType union)
        {
            var layouts = new List<List<FlowTupleLayoutItem>>();
            foreach (var member in union.Types)
            {
                var materializedMember = TypeRelations.Materialize(member);
                if (materializedMember is TupleType memberTuple)
                {
                    foreach (var nestedLayout in BuildFlowTupleLayouts(memberTuple, depth + 1))
                    {
                        if (layouts.Count < 64)
                        {
                            layouts.Add(nestedLayout);
                        }
                    }
                }
                else if (layouts.Count < 64)
                {
                    layouts.Add(
                    [
                        new FlowTupleLayoutItem(
                            TypeRelations.ProjectTupleRestCarrierElementType(member),
                            IsVariable: true),
                    ]);
                }
            }

            if (layouts.Count > 0)
            {
                return layouts;
            }
        }

        return
        [
            [
                new FlowTupleLayoutItem(
                    TypeRelations.ProjectTupleRestCarrierElementType(carrier),
                    IsVariable: true),
            ],
        ];
    }

    private TsType GetPropertyPathTypeForNarrowing(
        FlowState state,
        FlowPath path,
        TsType rootType,
        out bool exists) =>
        GetPropertyPathTypeForNarrowing(state, path, rootType, out exists, out _);

    private TsType GetPropertyPathTypeForNarrowing(
        FlowState state,
        FlowPath path,
        TsType rootType,
        out bool exists,
        out bool usedStatePath)
    {
        usedStatePath = false;
        if (path.Property is null)
        {
            exists = true;
            return rootType;
        }

        if (state.Paths.TryGetValue(path, out var exactType))
        {
            exists = true;
            usedStatePath = true;
            return exactType;
        }

        // Descendant conditions such as `node.children.type === ...` must be evaluated
        // against the already narrowed parent path. Re-reading the declared root type
        // would reintroduce members removed by an earlier guard (for example an array
        // removed by `!isArray(node.children)`), and its non-index `any` property type
        // would then prevent the discriminant from narrowing the parent path.
        var propertyPath = path.Property;
        var remaining = propertyPath;
        var prefixLength = 0;
        var current = rootType;
        while (remaining.Length > 0)
        {
            var separatorIndex = remaining.IndexOf(FlowPathSeparator);
            var segment = separatorIndex < 0 ? remaining : remaining[..separatorIndex];
            prefixLength += segment.Length;
            var prefixPath = new FlowPath(path.Root, propertyPath[..prefixLength]);
            if (state.Paths.TryGetValue(prefixPath, out var narrowedPrefix))
            {
                current = narrowedPrefix;
                usedStatePath = true;
            }
            else
            {
                current = GetFlowPathSegmentTypeForNarrowing(current, segment, out exists);
                if (!exists)
                {
                    return PrimitiveType.Undefined;
                }
            }

            if (separatorIndex < 0)
            {
                break;
            }

            prefixLength++;
            remaining = remaining[(separatorIndex + 1)..];
        }

        exists = true;
        return current;
    }

    private TsType GetPropertyPathTypeForNarrowing(TsType type, string propertyPath, out bool exists)
    {
        if (!propertyPath.Contains(FlowPathSeparator))
        {
            return GetFlowPathSegmentTypeForNarrowing(type, propertyPath, out exists);
        }

        var current = type;
        foreach (var segment in propertyPath.Split(FlowPathSeparator))
        {
            current = GetFlowPathSegmentTypeForNarrowing(current, segment, out var segmentExists);
            if (!segmentExists)
            {
                exists = false;
                return PrimitiveType.Undefined;
            }
        }

        exists = true;
        return current;
    }

    private TsType GetFlowPathSegmentTypeForNarrowing(TsType type, string segment, out bool exists)
    {
        if (_flowElementKeySymbols.TryGetValue(segment, out var keySymbol))
        {
            if (!keySymbol.IsTypeResolved)
            {
                ResolveValueSymbolType(keySymbol, topLevel: false);
            }

            return GetElementAccessTypeForNarrowing(type, keySymbol.Type, out exists);
        }

        return GetPropertyTypeForNarrowing(type, DecodeFlowPathProperty(segment), out exists);
    }

    private TsType GetElementAccessTypeForNarrowing(TsType rawType, TsType rawIndexType, out bool exists)
    {
        var type = TypeRelations.Materialize(rawType);
        var indexType = TypeRelations.Materialize(rawIndexType);
        while (indexType is TypeParameterType { Constraint: not null } constrainedIndex)
        {
            indexType = TypeRelations.Materialize(constrainedIndex.Constraint);
        }

        if (indexType is UnionType indexUnion)
        {
            var indexed = new List<TsType>();
            foreach (var member in FlattenUnionMembers(indexUnion))
            {
                var memberType = GetElementAccessTypeForNarrowing(type, member, out var memberExists);
                if (memberExists)
                {
                    indexed.Add(memberType);
                }
            }

            exists = indexed.Count > 0;
            return CombineFlowTypes(indexed);
        }

        if (type is UnionType union)
        {
            var indexed = new List<TsType>();
            foreach (var member in FlattenUnionMembers(union))
            {
                if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                {
                    continue;
                }

                var memberType = GetElementAccessTypeForNarrowing(member, indexType, out var memberExists);
                if (memberExists)
                {
                    indexed.Add(memberType);
                }
            }

            exists = indexed.Count > 0;
            return CombineFlowTypes(indexed);
        }

        if (type is TypeParameterType { Constraint: not null } constrainedType)
        {
            return GetElementAccessTypeForNarrowing(constrainedType.Constraint, indexType, out exists);
        }

        if (type is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            exists = false;
            return PrimitiveType.Undefined;
        }

        // Namespace element accesses resolve literal keys through the same export lookup
        // used by dotted flow paths (pinned typescript-go getAccessedPropertyName).
        if (type is ModuleNamespaceType namespaceType)
        {
            if (TypeOperations.TryGetLiteralKey(indexType, out var propertyName))
            {
                return GetPropertyTypeForNarrowing(namespaceType, propertyName, out exists);
            }

            exists = false;
            return PrimitiveType.Undefined;
        }

        if (type is ObjectType obj)
        {
            if (TypeOperations.TryGetLiteralKey(indexType, out var propertyName))
            {
                var propertyType = GetPropertyTypeForNarrowing(obj, propertyName, out exists);
                if (!exists && obj.GetIndexValueType(indexType) is { } literalIndexType)
                {
                    exists = true;
                    return literalIndexType;
                }

                return propertyType;
            }

            if (obj.GetIndexValueType(indexType) is { } indexValueType)
            {
                exists = true;
                return indexValueType;
            }

            exists = false;
            return PrimitiveType.Undefined;
        }

        exists = true;
        return ResolveElementAccessType(type, indexType);
    }

    private void ApplyInNarrowing(FlowState state, BinaryExpressionSyntax binary, bool whenTrue)
    {
        if (!TryEvalPropertyKey(binary.Left, out var propertyName) ||
            !TryGetStructuralFlowPath(binary.Right, out var path) ||
            path.Root is null)
        {
            return;
        }

        if (path.Property is null)
        {
            SetFlowType(state, path.Root, NarrowTypeForIn(GetFlowType(state, path.Root), propertyName, whenTrue));
            if (whenTrue &&
                state.Assigned.TryGetValue(path.Root, out var rootAssigned) &&
                !rootAssigned)
            {
                state.Assigned[path.Root] = true;
            }

            return;
        }

        NarrowFlowPath(state, path, type => NarrowTypeForIn(type, propertyName, whenTrue));
    }

    private TsType NarrowTypeForIn(TsType rawType, string propertyName, bool whenTrue) =>
        NarrowTypeForIn(rawType, propertyName, whenTrue, allowUnknownPropertyIntersection: true);

    private TsType NarrowTypeForIn(
        TsType rawType,
        string propertyName,
        bool whenTrue,
        bool allowUnknownPropertyIntersection)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } or DeferredType)
        {
            return type;
        }

        if (type is PrimitiveType { DisplayName: "object" })
        {
            return whenTrue
                ? allowUnknownPropertyIntersection
                    ? IntersectWithInferredInProperty(type, propertyName)
                    : PrimitiveType.Never
                : type;
        }

        if (type is TypeParameterType { Constraint: not null } constrained)
        {
            var narrowedConstraint = NarrowTypeForIn(constrained.Constraint, propertyName, whenTrue);
            return narrowedConstraint.IsNever
                ? narrowedConstraint
                : constrained.Narrow(narrowedConstraint);
        }

        if (type is UnionType union)
        {
            if (!union.Types.Any(member => HasKnownInProperty(member, propertyName)))
            {
                return whenTrue && allowUnknownPropertyIntersection
                    ? IntersectWithInferredInProperty(type, propertyName)
                    : type;
            }

            var kept = union.Types
                .Select(member => (
                    Member: member,
                    Narrowed: NarrowTypeForIn(member, propertyName, whenTrue, allowUnknownPropertyIntersection: false)))
                .Where(static pair => !pair.Narrowed.IsNever)
                .Select(static pair => pair.Narrowed)
                .ToArray();
            return kept.Length == 0 ? PrimitiveType.Never : kept.Length == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is IntersectionType intersection)
        {
            // Provenance: pinned typescript-go internal/checker/flow.go narrowTypeByInKeyword
            // and isTypePresencePossible. Filtering an intersection by property presence keeps
            // the whole intersection while the property is known, including optional properties;
            // only a required synthesized property makes the false branch impossible.
            if (whenTrue)
            {
                return HasKnownInProperty(intersection, propertyName)
                    ? type
                    : allowUnknownPropertyIntersection
                        ? IntersectWithInferredInProperty(type, propertyName)
                        : PrimitiveType.Never;
            }

            var intersectionProperty = _unionOrIntersectionPropertyResolver
                .GetPropertyOfUnionOrIntersectionType(intersection, propertyName)
                ?.Property;
            return intersectionProperty is null || intersectionProperty.IsOptional || intersectionProperty.CheckFlags.IsPartial()
                ? type
                : PrimitiveType.Never;
        }

        if (type is ArrayType or TupleType)
        {
            var presence = GetInPropertyPresence(type, propertyName);
            if (presence == InPropertyPresence.Required)
            {
                return whenTrue ? type : PrimitiveType.Never;
            }

            if (presence == InPropertyPresence.Possible)
            {
                return type;
            }

            if (!whenTrue)
            {
                return type;
            }

            return allowUnknownPropertyIntersection
                ? IntersectWithInferredInProperty(type, propertyName)
                : PrimitiveType.Never;
        }

        if (type is not ObjectType obj)
        {
            return whenTrue ? PrimitiveType.Never : type;
        }

        var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
        var hasProperty = property is not null || obj.GetIndexValueType(PrimitiveType.String) is not null;
        if (whenTrue)
        {
            if (hasProperty)
            {
                return type;
            }

            return allowUnknownPropertyIntersection
                ? IntersectWithInferredInProperty(type, propertyName)
                : PrimitiveType.Never;
        }

        return property is { IsOptional: false } && !property.CheckFlags.IsPartial()
            ? PrimitiveType.Never
            : type;
    }

    private bool HasKnownInProperty(TsType rawType, string propertyName)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType obj => obj.Properties.Any(property => property.Name == propertyName) ||
                obj.GetIndexValueType(PrimitiveType.String) is not null,
            ArrayType or TupleType => GetInPropertyPresence(type, propertyName) != InPropertyPresence.Unknown,
            UnionType union => union.Types.Any(member => HasKnownInProperty(member, propertyName)),
            IntersectionType intersection => intersection.Types.Any(member => HasKnownInProperty(member, propertyName)),
            TypeParameterType { Constraint: not null } parameter => HasKnownInProperty(parameter.Constraint, propertyName),
            _ => false,
        };
    }

    private InPropertyPresence GetInPropertyPresence(TsType rawType, string propertyName)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is TypeParameterType { Constraint: not null } constrained)
        {
            return GetInPropertyPresence(constrained.Constraint, propertyName);
        }

        if (type is not (ArrayType or TupleType))
        {
            if (type is ObjectType obj)
            {
                var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
                if (property is not null)
                {
                    return property.IsOptional || property.CheckFlags.IsPartial()
                        ? InPropertyPresence.Possible
                        : InPropertyPresence.Required;
                }

                return obj.GetIndexValueType(PrimitiveType.String) is not null
                    ? InPropertyPresence.Possible
                    : InPropertyPresence.Unknown;
            }

            return InPropertyPresence.Unknown;
        }

        if (type is ArrayType array)
        {
            if (IsRequiredArrayLikeInProperty(array.ElementType, array.IsReadonly, propertyName))
            {
                return InPropertyPresence.Required;
            }

            return IsArrayIndexPropertyName(propertyName)
                ? InPropertyPresence.Possible
                : InPropertyPresence.Unknown;
        }

        var tuple = (TupleType)type;
        if (IsRequiredArrayLikeInProperty(GetTupleElementUnion(tuple), tuple.IsReadonly, propertyName))
        {
            return InPropertyPresence.Required;
        }

        if (!IsArrayIndexPropertyName(propertyName))
        {
            return InPropertyPresence.Unknown;
        }

        if (!int.TryParse(
                propertyName,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var tupleIndex))
        {
            return InPropertyPresence.Possible;
        }
        var restIndex = -1;
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            if (tuple.IsRestElement(i))
            {
                restIndex = i;
                break;
            }
        }

        if (restIndex >= 0 && tupleIndex >= restIndex)
        {
            return InPropertyPresence.Possible;
        }

        if (tupleIndex >= tuple.ElementTypes.Count)
        {
            return InPropertyPresence.Possible;
        }

        return tuple.IsOptionalElement(tupleIndex)
            ? InPropertyPresence.Possible
            : InPropertyPresence.Required;
    }

    private bool IsRequiredArrayLikeInProperty(TsType elementType, bool isReadonly, string propertyName) =>
        propertyName == "length" ||
        TryGetArrayLikePropertyType(elementType, isReadonly, new ArrayType(elementType, isReadonly), propertyName, out _) ||
        TryGetObjectPrototypePropertyType(propertyName, out _);

    private static TsType GetTupleElementUnion(TupleType tuple)
    {
        if (tuple.ElementTypes.Count == 0)
        {
            return PrimitiveType.Never;
        }

        return tuple.ElementTypes.Count == 1
            ? tuple.ElementTypes[0]
            : new UnionType(tuple.ElementTypes);
    }

    private static bool IsArrayIndexPropertyName(string propertyName)
    {
        if (propertyName.Length == 0)
        {
            return false;
        }

        if (propertyName is "Infinity" or "-Infinity" or "NaN")
        {
            return true;
        }

        if (!double.TryParse(
                propertyName,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var number) ||
            double.IsNaN(number) ||
            double.IsInfinity(number))
        {
            return false;
        }

        if (number == 0d)
        {
            return propertyName == "0";
        }

        var roundTrip = number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return string.Equals(propertyName, roundTrip, StringComparison.Ordinal) ||
               string.Equals(propertyName, roundTrip.Replace('E', 'e'), StringComparison.Ordinal);
    }

    private static bool TryParseCanonicalTupleIndex(string propertyName, out int index)
    {
        if (string.IsNullOrEmpty(propertyName) ||
            propertyName.Length > 1 && propertyName[0] == '0')
        {
            index = 0;
            return false;
        }

        foreach (var character in propertyName)
        {
            if (character is < '0' or > '9')
            {
                index = 0;
                return false;
            }
        }

        return int.TryParse(
            propertyName,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out index);
    }

    private static TsType IntersectWithInferredInProperty(TsType type, string propertyName)
    {
        // Provenance: pinned typescript-go internal/checker/flow.go narrowTypeByInKeyword.
        // When a successful `name in value` checks a property not present on a constituent,
        // retain the constituent intersected with an object carrying that property as unknown
        // instead of discarding it as never.
        var inferredRecord = new ObjectType(
            null,
            () => [new TsProperty(propertyName, PrimitiveType.Unknown, false, false)]);
        return new IntersectionType([type, inferredRecord]);
    }

    private bool TryGetTypePredicateCall(FlowState state, CallExpressionSyntax call, out ExpressionSyntax argument, out TsType assertedType)
    {
        argument = null!;
        assertedType = null!;
        TsType? calleeType = null;
        if (call.Expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            calleeType = symbol.Type;
        }
        else
        {
            _diagnosticSuppressionDepth++;
            try
            {
                calleeType = CheckExpression(call.Expression);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }
        }

        var materializedCallee = TypeRelations.Materialize(calleeType);
        if (materializedCallee is UnionType)
        {
            materializedCallee = RemoveNullish(materializedCallee);
        }
        var function = materializedCallee switch
        {
            FunctionType { TypePredicate: not null } direct => direct,
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures.FirstOrDefault(static signature => signature.TypePredicate is not null),
            _ => null,
        };
        if (function?.TypePredicate is not { } predicate)
        {
            return false;
        }

        if (!predicate.HasAssertedType)
        {
            return false;
        }

        if (predicate.Kind is TypePredicateKind.This or TypePredicateKind.AssertsThis)
        {
            if (!TryGetTypePredicateReceiver(call.Expression, out argument))
            {
                return false;
            }
        }
        else
        {
            var parameterIndex = -1;
            for (var i = 0; i < function.Parameters.Count; i++)
            {
                if (function.Parameters[i].Name == predicate.ParameterName)
                {
                    parameterIndex = i;
                    break;
                }
            }

            if (parameterIndex < 0 || parameterIndex >= call.Arguments.Count)
            {
                return false;
            }

            argument = call.Arguments[parameterIndex];
        }

        var asserted = predicate.AssertedType;
        if (function.TypeParameters.Count > 0)
        {
            var explicitTypeArguments = call.TypeArguments
                .Select(type => _resolver.ResolveType(type, CurrentTypeEnvironment))
                .ToArray();
            var argumentTypes = new TsType[call.Arguments.Count];
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var preserveConstInference = i < function.Parameters.Count &&
                    function.Parameters[i].Type is TypeParameterType { Identity: TypeParameterSyntax syntax } &&
                    (syntax.Modifiers & SyntaxModifiers.Const) != 0;
                argumentTypes[i] = ResolveFlowExpressionType(state, call.Arguments[i], preserveConstInference);
            }

            var mapping = BindGenericParameters(function.TypeParameters, explicitTypeArguments, function.Parameters, argumentTypes);
            asserted = TypeRelations.Substitute(asserted, mapping);
        }

        assertedType = TypeRelations.Materialize(asserted);
        return true;
    }

    private void ApplyAssertionCallFlowEffects(
        TsType rawCallee,
        IReadOnlyList<ExpressionSyntax> invocationArguments,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        TsType? contextualReturnType = null,
        CallExpressionSyntax? call = null)
    {
        var calleeExpression = HasThisTypePredicateSignature(rawCallee) &&
            _pendingThisTypePredicateCallCallees.Count > 0
                ? _pendingThisTypePredicateCallCallees.Pop()
                : null;
        if (_diagnosticSuppressionDepth > 0 ||
            !TryGetAssertionSignature(
                rawCallee,
                argumentTypes,
                explicitTypeArguments,
                inferredTypeArguments,
                contextualReturnType,
                out var function,
                out var predicate))
        {
            return;
        }

        var assertionTarget = call?.Expression ?? calleeExpression;
        var assertsThis = predicate.Kind == TypePredicateKind.AssertsThis;
        var validTarget = assertionTarget is not null &&
            (assertsThis
                ? IsValidAssertsThisCallTarget(assertionTarget)
                : IsValidAssertionCallTarget(assertionTarget));
        if (assertionTarget is not null &&
            (call?.IsOptional == true && !assertsThis || !validTarget))
        {
            if (call is not null &&
                !call.IsOptional &&
                ReferenceEquals(_currentExpressionStatementCall, call))
            {
                Report(call.Expression.Span, 2776, DiagnosticMessages.Format(2776));
            }

            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkCallExpression and internal/checker/flow.go getEffectsSignature /
        // getTypeOfDottedName. An expression-statement assertion only participates in
        // flow when every name in its dotted call target resolves through an explicit
        // type annotation (or a function/method/class/value-module symbol). A nullable
        // receiver cannot resolve a property through getTypeOfDottedName, so the
        // checker reports TS2775 and leaves the flow state unchanged.
        if (assertionTarget is not null &&
            !TryResolveExplicitAssertionTarget(assertionTarget, out _))
        {
            if (call is not null &&
                !call.IsOptional &&
                ReferenceEquals(_currentExpressionStatementCall, call))
            {
                Report(call.Expression.Span, 2775, DiagnosticMessages.Format(2775));
            }

            return;
        }

        if (predicate.Kind == TypePredicateKind.AssertsThis)
        {
            if (!predicate.HasAssertedType)
            {
                return;
            }

            if (!TryGetAssertionThisReceiver(calleeExpression, out var receiver))
            {
                return;
            }

            if (predicate.IsAssertionCondition)
            {
                ApplyNarrowing(_flow, receiver, whenTrue: true);
            }
            else
            {
                ApplyTypePredicateArgumentNarrowing(_flow, receiver, predicate.AssertedType, whenTrue: true);
            }

            return;
        }

        var parameterIndex = -1;
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (function.Parameters[i].Name == predicate.ParameterName)
            {
                parameterIndex = i;
                break;
            }
        }

        if (parameterIndex < 0 || parameterIndex >= invocationArguments.Count)
        {
            return;
        }

        var argumentExpression = invocationArguments[parameterIndex];
        if (predicate.IsAssertionCondition)
        {
            // `asserts condition` invokes the current flow checker on the asserted expression.
            ApplyNarrowing(_flow, argumentExpression, whenTrue: true);
            return;
        }

        if (TryGetStructuralFlowPath(argumentExpression, out var path) && path.Root is not null)
        {
            NarrowFlowPath(
                _flow,
                path,
                type => NarrowTypeForTypePredicate(type, predicate.AssertedType, whenTrue: true));
        }
    }

    private static bool IsValidAssertionCallTarget(ExpressionSyntax target)
    {
        // Provenance: pinned typescript-go internal/ast/utilities.go IsDottedName.
        switch (target)
        {
            case IdentifierExpressionSyntax:
            case ThisExpressionSyntax:
            case SuperExpressionSyntax:
            case MetaPropertySyntax:
                return true;
            case ParenthesizedExpressionSyntax parenthesized:
                return IsValidAssertionCallTarget(parenthesized.Expression);
            case PropertyAccessExpressionSyntax { IsOptional: false } access
                when !IsOptionalChainParticipant(access):
                return IsValidAssertionCallTarget(access.Expression);
            default:
                return false;
        }
    }

    private bool TryResolveExplicitAssertionTarget(ExpressionSyntax target, out TsType type)
    {
        // Provenance: pinned typescript-go internal/checker/flow.go
        // getTypeOfDottedName and getExplicitTypeOfSymbol.
        switch (target)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryResolveExplicitAssertionTarget(parenthesized.Expression, out type);
            case IdentifierExpressionSyntax identifier:
                if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                    IsExplicitAssertionSymbol(symbol, out var symbolType))
                {
                    type = symbolType;
                    return true;
                }

                break;
            case ThisExpressionSyntax:
                if (_currentThisType is { } thisType &&
                    TypeRelations.Materialize(thisType) is not PrimitiveType { IsAny: true })
                {
                    type = thisType;
                    return true;
                }

                break;
            case SuperExpressionSyntax:
                if (_currentThisType is { } superReceiver)
                {
                    type = superReceiver;
                    return true;
                }

                break;
            case MetaPropertySyntax:
                type = PrimitiveType.Any;
                return true;
            case PropertyAccessExpressionSyntax access:
                if (!TryResolveExplicitAssertionTarget(access.Expression, out var receiver))
                {
                    break;
                }

                receiver = TypeRelations.Materialize(receiver);
                if (receiver is PrimitiveType
                    {
                        DisplayName: "null" or "undefined" or "unknown" or "void" or "never",
                    })
                {
                    break;
                }

                if (receiver is UnionType union &&
                    union.Types.Any(static member =>
                        member is PrimitiveType
                        {
                            DisplayName: "null" or "undefined" or "unknown" or "void" or "never",
                        }))
                {
                    break;
                }

                if (TryGetPropertyType(receiver, access.Name.Value, out type))
                {
                    return true;
                }

                break;
        }

        type = PrimitiveType.Any;
        return false;
    }

    private static bool IsExplicitAssertionSymbol(
        ValueSymbol symbol,
        out TsType type,
        HashSet<ValueSymbol>? active = null)
    {
        if (symbol is ImportedValueSymbol { Target: { } target } imported)
        {
            active ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
            if (active.Add(symbol))
            {
                var resolution = target.ResolveExportCore(
                    imported.ExportName,
                    new HashSet<ExportLookupKey>());
                if (resolution.Status == ExportLookupStatus.Found &&
                    resolution.Binding?.ValueSymbol is { } targetSymbol &&
                    IsExplicitAssertionSymbol(targetSymbol, out _, active))
                {
                    type = symbol.Type;
                    return true;
                }
            }

            type = PrimitiveType.Any;
            return false;
        }

        if (symbol.IsFunction ||
            symbol.FunctionDeclaration is not null ||
            symbol.ClassDeclaration is not null ||
            symbol.EnumDeclaration is not null ||
            symbol.EnumDeclarations.Count > 0 ||
            ValueSymbol.IsNamespaceValueSymbol(symbol) ||
            TypeRelations.Materialize(symbol.Type) is ModuleNamespaceType)
        {
            type = symbol.Type;
            return true;
        }

        if (symbol.HasExplicitTypeAnnotation ||
            symbol.VariableDeclaration?.Type is not null)
        {
            type = symbol.Type;
            return true;
        }

        type = PrimitiveType.Any;
        return false;
    }

    private static bool TryGetTypePredicateReceiver(ExpressionSyntax? calleeExpression, out ExpressionSyntax receiver)
    {
        receiver = null!;
        if (calleeExpression is PropertyAccessExpressionSyntax access)
        {
            receiver = UnwrapParentheses(access.Expression);
            return true;
        }

        return false;
    }

    private static bool TryGetAssertionThisReceiver(ExpressionSyntax? calleeExpression, out ExpressionSyntax receiver)
    {
        while (calleeExpression is ParenthesizedExpressionSyntax parenthesized)
        {
            calleeExpression = parenthesized.Expression;
        }

        if (calleeExpression is PropertyAccessExpressionSyntax access)
        {
            receiver = UnwrapParentheses(access.Expression);
            return true;
        }

        receiver = null!;
        return false;
    }

    private static bool IsValidAssertsThisCallTarget(ExpressionSyntax target)
    {
        while (target is ParenthesizedExpressionSyntax parenthesized)
        {
            target = parenthesized.Expression;
        }

        return target is PropertyAccessExpressionSyntax access &&
            IsDottedAssertionReference(access.Expression);
    }

    private static bool IsDottedAssertionReference(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression switch
        {
            IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or MetaPropertySyntax => true,
            PropertyAccessExpressionSyntax access => IsDottedAssertionReference(access.Expression),
            _ => false,
        };
    }

    private void ApplyTypePredicateArgumentNarrowing(
        FlowState state,
        ExpressionSyntax argument,
        TsType assertedType,
        bool whenTrue)
    {
        if (TryGetStructuralFlowPath(argument, out var path) && path.Root is not null)
        {
            NarrowFlowPath(state, path, type => NarrowTypeForTypePredicate(type, assertedType, whenTrue));
        }
    }

    private bool TryGetAssertionSignature(
        TsType rawCallee,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        TsType? contextualReturnType,
        out FunctionType function,
        out TypePredicateInfo predicate)
    {
        foreach (var candidate in EnumerateCallSignatures(TypeRelations.Materialize(rawCallee)))
        {
            if (!TryMatchSignature(
                    candidate.TypeParameters,
                    candidate.Parameters,
                    argumentTypes,
                    explicitTypeArguments,
                    inferredTypeArguments,
                    out var mapping,
                    out var substitutedParameters,
                    candidate.ReturnType,
                    contextualReturnType) ||
                !ArgumentsAssignable(substitutedParameters, argumentTypes))
            {
                continue;
            }

            // Provenance: pinned typescript-go internal/checker/flow.go
            // getTypePredicateOfSignature / getEffectsSignature. Flow effects come from
            // the overload selected by ordinary invocation order, even when another
            // applicable overload happens to carry an assertion predicate.
            function = candidate;
            if (candidate.TypePredicate is not { IsAsserts: true } candidatePredicate)
            {
                predicate = null!;
                return false;
            }

            predicate = mapping is null ||
                (!candidatePredicate.HasAssertedType && candidatePredicate.AssertedType is null)
                ? candidatePredicate
                : candidatePredicate with
                {
                    AssertedType = TypeRelations.Materialize(
                        TypeRelations.Substitute(candidatePredicate.AssertedType, mapping)),
                };
            return true;
        }

        function = null!;
        predicate = null!;
        return false;

        static IEnumerable<FunctionType> EnumerateCallSignatures(TsType rawType)
        {
            switch (TypeRelations.Materialize(rawType))
            {
                case FunctionType direct:
                    yield return direct;
                    break;
                case ObjectType { CallSignatures.Count: > 0 } callable:
                    foreach (var signature in callable.CallSignatures)
                    {
                        yield return signature;
                    }

                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        foreach (var signature in EnumerateCallSignatures(member))
                        {
                            yield return signature;
                        }
                    }

                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        foreach (var signature in EnumerateCallSignatures(member))
                        {
                            yield return signature;
                        }
                    }

                    break;
            }
        }
    }

    private TsType ResolveFlowExpressionType(FlowState state, ExpressionSyntax expression, bool preserveConstInference = false)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            var type = GetFlowType(state, path.Root);
            if (path.Property is null)
            {
                return type;
            }

            var propertyType = GetPropertyPathTypeForNarrowing(state, path, type, out var exists);
            return exists ? propertyType : PrimitiveType.Any;
        }

        if (expression is LiteralExpressionSyntax literal)
        {
            return ResolveLiteral(literal);
        }

        if (expression is ArrayLiteralExpressionSyntax array &&
            array.Elements.All(static element => element is not SpreadElementSyntax and not OmittedExpressionSyntax))
        {
            var elementTypes = array.Elements
                .Select(element => ResolveFlowExpressionType(state, element, preserveConstInference))
                .ToArray();
            if (preserveConstInference)
            {
                return new TupleType(elementTypes);
            }

            var elementType = elementTypes.Length == 0
                ? PrimitiveType.Any
                : CreateCollapsedUnion(elementTypes.Select(WidenType));
            return new ArrayType(elementType);
        }

        var previousFlow = _flow;
        _flow = state.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private TsType NarrowTypeForTypePredicate(
        TsType type,
        TsType assertedType,
        bool whenTrue,
        int constraintDepth = 0)
    {
        type = TypeRelations.Materialize(type);
        assertedType = TypeRelations.Materialize(assertedType);

        // Provenance: pinned typescript-go internal/checker/flow.go
        // narrowTypeByTypePredicate. Do not narrow `any` to the global `Object` or
        // `Function` interfaces; the original untyped value must survive both the true
        // and false branches (and `asserts` calls) so arbitrary property access remains valid.
        if (IsFlowAnyType(type) && IsGlobalObjectOrFunctionInstance(assertedType))
        {
            return type;
        }

        // The pinned checker substitutes a union constraint for a generic reference before
        // applying control-flow narrowing (getNarrowableTypeForReference). Predicates are one
        // such narrowing context, so narrow the constraint itself instead of preserving a bare
        // type parameter whose members can no longer be filtered.
        if (constraintDepth < 16 &&
            type is TypeParameterType { Constraint: not null } constrainedParameter)
        {
            var constraint = TypeRelations.Materialize(constrainedParameter.Constraint);
            if (constraint is UnionType)
            {
                var narrowedConstraint = NarrowTypeForTypePredicate(
                    constraint,
                    assertedType,
                    whenTrue,
                    constraintDepth + 1);
                if (IsFlowNeverType(narrowedConstraint))
                {
                    return PrimitiveType.Never;
                }

                if (whenTrue && TypeRelations.Materialize(assertedType) is not ArrayType)
                {
                    return narrowedConstraint;
                }

                // Keep the enclosing type-variable identity on negated branches and on
                // Array.isArray guards so generic inference retains the outer parameter.
                return constrainedParameter.Narrow(narrowedConstraint);
            }
        }

        if (whenTrue)
        {
            return NarrowTypeForTypePredicateTrue(type, assertedType);
        }

        if (type is PrimitiveType { DisplayName: "unknown" } &&
            CoversAllPrimitiveAndNullish(assertedType))
        {
            return PrimitiveType.Object;
        }

        var trueType = NarrowTypeForTypePredicateTrue(type, assertedType);
        return FilterFlowType(type, member => !IsFlowTypeSubsetOf(member, trueType));
    }

    private static bool CoversAllPrimitiveAndNullish(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        var members = type is UnionType union
            ? FlattenUnionMembers(union)
            : [type];
        var covered = 0;
        foreach (var rawMember in members)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is not PrimitiveType primitive)
            {
                return false;
            }

            switch (primitive.DisplayName)
            {
                case "string":
                    covered |= 1;
                    break;
                case "number":
                    covered |= 2;
                    break;
                case "boolean":
                    covered |= 4;
                    break;
                case "bigint":
                    covered |= 8;
                    break;
                case "symbol":
                    covered |= 16;
                    break;
                case "null":
                    covered |= 32;
                    break;
                case "undefined":
                    covered |= 64;
                    break;
                default:
                    return false;
            }
        }

        return covered == 127;
    }

    // Provenance: internal/checker/flow.go getNarrowedTypeWorker. First retain or select the
    // directly related constituents, then intersect generic constituents whose constraints allow
    // the asserted type. If no constituent matched, fall back to the most specific assignable
    // type or a structural intersection rather than replacing the current type wholesale.
    private static TsType NarrowTypeForTypePredicateTrue(TsType type, TsType candidate)
    {
        type = TypeRelations.Materialize(type);
        candidate = TypeRelations.Materialize(candidate);
        if (IsFlowAnyType(type) || IsFlowUnknownType(type))
        {
            return candidate;
        }

        if (FlowTypesMatch(type, candidate))
        {
            return type;
        }

        var candidateMembers = candidate is UnionType candidateUnion
            ? FlattenUnionMembers(candidateUnion).ToArray()
            : [candidate];
        var narrowedMembers = new List<TsType>(candidateMembers.Length);
        foreach (var candidateMember in candidateMembers)
        {
            var directlyRelated = MapTypePredicateCandidate(type, candidateMember);
            if (!IsFlowNeverType(directlyRelated))
            {
                narrowedMembers.Add(directlyRelated);
                continue;
            }

            var instantiableRelated = MapInstantiablePredicateCandidate(type, candidateMember);
            if (!IsFlowNeverType(instantiableRelated))
            {
                narrowedMembers.Add(instantiableRelated);
            }
        }

        var narrowed = CombineFlowTypes(narrowedMembers);
        if (!IsFlowNeverType(narrowed))
        {
            return narrowed;
        }

        if (TypeRelations.IsAssignableTo(candidate, type))
        {
            return candidate;
        }

        if (TypeRelations.IsAssignableTo(type, candidate))
        {
            return type;
        }

        return IntersectFlowTypes(type, candidate);
    }

    private static TsType MapTypePredicateCandidate(TsType type, TsType candidate)
    {
        type = TypeRelations.Materialize(type);
        if (type is not UnionType union)
        {
            return MapNonUnionTypePredicateCandidate(type, candidate);
        }

        var mapped = new List<TsType>();
        foreach (var member in FlattenUnionMembers(union))
        {
            var narrowed = MapTypePredicateConstituent(member, candidate);
            if (!IsFlowNeverType(narrowed))
            {
                mapped.Add(narrowed);
            }
        }

        return CombineFlowTypes(mapped);
    }

    private static TsType MapTypePredicateConstituent(TsType member, TsType candidate)
    {
        member = TypeRelations.Materialize(member);
        candidate = TypeRelations.Materialize(candidate);
        return IsPredicateSubtypeOf(member, candidate) ? member : PrimitiveType.Never;
    }

    private static TsType MapNonUnionTypePredicateCandidate(TsType type, TsType candidate)
    {
        if (IsPredicateSubtypeOf(type, candidate))
        {
            return type;
        }

        if (!TypeRelations.IsAssignableTo(candidate, type))
        {
            return PrimitiveType.Never;
        }

        // A non-union source keeps its declared members when the predicate target is only
        // assignable because those source members are optional (for example Function is
        // assignable to an all-optional ComponentOptions interface). Use the intersection
        // when the target omits declared source properties so their accesses remain valid.
        if (HasSourcePropertyMissingFromCandidate(type, candidate))
        {
            return IntersectFlowTypes(type, candidate);
        }

        return candidate;
    }

    private static bool HasSourcePropertyMissingFromCandidate(
        TsType rawType,
        TsType candidate,
        int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType sourceObject => sourceObject.Properties.Any(property =>
                !HasPredicateProperty(candidate, property.Name)),
            IntersectionType intersection => intersection.Types.Any(member =>
                HasSourcePropertyMissingFromCandidate(member, candidate, depth + 1)),
            TypeParameterType { Constraint: { } constraint } =>
                HasSourcePropertyMissingFromCandidate(constraint, candidate, depth + 1),
            _ => false,
        };
    }

    // The pinned flow checker uses the subtype relation (not plain assignability) when picking
    // the more specific constituent. In particular, subtype requires every optional target
    // property to be present on a named source type; this prevents a base interface from
    // replacing a richer union constituent that actually carries a predicate's properties.
    private static bool IsPredicateSubtypeOf(TsType rawSource, TsType rawTarget)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (ReferenceEquals(source, target) || IsFlowNeverType(source))
        {
            return true;
        }

        if (target is UnionType targetUnion)
        {
            return FlattenUnionMembers(targetUnion)
                .Any(member => IsPredicateSubtypeOf(source, member));
        }

        if (target is IntersectionType targetIntersection)
        {
            return targetIntersection.Types.All(member => IsPredicateSubtypeOf(source, member));
        }

        if (!TypeRelations.IsAssignableTo(source, target))
        {
            return false;
        }

        if (!RequiresPredicateSourceProperties(source) || target is not ObjectType targetObject)
        {
            return true;
        }

        foreach (var property in targetObject.Properties)
        {
            if (!HasPredicateProperty(source, property.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RequiresPredicateSourceProperties(TsType source) =>
        source switch
        {
            ObjectType { IsArrayDerived: true } or
            ObjectType { CallSignatures.Count: > 0 } or
            ObjectType { ConstructSignatures.Count: > 0 } or
            ArrayType or TupleType or FunctionType or ConstructorType => false,
            _ => true,
        };

    private static bool HasPredicateProperty(TsType rawType, string propertyName)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType obj => obj.Properties.Any(property => property.Name == propertyName),
            IntersectionType intersection => intersection.Types.Any(member => HasPredicateProperty(member, propertyName)),
            UnionType union => union.Types.All(member => HasPredicateProperty(member, propertyName)),
            TypeParameterType { Constraint: not null } parameter =>
                HasPredicateProperty(parameter.Constraint, propertyName),
            TypeParameterType { ActualConstraint: not null } parameter =>
                HasPredicateProperty(parameter.ActualConstraint, propertyName),
            _ => false,
        };
    }

    private static TsType MapInstantiablePredicateCandidate(TsType rawType, TsType candidate)
    {
        var type = TypeRelations.Materialize(rawType);
        var members = type is UnionType union
            ? FlattenUnionMembers(union).ToArray()
            : [type];
        var mapped = new List<TsType>();
        foreach (var member in members)
        {
            var instantiable = TypeRelations.Materialize(member);
            if (!IsPredicateInstantiable(instantiable))
            {
                continue;
            }

            var constraint = GetPredicateBaseConstraint(instantiable, depth: 0);
            if (constraint is null || IsPredicateSubtypeOf(candidate, constraint))
            {
                mapped.Add(IntersectFlowTypes(instantiable, candidate));
            }
        }

        return CombineFlowTypes(mapped);
    }

    private static bool IsPredicateInstantiable(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if ((TypeFlagsClassifier.GetFlags(type) & TypeFlags.Instantiable) != TypeFlags.None)
        {
            return true;
        }

        return type switch
        {
            UnionType union => union.Types.Any(IsPredicateInstantiable),
            IntersectionType intersection => intersection.Types.Any(IsPredicateInstantiable),
            _ => false,
        };
    }

    private static TsType? GetPredicateBaseConstraint(TsType rawType, int depth)
    {
        if (depth >= 16)
        {
            return null;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case TypeParameterType parameter:
                var constraint = parameter.ActualConstraint ?? parameter.Constraint;
                return constraint is null ? null : TypeRelations.Materialize(constraint);
            case IntersectionType intersection:
                var constraints = new List<TsType>();
                foreach (var member in intersection.Types)
                {
                    if (GetPredicateBaseConstraint(member, depth + 1) is { } memberConstraint)
                    {
                        constraints.Add(memberConstraint);
                    }
                    else if (!IsPredicateInstantiable(member))
                    {
                        constraints.Add(TypeRelations.Materialize(member));
                    }
                }

                return constraints.Count == 0 ? null : IntersectFlowTypes(constraints.ToArray());
            default:
                return null;
        }
    }

    private static TsType FilterFlowType(TsType rawType, Func<TsType, bool> predicate)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "boolean" })
        {
            var keptBooleanMembers = new List<TsType>(2);
            if (predicate(BooleanTrueLiteral))
            {
                keptBooleanMembers.Add(BooleanTrueLiteral);
            }

            if (predicate(BooleanFalseLiteral))
            {
                keptBooleanMembers.Add(BooleanFalseLiteral);
            }

            return keptBooleanMembers.Count == 2
                ? type
                : CombineFlowTypes(keptBooleanMembers);
        }

        if (type is EnumType { IsNumeric: true, HasUnknownValues: false } enumType &&
            enumType.KnownNumericValues.Count > 0)
        {
            var knownValues = enumType.KnownNumericValues.Distinct().ToArray();
            var keptMembers = new List<TsType>(knownValues.Length);
            foreach (var knownValue in knownValues)
            {
                var memberType = CreateFlowEnumMemberType(enumType, knownValue);
                if (predicate(memberType))
                {
                    keptMembers.Add(memberType);
                }
            }

            if (keptMembers.Count == knownValues.Length)
            {
                return type;
            }

            return CombineFlowTypes(keptMembers);
        }

        if (type is not UnionType union)
        {
            return predicate(type) ? type : PrimitiveType.Never;
        }

        var sourceMembers = FlattenUnionMembers(union).ToArray();
        var kept = new List<TsType>(sourceMembers.Length);
        var changed = false;
        foreach (var member in sourceMembers)
        {
            var filteredMember = FilterFlowType(member, predicate);
            if (IsFlowNeverType(filteredMember))
            {
                changed = true;
                continue;
            }

            changed |= !ReferenceEquals(filteredMember, member);
            kept.Add(filteredMember);
        }

        return !changed && kept.Count == sourceMembers.Length ? type : CombineFlowTypes(kept);
    }

    private static TsType CreateFlowEnumMemberType(EnumType enumType, double value)
    {
        var memberName = enumType.GetNumericMemberName(value);
        if (memberName is not null)
        {
            return new LiteralType(
                new ExpressionSyntaxValue($"{enumType.Name}.{memberName}"),
                PrimitiveType.Number,
                underlyingValue: TemplateLiteralFormatting.FormatJsNumber(value));
        }

        return new EnumType(
            enumType.Name,
            [value],
            hasUnknownValues: false,
            isNumeric: true);
    }

    // Provenance: internal/checker/relater.go isTypeSubsetOf. This is deliberately source-set
    // membership rather than assignability: `any` is assignable to `string`, but is not a subset
    // of the narrowed true branch for `x is string` and must survive negation.
    private static bool IsFlowTypeSubsetOf(TsType rawSource, TsType rawTarget)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (FlowTypesMatch(source, target) || IsFlowNeverType(source))
        {
            return true;
        }

        if (source is EnumType &&
            TypeRelations.IsAssignableTo(source, target))
        {
            return true;
        }

        if (source is LiteralType sourceLiteral &&
            target is PrimitiveType targetPrimitive &&
            sourceLiteral.BaseType.DisplayName == targetPrimitive.DisplayName)
        {
            return true;
        }

        if (source is LiteralType { UnderlyingValue: not null } enumLiteral &&
            target is EnumType targetEnum &&
            TrySplitEnumMemberDisplayName(enumLiteral.DisplayName, out var enumName) &&
            enumName == targetEnum.Name)
        {
            return true;
        }

        return target is UnionType targetUnion &&
            IsFlowTypeSubsetOfUnion(source, FlattenUnionMembers(targetUnion).ToArray());
    }

    private static bool IsFlowTypeSubsetOfUnion(TsType source, TsType[] targetMembers)
    {
        if (source is UnionType sourceUnion)
        {
            foreach (var member in FlattenUnionMembers(sourceUnion))
            {
                if (!IsFlowTypeSubsetOfUnion(member, targetMembers))
                {
                    return false;
                }
            }

            return true;
        }

        if (source is EnumType { IsNumeric: true } &&
            targetMembers.Any(static member => member is PrimitiveType { DisplayName: "number" }))
        {
            return true;
        }

        return targetMembers.Any(member => FlowTypesMatch(source, member));
    }

    private static bool IsFlowNeverType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type.IsNever || type is UnionType { Types.Count: 0 };
    }

    // A syntax-level union such as `any | string` retains a UnionType envelope whose single
    // member is `any` (the same is true for `unknown`). The pinned checker canonicalizes those
    // to the intrinsic type, so predicate narrowing must inspect the classified kind rather than
    // only matching PrimitiveType instances.
    private static bool IsFlowAnyType(TsType rawType) =>
        (TypeFlagsClassifier.GetFlags(TypeRelations.Materialize(rawType)) & TypeFlags.Any) != TypeFlags.None;

    private static bool IsFlowUnknownType(TsType rawType) =>
        (TypeFlagsClassifier.GetFlags(TypeRelations.Materialize(rawType)) & TypeFlags.Unknown) != TypeFlags.None;

    private static TsType IntersectFlowTypes(params TsType[] types)
    {
        if (types.Length == 0)
        {
            return PrimitiveType.Unknown;
        }

        return SimplifyPredicateIntersection(IntersectionType.CreateNormalized(types));
    }

    private static TsType SimplifyPredicateIntersection(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType union)
        {
            var sourceMembers = FlattenUnionMembers(union).ToArray();
            var changed = false;
            var simplifiedMembers = new List<TsType>(sourceMembers.Length);
            foreach (var member in sourceMembers)
            {
                var simplified = SimplifyPredicateIntersection(member);
                changed |= !ReferenceEquals(simplified, member);
                if (!IsFlowNeverType(simplified))
                {
                    simplifiedMembers.Add(simplified);
                }
            }

            return changed || simplifiedMembers.Count != union.Types.Count
                ? CombineFlowTypes(simplifiedMembers)
                : type;
        }

        return type is IntersectionType intersection &&
            IsDisjointPredicateIntersection(intersection.Types)
            ? PrimitiveType.Never
            : type;
    }

    private static bool IsDisjointPredicateIntersection(IReadOnlyList<TsType> members)
    {
        var includes = TypeFlags.None;
        foreach (var rawMember in members)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is IntersectionType nested)
            {
                if (IsDisjointPredicateIntersection(nested.Types))
                {
                    return true;
                }

                continue;
            }

            var flags = TypeFlagsClassifier.GetFlags(member) & TypeFlags.IncludesMask;
            if ((flags & TypeFlags.Unknown) != TypeFlags.None)
            {
                continue;
            }

            includes |= flags;
        }

        const TypeFlags disjointDomains = TypeFlags.DisjointDomains;
        if (TypeRelations.StrictNullChecks &&
            (includes & TypeFlags.Nullable) != TypeFlags.None &&
            (includes & (TypeFlags.Object | TypeFlags.NonPrimitive)) != TypeFlags.None)
        {
            return true;
        }

        return HasDisjointDomain(includes, TypeFlags.NonPrimitive, disjointDomains) ||
            HasDisjointDomain(includes, TypeFlags.StringLike, disjointDomains) ||
            HasDisjointDomain(includes, TypeFlags.NumberLike, disjointDomains) ||
            HasDisjointDomain(includes, TypeFlags.BigIntLike, disjointDomains) ||
            HasDisjointDomain(includes, TypeFlags.ESSymbolLike, disjointDomains) ||
            HasDisjointDomain(includes, TypeFlags.VoidLike, disjointDomains);
    }

    private static bool HasDisjointDomain(
        TypeFlags includes,
        TypeFlags domain,
        TypeFlags disjointDomains) =>
        (includes & domain) != TypeFlags.None &&
        (includes & (disjointDomains & ~domain)) != TypeFlags.None;

    private static IEnumerable<TsType> FlattenUnionMembers(TsType rawType, int depth = 0)
    {
        var visited = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(TsType Type, int Depth)>();
        pending.Push((rawType, depth));
        while (pending.Count > 0)
        {
            var (candidate, currentDepth) = pending.Pop();
            var type = TypeRelations.Materialize(candidate);
            if (type is UnionType union && currentDepth < 32)
            {
                if (!visited.Add(union))
                {
                    continue;
                }

                for (var i = union.Types.Count - 1; i >= 0; i--)
                {
                    pending.Push((union.Types[i], currentDepth + 1));
                }

                continue;
            }

            yield return type;
        }
    }

    private bool TryEvalPropertyKey(ExpressionSyntax expression, out string name)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (TryEvalComparisonValue(expression, out var value) && TypeOperations.TryGetLiteralKey(value, out name))
        {
            return true;
        }

        // Provenance: internal/checker/flow.go tryGetNameFromEntityNameExpression.
        // Resolve literal element keys from the constant binding's declared type as well.
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
            symbol.IsConst &&
            symbol.VariableDeclaration is not null)
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            if (TypeOperations.TryGetLiteralKey(TypeRelations.Materialize(symbol.Type), out name))
            {
                return true;
            }
        }

        name = string.Empty;
        return false;
    }

    private TsType NarrowTypeForTypeof(TsType type, string kind, bool keep)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { IsAny: true } || type is DeferredType)
        {
            return type;
        }

        if (type.IsNever)
        {
            return type;
        }

        if (type is PrimitiveType { DisplayName: "unknown" })
        {
            if (!keep)
            {
                return type;
            }

            return kind switch
            {
                "string" => PrimitiveType.String,
                "number" => PrimitiveType.Number,
                "boolean" => PrimitiveType.Boolean,
                "bigint" => PrimitiveType.BigInt,
                "symbol" => PrimitiveType.Symbol,
                "undefined" => PrimitiveType.Undefined,
                "function" when _libraries is not null &&
                    _libraries.TryGetType("Function", out var functionSymbol) =>
                    TypeRelations.Materialize(functionSymbol.Type),
                // JavaScript reports `typeof null === "object"`, so narrowing unknown by
                // `typeof value === "object"` retains null until a truthiness check removes it.
                "object" => StrictNullChecks
                    ? new UnionType([PrimitiveType.Object, PrimitiveType.Null])
                    : PrimitiveType.Object,
                _ => type,
            };
        }

        if (type is UnionType union)
        {
            var kept = union.Types
                .Select(member => NarrowTypeForTypeof(member, kind, keep))
                .Where(static member => !member.IsNever)
                .ToArray();
            return kept.Length switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        if (type is TypeParameterType parameter)
        {
            if (parameter.Constraint is not null)
            {
                var narrowed = NarrowTypeForTypeof(parameter.Constraint, kind, keep);
                return narrowed.IsNever ? narrowed : parameter.Narrow(narrowed);
            }

            if (!keep)
            {
                return parameter;
            }

            // Provenance: pinned typescript-go internal/checker/flow.go narrowTypeByTypeFacts
            // and checker.go getTypeFactsWorker. An unconstrained type parameter has the facts
            // of its unknown constraint: matching a typeof kind intersects T with the implied
            // type instead of collapsing the generic reference to never.
            if (kind == "function" &&
                _libraries is not null &&
                _libraries.TryGetType("Function", out var functionSymbol))
            {
                return IntersectFlowTypes(parameter, functionSymbol.Type);
            }

            var impliedType = kind switch
            {
                "string" => PrimitiveType.String,
                "number" => PrimitiveType.Number,
                "boolean" => PrimitiveType.Boolean,
                "bigint" => PrimitiveType.BigInt,
                "symbol" => PrimitiveType.Symbol,
                "undefined" => PrimitiveType.Undefined,
                "object" when StrictNullChecks => new UnionType([
                    IntersectFlowTypes(parameter, PrimitiveType.Null),
                    IntersectFlowTypes(parameter, PrimitiveType.Object),
                ]),
                "object" => IntersectFlowTypes(parameter, PrimitiveType.Object),
                _ => null,
            };
            return impliedType is null ? parameter : IntersectFlowTypes(parameter, impliedType);
        }

        var matches = MatchesTypeofKind(type, kind);
        if (keep)
        {
            if (matches &&
                kind is "bigint" or "symbol" &&
                type is LiteralType literal)
            {
                return literal.BaseType;
            }

            return matches ? type : PrimitiveType.Never;
        }

        return matches ? PrimitiveType.Never : type;
    }

    private static bool MatchesTypeofKind(TsType type, string kind)
    {
        type = TypeRelations.Materialize(type);
        return kind switch
        {
            "string" => type is PrimitiveType { DisplayName: "string" } or LiteralType { BaseType.DisplayName: "string" },
            "number" => type is PrimitiveType { DisplayName: "number" } or LiteralType { BaseType.DisplayName: "number" } or EnumType { IsNumeric: true },
            "boolean" => type is PrimitiveType { DisplayName: "boolean" } or LiteralType { BaseType.DisplayName: "boolean" },
            "undefined" => type is PrimitiveType { DisplayName: "undefined" or "void" },
            "bigint" => type is PrimitiveType { DisplayName: "bigint" } or LiteralType { BaseType.DisplayName: "bigint" },
            "symbol" => type is PrimitiveType { DisplayName: "symbol" } or LiteralType { BaseType.DisplayName: "symbol" },
            "function" => type is FunctionType or ConstructorType or
                ObjectType { CallSignatures.Count: > 0 } or
                ObjectType { ConstructSignatures.Count: > 0 },
            "object" => type is PrimitiveType { DisplayName: "null" or "object" } or
                ArrayType or TupleType or
                ObjectType { CallSignatures.Count: 0, ConstructSignatures.Count: 0 },
            _ => false,
        };
    }

    private static readonly TsType BooleanTrueLiteral =
        new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean);

    private static readonly TsType BooleanFalseLiteral =
        new LiteralType(new ExpressionSyntaxValue("false"), PrimitiveType.Boolean);

    private static readonly TsType EmptyStringLiteral =
        new LiteralType(new ExpressionSyntaxValue("\"\""), PrimitiveType.String);

    private TsType NarrowTypeAgainstOtherType(TsType target, TsType other, bool loose)
    {
        other = TypeRelations.Materialize(other);
        var otherMembers = other is UnionType union
            ? union.Types
            : new[] { other };
        var narrowedMembers = new List<TsType>();
        foreach (var member in otherMembers)
        {
            var narrowed = NarrowTypeForEquality(
                target,
                member,
                equal: true,
                loose);
            if (!narrowed.IsNever)
            {
                narrowedMembers.Add(narrowed);
            }
        }

        return narrowedMembers.Count switch
        {
            0 => PrimitiveType.Never,
            1 => narrowedMembers[0],
            _ => UnionType.CreateFromResolvedTypes(narrowedMembers.ToArray()),
        };
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getAdjustedTypeWithFacts replaces unknown with `{}` | null | undefined before
    // filtering nullable facts, so excluding one nullish value leaves `{}` plus the other.
    private static readonly ObjectType FlowEmptyObjectType = new(null);

    private TsType NarrowTypeForTruthy(TsType type, bool truthy)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } || type is DeferredType)
        {
            return type;
        }

        if (type.IsNever)
        {
            return type;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go getDefinitelyFalsyPartOfType
        // and TypeFacts boolean narrowing; truthiness narrows boolean to its true/false literal.
        if (type is PrimitiveType { DisplayName: "boolean" })
        {
            return truthy ? BooleanTrueLiteral : BooleanFalseLiteral;
        }

        if (type is UnionType union)
        {
            var kept = new List<TsType>(union.Types.Count);
            var changed = false;
            foreach (var member in union.Types)
            {
                var narrowedMember = NarrowTypeForTruthy(member, truthy);
                if (narrowedMember.IsNever)
                {
                    changed = true;
                    continue;
                }

                if (!ReferenceEquals(narrowedMember, member))
                {
                    changed = true;
                }

                kept.Add(narrowedMember);
            }

            if (kept.Count == 0)
            {
                return PrimitiveType.Never;
            }

            if (!changed)
            {
                return type;
            }

            return kept.Count == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is TypeParameterType parameter && parameter.Constraint is not null)
        {
            var narrowed = NarrowTypeForTruthy(parameter.Constraint, truthy);
            return narrowed.IsNever ? narrowed : parameter.Narrow(narrowed);
        }

        if (truthy)
        {
            return CanBeTruthy(type) ? type : PrimitiveType.Never;
        }

        return CanBeFalsy(type) ? type : PrimitiveType.Never;
    }

    private static bool CanBeTruthy(TsType type) => TypeRelations.Materialize(type) switch
    {
        PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } => true,
        PrimitiveType { DisplayName: "null" or "undefined" or "void" } => false,
        PrimitiveType { DisplayName: "boolean" or "string" or "number" or "bigint" or "symbol" } => true,
        LiteralType literal => literal.BaseType.DisplayName switch
        {
            "boolean" => literal.Value == "true",
            "string" => TypeOperations.Unquote(literal.Value).Length > 0,
            "number" => !double.TryParse(literal.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) || number != 0,
            _ => true,
        },
        UnionType union => union.Types.Any(CanBeTruthy),
        IntersectionType intersection => intersection.Types.All(CanBeTruthy),
        TypeParameterType parameter => parameter.Constraint is null || CanBeTruthy(parameter.Constraint),
        DeferredType => true,
        _ => true,
    };

    private static bool CanBeFalsy(TsType type) => TypeRelations.Materialize(type) switch
    {
        PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } => true,
        PrimitiveType { DisplayName: "null" or "undefined" or "void" } => true,
        PrimitiveType { DisplayName: "boolean" or "string" or "number" or "bigint" or "symbol" } => true,
        LiteralType literal => literal.BaseType.DisplayName switch
        {
            "boolean" => literal.Value == "false",
            "string" => TypeOperations.Unquote(literal.Value).Length == 0,
            "number" => double.TryParse(literal.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && number == 0,
            _ => false,
        },
        UnionType union => union.Types.Any(CanBeFalsy),
        IntersectionType intersection => intersection.Types.All(CanBeFalsy),
        TypeParameterType parameter => parameter.Constraint is null || CanBeFalsy(parameter.Constraint),
        DeferredType => true,
        _ => false,
    };

    private TsType NarrowTypeForEquality(
        TsType type,
        TsType literal,
        bool equal,
        bool loose,
        EnumSymbol? enumMemberSymbol = null)
    {
        type = TypeRelations.Materialize(type);
        literal = TypeRelations.Materialize(literal);
        if (type is PrimitiveType { IsAny: true } || type is DeferredType)
        {
            return type;
        }

        if (type.IsNever)
        {
            return type;
        }

        if (type is PrimitiveType { DisplayName: "unknown" })
        {
            if (!StrictNullChecks)
            {
                return type;
            }

            if (IsNullishType(literal))
            {
                if (loose)
                {
                    return equal
                        ? new UnionType([PrimitiveType.Null, PrimitiveType.Undefined])
                        : FlowEmptyObjectType;
                }

                if (equal)
                {
                    return literal;
                }

                return literal is PrimitiveType { DisplayName: "null" }
                    ? new UnionType([FlowEmptyObjectType, PrimitiveType.Undefined])
                    : new UnionType([FlowEmptyObjectType, PrimitiveType.Null]);
            }

            return equal ? literal : type;
        }

        if (type is UnionType union)
        {
            var kept = new List<TsType>();
            foreach (var member in union.Types)
            {
                var narrowedMember = NarrowTypeForEquality(member, literal, equal, loose, enumMemberSymbol);
                if (!narrowedMember.IsNever)
                {
                    kept.Add(narrowedMember);
                }
            }

            return kept.Count == 0
                ? PrimitiveType.Never
                : kept.Count == 1
                    ? kept[0]
                    : UnionType.CreateFromResolvedTypes(kept.ToArray());
        }

        if (type is PrimitiveType { DisplayName: "symbol" } &&
            literal is LiteralType { BaseType.DisplayName: "symbol" })
        {
            return equal ? literal : type;
        }

        if (type is TypeParameterType { Constraint: not null } constrainedParameter)
        {
            var narrowedConstraint = NarrowTypeForEquality(
                constrainedParameter.Constraint,
                literal,
                equal,
                loose,
                enumMemberSymbol);
            return narrowedConstraint.IsNever
                ? narrowedConstraint
                : constrainedParameter.Narrow(narrowedConstraint);
        }

        var looseNullish = loose && literal is PrimitiveType { DisplayName: "null" or "undefined" };
        var strictNullish = IsNullishType(literal);
        if (type is PrimitiveType { DisplayName: "null" or "undefined" or "void" } nullishType)
        {
            var matches = looseNullish ||
                strictNullish && (
                    nullishType.DisplayName == literal.DisplayName ||
                    nullishType.DisplayName == "void" && literal.DisplayName == "undefined");
            return matches == equal ? type : PrimitiveType.Never;
        }

        if (type is IntersectionType intersection && (looseNullish || strictNullish))
        {
            var containsMatchingNullish = intersection.Types.Any(member =>
                ContainsMatchingNullish(member, looseNullish, literal.DisplayName));
            return containsMatchingNullish == equal ? type : PrimitiveType.Never;
        }

        if (looseNullish || strictNullish)
        {
            return equal ? PrimitiveType.Never : type;
        }

        if (loose && equal && literal is LiteralType { BaseType.DisplayName: "number" } looseNumberLiteral)
        {
            if (type is PrimitiveType { DisplayName: "number" })
            {
                return looseNumberLiteral;
            }

            if (TryParseNumericLiteralValue(looseNumberLiteral.Value, out var looseNumber) &&
                (looseNumber == 0 || looseNumber == 1))
            {
                if (type is PrimitiveType { DisplayName: "string" } && looseNumber == 0)
                {
                    return EmptyStringLiteral;
                }

                if (type is PrimitiveType { DisplayName: "boolean" })
                {
                    return looseNumber == 0 ? BooleanFalseLiteral : BooleanTrueLiteral;
                }
            }
        }

        if (type is EnumType enumType)
        {
            var numericValues = new List<double>();
            if (!TryCollectNumericLiteralValues(literal, enumType, numericValues, enumMemberSymbol))
            {
                return type;
            }

            if (equal)
            {
                var matchingValues = numericValues
                    .Where(value => enumType.ContainsNumber(value))
                    .Distinct()
                    .ToArray();
                if (matchingValues.Length == 0)
                {
                    return PrimitiveType.Never;
                }

                if (matchingValues.Length == enumType.KnownNumericValues.Count)
                {
                    return type;
                }

                return new EnumType(
                    enumType.Name,
                    matchingValues,
                    enumType.HasUnknownValues,
                    enumType.IsNumeric);
            }

            if (enumType.HasUnknownValues)
            {
                return type;
            }

            var remainingValues = enumType.KnownNumericValues
                .Where(known => !numericValues.Any(value => Math.Abs(known - value) < double.Epsilon))
                .ToArray();
            if (remainingValues.Length == enumType.KnownNumericValues.Count)
            {
                return type;
            }

            return remainingValues.Length == 0
                ? PrimitiveType.Never
                : new EnumType(enumType.Name, remainingValues, enumType.HasUnknownValues, enumType.IsNumeric);
        }

        if (type is LiteralType typeLiteral)
        {
            if (typeLiteral.BaseType.DisplayName == "symbol" &&
                literal is PrimitiveType { DisplayName: "symbol" })
            {
                return type;
            }

            var matches = literal is LiteralType other &&
                LiteralTypesMatchForNarrowing(typeLiteral, other, enumMemberSymbol);
            return matches == equal ? type : PrimitiveType.Never;
        }

        if (type is PrimitiveType { DisplayName: "boolean" } &&
            literal is LiteralType { BaseType.DisplayName: "boolean" } booleanLiteral)
        {
            var literalIsTrue = booleanLiteral.Value == "true";
            if (equal)
            {
                return literalIsTrue ? BooleanTrueLiteral : BooleanFalseLiteral;
            }

            return literalIsTrue ? BooleanFalseLiteral : BooleanTrueLiteral;
        }

        if (equal &&
            !loose &&
            type is PrimitiveType primitive &&
            literal is LiteralType matchingLiteral &&
            string.Equals(primitive.DisplayName, matchingLiteral.BaseType.DisplayName, StringComparison.Ordinal))
        {
            return matchingLiteral;
        }

        var comparable = IsComparableForNarrowing(type, literal, enumMemberSymbol);
        if (!comparable)
        {
            return equal ? PrimitiveType.Never : type;
        }

        return type;
    }

    private bool TryCollectNumericLiteralValues(
        TsType rawType,
        EnumType enumType,
        List<double> values,
        EnumSymbol? enumMemberSymbol = null)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case LiteralType { BaseType.DisplayName: "number" } literal:
                if (literal.UnderlyingValue is { } underlying &&
                    double.TryParse(
                        underlying,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var underlyingValue) &&
                    !double.IsNaN(underlyingValue))
                {
                    values.Add(underlyingValue);
                    return true;
                }

                if (double.TryParse(
                        literal.Value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var value) &&
                    !double.IsNaN(value))
                {
                    values.Add(value);
                    return true;
                }

                if (TryResolveEnumMemberNumericValue(literal.Value, enumType, out var memberValue, enumMemberSymbol))
                {
                    values.Add(memberValue);
                    return true;
                }

                return false;
            case UnionType union:
                var found = false;
                foreach (var member in union.Types)
                {
                    if (TryCollectNumericLiteralValues(member, enumType, values, enumMemberSymbol))
                    {
                        found = true;
                    }
                }

                return found;
            default:
                return false;
        }
    }

    private bool TryResolveEnumMemberNumericValue(
        string qualifiedName,
        EnumType enumType,
        out double value,
        EnumSymbol? enumMemberSymbol = null)
    {
        // Value-position enum members are represented as nominal numeric literals such as
        // "Token.Open". Resolve the ordinal value so switch-clause subtraction can prove an
        // exhaustive numeric/const-enum switch has no residual unmatched path.
        if (!TrySplitEnumMemberReference(qualifiedName, out var enumName, out var memberName))
        {
            value = 0;
            return false;
        }

        if (!string.Equals(enumName, enumType.Name, StringComparison.Ordinal))
        {
            value = 0;
            return false;
        }

        if (enumMemberSymbol is not null &&
            string.Equals(enumMemberSymbol.Name, enumName, StringComparison.Ordinal))
        {
            return TryGetEnumMemberNumericValue(enumMemberSymbol, memberName, out value);
        }

        return TryResolveEnumMemberNumericValueByName(enumName, memberName, out value);
    }

    private bool TryResolveEnumMemberNumericValue(
        string qualifiedName,
        EnumSymbol? enumMemberSymbol,
        out double value)
    {
        if (!TrySplitEnumMemberReference(qualifiedName, out var enumName, out var memberName))
        {
            value = 0;
            return false;
        }

        if (enumMemberSymbol is not null &&
            string.Equals(enumMemberSymbol.Name, enumName, StringComparison.Ordinal))
        {
            return TryGetEnumMemberNumericValue(enumMemberSymbol, memberName, out value);
        }

        return TryResolveEnumMemberNumericValueByName(enumName, memberName, out value);
    }

    private static bool TrySplitEnumMemberReference(
        string qualifiedName,
        out string enumName,
        out string memberName)
    {
        var separator = qualifiedName.LastIndexOf('.');
        if (separator <= 0 || separator == qualifiedName.Length - 1)
        {
            enumName = string.Empty;
            memberName = string.Empty;
            return false;
        }

        enumName = qualifiedName[..separator];
        memberName = qualifiedName[(separator + 1)..];
        var namespaceSeparator = enumName.LastIndexOf('.');
        if (namespaceSeparator >= 0)
        {
            enumName = enumName[(namespaceSeparator + 1)..];
        }

        return true;
    }

    private bool TryResolveEnumMemberNumericValueByName(string enumName, string memberName, out double value)
    {
        EnumSymbol? symbol = null;
        foreach (var scope in _localTypeScopes)
        {
            if (scope.TryGetValue(enumName, out var localType) &&
                TryResolveEnumSymbolFromTypeSymbol(localType) is { } localEnum)
            {
                symbol = localEnum;
                break;
            }
        }

        if (symbol is null &&
            TryLookupTypeIncludingGlobals(enumName, out var topLevelType))
        {
            symbol = TryResolveEnumSymbolFromTypeSymbol(topLevelType);
        }

        if (symbol is null &&
            TryLookupValueIncludingGlobals(enumName, out var topLevelValue))
        {
            symbol = ResolveEnumSymbolFromValue(topLevelValue);
        }

        if (symbol is null)
        {
            value = 0;
            return false;
        }

        return TryGetEnumMemberNumericValue(symbol, memberName, out value);
    }

    private bool TryGetEnumMemberNumericValue(EnumSymbol symbol, string memberName, out double value)
    {
        if (!_flowEnumNumericValueCache.TryGetValue(symbol, out var numericValues))
        {
            var declarations = symbol.AllDeclarations;
            var group = declarations
                .Select(declaration => _enumEvaluationGroups.GetValueOrDefault(declaration))
                .FirstOrDefault(static existing => existing is not null);
            if (group is null)
            {
                group = new EnumEvaluationGroup(declarations);
                foreach (var declaration in declarations)
                {
                    _enumEvaluationGroups[declaration] = group;
                    foreach (var member in declaration.Members)
                    {
                        group.MembersByName.TryAdd(GetEnumMemberName(member.Name), declaration);
                    }
                }
            }

            numericValues = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var declaration in declarations)
            {
                var values = EnsureEnumDeclarationValues(group, declaration);
                foreach (var pair in values)
                {
                    if (pair.Value.IsNumber)
                    {
                        numericValues[pair.Key] = pair.Value.Number;
                    }
                }
            }

            _flowEnumNumericValueCache[symbol] = numericValues;
        }

        if (numericValues.TryGetValue(memberName, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private bool LiteralTypesMatchForNarrowing(
        LiteralType left,
        LiteralType right,
        EnumSymbol? enumMemberSymbol = null)
    {
        if (left.BaseType.DisplayName != right.BaseType.DisplayName)
        {
            return false;
        }

        if (left.BaseType.DisplayName == "string")
        {
            return StringLiteralTypesMatchForNarrowing(left, right);
        }

        if (left.Value == right.Value)
        {
            return true;
        }

        if (left.BaseType.DisplayName != "number")
        {
            return false;
        }

        // Numeric enum members and plain numeric literals overlap in narrowing positions.
        // Keep two distinct nominal enum members separate (E.A does not eliminate F.X even
        // when both have the same numeric value), matching the pinned checker's comparability.
        var leftIsPlainNumber = TryParseNumericLiteralValue(left.Value, out var leftNumber);
        var rightIsPlainNumber = TryParseNumericLiteralValue(right.Value, out var rightNumber);
        if (leftIsPlainNumber && rightIsPlainNumber)
        {
            return Math.Abs(leftNumber - rightNumber) < double.Epsilon;
        }

        if (leftIsPlainNumber)
        {
            if (right.UnderlyingValue is { } rightUnderlying &&
                TryParseNumericLiteralValue(rightUnderlying, out var rightUnderlyingNumber))
            {
                return Math.Abs(leftNumber - rightUnderlyingNumber) < double.Epsilon;
            }

            return TryResolveEnumMemberNumericValue(right.Value, enumMemberSymbol, out var rightEnumNumber) &&
                Math.Abs(leftNumber - rightEnumNumber) < double.Epsilon;
        }

        if (rightIsPlainNumber)
        {
            if (left.UnderlyingValue is { } leftUnderlying &&
                TryParseNumericLiteralValue(leftUnderlying, out var leftUnderlyingNumber))
            {
                return Math.Abs(leftUnderlyingNumber - rightNumber) < double.Epsilon;
            }

            return TryResolveEnumMemberNumericValue(left.Value, enumMemberSymbol, out var leftEnumNumber) &&
                Math.Abs(leftEnumNumber - rightNumber) < double.Epsilon;
        }

        return false;
    }

    private static bool StringLiteralTypesMatchForNarrowing(LiteralType left, LiteralType right)
    {
        var leftOwner = GetNominalStringEnumOwner(left);
        var rightOwner = GetNominalStringEnumOwner(right);
        if (leftOwner.Length > 0 && rightOwner.Length > 0)
        {
            return string.Equals(leftOwner, rightOwner, StringComparison.Ordinal) &&
                string.Equals(
                    left.UnderlyingValue ?? left.Value,
                    right.UnderlyingValue ?? right.Value,
                    StringComparison.Ordinal);
        }

        if (leftOwner.Length > 0)
        {
            return left.UnderlyingValue is { } leftUnderlying &&
                string.Equals(leftUnderlying, right.Value, StringComparison.Ordinal);
        }

        if (rightOwner.Length > 0)
        {
            return right.UnderlyingValue is { } rightUnderlying &&
                string.Equals(rightUnderlying, left.Value, StringComparison.Ordinal);
        }

        return string.Equals(left.Value, right.Value, StringComparison.Ordinal);
    }

    private static string GetNominalStringEnumOwner(LiteralType literal)
    {
        if (!IsNominalEnumMemberLiteral(literal))
        {
            return string.Empty;
        }

        var separator = literal.Value.LastIndexOf('.');
        return separator > 0 ? literal.Value[..separator] : string.Empty;
    }

    private static bool TryParseNumericLiteralValue(string rawValue, out double value) =>
        double.TryParse(
            rawValue,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out value) &&
        !double.IsNaN(value);

    private static bool IsNullishType(TsType type) =>
        TypeRelations.Materialize(type) is PrimitiveType { DisplayName: "null" or "undefined" };

    private static bool ContainsMatchingNullish(TsType rawType, bool loose, string targetName, int depth = 0)
    {
        if (depth > 8)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "null" or "undefined" or "void" } primitive =>
                loose || primitive.DisplayName == targetName ||
                primitive.DisplayName == "void" && targetName == "undefined",
            UnionType union => union.Types.Any(member =>
                ContainsMatchingNullish(member, loose, targetName, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member =>
                ContainsMatchingNullish(member, loose, targetName, depth + 1)),
            _ => false,
        };
    }

    private static bool OptionalChainContainmentRemovesNullish(
        SyntaxKind operatorToken,
        bool branchTrue,
        TsType value)
    {
        // Provenance: pinned typescript-go internal/checker/flow.go
        // narrowTypeByOptionalChainContainment. Strict equality/inequality only treats
        // undefined as the optional-chain short-circuit value; loose equality treats both
        // null and undefined as nullish. The equality direction determines which branch
        // proves that the receiver did not short-circuit.
        var equalsOperator = operatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.EqualsEqualsEqualsToken;
        var loose = operatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        var valueIsAllTargetNullish = IsAllOptionalContainmentNullish(value, loose, 0);
        var valueExcludesTargetNullish = !ContainsAnyOrOptionalContainmentNullish(value, loose, 0);
        return (equalsOperator != branchTrue && valueIsAllTargetNullish) ||
            (equalsOperator == branchTrue && valueExcludesTargetNullish);
    }

    private static bool IsAllOptionalContainmentNullish(TsType rawType, bool loose, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        return TypeRelations.Materialize(rawType) switch
        {
            PrimitiveType { DisplayName: "undefined" or "void" } => true,
            PrimitiveType { DisplayName: "null" } => loose,
            UnionType union => union.Types.Count > 0 &&
                union.Types.All(member => IsAllOptionalContainmentNullish(member, loose, depth + 1)),
            _ => false,
        };
    }

    private static bool ContainsAnyOrOptionalContainmentNullish(TsType rawType, bool loose, int depth)
    {
        if (depth > 16)
        {
            return true;
        }

        return TypeRelations.Materialize(rawType) switch
        {
            PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" or "void" or "undefined" } => true,
            PrimitiveType { DisplayName: "null" } => loose,
            UnionType union => union.Types.Any(member =>
                ContainsAnyOrOptionalContainmentNullish(member, loose, depth + 1)),
            _ => false,
        };
    }

    private bool IsComparableForNarrowing(
        TsType type,
        TsType literal,
        EnumSymbol? enumMemberSymbol = null)
    {
        type = TypeRelations.Materialize(type);
        literal = TypeRelations.Materialize(literal);
        if (type is EnumType enumType && literal is LiteralType { BaseType.DisplayName: "number" } numberLiteral)
        {
            return (TryParseNumericLiteralValue(numberLiteral.Value, out var value) ||
                    TryResolveEnumMemberNumericValue(numberLiteral.Value, enumType, out value, enumMemberSymbol)) &&
                enumType.ContainsNumber(value);
        }

        if (type is UnionType union)
        {
            return union.Types.Any(member => IsComparableForNarrowing(member, literal, enumMemberSymbol));
        }

        if (literal is UnionType literalUnion)
        {
            return literalUnion.Types.Any(member => IsComparableForNarrowing(type, member, enumMemberSymbol));
        }

        if (type is LiteralType leftLiteral && literal is LiteralType rightLiteral)
        {
            return LiteralTypesMatchForNarrowing(leftLiteral, rightLiteral, enumMemberSymbol);
        }

        if (literal is LiteralType literalType && type is PrimitiveType primitive)
        {
            return literalType.BaseType.DisplayName == primitive.DisplayName;
        }

        return TypeRelations.AreComparable(type, literal);
    }

    private bool TryGetFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        while (true)
        {
            if (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
                continue;
            }

            if (expression is NonNullExpressionSyntax nonNull)
            {
                expression = nonNull.Expression;
                continue;
            }

            break;
        }

        if (TryGetOptionalAccessFlowPath(expression, out path))
        {
            return true;
        }

        return TryGetStructuralFlowPath(expression, out path);
    }

    private bool TryGetStructuralFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        return TryGetStructuralFlowPath(expression, out path, out _);
    }

    private bool TryGetStructuralFlowPath(
        ExpressionSyntax expression,
        out FlowPath path,
        out bool rootNonNullAsserted)
    {
        var properties = new List<string>();
        rootNonNullAsserted = false;
        while (true)
        {
            while (true)
            {
                if (expression is ParenthesizedExpressionSyntax parenthesized)
                {
                    expression = parenthesized.Expression;
                    continue;
                }

                if (expression is NonNullExpressionSyntax nonNull)
                {
                    expression = nonNull.Expression;
                    rootNonNullAsserted = true;
                    continue;
                }

                break;
            }

            if (expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken } comma)
            {
                expression = comma.Right;
                rootNonNullAsserted = false;
                continue;
            }

            ValueSymbol? root = null;
            if (expression is IdentifierExpressionSyntax identifier &&
                TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
            {
                root = symbol;
            }
            else if (expression is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax assignedIdentifier } &&
                     TryLookupValueIncludingGlobals(assignedIdentifier.Value, out var assignedSymbol))
            {
                root = assignedSymbol;
            }
            else if (expression is ThisExpressionSyntax)
            {
                root = TryGetThisFlowSymbol();
            }
            else if (expression is IdentifierExpressionSyntax { Value: "globalThis" } &&
                     properties.Count > 0 &&
                     !TryLookupValue("globalThis", out _))
            {
                root = GetGlobalThisFlowSymbol();
            }

            if (root is not null)
            {
                if (properties.Count == 0)
                {
                    path = new FlowPath(root, null);
                    return true;
                }

                var builder = new System.Text.StringBuilder(properties.Count * 4);
                for (var i = properties.Count - 1; i >= 0; i--)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append(FlowPathSeparator);
                    }

                    builder.Append(properties[i]);
                }

                path = new FlowPath(root, builder.ToString());
                return true;
            }

            if (expression is PropertyAccessExpressionSyntax access)
            {
                if (properties.Count >= 256)
                {
                    path = default;
                    return false;
                }

                properties.Add(EncodeFlowPathProperty(access.Name.Value));
                expression = access.Expression;
                rootNonNullAsserted = false;
                continue;
            }

            if (expression is ElementAccessExpressionSyntax element)
            {
                if (properties.Count >= 256)
                {
                    path = default;
                    return false;
                }

                if (TryEvalPropertyKey(element.ArgumentExpression, out var propertyName))
                {
                    properties.Add(EncodeFlowPathProperty(propertyName));
                }
                else if (TryGetFlowElementKeySegment(element.ArgumentExpression, out var keySegment))
                {
                    properties.Add(keySegment);
                }
                else
                {
                    path = default;
                    return false;
                }

                expression = element.Expression;
                rootNonNullAsserted = false;
                continue;
            }

            path = default;
            rootNonNullAsserted = false;
            return false;
        }
    }

    private bool TryGetOptionalAccessFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        if (!StrictNullChecks ||
            expression is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax) ||
            !IsOptionalChainParticipant(expression))
        {
            path = default;
            return false;
        }

        using var memberRequest = SemanticDiagnosticContext.PushMemberRequestScope(null, expression.Span);
        var receiverExpression = expression switch
        {
            PropertyAccessExpressionSyntax propertyAccess => propertyAccess.Expression,
            ElementAccessExpressionSyntax elementAccess => elementAccess.Expression,
            _ => null!,
        };
        var currentIsOptional = expression switch
        {
            PropertyAccessExpressionSyntax propertyAccess => propertyAccess.IsOptional,
            ElementAccessExpressionSyntax elementAccess => elementAccess.IsOptional,
            _ => false,
        };
        if (!currentIsOptional &&
            IsOptionalChainParticipant(receiverExpression) &&
            OptionalChainExpressionHasActualNullish(receiverExpression))
        {
            // Provenance: pinned typescript-go checker.go checkPropertyAccessChain /
            // checkElementAccessChain separate the optional-chain short-circuit marker
            // from actual undefined produced by optional properties. Do not publish a
            // short-circuit flow result when the chain receiver itself may be undefined.
            path = default;
            return false;
        }

        if (TryGetStructuralFlowPath(expression, out var narrowedPath) &&
            narrowedPath.Root is not null &&
            narrowedPath.Property is not null &&
            _flow.Paths.ContainsKey(narrowedPath))
        {
            path = narrowedPath;
            return true;
        }

        TsType? memberType;
        if (expression is PropertyAccessExpressionSyntax access)
        {
            var receiverType = GetOptionalAccessReceiverType(access.Expression);
            var usedDeclaredFallback = false;
            if ((ContainsNullish(receiverType) || ContainsVoid(receiverType)) &&
                RemoveNullishIncludingVoid(receiverType).IsNever)
            {
                var allowDeclaredFallback = AllowsDeclaredOptionalAccessFallback(access.Expression);
                var declaredReceiverType = allowDeclaredFallback ? CheckExpressionWithoutFlow(access.Expression) : null;
                if (declaredReceiverType is not null &&
                    !RemoveNullishIncludingVoid(declaredReceiverType).IsNever &&
                    TypeRelations.Materialize(declaredReceiverType) is not ErrorType)
                {
                    receiverType = declaredReceiverType;
                    usedDeclaredFallback = true;
                }
                else if (declaredReceiverType is not null && TypeRelations.Materialize(declaredReceiverType) is ErrorType)
                {
                    path = new FlowPath(_optionalFlowSymbol, OptionalFlowPathProperty);
                    _flow.Paths.SetNarrowed(path, ErrorType.Instance);
                    return true;
                }
                else
                {
                    ReportMissingProperty(access.Name.Span, access.Name.Value, PrimitiveType.Never);
                    path = new FlowPath(_optionalFlowSymbol, OptionalFlowPathProperty);
                    _flow.Paths.SetNarrowed(path, ErrorType.Instance);
                    return true;
                }
            }

            if (!TryResolveOptionalPropertyType(
                    receiverType,
                    access.Name.Value,
                    out memberType,
                    allowNonShortCircuit: usedDeclaredFallback))
            {
                path = default;
                return false;
            }
        }
        else
        {
            var element = (ElementAccessExpressionSyntax)expression;
            var receiverType = GetOptionalAccessReceiverType(element.Expression);
            var usedDeclaredFallback = false;
            if (ContainsNullish(receiverType) && RemoveNullish(receiverType).IsNever)
            {
                var declaredReceiverType = CheckExpressionWithoutFlow(element.Expression);
                if (!RemoveNullish(declaredReceiverType).IsNever &&
                    TypeRelations.Materialize(declaredReceiverType) is not ErrorType)
                {
                    receiverType = declaredReceiverType;
                    usedDeclaredFallback = true;
                }
            }

            var indexType = GetOptionalAccessReceiverType(element.ArgumentExpression);
            if (!TryResolveOptionalElementType(
                    receiverType,
                    indexType,
                    out memberType,
                    allowNonShortCircuit: usedDeclaredFallback))
            {
                path = default;
                return false;
            }
        }

        // Checker.CheckPropertyAccess consults FlowState.Paths before resolving a member on
        // a nullish union. Publish the short-circuited result under a private path so the
        // normal lookup path continues to be used for every non-optional access.
        path = new FlowPath(_optionalFlowSymbol, OptionalFlowPathProperty);
        _flow.Paths.SetNarrowed(path, memberType!);
        return true;
    }

    private static bool AllowsDeclaredOptionalAccessFallback(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        while (expression is NonNullExpressionSyntax nonNull)
        {
            expression = UnwrapParentheses(nonNull.Expression);
        }

        // Provenance: the d8e8b2c fallback is needed only where tuple-length flow
        // narrowing over-narrows an optional tuple element; flow-narrowed identifiers,
        // `this`, and property paths must report TS2339 on the narrowed never type.
        return expression is ElementAccessExpressionSyntax;
    }

    private static bool IsOptionalChainParticipant(ExpressionSyntax expression) => expression switch
    {
        PropertyAccessExpressionSyntax access => access.IsOptional || IsOptionalChainParticipant(access.Expression),
        ElementAccessExpressionSyntax element => element.IsOptional || IsOptionalChainParticipant(element.Expression),
        CallExpressionSyntax call => call.IsOptional || IsOptionalChainParticipant(call.Expression),
        InstantiationExpressionSyntax instantiation => IsOptionalChainParticipant(instantiation.Expression),
        _ => false,
    };

    private bool ShouldSuppressOptionalChainNullishReport(ExpressionSyntax access)
    {
        var (isOptional, receiver) = access switch
        {
            PropertyAccessExpressionSyntax property => (property.IsOptional, property.Expression),
            ElementAccessExpressionSyntax element => (element.IsOptional, element.Expression),
            _ => (false, null!),
        };
        if (isOptional)
        {
            return true;
        }

        return receiver is not null &&
            IsOptionalChainParticipant(receiver) &&
            !OptionalChainExpressionHasActualNullish(receiver);
    }

    private bool OptionalChainExpressionHasActualNullish(ExpressionSyntax rawExpression)
    {
        var expression = UnwrapParentheses(rawExpression);
        return expression switch
        {
            PropertyAccessExpressionSyntax access =>
                (!access.IsOptional && OptionalChainExpressionHasActualNullish(access.Expression)) ||
                OptionalChainPropertyResultCanBeNullish(access),
            ElementAccessExpressionSyntax element =>
                (!element.IsOptional && OptionalChainExpressionHasActualNullish(element.Expression)) ||
                OptionalChainElementResultCanBeNullish(element),
            CallExpressionSyntax call =>
                !call.IsOptional && OptionalChainExpressionHasActualNullish(call.Expression),
            NonNullExpressionSyntax => false,
            _ => false,
        };
    }

    private bool OptionalChainPropertyResultCanBeNullish(PropertyAccessExpressionSyntax access)
    {
        var receiverType = GetOptionalAccessReceiverType(access.Expression);
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out _, out var immediateResult))
        {
            return true;
        }

        if (immediateResult is not null)
        {
            return ContainsNullish(immediateResult);
        }

        foreach (var member in members)
        {
            if (TryGetPropertyType(member, access.Name.Value, out var propertyType) &&
                ContainsNullish(propertyType))
            {
                return true;
            }
        }

        return false;
    }

    private bool OptionalChainElementResultCanBeNullish(ElementAccessExpressionSyntax access)
    {
        var receiverType = GetOptionalAccessReceiverType(access.Expression);
        var indexType = GetOptionalAccessReceiverType(access.ArgumentExpression);
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out _, out var immediateResult))
        {
            return true;
        }

        if (immediateResult is not null)
        {
            return ContainsNullish(immediateResult);
        }

        foreach (var member in members)
        {
            if (ContainsNullish(ResolveElementAccessType(member, indexType)))
            {
                return true;
            }
        }

        return false;
    }

    private TsType GetOptionalAccessReceiverType(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return GetFlowType(symbol);
        }

        if (expression is ThisExpressionSyntax)
        {
            return _currentThisType ?? PrimitiveType.Any;
        }

        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private TsType CheckExpressionWithoutFlow(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        var previousFlow = _flow;
        _flow = new FlowState();
        _diagnosticSuppressionDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private bool TryResolveOptionalPropertyType(
        TsType receiverType,
        string propertyName,
        out TsType result,
        bool allowNonShortCircuit = false)
    {
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out var shortCircuits, out var immediateResult))
        {
            result = null!;
            return false;
        }

        if (immediateResult is not null)
        {
            result = immediateResult;
            return true;
        }

        if (shortCircuits && members.Count == 0)
        {
            result = PrimitiveType.Undefined;
            return true;
        }

        if (!shortCircuits && !allowNonShortCircuit)
        {
            result = null!;
            return false;
        }

        var propertyTypes = new List<TsType>(members.Count);
        foreach (var member in members)
        {
            var lookupMember = TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "unknown" }
                ? new ObjectType(null)
                : member;
            if (!TryGetPropertyType(lookupMember, propertyName, out var propertyType))
            {
                result = null!;
                return false;
            }

            propertyTypes.Add(WithResolvedDeclaredDefaults(
                TypeRelations.SubstituteThis(propertyType, lookupMember),
                lookupMember));
        }

        result = shortCircuits || allowNonShortCircuit
            ? AddOptionalUndefined(CombineFlowTypes(propertyTypes))
            : CombineFlowTypes(propertyTypes);
        return true;
    }

    private bool TryResolveOptionalElementType(
        TsType receiverType,
        TsType indexType,
        out TsType result,
        bool allowNonShortCircuit = false)
    {
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out var shortCircuits, out var immediateResult))
        {
            result = null!;
            return false;
        }

        if (immediateResult is not null)
        {
            result = immediateResult;
            return true;
        }

        if (shortCircuits && members.Count == 0)
        {
            result = PrimitiveType.Undefined;
            return true;
        }

        if (!shortCircuits && !allowNonShortCircuit)
        {
            result = null!;
            return false;
        }

        var elementTypes = members.Select(member => ResolveElementAccessType(member, indexType)).ToArray();
        result = shortCircuits || allowNonShortCircuit
            ? AddOptionalUndefined(CombineFlowTypes(elementTypes))
            : CombineFlowTypes(elementTypes);
        return true;
    }

    private static bool TryCollectOptionalReceiverMembers(
        TsType rawType,
        out List<TsType> members,
        out bool canShortCircuit,
        out TsType? immediateResult)
    {
        members = [];
        canShortCircuit = false;
        immediateResult = null;
        return CollectOptionalReceiverMembers(rawType, members, ref canShortCircuit, ref immediateResult);
    }

    private static bool CollectOptionalReceiverMembers(
        TsType rawType,
        List<TsType> members,
        ref bool canShortCircuit,
        ref TsType? immediateResult)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case PrimitiveType { DisplayName: "null" or "undefined" or "void" }:
                canShortCircuit = true;
                return true;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    if (!CollectOptionalReceiverMembers(member, members, ref canShortCircuit, ref immediateResult))
                    {
                        return false;
                    }
                }

                return true;
            case TypeParameterType { Constraint: not null } parameter:
                return CollectOptionalReceiverMembers(parameter.Constraint, members, ref canShortCircuit, ref immediateResult);
            case ErrorType:
                immediateResult = type;
                return true;
            case PrimitiveType { IsAny: true }:
                immediateResult = PrimitiveType.Any;
                return true;
            case PrimitiveType { DisplayName: "unknown" }:
                members.Add(new ObjectType(null));
                return true;
            default:
                members.Add(type);
                return true;
        }
    }

    private static TsType AddOptionalUndefined(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { DisplayName: "undefined" or "never" } || ContainsUndefined(type))
        {
            return type;
        }

        return new UnionType([type, PrimitiveType.Undefined]);
    }

    private static bool ContainsUndefined(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "undefined" } => true,
            UnionType union => union.Types.Any(ContainsUndefined),
            TypeParameterType { Constraint: not null } parameter => ContainsUndefined(parameter.Constraint),
            _ => false,
        };
    }

    private ValueSymbol? TryGetThisFlowSymbol()
    {
        if (_currentThisType is null)
        {
            return null;
        }

        if (!_flowThisSymbols.TryGetValue(_currentThisType, out var symbol))
        {
            symbol = new ValueSymbol("this", default)
            {
                Type = _currentThisType,
                IsTypeResolved = true,
            };
            _flowThisSymbols[_currentThisType] = symbol;
        }

        return symbol;
    }

    private bool TryGetFlowElementKeySegment(ExpressionSyntax expression, out string segment)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        // Provenance: internal/checker/flow.go isMatchingReference. Non-literal element
        // keys can still match by symbol identity only for constant variables and
        // unassigned parameters or mutable locals.
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
            IsStableFlowReferenceSymbol(symbol))
        {
            if (!_flowElementKeyTokens.TryGetValue(symbol, out segment!))
            {
                segment = FlowPathPropertyEscape + "k" +
                    (++_nextFlowElementKeyToken).ToString(System.Globalization.CultureInfo.InvariantCulture);
                _flowElementKeyTokens[symbol] = segment;
                _flowElementKeySymbols[segment] = symbol;
            }

            return true;
        }

        segment = string.Empty;
        return false;
    }

    private static string EncodeFlowPathProperty(string property) =>
        property.Length > 0 && property[0] == FlowPathPropertyEscape
            ? FlowPathPropertyEscape + "p" + property
            : property;

    private static string DecodeFlowPathProperty(string property) =>
        property.Length >= 2 && property[0] == FlowPathPropertyEscape && property[1] == 'p'
            ? property[2..]
            : property;

    private static string AppendFlowPathProperty(string? existing, string property)
    {
        property = EncodeFlowPathProperty(property);
        return existing is null ? property : existing + FlowPathSeparator + property;
    }

    private bool TryGetDiscriminantTarget(ExpressionSyntax expression, out FlowPath path)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is PropertyAccessExpressionSyntax access &&
            (UnwrapParentheses(access.Expression) is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax } || UnwrapParentheses(access.Expression) is IdentifierExpressionSyntax) &&
            TryGetStructuralFlowPath(access, out path) && path.Property is not null)
        {
            return true;
        }

        if (expression is ElementAccessExpressionSyntax element &&
            (UnwrapParentheses(element.Expression) is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax } || UnwrapParentheses(element.Expression) is IdentifierExpressionSyntax) &&
            TryGetStructuralFlowPath(element, out path) && path.Property is not null)
        {
            return true;
        }

        path = default;
        return false;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }

    private List<FlowAssignmentSite> GetFlowAssignmentSites(ValueSymbol symbol)
    {
        if (_flowAssignmentSitesBySymbol.TryGetValue(symbol, out var cached))
        {
            return cached;
        }

        var raw = new List<RawFlowAssignmentSite>();
        var containers = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<StatementSyntax> statementsToScan = _sourceFile.Statements;
        var isTopLevelBinding = _values.TryGetValue(symbol.Name, out var topLevelBinding) &&
            ReferenceEquals(topLevelBinding, symbol);
        if (!isTopLevelBinding)
        {
            var containingStatement = _sourceFile.Statements.FirstOrDefault(
                statement => ContainsSpan(statement.Span, symbol.Span));
            if (containingStatement is not null)
            {
                statementsToScan = [containingStatement];
            }
        }

        foreach (var statement in statementsToScan)
        {
            ScanStatementAssignments(
                statement,
                symbol.Name,
                symbol.Span,
                container: null,
                raw,
                containers);
        }

        var declaringContainer = containers
            .Where(candidate => ContainsSpan(candidate.Span, symbol.Span))
            .OrderBy(static candidate => candidate.Span.Length)
            .FirstOrDefault();
        var sites = raw
            .Select(site => new FlowAssignmentSite(
                site.Span,
                site.Right,
                site.Operator,
                !ReferenceEquals(site.Container, declaringContainer)))
            .ToList();
        _flowAssignmentSitesBySymbol[symbol] = sites;
        return sites;
    }

    private static bool ContainsSpan(TextSpan outer, TextSpan inner) =>
        inner.Start >= outer.Start && inner.End <= outer.End;

    private bool IsSymbolAssignedInDeclaringFunction(ValueSymbol symbol) =>
        GetFlowAssignmentSites(symbol).Count > 0;

    private bool HasNestedFunctionAssignments(ValueSymbol symbol) =>
        GetFlowAssignmentSites(symbol).Any(static site => site.InNestedFunction);

    private bool CanCaptureMutableLocalNarrowing(ValueSymbol symbol, TextSpan closureSpan) =>
        GetFlowAssignmentSites(symbol).All(site =>
            !site.InNestedFunction && site.Span.Start < closureSpan.Start);

    private bool CanCaptureParameterNarrowing(ValueSymbol symbol, TextSpan closureSpan) =>
        GetFlowAssignmentSites(symbol).All(site =>
            !site.InNestedFunction && site.Span.Start < closureSpan.Start);

    private SyntaxKind GetVariableDeclarationKind(VariableDeclarationSyntax declaration)
    {
        if (_flowVariableDeclarationKinds is null)
        {
            _flowVariableDeclarationKinds = new(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);
            foreach (var statement in _sourceFile.Statements)
            {
                ScanStatementAssignments(
                    statement,
                    "\0",
                    default,
                    container: null,
                    raw: null,
                    containers: null);
            }
        }

        return _flowVariableDeclarationKinds.TryGetValue(declaration, out var kind)
            ? kind
            : SyntaxKind.Unknown;
    }

    private void RegisterVariableDeclarationList(VariableDeclarationListSyntax? list)
    {
        if (list is null)
        {
            return;
        }

        _flowVariableDeclarationKinds ??= new(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);
        foreach (var declaration in list.Declarations)
        {
            _flowVariableDeclarationKinds[declaration] = list.DeclarationKind;
        }
    }

    private void ScanStatementAssignments(
        StatementSyntax statement,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        switch (statement)
        {
            case BlockSyntax block:
                if (BlockShadowsName(block, name, declarationSpan))
                {
                    return;
                }

                foreach (var nested in block.Statements)
                {
                    ScanStatementAssignments(nested, name, declarationSpan, container, raw, containers);
                }

                break;
            case VariableStatementSyntax variableStatement:
                RegisterVariableDeclarationList(variableStatement.DeclarationList);
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    ScanNameExpressions(declaration.Name, name, declarationSpan, container, raw, containers);
                    if (declaration.Initializer is { } initializer)
                    {
                        ScanExpressionAssignments(initializer, name, declarationSpan, container, raw, containers);
                    }
                }

                break;
            case ExpressionStatementSyntax expressionStatement:
                ScanExpressionAssignments(expressionStatement.Expression, name, declarationSpan, container, raw, containers);
                break;
            case ReturnStatementSyntax returnStatement when returnStatement.Expression is { } returnValue:
                ScanExpressionAssignments(returnValue, name, declarationSpan, container, raw, containers);
                break;
            case ThrowStatementSyntax throwStatement:
                ScanExpressionAssignments(throwStatement.Expression, name, declarationSpan, container, raw, containers);
                break;
            case IfStatementSyntax ifStatement:
                ScanExpressionAssignments(ifStatement.Condition, name, declarationSpan, container, raw, containers);
                ScanStatementAssignments(ifStatement.ThenStatement, name, declarationSpan, container, raw, containers);
                if (ifStatement.ElseStatement is { } elseStatement)
                {
                    ScanStatementAssignments(elseStatement, name, declarationSpan, container, raw, containers);
                }

                break;
            case WhileStatementSyntax whileStatement:
                ScanExpressionAssignments(whileStatement.Condition, name, declarationSpan, container, raw, containers);
                ScanStatementAssignments(whileStatement.Statement, name, declarationSpan, container, raw, containers);
                break;
            case DoStatementSyntax doStatement:
                ScanStatementAssignments(doStatement.Statement, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(doStatement.Condition, name, declarationSpan, container, raw, containers);
                break;
            case ForStatementSyntax forStatement:
                RegisterVariableDeclarationList(forStatement.InitializerDeclaration);
                if (forStatement.InitializerDeclaration is { } forDeclaration &&
                    DeclarationListShadowsName(forDeclaration, name, declarationSpan))
                {
                    break;
                }

                if (forStatement.InitializerDeclaration is { } forInitializer)
                {
                    foreach (var declaration in forInitializer.Declarations)
                    {
                        if (declaration.Initializer is { } initializer)
                        {
                            ScanExpressionAssignments(initializer, name, declarationSpan, container, raw, containers);
                        }
                    }
                }

                if (forStatement.InitializerExpression is { } initializerExpression)
                {
                    ScanExpressionAssignments(initializerExpression, name, declarationSpan, container, raw, containers);
                }

                if (forStatement.Condition is { } forCondition)
                {
                    ScanExpressionAssignments(forCondition, name, declarationSpan, container, raw, containers);
                }

                if (forStatement.Incrementor is { } forIncrementor)
                {
                    ScanExpressionAssignments(forIncrementor, name, declarationSpan, container, raw, containers);
                }

                ScanStatementAssignments(forStatement.Statement, name, declarationSpan, container, raw, containers);
                break;
            case ForInStatementSyntax forInStatement:
                ScanForEachAssignments(
                    forInStatement.InitializerDeclaration,
                    forInStatement.InitializerExpression,
                    forInStatement.Expression,
                    forInStatement.Statement,
                    name,
                    declarationSpan,
                    container,
                    raw,
                    containers);
                break;
            case ForOfStatementSyntax forOfStatement:
                ScanForEachAssignments(
                    forOfStatement.InitializerDeclaration,
                    forOfStatement.InitializerExpression,
                    forOfStatement.Expression,
                    forOfStatement.Statement,
                    name,
                    declarationSpan,
                    container,
                    raw,
                    containers);
                break;
            case SwitchStatementSyntax switchStatement:
                ScanExpressionAssignments(switchStatement.Expression, name, declarationSpan, container, raw, containers);
                if (SwitchClausesShadowName(switchStatement, name, declarationSpan))
                {
                    break;
                }

                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        ScanExpressionAssignments(caseClause.Expression, name, declarationSpan, container, raw, containers);
                    }

                    foreach (var clauseStatement in clause.Statements)
                    {
                        ScanStatementAssignments(clauseStatement, name, declarationSpan, container, raw, containers);
                    }
                }

                break;
            case TryStatementSyntax tryStatement:
                ScanStatementAssignments(tryStatement.TryBlock, name, declarationSpan, container, raw, containers);
                if (tryStatement.CatchClause is { } catchClause &&
                    !CatchShadowsName(catchClause, name, declarationSpan))
                {
                    ScanStatementAssignments(catchClause.Block, name, declarationSpan, container, raw, containers);
                }

                if (tryStatement.FinallyBlock is { } finallyBlock)
                {
                    ScanStatementAssignments(finallyBlock, name, declarationSpan, container, raw, containers);
                }

                break;
            case LabeledStatementSyntax labeledStatement:
                ScanStatementAssignments(labeledStatement.Statement, name, declarationSpan, container, raw, containers);
                break;
            case WithStatementSyntax withStatement:
                ScanExpressionAssignments(withStatement.Expression, name, declarationSpan, container, raw, containers);
                ScanStatementAssignments(withStatement.Statement, name, declarationSpan, container, raw, containers);
                break;
            case FunctionDeclarationSyntax functionDeclaration:
                if (!FunctionDeclarationShadowsName(functionDeclaration, name, declarationSpan))
                {
                    containers?.Add(functionDeclaration);
                    ScanFunctionDeclaration(functionDeclaration, name, declarationSpan, functionDeclaration, raw, containers);
                }

                break;
            case ClassDeclarationSyntax classDeclaration:
                ScanClassMembers(classDeclaration.Members, name, declarationSpan, container, raw, containers);
                break;
            case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                if (!StatementsShadowName(moduleBlock.Statements, name, declarationSpan))
                {
                    foreach (var moduleStatement in moduleBlock.Statements)
                    {
                        ScanStatementAssignments(moduleStatement, name, declarationSpan, container, raw, containers);
                    }
                }

                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    if (member.Initializer is { } memberInitializer)
                    {
                        ScanExpressionAssignments(memberInitializer, name, declarationSpan, container, raw, containers);
                    }
                }

                break;
            case ExportAssignmentSyntax exportAssignment:
                ScanExpressionAssignments(exportAssignment.Expression, name, declarationSpan, container, raw, containers);
                break;
            case ExportDeclarationSyntax { ModuleSpecifier: null, IsTypeOnly: false } exportDeclaration:
                foreach (var specifier in exportDeclaration.NamedExports)
                {
                    if (!specifier.IsTypeOnly &&
                        specifier.LocalName is IdentifierNameSyntax localName &&
                        localName.Value == name)
                    {
                        raw?.Add(new RawFlowAssignmentSite(localName.Span, null, SyntaxKind.EqualsToken, container));
                    }
                }

                break;
        }
    }

    private void ScanForEachAssignments(
        VariableDeclarationListSyntax? initializerDeclaration,
        ExpressionSyntax? initializerExpression,
        ExpressionSyntax collectionExpression,
        StatementSyntax body,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        RegisterVariableDeclarationList(initializerDeclaration);
        ScanExpressionAssignments(collectionExpression, name, declarationSpan, container, raw, containers);
        if (initializerDeclaration is not null &&
            DeclarationListShadowsName(initializerDeclaration, name, declarationSpan))
        {
            return;
        }

        if (initializerExpression is { } target)
        {
            AddAssignmentTargetSites(target, collectionExpression, SyntaxKind.EqualsToken, name, raw, container);
            ScanExpressionAssignments(target, name, declarationSpan, container, raw, containers);
        }

        ScanStatementAssignments(body, name, declarationSpan, container, raw, containers);
    }

    private void ScanFunctionDeclaration(
        FunctionDeclarationSyntax declaration,
        string name,
        TextSpan declarationSpan,
        SyntaxNode container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        foreach (var parameter in declaration.Parameters)
        {
            if (parameter.Initializer is { } initializer)
            {
                ScanExpressionAssignments(initializer, name, declarationSpan, container, raw, containers);
            }
        }

        if (declaration.Body is { } body)
        {
            ScanStatementAssignments(body, name, declarationSpan, container, raw, containers);
        }
    }

    private void ScanClassMembers(
        IReadOnlyList<ClassElementSyntax> members,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    ScanNameExpressions(property.Name, name, declarationSpan, container, raw, containers);
                    if (property.Initializer is { } propertyInitializer)
                    {
                        ScanExpressionAssignments(propertyInitializer, name, declarationSpan, container, raw, containers);
                    }

                    break;
                case MethodDeclarationSyntax method:
                    if (!MemberShadowsName(method.Parameters, method.Body, name, declarationSpan))
                    {
                        containers?.Add(method);
                        foreach (var parameter in method.Parameters)
                        {
                            if (parameter.Initializer is { } initializer)
                            {
                                ScanExpressionAssignments(initializer, name, declarationSpan, method, raw, containers);
                            }
                        }

                        if (method.Body is { } methodBody)
                        {
                            ScanStatementAssignments(methodBody, name, declarationSpan, method, raw, containers);
                        }
                    }

                    break;
                case ConstructorDeclarationSyntax constructor:
                    if (!MemberShadowsName(constructor.Parameters, constructor.Body, name, declarationSpan))
                    {
                        containers?.Add(constructor);
                        foreach (var parameter in constructor.Parameters)
                        {
                            if (parameter.Initializer is { } initializer)
                            {
                                ScanExpressionAssignments(initializer, name, declarationSpan, constructor, raw, containers);
                            }
                        }

                        if (constructor.Body is { } constructorBody)
                        {
                            ScanStatementAssignments(constructorBody, name, declarationSpan, constructor, raw, containers);
                        }
                    }

                    break;
                case GetAccessorDeclarationSyntax getter:
                    if (!MemberShadowsName(getter.Parameters, getter.Body, name, declarationSpan))
                    {
                        containers?.Add(getter);
                        if (getter.Body is { } getterBody)
                        {
                            ScanStatementAssignments(getterBody, name, declarationSpan, getter, raw, containers);
                        }
                    }

                    break;
                case SetAccessorDeclarationSyntax setter:
                    if (!MemberShadowsName(setter.Parameters, setter.Body, name, declarationSpan))
                    {
                        containers?.Add(setter);
                        if (setter.Body is { } setterBody)
                        {
                            ScanStatementAssignments(setterBody, name, declarationSpan, setter, raw, containers);
                        }
                    }

                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    containers?.Add(staticBlock);
                    ScanStatementAssignments(staticBlock.Body, name, declarationSpan, staticBlock, raw, containers);
                    break;
            }
        }
    }

    private void ScanExpressionAssignments(
        ExpressionSyntax expression,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case AssignmentExpressionSyntax assignment:
                AddAssignmentTargetSites(assignment.Left, assignment.Right, assignment.OperatorToken, name, raw, container);
                ScanExpressionAssignments(assignment.Left, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(assignment.Right, name, declarationSpan, container, raw, containers);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    AddAssignmentTargetSites(prefix.Operand, null, prefix.OperatorToken, name, raw, container);
                }

                ScanExpressionAssignments(prefix.Operand, name, declarationSpan, container, raw, containers);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                if (postfix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    AddAssignmentTargetSites(postfix.Operand, null, postfix.OperatorToken, name, raw, container);
                }

                ScanExpressionAssignments(postfix.Operand, name, declarationSpan, container, raw, containers);
                break;
            case BinaryExpressionSyntax binary:
                ScanExpressionAssignments(binary.Left, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(binary.Right, name, declarationSpan, container, raw, containers);
                break;
            case ConditionalExpressionSyntax conditional:
                ScanExpressionAssignments(conditional.Condition, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(conditional.WhenTrue, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(conditional.WhenFalse, name, declarationSpan, container, raw, containers);
                break;
            case CallExpressionSyntax call:
                ScanExpressionAssignments(call.Expression, name, declarationSpan, container, raw, containers);
                foreach (var argument in call.Arguments)
                {
                    ScanExpressionAssignments(argument, name, declarationSpan, container, raw, containers);
                }

                break;
            case NewExpressionSyntax creation:
                ScanExpressionAssignments(creation.Expression, name, declarationSpan, container, raw, containers);
                foreach (var argument in creation.Arguments)
                {
                    ScanExpressionAssignments(argument, name, declarationSpan, container, raw, containers);
                }

                break;
            case PropertyAccessExpressionSyntax propertyAccess:
                ScanExpressionAssignments(propertyAccess.Expression, name, declarationSpan, container, raw, containers);
                break;
            case ElementAccessExpressionSyntax elementAccess:
                ScanExpressionAssignments(elementAccess.Expression, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(elementAccess.ArgumentExpression, name, declarationSpan, container, raw, containers);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    ScanObjectLiteralElement(property, name, declarationSpan, container, raw, containers);
                }

                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    ScanExpressionAssignments(element, name, declarationSpan, container, raw, containers);
                }

                break;
            case SpreadElementSyntax spread:
                ScanExpressionAssignments(spread.Expression, name, declarationSpan, container, raw, containers);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    ScanExpressionAssignments(span.Expression, name, declarationSpan, container, raw, containers);
                }

                break;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                ScanExpressionAssignments(taggedTemplate.Tag, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(taggedTemplate.Template, name, declarationSpan, container, raw, containers);
                break;
            case ArrowFunctionSyntax arrow:
                if (!ArrowShadowsName(arrow, name, declarationSpan))
                {
                    containers?.Add(arrow);
                    foreach (var parameter in arrow.Parameters)
                    {
                        if (parameter.Initializer is { } initializer)
                        {
                            ScanExpressionAssignments(initializer, name, declarationSpan, arrow, raw, containers);
                        }
                    }

                    if (arrow.Body is BlockSyntax arrowBlock)
                    {
                        ScanStatementAssignments(arrowBlock, name, declarationSpan, arrow, raw, containers);
                    }
                    else if (arrow.Body is ExpressionSyntax arrowExpression)
                    {
                        ScanExpressionAssignments(arrowExpression, name, declarationSpan, arrow, raw, containers);
                    }
                }

                break;
            case FunctionExpressionSyntax functionExpression:
                if (!FunctionDeclarationShadowsName(functionExpression.Declaration, name, declarationSpan))
                {
                    containers?.Add(functionExpression);
                    ScanFunctionDeclaration(
                        functionExpression.Declaration,
                        name,
                        declarationSpan,
                        functionExpression,
                        raw,
                        containers);
                }

                break;
            case ClassExpressionSyntax classExpression:
                ScanClassMembers(classExpression.Members, name, declarationSpan, container, raw, containers);
                break;
            case AsExpressionSyntax assertion:
                ScanExpressionAssignments(assertion.Expression, name, declarationSpan, container, raw, containers);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                ScanExpressionAssignments(typeAssertion.Expression, name, declarationSpan, container, raw, containers);
                break;
            case NonNullExpressionSyntax nonNull:
                ScanExpressionAssignments(nonNull.Expression, name, declarationSpan, container, raw, containers);
                break;
            case InstantiationExpressionSyntax instantiation:
                ScanExpressionAssignments(instantiation.Expression, name, declarationSpan, container, raw, containers);
                break;
            case YieldExpressionSyntax { Expression: { } yielded }:
                ScanExpressionAssignments(yielded, name, declarationSpan, container, raw, containers);
                break;
            case JsxOpeningElementSyntax opening:
                ScanExpressionAssignments(opening.TagName, name, declarationSpan, container, raw, containers);
                foreach (var attribute in opening.Attributes.Properties)
                {
                    ScanObjectLiteralElement(attribute, name, declarationSpan, container, raw, containers);
                }

                break;
            case JsxSelfClosingElementSyntax selfClosing:
                ScanExpressionAssignments(selfClosing.TagName, name, declarationSpan, container, raw, containers);
                foreach (var attribute in selfClosing.Attributes.Properties)
                {
                    ScanObjectLiteralElement(attribute, name, declarationSpan, container, raw, containers);
                }

                break;
            case JsxElementSyntax element:
                ScanExpressionAssignments(element.OpeningElement, name, declarationSpan, container, raw, containers);
                foreach (var child in element.Children)
                {
                    ScanExpressionAssignments(child, name, declarationSpan, container, raw, containers);
                }

                ScanExpressionAssignments(element.ClosingElement.TagName, name, declarationSpan, container, raw, containers);
                break;
            case JsxFragmentSyntax fragment:
                foreach (var child in fragment.Children)
                {
                    ScanExpressionAssignments(child, name, declarationSpan, container, raw, containers);
                }

                break;
            case JsxExpressionSyntax { Expression: { } jsxExpression }:
                ScanExpressionAssignments(jsxExpression, name, declarationSpan, container, raw, containers);
                break;
            case JsxAttributesSyntax attributes:
                foreach (var attribute in attributes.Properties)
                {
                    ScanObjectLiteralElement(attribute, name, declarationSpan, container, raw, containers);
                }

                break;
        }
    }

    private void ScanObjectLiteralElement(
        ObjectLiteralElementSyntax element,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        switch (element)
        {
            case PropertyAssignmentSyntax property:
                ScanNameExpressions(property.Name, name, declarationSpan, container, raw, containers);
                ScanExpressionAssignments(property.Initializer, name, declarationSpan, container, raw, containers);
                break;
            case ShorthandPropertyAssignmentSyntax shorthand:
                if (shorthand.Initializer is { } initializer)
                {
                    ScanExpressionAssignments(initializer, name, declarationSpan, container, raw, containers);
                }

                break;
            case SpreadAssignmentSyntax spread:
                ScanExpressionAssignments(spread.Expression, name, declarationSpan, container, raw, containers);
                break;
            case ClassElementSyntax classElement:
                // Object-literal methods and accessors execute in their own function scope.
                ScanClassMembers([classElement], name, declarationSpan, container, raw, containers);
                break;
            case JsxAttributeSyntax attribute:
                if (attribute.Initializer is { } attributeInitializer)
                {
                    ScanExpressionAssignments(attributeInitializer, name, declarationSpan, container, raw, containers);
                }

                break;
            case JsxSpreadAttributeSyntax spreadAttribute:
                ScanExpressionAssignments(spreadAttribute.Expression, name, declarationSpan, container, raw, containers);
                break;
        }
    }

    private void ScanNameExpressions(
        NameSyntax nameSyntax,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        switch (nameSyntax)
        {
            case ComputedPropertyNameSyntax computed:
                ScanExpressionAssignments(computed.Expression, name, declarationSpan, container, raw, containers);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    ScanBindingElementExpressions(element, name, declarationSpan, container, raw, containers);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (IsOmittedArrayBindingElement(element))
                    {
                        continue;
                    }

                    ScanBindingElementExpressions(element, name, declarationSpan, container, raw, containers);
                }

                break;
        }
    }

    private void ScanBindingElementExpressions(
        BindingElementSyntax element,
        string name,
        TextSpan declarationSpan,
        SyntaxNode? container,
        List<RawFlowAssignmentSite>? raw,
        HashSet<SyntaxNode>? containers)
    {
        if (element.PropertyName is { } propertyName)
        {
            ScanNameExpressions(propertyName, name, declarationSpan, container, raw, containers);
        }

        ScanNameExpressions(element.Name, name, declarationSpan, container, raw, containers);
        if (element.Initializer is { } initializer)
        {
            ScanExpressionAssignments(initializer, name, declarationSpan, container, raw, containers);
        }
    }

    private void AddAssignmentTargetSites(
        ExpressionSyntax target,
        ExpressionSyntax? right,
        SyntaxKind assignmentOperator,
        string name,
        List<RawFlowAssignmentSite>? raw,
        SyntaxNode? container)
    {
        if (raw is null)
        {
            return;
        }

        var matchedSpans = new List<TextSpan>();
        CollectAssignmentTargetIdentifierSpans(target, name, matchedSpans);
        foreach (var span in matchedSpans)
        {
            raw.Add(new RawFlowAssignmentSite(span, right, assignmentOperator, container));
        }
    }

    private static void CollectAssignmentTargetIdentifierSpans(
        ExpressionSyntax target,
        string name,
        List<TextSpan> spans)
    {
        target = UnwrapParentheses(target);
        switch (target)
        {
            case IdentifierExpressionSyntax identifier when identifier.Value == name:
                spans.Add(identifier.Span);
                break;
            case AssignmentExpressionSyntax assignment:
                CollectAssignmentTargetIdentifierSpans(assignment.Left, name, spans);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var element in objectLiteral.Properties)
                {
                    switch (element)
                    {
                        case PropertyAssignmentSyntax property:
                            CollectAssignmentTargetIdentifierSpans(property.Initializer, name, spans);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand when shorthand.Name.Value == name:
                            spans.Add(shorthand.Name.Span);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CollectAssignmentTargetIdentifierSpans(spread.Expression, name, spans);
                            break;
                    }
                }

                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CollectAssignmentTargetIdentifierSpans(element, name, spans);
                }

                break;
        }
    }

    private static bool DeclarationListShadowsName(
        VariableDeclarationListSyntax list,
        string name,
        TextSpan declarationSpan)
    {
        foreach (var declaration in list.Declarations)
        {
            var identifiers = new List<(string Name, TextSpan Span)>();
            CollectProgramBindingIdentifiers(declaration.Name, identifiers);
            if (identifiers.Any(identifier =>
                    identifier.Name == name && identifier.Span != declarationSpan))
            {
                return true;
            }
        }

        return false;
    }

    private static bool BlockShadowsName(BlockSyntax block, string name, TextSpan declarationSpan)
    {
        return StatementsShadowName(block.Statements, name, declarationSpan);
    }

    private static bool StatementsShadowName(
        IReadOnlyList<StatementSyntax> statements,
        string name,
        TextSpan declarationSpan)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement
                    when variableStatement.DeclarationList.DeclarationKind != SyntaxKind.VarKeyword &&
                         DeclarationListShadowsName(variableStatement.DeclarationList, name, declarationSpan):
                    return true;
                case FunctionDeclarationSyntax function when
                    function.Name.Value == name && function.Name.Span != declarationSpan:
                    return true;
                case ClassDeclarationSyntax classDeclaration when
                    classDeclaration.Name is { } className &&
                    className.Value == name && className.Span != declarationSpan:
                    return true;
                case EnumDeclarationSyntax enumDeclaration when
                    enumDeclaration.Name.Value == name && enumDeclaration.Name.Span != declarationSpan:
                    return true;
            }
        }

        return false;
    }

    private static bool SwitchClausesShadowName(
        SwitchStatementSyntax switchStatement,
        string name,
        TextSpan declarationSpan)
    {
        foreach (var clause in switchStatement.Clauses)
        {
            foreach (var statement in clause.Statements)
            {
                if (statement is VariableStatementSyntax variableStatement &&
                    variableStatement.DeclarationList.DeclarationKind != SyntaxKind.VarKeyword &&
                    DeclarationListShadowsName(variableStatement.DeclarationList, name, declarationSpan))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool CatchShadowsName(
        CatchClauseSyntax catchClause,
        string name,
        TextSpan declarationSpan)
    {
        if (catchClause.VariableDeclaration is not { } variableDeclaration)
        {
            return false;
        }

        var identifiers = new List<(string Name, TextSpan Span)>();
        CollectProgramBindingIdentifiers(variableDeclaration.Name, identifiers);
        return identifiers.Any(identifier =>
            identifier.Name == name && identifier.Span != declarationSpan);
    }

    private static bool FunctionDeclarationShadowsName(
        FunctionDeclarationSyntax declaration,
        string name,
        TextSpan declarationSpan)
    {
        if (ParametersShadowName(declaration.Parameters, name, declarationSpan))
        {
            return true;
        }

        return declaration.Body is not null &&
            HoistedFunctionScopeShadowsName(declaration.Body, name, declarationSpan);
    }

    private static bool ArrowShadowsName(
        ArrowFunctionSyntax arrow,
        string name,
        TextSpan declarationSpan)
    {
        if (ParametersShadowName(arrow.Parameters, name, declarationSpan))
        {
            return true;
        }

        return arrow.Body is BlockSyntax body &&
            HoistedFunctionScopeShadowsName(body, name, declarationSpan);
    }

    private static bool MemberShadowsName(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax? body,
        string name,
        TextSpan declarationSpan)
    {
        if (ParametersShadowName(parameters, name, declarationSpan))
        {
            return true;
        }

        return body is not null && HoistedFunctionScopeShadowsName(body, name, declarationSpan);
    }

    private static bool ParametersShadowName(
        IReadOnlyList<ParameterSyntax> parameters,
        string name,
        TextSpan declarationSpan)
    {
        foreach (var parameter in parameters)
        {
            var identifiers = new List<(string Name, TextSpan Span)>();
            CollectProgramBindingIdentifiers(parameter.Name, identifiers);
            if (identifiers.Any(identifier =>
                    identifier.Name == name && identifier.Span != declarationSpan))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HoistedFunctionScopeShadowsName(
        BlockSyntax body,
        string name,
        TextSpan declarationSpan)
    {
        foreach (var statement in body.Statements)
        {
            if (statement is VariableStatementSyntax variableStatement &&
                DeclarationListShadowsName(variableStatement.DeclarationList, name, declarationSpan))
            {
                return true;
            }

            if (statement is FunctionDeclarationSyntax functionDeclaration &&
                functionDeclaration.Name.Value == name &&
                functionDeclaration.Name.Span != declarationSpan)
            {
                return true;
            }
        }

        return false;
    }
}
