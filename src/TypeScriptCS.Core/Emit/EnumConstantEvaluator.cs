using System.Globalization;
using System.Text;
using TypeScriptCS.Semantic;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

internal enum EnumConstantValueKind
{
    Unknown,
    Number,
    String,
}

internal readonly record struct EnumConstantValue(EnumConstantValueKind Kind, double Number, string Text)
{
    public static EnumConstantValue Unknown => new(EnumConstantValueKind.Unknown, 0, string.Empty);

    public static EnumConstantValue FromNumber(double value) => new(EnumConstantValueKind.Number, value, string.Empty);

    public static EnumConstantValue FromString(string value) => new(EnumConstantValueKind.String, 0, value);

    public bool IsKnown => Kind != EnumConstantValueKind.Unknown;

    public bool IsString => Kind == EnumConstantValueKind.String;

    public string ToLiteral() => Kind switch
    {
        EnumConstantValueKind.Number => EnumConstantEvaluator.FormatNumber(Number),
        EnumConstantValueKind.String => EnumConstantEvaluator.QuoteString(Text),
        _ => string.Empty,
    };
}

internal static class EnumConstantEvaluator
{
    public static bool TryEvaluate(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, EnumConstantValue> previousMembers,
        out EnumConstantValue value,
        string? currentEnumName = null,
        Func<string, ExpressionSyntax?>? resolveConstInitializer = null,
        HashSet<string>? activeConstNames = null,
        Func<string, EnumConstantValue?>? resolveQualifiedConstant = null,
        IReadOnlySet<string>? enumRootPaths = null)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryEvaluate(
                    parenthesized.Expression,
                    previousMembers,
                    out value,
                    currentEnumName,
                    resolveConstInitializer,
                    activeConstNames,
                    resolveQualifiedConstant,
                    enumRootPaths);
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.NumericLiteralExpression:
                if (TryParseNumber(literal.Source.ToString(literal.Span), out var number))
                {
                    value = EnumConstantValue.FromNumber(number);
                    return true;
                }

                break;
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.StringLiteralExpression ||
                                                      literal.Kind == SyntaxKind.NoSubstitutionTemplateLiteral:
                value = EnumConstantValue.FromString(literal.CookedValue);
                return true;
            case TemplateExpressionSyntax template:
                if (TryEvaluateTemplate(
                        template,
                        previousMembers,
                        out var templateValue,
                        currentEnumName,
                        resolveConstInitializer,
                        activeConstNames,
                        resolveQualifiedConstant,
                        enumRootPaths))
                {
                    value = EnumConstantValue.FromString(templateValue);
                    return true;
                }

                break;
            case PropertyAccessExpressionSyntax
            {
                Expression: IdentifierExpressionSyntax { Value: var ownerName },
                Name: IdentifierNameSyntax { Value: var memberName },
            } when currentEnumName is not null &&
                     ownerName == currentEnumName &&
                     previousMembers.TryGetValue(memberName, out var qualifiedMember) &&
                     qualifiedMember.IsKnown:
                value = qualifiedMember;
                return true;
            case PropertyAccessExpressionSyntax { IsOptional: false } access:
                if (TryGetEntityNamePath(access, out var qualifiedPath) &&
                    resolveQualifiedConstant?.Invoke(qualifiedPath) is { IsKnown: true } qualifiedValue)
                {
                    value = qualifiedValue;
                    return true;
                }

