using System.Globalization;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private enum CheckerEnumValueKind
    {
        Unknown,
        Number,
        String,
    }

    private readonly record struct CheckerEnumValue(
        CheckerEnumValueKind Kind,
        double Number,
        string Text,
        bool ResolvedOtherFiles = false,
        bool IsSyntacticallyString = false)
    {
        public static CheckerEnumValue Unknown => new(CheckerEnumValueKind.Unknown, 0, string.Empty);

        public static CheckerEnumValue FromNumber(double value, bool resolvedOtherFiles = false) =>
            new(CheckerEnumValueKind.Number, value, string.Empty, resolvedOtherFiles);

        public static CheckerEnumValue FromString(
            string value,
            bool resolvedOtherFiles = false,
            bool isSyntacticallyString = true) =>
            new(CheckerEnumValueKind.String, 0, value, resolvedOtherFiles, isSyntacticallyString);

        public bool IsKnown => Kind != CheckerEnumValueKind.Unknown;

        public bool IsNumber => Kind == CheckerEnumValueKind.Number;

        public bool IsString => Kind == CheckerEnumValueKind.String;
    }

    private sealed class EnumEvaluationGroup(IReadOnlyList<EnumDeclarationSyntax> declarations)
    {
        public IReadOnlyList<EnumDeclarationSyntax> Declarations { get; } = declarations;

        public Dictionary<EnumDeclarationSyntax, Dictionary<string, CheckerEnumValue>> Values { get; } =
            new(SyntaxIdentityComparer<EnumDeclarationSyntax>.Instance);

        public HashSet<EnumDeclarationSyntax> Computing { get; } = new(SyntaxIdentityComparer<EnumDeclarationSyntax>.Instance);

        public Dictionary<string, EnumDeclarationSyntax> MembersByName { get; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<EnumDeclarationSyntax, EnumEvaluationGroup> _enumEvaluationGroups =
        new(SyntaxIdentityComparer<EnumDeclarationSyntax>.Instance);
    private readonly HashSet<ValueSymbol> _evaluatingEnumConstantVariables =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<EnumSymbol> _checkedMergedEnumSymbols = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<EnumDeclarationSyntax, EnumSymbol> _localEnumSymbols =
        new(SyntaxIdentityComparer<EnumDeclarationSyntax>.Instance);

    private void RegisterBlockEnumDeclaration(
        EnumDeclarationSyntax declaration,
        Dictionary<string, ValueSymbol> valueScope,
        Dictionary<string, TypeSymbol> typeScope,
        bool reportConflicts,
        bool recordEnumSymbols)
    {
        var name = declaration.Name.Value;
        var incomingEnum = new EnumSymbol(declaration);
        var registeredEnum = incomingEnum;
        var registerValue = true;

        if (typeScope.TryGetValue(name, out var existingType))
        {
            if (existingType is EnumSymbol existingEnum)
            {
                if (SymbolFlagsAdapter.CanMerge(existingEnum, incomingEnum))
                {
                    existingEnum.AddMergedDeclaration(declaration);
                    registeredEnum = existingEnum;
                }
                else
                {
                    if (reportConflicts)
                    {
                        NamespaceTypeConflictReporter.ReportConflict(
                            _diagnostics,
                            _sourceFile.Source,
                            existingEnum,
                            incomingEnum,
                            declaration.Name.Span,
                            2567);
                    }

                    registerValue = false;
                }
            }
            else
            {
                if (reportConflicts)
                {
                    NamespaceTypeConflictReporter.ReportConflict(
                        _diagnostics,
                        _sourceFile.Source,
                        existingType,
                        incomingEnum,
                        declaration.Name.Span,
                        2567);
                }

                registerValue = false;
            }
        }
        else
        {
            typeScope[name] = incomingEnum;
        }

        if (recordEnumSymbols)
        {
            _localEnumSymbols[declaration] = registeredEnum;
        }

        if (!registerValue)
        {
            return;
        }

        var incomingValue = new ValueSymbol(name, declaration.Name.Span)
        {
            Modifiers = declaration.Modifiers,
            EnumDeclaration = declaration,
            DeclarationTypeSymbol = registeredEnum,
        };

        if (valueScope.TryGetValue(name, out var existingValue))
        {
            var merge = NamespaceValueMerger.Merge(
                existingValue,
                incomingValue,
                declaration.Name.Span,
                ValueSymbol.IsNamespaceValueSymbol(existingValue),
                ValueSymbol.IsNamespaceValueSymbol(incomingValue));
            if (merge.IsConflict && reportConflicts)
            {
                NamespaceValueMerger.ReportConflict(
                    _diagnostics,
                    _sourceFile.Source,
                    existingValue,
                    incomingValue,
                    declaration.Name.Span,
                    merge.ConflictCode);
            }

            if (merge.ReplaceExisting)
            {
                valueScope[name] = incomingValue;
            }
        }
        else
        {
            valueScope[name] = incomingValue;
        }
    }

    private static bool HasEnumMember(EnumSymbol symbol, string memberName)
    {
        foreach (var declaration in symbol.AllDeclarations)
        {
            foreach (var member in declaration.Members)
            {
                if (string.Equals(GetEnumMemberName(member.Name), memberName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static TsType GetEnumInitializerDiagnosticType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case LiteralType literal:
                return literal.BaseType;
            case UnionType union when union.Types.Any(static member => member is LiteralType):
                return CreateCollapsedUnion(
                    union.Types.Select(static member =>
                        member is LiteralType literal ? literal.BaseType : member).ToArray());
            default:
                return WidenType(type);
        }
    }

    private static bool IsLocalEnumValueSymbol(ValueSymbol symbol) =>
        symbol.EnumDeclaration is not null ||
        symbol.EnumDeclarations.Count > 0 ||
        symbol.DeclarationTypeSymbol is EnumSymbol;

    private void CheckEnumDeclaration(EnumDeclarationSyntax declaration, EnumSymbol? symbol)
    {
        var declarations = symbol?.AllDeclarations
            .Where(item => ReferenceEquals(item.Source, _sourceFile.Source))
            .ToArray() ?? [declaration];
        if (declarations.Length == 0)
        {
            declarations = [declaration];
        }

        if (!_enumEvaluationGroups.TryGetValue(declaration, out var group))
        {
            group = new EnumEvaluationGroup(declarations);
            foreach (var item in declarations)
            {
                _enumEvaluationGroups[item] = group;
                foreach (var member in item.Members)
                {
                    group.MembersByName.TryAdd(GetEnumMemberName(member.Name), item);
                }
            }
        }

        if (symbol is not null)
        {
            CheckMergedEnumDeclarations(symbol, group);
        }

        // Mirrors computeConstantEnumMemberValue in the pinned typescript-go checker:
        // const enum members reject non-finite/NaN values, while computed members of
        // other enums require a numeric initializer type.
        var values = EnsureEnumDeclarationValues(group, declaration);
        var isConst = (declaration.Modifiers & SyntaxModifiers.Const) != 0;
        var isAmbient = (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
        var isolatedModules = Options?.EffectiveIsolatedModules == true;
        var previousExplicitNeedsInitializer = false;
        foreach (var member in declaration.Members)
        {
            var memberName = GetEnumMemberName(member.Name);
            if (member.Initializer is not { } initializer)
            {
                if (!isAmbient && isolatedModules && previousExplicitNeedsInitializer)
                {
                    Report(member.Name.Span, 18056, DiagnosticMessages.Format(18056));
                }

                previousExplicitNeedsInitializer = false;
                if (!isAmbient &&
                    values.TryGetValue(memberName, out var uninitializedValue) &&
                    !uninitializedValue.IsKnown)
                {
                    Report(member.Name.Span, 1061, DiagnosticMessages.Format(1061));
                }

                continue;
            }

            if (values.TryGetValue(memberName, out var value) && value.IsKnown)
            {
                ReportSimplifiableEnumShift(initializer, group);
                if (isolatedModules && value.IsString && !value.IsSyntacticallyString)
                {
                    Report(
                        initializer.Span,
                        18055,
                        DiagnosticMessages.Format(18055, declaration.Name.Value + "." + memberName));
                }

                previousExplicitNeedsInitializer =
                    !value.IsNumber || value.ResolvedOtherFiles;
                if (isConst && value.IsNumber)
                {
                    if (double.IsNaN(value.Number))
                    {
                        Report(initializer.Span, 2478, DiagnosticMessages.Format(2478));
                    }
                    else if (double.IsInfinity(value.Number))
                    {
                        Report(initializer.Span, 2477, DiagnosticMessages.Format(2477));
                    }
                }

                continue;
            }

            previousExplicitNeedsInitializer = true;

            if (isConst)
            {
                Report(initializer.Span, 2474, DiagnosticMessages.Format(2474));
                _ = CheckEnumMemberInitializerExpression(group, symbol, initializer);
                continue;
            }

            if (isAmbient)
            {
                Report(initializer.Span, 1066, DiagnosticMessages.Format(1066));
                _ = CheckEnumMemberInitializerExpression(group, symbol, initializer);
                continue;
            }

            var initializerType = CheckEnumMemberInitializerExpression(group, symbol, initializer);

            if (!TypeRelations.TryCheckAssignable(initializerType, PrimitiveType.Number, out var failure))
            {
                var displayedInitializerType = GetEnumInitializerDiagnosticType(initializerType);
                var message = DiagnosticMessages.Format(
                    18033,
                    displayedInitializerType.DisplayName,
                    PrimitiveType.Number.DisplayName);
                if (failure.Chain.Count > 0)
                {
                    message += "\n" + string.Join("\n", failure.Chain);
                }

                Report(initializer.Span, 18033, message);
            }
        }
    }

    private TsType CheckEnumMemberInitializerExpression(
        EnumEvaluationGroup group,
        EnumSymbol? symbol,
        ExpressionSyntax initializer)
    {
        var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
        _localScopes.Push(CreateEnumMemberScope(group, symbol));
        _inEnumMemberInitializerContext = true;
        try
        {
            var type = CheckExpression(initializer);
            ReportSimplifiableEnumShift(initializer, group);
            return type;
        }
        finally
        {
            _inEnumMemberInitializerContext = previousEnumMemberInitializerContext;
            _localScopes.Pop();
        }
    }

    private void CheckMergedEnumDeclarations(EnumSymbol symbol, EnumEvaluationGroup group)
    {
        // Each enum declaration restarts automatic numbering, so only one declaration in a
        // merged enum may omit an initializer for its first element.
        if (!_checkedMergedEnumSymbols.Add(symbol) || group.Declarations.Count <= 1)
        {
            return;
        }

        var seenMissingInitializer = false;
        foreach (var declaration in group.Declarations)
        {
            if (declaration.Members.Count == 0 || declaration.Members[0].Initializer is not null)
            {
                continue;
            }

            if (seenMissingInitializer)
            {
                Report(declaration.Members[0].Name.Span, 2432, DiagnosticMessages.Format(2432));
            }
            else
            {
                seenMissingInitializer = true;
            }
        }
    }

    private Dictionary<string, CheckerEnumValue> EnsureEnumDeclarationValues(
        EnumEvaluationGroup group,
        EnumDeclarationSyntax declaration)
    {
        if (group.Values.TryGetValue(declaration, out var cached))
        {
            return cached;
        }

        var values = new Dictionary<string, CheckerEnumValue>(StringComparer.Ordinal);
        group.Values[declaration] = values;
        if (!group.Computing.Add(declaration))
        {
            return values;
        }

        try
        {
            var isConst = (declaration.Modifiers & SyntaxModifiers.Const) != 0;
            var isAmbient = (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
            double? autoValue = 0;
            foreach (var member in declaration.Members)
            {
                var memberName = GetEnumMemberName(member.Name);
                CheckerEnumValue value;
                if (member.Initializer is { } initializer)
                {
                    value = TryEvaluateEnumConstant(initializer, group, out var evaluated)
                        ? evaluated
                        : CheckerEnumValue.Unknown;
                }
                else if (isAmbient && !isConst)
                {
                    value = CheckerEnumValue.Unknown;
                }
                else if (autoValue is { } next)
                {
                    value = CheckerEnumValue.FromNumber(next);
                }
                else
                {
                    value = CheckerEnumValue.Unknown;
                }

                values[memberName] = value;
                autoValue = value.IsNumber ? value.Number + 1 : null;
            }
        }
        finally
        {
            group.Computing.Remove(declaration);
        }

        return values;
    }

    private static Dictionary<string, ValueSymbol> CreateEnumMemberScope(
        EnumEvaluationGroup group,
        EnumSymbol? symbol)
    {
        var scope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        var memberType = symbol?.Type ?? PrimitiveType.Number;
        foreach (var name in group.MembersByName.Keys)
        {
            scope.TryAdd(name, new ValueSymbol(name, default)
            {
                Type = memberType,
                IsTypeResolved = true,
            });
        }

        return scope;
    }

    private bool TryEvaluateEnumConstant(
        ExpressionSyntax expression,
        EnumEvaluationGroup group,
        out CheckerEnumValue value)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryEvaluateEnumConstant(parenthesized.Expression, group, out value);
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.NumericLiteralExpression:
                if (TryParseEnumNumber(literal.Text, out var number))
                {
                    value = CheckerEnumValue.FromNumber(number);
                    return true;
                }

                break;
            case LiteralExpressionSyntax literal when literal.Kind is SyntaxKind.StringLiteralExpression or
                                                          SyntaxKind.NoSubstitutionTemplateLiteral:
                value = CheckerEnumValue.FromString(literal.CookedValue, isSyntacticallyString: true);
                return true;
            case TemplateExpressionSyntax template:
                if (TryEvaluateEnumTemplate(template, group, out var templateText))
                {
                    value = CheckerEnumValue.FromString(templateText, isSyntacticallyString: true);
                    return true;
                }

                break;
            case IdentifierExpressionSyntax identifier:
                if (group.MembersByName.TryGetValue(identifier.Value, out var declaringEnum))
                {
                    var memberValues = EnsureEnumDeclarationValues(group, declaringEnum);
                    if (memberValues.TryGetValue(identifier.Value, out var memberValue) && memberValue.IsKnown)
                    {
                        value = memberValue;
                        return true;
                    }

                    break;
                }

                if (TryLookupValueIncludingGlobals(identifier.Value, out var constantVariable) &&
                    TryEvaluateEnumConstantVariable(
                        constantVariable,
                        identifier,
                        group,
                        out value))
                {
                    return true;
                }

                if (IsUnshadowedGlobalNumberConstant(identifier.Value))
                {
                    value = CheckerEnumValue.FromNumber(identifier.Value == "NaN" ? double.NaN : double.PositiveInfinity);
                    return true;
                }

                break;
            case PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax:
                if (TryEvaluateTemplateEnumMember(expression, out value) ||
                    TryEvaluateEnumNamespaceMember(expression, group, out value))
                {
                    return true;
                }

                break;
            case PrefixUnaryExpressionSyntax prefix when TryEvaluateEnumConstant(prefix.Operand, group, out var operand) &&
                                                          operand.IsNumber:
                switch (prefix.OperatorToken)
                {
                    case SyntaxKind.PlusToken:
                        value = operand;
                        return true;
                    case SyntaxKind.MinusToken:
                        value = CheckerEnumValue.FromNumber(-operand.Number, operand.ResolvedOtherFiles);
                        return true;
                    case SyntaxKind.TildeToken:
                        value = CheckerEnumValue.FromNumber(~ToEnumInt32(operand.Number), operand.ResolvedOtherFiles);
                        return true;
                }

                break;
            case BinaryExpressionSyntax binary:
                if (TryEvaluateEnumBinary(binary, group, out value))
                {
                    return true;
                }

                break;
        }

        value = CheckerEnumValue.Unknown;
        return false;
    }

    private bool TryEvaluateEnumConstantVariable(
        ValueSymbol symbol,
        ExpressionSyntax reference,
        EnumEvaluationGroup group,
        out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        if (symbol is ImportedValueSymbol imported)
        {
            if (imported.Target is null)
            {
                return false;
            }

            var resolution = imported.Target.ResolveExportCore(
                imported.ExportName,
                new HashSet<ExportLookupKey>());
            if (resolution.Status != ExportLookupStatus.Found ||
                resolution.Binding?.ValueSymbol is not { } targetSymbol)
            {
                return false;
            }

            return TryEvaluateEnumConstantVariable(targetSymbol, reference, group, out value);
        }

        if (!symbol.IsConst ||
            symbol.VariableDeclaration is not
            {
                Type: null,
                Initializer: { } constantInitializer,
            } constantDeclaration ||
            (ReferenceEquals(constantDeclaration.Source, reference.Source) &&
             constantDeclaration.Span.Start >= reference.Span.Start) ||
            !_evaluatingEnumConstantVariables.Add(symbol))
        {
            return false;
        }

        try
        {
            if (!TryEvaluateEnumConstant(constantInitializer, group, out value))
            {
                return false;
            }

            var crossesFiles = !string.Equals(
                constantDeclaration.Source.FilePath,
                reference.Source.FilePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (crossesFiles)
            {
                value = value with
                {
                    ResolvedOtherFiles = true,
                    IsSyntacticallyString = false,
                };
            }

            return true;
        }
        finally
        {
            _evaluatingEnumConstantVariables.Remove(symbol);
        }
    }

    private bool TryEvaluateEnumNamespaceMember(
        ExpressionSyntax expression,
        EnumEvaluationGroup group,
        out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        string memberName;
        ExpressionSyntax receiver;
        switch (expression)
        {
            case PropertyAccessExpressionSyntax property:
                memberName = property.Name.Value;
                receiver = UnwrapParentheses(property.Expression);
                break;
            case ElementAccessExpressionSyntax element when
                UnwrapParentheses(element.ArgumentExpression) is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } argument:
                memberName = argument.CookedValue;
                receiver = UnwrapParentheses(element.Expression);
                break;
            default:
                return false;
        }

        if (receiver is not IdentifierExpressionSyntax identifier ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var namespaceSymbol) ||
            TypeRelations.Materialize(namespaceSymbol.Type) is not ModuleNamespaceType
            {
                Target: { } targetBinder,
            })
        {
            return false;
        }

        var resolution = targetBinder.ResolveExportCore(
            memberName,
            new HashSet<ExportLookupKey>());
        if (resolution.Status != ExportLookupStatus.Found ||
            resolution.Binding?.ValueSymbol is not { } targetSymbol)
        {
            return false;
        }

        return TryEvaluateEnumConstantVariable(targetSymbol, expression, group, out value);
    }

    private bool TryEvaluateEnumBinary(
        BinaryExpressionSyntax binary,
        EnumEvaluationGroup group,
        out CheckerEnumValue value)
    {
        if (!TryEvaluateEnumConstant(binary.Left, group, out var left) ||
            !TryEvaluateEnumConstant(binary.Right, group, out var right) ||
            !left.IsKnown ||
            !right.IsKnown)
        {
            value = CheckerEnumValue.Unknown;
            return false;
        }

        if (binary.OperatorToken == SyntaxKind.PlusToken && (left.IsString || right.IsString))
        {
            var leftText = left.IsString ? left.Text : FormatEnumNumber(left.Number);
            var rightText = right.IsString ? right.Text : FormatEnumNumber(right.Number);
            value = CheckerEnumValue.FromString(
                leftText + rightText,
                left.ResolvedOtherFiles || right.ResolvedOtherFiles,
                isSyntacticallyString: false);
            return true;
        }

        if (!left.IsNumber || !right.IsNumber)
        {
            value = CheckerEnumValue.Unknown;
            return false;
        }

        var leftNumber = left.Number;
        var rightNumber = right.Number;
        double result;
        switch (binary.OperatorToken)
        {
            case SyntaxKind.PlusToken:
                result = leftNumber + rightNumber;
                break;
            case SyntaxKind.MinusToken:
                result = leftNumber - rightNumber;
                break;
            case SyntaxKind.AsteriskToken:
                result = leftNumber * rightNumber;
                break;
            case SyntaxKind.AsteriskAsteriskToken:
                result = TemplateLiteralFormatting.Exponentiate(leftNumber, rightNumber);
                break;
            case SyntaxKind.SlashToken:
                result = leftNumber / rightNumber;
                break;
            case SyntaxKind.PercentToken:
                result = leftNumber % rightNumber;
                break;
            case SyntaxKind.LessThanLessThanToken:
                result = ToEnumInt32(leftNumber) << (int)(ToEnumUInt32(rightNumber) & 31);
                break;
            case SyntaxKind.GreaterThanGreaterThanToken:
                result = ToEnumInt32(leftNumber) >> (int)(ToEnumUInt32(rightNumber) & 31);
                break;
            case SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                result = (uint)ToEnumInt32(leftNumber) >> (int)(ToEnumUInt32(rightNumber) & 31);
                break;
            case SyntaxKind.AmpersandToken:
                result = ToEnumInt32(leftNumber) & ToEnumInt32(rightNumber);
                break;
            case SyntaxKind.BarToken:
                result = ToEnumInt32(leftNumber) | ToEnumInt32(rightNumber);
                break;
            case SyntaxKind.CaretToken:
                result = ToEnumInt32(leftNumber) ^ ToEnumInt32(rightNumber);
                break;
            default:
                value = CheckerEnumValue.Unknown;
                return false;
        }

        value = CheckerEnumValue.FromNumber(result, left.ResolvedOtherFiles || right.ResolvedOtherFiles);
        return true;
    }

    private bool TryEvaluateEnumTemplate(
        TemplateExpressionSyntax template,
        EnumEvaluationGroup group,
        out string value)
    {
        var builder = new StringBuilder();
        builder.Append(DecodeEnumTemplateSegment(template.Head.RawText));
        foreach (var span in template.Spans)
        {
            if (!TryEvaluateEnumConstant(span.Expression, group, out var substitution) || !substitution.IsKnown)
            {
                value = string.Empty;
                return false;
            }

            builder.Append(substitution.IsString ? substitution.Text : FormatEnumNumber(substitution.Number));
            builder.Append(DecodeEnumTemplateSegment(span.Literal.RawText));
        }

        value = builder.ToString();
        return true;
    }

    private bool IsUnshadowedGlobalNumberConstant(string name)
    {
        if (name is not ("Infinity" or "NaN"))
        {
            return false;
        }

        if (TryLookupLocalValue(name, out _) || _values.ContainsKey(name))
        {
            return false;
        }

        return _linkContext is null || !TryLookupProgramGlobalValue(name, out _);
    }

    private static string GetEnumMemberName(NameSyntax name)
    {
        if (name is LiteralNameSyntax && name.Kind == SyntaxKind.StringLiteral)
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(name.Source.Slice(name.Span));
            return decoded.IsValid ? decoded.Value : Unquote(name.Value);
        }

        return name.Value;
    }

    private static bool TryParseEnumNumber(string raw, out double value)
    {
        return TemplateLiteralFormatting.TryParseNumberLiteral(raw, out value);
    }

    private static string DecodeEnumTemplateSegment(string raw)
    {
        if (raw.Length == 0 || (raw.IndexOf('\\') < 0 && raw.IndexOf('\r') < 0))
        {
            return raw;
        }

        var wrapped = Encoding.UTF8.GetBytes("`" + raw + "`");
        var decoded = JsStringLiteralDecoder.DecodeTemplate(wrapped);
        return decoded.IsValid ? decoded.Value : raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    private static string FormatEnumNumber(double value) =>
        TemplateLiteralFormatting.FormatJsNumber(value);

    private void ReportSimplifiableEnumShift(ExpressionSyntax initializer, EnumEvaluationGroup group)
    {
        var shift = UnwrapParentheses(initializer);
        if (shift is not BinaryExpressionSyntax binary ||
            binary.OperatorToken is not (
                SyntaxKind.LessThanLessThanToken or
                SyntaxKind.GreaterThanGreaterThanToken or
                SyntaxKind.GreaterThanGreaterThanGreaterThanToken) ||
            !TryEvaluateEnumConstant(binary.Right, group, out var right) ||
            !right.IsNumber ||
            !(Math.Abs(right.Number) >= 32))
        {
            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkBinaryLikeExpression elevates TS6807 when an integer shift appears
        // directly as an enum member initializer and the evaluated right operand has
        // magnitude at least 32.
        var effectiveCount = right.Number % 32;
        var operatorText = binary.OperatorToken switch
        {
            SyntaxKind.LessThanLessThanToken => "<<",
            SyntaxKind.GreaterThanGreaterThanToken => ">>",
            _ => ">>>",
        };
        var leftText = binary.Left.Source.ToString(binary.Left.Span);
        Report(
            binary.Span,
            6807,
            DiagnosticMessages.Format(6807, leftText, operatorText, FormatEnumNumber(effectiveCount)));
    }

    private static int ToEnumInt32(double value)
    {
        if (!double.IsFinite(value) || value == 0)
        {
            return 0;
        }

        var truncated = Math.Truncate(value);
        var modulo = truncated % 4294967296.0;
        if (modulo < 0)
        {
            modulo += 4294967296.0;
        }

        return unchecked((int)(uint)modulo);
    }

    private static uint ToEnumUInt32(double value) => unchecked((uint)ToEnumInt32(value));
}
