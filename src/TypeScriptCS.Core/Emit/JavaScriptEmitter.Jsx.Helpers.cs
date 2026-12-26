using System.Globalization;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

internal sealed record JsxPragmas(string? Jsx, string? JsxFrag, string? JsxImportSource, string? JsxRuntime);

// JSX-only helpers ported from the pinned typescript-go oracle
// (89d5d5b2849a0db0957065889ca58536fa6d2e4a):
//   internal/transformers/jsxtransforms/jsx.go  (fixupWhitespaceAndDecodeEntities, decodeEntities, entities)
//   internal/printer/utilities.go                (escapeStringWorker / escapeNonAsciiString)
//   internal/parser/parser.go                    (getCommentPragmas / extractPragmas)
internal static class JsxEmitHelpers
{
    public static bool IsLineBreak(char ch) => ch is '\n' or '\r' or '\u2028' or '\u2029';

    public static bool IsWhiteSpaceSingleLine(char ch) =>
        ch is ' ' or '\t' or '\v' or '\f' or '\u0085' or '\u00A0' or '\u1680' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF' ||
        (ch >= '\u2000' && ch <= '\u200B');

    public static bool IsWhiteSpaceLike(char ch) => IsWhiteSpaceSingleLine(ch) || IsLineBreak(ch);

    public static bool IsIntrinsicJsxName(string name) =>
        name.Length != 0 && ((name[0] >= 'a' && name[0] <= 'z') || name.Contains('-', StringComparison.Ordinal));

    public static string FixupJsxText(string text)
    {
        var builder = new StringBuilder(text.Length);
        var initial = true;
        // These initial values mirror fixupWhitespaceAndDecodeEntities: the first line keeps its
        // leading whitespace (firstNonWhitespace == 0) while lastNonWhitespaceEnd == -1 marks an
        // all-whitespace first line as empty.
        var firstNonWhitespace = 0;
        var lastNonWhitespaceEnd = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (IsLineBreak(ch))
            {
                if (firstNonWhitespace != -1 && lastNonWhitespaceEnd != -1)
                {
                    AddJsxTextLine(builder, text[firstNonWhitespace..(lastNonWhitespaceEnd + 1)], initial);
                    initial = false;
                }

                firstNonWhitespace = -1;
            }
            else if (!IsWhiteSpaceSingleLine(ch))
            {
                lastNonWhitespaceEnd = i;
                if (firstNonWhitespace == -1) firstNonWhitespace = i;
            }
        }

        if (firstNonWhitespace != -1)
        {
            AddJsxTextLine(builder, text[firstNonWhitespace..], initial);
        }

