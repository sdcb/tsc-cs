using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public sealed class Scanner
{
    private const byte AsciiIdentifierStart = 1;
    private const byte AsciiIdentifierPart = 2;
    private const byte AsciiDigit = 4;
    private const byte AsciiWhitespace = 8;
    private const byte AsciiLineBreak = 16;
    private const byte AsciiStringStop = 64;
    private const byte AsciiTemplateStop = 128;

    private static ReadOnlySpan<byte> AsciiCharacterTable =>
    [
         0,  0,  0,  0,  0,  0,  0,  0,  0,  8, 16,  8,  8, 16,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         8,  0, 64,  0, 131,  0,  0, 64,  0,  0,  0,  0,  0,  0,  0,  0,
        38, 38, 38, 38, 38, 38, 38, 38, 38, 38,  0,  0,  0,  0,  0,  0,
         0, 35, 35, 35, 35, 35, 35,  3,  3,  3,  3,  3,  3,  3,  3,  3,
         3,  3,  3,  3,  3,  3,  3,  3,  3,  3,  3,  0, 192,  0,  0,  3,
        128, 35, 35, 35, 35, 35, 35,  3,  3,  3,  3,  3,  3,  3,  3,  3,
         3,  3,  3,  3,  3,  3,  3,  3,  3,  3,  3,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0, 64,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,  0,
    ];

    // Positions remain UTF-8 byte offsets to match the pinned Go oracle's scanner/AST ranges.
    // Unicode classification is rune-aware, and public line/column conversion stays in UTF-16
    // code units (SourceText.GetLinePosition). A future UTF-16 scanner path would need a
    // coordinated PositionMap-style span migration rather than mixing offset units mid-tree.
    private const ulong KeywordHashMultiplier = 0xCEA19AA30195551FUL;

    // The 85 ASCII keywords are contiguous from BreakKeyword through DeferKeyword.
    // A multiplicative perfect hash maps their (length, first-four-bytes) key into
    // a compact slot table without per-process dictionary construction.
    private static ReadOnlySpan<byte> KeywordSlots =>
    [
         0, 75, 0, 0, 0, 0, 0, 32, 0, 39, 0, 0, 0, 0, 0, 0,
        54, 0, 0, 71, 0, 37, 0, 0, 0, 0, 52, 0, 15, 0, 9, 0,
        0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 56, 0, 0, 67, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 59, 0, 0, 0, 19, 0,
        0, 0, 0, 0, 65, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 21, 0, 0, 0, 0, 0, 0, 0, 7,
        0, 0, 0, 0, 64, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 43, 0, 0, 0, 27, 0, 0, 0, 0, 3, 17,
        0, 0, 0, 0, 77, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 42, 6, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 33, 61, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 25, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 85, 0, 0, 0, 0,
        34, 0, 0, 23, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 74, 0, 0, 0, 0, 0, 82, 0,
        11, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 79,
        0, 0, 46, 0, 66, 44, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 68, 0, 0, 0, 22, 0, 0, 0, 0, 0, 0,
        78, 0, 0, 0, 0, 30, 0, 0, 40, 0, 0, 0, 0, 0, 0, 0,
        38, 0, 0, 0, 0, 0, 0, 0, 0, 13, 0, 76, 36, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 72, 0, 0, 24, 26, 0, 5, 0, 0, 0,
        0, 0, 0, 0, 0, 14, 0, 31, 50, 0, 0, 49, 0, 0, 0, 55,
        18, 0, 0, 0, 0, 0, 83, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 45, 0, 0, 0, 0, 58, 0, 0, 80, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 10, 0, 81, 0, 73, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 70, 0, 0, 51, 0,
        0, 0, 0, 0, 29, 0, 0, 0, 0, 0, 0, 16, 0, 1, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 8, 53, 0, 0, 48, 0, 60,
        0, 0, 0, 0, 0, 0, 0, 0, 62, 69, 35, 20, 0, 0, 4, 0,
        0, 0, 2, 0, 0, 0, 47, 0, 0, 28, 0, 0, 0, 0, 0, 0,
        41, 0, 0, 0, 0, 0, 0, 57, 0, 0, 0, 63, 0, 84, 0, 0,
    ];

    private static ReadOnlySpan<ulong> KeywordKeys =>
    [
        0x0000000561657262UL, 0x0000000465736163UL, 0x0000000563746163UL, 0x0000000573616C63UL,
        0x00000005736E6F63UL, 0x00000008746E6F63UL, 0x0000000875626564UL, 0x0000000761666564UL,
        0x00000006656C6564UL, 0x0000000200006F64UL, 0x0000000465736C65UL, 0x000000046D756E65UL,
        0x000000066F707865UL, 0x0000000765747865UL, 0x00000005736C6166UL, 0x00000007616E6966UL,
        0x0000000300726F66UL, 0x00000008636E7566UL, 0x0000000200006669UL, 0x000000066F706D69UL,
        0x0000000200006E69UL, 0x0000000A74736E69UL, 0x000000030077656EUL, 0x000000046C6C756EUL,
        0x0000000675746572UL, 0x0000000565707573UL, 0x0000000674697773UL, 0x0000000473696874UL,
        0x000000056F726874UL, 0x0000000465757274UL, 0x0000000300797274UL, 0x0000000665707974UL,
        0x0000000300726176UL, 0x0000000464696F76UL, 0x000000056C696877UL, 0x0000000468746977UL,
        0x0000000A6C706D69UL, 0x0000000965746E69UL, 0x000000030074656CUL, 0x000000076B636170UL,
        0x0000000776697270UL, 0x00000009746F7270UL, 0x000000066C627570UL, 0x0000000674617473UL,
        0x000000056C656979UL, 0x0000000874736261UL, 0x0000000865636361UL, 0x0000000200007361UL,
        0x0000000765737361UL, 0x0000000665737361UL, 0x0000000300796E61UL, 0x000000056E797361UL,
        0x0000000569617761UL, 0x000000076C6F6F62UL, 0x0000000B736E6F63UL, 0x000000076C636564UL,
        0x0000000300746567UL, 0x00000009656D6D69UL, 0x0000000565666E69UL, 0x0000000972746E69UL,
        0x0000000200007369UL, 0x000000056F79656BUL, 0x0000000675646F6DUL, 0x00000009656D616EUL,
        0x000000056576656EUL, 0x000000030074756FUL, 0x0000000864616572UL, 0x0000000775716572UL,
        0x00000006626D756EUL, 0x00000006656A626FUL, 0x0000000969746173UL, 0x0000000300746573UL,
        0x0000000669727473UL, 0x00000006626D7973UL, 0x0000000465707974UL, 0x0000000965646E75UL,
        0x0000000671696E75UL, 0x000000076E6B6E75UL, 0x000000056E697375UL, 0x000000046D6F7266UL,
        0x00000006626F6C67UL, 0x0000000669676962UL, 0x000000087265766FUL, 0x000000020000666FUL,
        0x0000000565666564UL,
    ];

    // Remaining bytes after the first four (already matched by KeywordKeys), packed
    // little-endian. This avoids materializing keyword text and indexing strings on the
    // scanner hot path.
    private static ReadOnlySpan<ulong> KeywordSuffixes =>
    [
        0x000000000000006BUL, 0x0000000000000000UL, 0x0000000000000068UL, 0x0000000000000073UL,
        0x0000000000000074UL, 0x0000000065756E69UL, 0x0000000072656767UL, 0x0000000000746C75UL,
        0x0000000000006574UL, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL,
        0x0000000000007472UL, 0x000000000073646EUL, 0x0000000000000065UL, 0x0000000000796C6CUL,
        0x0000000000000000UL, 0x000000006E6F6974UL, 0x0000000000000000UL, 0x0000000000007472UL,
        0x0000000000000000UL, 0x0000666F65636E61UL, 0x0000000000000000UL, 0x0000000000000000UL,
        0x0000000000006E72UL, 0x0000000000000072UL, 0x0000000000006863UL, 0x0000000000000000UL,
        0x0000000000000077UL, 0x0000000000000000UL, 0x0000000000000000UL, 0x000000000000666FUL,
        0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000065UL, 0x0000000000000000UL,
        0x000073746E656D65UL, 0x0000006563616672UL, 0x0000000000000000UL, 0x0000000000656761UL,
        0x0000000000657461UL, 0x0000006465746365UL, 0x0000000000006369UL, 0x0000000000006369UL,
        0x0000000000000064UL, 0x0000000074636172UL, 0x00000000726F7373UL, 0x0000000000000000UL,
        0x0000000000737472UL, 0x0000000000007472UL, 0x0000000000000000UL, 0x0000000000000063UL,
        0x0000000000000074UL, 0x00000000006E6165UL, 0x00726F7463757274UL, 0x0000000000657261UL,
        0x0000000000000000UL, 0x0000006574616964UL, 0x0000000000000072UL, 0x0000006369736E69UL,
        0x0000000000000000UL, 0x0000000000000066UL, 0x000000000000656CUL, 0x0000006563617073UL,
        0x0000000000000072UL, 0x0000000000000000UL, 0x00000000796C6E6FUL, 0x0000000000657269UL,
        0x0000000000007265UL, 0x0000000000007463UL, 0x0000007365696673UL, 0x0000000000000000UL,
        0x000000000000676EUL, 0x0000000000006C6FUL, 0x0000000000000000UL, 0x00000064656E6966UL,
        0x0000000000006575UL, 0x00000000006E776FUL, 0x0000000000000067UL, 0x0000000000000000UL,
        0x0000000000006C61UL, 0x000000000000746EUL, 0x0000000065646972UL, 0x0000000000000000UL,
        0x0000000000000072UL,
    ];

    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly byte[] _bytes;
    private readonly bool _isJsx;
    private Action<int, TextSpan, string>? _reportError;
    private int _position;
    private bool _tokenContainsInvalidEscape;
    private bool _tokenContainsEscape;
    private bool _tokenUnterminated;
    private List<CommentDirective>? _commentDirectives;
    private HashSet<int>? _commentDirectiveStarts;

    public Scanner(SourceText source, DiagnosticBag diagnostics, int start = 0, bool isJsx = false)
    {
        _source = source;
        _diagnostics = diagnostics;
        _isJsx = isJsx;
        if (!MemoryMarshal.TryGetArray(source.Memory, out var segment) ||
            segment.Array is null || segment.Offset != 0 || segment.Count != segment.Array.Length)
        {
            throw new InvalidOperationException("Scanner requires a whole-array backed SourceText.");
        }

        _bytes = segment.Array;
        _position = Math.Clamp(start, 0, _bytes.Length);
        Token = new Token(SyntaxKind.Unknown, start, start, start, false);
    }

    public int Position => _position;

    public Token Token { get; private set; }

    public IReadOnlyList<CommentDirective> CommentDirectives => _commentDirectives ?? [];

    internal void SetErrorReporter(Action<int, TextSpan, string>? reportError) => _reportError = reportError;

    public void NextToken()
    {
        var bytes = _bytes;
        var length = bytes.Length;
        var fullStart = _position;
        var precedingLineBreak = false;
        if ((uint)fullStart < (uint)length)
        {
            var firstByte = bytes[fullStart];
            if (fullStart == 0 || firstByte >= 0x80 || firstByte == '/')
            {
                precedingLineBreak = SkipTrivia();
            }
            else
            {
                var table = AsciiCharacterTable;
                var characterClass = table[firstByte];
                if ((characterClass & (AsciiWhitespace | AsciiLineBreak)) != 0)
                {
                    // Spaces and line breaks dominate trivia. Consume their ASCII runs inline and
                    // leave comments, shebangs, BOMs, and Unicode spaces on the full SkipTrivia path.
                    var position = fullStart;
                    while (true)
                    {
                        if ((characterClass & AsciiWhitespace) != 0)
                        {
                            position++;
                        }
                        else if ((characterClass & AsciiLineBreak) != 0)
                        {
                            precedingLineBreak = true;
                            position += firstByte == '\r' && position + 1 < length && bytes[position + 1] == '\n' ? 2 : 1;
                        }
                        else
                        {
                            break;
                        }

                        if (position >= length)
                        {
                            break;
                        }

                        firstByte = bytes[position];
                        characterClass = table[firstByte];
                    }

                    _position = position;
                    if ((uint)position < (uint)length && (firstByte >= 0x80 || firstByte == '/'))
                    {
                        precedingLineBreak |= SkipTrivia();
                    }
                }
            }
        }

        var start = _position;
        _tokenContainsInvalidEscape = false;
        _tokenContainsEscape = false;
        _tokenUnterminated = false;
        var kind = ScanToken();

        Token = new Token(
            kind,
            fullStart,
            start,
            _position,
            precedingLineBreak,
            _tokenContainsInvalidEscape,
            _tokenUnterminated,
            _tokenContainsEscape);
    }

    public void ResetTo(int start)
    {
        _position = Math.Clamp(start, 0, _bytes.Length);
        NextToken();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ScannerState CaptureState() => new(
        _position,
        Token,
        _commentDirectives is { Count: > 0 } ? _commentDirectives.ToArray() : null,
        _commentDirectiveStarts is { Count: > 0 } ? _commentDirectiveStarts.ToArray() : null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RestoreState(ScannerState state)
    {
        _position = state.Position;
        Token = state.Token;
        if (state.CommentDirectives is null)
        {
            _commentDirectives = null;
            _commentDirectiveStarts = null;
        }
        else
        {
            _commentDirectives = [.. state.CommentDirectives];
            _commentDirectiveStarts = state.CommentDirectiveStarts is null
                ? []
                : [.. state.CommentDirectiveStarts];
        }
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

            var b = _bytes[position];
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
            var bodyEnd = position;
            position++;
            var flagsStart = position;
            while (position < _bytes.Length && IsRegularExpressionFlagPartAt(position, out var size))
            {
                position += size;
            }

            if (reportErrors)
            {
                ValidateRegularExpressionFlags(flagsStart, position);
                var hasUnicodeFlag = false;
                for (var flagPosition = flagsStart; flagPosition < position; flagPosition++)
                {
                    if (_bytes[flagPosition] is (byte)'u' or (byte)'v')
                    {
                        hasUnicodeFlag = true;
                        break;
                    }
                }

                ValidateRegularExpressionEscapes(bodyStart, bodyEnd, hasUnicodeFlag);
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
                var b = _bytes[position];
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

            while (position > bodyStart && (_bytes[position - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)';'))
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
            var b = Current;
            if (b < 0x80)
            {
                if (b is (byte)'{' or (byte)'<')
                {
                    break;
                }

                if (b == '>')
                {
                    ReportError(1382, new TextSpan(_position, 1), DiagnosticMessages.Format(1382));
                }
                else if (b == '}')
                {
                    ReportError(1381, new TextSpan(_position, 1), DiagnosticMessages.Format(1381));
                }

                var isAsciiLineBreak = b is (byte)'\r' or (byte)'\n';
                if (isAsciiLineBreak && !sawNonWhitespace)
                {
                    sawLineBreakWhileOnlyWhitespace = true;
                }
                else if (isAsciiLineBreak && !allowMultilineJsxText && sawNonWhitespace)
                {
                    break;
                }
                else if ((AsciiCharacterTable[b] & (AsciiWhitespace | AsciiLineBreak)) == 0)
                {
                    sawNonWhitespace = true;
                }

                _position++;
                continue;
            }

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
        if (token.Kind != SyntaxKind.Identifier &&
            token.Kind != SyntaxKind.PrivateIdentifier &&
            !token.Kind.IsKeyword())
        {
            return token.Kind;
        }

        var position = token.End;
        var sawDash = false;
        while (position < _bytes.Length)
        {
            var current = _bytes[position];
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
        var kind = sawDash || token.Kind == SyntaxKind.PrivateIdentifier
            ? SyntaxKind.Identifier
            : token.Kind;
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

        // Provenance: pinned typescript-go internal/scanner/scanner.go ScanJsxAttributeValue
        // delegates non-string values to Scan(), which resets FullStart after the initial
        // whitespace and treats comments as ordinary trivia before the initializer token.
        fullStart = tokenStart;
        var precedingLineBreak = SkipTrivia();
        tokenStart = _position;
        var kind = AtEnd ? SyntaxKind.EndOfFileToken : ScanToken();
        Token = new Token(kind, fullStart, tokenStart, _position, precedingLineBreak)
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
        var asciiClass = AsciiCharacterTable[b];
        if ((asciiClass & AsciiIdentifierStart) != 0 ||
            IsIdentifierStartAt(_position))
        {
            return ScanIdentifierOrKeyword();
        }

        if ((asciiClass & AsciiDigit) != 0 || b == '.' && IsAsciiDigit(Peek(1)))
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
                if (!AtEnd && IsIdentifierStartAt(_position))
                {
                    _ = ScanIdentifierCharacters();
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
                if (Peek(1) == '.' && Peek(2) == '.')
                {
                    _position += 3;
                    return SyntaxKind.DotDotDotToken;
                }

                _position++;
                return SyntaxKind.DotToken;
            case (byte)'?':
                var afterQuestion = Peek(1);
                if (afterQuestion == '.')
                {
                    if (!IsAsciiDigit(Peek(2)))
                    {
                        _position += 2;
                        return SyntaxKind.QuestionDotToken;
                    }
                }
                else if (afterQuestion == '?')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.QuestionQuestionEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.QuestionQuestionToken;
                }

                _position++;
                return SyntaxKind.QuestionToken;
            case (byte)'=':
                var afterEquals = Peek(1);
                if (afterEquals == '=')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.EqualsEqualsEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.EqualsEqualsToken;
                }

                if (afterEquals == '>')
                {
                    _position += 2;
                    return SyntaxKind.EqualsGreaterThanToken;
                }

                _position++;
                return SyntaxKind.EqualsToken;
            case (byte)'!':
                var afterExclamation = Peek(1);
                if (afterExclamation == '=')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.ExclamationEqualsEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.ExclamationEqualsToken;
                }

                _position++;
                return SyntaxKind.ExclamationToken;
            case (byte)'<':
                var afterLessThan = Peek(1);
                if (afterLessThan == '<')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.LessThanLessThanEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.LessThanLessThanToken;
                }

                if (afterLessThan == '=')
                {
                    _position += 2;
                    return SyntaxKind.LessThanEqualsToken;
                }

                if (_isJsx && afterLessThan == '/' && Peek(2) != '*')
                {
                    _position += 2;
                    return SyntaxKind.LessThanSlashToken;
                }

                _position++;
                return SyntaxKind.LessThanToken;
            case (byte)'>':
                // Like internal/scanner/scanner.go, scan a lone '>' token here. The
                // parser merges >>, >>>, >=, >>=, and >>>= only in expression context.
                _position++;
                return SyntaxKind.GreaterThanToken;
            case (byte)'+':
                var afterPlus = Peek(1);
                if (afterPlus == '+')
                {
                    _position += 2;
                    return SyntaxKind.PlusPlusToken;
                }

                if (afterPlus == '=')
                {
                    _position += 2;
                    return SyntaxKind.PlusEqualsToken;
                }

                _position++;
                return SyntaxKind.PlusToken;
            case (byte)'-':
                var afterMinus = Peek(1);
                if (afterMinus == '-')
                {
                    _position += 2;
                    return SyntaxKind.MinusMinusToken;
                }

                if (afterMinus == '=')
                {
                    _position += 2;
                    return SyntaxKind.MinusEqualsToken;
                }

                _position++;
                return SyntaxKind.MinusToken;
            case (byte)'*':
                var afterAsterisk = Peek(1);
                if (afterAsterisk == '*')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.AsteriskAsteriskEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.AsteriskAsteriskToken;
                }

                if (afterAsterisk == '=')
                {
                    _position += 2;
                    return SyntaxKind.AsteriskEqualsToken;
                }

                _position++;
                return SyntaxKind.AsteriskToken;
            case (byte)'/':
                if (Peek(1) == '=')
                {
                    _position += 2;
                    return SyntaxKind.SlashEqualsToken;
                }

                _position++;
                return SyntaxKind.SlashToken;
            case (byte)'%':
                if (Peek(1) == '=')
                {
                    _position += 2;
                    return SyntaxKind.PercentEqualsToken;
                }

                _position++;
                return SyntaxKind.PercentToken;
            case (byte)'&':
                var afterAmpersand = Peek(1);
                if (afterAmpersand == '&')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.AmpersandAmpersandEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.AmpersandAmpersandToken;
                }

                if (afterAmpersand == '=')
                {
                    _position += 2;
                    return SyntaxKind.AmpersandEqualsToken;
                }

                _position++;
                return SyntaxKind.AmpersandToken;
            case (byte)'|':
                var afterBar = Peek(1);
                if (afterBar == '|')
                {
                    if (Peek(2) == '=')
                    {
                        _position += 3;
                        return SyntaxKind.BarBarEqualsToken;
                    }

                    _position += 2;
                    return SyntaxKind.BarBarToken;
                }

                if (afterBar == '=')
                {
                    _position += 2;
                    return SyntaxKind.BarEqualsToken;
                }

                _position++;
                return SyntaxKind.BarToken;
            case (byte)'^':
                if (Peek(1) == '=')
                {
                    _position += 2;
                    return SyntaxKind.CaretEqualsToken;
                }

                _position++;
                return SyntaxKind.CaretToken;
            default:
                // Provenance: pinned typescript-go internal/scanner/scanner.go
                // Scan main loop (utf8.RuneError check before scanInvalidCharacter).
                // A UTF-8 decoding failure or a literal U+FFFD is the non-text file
                // marker: report TS1490 once at the file start, consume the rest of the
                // source, and let the parser apply its ordinary unexpected-token recovery.
                if (b >= 0x80)
                {
                    var status = Rune.DecodeFromUtf8(_bytes.AsSpan(_position), out var rune, out _);
                    if (status != OperationStatus.Done || rune.Value == 0xFFFD)
                    {
                        ReportError(1490, new TextSpan(0, 0), DiagnosticMessages.Format(1490));
                        _position = _bytes.Length;
                        return SyntaxKind.NonTextFileMarkerTrivia;
                    }
                }

                ReportInvalidCharacterAtCurrent();
                return SyntaxKind.Unknown;
        }
    }

    private SyntaxKind ScanIdentifierOrKeyword()
    {
        var start = _position;
        var hasEscape = ScanIdentifierCharacters();
        var length = _position - start;
        if (hasEscape)
        {
            var escapedKeyword = DecodeEscapedKeywordKind(start, length);
            if (escapedKeyword != SyntaxKind.Identifier)
            {
                _tokenContainsEscape = true;
                return escapedKeyword;
            }

            return SyntaxKind.Identifier;
        }

        if ((uint)(length - 2) > 9)
        {
            return SyntaxKind.Identifier;
        }

        uint prefix;
        if (length >= 4)
        {
            prefix = BinaryPrimitives.ReadUInt32LittleEndian(_bytes.AsSpan(start, 4));
        }
        else
        {
            prefix = (uint)(_bytes[start] | _bytes[start + 1] << 8);
            if (length == 3)
            {
                prefix |= (uint)_bytes[start + 2] << 16;
            }
        }

        var key = ((ulong)(uint)length << 32) | prefix;
        var slot = KeywordSlots[(int)((key * KeywordHashMultiplier) >> 55)];
        if (slot != 0 && KeywordKeys[slot - 1] == key)
        {
            var keyword = (SyntaxKind)((int)SyntaxFacts.FirstKeyword + slot - 1);
            if (length <= 4 || MatchesKeyword(start, length, slot))
            {
                return keyword;
            }
        }

        return SyntaxKind.Identifier;
    }

    private SyntaxKind DecodeEscapedKeywordKind(int start, int length)
    {
        var builder = new System.Text.StringBuilder(length);
        var end = start + length;
        var position = start;
        while (position < end)
        {
            if (_bytes[position] == (byte)'\\' &&
                TryReadUnicodeEscapeAt(position, out var rune, out var escapedLength))
            {
                if (rune.Value >= 0x80)
                {
                    return SyntaxKind.Identifier;
                }

                builder.Append((char)rune.Value);
                position += escapedLength;
                continue;
            }

            if (_bytes[position] >= 0x80)
            {
                return SyntaxKind.Identifier;
            }

            builder.Append((char)_bytes[position]);
            position++;
        }

        return SyntaxFacts.GetKeywordKind(builder.ToString());
    }

    private bool ScanIdentifierCharacters()
    {
        var bytes = _bytes;
        var length = bytes.Length;
        var position = _position;
        var hasEscape = false;
        if (position >= length)
        {
            return false;
        }

        if (bytes[position] == (byte)'\\')
        {
            if (!TryReadUnicodeEscapeAt(position, out var escapedStart, out var escapedLength) ||
                !IsUnicodeIdentifierStart(escapedStart))
            {
                return false;
            }

            hasEscape = true;
            position += escapedLength;
        }
        else if (bytes[position] < 0x80)
        {
            position++;
        }
        else
        {
            var status = Rune.DecodeFromUtf8(bytes.AsSpan(position), out var firstRune, out var consumed);
            if (status != OperationStatus.Done || !IsUnicodeIdentifierStart(firstRune))
            {
                return false;
            }

            position += consumed;
        }

        while (position < length)
        {
            if (bytes[position] == (byte)'\\')
            {
                if (!TryReadUnicodeEscapeAt(position, out var escapedPart, out var escapedLength) ||
                    !IsUnicodeIdentifierPart(escapedPart))
                {
                    break;
                }

                hasEscape = true;
                position += escapedLength;
                continue;
            }

            if (bytes[position] < 0x80)
            {
                if ((AsciiCharacterTable[bytes[position]] & AsciiIdentifierPart) == 0)
                {
                    break;
                }

                position++;
                continue;
            }

            var status = Rune.DecodeFromUtf8(bytes.AsSpan(position), out var rune, out var consumed);
            if (status != OperationStatus.Done || !IsUnicodeIdentifierPart(rune))
            {
                break;
            }

            position += consumed;
        }

        _position = position;
        return hasEscape;
    }

    private SyntaxKind ScanNumber()
    {
        // Mirrors internal/scanner/scanner.go scanNumber/scanNumberFragment/
        // scanHexDigits/scanBinaryOrOctalDigits from the pinned typescript-go scanner.
        var start = _position;
        var bytes = _bytes;
        var length = bytes.Length;
        var firstByte = bytes[start];
        if (firstByte is >= (byte)'1' and <= (byte)'9')
        {
            var position = start + 1;
            while (position < length && IsAsciiDigit(bytes[position]))
            {
                position++;
            }

            if (position == length ||
                bytes[position] < 0x80 && bytes[position] != '.' && !IsAsciiIdentifierStart(bytes[position]))
            {
                _position = position;
                return SyntaxKind.NumericLiteral;
            }
        }

        var fixedPartEnd = start;
        var fixedPartAlreadyScanned = false;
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
                ScanNumberFragment();
                fixedPartEnd = _position;
                fixedPartAlreadyScanned = true;
            }
            else
            {
                var digitsStart = start + 1;
                var position = digitsStart;
                var isOctal = true;
                while (position < length && IsAsciiDigit(bytes[position]))
                {
                    if (bytes[position] > '7')
                    {
                        isOctal = false;
                    }

                    position++;
                }

                if (position > digitsStart)
                {
                    _position = position;
                    if (!isOctal)
                    {
                        ReportError(
                            1489,
                            TextSpan.FromBounds(start, position),
                            DiagnosticMessages.Format(1489));
                        return SyntaxKind.NumericLiteral;
                    }

                    // Provenance: internal/scanner/scanner.go scanNumber reports TS1121 for
                    // legacy octal literals and consumes the full literal before returning.
                    var withMinus = Token.Kind == SyntaxKind.MinusToken && start > 0;
                    var errorStart = withMinus ? start - 1 : start;
                    var literal = NormalizeOctalDigits(bytes.AsSpan(digitsStart, position - digitsStart));
                    ReportError(
                        1121,
                        TextSpan.FromBounds(errorStart, position),
                        DiagnosticMessages.Format(1121, (withMinus ? "-" : string.Empty) + "0o" + literal));
                    return SyntaxKind.NumericLiteral;
                }

                _position = start + 1;
                fixedPartEnd = _position;
                fixedPartAlreadyScanned = true;
            }
        }

        if (!fixedPartAlreadyScanned)
        {
            ScanNumberFragment();
            fixedPartEnd = _position;
        }

        if (Current == '.')
        {
            _position++;
            ScanNumberFragment();
        }

        var hasScientificNotation = false;
        if (!AtEnd && Current is (byte)'e' or (byte)'E')
        {
            hasScientificNotation = true;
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

        var result = SyntaxKind.NumericLiteral;
        if (fixedPartEnd == _position && !AtEnd && Current == 'n')
        {
            _position++;
            result = SyntaxKind.BigIntLiteral;
        }

        if (AtEnd || !IsIdentifierStartAt(_position))
        {
            return result;
        }

        // Provenance: internal/scanner/scanner.go scanNumber classifies a lone trailing `n`
        // as TS1352/TS1353 before falling back to the general TS1351 identifier diagnostic.
        var identifierStart = _position;
        _ = ScanIdentifierCharacters();
        var identifierEnd = _position;
        if (result != SyntaxKind.BigIntLiteral &&
            identifierEnd - identifierStart == 1 &&
            bytes[identifierStart] == (byte)'n')
        {
            if (hasScientificNotation)
            {
                ReportError(
                    1352,
                    TextSpan.FromBounds(start, identifierEnd),
                    DiagnosticMessages.Format(1352));
                return result;
            }

            if (fixedPartEnd < identifierStart)
            {
                ReportError(
                    1353,
                    TextSpan.FromBounds(start, identifierEnd),
                    DiagnosticMessages.Format(1353));
                return result;
            }
        }

        ReportError(
            1351,
            TextSpan.FromBounds(identifierStart, identifierEnd),
            DiagnosticMessages.Format(1351));
        _position = identifierStart;
        return result;
    }

    private static string NormalizeOctalDigits(ReadOnlySpan<byte> digits)
    {
        var value = 0L;
        foreach (var digitByte in digits)
        {
            var digit = digitByte - (byte)'0';
            if (value > (long.MaxValue - digit) / 8)
            {
                value = long.MaxValue;
                break;
            }

            value = value * 8 + digit;
        }

        return Convert.ToString(value, 8);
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
        var bytes = _bytes;
        var length = bytes.Length;
        var position = _position;
        var table = AsciiCharacterTable;
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        while (position < length)
        {
            var before = position;
            while (position < length && (table[bytes[position]] & AsciiDigit) != 0)
            {
                position++;
            }

            if (position > before)
            {
                allowSeparator = true;
                isPreviousTokenSeparator = false;
            }

            if (position < length && bytes[position] == '_')
            {
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                }
                else if (isPreviousTokenSeparator)
                {
                    ReportError(6189, new TextSpan(position, 1), DiagnosticMessages.Format(6189));
                }
                else
                {
                    ReportError(6188, new TextSpan(position, 1), DiagnosticMessages.Format(6188));
                }

                position++;
                continue;
            }

            break;
        }

        if (isPreviousTokenSeparator)
        {
            ReportError(6188, new TextSpan(position - 1, 1), DiagnosticMessages.Format(6188));
        }

        _position = position;
    }

    private SyntaxKind ScanString()
    {
        var bytes = _bytes;
        var length = bytes.Length;
        var table = AsciiCharacterTable;
        var tokenStart = _position;
        var position = tokenStart + 1;
        var quote = bytes[tokenStart];
        while (position < length)
        {
            var current = bytes[position];
            if (current == quote)
            {
                _position = position + 1;
                return SyntaxKind.StringLiteral;
            }

            if ((table[current] & (AsciiLineBreak | AsciiStringStop)) == 0)
            {
                position++;
                continue;
            }

            if (current == '\\')
            {
                _position = position;
                ScanEscapeSequence(reportErrors: true);
                position = _position;
                continue;
            }

            if (current is (byte)'\r' or (byte)'\n' ||
                current == 0xE2 && position + 2 < length && bytes[position + 1] == 0x80 && bytes[position + 2] is 0xA8 or 0xA9)
            {
                break;
            }

            position++;
        }

        _position = position;
        ReportError(1002, TextSpan.FromBounds(tokenStart, _position), DiagnosticMessages.Format(1002));
        return SyntaxKind.StringLiteral;
    }

    private SyntaxKind ScanTemplateLiteral(bool reportErrors)
    {
        var bytes = _bytes;
        var length = bytes.Length;
        var table = AsciiCharacterTable;
        var tokenStart = _position;
        var startedWithBacktick = bytes[_position] == (byte)'`';
        var position = _position + 1;
        while (position < length)
        {
            var current = bytes[position];
            if (current == '`')
            {
                _position = position + 1;
                return startedWithBacktick ? SyntaxKind.NoSubstitutionTemplateLiteral : SyntaxKind.TemplateTail;
            }

            if ((table[current] & AsciiTemplateStop) == 0)
            {
                position++;
                continue;
            }

            if (current == '\\')
            {
                _position = position;
                ScanEscapeSequence(reportErrors);
                position = _position;
                continue;
            }

            if (current == '$' && position + 1 < length && bytes[position + 1] == '{')
            {
                _position = position + 2;
                return startedWithBacktick ? SyntaxKind.TemplateHead : SyntaxKind.TemplateMiddle;
            }

            position++;
        }

        _position = position;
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
        var bytes = _bytes;
        var length = bytes.Length;
        var position = _position;
        var table = AsciiCharacterTable;
        var sawLineBreak = false;
        if (position == 0 && length >= 2 && bytes[0] == '#' && bytes[1] == '!')
        {
            position = SkipSingleLineComment(bytes, position, length);
        }

        while (position < length)
        {
            var b = bytes[position];
            if ((table[b] & AsciiWhitespace) != 0)
            {
                position++;
                continue;
            }

            if ((table[b] & AsciiLineBreak) != 0)
            {
                position += b == '\r' && position + 1 < length && bytes[position + 1] == '\n' ? 2 : 1;
                sawLineBreak = true;
                continue;
            }

            if (b == '/')
            {
                if (position + 1 >= length)
                {
                    break;
                }

                var next = bytes[position + 1];
                if (next == '/')
                {
                    var commentStart = position;
                    position = SkipSingleLineComment(bytes, position + 2, length);
                    ProcessCommentDirective(bytes, commentStart, position, multiline: false);
                    continue;
                }

                if (next == '*')
                {
                    var commentStart = position;
                    position += 2;
                    var segmentStart = position;
                    var terminated = false;
                    while (position < length)
                    {
                        var closeOffset = bytes.AsSpan(position, length - position).IndexOf("*/"u8);
                        if (closeOffset < 0)
                        {
                            sawLineBreak |= ContainsLineBreak(bytes, segmentStart, length);
                            position = length;
                            break;
                        }

                        var closePosition = position + closeOffset;
                        sawLineBreak |= ContainsLineBreak(bytes, segmentStart, closePosition);
                        position = closePosition + 2;
                        terminated = true;
                        break;
                    }

                    if (!terminated)
                    {
                        _position = position;
                        ReportError(1010, new TextSpan(position, 0), DiagnosticMessages.Format(1010, "*/"));
                    }

                    var lastLineStart = FindLastLineStart(bytes, commentStart, position);
                    ProcessCommentDirective(bytes, lastLineStart, position, multiline: true);
                    continue;
                }

                break;
            }

            if (b < 0x80)
            {
                break;
            }

            if (b == 0xEF && position + 2 < length && bytes[position + 1] == 0xBB && bytes[position + 2] == 0xBF)
            {
                position += 3;
                continue;
            }

            if (b == 0xE2 && position + 2 < length && bytes[position + 1] == 0x80 && bytes[position + 2] is 0xA8 or 0xA9)
            {
                position += 3;
                sawLineBreak = true;
                continue;
            }

            var status = Rune.DecodeFromUtf8(bytes.AsSpan(position), out var rune, out var consumed);
            if (status == OperationStatus.Done && IsWhiteSpaceSingleLineRune(rune))
            {
                position += consumed;
                continue;
            }

            break;
        }

        _position = position;
        return sawLineBreak;
    }

    private int SkipSingleLineComment(byte[] bytes, int position, int length)
    {
        while (position < length)
        {
            var stopOffset = bytes.AsSpan(position, length - position).IndexOfAny((byte)'\r', (byte)'\n', (byte)0xE2);
            if (stopOffset < 0)
            {
                return length;
            }

            position += stopOffset;
            var current = bytes[position];
            if (current is (byte)'\r' or (byte)'\n' ||
                position + 2 < length && bytes[position + 1] == 0x80 && bytes[position + 2] is 0xA8 or 0xA9)
            {
                return position;
            }

            position++;
        }

        return position;
    }

    private void ProcessCommentDirective(byte[] bytes, int start, int end, bool multiline)
    {
        // Provenance: pinned typescript-go internal/scanner/scanner.go
        // processCommentDirective. Only a directive that begins the comment (after
        // delimiters and spaces/tabs) is recognized; substring mentions are inert.
        var position = start;
        if (multiline)
        {
            while (position < end && bytes[position] is (byte)' ' or (byte)'\t')
            {
                position++;
            }

            while (position < end && bytes[position] is (byte)'/' or (byte)'*')
            {
                position++;
            }
        }
        else
        {
            position += 2;
            while (position < end && bytes[position] == '/')
            {
                position++;
            }
        }

        while (position < end && bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        if (position >= end || bytes[position] != (byte)'@')
        {
            return;
        }

        position++;
        CommentDirectiveKind kind;
        if (HasAsciiPrefix(bytes, position, end, "ts-expect-error"u8))
        {
            kind = CommentDirectiveKind.ExpectError;
        }
        else if (HasAsciiPrefix(bytes, position, end, "ts-ignore"u8))
        {
            kind = CommentDirectiveKind.Ignore;
        }
        else
        {
            return;
        }

        _commentDirectives ??= [];
        _commentDirectiveStarts ??= [];
        if (_commentDirectiveStarts.Add(start))
        {
            _commentDirectives.Add(new CommentDirective(new TextSpan(start, end - start), kind));
        }
    }

    private static bool HasAsciiPrefix(byte[] bytes, int position, int end, ReadOnlySpan<byte> prefix) =>
        position + prefix.Length <= end &&
        bytes.AsSpan(position, prefix.Length).SequenceEqual(prefix);

    private static int FindLastLineStart(byte[] bytes, int start, int end)
    {
        var lastLineStart = start;
        var position = start;
        while (position < end)
        {
            var current = bytes[position];
            if (current == '\r')
            {
                position += position + 1 < end && bytes[position + 1] == '\n' ? 2 : 1;
                lastLineStart = position;
            }
            else if (current == '\n')
            {
                position++;
                lastLineStart = position;
            }
            else if (current == 0xE2 &&
                     position + 2 < end &&
                     bytes[position + 1] == 0x80 &&
                     bytes[position + 2] is 0xA8 or 0xA9)
            {
                position += 3;
                lastLineStart = position;
            }
            else
            {
                position++;
            }
        }

        return lastLineStart;
    }

    private static bool ContainsLineBreak(byte[] bytes, int start, int end)
    {
        var position = start;
        while (position < end)
        {
            var offset = bytes.AsSpan(position, end - position).IndexOfAny((byte)'\r', (byte)'\n', (byte)0xE2);
            if (offset < 0)
            {
                return false;
            }

            position += offset;
            if (bytes[position] is (byte)'\r' or (byte)'\n' ||
                position + 2 < end && bytes[position + 1] == 0x80 && bytes[position + 2] is 0xA8 or 0xA9)
            {
                return true;
            }

            position++;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool MatchesKeyword(int start, int length, int slot)
    {
        var remaining = length - 4;
        var expected = KeywordSuffixes[slot - 1];
        var position = start + 4;
        var bytes = _bytes;
        if (bytes.Length - position >= 8)
        {
            var actual = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(position, 8));
            return (actual & ((1UL << (remaining * 8)) - 1)) == expected;
        }

        for (var index = 0; index < remaining; index++)
        {
            if (bytes[position + index] != (byte)expected)
            {
                return false;
            }

            expected >>= 8;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte PeekAt(int position) => (uint)position < (uint)_bytes.Length ? _bytes[position] : (byte)0;

    private Rune DecodeRuneAt(int position, out int size)
    {
        var status = Rune.DecodeFromUtf8(_bytes.AsSpan(position), out var rune, out size);
        if (status == OperationStatus.Done)
        {
            return rune;
        }

        size = 1;
        return Rune.ReplacementChar;
    }

    private static bool IsIdentifierPartRune(Rune rune) => rune.IsAscii
        ? IsAsciiIdentifierPart((byte)rune.Value)
        : IsUnicodeIdentifierPart(rune);

    private static bool IsLineBreakRune(Rune rune) => rune.Value is '\r' or '\n' or 0x2028 or 0x2029;

    private static bool IsWhiteSpaceSingleLineRune(Rune rune) => rune.Value is
        ' ' or '\t' or '\v' or '\f' or
        0x0085 or 0x00A0 or 0x1680 or
        >= 0x2000 and <= 0x200B or
        0x202F or 0x205F or 0x3000 or 0xFEFF;

    private static bool IsWhiteSpaceLike(Rune rune) =>
        IsWhiteSpaceSingleLineRune(rune) || IsLineBreakRune(rune);

    private bool IsLineBreakAt(int position)
    {
        if (position >= _bytes.Length)
        {
            return false;
        }

        var b = _bytes[position];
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

        var b = _bytes[position];
        if (b < 0x80)
        {
            if (!IsAsciiIdentifierPart(b))
            {
                return false;
            }

            size = 1;
            return true;
        }

        var status = Rune.DecodeFromUtf8(_bytes.AsSpan(position), out var rune, out size);
        return status == OperationStatus.Done && IsUnicodeIdentifierPart(rune);
    }

    private void ValidateRegularExpressionFlags(int start, int end)
    {
        const string knownFlags = "dgimsuvy";
        var seen = 0;
        var position = start;
        while (position < end)
        {
            Rune.DecodeFromUtf8(_bytes.AsSpan(position, end - position), out var rune, out var size);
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

    private void ValidateRegularExpressionEscapes(int bodyStart, int bodyEnd, bool hasUnicodeFlag)
    {
        var position = bodyStart;
        while (position < bodyEnd)
        {
            if (_bytes[position] != (byte)'\\')
            {
                position++;
                continue;
            }

            if (position + 1 >= bodyEnd)
            {
                break;
            }

            if (_bytes[position + 1] != (byte)'u' ||
                position + 2 >= bodyEnd ||
                _bytes[position + 2] != (byte)'{')
            {
                // Skip the escaped byte so an escaped backslash cannot start a new escape.
                position += 2;
                continue;
            }

            var digitsStart = position + 3;
            var digitsEnd = digitsStart;
            var digitCount = 0;
            ulong codePoint = 0;
            var outOfRange = false;
            while (digitsEnd < bodyEnd && IsAsciiHexDigit(_bytes[digitsEnd]))
            {
                if (digitCount < 8)
                {
                    codePoint = codePoint * 16 + (ulong)HexValue(_bytes[digitsEnd]);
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
                digitsEnd++;
            }

            if (digitCount > 0)
            {
                if (outOfRange)
                {
                    ReportError(
                        1198,
                        TextSpan.FromBounds(digitsStart, digitsEnd),
                        DiagnosticMessages.Format(1198));
                }

                if (!hasUnicodeFlag)
                {
                    var escapeEnd = digitsEnd < bodyEnd && _bytes[digitsEnd] == (byte)'}' ? digitsEnd + 1 : digitsEnd;
                    ReportError(
                        1538,
                        TextSpan.FromBounds(position, escapeEnd),
                        DiagnosticMessages.Format(1538));
                }
            }

            position = digitCount > 0 ? digitsEnd : position + 3;
        }
    }

    private byte Current => _bytes[_position];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte Peek(int offset)
    {
        var index = _position + offset;
        return (uint)index < (uint)_bytes.Length ? _bytes[index] : (byte)0;
    }

    private bool AtEnd => _position >= _bytes.Length;

    private void ReportInvalidCharacterAtCurrent()
    {
        if (AtEnd)
        {
            return;
        }

        var start = _position;
        var status = Rune.DecodeFromUtf8(_bytes.AsSpan(_position), out _, out var consumed);
        var size = status == OperationStatus.Done ? consumed : 1;
        _position += size;
        ReportError(1127, new TextSpan(start, size), DiagnosticMessages.Format(1127));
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

    private bool IsUnicodeIdentifierStartAt(int position)
    {
        if (position >= _bytes.Length)
        {
            return false;
        }

        var status = Rune.DecodeFromUtf8(_bytes.AsSpan(position), out var rune, out _);
        return status == OperationStatus.Done && IsUnicodeIdentifierStart(rune);
    }

    private bool IsIdentifierStartAt(int position)
    {
        if (position >= _bytes.Length)
        {
            return false;
        }

        var value = _bytes[position];
        if (IsAsciiIdentifierStart(value))
        {
            return true;
        }

        if (value == (byte)'\\')
        {
            return TryReadUnicodeEscapeAt(position, out var escaped, out _) &&
                IsUnicodeIdentifierStart(escaped);
        }

        return value >= 0x80 && IsUnicodeIdentifierStartAt(position);
    }

    private bool TryReadUnicodeEscapeAt(int position, out Rune rune, out int escapedLength)
    {
        rune = default;
        escapedLength = 0;
        if (!TryReadUnicodeEscapeRawAt(position, out var codePoint, out escapedLength))
        {
            return false;
        }

        if (codePoint is >= 0xD800 and <= 0xDBFF)
        {
            var lowPosition = position + escapedLength;
            if (!TryReadUnicodeEscapeRawAt(lowPosition, out var lowCodePoint, out var lowLength) ||
                lowCodePoint is < 0xDC00 or > 0xDFFF)
            {
                return false;
            }

            codePoint = 0x10000 + ((codePoint - 0xD800) << 10) + (lowCodePoint - 0xDC00);
            escapedLength += lowLength;
        }
        else if (codePoint is >= 0xDC00 and <= 0xDFFF)
        {
            return false;
        }

        rune = new Rune((int)codePoint);
        return true;
    }

    private bool TryReadUnicodeEscapeRawAt(int position, out uint codePoint, out int escapedLength)
    {
        codePoint = 0;
        escapedLength = 0;
        var bytes = _bytes;
        if (position + 2 >= bytes.Length ||
            bytes[position] != (byte)'\\' ||
            bytes[position + 1] != (byte)'u')
        {
            return false;
        }

        var cursor = position + 2;
        if (cursor < bytes.Length && bytes[cursor] == (byte)'{')
        {
            cursor++;
            var digitCount = 0;
            while (cursor < bytes.Length && IsAsciiHexDigit(bytes[cursor]))
            {
                if (digitCount >= 6)
                {
                    return false;
                }

                codePoint = codePoint * 16 + (uint)HexValue(bytes[cursor]);
                digitCount++;
                cursor++;
            }

            if (digitCount == 0 ||
                cursor >= bytes.Length ||
                bytes[cursor] != (byte)'}' ||
                codePoint > 0x10FFFF)
            {
                return false;
            }

            escapedLength = cursor + 1 - position;
            return true;
        }

        if (cursor + 4 > bytes.Length)
        {
            return false;
        }

        for (var index = 0; index < 4; index++)
        {
            var digit = bytes[cursor + index];
            if (!IsAsciiHexDigit(digit))
            {
                return false;
            }

            codePoint = codePoint * 16 + (uint)HexValue(digit);
        }

        escapedLength = 6;
        return true;
    }

    private static bool IsUnicodeIdentifierStart(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber ||
        rune.Value is 0x1885 or 0x1886 or 0x2118 or 0x212E or 0x309B or 0x309C;

    private static bool IsAsciiIdentifierStart(byte b) => b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or (byte)'_' or (byte)'$';

    private static bool IsAsciiIdentifierPart(byte b) => IsAsciiIdentifierStart(b) || IsAsciiDigit(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

public readonly record struct ScannerState(
    int Position,
    Token Token,
    CommentDirective[]? CommentDirectives,
    int[]? CommentDirectiveStarts);
