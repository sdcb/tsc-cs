using System.Collections.Frozen;
using System.Buffers;
using System.Globalization;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public sealed class Scanner
{
    // Positions remain UTF-8 byte offsets to match the pinned Go oracle's scanner/AST ranges.
    // Unicode classification is rune-aware, and public line/column conversion stays in UTF-16
    // code units (SourceText.GetLinePosition). A future UTF-16 scanner path would need a
    // coordinated PositionMap-style span migration rather than mixing offset units mid-tree.
    private static readonly FrozenDictionary<ulong, SyntaxKind> Keywords = CreateKeywordTable();
    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly ReadOnlyMemory<byte> _bytes;
    private Action<int, TextSpan, string>? _reportError;
    private int _position;
    private bool _tokenContainsInvalidEscape;
    private bool _tokenUnterminated;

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

    internal void SetErrorReporter(Action<int, TextSpan, string>? reportError) => _reportError = reportError;

    public void NextToken()
    {
        var fullStart = _position;
        var precedingLineBreak = SkipTrivia();
        var start = _position;
        _tokenContainsInvalidEscape = false;
        _tokenUnterminated = false;
        var kind = ScanToken();
        Token = new Token(kind, fullStart, start, _position, precedingLineBreak)
        {
            ContainsInvalidEscape = _tokenContainsInvalidEscape,
            Unterminated = _tokenUnterminated,
        };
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

    // Mirrors internal/scanner/scanner.go ReScanGreaterThanToken against the pinned
    // typescript-go scanner. A lone '>' is rescanned into its compound operator form.
    public SyntaxKind ReScanGreaterThanToken()
    {
        if (Token.Kind != SyntaxKind.GreaterThanToken)
        {
            return Token.Kind;
        }

        var token = Token;
        var position = token.Start + 1;
        var kind = SyntaxKind.GreaterThanToken;
        if (position < _bytes.Length)
        {
            if (PeekAt(position) == '>')
            {
                if (PeekAt(position + 1) == '>')
                {
                    if (PeekAt(position + 2) == '=')
                    {
                        position += 3;
                        kind = SyntaxKind.GreaterThanGreaterThanGreaterThanEqualsToken;
                    }
                    else
                    {
                        position += 2;
                        kind = SyntaxKind.GreaterThanGreaterThanGreaterThanToken;
                    }
                }
                else if (PeekAt(position + 1) == '=')
                {
                    position += 2;
                    kind = SyntaxKind.GreaterThanGreaterThanEqualsToken;
                }
                else
                {
                    position += 1;
                    kind = SyntaxKind.GreaterThanGreaterThanToken;
                }
            }
            else if (PeekAt(position) == '=')
            {
                position += 1;
                kind = SyntaxKind.GreaterThanEqualsToken;
            }
        }

        _position = position;
        Token = new Token(kind, token.FullStart, token.Start, position, token.PrecedingLineBreak);
        return kind;
    }

    // Mirrors internal/scanner/scanner.go ReScanLessThanToken.
    public SyntaxKind ReScanLessThanToken()
    {
        if (Token.Kind != SyntaxKind.LessThanLessThanToken)
        {
            return Token.Kind;
        }

        var token = Token;
        _position = token.Start + 1;
        Token = new Token(SyntaxKind.LessThanToken, token.FullStart, token.Start, _position, token.PrecedingLineBreak);
        return SyntaxKind.LessThanToken;
    }

    // Mirrors internal/scanner/scanner.go ReScanSlashToken, including the recovery
    // scan for an unterminated literal. Slash tokens become regex literals only when
    // the parser asks for them in a primary-expression position.
    public SyntaxKind ReScanSlashToken(bool reportErrors = false)
    {
        if (Token.Kind is not (SyntaxKind.SlashToken or SyntaxKind.SlashEqualsToken))
        {
            return Token.Kind;
        }

        var token = Token;
        var start = token.Start;
        var bodyStart = start + 1;
        var position = bodyStart;
        var inEscape = false;
        var inCharacterClass = false;
        var terminated = false;
        while (position < _bytes.Length)
        {
            if (IsLineBreakAt(position))
            {
                break;
            }

            var b = _bytes.Span[position];
            if (inEscape)
            {
                inEscape = false;
                position++;
                continue;
            }

            if (b == '\\')
            {
                inEscape = true;
                position++;
                continue;
            }

            if (b == '[')
            {
                inCharacterClass = true;
                position++;
                continue;
            }

            if (b == ']')
            {
                inCharacterClass = false;
                position++;
                continue;
            }

            if (b == '/' && !inCharacterClass)
            {
                terminated = true;
                break;
            }

            position++;
        }

        if (terminated)
        {
            position++;
            var flagsStart = position;
            while (position < _bytes.Length && IsRegularExpressionFlagPartAt(position, out var size))
            {
                position += size;
            }

            if (reportErrors)
            {
                ValidateRegularExpressionFlags(flagsStart, position);
            }
        }
        else
        {
            var end = position;
            position = bodyStart;
            inEscape = false;
            var characterClassDepth = 0;
            var inDecimalQuantifier = false;
            var groupDepth = 0;
            while (position < end)
            {
                var b = _bytes.Span[position];
                if (inEscape)
                {
                    inEscape = false;
                }
                else if (b == '\\')
                {
                    inEscape = true;
                }
                else if (b == '[')
                {
                    characterClassDepth++;
                }
                else if (b == ']' && characterClassDepth != 0)
                {
                    characterClassDepth--;
                }
                else if (characterClassDepth == 0)
                {
                    if (b == '{')
                    {
                        inDecimalQuantifier = true;
                    }
                    else if (b == '}' && inDecimalQuantifier)
                    {
                        inDecimalQuantifier = false;
                    }
                    else if (!inDecimalQuantifier)
                    {
                        if (b == '(')
                        {
                            groupDepth++;
                        }
                        else if (b == ')' && groupDepth != 0)
                        {
                            groupDepth--;
                        }
                        else if (b is (byte)')' or (byte)']' or (byte)'}')
                        {
                            break;
                        }
                    }
                }

                position++;
            }

            while (position > bodyStart && (_bytes.Span[position - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)';'))
            {
                position--;
            }

            ReportError(1161, TextSpan.FromBounds(start, position), DiagnosticMessages.Format(1161));
        }

        _position = position;
        Token = new Token(SyntaxKind.RegularExpressionLiteral, token.FullStart, token.Start, position, token.PrecedingLineBreak);
        return SyntaxKind.RegularExpressionLiteral;
    }

    // Mirrors internal/scanner/scanner.go ReScanTemplateToken. The parser calls this
    // while positioned on the '}' that closes a template substitution.
    public SyntaxKind ReScanTemplateToken(bool isTaggedTemplate = false)
    {
        if (Token.Kind is not (
                SyntaxKind.CloseBraceToken or SyntaxKind.NoSubstitutionTemplateLiteral or
                SyntaxKind.TemplateHead or SyntaxKind.TemplateMiddle or SyntaxKind.TemplateTail))
        {
            return Token.Kind;
        }

        var token = Token;
        _position = token.Start;
        _tokenContainsInvalidEscape = false;
        _tokenUnterminated = false;
        var kind = ScanTemplateLiteral(reportErrors: !isTaggedTemplate);
        Token = new Token(kind, token.FullStart, token.Start, _position, token.PrecedingLineBreak)
        {
            ContainsInvalidEscape = _tokenContainsInvalidEscape,
            Unterminated = _tokenUnterminated,
        };
        return kind;
    }

    // Mirrors internal/scanner/scanner.go ReScanJsxToken. JSX trivia is significant
    // source text, so the scan restarts at the token's full start instead of skipping it.
    public SyntaxKind ReScanJsxToken(bool allowMultilineJsxText = true)
    {
        var token = Token;
        _position = token.FullStart;
        return ScanJsxTokenCore(token.FullStart, token.FullStart, allowMultilineJsxText);
    }

    // Mirrors internal/scanner/scanner.go ScanJsxToken / ScanJsxTokenEx.
    public SyntaxKind ScanJsxToken(bool allowMultilineJsxText = true)
    {
        var start = _position;
        return ScanJsxTokenCore(start, start, allowMultilineJsxText);
    }

    private SyntaxKind ScanJsxTokenCore(int fullStart, int start, bool allowMultilineJsxText)
    {
        _position = start;
        _tokenContainsInvalidEscape = false;
        _tokenUnterminated = false;
        if (AtEnd)
        {
            Token = new Token(SyntaxKind.EndOfFileToken, fullStart, start, start, false);
            return Token.Kind;
        }

        if (Current == '<')
        {
            var kind = Peek(1) == '/' ? SyntaxKind.LessThanSlashToken : SyntaxKind.LessThanToken;
            _position += kind == SyntaxKind.LessThanSlashToken ? 2 : 1;
            Token = new Token(kind, fullStart, start, _position, false);
            return kind;
        }

        if (Current == '{')
        {
            _position++;
            Token = new Token(SyntaxKind.OpenBraceToken, fullStart, start, _position, false);
            return Token.Kind;
        }

        var sawNonWhitespace = false;
        var sawLineBreakWhileOnlyWhitespace = false;
        while (!AtEnd)
        {
            var rune = DecodeRuneAt(_position, out var size);
            if (rune.Value is '{' or '<')
            {
                break;
            }

            if (rune.Value == '>')
            {
                ReportError(1382, new TextSpan(_position, size), DiagnosticMessages.Format(1382));
            }
            else if (rune.Value == '}')
            {
                ReportError(1381, new TextSpan(_position, size), DiagnosticMessages.Format(1381));
            }

            var isLineBreak = IsLineBreakRune(rune);
            if (isLineBreak && !sawNonWhitespace)
            {
                sawLineBreakWhileOnlyWhitespace = true;
            }
            else if (isLineBreak && !allowMultilineJsxText && sawNonWhitespace)
            {
                break;
            }
            else if (!IsWhiteSpaceLike(rune))
            {
                sawNonWhitespace = true;
            }

            _position += size;
        }

        var jsxKind = sawLineBreakWhileOnlyWhitespace && !sawNonWhitespace
            ? SyntaxKind.JsxTextAllWhiteSpaces
            : SyntaxKind.JsxText;
        Token = new Token(jsxKind, fullStart, start, _position, false);
        return jsxKind;
    }

    // Mirrors internal/scanner/scanner.go ScanJsxIdentifier. The current token has
    // already been scanned normally; JSX identifiers extend it across '-' and more
    // identifier parts (for example data-test-id).
    public SyntaxKind ScanJsxIdentifier()
    {
        var token = Token;
        if (token.Kind != SyntaxKind.Identifier && !token.Kind.IsKeyword())
        {
            return token.Kind;
        }

        var position = token.End;
        var sawDash = false;
        while (position < _bytes.Length)
        {
            var current = _bytes.Span[position];
            if (current == '-')
            {
                sawDash = true;
                position++;
                continue;
            }

            var rune = DecodeRuneAt(position, out var size);
            if (!IsIdentifierPartRune(rune))
            {
                break;
            }

            position += size;
        }

        _position = position;
        var kind = sawDash ? SyntaxKind.Identifier : token.Kind;
        Token = new Token(kind, token.FullStart, token.Start, position, token.PrecedingLineBreak)
        {
            ContainsInvalidEscape = token.ContainsInvalidEscape,
            Unterminated = token.Unterminated,
        };
        return kind;
    }

    // Mirrors internal/scanner/scanner.go ScanJsxAttributeValue. JSX attribute
    // strings do not treat backslashes as escapes and may contain raw line breaks.
    public SyntaxKind ScanJsxAttributeValue()
    {
        _tokenContainsInvalidEscape = false;
        _tokenUnterminated = false;
        var fullStart = _position;
        while (!AtEnd)
        {
            var rune = DecodeRuneAt(_position, out var size);
            if (!IsWhiteSpaceLike(rune))
            {
                break;
            }

            _position += size;
        }

        var tokenStart = _position;
        if (!AtEnd && Current is (byte)'"' or (byte)'\'')
        {
            var stringKind = ScanJsxAttributeString();
            Token = new Token(stringKind, fullStart, tokenStart, _position, false)
            {
                Unterminated = _tokenUnterminated,
            };
            return stringKind;
        }

        var kind = AtEnd ? SyntaxKind.EndOfFileToken : ScanToken();
        Token = new Token(kind, fullStart, tokenStart, _position, false)
        {
            ContainsInvalidEscape = _tokenContainsInvalidEscape,
            Unterminated = _tokenUnterminated,
        };
        return kind;
    }

    private SyntaxKind ScanJsxAttributeString()
    {
        var tokenStart = _position;
        var quote = Current;
        _position++;
        while (!AtEnd)
        {
            if (Current == quote)
            {
                _position++;
                return SyntaxKind.StringLiteral;
            }

            _position++;
        }

        _tokenUnterminated = true;
        ReportError(1002, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1002));
        return SyntaxKind.StringLiteral;
    }

    private SyntaxKind ScanToken()
    {
        if (AtEnd)
        {
            return SyntaxKind.EndOfFileToken;
        }

        var b = Current;
        if (IsAsciiIdentifierStart(b) || b >= 0x80 && IsUnicodeIdentifierStartAt(_position))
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
                return ScanTemplateLiteral(reportErrors: false);
            case (byte)'#':
                _position++;
                if (!AtEnd && (IsAsciiIdentifierStart(Current) || Current >= 0x80 && IsUnicodeIdentifierStartAt(_position)))
                {
                    ScanIdentifierCharacters();
                    return SyntaxKind.PrivateIdentifier;
                }

                ReportInvalidCharacterAtCurrent();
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
                // Like internal/scanner/scanner.go, scan a lone '>' token here. The
                // parser merges >>, >>>, >=, >>=, and >>>= only in expression context.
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
                ReportInvalidCharacterAtCurrent();
                return SyntaxKind.Unknown;
        }
    }

    private SyntaxKind ScanIdentifierOrKeyword()
    {
        var start = _position;
        ScanIdentifierCharacters();
        var hash = HashBytes(_bytes.Span[start.._position]) << 8 | (uint)(_position - start);
        if (Keywords.TryGetValue(hash, out var keyword) && MatchesKeyword(start, keyword))
        {
            return keyword;
        }

        return SyntaxKind.Identifier;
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
        // Mirrors internal/scanner/scanner.go scanNumber/scanNumberFragment/
        // scanHexDigits/scanBinaryOrOctalDigits from the pinned typescript-go scanner.
        var start = _position;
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
                var digitCount = radix == 16 ? ScanHexDigits() : ScanBinaryOrOctalDigits(radix);
                if (digitCount == 0)
                {
                    var code = radix == 16 ? 1125 : radix == 2 ? 1177 : 1178;
                    ReportError(code, new TextSpan(_position, 0), DiagnosticMessages.Format(code));
                }

                if (!AtEnd && Current == 'n')
                {
                    _position++;
                    return SyntaxKind.BigIntLiteral;
                }

                return SyntaxKind.NumericLiteral;
            }

            if (Peek(1) == '_')
            {
                ReportError(6188, new TextSpan(start + 1, 1), DiagnosticMessages.Format(6188));
                _position = start;
            }
        }

        var isInteger = true;
        if (Current == '.')
        {
            isInteger = false;
            _position++;
        }

        ScanNumberFragment();
        if (isInteger && !AtEnd && Current == '.')
        {
            isInteger = false;
            _position++;
            ScanNumberFragment();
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
            ScanNumberFragment();
            if (_position == exponentStart)
            {
                ReportError(17008, TextSpan.FromBounds(exponentStart - 1, _position), "An exponent value in a numeric literal must be specified.");
            }
        }

        SyntaxKind result;
        if (isInteger && !AtEnd && Current == 'n')
        {
            _position++;
            result = SyntaxKind.BigIntLiteral;
        }
        else
        {
            result = SyntaxKind.NumericLiteral;
        }

        ScanTrailingIdentifierAfterNumber();
        return result;
    }

    private int ScanHexDigits()
    {
        var digitCount = 0;
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        while (!AtEnd)
        {
            var current = Current;
            if (IsAsciiHexDigit(current))
            {
                allowSeparator = true;
                isPreviousTokenSeparator = false;
                digitCount++;
                _position++;
                continue;
            }

            if (current == '_')
            {
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                }
                else if (isPreviousTokenSeparator)
                {
                    ReportError(6189, new TextSpan(_position, 1), DiagnosticMessages.Format(6189));
                }
                else
                {
                    ReportError(6188, new TextSpan(_position, 1), DiagnosticMessages.Format(6188));
                }

                _position++;
                continue;
            }

            break;
        }

        if (isPreviousTokenSeparator)
        {
            ReportError(6188, new TextSpan(_position - 1, 1), DiagnosticMessages.Format(6188));
        }

        return digitCount;
    }

    private int ScanBinaryOrOctalDigits(int radix)
    {
        var digitCount = 0;
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        while (!AtEnd)
        {
            var current = Current;
            if (IsAsciiDigit(current) && current - '0' < radix)
            {
                allowSeparator = true;
                isPreviousTokenSeparator = false;
                digitCount++;
            }
            else if (current == '_')
            {
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                }
                else if (isPreviousTokenSeparator)
                {
                    ReportError(6189, new TextSpan(_position, 1), DiagnosticMessages.Format(6189));
                }
                else
                {
                    ReportError(6188, new TextSpan(_position, 1), DiagnosticMessages.Format(6188));
                }
            }
            else
            {
                break;
            }

            _position++;
        }

        if (isPreviousTokenSeparator)
        {
            ReportError(6188, new TextSpan(_position - 1, 1), DiagnosticMessages.Format(6188));
        }

        return digitCount;
    }

    private void ScanNumberFragment()
    {
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        while (!AtEnd)
        {
            var before = _position;
            while (!AtEnd && IsAsciiDigit(Current))
            {
                _position++;
            }

            if (_position > before)
            {
                allowSeparator = true;
                isPreviousTokenSeparator = false;
            }

            if (!AtEnd && Current == '_')
            {
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                }
                else if (isPreviousTokenSeparator)
                {
                    ReportError(6189, new TextSpan(_position, 1), DiagnosticMessages.Format(6189));
                }
                else
                {
                    ReportError(6188, new TextSpan(_position, 1), DiagnosticMessages.Format(6188));
                }

                _position++;
                continue;
            }

            break;
        }

        if (isPreviousTokenSeparator)
        {
            ReportError(6188, new TextSpan(_position - 1, 1), DiagnosticMessages.Format(6188));
        }
    }

    private void ScanTrailingIdentifierAfterNumber()
    {
        if (AtEnd)
        {
            return;
        }

        var current = Current;
        if (!IsAsciiIdentifierStart(current) && !(current >= 0x80 && IsUnicodeIdentifierStartAt(_position)))
        {
            return;
        }

        var identifierStart = _position;
        ScanIdentifierCharacters();
        ReportError(1351, TextSpan.FromBounds(identifierStart, _position), DiagnosticMessages.Format(1351));
        _position = identifierStart;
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
                ScanEscapeSequence(reportErrors: true);
                continue;
            }

            if (IsLineBreakAt(_position))
            {
                break;
            }

            _position++;
        }

        ReportError(1002, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1002));
        return SyntaxKind.StringLiteral;
    }

    private SyntaxKind ScanTemplateLiteral(bool reportErrors)
    {
        var tokenStart = _position;
        var startedWithBacktick = Current == (byte)'`';
        _position++;
        while (!AtEnd)
        {
            var current = Current;
            if (current == '`')
            {
                _position++;
                return startedWithBacktick ? SyntaxKind.NoSubstitutionTemplateLiteral : SyntaxKind.TemplateTail;
            }

            if (current == '\\')
            {
                ScanEscapeSequence(reportErrors);
                continue;
            }

            if (current == '$' && Peek(1) == '{')
            {
                _position += 2;
                return startedWithBacktick ? SyntaxKind.TemplateHead : SyntaxKind.TemplateMiddle;
            }

            _position++;
        }

        _tokenUnterminated = true;
        ReportError(1160, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1160));
        return startedWithBacktick ? SyntaxKind.NoSubstitutionTemplateLiteral : SyntaxKind.TemplateTail;
    }

    // Mirrors the string/template subset of internal/scanner/scanner.go scanEscapeSequence.
    // The parser re-scans template tokens so tagged templates can suppress errors for their
    // cooked values while untagged templates and ordinary strings validate eagerly.
    private void ScanEscapeSequence(bool reportErrors)
    {
        var start = _position;
        _position++;
        if (AtEnd)
        {
            _tokenContainsInvalidEscape = true;
            if (reportErrors)
            {
                ReportError(1126, TextSpan.FromBounds(start, _position), DiagnosticMessages.Format(1126));
            }

            return;
        }

        var ch = DecodeRuneAt(_position, out var size);
        _position += size;

        if (ch.Value == '\r')
        {
            if (!AtEnd && Current == '\n')
            {
                _position++;
            }

            return;
        }

        if (ch.Value is '\n' or 0x2028 or 0x2029)
        {
            return;
        }

        if (ch.IsAscii && ch.Value is >= '0' and <= '7')
        {
            if (ch.Value == '0' && !IsAsciiDigit(Peek(0)))
            {
                return;
            }

            var maxAdditionalDigits = ch.Value <= '3' ? 2 : 1;
            for (var i = 0; i < maxAdditionalDigits && !AtEnd && IsOctalDigit(Current); i++)
            {
                _position++;
            }

            var digits = _source.ToString(start + 1, _position - start - 1);
            var value = 0;
            foreach (var digit in digits)
            {
                value = value * 8 + (digit - '0');
            }

            _tokenContainsInvalidEscape = true;
            if (reportErrors)
            {
                ReportError(1487, TextSpan.FromBounds(start, _position), DiagnosticMessages.Format(1487, $"\\x{value:x2}"));
            }

            return;
        }

        if (ch.IsAscii && ch.Value is '8' or '9')
        {
            _tokenContainsInvalidEscape = true;
            if (reportErrors)
            {
                var escape = _source.ToString(start, _position - start);
                ReportError(1488, TextSpan.FromBounds(start, _position), DiagnosticMessages.Format(1488, escape));
            }

            return;
        }

        if (ch.Value == 'x')
        {
            ScanHexEscape(reportErrors);
        }
        else if (ch.Value == 'u')
        {
            ScanUnicodeEscape(start, reportErrors);
        }
    }

    private void ScanHexEscape(bool reportErrors)
    {
        var count = 0;
        while (count < 2 && !AtEnd && IsAsciiHexDigit(Current))
        {
            count++;
            _position++;
        }

        if (count < 2)
        {
            _tokenContainsInvalidEscape = true;
            if (reportErrors)
            {
                ReportError(1125, new TextSpan(_position, AtEnd ? 0 : 1), DiagnosticMessages.Format(1125));
            }
        }
    }

    private void ScanUnicodeEscape(int escapeStart, bool reportErrors)
    {
        _position = escapeStart + 2;
        if (!AtEnd && Current == '{')
        {
            _position++;
            var digitsStart = _position;
            var digitCount = 0;
            var outOfRange = false;
            ulong codePoint = 0;
            while (!AtEnd && IsAsciiHexDigit(Current))
            {
                if (digitCount < 8)
                {
                    codePoint = codePoint * 16 + (ulong)HexValue(Current);
                    if (codePoint > 0x10FFFF)
                    {
                        outOfRange = true;
                    }
                }
                else
                {
                    outOfRange = true;
                }

                digitCount++;
                _position++;
            }

            if (digitCount == 0)
            {
                _tokenContainsInvalidEscape = true;
                if (reportErrors)
                {
                    ReportError(1125, new TextSpan(_position, 0), DiagnosticMessages.Format(1125));
                }

                return;
            }

            var invalid = false;
            if (outOfRange)
            {
                invalid = true;
                if (reportErrors)
                {
                    ReportError(1198, TextSpan.FromBounds(digitsStart, _position), DiagnosticMessages.Format(1198));
                }
            }

            if (AtEnd)
            {
                invalid = true;
                if (reportErrors)
                {
                    ReportError(1126, new TextSpan(_position, 0), DiagnosticMessages.Format(1126));
                }
            }
            else if (Current == '}')
            {
                _position++;
            }
            else
            {
                invalid = true;
                if (reportErrors)
                {
                    ReportError(1199, new TextSpan(_position, 1), DiagnosticMessages.Format(1199));
                }
            }

            if (invalid)
            {
                _tokenContainsInvalidEscape = true;
            }

            return;
        }

        var fixedDigitCount = 0;
        while (fixedDigitCount < 4 && !AtEnd && IsAsciiHexDigit(Current))
        {
            fixedDigitCount++;
            _position++;
        }

        if (fixedDigitCount < 4)
        {
            _tokenContainsInvalidEscape = true;
            if (reportErrors)
            {
                ReportError(1125, new TextSpan(_position, AtEnd ? 0 : 1), DiagnosticMessages.Format(1125));
            }
        }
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
                    if (IsLineBreakAt(_position))
                    {
                        sawLineBreak = true;
                    }

                    _position++;
                }

                if (AtEnd)
                {
                    ReportError(1010, new TextSpan(_position, 0), DiagnosticMessages.Format(1010, "*/"));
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

            if (b >= 0x80)
            {
                var status = Rune.DecodeFromUtf8(_bytes.Span[_position..], out var rune, out var consumed);
                if (status == OperationStatus.Done && Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator)
                {
                    _position += consumed;
                    continue;
                }
            }

            break;
        }

        return sawLineBreak;
    }

    private void SkipSingleLineComment()
    {
        while (!AtEnd && !IsLineBreakAt(_position))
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

    private bool MatchesKeyword(int start, SyntaxKind kind)
    {
        var text = kind.GetText();
        if (_position - start != text.Length)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (_bytes.Span[start + i] != (byte)text[i])
            {
                return false;
            }
        }

        return true;
    }

    private byte PeekAt(int position) => (uint)position < (uint)_bytes.Length ? _bytes.Span[position] : (byte)0;

    private Rune DecodeRuneAt(int position, out int size)
    {
        var status = Rune.DecodeFromUtf8(_bytes.Span[position..], out var rune, out size);
        if (status == OperationStatus.Done)
        {
            return rune;
        }

        size = 1;
        return new Rune(_bytes.Span[position]);
    }

    private static bool IsIdentifierPartRune(Rune rune) => rune.IsAscii
        ? IsAsciiIdentifierPart((byte)rune.Value)
        : IsUnicodeIdentifierPart(rune);

    private static bool IsLineBreakRune(Rune rune) => rune.Value is '\r' or '\n' or 0x2028 or 0x2029;

    private static bool IsWhiteSpaceLike(Rune rune) => Rune.IsWhiteSpace(rune) || IsLineBreakRune(rune);

    private bool IsLineBreakAt(int position)
    {
        if (position >= _bytes.Length)
        {
            return false;
        }

        var b = _bytes.Span[position];
        return b is (byte)'\r' or (byte)'\n' ||
            b == 0xE2 && PeekAt(position + 1) == 0x80 && PeekAt(position + 2) is 0xA8 or 0xA9;
    }

    private bool IsRegularExpressionFlagPartAt(int position, out int size)
    {
        size = 0;
        if (position >= _bytes.Length)
        {
            return false;
        }

        var b = _bytes.Span[position];
        if (b < 0x80)
        {
            if (!IsAsciiIdentifierPart(b))
            {
                return false;
            }

            size = 1;
            return true;
        }

        var status = Rune.DecodeFromUtf8(_bytes.Span[position..], out var rune, out size);
        return status == OperationStatus.Done && IsUnicodeIdentifierPart(rune);
    }

    private void ValidateRegularExpressionFlags(int start, int end)
    {
        const string knownFlags = "dgimsuvy";
        var seen = 0;
        var position = start;
        while (position < end)
        {
            Rune.DecodeFromUtf8(_bytes.Span[position..end], out var rune, out var size);
            var index = rune.IsAscii ? knownFlags.IndexOf((char)rune.Value) : -1;
            if (index < 0)
            {
                ReportError(1499, new TextSpan(position, size), DiagnosticMessages.Format(1499));
            }
            else if ((seen & (1 << index)) != 0)
            {
                ReportError(1500, new TextSpan(position, size), DiagnosticMessages.Format(1500));
            }
            else
            {
                seen |= 1 << index;
            }

            position += size;
        }
    }

    private byte Current => _bytes.Span[_position];

    private byte Peek(int offset)
    {
        var index = _position + offset;
        return (uint)index < (uint)_bytes.Length ? _bytes.Span[index] : (byte)0;
    }

    private bool AtEnd => _position >= _bytes.Length;

    private void ReportInvalidCharacterAtCurrent()
    {
        if (AtEnd)
        {
            return;
        }

        var start = _position;
        var status = Rune.DecodeFromUtf8(_bytes.Span[_position..], out var rune, out var consumed);
        var size = status == OperationStatus.Done ? consumed : 1;
        var value = status == OperationStatus.Done ? rune.Value : _bytes.Span[_position];
        _position += size;
        var display = value >= 0x20 && value < 0x7F
            ? ((char)value).ToString()
            : string.Create(CultureInfo.InvariantCulture, $"U+{value:X4}");
        ReportError(1127, new TextSpan(start, size), $"Invalid character '{display}'.");
    }

    private void ReportError(int code, TextSpan span, string message)
    {
        if (_reportError is not null)
        {
            _reportError(code, span, message);
            return;
        }

        _diagnostics.ReportError(_source, span, code, message);
    }

    private static FrozenDictionary<ulong, SyntaxKind> CreateKeywordTable()
    {
        var result = new Dictionary<ulong, SyntaxKind>();
        for (var kind = SyntaxFacts.FirstKeyword; kind <= SyntaxFacts.LastKeyword; kind++)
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

    private bool IsUnicodeIdentifierStartAt(int position)
    {
        if (position >= _bytes.Length)
        {
            return false;
        }

        var status = Rune.DecodeFromUtf8(_bytes.Span[position..], out var rune, out _);
        return status == OperationStatus.Done && IsUnicodeIdentifierStart(rune);
    }

    private static bool IsUnicodeIdentifierStart(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber ||
        rune.Value is 0x1885 or 0x1886 or 0x2118 or 0x212E or 0x309B or 0x309C;

    private static bool IsAsciiIdentifierStart(byte b) => b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or (byte)'_' or (byte)'$';

    private static bool IsAsciiIdentifierPart(byte b) => IsAsciiIdentifierStart(b) || IsAsciiDigit(b);

    private static bool IsAsciiDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool IsOctalDigit(byte b) => b is >= (byte)'0' and <= (byte)'7';

    private static bool IsAsciiHexDigit(byte b) => IsAsciiDigit(b) || b is >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        _ => b - 'A' + 10,
    };

    private static bool IsWhiteSpaceByte(byte b) => b is (byte)' ' or (byte)'\t' or 0x0B or 0x0C;

    private static bool IsUnicodeIdentifierPart(Rune rune) => IsUnicodeIdentifierStart(rune) ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation ||
        rune.Value is 0x00B7 or 0x0387 or 0x19DA or 0x200C or 0x200D || rune.Value is >= 0x1369 and <= 0x1371;
}

public readonly record struct ScannerState(int Position, Token Token);
