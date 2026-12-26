using System.Globalization;
using System.Numerics;
using System.Text;
using TypeScriptCS.StringUtil;

namespace TypeScriptCS.Semantic;

/// <summary>
/// Upstream-shaped template literal type. Provenance: pinned typescript-go
/// internal/checker/types.go TemplateLiteralType. <see cref="Texts"/> always contains one more
/// element than <see cref="Types"/>, and <see cref="Types"/> always contains at least one
/// placeholder.
/// </summary>
public sealed class TemplateLiteralType : DeferredType
{
    private string? _displayName;

    public TemplateLiteralType(IReadOnlyList<string> texts, IReadOnlyList<TsType> types)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(types);
        if (types.Count == 0)
        {
            throw new ArgumentException("A template literal type requires at least one placeholder.", nameof(types));
        }

        if (texts.Count != types.Count + 1)
        {
            throw new ArgumentException("A template literal type requires exactly one more text span than placeholders.", nameof(texts));
        }

        Texts = texts;
        Types = types;
    }

    public IReadOnlyList<string> Texts { get; }

    public IReadOnlyList<TsType> Types { get; }

    public override string DisplayName => _displayName ??= FormatDisplayName();

    // The checker's literal-preservation rule treats deferred types as literal-preserving
    // contexts. A normalized template literal type is already fully evaluated, so
    // Materialize returns itself and the type only participates in that deferred-context
    // classification; all relation and substitution paths handle TemplateLiteralType directly.
    internal override TsType Materialize() => this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var substituted = substituter.ApplyAll(Types);
        var changed = false;
        for (var i = 0; i < substituted.Length; i++)
        {
            changed |= !ReferenceEquals(substituted[i], Types[i]);
        }

        return changed ? TemplateLiteralTypes.Create(Texts, substituted) : this;
    }

    private string FormatDisplayName()
    {
        var builder = new StringBuilder();
        builder.Append('`');
        builder.Append(TemplateLiteralFormatting.EscapeTemplateText(Texts[0]));
        for (var i = 0; i < Types.Count; i++)
        {
            builder.Append("${");
            builder.Append(Types[i].DisplayName);
            builder.Append('}');
            builder.Append(TemplateLiteralFormatting.EscapeTemplateText(Texts[i + 1]));
        }

        builder.Append('`');
        return builder.ToString();
    }
}