        return builder.ToString();
    }

    private static void AddJsxTextLine(StringBuilder builder, string line, bool initial)
    {
        if (!initial) builder.Append(' ');
        builder.Append(DecodeEntities(line));
    }

    public static string DecodeEntities(string text)
    {
        var ampersand = text.IndexOf('&');
        if (ampersand < 0) return text;

        var result = new StringBuilder(text.Length);
        while (true)
        {
            result.Append(text, 0, ampersand);
            text = text[ampersand..];

            var semicolon = text.IndexOf(';');
            if (semicolon < 0) break;

            // Skip past any intervening '&' characters between the current '&' and the ';'.
            // Each such '&' is not part of a valid entity, so emit it (and any text before the
            // next '&') as literals.
            while (true)
            {
                // IndexByte(text[1:semi], '&') returns an index relative to text[1].
                var nextAmpersand = semicolon > 1 ? text.IndexOf('&', 1, semicolon - 1) : -1;
                if (nextAmpersand >= 0) nextAmpersand--;
                if (nextAmpersand < 0) break;
                result.Append(text, 0, nextAmpersand + 1);
                text = text[(nextAmpersand + 1)..];
                semicolon -= nextAmpersand + 1;
            }

            var entity = text[1..semicolon];
            if (TryDecodeEntity(entity, out var codePoint))
            {
                AppendEntityRune(result, codePoint);
            }
            else
            {
                result.Append(text, 0, semicolon + 1);
            }

            text = text[(semicolon + 1)..];
            ampersand = text.IndexOf('&');
            if (ampersand < 0) break;
        }

        result.Append(text);
        return result.ToString();
    }

    private static bool TryDecodeEntity(string entity, out int codePoint)
    {
        codePoint = 0;
        if (entity.Length == 0) return false;

        if (entity[0] == '#')
        {
            var span = entity.AsSpan(1);
            if (span.Length == 0) return false;
            var radix = 10;
            if (span[0] == 'x')
            {
                radix = 16;
                span = span[1..];
            }

            if (span.Length == 0) return false;
            foreach (var ch in span)
            {
                if (radix == 16 && !IsHexDigit(ch)) return false;
                if (radix == 10 && !(ch >= '0' && ch <= '9')) return false;
            }

            long value = 0;
            foreach (var ch in span)
            {
                var digit = ch >= '0' && ch <= '9' ? ch - '0' : (ch >= 'a' && ch <= 'f' ? ch - 'a' + 10 : ch - 'A' + 10);
                value = value * radix + digit;
                if (value > int.MaxValue) return false;
            }

            codePoint = (int)value;
            return true;
        }

        return TryGetNamedEntity(entity, out codePoint);
    }

    private static bool IsHexDigit(char ch) =>
        (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');

    private static void AppendEntityRune(StringBuilder builder, int codePoint)
    {
        // Go stringutil.EncodeJSStringRune keeps surrogate code points as WTF-8 sentinels and
        // converts other invalid code points to U+FFFD via string(rune) in decodeEntities.
        if (codePoint < 0 || codePoint > 0x10FFFF)
        {
            builder.Append('\uFFFD');
        }
        else if (codePoint is >= 0xD800 and <= 0xDFFF)
        {
            builder.Append((char)codePoint);
        }
        else if (codePoint <= 0xFFFF)
        {
            builder.Append((char)codePoint);
        }
        else
        {
            var value = codePoint - 0x10000;
            builder.Append((char)(0xD800 + ((value >> 10) & 0x3FF)));
            builder.Append((char)(0xDC00 + (value & 0x3FF)));
        }
    }

    public static string QuoteStringLiteral(string value, char quoteChar = '"')
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append(quoteChar);
        EscapeStringInto(builder, value, quoteChar);
        builder.Append(quoteChar);
        return builder.ToString();
    }

    // Mirrors escapeStringWorker with getLiteralTextFlagsNone (escapeNonAsciiString): all
    // non-ASCII characters are written as uppercase \uXXXX escapes, supplementary characters as
    // surrogate pairs, and the original quote style of JSX attribute strings is preserved.
    private static void EscapeStringInto(StringBuilder builder, string value, char quoteChar)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                AppendUnicodeEscape(builder, ch);
                AppendUnicodeEscape(builder, value[i + 1]);
                i++;
                continue;
            }

            var escape = false;
            if (ch is >= '\uD800' and <= '\uDFFF')
            {
                escape = true;
            }
            else
            {
                switch (ch)
                {
                    case '\\':
                        escape = true;
                        break;
                    case '\u2028':
                    case '\u2029':
                    case '\u0085':
                    case '\r':
                    case '\n':
                        escape = true;
                        break;
                    default:
                        if (ch <= '\u001F' || ch > '\u007F') escape = true;
                        break;
                }
            }

            if (ch == quoteChar)
            {
                escape = true;
            }

            if (!escape)
            {
                builder.Append(ch);
                continue;
            }

            switch (ch)
            {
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
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\'':
                    builder.Append("\\'");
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
                case '\0':
                    builder.Append(i + 1 < value.Length && value[i + 1] >= '0' && value[i + 1] <= '9' ? "\\x00" : "\\0");
                    break;
                default:
                    AppendUnicodeEscape(builder, ch);
                    break;
            }
        }
    }

    private static void AppendUnicodeEscape(StringBuilder builder, char ch)
    {
        builder.Append("\\u");
        builder.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
    }

    public static string QuoteAttributeLiteral(SourceText source, TextSpan span)
    {
        var raw = source.ToString(span);
        if (raw.Length == 0) return "\"\"";
        var quote = raw[0] is '\'' or '"' ? raw[0] : '"';
        var start = raw[0] == quote ? 1 : 0;
        var end = raw.Length;
        if (raw[0] == quote && end > start && raw[end - 1] == quote)
        {
            end--;
        }

        var content = raw[start..end];
        return QuoteStringLiteral(DecodeEntities(content), quote);
    }

    public static string NormalizeFileName(string path) => path.Replace('\\', '/');

    public static bool TryParseEntityName(string? text, out string entity)
    {
        entity = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        text = text.Trim();
        if (text.Length == 0) return false;

        // Provenance: pinned typescript-go internal/checker/jsx.go parseIsolatedEntityName
        // delegates to parser.ParseIsolatedEntityName, so pragma/option entity names use the
        // real scanner/parser identifier rules (full Unicode ID_Start/ID_Continue and escapes).
        var source = SourceText.FromString(text, "entity.js");
        var diagnostics = new DiagnosticBag();
        var sourceFile = Parser.ParseSourceFile(source, diagnostics, isJsx: false);
        if (diagnostics.HasErrors ||
            sourceFile.Statements.Count != 1 ||
            sourceFile.Statements[0] is not ExpressionStatementSyntax { Expression: var expression } ||
            expression.Span.Start != 0 ||
            expression.Span.End != source.Length ||
            !TryGetEntityNameText(expression, out entity))
        {
            entity = string.Empty;
            return false;
        }

        return true;
    }

    private static bool TryGetEntityNameText(ExpressionSyntax expression, out string entity)
    {
        var segments = new List<string>();
        var current = expression;
        while (current is PropertyAccessExpressionSyntax { IsOptional: false } access)
        {
            if (access.Name.Value.Length == 0)
            {
                entity = string.Empty;
                return false;
            }

            segments.Add(access.Name.Value);
            current = access.Expression;
        }

        if (current is not IdentifierExpressionSyntax identifier)
        {
            entity = string.Empty;
            return false;
        }

        var root = new IdentifierNameSyntax(identifier.Source, identifier.Span).Value;
        if (root.Length == 0)
        {
            entity = string.Empty;
            return false;
        }

        segments.Add(root);
        segments.Reverse();
        entity = string.Join('.', segments);
        return true;
    }

    public static bool IsValidIdentifierText(string text)
    {
        if (text.Length == 0) return false;
        if (!IsIdentifierStart(text[0])) return false;
        for (var i = 1; i < text.Length; i++)
        {
            var ch = text[i];
            if (!IsIdentifierPart(ch)) return false;
        }

        return true;
    }

    private static bool IsIdentifierStart(char ch)
    {
        if (ch is '_' or '$' || (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) return true;
        if (ch < 0x80) return false;
        return CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or
            UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or
            UnicodeCategory.LetterNumber;
    }

    private static bool IsIdentifierPart(char ch)
    {
        if (IsIdentifierStart(ch) || (ch >= '0' && ch <= '9') || ch is '\u200C' or '\u200D') return true;
        if (ch < 0x80) return false;
        return CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;
    }

    public static JsxPragmas ParsePragmas(SourceText source)
    {
        string? jsx = null;
        string? jsxFrag = null;
        string? jsxImportSource = null;
        string? jsxRuntime = null;
        var text = source.ToString(0, source.Length);
        foreach (var comment in GetLeadingComments(text))
        {
            var body = comment.EndsWith("*/", StringComparison.Ordinal) ? comment[..^2] : comment;
            var position = 2;
            while (true)
            {
                var at = body.IndexOf('@', position);
                if (at < 0) break;
                var namePos = at + 1;
                var nameEnd = SkipNonBlanks(body, namePos);
                if (nameEnd == namePos)
                {
                    position = namePos;
                    continue;
                }

                var lineEnd = LineEndPos(body, at);
                var name = body[namePos..nameEnd].ToLowerInvariant();
                if (name is "jsx" or "jsxfrag" or "jsximportsource" or "jsxruntime")
                {
                    var start = SkipBlanks(body, nameEnd);
                    var argEnd = SkipNonBlanks(body, start);
                    if (argEnd != start)
                    {
                        var value = body[start..argEnd];
                        switch (name)
                        {
                            case "jsx":
                                jsx = value;
                                break;
                            case "jsxfrag":
                                jsxFrag = value;
                                break;
                            case "jsximportsource":
                                jsxImportSource = value;
                                break;
                            case "jsxruntime":
                                jsxRuntime = value;
                                break;
                        }
                    }
                }

                position = lineEnd;
            }
        }

        return new JsxPragmas(jsx, jsxFrag, jsxImportSource, jsxRuntime);
    }

    private static IEnumerable<string> GetLeadingComments(string text)
    {
        var position = 0;
        if (text.Length >= 2 && text[0] == '#' && text[1] == '!')
        {
            position = 2;
            while (position < text.Length && !IsLineBreak(text[position])) position++;
        }

        while (position < text.Length)
        {
            var ch = text[position];
            if (ch == '\r')
            {
                position += position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
                continue;
            }

            if (ch == '\n' || IsLineBreak(ch) || ch is '\t' or '\v' or '\f' or ' ')
            {
                position++;
                continue;
            }

            if (ch == '/')
            {
                if (position + 1 < text.Length && text[position + 1] == '/')
                {
                    position += 2;
                    while (position < text.Length && !IsLineBreak(text[position])) position++;
                    continue;
                }

                if (position + 1 < text.Length && text[position + 1] == '*')
                {
                    var start = position;
                    position += 2;
                    var end = text.IndexOf("*/", position, StringComparison.Ordinal);
                    position = end >= 0 ? end + 2 : text.Length;
                    yield return text[start..position];
                    continue;
                }
            }

            if (ch > '\u007F' && IsWhiteSpaceLike(ch))
            {
                position++;
                continue;
            }

            break;
        }
    }

    private static int SkipBlanks(string text, int position)
    {
        while (position < text.Length && text[position] is ' ' or '\t') position++;
        return position;
    }

    private static int SkipNonBlanks(string text, int position)
    {
        while (position < text.Length && text[position] is not (' ' or '\t' or '\r' or '\n')) position++;
        return position;
    }

    private static int LineEndPos(string text, int position)
    {
        while (position < text.Length && !IsLineBreak(text[position])) position++;
        return position;
    }

    private static bool TryGetNamedEntity(string name, out int codePoint)
    {
        switch (name)
        {
            case "quot": codePoint = 0x0022; return true;
            case "amp": codePoint = 0x0026; return true;
            case "apos": codePoint = 0x0027; return true;
            case "lt": codePoint = 0x003C; return true;
            case "gt": codePoint = 0x003E; return true;
            case "nbsp": codePoint = 0x00A0; return true;
            case "iexcl": codePoint = 0x00A1; return true;
            case "cent": codePoint = 0x00A2; return true;
            case "pound": codePoint = 0x00A3; return true;
            case "curren": codePoint = 0x00A4; return true;
            case "yen": codePoint = 0x00A5; return true;
            case "brvbar": codePoint = 0x00A6; return true;
            case "sect": codePoint = 0x00A7; return true;
            case "uml": codePoint = 0x00A8; return true;
            case "copy": codePoint = 0x00A9; return true;
            case "ordf": codePoint = 0x00AA; return true;
            case "laquo": codePoint = 0x00AB; return true;
            case "not": codePoint = 0x00AC; return true;
            case "shy": codePoint = 0x00AD; return true;
            case "reg": codePoint = 0x00AE; return true;
            case "macr": codePoint = 0x00AF; return true;
            case "deg": codePoint = 0x00B0; return true;
            case "plusmn": codePoint = 0x00B1; return true;
            case "sup2": codePoint = 0x00B2; return true;
            case "sup3": codePoint = 0x00B3; return true;
            case "acute": codePoint = 0x00B4; return true;
            case "micro": codePoint = 0x00B5; return true;
            case "para": codePoint = 0x00B6; return true;
            case "middot": codePoint = 0x00B7; return true;
            case "cedil": codePoint = 0x00B8; return true;
            case "sup1": codePoint = 0x00B9; return true;
            case "ordm": codePoint = 0x00BA; return true;
            case "raquo": codePoint = 0x00BB; return true;
            case "frac14": codePoint = 0x00BC; return true;
            case "frac12": codePoint = 0x00BD; return true;
            case "frac34": codePoint = 0x00BE; return true;
            case "iquest": codePoint = 0x00BF; return true;
            case "Agrave": codePoint = 0x00C0; return true;
            case "Aacute": codePoint = 0x00C1; return true;
            case "Acirc": codePoint = 0x00C2; return true;
            case "Atilde": codePoint = 0x00C3; return true;
            case "Auml": codePoint = 0x00C4; return true;
            case "Aring": codePoint = 0x00C5; return true;
            case "AElig": codePoint = 0x00C6; return true;
            case "Ccedil": codePoint = 0x00C7; return true;
            case "Egrave": codePoint = 0x00C8; return true;
            case "Eacute": codePoint = 0x00C9; return true;
            case "Ecirc": codePoint = 0x00CA; return true;
            case "Euml": codePoint = 0x00CB; return true;
            case "Igrave": codePoint = 0x00CC; return true;
            case "Iacute": codePoint = 0x00CD; return true;
            case "Icirc": codePoint = 0x00CE; return true;
            case "Iuml": codePoint = 0x00CF; return true;
            case "ETH": codePoint = 0x00D0; return true;
            case "Ntilde": codePoint = 0x00D1; return true;
            case "Ograve": codePoint = 0x00D2; return true;
            case "Oacute": codePoint = 0x00D3; return true;
            case "Ocirc": codePoint = 0x00D4; return true;
            case "Otilde": codePoint = 0x00D5; return true;
            case "Ouml": codePoint = 0x00D6; return true;
            case "times": codePoint = 0x00D7; return true;
            case "Oslash": codePoint = 0x00D8; return true;
            case "Ugrave": codePoint = 0x00D9; return true;
            case "Uacute": codePoint = 0x00DA; return true;
            case "Ucirc": codePoint = 0x00DB; return true;
            case "Uuml": codePoint = 0x00DC; return true;
            case "Yacute": codePoint = 0x00DD; return true;
            case "THORN": codePoint = 0x00DE; return true;
            case "szlig": codePoint = 0x00DF; return true;
            case "agrave": codePoint = 0x00E0; return true;
            case "aacute": codePoint = 0x00E1; return true;
            case "acirc": codePoint = 0x00E2; return true;
            case "atilde": codePoint = 0x00E3; return true;
            case "auml": codePoint = 0x00E4; return true;
            case "aring": codePoint = 0x00E5; return true;
            case "aelig": codePoint = 0x00E6; return true;
            case "ccedil": codePoint = 0x00E7; return true;
            case "egrave": codePoint = 0x00E8; return true;
            case "eacute": codePoint = 0x00E9; return true;
            case "ecirc": codePoint = 0x00EA; return true;
            case "euml": codePoint = 0x00EB; return true;
            case "igrave": codePoint = 0x00EC; return true;
            case "iacute": codePoint = 0x00ED; return true;
            case "icirc": codePoint = 0x00EE; return true;
            case "iuml": codePoint = 0x00EF; return true;
            case "eth": codePoint = 0x00F0; return true;
            case "ntilde": codePoint = 0x00F1; return true;
            case "ograve": codePoint = 0x00F2; return true;
            case "oacute": codePoint = 0x00F3; return true;
            case "ocirc": codePoint = 0x00F4; return true;
            case "otilde": codePoint = 0x00F5; return true;
            case "ouml": codePoint = 0x00F6; return true;
            case "divide": codePoint = 0x00F7; return true;
            case "oslash": codePoint = 0x00F8; return true;
            case "ugrave": codePoint = 0x00F9; return true;
            case "uacute": codePoint = 0x00FA; return true;
            case "ucirc": codePoint = 0x00FB; return true;
            case "uuml": codePoint = 0x00FC; return true;
            case "yacute": codePoint = 0x00FD; return true;
            case "thorn": codePoint = 0x00FE; return true;
            case "yuml": codePoint = 0x00FF; return true;
            case "OElig": codePoint = 0x0152; return true;
            case "oelig": codePoint = 0x0153; return true;
            case "Scaron": codePoint = 0x0160; return true;
            case "scaron": codePoint = 0x0161; return true;
            case "Yuml": codePoint = 0x0178; return true;
            case "fnof": codePoint = 0x0192; return true;
            case "circ": codePoint = 0x02C6; return true;
            case "tilde": codePoint = 0x02DC; return true;
            case "Alpha": codePoint = 0x0391; return true;
            case "Beta": codePoint = 0x0392; return true;
            case "Gamma": codePoint = 0x0393; return true;
            case "Delta": codePoint = 0x0394; return true;
            case "Epsilon": codePoint = 0x0395; return true;
            case "Zeta": codePoint = 0x0396; return true;
            case "Eta": codePoint = 0x0397; return true;
            case "Theta": codePoint = 0x0398; return true;
            case "Iota": codePoint = 0x0399; return true;
            case "Kappa": codePoint = 0x039A; return true;
            case "Lambda": codePoint = 0x039B; return true;
            case "Mu": codePoint = 0x039C; return true;
            case "Nu": codePoint = 0x039D; return true;
            case "Xi": codePoint = 0x039E; return true;
            case "Omicron": codePoint = 0x039F; return true;
            case "Pi": codePoint = 0x03A0; return true;
            case "Rho": codePoint = 0x03A1; return true;
            case "Sigma": codePoint = 0x03A3; return true;
            case "Tau": codePoint = 0x03A4; return true;
            case "Upsilon": codePoint = 0x03A5; return true;
            case "Phi": codePoint = 0x03A6; return true;
            case "Chi": codePoint = 0x03A7; return true;
            case "Psi": codePoint = 0x03A8; return true;
            case "Omega": codePoint = 0x03A9; return true;
            case "alpha": codePoint = 0x03B1; return true;
            case "beta": codePoint = 0x03B2; return true;
            case "gamma": codePoint = 0x03B3; return true;
            case "delta": codePoint = 0x03B4; return true;
            case "epsilon": codePoint = 0x03B5; return true;
            case "zeta": codePoint = 0x03B6; return true;
            case "eta": codePoint = 0x03B7; return true;
            case "theta": codePoint = 0x03B8; return true;
            case "iota": codePoint = 0x03B9; return true;
            case "kappa": codePoint = 0x03BA; return true;
            case "lambda": codePoint = 0x03BB; return true;
            case "mu": codePoint = 0x03BC; return true;
            case "nu": codePoint = 0x03BD; return true;
            case "xi": codePoint = 0x03BE; return true;
            case "omicron": codePoint = 0x03BF; return true;
            case "pi": codePoint = 0x03C0; return true;
            case "rho": codePoint = 0x03C1; return true;
            case "sigmaf": codePoint = 0x03C2; return true;
            case "sigma": codePoint = 0x03C3; return true;
            case "tau": codePoint = 0x03C4; return true;
            case "upsilon": codePoint = 0x03C5; return true;
            case "phi": codePoint = 0x03C6; return true;
            case "chi": codePoint = 0x03C7; return true;
            case "psi": codePoint = 0x03C8; return true;
            case "omega": codePoint = 0x03C9; return true;
            case "thetasym": codePoint = 0x03D1; return true;
            case "upsih": codePoint = 0x03D2; return true;
            case "piv": codePoint = 0x03D6; return true;
            case "ensp": codePoint = 0x2002; return true;
            case "emsp": codePoint = 0x2003; return true;
            case "thinsp": codePoint = 0x2009; return true;
            case "zwnj": codePoint = 0x200C; return true;
            case "zwj": codePoint = 0x200D; return true;
            case "lrm": codePoint = 0x200E; return true;
            case "rlm": codePoint = 0x200F; return true;
            case "ndash": codePoint = 0x2013; return true;
            case "mdash": codePoint = 0x2014; return true;
            case "lsquo": codePoint = 0x2018; return true;
            case "rsquo": codePoint = 0x2019; return true;
            case "sbquo": codePoint = 0x201A; return true;
            case "ldquo": codePoint = 0x201C; return true;
            case "rdquo": codePoint = 0x201D; return true;
            case "bdquo": codePoint = 0x201E; return true;
            case "dagger": codePoint = 0x2020; return true;
            case "Dagger": codePoint = 0x2021; return true;
            case "bull": codePoint = 0x2022; return true;
            case "hellip": codePoint = 0x2026; return true;
            case "permil": codePoint = 0x2030; return true;
            case "prime": codePoint = 0x2032; return true;
            case "Prime": codePoint = 0x2033; return true;
            case "lsaquo": codePoint = 0x2039; return true;
            case "rsaquo": codePoint = 0x203A; return true;
            case "oline": codePoint = 0x203E; return true;
            case "frasl": codePoint = 0x2044; return true;
            case "euro": codePoint = 0x20AC; return true;
            case "image": codePoint = 0x2111; return true;
            case "weierp": codePoint = 0x2118; return true;
            case "real": codePoint = 0x211C; return true;
            case "trade": codePoint = 0x2122; return true;
            case "alefsym": codePoint = 0x2135; return true;
            case "larr": codePoint = 0x2190; return true;
            case "uarr": codePoint = 0x2191; return true;
            case "rarr": codePoint = 0x2192; return true;
            case "darr": codePoint = 0x2193; return true;
            case "harr": codePoint = 0x2194; return true;
            case "crarr": codePoint = 0x21B5; return true;
            case "lArr": codePoint = 0x21D0; return true;
            case "uArr": codePoint = 0x21D1; return true;
            case "rArr": codePoint = 0x21D2; return true;
            case "dArr": codePoint = 0x21D3; return true;
            case "hArr": codePoint = 0x21D4; return true;
            case "forall": codePoint = 0x2200; return true;
            case "part": codePoint = 0x2202; return true;
            case "exist": codePoint = 0x2203; return true;
            case "empty": codePoint = 0x2205; return true;
            case "nabla": codePoint = 0x2207; return true;
            case "isin": codePoint = 0x2208; return true;
            case "notin": codePoint = 0x2209; return true;
            case "ni": codePoint = 0x220B; return true;
            case "prod": codePoint = 0x220F; return true;
            case "sum": codePoint = 0x2211; return true;
            case "minus": codePoint = 0x2212; return true;
            case "lowast": codePoint = 0x2217; return true;
            case "radic": codePoint = 0x221A; return true;
            case "prop": codePoint = 0x221D; return true;
            case "infin": codePoint = 0x221E; return true;
            case "ang": codePoint = 0x2220; return true;
            case "and": codePoint = 0x2227; return true;
            case "or": codePoint = 0x2228; return true;
            case "cap": codePoint = 0x2229; return true;
            case "cup": codePoint = 0x222A; return true;
            case "int": codePoint = 0x222B; return true;
            case "there4": codePoint = 0x2234; return true;
            case "sim": codePoint = 0x223C; return true;
            case "cong": codePoint = 0x2245; return true;
            case "asymp": codePoint = 0x2248; return true;
            case "ne": codePoint = 0x2260; return true;
            case "equiv": codePoint = 0x2261; return true;
            case "le": codePoint = 0x2264; return true;
            case "ge": codePoint = 0x2265; return true;
            case "sub": codePoint = 0x2282; return true;
            case "sup": codePoint = 0x2283; return true;
            case "nsub": codePoint = 0x2284; return true;
            case "sube": codePoint = 0x2286; return true;
            case "supe": codePoint = 0x2287; return true;
            case "oplus": codePoint = 0x2295; return true;
            case "otimes": codePoint = 0x2297; return true;
            case "perp": codePoint = 0x22A5; return true;
            case "sdot": codePoint = 0x22C5; return true;
            case "lceil": codePoint = 0x2308; return true;
            case "rceil": codePoint = 0x2309; return true;
            case "lfloor": codePoint = 0x230A; return true;
            case "rfloor": codePoint = 0x230B; return true;
            case "lang": codePoint = 0x2329; return true;
            case "rang": codePoint = 0x232A; return true;
            case "loz": codePoint = 0x25CA; return true;
            case "spades": codePoint = 0x2660; return true;
            case "clubs": codePoint = 0x2663; return true;
            case "hearts": codePoint = 0x2665; return true;
            case "diams": codePoint = 0x2666; return true;
            default: codePoint = 0; return false;
        }
    }
}
