using System.Globalization;
using System.Text;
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
        out EnumConstantValue value)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryEvaluate(parenthesized.Expression, previousMembers, out value);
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
                if (TryEvaluateTemplate(template, previousMembers, out var templateValue))
                {
                    value = EnumConstantValue.FromString(templateValue);
                    return true;
                }

                break;
            case IdentifierExpressionSyntax identifier:
                if (previousMembers.TryGetValue(identifier.Value, out var memberValue) && memberValue.IsKnown)
                {
                    value = memberValue;
                    return true;
                }

                break;
            case PrefixUnaryExpressionSyntax prefix:
                if (TryEvaluate(prefix.Operand, previousMembers, out var operand) && operand.Kind == EnumConstantValueKind.Number)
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
                if (TryEvaluateBinary(binary, previousMembers, out value))
                {
                    return true;
                }

                break;
            case ConditionalExpressionSyntax conditional:
                if (TryEvaluate(conditional.Condition, previousMembers, out var condition) && condition.IsKnown)
                {
                    var isTruthy = condition.Kind == EnumConstantValueKind.String
                        ? condition.Text.Length > 0
                        : condition.Number != 0 && !double.IsNaN(condition.Number);
                    return TryEvaluate(isTruthy ? conditional.WhenTrue : conditional.WhenFalse, previousMembers, out value);
                }

                break;
        }

        value = EnumConstantValue.Unknown;
        return false;
    }

    public static bool IsStringExpression(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, EnumConstantValue> previousMembers)
    {
        if (TryEvaluate(expression, previousMembers, out var value) && value.IsKnown)
        {
            return value.IsString;
        }

        return expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => IsStringExpression(parenthesized.Expression, previousMembers),
            LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral } => true,
            TemplateExpressionSyntax => true,
            IdentifierExpressionSyntax identifier when previousMembers.TryGetValue(identifier.Value, out var member) => member.IsString,
            BinaryExpressionSyntax { OperatorToken: SyntaxKind.PlusToken } binary =>
                IsStringExpression(binary.Left, previousMembers) || IsStringExpression(binary.Right, previousMembers),
            ConditionalExpressionSyntax conditional =>
                IsStringExpression(conditional.WhenTrue, previousMembers) && IsStringExpression(conditional.WhenFalse, previousMembers),
            _ => false,
        };
    }

    public static string FormatNumber(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "Infinity";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-Infinity";
        }

        if (value == 0)
        {
            return "0";
        }

        if (Math.Truncate(value) == value && value >= long.MinValue && value <= long.MaxValue)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string QuoteString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u")
                            .Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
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
        out EnumConstantValue value)
    {
        if (!TryEvaluate(binary.Left, previousMembers, out var left) ||
            !TryEvaluate(binary.Right, previousMembers, out var right) ||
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
                case SyntaxKind.AsteriskAsteriskToken: result = Math.Pow(leftNumber, rightNumber); break;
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
        out string value)
    {
        var builder = new StringBuilder();
        builder.Append(DecodeTemplateSegment(template.Head.RawText));
        foreach (var span in template.Spans)
        {
            if (!TryEvaluate(span.Expression, previousMembers, out var substitution) || !substitution.IsKnown)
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

    private static bool TryParseNumber(string raw, out double value)
    {
        var text = raw.Replace("_", string.Empty, StringComparison.Ordinal);
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
            {
                value = hex;
                return true;
            }
        }
        else if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                value = Convert.ToUInt64(text[2..], 2);
                return true;
            }
            catch (FormatException)
            {
            }
            catch (OverflowException)
            {
            }
        }
        else if (text.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                value = Convert.ToUInt64(text[2..], 8);
                return true;
            }
            catch (FormatException)
            {
            }
            catch (OverflowException)
            {
            }
        }
        else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0;
        return false;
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
