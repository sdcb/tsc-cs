using System.Globalization;
using System.Text;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record ObjectRestStaticKey(string Value) : ObjectRestKey;

    private sealed record ObjectRestRawStaticKey(string Text) : ObjectRestKey;

    private abstract record ObjectRestKey;

    private sealed record ObjectRestComputedKey(string TempName) : ObjectRestKey;

    private abstract record ObjectRestValue;

    private sealed record ObjectRestSourceValue(ExpressionSyntax Expression) : ObjectRestValue;

    private sealed record ObjectRestNameValue(string Name) : ObjectRestValue;

    private sealed record ObjectRestUndefinedValue : ObjectRestValue
    {
        public static readonly ObjectRestUndefinedValue Instance = new();
    }

    private sealed record ObjectRestRawValue(string Text) : ObjectRestValue;

    private sealed record ObjectRestNumberValue(int Value) : ObjectRestValue;

    private sealed record ObjectRestMemberValue(ObjectRestValue Target, string Name) : ObjectRestValue;

    private sealed record ObjectRestElementValue(ObjectRestValue Target, ObjectRestValue Index) : ObjectRestValue;

    private sealed record ObjectRestDefaultValue(ObjectRestValue Target, ExpressionSyntax Fallback) : ObjectRestValue;

    private sealed record ObjectRestHelperValue(ObjectRestValue Target, IReadOnlyList<ObjectRestKey> Keys) : ObjectRestValue;

    private sealed record ObjectRestSliceValue(ObjectRestValue Target, int StartIndex) : ObjectRestValue;

    private sealed record ObjectRestTempAssignmentValue(string Name, ObjectRestValue Value) : ObjectRestValue;

    private sealed record ObjectRestSequenceValue(IReadOnlyList<ObjectRestValue> Items) : ObjectRestValue;

    private abstract record ObjectRestBindingTarget;

    private sealed record ObjectRestNameBindingTarget(NameSyntax Name) : ObjectRestBindingTarget;

    private sealed record ObjectRestGeneratedBindingTarget(string Name) : ObjectRestBindingTarget;

    private sealed record ObjectRestObjectGroupBindingTarget(
        ObjectBindingPatternSyntax Pattern,
        IReadOnlyList<BindingElementSyntax> Elements) : ObjectRestBindingTarget;

    private abstract record ObjectRestArrayGroupItem;

    private sealed record ObjectRestOriginalArrayItem(BindingElementSyntax Element) : ObjectRestArrayGroupItem;

    private sealed record ObjectRestGeneratedArrayItem(string Name) : ObjectRestArrayGroupItem;

    private sealed record ObjectRestArrayGroupBindingTarget(
        ArrayBindingPatternSyntax Pattern,
        IReadOnlyList<ObjectRestArrayGroupItem> Items) : ObjectRestBindingTarget;

    private sealed record ObjectRestBindingDeclaration(
        ObjectRestBindingTarget Target,
        ObjectRestValue Value);

    private enum ObjectRestValueContext
    {
        Expression,
        AssignmentInitializer,
        MemberBase,
        CallArgument,
    }

    private PreAnalyzeFeatures PrepareObjectRestFeatures(SourceFileSyntax sourceFile, PreAnalyzeFeatures features)
    {
        _objectRestTransformActive = !IsTargetAtLeast(2018);
        _objectRestFileScope = null;
        _objectRestScopeStackStorage?.Clear();
        _objectRestScopesByBlockStorage?.Clear();
        _objectRestScopesByArrowStorage?.Clear();
        _objectRestParameterPlansByBlockStorage?.Clear();
        _objectRestParameterPlansByArrowStorage?.Clear();
        _objectRestParameterRewritesStorage?.Clear();
        _objectRestParameterScopesStorage?.Clear();
        _objectRestParameterTempsStorage?.Clear();
        _objectRestAssignmentPlansStorage?.Clear();
        _objectRestExportedVariablePlansStorage?.Clear();
        _objectRestExportedVariablesPlanned = false;
        _objectRestAssignmentPlannedBlocksStorage?.Clear();
        _objectRestHoistedTempsByBlockStorage?.Clear();
        _objectRestAssignmentPlannedArrowsStorage?.Clear();
        _objectRestHoistedTempsByArrowStorage?.Clear();
        _objectRestFileHoistedTempNamesStorage?.Clear();
        _objectRestFileAssignmentsPlanned = false;

        if (!_objectRestTransformActive)
        {
            return features;
        }

        _objectRestFileScope = new ObjectRestTempScope();
        var scanner = new ObjectRestSyntaxScanner(this);
        scanner.ScanSourceFile(sourceFile);
        if (!scanner.HasObjectRest)
        {
            return features;
        }

        RequestHelper(EmitHelperKind.Rest);
        return features with { NeedsReservedIdentifiers = true };
    }

    private ObjectRestTempScope CurrentObjectRestScope() =>
        _objectRestScopeStackStorage is { Count: > 0 } stack
            ? stack.Peek()
            : _objectRestFileScope ??= new ObjectRestTempScope();

    private ObjectRestTempScope? PushObjectRestScope(ObjectRestTempScope? scope)
    {
        if (!_objectRestTransformActive)
        {
            return null;
        }

        var actual = scope ?? new ObjectRestTempScope();
        _objectRestScopeStack.Push(actual);
        return actual;
    }

    private void PopObjectRestScope(ObjectRestTempScope? pushed)
    {
        if (pushed is not null)
        {
            _objectRestScopeStack.Pop();
        }
    }

    private ObjectRestTempScope? PushObjectRestScopeForBlock(BlockSyntax block)
    {
        if (!_objectRestTransformActive)
        {
            return null;
        }

        _objectRestScopesByBlock.TryGetValue(block, out var mappedScope);
        return PushObjectRestScope(mappedScope);
    }

    private ObjectRestParameterPlan? GetObjectRestParameterPlanForBlock(BlockSyntax block) =>
        _objectRestTransformActive &&
        _objectRestParameterPlansByBlock.TryGetValue(block, out var plan) &&
        plan.Actions.Count > 0
            ? plan
            : null;

    private string AllocateObjectRestTempName(ObjectRestTempScope scope)
    {
        while (true)
        {
            var index = scope.NextIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var name = FormatTempVariableName(index);
            if (_reservedIdentifiersStorage?.Contains(name) == true ||
                IsObjectRestNameUsedByLogicalTemp(scope, name) ||
                !scope.Used.Add(name))
            {
                continue;
            }

            return name;
        }
    }

    private string AllocateObjectRestTempName() => AllocateObjectRestTempName(CurrentObjectRestScope());

    private bool IsObjectRestNameUsedByLogicalTemp(ObjectRestTempScope scope, string name)
    {
        if (scope.LogicalScopeBlock is { } block)
        {
            return (_scopedLogicalTempDeclarationsStorage is { } scopedLogical &&
                    scopedLogical.TryGetValue(block, out var logicalNames) && logicalNames.Contains(name)) ||
                (_scopedOptionalChainTempDeclarationsStorage is { } scopedOptional &&
                 scopedOptional.TryGetValue(block, out var optionalNames) && optionalNames.Contains(name)) ||
                (_scopedNullishTempDeclarationsStorage is { } scopedNullish &&
                 scopedNullish.TryGetValue(block, out var nullishNames) && nullishNames.Contains(name));
        }

        return _logicalAssignmentTempDeclarationsStorage?.Contains(name) == true ||
            _optionalChainTempDeclarationsStorage?.Contains(name) == true ||
            _nullishTempDeclarationsStorage?.Contains(name) == true;
    }

    private string GetObjectRestParameterTemp(ParameterSyntax parameter)
    {
        if (_objectRestParameterTemps.TryGetValue(parameter, out var existing))
        {
            return existing;
        }

        var scope = _objectRestParameterScopes.TryGetValue(parameter, out var parameterScope)
            ? parameterScope
            : CurrentObjectRestScope();
        var allocated = AllocateObjectRestTempName(scope);
        _objectRestParameterTemps[parameter] = allocated;
        return allocated;
    }

    private sealed class ObjectRestBindingFlattener(
        JavaScriptEmitter emitter,
        ObjectRestTempScope scope,
        ObjectRestFlattenLevel level,
        bool hoistTemps = false,
        Action<string>? onHoistTemp = null)
    {
        private readonly JavaScriptEmitter _emitter = emitter;
        private readonly ObjectRestTempScope _scope = scope;
        private readonly ObjectRestFlattenLevel _level = level;
        private readonly bool _hoistTemps = hoistTemps;
        private readonly Action<string>? _onHoistTemp = onHoistTemp;
        private readonly List<ObjectRestBindingDeclaration> _declarations = [];
        private readonly List<ObjectRestValue> _pendingExpressions = [];

        public IReadOnlyList<ObjectRestBindingDeclaration> FlattenVariableDeclaration(VariableDeclarationSyntax declaration)
        {
            FlattenBindingInitializer(
                declaration.Name,
                declaration.Initializer,
                rval: null,
                skipInitializer: false,
                variableDeclarationMode: true);
            if (_pendingExpressions.Count > 0)
            {
                var temp = _emitter.AllocateObjectRestTempName(_scope);
                _onHoistTemp?.Invoke(temp);
                var pending = new List<ObjectRestValue>(_pendingExpressions);
                _pendingExpressions.Clear();
                _declarations.Add(new ObjectRestBindingDeclaration(
                    new ObjectRestGeneratedBindingTarget(temp),
                    new ObjectRestSequenceValue(pending)));
            }

            return _declarations;
        }

        public IReadOnlyList<ObjectRestBindingDeclaration> FlattenBindingInitializer(
            NameSyntax target,
            ExpressionSyntax? initializer,
            ObjectRestValue? rval,
            bool skipInitializer,
            bool variableDeclarationMode)
        {
            var value = rval;
            if (!skipInitializer && initializer is not null)
            {
                if (value is not null)
                {
                    value = CreateDefaultValueCheck(
                        value,
                        initializer,
                        target is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax);
                }
                else
                {
                    value = new ObjectRestSourceValue(initializer);
                    if (variableDeclarationMode &&
                        target is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                        ((initializer is IdentifierExpressionSyntax identifier && BindingPatternAssignsToName(target, identifier.Value)) ||
                         BindingPatternContainsNonLiteralComputedName(target)))
                    {
                        value = EnsureIdentifier(value, reuseIdentifierExpressions: false);
                    }
                }
            }
            else if (value is null)
            {
                value = ObjectRestUndefinedValue.Instance;
            }

            FlattenTarget(target, value);
            return _declarations;
        }

        private void FlattenTarget(NameSyntax target, ObjectRestValue value)
        {
            switch (target)
            {
                case ObjectBindingPatternSyntax objectPattern:
                    FlattenObjectPattern(objectPattern, value);
                    break;
                case ArrayBindingPatternSyntax arrayPattern:
                    FlattenArrayPattern(arrayPattern, value);
                    break;
                default:
                    AddDeclaration(new ObjectRestNameBindingTarget(target), value);
                    break;
            }
        }

        private void FlattenBindingElement(
            BindingElementSyntax element,
            ObjectRestValue? value,
            bool skipInitializer)
        {
            if (!skipInitializer && element.Initializer is not null)
            {
                if (value is not null)
                {
                    value = CreateDefaultValueCheck(
                        value,
                        element.Initializer,
                        element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax);
                }
                else
                {
                    value = new ObjectRestSourceValue(element.Initializer);
                }
            }
            else if (value is null)
            {
                value = ObjectRestUndefinedValue.Instance;
            }

            FlattenTarget(element.Name, value);
        }

        private void FlattenObjectPattern(ObjectBindingPatternSyntax pattern, ObjectRestValue value)
        {
            var elements = pattern.Elements;
            var count = elements.Count;
            if (count != 1)
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: count != 0);
            }

            var pendingElements = new List<BindingElementSyntax>();
            var computedKeys = new List<ObjectRestKey>();
            for (var index = 0; index < count; index++)
            {
                var element = elements[index];
                if (!element.IsRest)
                {
                    var propertyName = GetEffectivePropertyName(element);
                    var isDynamicComputed = propertyName is ComputedPropertyNameSyntax computed &&
                        !TryGetStaticLiteralKey(computed.Expression, out _);
                    var containsNestedRest = NameContainsObjectRest(element.Name);
                    if (_level >= ObjectRestFlattenLevel.ObjectRest && !containsNestedRest && !isDynamicComputed)
                    {
                        pendingElements.Add(element);
                        continue;
                    }

                    FlushObjectGroup(pattern, pendingElements, value);
                    var propertyValue = CreatePropertyAccess(value, propertyName, computedKeys);
                    FlattenBindingElement(element, propertyValue, skipInitializer: false);
                    continue;
                }

                if (index != count - 1)
                {
                    // Malformed source; keep the remaining syntax intact rather than
                    // producing a helper call with incomplete exclusion keys.
                    FlushObjectGroup(pattern, pendingElements, value);
                    AddDeclaration(new ObjectRestNameBindingTarget(pattern), value);
                    return;
                }

                FlushObjectGroup(pattern, pendingElements, value);
                var keys = CreateRestKeys(elements, count - 1, computedKeys);
                var helper = new ObjectRestHelperValue(value, keys);
                FlattenBindingElement(element, helper, skipInitializer: false);
            }

            FlushObjectGroup(pattern, pendingElements, value);
        }

        private void FlushObjectGroup(
            ObjectBindingPatternSyntax pattern,
            List<BindingElementSyntax> pendingElements,
            ObjectRestValue value)
        {
            if (pendingElements.Count == 0)
            {
                return;
            }

            AddDeclaration(new ObjectRestObjectGroupBindingTarget(pattern, pendingElements.ToArray()), value);
            pendingElements.Clear();
        }

        private ObjectRestValue CreatePropertyAccess(
            ObjectRestValue value,
            NameSyntax? propertyName,
            List<ObjectRestKey> computedKeys)
        {
            if (propertyName is null)
            {
                return value;
            }

            if (propertyName is ComputedPropertyNameSyntax computed)
            {
                if (TryGetStaticLiteralKey(computed.Expression, out _))
                {
                    return new ObjectRestElementValue(value, new ObjectRestSourceValue(computed.Expression));
                }

                var keyValue = EnsureIdentifier(new ObjectRestSourceValue(computed.Expression), reuseIdentifierExpressions: false);
                var keyName = ((ObjectRestNameValue)keyValue).Name;
                computedKeys.Add(new ObjectRestComputedKey(keyName));
                return new ObjectRestElementValue(value, new ObjectRestNameValue(keyName));
            }

            if (propertyName is LiteralNameSyntax literalName)
            {
                return new ObjectRestElementValue(value, new ObjectRestRawValue(GetLiteralNameIndexText(literalName)));
            }

            return new ObjectRestMemberValue(value, propertyName.Value);
        }

        private IReadOnlyList<ObjectRestKey> CreateRestKeys(
            IReadOnlyList<BindingElementSyntax> elements,
            int restIndex,
            List<ObjectRestKey> computedKeys)
        {
            var keys = new List<ObjectRestKey>(restIndex);
            var computedOffset = 0;
            for (var index = 0; index < restIndex; index++)
            {
                var propertyName = GetEffectivePropertyName(elements[index]);
                if (propertyName is ComputedPropertyNameSyntax computed)
                {
                    if (TryGetStaticLiteralKey(computed.Expression, out var staticKey))
                    {
                        keys.Add(computed.Expression is LiteralExpressionSyntax { Kind: SyntaxKind.NoSubstitutionTemplateLiteral }
                            ? new ObjectRestRawStaticKey(computed.Expression.Source.ToString(computed.Expression.Span))
                            : new ObjectRestStaticKey(staticKey));
                    }
                    else
                    {
                        if (computedOffset >= computedKeys.Count)
                        {
                            throw new InvalidOperationException("Missing computed object-rest key temp.");
                        }

                        keys.Add(computedKeys[computedOffset++]);
                    }
                }
                else
                {
                    keys.Add(new ObjectRestStaticKey(GetStaticPropertyKeyText(propertyName)));
                }
            }

            return keys;
        }

        private void FlattenArrayPattern(ArrayBindingPatternSyntax pattern, ObjectRestValue value)
        {
            var elements = pattern.Elements;
            if (_level == ObjectRestFlattenLevel.All)
            {
                var allOmitted = elements.All(DeclaredBindingPattern.IsOmittedArrayElement);
                if ((elements.Count != 1 && !allOmitted) || allOmitted)
                {
                    value = EnsureIdentifier(
                        value,
                        reuseIdentifierExpressions: !allOmitted && elements.Count != 0);
                }

                for (var index = 0; index < elements.Count; index++)
                {
                    var element = elements[index];
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    if (element.IsRest)
                    {
                        FlattenBindingElement(element, new ObjectRestSliceValue(value, index), skipInitializer: false);
                    }
                    else
                    {
                        var elementValue = new ObjectRestElementValue(value, new ObjectRestNumberValue(index));
                        FlattenBindingElement(element, elementValue, skipInitializer: false);
                    }
                }

                return;
            }

            if (!elements.Any(static element => NameContainsObjectRest(element.Name)))
            {
                AddDeclaration(new ObjectRestNameBindingTarget(pattern), value);
                return;
            }

            if (elements.Count == 0)
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: false);
            }
            else if (elements.All(DeclaredBindingPattern.IsOmittedArrayElement))
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: true);
            }

            var items = new List<ObjectRestArrayGroupItem>(elements.Count);
            var deferred = new List<(BindingElementSyntax Element, string TempName)>();
            var hasTransformedPrior = false;
            foreach (var element in elements)
            {
                var containsObjectRest = !element.IsRest && NameContainsObjectRest(element.Name);
                var mustSplit = containsObjectRest ||
                    (hasTransformedPrior && !IsSimpleBindingElement(element));
                if (mustSplit && !element.IsRest)
                {
                    hasTransformedPrior = true;
                    var temp = _emitter.AllocateObjectRestTempName(_scope);
                    if (_hoistTemps)
                    {
                        _onHoistTemp?.Invoke(temp);
                    }

                    items.Add(new ObjectRestGeneratedArrayItem(temp));
                    deferred.Add((element, temp));
                }
                else
                {
                    items.Add(new ObjectRestOriginalArrayItem(element));
                }
            }

            if (items.Count > 0)
            {
                AddDeclaration(new ObjectRestArrayGroupBindingTarget(pattern, items), value);
            }

            foreach (var (element, tempName) in deferred)
            {
                FlattenBindingElement(element, new ObjectRestNameValue(tempName), skipInitializer: false);
            }
        }

        private ObjectRestValue EnsureIdentifier(ObjectRestValue value, bool reuseIdentifierExpressions)
        {
            if (reuseIdentifierExpressions && IsReusableRestIdentifier(value))
            {
                return value;
            }

            var temp = _emitter.AllocateObjectRestTempName(_scope);
            if (_hoistTemps)
            {
                _onHoistTemp?.Invoke(temp);
                _pendingExpressions.Add(new ObjectRestTempAssignmentValue(temp, value));
            }
            else
            {
                AddDeclaration(new ObjectRestGeneratedBindingTarget(temp), value);
            }

            return new ObjectRestNameValue(temp);
        }

        private void AddDeclaration(ObjectRestBindingTarget target, ObjectRestValue value)
        {
            if (_pendingExpressions.Count > 0)
            {
                var items = new List<ObjectRestValue>(_pendingExpressions.Count + 1);
                items.AddRange(_pendingExpressions);
                items.Add(value);
                _pendingExpressions.Clear();
                value = new ObjectRestSequenceValue(items);
            }

            _declarations.Add(new ObjectRestBindingDeclaration(target, value));
        }

        private ObjectRestValue CreateDefaultValueCheck(
            ObjectRestValue value,
            ExpressionSyntax fallback,
            bool targetIsPattern)
        {
            value = EnsureIdentifier(value, reuseIdentifierExpressions: true);
            ObjectRestValue result = new ObjectRestDefaultValue(value, fallback);
            if (targetIsPattern && !IsSimpleCopiableExpression(fallback))
            {
                result = EnsureIdentifier(result, reuseIdentifierExpressions: false);
            }

            return result;
        }
    }

    private static bool IsReusableRestIdentifier(ObjectRestValue value) => value switch
    {
        ObjectRestNameValue => true,
        ObjectRestSourceValue { Expression: IdentifierExpressionSyntax } => true,
        _ => false,
    };

    private static bool IsSimpleInlineableExpression(ExpressionSyntax expression) => expression is
        LiteralExpressionSyntax or ThisExpressionSyntax;

    private static bool IsSimpleBindingElement(BindingElementSyntax element)
    {
        if (element.IsRest)
        {
            return element.Initializer is null && !NameContainsObjectRest(element.Name);
        }

        if (DeclaredBindingPattern.IsOmittedArrayElement(element))
        {
            return true;
        }

        if (element.PropertyName is not null && element.PropertyName is not (IdentifierNameSyntax or LiteralNameSyntax))
        {
            return false;
        }

        if (element.Initializer is not null && !IsSimpleInlineableExpression(element.Initializer))
        {
            return false;
        }

        return element.Name switch
        {
            IdentifierNameSyntax => true,
            ObjectBindingPatternSyntax objectPattern => objectPattern.Elements.All(IsSimpleBindingElement),
            ArrayBindingPatternSyntax arrayPattern => arrayPattern.Elements.All(IsSimpleBindingElement),
            _ => false,
        };
    }

    private static NameSyntax GetEffectivePropertyName(BindingElementSyntax element) =>
        element.PropertyName ?? element.Name;

    private static bool BindingPatternAssignsToName(NameSyntax pattern, string name) => pattern switch
    {
        IdentifierNameSyntax identifier => identifier.Value == name,
        ObjectBindingPatternSyntax objectPattern => objectPattern.Elements.Any(element =>
            BindingPatternAssignsToName(element.Name, name)),
        ArrayBindingPatternSyntax arrayPattern => arrayPattern.Elements.Any(element =>
            element is not null && !DeclaredBindingPattern.IsOmittedArrayElement(element) &&
            BindingPatternAssignsToName(element.Name, name)),
        _ => false,
    };

    private static bool BindingPatternContainsNonLiteralComputedName(NameSyntax pattern) => pattern switch
    {
        ObjectBindingPatternSyntax objectPattern => objectPattern.Elements.Any(element =>
        {
            if (element.IsRest)
            {
                return false;
            }

            var propertyName = GetEffectivePropertyName(element);
            if (propertyName is ComputedPropertyNameSyntax computed &&
                !TryGetStaticLiteralKey(computed.Expression, out _))
            {
                return true;
            }

            return BindingPatternContainsNonLiteralComputedName(element.Name);
        }),
        ArrayBindingPatternSyntax arrayPattern => arrayPattern.Elements.Any(element =>
            !DeclaredBindingPattern.IsOmittedArrayElement(element) &&
            BindingPatternContainsNonLiteralComputedName(element.Name)),
        _ => false,
    };

    private static bool TryGetStaticLiteralKey(ExpressionSyntax expression, out string key)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryGetStaticLiteralKey(parenthesized.Expression, out key);
            case LiteralExpressionSyntax literal:
                switch (literal.Kind)
                {
                    case SyntaxKind.StringLiteralExpression:
                    case SyntaxKind.NoSubstitutionTemplateLiteral:
                        key = literal.CookedValue;
                        return true;
                    case SyntaxKind.NumericLiteralExpression:
                        key = NormalizeNumericKey(literal.Text);
                        return true;
                    case SyntaxKind.BigIntLiteralExpression:
                        key = NormalizeBigIntKey(literal.Text);
                        return true;
                }

                break;
        }

        key = string.Empty;
        return false;
    }

    private static string GetStaticPropertyKeyText(NameSyntax propertyName)
    {
        switch (propertyName)
        {
            case ComputedPropertyNameSyntax computed when TryGetStaticLiteralKey(computed.Expression, out var computedKey):
                return computedKey;
            case LiteralNameSyntax literal when literal.Kind == SyntaxKind.StringLiteral:
                var decoded = JsStringLiteralDecoder.DecodeQuoted(literal.Source.Slice(literal.Span));
                return decoded.IsValid ? decoded.Value : UnquoteString(literal.Value);
            case LiteralNameSyntax literal when literal.Kind == SyntaxKind.NumericLiteral:
                return NormalizeNumericKey(literal.Text);
            case LiteralNameSyntax literal when literal.Kind == SyntaxKind.BigIntLiteral:
                return NormalizeBigIntKey(literal.Text);
            default:
                return propertyName.Value;
        }
    }

    private static string GetLiteralNameIndexText(LiteralNameSyntax literal)
    {
        if (literal.Kind == SyntaxKind.StringLiteral)
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(literal.Source.Slice(literal.Span));
            return QuoteJavaScriptStringStatic(decoded.IsValid ? decoded.Value : UnquoteString(literal.Value));
        }

        return literal.Text;
    }

    private static string NormalizeNumericKey(string raw)
    {
        var text = raw.Replace("_", string.Empty, StringComparison.Ordinal);
        try
        {
            double value;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseRadixNumber(text[2..], 16, out value))
                {
                    return text;
                }
            }
            else if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseRadixNumber(text[2..], 2, out value))
                {
                    return text;
                }
            }
            else if (text.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseRadixNumber(text[2..], 8, out value))
                {
                    return text;
                }
            }
            else if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return text;
            }

            return FormatJavaScriptNumber(value);
        }
        catch (FormatException)
        {
        }
        catch (OverflowException)
        {
        }

        return text;
    }

    private static bool TryParseRadixNumber(string digits, int radix, out double value)
    {
        value = 0;
        if (digits.Length == 0)
        {
            return false;
        }

        foreach (var character in digits)
        {
            var digit = character switch
            {
                >= '0' and <= '9' => character - '0',
                >= 'a' and <= 'f' => character - 'a' + 10,
                >= 'A' and <= 'F' => character - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix)
            {
                return false;
            }

            value = value * radix + digit;
        }

        return true;
    }

    // Property keys use ECMAScript Number::toString formatting (for example a literal
    // 1e3 excludes the runtime key "1000", while 1.50 excludes "1.5").
    private static string FormatJavaScriptNumber(double value)
    {
        if (value == 0)
        {
            return "0";
        }

        if (!double.IsFinite(value))
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var negative = value < 0;
        var raw = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponent = 0;
        var exponentIndex = raw.IndexOfAny(['E', 'e']);
        var mantissa = raw;
        if (exponentIndex >= 0)
        {
            mantissa = raw[..exponentIndex];
            exponent = int.Parse(raw[(exponentIndex + 1)..], CultureInfo.InvariantCulture);
        }

        var dotIndex = mantissa.IndexOf('.');
        var decimalPosition = dotIndex >= 0 ? dotIndex : mantissa.Length;
        var digits = dotIndex >= 0 ? mantissa.Remove(dotIndex, 1) : mantissa;
        var leadingZeros = 0;
        while (leadingZeros < digits.Length - 1 && digits[leadingZeros] == '0')
        {
            leadingZeros++;
        }

        digits = digits[leadingZeros..].TrimEnd('0');
        if (digits.Length == 0)
        {
            digits = "0";
        }

        var n = decimalPosition - leadingZeros + exponent;
        var builder = new StringBuilder();
        if (negative)
        {
            builder.Append('-');
        }

        var k = digits.Length;
        if (k <= n && n <= 21)
        {
            builder.Append(digits);
            builder.Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            builder.Append(digits, 0, n);
            builder.Append('.');
            builder.Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            builder.Append("0.");
            builder.Append('0', -n);
            builder.Append(digits);
        }
        else
        {
            builder.Append(digits[0]);
            if (k > 1)
            {
                builder.Append('.');
                builder.Append(digits, 1, k - 1);
            }

            builder.Append('e');
            var scientificExponent = n - 1;
            if (scientificExponent >= 0)
            {
                builder.Append('+');
            }

            builder.Append(scientificExponent.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string NormalizeBigIntKey(string raw)
    {
        var text = raw.EndsWith('n') ? raw[..^1] : raw;
        return NormalizeNumericKey(text);
    }

    private void EmitVariableDeclarationEntries(IReadOnlyList<VariableDeclarationSyntax> declarations)
    {
        var wroteAny = false;
        VariableDeclarationSyntax? previousInlineDeclaration = null;
        foreach (var declaration in declarations)
        {
            if (TryGetObjectRestExportedVariablePlan(declaration, out var plannedExportedDeclaration))
            {
                foreach (var flatDeclaration in plannedExportedDeclaration)
                {
                    if (wroteAny)
                    {
                        _writer.Write(", ");
                    }

                    WriteObjectRestBindingDeclaration(flatDeclaration);
                    wroteAny = true;
                }

                previousInlineDeclaration = null;
                continue;
            }

            if (_objectRestTransformActive &&
                declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                NameContainsObjectRest(declaration.Name))
            {
                var flattener = new ObjectRestBindingFlattener(
                    this,
                    CurrentObjectRestScope(),
                    ObjectRestFlattenLevel.ObjectRest);
                var flattened = flattener.FlattenVariableDeclaration(declaration);
                foreach (var flatDeclaration in flattened)
                {
                    if (wroteAny)
                    {
                        _writer.Write(", ");
                    }

                    WriteObjectRestBindingDeclaration(flatDeclaration);
                    wroteAny = true;
                }

                previousInlineDeclaration = null;
                continue;
            }

            if (wroteAny)
            {
                WriteVariableDeclarationSeparator(previousInlineDeclaration, declaration);
            }

            previousInlineDeclaration = declaration;
            EnterNode(declaration);
            EmitBindingName(declaration.Name);
            if (declaration.Initializer is not null)
            {
                if (!_sourceMayHaveComments)
                {
                    _writer.Write(" = ");
                    WriteAssignmentExpression(declaration.Initializer);
                    ExitNode(declaration);
                    wroteAny = true;
                    continue;
                }

                var equalsSearchStart = declaration.Type is null
                    ? declaration.Name.Span.End
                    : SourceMapRanges.GetEnd(declaration.Type);
                var equalsPosition = SourceMapRanges.FindToken(
                    declaration.Source,
                    equalsSearchStart,
                    declaration.Initializer.Span.Start,
                    "=");
                var wrotePreEqualsComment = false;
                if (equalsPosition >= 0)
                {
                    var comments = ScanCommentsInRange(
                        declaration.Source,
                        equalsSearchStart,
                        equalsPosition);
                    foreach (var comment in comments)
                    {
                        if (_emittedLeadingComments.Contains(comment.Start))
                        {
                            continue;
                        }

                        wrotePreEqualsComment = true;
                        break;
                    }

                    if (wrotePreEqualsComment)
                    {
                        if (!_writer.IsAtStartOfLine)
                        {
                            _writer.Write(' ');
                        }

                        EmitCommentsInRange(
                            declaration.Source,
                            equalsSearchStart,
                            equalsPosition,
                            pendingBlockSpace: false,
                            spaceBeforeInlineComment: false);
                        if (!_writer.IsAtStartOfLine)
                        {
                            _writer.Write(' ');
                        }
                    }
                }

                if (!wrotePreEqualsComment)
                {
                    _writer.Write(' ');
                }

                _writer.Write("= ");
                if (equalsPosition >= 0 && declaration.Initializer.Span.Start > equalsPosition + 1)
                {
                    var hasPostEqualsComment = false;
                    foreach (var comment in ScanCommentsInRange(
                                 declaration.Source,
                                 equalsPosition + 1,
                                 declaration.Initializer.Span.Start))
                    {
                        if (!_emittedLeadingComments.Contains(comment.Start))
                        {
                            hasPostEqualsComment = true;
                            break;
                        }
                    }

                    if (hasPostEqualsComment)
                    {
                        EmitCommentsInRange(
                            declaration.Source,
                            equalsPosition + 1,
                            declaration.Initializer.Span.Start,
                            pendingBlockSpace: false,
                            spaceBeforeInlineComment: false);
                        if (!_writer.IsAtStartOfLine)
                        {
                            _writer.Write(' ');
                        }
                    }
                }

                WriteAssignmentExpression(declaration.Initializer);
            }

            ExitNode(declaration);
            wroteAny = true;
        }
    }

    private void WriteVariableDeclarationSeparator(
        VariableDeclarationSyntax? previous,
        VariableDeclarationSyntax next)
    {
        _writer.Write(", ");
        if (previous is null || !_sourceMayHaveComments)
        {
            return;
        }

        var start = previous.Span.End;
        var end = next.Span.Start;
        var hasComment = false;
        foreach (var comment in ScanCommentsInRange(previous.Source, start, end))
        {
            if (!_emittedLeadingComments.Contains(comment.Start))
            {
                hasComment = true;
                break;
            }
        }

        if (!hasComment)
        {
            return;
        }

        EmitCommentsInRange(
            previous.Source,
            start,
            end,
            pendingBlockSpace: false,
            spaceBeforeInlineComment: false);
        if (!_writer.IsAtStartOfLine)
        {
            _writer.Write(' ');
        }
    }

    private void WriteObjectRestBindingDeclaration(ObjectRestBindingDeclaration declaration)
    {
        WriteObjectRestBindingTarget(declaration.Target);
        _writer.Write(" = ");
        WriteObjectRestValue(declaration.Value, ObjectRestValueContext.AssignmentInitializer);
    }

    private void WriteObjectRestBindingTarget(ObjectRestBindingTarget target)
    {
        switch (target)
        {
            case ObjectRestGeneratedBindingTarget generated:
                _writer.Write(generated.Name);
                break;
            case ObjectRestNameBindingTarget named:
                EmitBindingName(named.Name);
                break;
            case ObjectRestObjectGroupBindingTarget group:
                WriteObjectRestObjectGroup(group);
                break;
            case ObjectRestArrayGroupBindingTarget arrayGroup:
                WriteObjectRestArrayGroup(arrayGroup);
                break;
        }
    }

    private void WriteObjectRestObjectGroup(ObjectRestObjectGroupBindingTarget group)
    {
        if (group.Elements.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var index = 0; index < group.Elements.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            var element = group.Elements[index];
            EnterNode(element);
            WriteBindingElementCore(element);
            ExitNode(element);
        }

        _writer.Write(" }");
    }

    private void WriteObjectRestArrayGroup(ObjectRestArrayGroupBindingTarget group)
    {
        _writer.Write('[');
        for (var index = 0; index < group.Items.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            switch (group.Items[index])
            {
                case ObjectRestGeneratedArrayItem generated:
                    _writer.Write(generated.Name);
                    break;
                case ObjectRestOriginalArrayItem original:
                    EnterNode(original.Element);
                    if (original.Element.IsRest)
                    {
                        _writer.Write("...");
                    }

                    if (!DeclaredBindingPattern.IsOmittedArrayElement(original.Element))
                    {
                        EmitBindingName(original.Element.Name);
                        if (original.Element.Initializer is not null)
                        {
                            _writer.Write(" = ");
                            WriteExpression(original.Element.Initializer);
                        }
                    }

                    ExitNode(original.Element);
                    break;
            }
        }

        _writer.Write(']');
    }

    private void WriteBindingElementCore(BindingElementSyntax element)
    {
        if (element.IsRest)
        {
            _writer.Write("...");
        }

        if (element.PropertyName is not null)
        {
            EmitBindingName(element.PropertyName);
            _writer.Write(": ");
        }

        EmitBindingName(element.Name);
        if (element.Initializer is not null)
        {
            _writer.Write(" = ");
            WriteExpression(element.Initializer);
        }
    }

    private void WriteObjectRestValue(ObjectRestValue value, ObjectRestValueContext context)
    {
        switch (value)
        {
            case ObjectRestSourceValue source:
                WriteObjectRestSourceExpression(source.Expression, context);
                break;
            case ObjectRestNameValue name:
                _writer.Write(name.Name);
                break;
            case ObjectRestUndefinedValue:
                _writer.Write("void 0");
                break;
            case ObjectRestRawValue raw:
                _writer.Write(raw.Text);
                break;
            case ObjectRestNumberValue number:
                _writer.Write(number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case ObjectRestMemberValue member:
                WriteObjectRestValue(member.Target, ObjectRestValueContext.MemberBase);
                _writer.Write('.');
                _writer.Write(member.Name);
                break;
            case ObjectRestElementValue element:
                WriteObjectRestValue(element.Target, ObjectRestValueContext.MemberBase);
                _writer.Write('[');
                if (element.Index is ObjectRestSourceValue { Expression: { } indexExpression })
                {
                    WriteExpression(indexExpression);
                }
                else if (element.Index is ObjectRestRawValue rawIndex)
                {
                    _writer.Write(rawIndex.Text);
                }
                else
                {
                    WriteObjectRestValue(element.Index, ObjectRestValueContext.Expression);
                }

                _writer.Write(']');
                break;
            case ObjectRestDefaultValue defaultValue:
                WriteObjectRestValue(defaultValue.Target, ObjectRestValueContext.Expression);
                _writer.Write(" === void 0 ? ");
                WriteObjectRestSourceExpression(defaultValue.Fallback, ObjectRestValueContext.Expression);
                _writer.Write(" : ");
                WriteObjectRestValue(defaultValue.Target, ObjectRestValueContext.Expression);
                break;
            case ObjectRestHelperValue helper:
                WriteHelperReference(EmitHelperKind.Rest);
                _writer.Write('(');
                WriteObjectRestValue(helper.Target, ObjectRestValueContext.CallArgument);
                _writer.Write(", [");
                for (var index = 0; index < helper.Keys.Count; index++)
                {
                    if (index > 0)
                    {
                        _writer.Write(", ");
                    }

                    switch (helper.Keys[index])
                    {
                        case ObjectRestStaticKey staticKey:
                            _writer.Write(QuoteJavaScriptStringStatic(staticKey.Value));
                            break;
                        case ObjectRestRawStaticKey rawStaticKey:
                            _writer.Write(rawStaticKey.Text);
                            break;
                        case ObjectRestComputedKey computedKey:
                            _writer.Write("typeof ");
                            _writer.Write(computedKey.TempName);
                            _writer.Write(" === \"symbol\" ? ");
                            _writer.Write(computedKey.TempName);
                            _writer.Write(" : ");
                            _writer.Write(computedKey.TempName);
                            _writer.Write(" + \"\"");
                            break;
                    }
                }

                _writer.Write("])");
                break;
            case ObjectRestSliceValue slice:
                WriteObjectRestValue(slice.Target, ObjectRestValueContext.MemberBase);
                _writer.Write(".slice(");
                _writer.Write(slice.StartIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _writer.Write(')');
                break;
            case ObjectRestTempAssignmentValue tempAssignment:
                _writer.Write(tempAssignment.Name);
                _writer.Write(" = ");
                WriteObjectRestValue(tempAssignment.Value, ObjectRestValueContext.AssignmentInitializer);
                break;
            case ObjectRestSequenceValue sequence:
                _writer.Write('(');
                for (var index = 0; index < sequence.Items.Count; index++)
                {
                    if (index > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteObjectRestValue(sequence.Items[index], ObjectRestValueContext.Expression);
                }

                _writer.Write(')');
                break;
        }
    }

    private void WriteObjectRestSourceExpression(ExpressionSyntax expression, ObjectRestValueContext context)
    {
        var wrap = context switch
        {
            ObjectRestValueContext.MemberBase => !IsHighPrecedenceObjectRestExpression(expression),
            ObjectRestValueContext.AssignmentInitializer or ObjectRestValueContext.CallArgument =>
                expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken },
            _ => false,
        };
        if (wrap)
        {
            _writer.Write('(');
        }

        WriteExpression(expression);
        if (wrap)
        {
            _writer.Write(')');
        }
    }

    private static bool IsHighPrecedenceObjectRestExpression(ExpressionSyntax expression) => expression is
        IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax or
        PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax or NewExpressionSyntax or
        ParenthesizedExpressionSyntax or ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax or
        TemplateExpressionSyntax or TaggedTemplateExpressionSyntax;

    private void EmitObjectRestParameterPrologues(ObjectRestParameterPlan? plan, bool singleLine = false)
    {
        if (plan is null)
        {
            return;
        }

        foreach (var action in plan.Actions)
        {
            var parameter = action.Parameter;
            switch (action.Kind)
            {
                case ObjectRestParameterActionKind.FirstRestPattern:
                {
                    var temp = GetObjectRestParameterTemp(parameter);
                    var flattener = new ObjectRestBindingFlattener(
                        this,
                        CurrentObjectRestScope(),
                        ObjectRestFlattenLevel.ObjectRest);
                    var declarations = flattener.FlattenBindingInitializer(
                        parameter.Name,
                        initializer: null,
                        rval: new ObjectRestNameValue(temp),
                        skipInitializer: true,
                        variableDeclarationMode: false);
                    EmitObjectRestVarPrologue(declarations, singleLine);
                    break;
                }
                case ObjectRestParameterActionKind.FollowingPattern:
                {
                    var temp = GetObjectRestParameterTemp(parameter);
                    var flattener = new ObjectRestBindingFlattener(
                        this,
                        CurrentObjectRestScope(),
                        ObjectRestFlattenLevel.All);
                    var declarations = flattener.FlattenBindingInitializer(
                        parameter.Name,
                        parameter.Initializer,
                        rval: new ObjectRestNameValue(temp),
                        skipInitializer: false,
                        variableDeclarationMode: false);
                    EmitObjectRestVarPrologue(declarations, singleLine);
                    break;
                }
                case ObjectRestParameterActionKind.FollowingSimpleDefault:
                {
                    var name = (IdentifierNameSyntax)parameter.Name;
                    _writer.Write("if (");
                    WriteIdentifier(name);
                    _writer.Write(" === void 0) { ");
                    WriteIdentifier(name);
                    _writer.Write(" = ");
                    WriteExpression(parameter.Initializer!);
                    if (singleLine)
                    {
                        _writer.Write("; } ");
                    }
                    else
                    {
                        _writer.WriteLine("; }");
                    }

                    break;
                }
            }
        }
    }

    private void EmitObjectRestVarPrologue(
        IReadOnlyList<ObjectRestBindingDeclaration> declarations,
        bool singleLine = false)
    {
        if (declarations.Count == 0)
        {
            return;
        }

        _writer.Write("var ");
        WriteObjectRestBindingDeclarationsInline(declarations);
        if (singleLine)
        {
            _writer.Write("; ");
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void WriteObjectRestBindingDeclarationsInline(IReadOnlyList<ObjectRestBindingDeclaration> declarations)
    {
        for (var index = 0; index < declarations.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            WriteObjectRestBindingDeclaration(declarations[index]);
        }
    }

    private bool TryEmitObjectRestForOf(ForOfStatementSyntax statement)
    {
        if (!_objectRestTransformActive ||
            statement.InitializerDeclaration is not { Declarations.Count: 1 } declarationList)
        {
            return false;
        }

        var declaration = declarationList.Declarations[0];
        if (declaration.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax) ||
            !NameContainsObjectRest(declaration.Name))
        {
            return false;
        }

        var temp = AllocateObjectRestTempName();
        var flattener = new ObjectRestBindingFlattener(
            this,
            CurrentObjectRestScope(),
            ObjectRestFlattenLevel.ObjectRest);
        var prologue = flattener.FlattenBindingInitializer(
            declaration.Name,
            initializer: null,
            rval: new ObjectRestNameValue(temp),
            skipInitializer: true,
            variableDeclarationMode: false);

        _writer.Write("for");
        if (statement.IsAwait)
        {
            _writer.Write(" await");
        }

        _writer.Write(" (let ");
        _writer.Write(temp);
        _writer.Write(" of ");
        WriteExpression(statement.Expression);
        _writer.Write(") ");
        EmitObjectRestForOfBody(statement.Statement, declarationList.DeclarationKind, prologue, declaration.Name);
        return true;
    }

    private void EmitObjectRestForOfBody(
        StatementSyntax body,
        SyntaxKind declarationKind,
        IReadOnlyList<ObjectRestBindingDeclaration> prologue,
        NameSyntax bindingName)
    {
        if (body is BlockSyntax block)
        {
            EnterNode(block);
            MapSourcePosition(block.Span.Start);
        }

        _writer.WriteLine("{");
        _writer.Indent();
        var names = new HashSet<string>(EnumerateBindingNames(bindingName), StringComparer.Ordinal);
        if (body is BlockSyntax blockForNames)
        {
            foreach (var name in GetBlockScopedNames(blockForNames.Statements))
            {
                names.Add(name);
            }
        }

        PushNamespaceShadowScope(names);
        PushCjsShadowScope(names);
        _blockScopedStatementDepth++;
        try
        {
            _writer.Write(declarationKind.GetText());
            _writer.Write(' ');
            WriteObjectRestBindingDeclarationsInline(prologue);
            _writer.WriteLine(";");
            if (body is BlockSyntax bodyBlock)
            {
                EmitStatementList(bodyBlock.Statements, isTopLevel: false);
                if (bodyBlock.Statements.Count == 0)
                {
                    EmitBlockComments(bodyBlock);
                }
                else
                {
                    EmitCommentsInRange(bodyBlock.Source, bodyBlock.Statements[^1].Span.End, FindCloseBracePosition(bodyBlock));
                }
            }
            else
            {
                WriteLeadingLineComments(body);
                EmitStatement(body);
                WriteTrailingLineComment(body);
            }
        }
        finally
        {
            _blockScopedStatementDepth--;
            PopCjsShadowScope();
            PopNamespaceShadowScope();
        }

        _writer.Unindent();
        if (body is BlockSyntax blockForClose)
        {
            WriteCloseBraceToken(blockForClose);
            ExitNode(blockForClose);
        }
        else
        {
            _writer.Write('}');
        }

        _writer.WriteLine();
    }

    private bool TryEmitObjectRestCatchClause(CatchClauseSyntax catchClause)
    {
        if (!_objectRestTransformActive ||
            catchClause.VariableDeclaration is not { } variable ||
            variable.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax) ||
            !NameContainsObjectRest(variable.Name))
        {
            return false;
        }

        var temp = AllocateObjectRestTempName();
        var flattener = new ObjectRestBindingFlattener(
            this,
            CurrentObjectRestScope(),
            ObjectRestFlattenLevel.ObjectRest);
        var prologue = flattener.FlattenBindingInitializer(
            variable.Name,
            initializer: null,
            rval: new ObjectRestNameValue(temp),
            skipInitializer: true,
            variableDeclarationMode: false);

        EnterNode(catchClause);
        _writer.Write("catch (");
        _writer.Write(temp);
        _writer.Write(") ");
        EmitObjectRestBlockWithPrologue(catchClause.Block, prologue);
        return true;
    }

    private void EmitObjectRestBlockWithPrologue(
        BlockSyntax block,
        IReadOnlyList<ObjectRestBindingDeclaration> prologue)
    {
        EnterNode(block);
        MapSourcePosition(block.Span.Start);
        _writer.Write('{');
        MapSourcePosition(block.Span.Start + 1);
        _writer.WriteLine();
        _writer.Indent();
        PushNamespaceShadowScope(GetBlockScopedNames(block.Statements));
        PushCjsShadowScope(GetBlockScopedNames(block.Statements));
        _blockScopedStatementDepth++;
        try
        {
            EmitObjectRestVarPrologue(prologue);
            EmitStatementList(block.Statements, isTopLevel: false);
            if (block.Statements.Count == 0)
            {
                EmitBlockComments(block);
            }
            else
            {
                EmitCommentsInRange(block.Source, block.Statements[^1].Span.End, FindCloseBracePosition(block));
            }
        }
        finally
        {
            _blockScopedStatementDepth--;
            PopCjsShadowScope();
            PopNamespaceShadowScope();
        }

        _writer.Unindent();
        WriteCloseBraceToken(block);
        ExitNode(block);
        _writer.WriteLine();
    }
}
