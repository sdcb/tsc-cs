using System.Collections.Frozen;
using System.Buffers;
using System.Globalization;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public sealed class Scanner
{
    private static readonly FrozenDictionary<ulong, SyntaxKind> Keywords = CreateKeywordTable();
    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly ReadOnlyMemory<byte> _bytes;
    private int _position;

    public Scanner(SourceText source, DiagnosticBag diagnostics, int start = 0)
    {
        _source = source;
        _diagnostics = diagnostics;
        _bytes = source.Memory;
        _position = Math.Clamp(start, 0, _bytes.Length);
        Token = new Token(SyntaxKind.Unknown, start, start, start, false);
    }

    public int Position => _position;

    public Token Token { get; private set; }

    public void NextToken()
    {
        var fullStart = _position;
        var precedingLineBreak = SkipTrivia();
        var start = _position;
        var kind = ScanToken();
        Token = new Token(kind, fullStart, start, _position, precedingLineBreak);
    }

    public void ResetTo(int start)
    {
        _position = Math.Clamp(start, 0, _bytes.Length);
        NextToken();
    }

    public ScannerState CaptureState() => new(_position, Token);

    public void RestoreState(ScannerState state)
    {
        _position = state.Position;
        Token = state.Token;
    }

    private SyntaxKind ScanToken()
    {
        if (AtEnd)
        {
            return SyntaxKind.EndOfFileToken;
        }

        var b = Current;
        if (IsIdentifierStart(b))
        {
            return ScanIdentifierOrKeyword();
        }

        if (IsAsciiDigit(b) || b == '.' && IsAsciiDigit(Peek(1)))
        {
            return ScanNumber();
        }

        switch (b)
        {
            case (byte)'"':
            case (byte)'\'':
                return ScanString();
            case (byte)'`':
                return ScanTemplateLiteral();
            case (byte)'#':
                _position++;
                if (!AtEnd && IsIdentifierStart(Current))
                {
                    ScanIdentifierCharacters();
                    return SyntaxKind.PrivateIdentifier;
                }

                ReportInvalidCharacter(b);
                return SyntaxKind.Unknown;
            case (byte)'{':
                _position++;
                return SyntaxKind.OpenBraceToken;
            case (byte)'}':
                _position++;
                return SyntaxKind.CloseBraceToken;
            case (byte)'(':
                _position++;
                return SyntaxKind.OpenParenToken;
            case (byte)')':
                _position++;
                return SyntaxKind.CloseParenToken;
            case (byte)'[':
                _position++;
                return SyntaxKind.OpenBracketToken;
            case (byte)']':
                _position++;
                return SyntaxKind.CloseBracketToken;
            case (byte)';':
                _position++;
                return SyntaxKind.SemicolonToken;
            case (byte)',':
                _position++;
                return SyntaxKind.CommaToken;
            case (byte)'~':
                _position++;
                return SyntaxKind.TildeToken;
            case (byte)'@':
                _position++;
                return SyntaxKind.AtToken;
            case (byte)':':
                _position++;
                return SyntaxKind.ColonToken;
            case (byte)'.':
                if (Match("..."u8))
                {
                    _position += 3;
                    return SyntaxKind.DotDotDotToken;
                }

                _position++;
                return SyntaxKind.DotToken;
            case (byte)'?':
                if (Peek(1) == '.' && !IsAsciiDigit(Peek(2)))
                {
                    _position += 2;
                    return SyntaxKind.QuestionDotToken;
                }

                if (Match("??="))
                {
                    _position += 3;
                    return SyntaxKind.QuestionQuestionEqualsToken;
                }

                if (Peek(1) == '?')
                {
                    _position += 2;
                    return SyntaxKind.QuestionQuestionToken;
                }

                _position++;
                return SyntaxKind.QuestionToken;
            case (byte)'=':
                if (Match("==="u8))
                {
                    _position += 3;
                    return SyntaxKind.EqualsEqualsEqualsToken;
                }

                if (Match("=="u8))
                {
                    _position += 2;
                    return SyntaxKind.EqualsEqualsToken;
                }

                if (Match("=>"u8))
                {
                    _position += 2;
                    return SyntaxKind.EqualsGreaterThanToken;
                }

                _position++;
                return SyntaxKind.EqualsToken;
            case (byte)'!':
                if (Match("!=="u8))
                {
                    _position += 3;
                    return SyntaxKind.ExclamationEqualsEqualsToken;
                }

                if (Match("!="u8))
                {
                    _position += 2;
                    return SyntaxKind.ExclamationEqualsToken;
                }

                _position++;
                return SyntaxKind.ExclamationToken;
            case (byte)'<':
                if (Match("<<="u8))
                {
                    _position += 3;
                    return SyntaxKind.LessThanLessThanEqualsToken;
                }

                if (Match("<<"u8))
                {
                    _position += 2;
                    return SyntaxKind.LessThanLessThanToken;
                }

                if (Match("<="u8))
                {
                    _position += 2;
                    return SyntaxKind.LessThanEqualsToken;
                }

                _position++;
                return SyntaxKind.LessThanToken;
            case (byte)'>':
                if (Match(">>>="))
                {
                    _position += 4;
                    return SyntaxKind.GreaterThanGreaterThanGreaterThanEqualsToken;
                }

                if (Match(">>>"))
                {
                    _position += 3;
                    return SyntaxKind.GreaterThanGreaterThanGreaterThanToken;
                }

                if (Match(">>="))
                {
                    _position += 3;
                    return SyntaxKind.GreaterThanGreaterThanEqualsToken;
                }

                if (Match(">>"))
                {
                    _position += 2;
                    return SyntaxKind.GreaterThanGreaterThanToken;
                }

                if (Match(">="))
                {
                    _position += 2;
                    return SyntaxKind.GreaterThanEqualsToken;
                }

                _position++;
                return SyntaxKind.GreaterThanToken;
            case (byte)'+':
                if (Match("++"))
                {
                    _position += 2;
                    return SyntaxKind.PlusPlusToken;
                }

                if (Match("+="))
                {
                    _position += 2;
                    return SyntaxKind.PlusEqualsToken;
                }

                _position++;
                return SyntaxKind.PlusToken;
            case (byte)'-':
                if (Match("--"))
                {
                    _position += 2;
                    return SyntaxKind.MinusMinusToken;
                }

                if (Match("-="))
                {
                    _position += 2;
                    return SyntaxKind.MinusEqualsToken;
                }

                _position++;
                return SyntaxKind.MinusToken;
            case (byte)'*':
                if (Match("**="))
                {
                    _position += 3;
                    return SyntaxKind.AsteriskAsteriskEqualsToken;
                }

                if (Match("**"))
                {
                    _position += 2;
                    return SyntaxKind.AsteriskAsteriskToken;
                }

                if (Match("*="))
                {
                    _position += 2;
                    return SyntaxKind.AsteriskEqualsToken;
                }

                _position++;
                return SyntaxKind.AsteriskToken;
            case (byte)'/':
                if (Match("/="))
                {
                    _position += 2;
                    return SyntaxKind.SlashEqualsToken;
                }

                _position++;
                return SyntaxKind.SlashToken;
            case (byte)'%':
                if (Match("%="))
                {
                    _position += 2;
                    return SyntaxKind.PercentEqualsToken;
                }

                _position++;
                return SyntaxKind.PercentToken;
            case (byte)'&':
                if (Match("&&="))
                {
                    _position += 3;
                    return SyntaxKind.AmpersandAmpersandEqualsToken;
                }

                if (Match("&&"))
                {
                    _position += 2;
                    return SyntaxKind.AmpersandAmpersandToken;
                }

                if (Match("&="))
                {
                    _position += 2;
                    return SyntaxKind.AmpersandEqualsToken;
                }

                _position++;
                return SyntaxKind.AmpersandToken;
            case (byte)'|':
                if (Match("||="))
                {
                    _position += 3;
                    return SyntaxKind.BarBarEqualsToken;
                }

                if (Match("||"))
                {
                    _position += 2;
                    return SyntaxKind.BarBarToken;
                }

                if (Match("|="))
                {
                    _position += 2;
                    return SyntaxKind.BarEqualsToken;
                }

                _position++;
                return SyntaxKind.BarToken;
            case (byte)'^':
                if (Match("^="))
                {
                    _position += 2;
                    return SyntaxKind.CaretEqualsToken;
                }

                _position++;
                return SyntaxKind.CaretToken;
            default:
                ReportInvalidCharacter(b);
                _position++;
                return SyntaxKind.Unknown;
        }
    }

    private SyntaxKind ScanIdentifierOrKeyword()
    {
        var start = _position;
        ScanIdentifierCharacters();
        var hash = HashBytes(_bytes.Span[start.._position]) << 8 | (uint)(_position - start);
        return Keywords.TryGetValue(hash, out var keyword) ? keyword : SyntaxKind.Identifier;
    }

    private void ScanIdentifierCharacters()
    {
        if (IsAsciiIdentifierStart(Current))
        {
            _position++;
            while (!AtEnd && IsAsciiIdentifierPart(Current))
            {
                _position++;
            }
        }

        if (AtEnd || Current < 0x80)
        {
            return;
        }

        while (!AtEnd)
        {
            var status = Rune.DecodeFromUtf8(_bytes.Span[_position..], out var rune, out var consumed);
            if (status != OperationStatus.Done || !IsUnicodeIdentifierPart(rune))
            {
                break;
            }

            _position += consumed;
        }
    }

    private SyntaxKind ScanNumber()
    {
        if (Current == '0' && !AtEnd)
        {
            var radix = Peek(1) switch
            {
                (byte)'x' or (byte)'X' => 16,
                (byte)'b' or (byte)'B' => 2,
                (byte)'o' or (byte)'O' => 8,
                _ => 0,
            };

            if (radix != 0)
            {
                _position += 2;
                var digitStart = _position;
                while (!AtEnd && (IsRadixDigit(Current, radix) || Current == '_'))
                {
                    _position++;
                }

                if (_position == digitStart)
                {
                    ReportError(9025, TextSpan.FromBounds(digitStart - 2, _position), "Hexadecimal digit expected.");
                }

                if (!AtEnd && Current == 'n')
                {
                    _position++;
                    return SyntaxKind.BigIntLiteral;
                }

                return SyntaxKind.NumericLiteral;
            }
        }

        var isInteger = true;
        if (Current == '.')
        {
            isInteger = false;
            _position++;
        }

        ScanDecimalDigits();
        if (isInteger && !AtEnd && Current == '.')
        {
            isInteger = false;
            _position++;
            ScanDecimalDigits();
        }

        if (!AtEnd && Current is (byte)'e' or (byte)'E')
        {
            isInteger = false;
            _position++;
            if (!AtEnd && Current is (byte)'+' or (byte)'-')
            {
                _position++;
            }

            var exponentStart = _position;
            ScanDecimalDigits();
            if (_position == exponentStart)
            {
                ReportError(17008, TextSpan.FromBounds(exponentStart - 1, _position), "An exponent value in a numeric literal must be specified.");
            }
        }

        if (isInteger && !AtEnd && Current == 'n')
        {
            _position++;
            return SyntaxKind.BigIntLiteral;
        }

        return SyntaxKind.NumericLiteral;
    }

    private void ScanDecimalDigits()
    {
        var sawDigit = false;
        var previousSeparator = false;
        while (!AtEnd)
        {
            var current = Current;
            if (IsAsciiDigit(current))
            {
                sawDigit = true;
                previousSeparator = false;
                _position++;
                continue;
            }

            if (current == '_' && sawDigit)
            {
                if (!previousSeparator && IsAsciiDigit(Peek(1)))
                {
                    previousSeparator = true;
                    _position++;
                    continue;
                }

                break;
            }

            break;
        }
    }

    private SyntaxKind ScanString()
    {
        var quote = Current;
        var tokenStart = _position++;
        while (!AtEnd)
        {
            var current = Current;
            if (current == quote)
            {
                _position++;
                return SyntaxKind.StringLiteral;
            }

            if (current == '\\')
            {
                _position++;
                if (AtEnd)
                {
                    break;
                }

                if (Current == '\r' && Peek(1) == '\n')
                {
                    _position += 2;
                }
                else
                {
                    _position++;
                }

                continue;
            }

            if (IsLineBreakByte(current))
            {
                break;
            }

            _position++;
        }

        ReportError(1002, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1002));
        return SyntaxKind.StringLiteral;
    }

    private SyntaxKind ScanTemplateLiteral()
    {
        var tokenStart = _position++;
        while (!AtEnd)
        {
            var current = Current;
            if (current == '`')
            {
                _position++;
                return SyntaxKind.NoSubstitutionTemplateLiteral;
            }

            if (current == '\\')
            {
                _position += Math.Min(2, _bytes.Length - _position);
                continue;
            }

            if (current == '$' && Peek(1) == '{')
            {
                _position += 2;
                ReportError(0, TextSpan.FromBounds(tokenStart, _position), "Template substitutions are not supported by this compiler slice yet.");
                return SyntaxKind.TemplateHead;
            }

            _position++;
        }

        ReportError(1160, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1160));
        return SyntaxKind.NoSubstitutionTemplateLiteral;
    }

    private bool SkipTrivia()
    {
        var sawLineBreak = false;
        if (_position == 0 && Match("#!"))
        {
            SkipSingleLineComment();
        }

        while (!AtEnd)
        {
            var b = Current;
            if (IsWhiteSpaceByte(b))
            {
                _position++;
                continue;
            }

            if (b == '\r')
            {
                _position += Peek(1) == '\n' ? 2 : 1;
                sawLineBreak = true;
                continue;
            }

            if (b == '\n')
            {
                _position++;
                sawLineBreak = true;
                continue;
            }

            if (b == '/' && Peek(1) == '/')
            {
                SkipSingleLineComment();
                continue;
            }

            if (b == '/' && Peek(1) == '*')
            {
                var start = _position;
                _position += 2;
                while (!AtEnd && !(Current == '*' && Peek(1) == '/'))
                {
                    if (IsLineBreakByte(Current))
                    {
                        sawLineBreak = true;
                    }

                    _position++;
                }

                if (AtEnd)
                {
                    ReportError(1010, TextSpan.FromBounds(start, _position), DiagnosticMessages.Format(1010, "*/"));
                }
                else
                {
                    _position += 2;
                }

                continue;
            }

            if (b == 0xEF && Peek(1) == 0xBB && Peek(2) == 0xBF)
            {
                _position += 3;
                continue;
            }

            if (b == 0xE2 && Peek(1) == 0x80 && Peek(2) is 0xA8 or 0xA9)
            {
                _position += 3;
                sawLineBreak = true;
                continue;
            }

            break;
        }

        return sawLineBreak;
    }

    private void SkipSingleLineComment()
    {
        while (!AtEnd && !IsLineBreakByte(Current))
        {
            _position++;
        }
    }

    private bool Match(ReadOnlySpan<byte> text) => _bytes.Span[_position..].StartsWith(text);

    private bool Match(string asciiText)
    {
        if (_bytes.Length - _position < asciiText.Length)
        {
            return false;
        }

        for (var i = 0; i < asciiText.Length; i++)
        {
            if (asciiText[i] > 0x7F || _bytes.Span[_position + i] != (byte)asciiText[i])
            {
                return false;
            }
        }

        return true;
    }

    private byte Current => _bytes.Span[_position];

    private byte Peek(int offset)
    {
        var index = _position + offset;
        return (uint)index < (uint)_bytes.Length ? _bytes.Span[index] : (byte)0;
    }

    private bool AtEnd => _position >= _bytes.Length;

    private void ReportInvalidCharacter(byte value)
    {
        var display = value >= 0x20 && value < 0x7F
            ? ((char)value).ToString()
            : string.Create(CultureInfo.InvariantCulture, $"U+{value:X2}");
        ReportError(1127, new TextSpan(_position, 1), $"Invalid character '{display}'.");
    }

    private void ReportError(int code, TextSpan span, string message) => _diagnostics.ReportError(_source, span, code, message);

    private static FrozenDictionary<ulong, SyntaxKind> CreateKeywordTable()
    {
        var result = new Dictionary<ulong, SyntaxKind>();
        for (var kind = SyntaxKind.AbstractKeyword; kind <= SyntaxKind.YieldKeyword; kind++)
        {
            var text = kind.GetText();
            if (text.Length == 0 || text.Any(static c => c > 0x7F))
            {
                continue;
            }

            var bytes = Encoding.UTF8.GetBytes(text);
            result[HashBytes(bytes) << 8 | (uint)bytes.Length] = kind;
        }

        return result.ToFrozenDictionary();
    }

    private static ulong HashBytes(ReadOnlySpan<byte> bytes)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= prime;
        }

        return hash;
    }

    private static bool IsIdentifierStart(byte b) => b >= 0x80 || IsAsciiIdentifierStart(b);

    private static bool IsAsciiIdentifierStart(byte b) => b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or (byte)'_' or (byte)'$';

    private static bool IsAsciiIdentifierPart(byte b) => IsAsciiIdentifierStart(b) || IsAsciiDigit(b);

    private static bool IsAsciiDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool IsRadixDigit(byte b, int radix) => radix switch
    {
        2 => b is (byte)'0' or (byte)'1',
        8 => b is >= (byte)'0' and <= (byte)'7',
        16 => IsAsciiDigit(b) || b is >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F',
        _ => false,
    };

    private static bool IsWhiteSpaceByte(byte b) => b is (byte)' ' or (byte)'\t' or 0x0B or 0x0C;

    private static bool IsLineBreakByte(byte b) => b is (byte)'\r' or (byte)'\n';

    private static bool IsUnicodeIdentifierPart(Rune rune) => Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LetterNumber or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.Format || rune.Value is 0x200C or 0x200D;
}

public readonly record struct ScannerState(int Position, Token Token);