internal static class TemplateLiteralFormatting
{
    public static string DecodeTemplateText(string rawText)
    {
        if (rawText.Length == 0)
        {
            return string.Empty;
        }

        if (rawText.IndexOf('\\') < 0 && rawText.IndexOf('\r') < 0)
        {
            return rawText;
        }

        var wrapped = JsStringCodec.FromUtf16String("`" + rawText + "`");
        var decoded = JsStringLiteralDecoder.DecodeTemplate(wrapped);
        return decoded.IsValid
            ? decoded.Value
            : rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    public static string EscapeTemplateText(string text)
    {
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '`':
                    builder.Append("\\`");
                    break;
                case '$' when i + 1 < text.Length && text[i + 1] == '{':
                    builder.Append("\\$");
                    break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        builder.Append("\\r\\n");
                        i++;
                    }
                    else
                    {
                        builder.Append("\\r");
                    }

                    break;
                case '\u2028':
                    builder.Append("\\u2028");
                    break;
                case '\u2029':
                    builder.Append("\\u2029");
                    break;
                case '\u0085':
                    builder.Append("\\u0085");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\v':
                    builder.Append("\\v");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\0':
                    builder.Append(i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]) ? "\\x00" : "\\0");
                    break;
                default:
                    if (ch < 0x20)
                    {
                        AppendUnicodeEscape(builder, ch);
                    }
                    else if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        AppendUnicodeEscape(builder, ch);
                        AppendUnicodeEscape(builder, text[i + 1]);
                        i++;
                    }
                    else if (char.IsSurrogate(ch))
                    {
                        AppendUnicodeEscape(builder, ch);
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static void AppendUnicodeEscape(StringBuilder builder, char ch)
    {
        builder.Append("\\u");
        builder.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
    }

    public static LiteralType CreateStringLiteral(string value) =>
        new(new ExpressionSyntaxValue(JsStringCodec.Quote(value)), PrimitiveType.String);

    public static LiteralType CreateBooleanLiteral(bool value) =>
        new(new ExpressionSyntaxValue(value ? "true" : "false"), PrimitiveType.Boolean);

    public static LiteralType CreateBigIntLiteralType(string rawText)
    {
        if (TryParseBigIntLiteral(rawText, out var value))
        {
            return new LiteralType(new ExpressionSyntaxValue(FormatBigInt(value) + "n"), PrimitiveType.BigInt);
        }

        return new LiteralType(new ExpressionSyntaxValue(rawText), PrimitiveType.BigInt);
    }

    public static string GetStringLiteralValue(LiteralType literal) =>
        GetStringLiteralText(literal.Value);

    private static string GetStringLiteralText(string raw)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(JsStringCodec.FromUtf16String(raw));
            if (decoded.IsValid)
            {
                return decoded.Value;
            }
        }

        return TypeOperations.Unquote(raw);
    }

    public static string GetTemplateStringForType(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { DisplayName: "null" or "undefined" } intrinsic)
        {
            return intrinsic.DisplayName;
        }

        if (type is not LiteralType literal)
        {
            return string.Empty;
        }

        return literal.BaseType.DisplayName switch
        {
            "string" => GetStringLiteralText(literal.UnderlyingValue ?? literal.Value),
            "number" => FormatNumberLiteral(literal.UnderlyingValue ?? literal.Value),
            "bigint" => FormatBigIntValue(literal.UnderlyingValue ?? literal.Value),
            "boolean" => literal.UnderlyingValue ?? literal.Value,
            _ => string.Empty,
        };
    }

    public static string FormatNumberLiteral(string rawText)
    {
        return TryParseNumberLiteral(rawText, out var value) ? FormatJsNumber(value) : rawText;
    }

    public static string FormatBigIntValue(string rawText)
    {
        return TryParseBigIntLiteral(rawText, out var value) ? FormatBigInt(value) : rawText.TrimEnd('n', 'N');
    }

    private static string FormatBigInt(BigInteger value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryParseBigIntLiteral(string rawText, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (rawText.Length == 0)
        {
            return false;
        }

        var text = rawText.EndsWith('n') || rawText.EndsWith('N') ? rawText[..^1] : rawText;
        var negative = false;
        if (text.StartsWith('-'))
        {
            negative = true;
            text = text[1..];
        }
        else if (text.StartsWith('+'))
        {
            text = text[1..];
        }

        text = text.Replace("_", string.Empty, StringComparison.Ordinal);
        if (text.Length == 0)
        {
            return false;
        }

        var radix = 10;
        if (text.Length > 2 && text[0] == '0')
        {
            radix = char.ToLowerInvariant(text[1]) switch
            {
                'x' => 16,
                'b' => 2,
                'o' => 8,
                _ => 10,
            };
            if (radix != 10)
            {
                text = text[2..];
            }
        }

        if (text.Length == 0)
        {
            return false;
        }

        var result = BigInteger.Zero;
        foreach (var ch in text)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix)
            {
                return false;
            }

            result = result * radix + digit;
        }

        value = negative ? -result : result;
        return true;
    }

    internal static bool TryParseNumberLiteral(string rawText, out double value)
    {
        value = 0;
        var text = rawText.Replace("_", string.Empty, StringComparison.Ordinal);
        if (text.Length == 0)
        {
            return false;
        }

        var sign = 1d;
        if (text[0] is '+' or '-')
        {
            sign = text[0] == '-' ? -1d : 1d;
            text = text[1..];
        }

        if (text.Length > 2 && text[0] == '0')
        {
            var radix = char.ToLowerInvariant(text[1]) switch
            {
                'x' => 16,
                'b' => 2,
                'o' => 8,
                _ => 0,
            };
            if (radix != 0)
            {
                var digits = text[2..];
                if (digits.Length == 0)
                {
                    return false;
                }

                var result = BigInteger.Zero;
                foreach (var ch in digits)
                {
                    var digit = ch switch
                    {
                        >= '0' and <= '9' => ch - '0',
                        >= 'a' and <= 'f' => ch - 'a' + 10,
                        >= 'A' and <= 'F' => ch - 'A' + 10,
                        _ => -1,
                    };
                    if (digit < 0 || digit >= radix)
                    {
                        return false;
                    }

                    result = result * radix + digit;
                }

                value = sign * (double)result;
                return true;
            }
        }

        return double.TryParse(sign < 0 ? "-" + text : text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    internal static string FormatJsNumber(double value)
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

        var abs = Math.Abs(value);
        if (abs >= 1e-6 && abs < 1e21)
        {
            // Provenance: pinned typescript-go internal/jsnum/string.go Number.String
            // uses the exact integer fast path only for the safe-integer range.
            if (Math.Truncate(value) == value && abs <= 9007199254740991d)
            {
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            }

            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOf('E') >= 0 || text.IndexOf('e') >= 0)
            {
                return ExpandExponent(text);
            }

            return text;
        }

        return NormalizeJsExponent(value.ToString("R", CultureInfo.InvariantCulture));
    }

    // Provenance: pinned typescript-go internal/jsnum/jsnum.go Number.Exponentiate.
    internal static double Exponentiate(double left, double right)
    {
        if (((left == 1d || left == -1d) && double.IsInfinity(right)) ||
            (left == 1d && double.IsNaN(right)))
        {
            return double.NaN;
        }

        if (left >= long.MinValue &&
            left <= long.MaxValue &&
            left == Math.Truncate(left) &&
            right >= 0 &&
            right <= long.MaxValue &&
            right == Math.Truncate(right) &&
            !double.IsInfinity(right))
        {
            var magnitude = right * Math.Log2(Math.Abs(left));
            if (magnitude > 53 && magnitude <= Math.Log2(double.MaxValue))
            {
                // Match Go's int64 conversion at the +2^63 boundary used by the
                // pinned typescript-go jsnum.Exponentiate implementation.
                var integerBase = left >= 9223372036854775808d
                    ? long.MinValue
                    : (long)left;
                var exact = BigInteger.Pow(new BigInteger(integerBase), (int)right);
                return (double)exact;
            }
        }

        return GoPow(left, right);
    }

    // Provenance: pinned Go runtime math/pow.go pow implementation, used by
    // typescript-go internal/jsnum Number.Exponentiate. The explicit edge cases
    // above match ECMAScript's differences from Go for (-1)**Infinity and 1**NaN.
    private static double GoPow(double x, double y)
    {
        if (y == 0 || x == 1)
        {
            return 1;
        }

        if (y == 1)
        {
            return x;
        }

        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return double.NaN;
        }

        if (x == 0)
        {
            if (y < 0)
            {
                return IsNegativeZero(x) && IsOddInt(y)
                    ? double.NegativeInfinity
                    : double.PositiveInfinity;
            }

            if (y > 0)
            {
                return IsNegativeZero(x) && IsOddInt(y) ? x : 0;
            }
        }

        if (double.IsInfinity(y))
        {
            if (x == -1)
            {
                return 1;
            }

            return (Math.Abs(x) < 1) == double.IsPositiveInfinity(y) ? 0 : double.PositiveInfinity;
        }

        if (double.IsInfinity(x))
        {
            if (double.IsNegativeInfinity(x))
            {
                return GoPow(1 / x, -y);
            }

            if (y < 0)
            {
                return 0;
            }

            if (y > 0)
            {
                return double.PositiveInfinity;
            }
        }

        if (y == 0.5)
        {
            return Math.Sqrt(x);
        }

        if (y == -0.5)
        {
            return 1 / Math.Sqrt(x);
        }

        var absY = Math.Abs(y);
        var yi = Math.Truncate(absY);
        var yf = absY - yi;
        if (yf != 0 && x < 0)
        {
            return double.NaN;
        }

        if (yi >= 9223372036854775808d)
        {
            if (x == -1)
            {
                return 1;
            }

            return (Math.Abs(x) < 1) == (y > 0) ? 0 : double.PositiveInfinity;
        }

        var a1 = 1.0;
        var ae = 0;
        if (yf != 0)
        {
            if (yf > 0.5)
            {
                yf -= 1;
                yi += 1;
            }

            a1 = Math.Exp(yf * Math.Log(x));
        }

        var xe = Math.ILogB(Math.Abs(x)) + 1;
        var x1 = Math.ScaleB(x, -xe);
        for (var i = (long)yi; i != 0; i >>= 1)
        {
            if (xe < -4096 || xe > 4096)
            {
                ae += xe;
                break;
            }

            if ((i & 1) != 0)
            {
                a1 *= x1;
                ae += xe;
            }

            x1 *= x1;
            xe <<= 1;
            if (x1 < 0.5)
            {
                x1 += x1;
                xe--;
            }
        }

        if (y < 0)
        {
            a1 = 1 / a1;
            ae = -ae;
        }

        return Math.ScaleB(a1, ae);
    }

    private static bool IsNegativeZero(double value) =>
        value == 0 && BitConverter.DoubleToInt64Bits(value) < 0;

    private static bool IsOddInt(double value)
    {
        if (Math.Abs(value) >= 9007199254740992d)
        {
            return false;
        }

        var integer = Math.Truncate(value);
        return integer == value && ((long)integer & 1) != 0;
    }

    private static string ExpandExponent(string text)
    {
        var exponentIndex = text.IndexOfAny(['E', 'e']);
        var mantissa = text[..exponentIndex];
        var exponent = int.Parse(text[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var negative = mantissa.StartsWith('-');
        if (negative)
        {
            mantissa = mantissa[1..];
        }

        var dot = mantissa.IndexOf('.');
        var digits = dot < 0 ? mantissa : mantissa.Remove(dot, 1);
        var decimalPosition = (dot < 0 ? mantissa.Length : dot) + exponent;
        string expanded;
        if (decimalPosition <= 0)
        {
            expanded = "0." + new string('0', -decimalPosition) + digits;
        }
        else if (decimalPosition >= digits.Length)
        {
            expanded = digits + new string('0', decimalPosition - digits.Length);
        }
        else
        {
            expanded = digits[..decimalPosition] + "." + digits[decimalPosition..];
        }

        if (expanded.Contains('.'))
        {
            expanded = expanded.TrimEnd('0').TrimEnd('.');
        }

        return negative ? "-" + expanded : expanded;
    }

    private static string NormalizeJsExponent(string text)
    {
        var exponentIndex = text.IndexOfAny(['E', 'e']);
        if (exponentIndex < 0)
        {
            return text;
        }

        var mantissa = text[..exponentIndex];
        var exponentText = text[(exponentIndex + 1)..];
        var sign = '+';
        if (exponentText.StartsWith('+') || exponentText.StartsWith('-'))
        {
            sign = exponentText[0];
            exponentText = exponentText[1..];
        }

        exponentText = exponentText.TrimStart('0');
        if (exponentText.Length == 0)
        {
            exponentText = "0";
        }

        return mantissa + "e" + sign + exponentText;
    }
}

internal static class TemplateLiteralTypes
{
    private const int MaxCrossProductUnionSize = 100_000;

    public static bool IsPatternLiteralType(TsType type) =>
        type is TemplateLiteralType template && template.Types.All(IsPatternLiteralPlaceholderType);

    public static bool IsPatternLiteralPlaceholderType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is IntersectionType intersection)
        {
            var seenPlaceholder = false;
            foreach (var rawMember in intersection.Types)
            {
                var member = TypeRelations.Materialize(rawMember);
                var memberFlags = TypeFlagsClassifier.GetFlags(member);
                if ((memberFlags & (TypeFlags.Literal | TypeFlags.Nullable)) != 0 ||
                    IsPatternLiteralPlaceholderType(member))
                {
                    seenPlaceholder = true;
                }
                else if ((memberFlags & TypeFlags.Object) == 0)
                {
                    return false;
                }
            }

            return seenPlaceholder;
        }

        var flags = TypeFlagsClassifier.GetFlags(type);
        return (flags & (TypeFlags.Any | TypeFlags.String | TypeFlags.Number | TypeFlags.BigInt)) != 0 ||
            IsPatternLiteralType(type);
    }

    public static bool IsGenericIndexType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            TypeParameterType or InferTypePlaceholder => true,
            KeyOfType or IndexedAccessType or IntersectionAwareIndexedAccess => true,
            ConditionalType or InferenceConditionalType or DistributedConditionalType => true,
            MappedType mapped => TypeOperations.ContainsUnresolved(mapped.Constraint) ||
                (mapped.NameType is not null && TypeOperations.ContainsUnresolved(mapped.NameType)),
            _ => false,
        };
    }

    public static TsType Create(IReadOnlyList<string> texts, IReadOnlyList<TsType> types, Action? onTooComplex = null) =>
        CreateCore(texts, types, onTooComplex, depth: 0);

    private static TsType CreateCore(
        IReadOnlyList<string> texts,
        IReadOnlyList<TsType> types,
        Action? onTooComplex,
        int depth)
    {
        if (depth > 32)
        {
            return PrimitiveType.String;
        }

        TsType[]? materialized = null;
        for (var i = 0; i < types.Count; i++)
        {
            var materializedType = TypeRelations.Materialize(types[i]);
            if (!ReferenceEquals(materializedType, types[i]))
            {
                materialized ??= types.ToArray();
                materialized[i] = materializedType;
            }
        }

        if (materialized is not null)
        {
            types = materialized;
        }

        var unionIndex = -1;
        for (var i = 0; i < types.Count; i++)
        {
            var type = types[i];
            if (IsNeverPlaceholder(type))
            {
                return PrimitiveType.Never;
            }

            if (unionIndex < 0 && IsDistributivePlaceholder(type))
            {
                unionIndex = i;
            }
        }

        if (unionIndex >= 0)
        {
            if (GetCrossProductUnionSize(types) >= MaxCrossProductUnionSize)
            {
                onTooComplex?.Invoke();
                return ErrorType.Instance;
            }

            var members = ExpandDistributivePlaceholder(types[unionIndex]);
            if (members.Count == 0)
            {
                return PrimitiveType.Never;
            }

            var results = new List<TsType>(members.Count);
            foreach (var member in members)
            {
                var next = new TsType[types.Count];
                for (var i = 0; i < types.Count; i++)
                {
                    next[i] = i == unionIndex ? member : types[i];
                }

                results.Add(CreateCore(texts, next, onTooComplex, depth + 1));
            }

            return CombineUnionResults(results);
        }

        var newTypes = new List<TsType>();
        var newTexts = new List<string>();
        var text = new StringBuilder();
        text.Append(texts[0]);

        bool AddSpans(IReadOnlyList<string> spanTexts, IReadOnlyList<TsType> spanTypes)
        {
            for (var i = 0; i < spanTypes.Count; i++)
            {
                var type = TypeRelations.Materialize(spanTypes[i]);
                if (type is LiteralType literal)
                {
                    text.Append(TemplateLiteralFormatting.GetTemplateStringForType(literal));
                    text.Append(spanTexts[i + 1]);
                }
                else if (type is PrimitiveType { DisplayName: "null" or "undefined" } intrinsic)
                {
                    text.Append(intrinsic.DisplayName);
                    text.Append(spanTexts[i + 1]);
                }
                else if (type is TemplateLiteralType nested)
                {
                    text.Append(nested.Texts[0]);
                    if (!AddSpans(nested.Texts, nested.Types))
                    {
                        return false;
                    }

                    text.Append(spanTexts[i + 1]);
                }
                else if (type is DeferredType)
                {
                    newTypes.Add(type);
                    newTexts.Add(text.ToString());
                    text.Clear();
                    text.Append(spanTexts[i + 1]);
                }
                else if (IsGenericIndexType(type) || IsPatternLiteralPlaceholderType(type))
                {
                    newTypes.Add(type);
                    newTexts.Add(text.ToString());
                    text.Clear();
                    text.Append(spanTexts[i + 1]);
                }
                else
                {
                    return false;
                }
            }

            return true;
        }

        if (!AddSpans(texts, types))
        {
            return PrimitiveType.String;
        }

        if (newTypes.Count == 0)
        {
            return TemplateLiteralFormatting.CreateStringLiteral(text.ToString());
        }

        newTexts.Add(text.ToString());
        if (newTexts.All(static span => span.Length == 0))
        {
            if (newTypes.All(static placeholder => (TypeFlagsClassifier.GetFlags(placeholder) & TypeFlags.String) != 0))
            {
                return PrimitiveType.String;
            }

            if (newTypes.Count == 1 && IsPatternLiteralType(newTypes[0]))
            {
                return newTypes[0];
            }
        }

        return new TemplateLiteralType(newTexts, newTypes);
    }

    private static bool IsNeverPlaceholder(TsType type) =>
        type.IsNever ||
        type is UnionType { Types.Count: 0 } ||
        (TypeFlagsClassifier.GetFlags(type) & TypeFlags.Never) != 0;

    private static bool IsDistributivePlaceholder(TsType type) =>
        type is UnionType { Types.Count: > 0 } or
            PrimitiveType { DisplayName: "boolean" } or
            EnumType { IsNumeric: true, HasUnknownValues: false, KnownNumericValues.Count: > 0 };

    private static IReadOnlyList<TsType> ExpandDistributivePlaceholder(TsType type) => type switch
    {
        UnionType union => union.Types,
        PrimitiveType { DisplayName: "boolean" } =>
            [TemplateLiteralFormatting.CreateBooleanLiteral(false), TemplateLiteralFormatting.CreateBooleanLiteral(true)],
        EnumType { IsNumeric: true, HasUnknownValues: false, KnownNumericValues.Count: > 0 } enumType =>
            enumType.KnownNumericValues
                .Select(static value => (TsType)new LiteralType(
                    new ExpressionSyntaxValue(TemplateLiteralFormatting.FormatJsNumber(value)),
                    PrimitiveType.Number))
                .ToArray(),
        _ => [type],
    };

    private static long GetCrossProductUnionSize(IReadOnlyList<TsType> types)
    {
        long size = 1;
        foreach (var type in types)
        {
            long factor = 1;
            if (type is UnionType union)
            {
                foreach (var member in union.Types)
                {
                    factor += member is PrimitiveType { DisplayName: "boolean" } ? 2 : 1;
                }

                if (union.Types.Count > 0)
                {
                    factor--; // start at one rather than two
                }
            }
            else if (type is PrimitiveType { DisplayName: "boolean" })
            {
                factor = 2;
            }
            else if (type is EnumType { IsNumeric: true, HasUnknownValues: false, KnownNumericValues.Count: > 0 } enumType)
            {
                factor = enumType.KnownNumericValues.Count;
            }

            if (factor == 0)
            {
                return 0;
            }

            size *= factor;
            if (size >= MaxCrossProductUnionSize)
            {
                return MaxCrossProductUnionSize;
            }
        }

        return size;
    }

    private static TsType CombineUnionResults(List<TsType> results)
    {
        var flattened = new List<TsType>();
        void Add(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            if (IsNeverPlaceholder(type))
            {
                return;
            }

            if (type is UnionType union)
            {
                foreach (var member in union.Types)
                {
                    Add(member);
                }

                return;
            }

            flattened.Add(type);
        }

        foreach (var result in results)
        {
            Add(result);
        }

        if (flattened.Count == 0)
        {
            return PrimitiveType.Never;
        }

        if (flattened.Any(static type => type.IsAny))
        {
            return PrimitiveType.Any;
        }

        if (flattened.Any(static type => type is PrimitiveType { DisplayName: "string" }))
        {
            return PrimitiveType.String;
        }

        return flattened.Count == 1 ? flattened[0] : new UnionType(flattened);
    }

    public static bool TextsEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsTypeMatchedByTemplateLiteralType(
        TsType source,
        TemplateLiteralType target,
        Func<TsType, TsType, bool> compareTypes)
    {
        var inferences = InferTypesFromTemplateLiteralType(source, target);
        if (inferences is null || inferences.Count != target.Types.Count)
        {
            return false;
        }

        for (var i = 0; i < inferences.Count; i++)
        {
            if (!IsValidTypeForTemplateLiteralPlaceholder(inferences[i], target.Types[i], compareTypes))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<TsType>? InferTypesFromTemplateLiteralType(TsType rawSource, TemplateLiteralType target)
    {
        var source = TypeRelations.Materialize(rawSource);
        if (source is LiteralType { BaseType.DisplayName: "string" } stringLiteral)
        {
            return InferFromLiteralPartsToTemplateLiteral([TemplateLiteralFormatting.GetStringLiteralValue(stringLiteral)], null, target);
        }

        if (source is TemplateLiteralType sourceTemplate)
        {
            if (TextsEqual(sourceTemplate.Texts, target.Texts))
            {
                var inferred = new TsType[sourceTemplate.Types.Count];
                for (var i = 0; i < inferred.Length; i++)
                {
                    var sourceType = sourceTemplate.Types[i];
                    var targetType = target.Types[i];
                    inferred[i] = TypeRelations.IsAssignableTo(
                        GetBaseConstraintOrType(sourceType),
                        GetBaseConstraintOrType(targetType))
                        ? sourceType
                        : GetStringLikeTypeForType(sourceType);
                }

                return inferred;
            }

            return InferFromLiteralPartsToTemplateLiteral(sourceTemplate.Texts, sourceTemplate.Types, target);
        }

        return null;
    }

    private static TsType GetBaseConstraintOrType(TsType rawType, int depth = 0)
    {
        var type = TypeRelations.Materialize(rawType);
        if (depth < 16 && type is TypeParameterType { ActualConstraint: { } constraint })
        {
            return GetBaseConstraintOrType(constraint, depth + 1);
        }

        return type;
    }

    private static TsType GetStringLikeTypeForType(TsType type)
    {
        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & (TypeFlags.Any | TypeFlags.StringLike)) != 0)
        {
            return type;
        }

        return Create(["", ""], [type]);
    }

    private static IReadOnlyList<TsType>? InferFromLiteralPartsToTemplateLiteral(
        IReadOnlyList<string> sourceTexts,
        IReadOnlyList<TsType>? sourceTypes,
        TemplateLiteralType target)
    {
        var lastSourceIndex = sourceTexts.Count - 1;
        if (lastSourceIndex < 0)
        {
            return null;
        }

        var sourceStartText = sourceTexts[0];
        var sourceEndText = sourceTexts[lastSourceIndex];
        var targetTexts = target.Texts;
        var lastTargetIndex = targetTexts.Count - 1;
        var targetStartText = targetTexts[0];
        var targetEndText = targetTexts[lastTargetIndex];
        if ((lastSourceIndex == 0 && sourceStartText.Length < targetStartText.Length + targetEndText.Length) ||
            !sourceStartText.StartsWith(targetStartText, StringComparison.Ordinal) ||
            !sourceEndText.EndsWith(targetEndText, StringComparison.Ordinal))
        {
            return null;
        }

        var remainingEndText = sourceEndText[..(sourceEndText.Length - targetEndText.Length)];
        var seg = 0;
        var pos = targetStartText.Length;
        var matches = new List<TsType>();

        string GetSourceText(int index) => index < lastSourceIndex ? sourceTexts[index] : remainingEndText;

        void AddMatch(int s, int p)
        {
            TsType matchType;
            if (s == seg)
            {
                matchType = TemplateLiteralFormatting.CreateStringLiteral(GetSourceText(s)[pos..p]);
            }
            else
            {
                var matchTexts = new string[s - seg + 1];
                matchTexts[0] = sourceTexts[seg][pos..];
                for (var i = seg + 1; i < s; i++)
                {
                    matchTexts[i - seg] = sourceTexts[i];
                }

                matchTexts[^1] = GetSourceText(s)[..p];
                var placeholderCount = s - seg;
                var placeholderTypes = new TsType[placeholderCount];
                if (sourceTypes is not null)
                {
                    for (var i = 0; i < placeholderCount; i++)
                    {
                        placeholderTypes[i] = sourceTypes[seg + i];
                    }
                }

                matchType = CreateCore(matchTexts, placeholderTypes, onTooComplex: null, depth: 0);
            }

            matches.Add(matchType);
            seg = s;
            pos = p;
        }

        for (var i = 1; i < lastTargetIndex; i++)
        {
            var delim = targetTexts[i];
            if (delim.Length > 0)
            {
                var s = seg;
                var p = pos;
                while (true)
                {
                    var source = GetSourceText(s);
                    var found = source.IndexOf(delim, p, StringComparison.Ordinal);
                    if (found >= 0)
                    {
                        p = found;
                        break;
                    }

                    s++;
                    if (s >= sourceTexts.Count)
                    {
                        return null;
                    }

                    p = 0;
                }

                AddMatch(s, p);
                pos += delim.Length;
            }
            else
            {
                var source = GetSourceText(seg);
                if (pos < source.Length)
                {
                    var size = char.IsHighSurrogate(source[pos]) &&
                        pos + 1 < source.Length &&
                        char.IsLowSurrogate(source[pos + 1])
                        ? 2
                        : 1;
                    AddMatch(seg, pos + size);
                }
                else if (seg < lastSourceIndex)
                {
                    AddMatch(seg + 1, 0);
                }
                else
                {
                    return null;
                }
            }
        }

        var finalSourceText = GetSourceText(lastSourceIndex);
        AddMatch(lastSourceIndex, finalSourceText.Length);
        return matches;
    }

    private static bool IsValidTypeForTemplateLiteralPlaceholder(
        TsType rawSource,
        TsType rawTarget,
        Func<TsType, TsType, bool> compareTypes)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        var targetFlags = TypeFlagsClassifier.GetFlags(target);
        if ((targetFlags & TypeFlags.Intersection) != 0 && target is IntersectionType intersection)
        {
            foreach (var rawConstituent in intersection.Types)
            {
                var constituent = TypeRelations.Materialize(rawConstituent);
                if (!IsEmptyObjectType(constituent) &&
                    !IsValidTypeForTemplateLiteralPlaceholder(source, constituent, compareTypes))
                {
                    return false;
                }
            }

            return true;
        }

        if ((targetFlags & TypeFlags.String) != 0 || compareTypes(source, target))
        {
            return true;
        }

        var sourceFlags = TypeFlagsClassifier.GetFlags(source);
        if ((sourceFlags & TypeFlags.StringLiteral) != 0 && source is LiteralType stringLiteral)
        {
            var value = TemplateLiteralFormatting.GetStringLiteralValue(stringLiteral);
            if ((targetFlags & TypeFlags.Number) != 0 && IsValidNumberString(value))
            {
                return true;
            }

            if ((targetFlags & TypeFlags.BigInt) != 0 && IsValidBigIntString(value))
            {
                return true;
            }

            if ((targetFlags & TypeFlags.BooleanLiteral) != 0 &&
                target is LiteralType { BaseType.DisplayName: "boolean" } booleanLiteral &&
                value == booleanLiteral.Value)
            {
                return true;
            }

            if ((targetFlags & TypeFlags.Nullable) != 0 &&
                target is PrimitiveType nullable &&
                value == nullable.DisplayName)
            {
                return true;
            }

            if ((targetFlags & TypeFlags.TemplateLiteral) != 0 &&
                target is TemplateLiteralType targetTemplate &&
                IsTypeMatchedByTemplateLiteralType(source, targetTemplate, compareTypes))
            {
                return true;
            }

            return false;
        }

        if ((sourceFlags & TypeFlags.TemplateLiteral) != 0 &&
            source is TemplateLiteralType sourceTemplate &&
            sourceTemplate.Texts.Count == 2 &&
            sourceTemplate.Texts[0].Length == 0 &&
            sourceTemplate.Texts[1].Length == 0)
        {
            return compareTypes(sourceTemplate.Types[0], target);
        }

        return false;
    }

    private static bool IsEmptyObjectType(TsType type) =>
        type is ObjectType { Name: null, IndexValueType: null, ArrayElementType: null, IsArrayDerived: false } obj &&
        obj.Properties.Count == 0 &&
        obj.IndexSignatures.Count == 0 &&
        obj.CallSignatures.Count == 0 &&
        obj.ConstructSignatures.Count == 0;

    public static bool IsValidNumberString(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        var span = value.AsSpan().Trim();
        while (span.Length > 0 && (span[0] == '\uFEFF' || span[^1] == '\uFEFF'))
        {
            span = span[0] == '\uFEFF' ? span[1..] : span;
            span = span.Length > 0 && span[^1] == '\uFEFF' ? span[..^1] : span;
            span = span.Trim();
        }

        if (span.Length == 0)
        {
            return true;
        }

        if (IsRadixString(span, "0x", 16) || IsRadixString(span, "0b", 2) || IsRadixString(span, "0o", 8))
        {
            return true;
        }

        if (!IsDecimalNumberString(span))
        {
            return false;
        }

        return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            !double.IsNaN(parsed) &&
            !double.IsInfinity(parsed);
    }

    public static bool IsValidBigIntString(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        var span = value.AsSpan();
        if (span[0] == '-')
        {
            span = span[1..];
        }

        if (span.Length == 0)
        {
            return false;
        }

        if (span.Length >= 2 && span[0] == '0' && char.ToLowerInvariant(span[1]) is 'x' or 'b' or 'o')
        {
            var radix = char.ToLowerInvariant(span[1]) switch
            {
                'x' => 16,
                'b' => 2,
                _ => 8,
            };
            return span.Length > 2 && AllDigitsValid(span[2..], radix);
        }

        if (span.Length > 1 && span[0] == '0')
        {
            return false;
        }

        return AllDigitsValid(span, 10);
    }

    private static bool IsRadixString(ReadOnlySpan<char> span, string prefix, int radix)
    {
        if (span.Length <= prefix.Length || span[0] != prefix[0] || char.ToLowerInvariant(span[1]) != prefix[1])
        {
            return false;
        }

        return AllDigitsValid(span[prefix.Length..], radix);
    }

    private static bool IsDecimalNumberString(ReadOnlySpan<char> span)
    {
        var index = 0;
        if (span[index] is '+' or '-')
        {
            index++;
        }

        var digits = 0;
        while (index < span.Length && char.IsAsciiDigit(span[index]))
        {
            index++;
            digits++;
        }

        if (index < span.Length && span[index] == '.')
        {
            index++;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                index++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        if (index < span.Length && span[index] is 'e' or 'E')
        {
            index++;
            if (index < span.Length && span[index] is '+' or '-')
            {
                index++;
            }

            var exponentDigits = 0;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                index++;
                exponentDigits++;
            }

            if (exponentDigits == 0)
            {
                return false;
            }
        }

        return index == span.Length;
    }

    private static bool AllDigitsValid(ReadOnlySpan<char> span, int radix)
    {
        if (span.Length == 0)
        {
            return false;
        }

        foreach (var ch in span)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix)
            {
                return false;
            }
        }

        return true;
    }
}