                break;
            case ElementAccessExpressionSyntax { IsOptional: false } element when
                element.ArgumentExpression is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } argument &&
                TryGetEntityNamePath(element.Expression, out var enumRootPath) &&
                enumRootPaths?.Contains(enumRootPath) == true:
                if (resolveQualifiedConstant?.Invoke(enumRootPath + "." + argument.CookedValue) is { IsKnown: true } elementValue)
                {
                    value = elementValue;
                    return true;
                }

                break;
            case IdentifierExpressionSyntax identifier:
                if (previousMembers.TryGetValue(identifier.Value, out var memberValue) && memberValue.IsKnown)
                {
                    value = memberValue;
                    return true;
                }

                if (resolveConstInitializer?.Invoke(identifier.Value) is { } constantInitializer)
                {
                    activeConstNames ??= new HashSet<string>(StringComparer.Ordinal);
                    if (activeConstNames.Add(identifier.Value))
                    {
                        try
                        {
                            if (TryEvaluate(
                                    constantInitializer,
                                    previousMembers,
                                    out value,
                                    currentEnumName,
                                    resolveConstInitializer,
                                    activeConstNames,
                                    resolveQualifiedConstant,
                                    enumRootPaths))
                            {
                                return true;
                            }
                        }
                        finally
                        {
                            activeConstNames.Remove(identifier.Value);
                        }
                    }
                }

                if (identifier.Value is "Infinity" or "NaN" &&
                    resolveConstInitializer?.Invoke(identifier.Value) is null)
                {
                    value = EnumConstantValue.FromNumber(
                        identifier.Value == "NaN" ? double.NaN : double.PositiveInfinity);
                    return true;
                }

                break;
            case PrefixUnaryExpressionSyntax prefix:
                if (TryEvaluate(
                        prefix.Operand,
                        previousMembers,
                        out var operand,
                        currentEnumName,
                        resolveConstInitializer,
                        activeConstNames,
                        resolveQualifiedConstant,
                        enumRootPaths) &&
                    operand.Kind == EnumConstantValueKind.Number)
                {
                    switch (prefix.OperatorToken)
                    {
                        case SyntaxKind.PlusToken:
                            value = operand;
                            return true;
                        case SyntaxKind.MinusToken:
                            value = EnumConstantValue.FromNumber(-operand.Number);
                            return true;
                        case SyntaxKind.TildeToken:
                            value = EnumConstantValue.FromNumber(~ToInt32(operand.Number));
                            return true;
                    }
                }

                break;
            case BinaryExpressionSyntax binary:
                if (TryEvaluateBinary(
                        binary,
                        previousMembers,
                        out value,
                        currentEnumName,
                        resolveConstInitializer,
                        activeConstNames,
                        resolveQualifiedConstant,
                        enumRootPaths))
                {
                    return true;
                }

                break;
        }

        value = EnumConstantValue.Unknown;
        return false;
    }

    public static bool IsStringExpression(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, EnumConstantValue> previousMembers,
        string? currentEnumName = null,
        Func<string, ExpressionSyntax?>? resolveConstInitializer = null,
        HashSet<string>? activeConstNames = null,
        Func<string, EnumConstantValue?>? resolveQualifiedConstant = null,
        IReadOnlySet<string>? enumRootPaths = null)
    {
        if (TryEvaluate(
                expression,
                previousMembers,
                out var value,
                currentEnumName,
                resolveConstInitializer,
                activeConstNames,
                resolveQualifiedConstant,
                enumRootPaths) &&
            value.IsKnown)
        {
            return value.IsString;
        }

        return expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => IsStringExpression(
                parenthesized.Expression,
                previousMembers,
                currentEnumName,
                resolveConstInitializer,
                activeConstNames,
                resolveQualifiedConstant,
                enumRootPaths),
            LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral } => true,
            TemplateExpressionSyntax => true,
            IdentifierExpressionSyntax identifier when previousMembers.TryGetValue(identifier.Value, out var member) => member.IsString,
            IdentifierExpressionSyntax identifier when resolveConstInitializer?.Invoke(identifier.Value) is { } constantInitializer =>
                EvaluateConstString(identifier.Value, constantInitializer, resolveQualifiedConstant),
            BinaryExpressionSyntax { OperatorToken: SyntaxKind.PlusToken } binary =>
                IsStringExpression(
                    binary.Left,
                    previousMembers,
                    currentEnumName,
                    resolveConstInitializer,
                    activeConstNames,
                    resolveQualifiedConstant,
                    enumRootPaths) ||
                IsStringExpression(
                    binary.Right,
                    previousMembers,
                    currentEnumName,
                    resolveConstInitializer,
                    activeConstNames,
                    resolveQualifiedConstant,
                    enumRootPaths),
            _ => false,
        };

        bool EvaluateConstString(
            string name,
            ExpressionSyntax initializer,
            Func<string, EnumConstantValue?>? qualifiedResolver)
        {
            activeConstNames ??= new HashSet<string>(StringComparer.Ordinal);
            if (!activeConstNames.Add(name))
            {
                return false;
            }

            try
            {
                return IsStringExpression(
                    initializer,
                    previousMembers,
                    currentEnumName,
                    resolveConstInitializer,
                    activeConstNames,
                    qualifiedResolver,
                    enumRootPaths);
            }
            finally
            {
                activeConstNames.Remove(name);
            }
        }
    }

    public static string FormatNumber(double value) =>
        TemplateLiteralFormatting.FormatJsNumber(value);

    public static string QuoteString(string value) => QuoteCanonicalString(value);

    public static string QuoteCanonicalString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\v': builder.Append("\\v"); break;
                case '\0':
                    if (index + 1 < value.Length && value[index + 1] is >= '0' and <= '9')
                    {
                        builder.Append("\\x00");
                    }
                    else
                    {
                        builder.Append("\\0");
                    }

                    break;
                default:
                    if (character < 0x20 || character > 0x7f)
                    {
                        builder.Append("\\u")
                            .Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static bool TryEvaluateBinary(
        BinaryExpressionSyntax binary,
        IReadOnlyDictionary<string, EnumConstantValue> previousMembers,
        out EnumConstantValue value,
        string? currentEnumName,
        Func<string, ExpressionSyntax?>? resolveConstInitializer,
        HashSet<string>? activeConstNames,
        Func<string, EnumConstantValue?>? resolveQualifiedConstant,
        IReadOnlySet<string>? enumRootPaths)
    {
        if (!TryEvaluate(
                binary.Left,
                previousMembers,
                out var left,
                currentEnumName,
                resolveConstInitializer,
                activeConstNames,
                resolveQualifiedConstant,
                enumRootPaths) ||
            !TryEvaluate(
                binary.Right,
                previousMembers,
                out var right,
                currentEnumName,
                resolveConstInitializer,
                activeConstNames,
                resolveQualifiedConstant,
                enumRootPaths) ||
            !left.IsKnown || !right.IsKnown)
        {
            value = EnumConstantValue.Unknown;
            return false;
        }

        if (binary.OperatorToken == SyntaxKind.PlusToken)
        {
            if (left.IsString || right.IsString)
            {
                var leftText = left.IsString ? left.Text : FormatNumber(left.Number);
                var rightText = right.IsString ? right.Text : FormatNumber(right.Number);
                value = EnumConstantValue.FromString(leftText + rightText);
                return true;
            }
        }

        if (!left.IsString && !right.IsString)
        {
            var leftNumber = left.Number;
            var rightNumber = right.Number;
            double result;
            switch (binary.OperatorToken)
            {
                case SyntaxKind.PlusToken: result = leftNumber + rightNumber; break;
                case SyntaxKind.MinusToken: result = leftNumber - rightNumber; break;
                case SyntaxKind.AsteriskToken: result = leftNumber * rightNumber; break;
                case SyntaxKind.AsteriskAsteriskToken:
                    result = TemplateLiteralFormatting.Exponentiate(leftNumber, rightNumber);
                    break;
                case SyntaxKind.SlashToken: result = leftNumber / rightNumber; break;
                case SyntaxKind.PercentToken: result = leftNumber % rightNumber; break;
                case SyntaxKind.LessThanLessThanToken: result = ToInt32(leftNumber) << (int)(ToUInt32(rightNumber) & 31); break;
                case SyntaxKind.GreaterThanGreaterThanToken: result = ToInt32(leftNumber) >> (int)(ToUInt32(rightNumber) & 31); break;
                case SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                    result = (uint)ToInt32(leftNumber) >> (int)(ToUInt32(rightNumber) & 31);
                    break;
                case SyntaxKind.AmpersandToken: result = ToInt32(leftNumber) & ToInt32(rightNumber); break;
                case SyntaxKind.BarToken: result = ToInt32(leftNumber) | ToInt32(rightNumber); break;
                case SyntaxKind.CaretToken: result = ToInt32(leftNumber) ^ ToInt32(rightNumber); break;
                default:
                    value = EnumConstantValue.Unknown;
                    return false;
            }

            value = EnumConstantValue.FromNumber(result);
            return true;
        }

        value = EnumConstantValue.Unknown;
        return false;
    }

    private static bool TryEvaluateTemplate(
        TemplateExpressionSyntax template,
        IReadOnlyDictionary<string, EnumConstantValue> previousMembers,
        out string value,
        string? currentEnumName,
        Func<string, ExpressionSyntax?>? resolveConstInitializer,
        HashSet<string>? activeConstNames,
        Func<string, EnumConstantValue?>? resolveQualifiedConstant,
        IReadOnlySet<string>? enumRootPaths)
    {
        var builder = new StringBuilder();
        builder.Append(DecodeTemplateSegment(template.Head.RawText));
        foreach (var span in template.Spans)
        {
            if (!TryEvaluate(
                    span.Expression,
                    previousMembers,
                    out var substitution,
                    currentEnumName,
                    resolveConstInitializer,
                    activeConstNames,
                    resolveQualifiedConstant,
                    enumRootPaths) ||
                !substitution.IsKnown)
            {
                value = string.Empty;
                return false;
            }

            builder.Append(substitution.IsString ? substitution.Text : FormatNumber(substitution.Number));
            builder.Append(DecodeTemplateSegment(span.Literal.RawText));
        }

        value = builder.ToString();
        return true;
    }

    private static string DecodeTemplateSegment(string raw)
    {
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        if (raw.IndexOf('\\') < 0 && raw.IndexOf('\r') < 0)
        {
            return raw;
        }

        var wrapped = "`" + raw + "`";
        var bytes = System.Text.Encoding.UTF8.GetBytes(wrapped);
        var decoded = JsStringLiteralDecoder.DecodeTemplate(bytes);
        return decoded.IsValid ? decoded.Value : raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    // Provenance: pinned typescript-go internal/evaluator/evaluator.go NewEvaluator
    // and internal/ast/utilities.go IsEntityNameExpressionEx. Only a direct
    // identifier/property-access chain is an entity name; parentheses inside the
    // receiver and intermediate element accesses break the chain. Element access
    // is handled separately for enum roots to mirror Checker.evaluateEntity.
    private static bool TryGetEntityNamePath(ExpressionSyntax expression, out string path)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                path = identifier.Value;
                return true;
            case PropertyAccessExpressionSyntax { IsOptional: false } access:
                if (TryGetEntityNamePath(access.Expression, out var receiverPath))
                {
                    path = receiverPath + "." + access.Name.Value;
                    return true;
                }

                break;
        }

        path = string.Empty;
        return false;
    }

    private static bool TryParseNumber(string raw, out double value)
    {
        return TemplateLiteralFormatting.TryParseNumberLiteral(raw, out value);
    }

    private static int ToInt32(double value)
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

    private static uint ToUInt32(double value) => unchecked((uint)ToInt32(value));
}
