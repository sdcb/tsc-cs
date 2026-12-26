using System.Runtime.CompilerServices;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public sealed class Parser
{
    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnosticBag;
    private readonly DiagnosticSink _diagnostics;
    private readonly Scanner _scanner;
    private readonly bool _isJsx;
    private Token _current;
    private int _lastEnd;
    private bool _inGenerator;
    private bool _awaitContext;
    private bool _disallowIn;
    private int _functionBodyDepth;
    private bool _inModuleElementContext;
    private bool _inNamespaceBlock;
    private bool _nextBlockOpensAnonymousModuleBody;
    private bool _currentClassIsAbstract;
    private bool _currentClassIsDeclaration;
    private int _classMemberListDepth;
    private int _moduleBlockNestingDepth;
    private int _diagnosticCountAtStart;
    private ParsingContext _parsingContexts;
    private List<PendingReservedAwaitIdentifier>? _pendingReservedWordDiagnostics;
    private bool _hasBufferedNext;
    private Token _bufferedNext;
    private ScannerState _bufferedNextState;
    private readonly bool _isNoCheck;
    private readonly bool _experimentalDecorators;
    private List<ImportTypeSyntax>? _importTypes;
    private static readonly ConditionalWeakTable<StatementSyntax, CombinedDeclareAsyncModifierSpans>
        CombinedDeclareAsyncModifierSpansByStatement = new();

    private readonly record struct PendingReservedAwaitIdentifier(TextSpan Span, bool IsTopLevelModuleCandidate);

    private enum TypeParameterOwnerKind
    {
        Other,
        VarianceOnly,
        VarianceAndConst,
        ConstOnly,
    }

    // Mirrors the ParsingContext set in pinned typescript-go
    // internal/parser/parser.go. Only the lists that can enclose a binding pattern
    // are tracked for parseDelimitedList abort recovery.
    [Flags]
    private enum ParsingContext : uint
    {
        None = 0,
        SourceElements = 1u << 0,
        BlockStatements = 1u << 1,
        SwitchClauses = 1u << 2,
        SwitchClauseStatements = 1u << 3,
        TypeMembers = 1u << 4,
        ClassMembers = 1u << 5,
        EnumMembers = 1u << 6,
        VariableDeclarations = 1u << 7,
        ObjectBindingElements = 1u << 8,
        ArrayBindingElements = 1u << 9,
        ArgumentExpressions = 1u << 10,
        ObjectLiteralMembers = 1u << 11,
        ArrayLiteralMembers = 1u << 12,
        Parameters = 1u << 13,
    }

    public Parser(SourceText source, DiagnosticBag diagnostics)
        : this(source, diagnostics, IsJsxFilePath(source.FilePath), experimentalDecorators: false)
    {
    }

    public Parser(SourceText source, DiagnosticBag diagnostics, bool isJsx, bool experimentalDecorators = false)
    {
        _source = source;
        _diagnosticCountAtStart = diagnostics.Count;
        _diagnosticBag = diagnostics;
        _diagnostics = new DiagnosticSink(diagnostics);
        _isJsx = isJsx;
        _isNoCheck = HasLeadingNoCheckPragma(source);
        _experimentalDecorators = experimentalDecorators;
        _scanner = new Scanner(source, diagnostics, isJsx: isJsx);
        _scanner.SetErrorReporter((code, span, message) => _diagnostics.ReportError(source, span, code, message));
        _scanner.NextToken();
        _current = _scanner.Token;
    }

    public static SourceFileSyntax ParseSourceFile(
        SourceText source,
        DiagnosticBag diagnostics,
        bool? isJsx = null,
        bool experimentalDecorators = false) =>
        new Parser(
            source,
            diagnostics,
            isJsx ?? IsJsxFilePath(source.FilePath),
            experimentalDecorators).ParseSourceFileCore();

    private static bool IsJsxFilePath(string filePath) =>
        filePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
        filePath.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase);

    private SourceFileSyntax ParseSourceFileCore()
    {
        var statements = new List<StatementSyntax>();
        var isExternalModule = false;
        var hasAnyExport = false;

        var previousModuleElementContext = _inModuleElementContext;
        var previousNamespaceBlock = _inNamespaceBlock;
        var previousParsingContexts = PushParsingContext(ParsingContext.SourceElements);
        _inModuleElementContext = true;
        _inNamespaceBlock = false;
        try
        {
            while (!At(SyntaxKind.EndOfFileToken))
            {
                // Mirrors PCSourceElements list recovery in parseListIndex /
                // abortParsingListOrMoveToNextToken: tokens that cannot start a
                // statement report TS1128 (or "'export' expected." for `default`)
                // and are skipped without synthesizing a statement.
                // Invalid-character tokens keep the parser's placeholder-statement
                // recovery: the scanner's TS1127 already occupies the position, so
                // any recovered expression diagnostic at that position is deduplicated
                // by DiagnosticSink.
                if (_current.Kind != SyntaxKind.Unknown && !IsStartOfStatement())
                {
                    if (At(SyntaxKind.DefaultKeyword))
                    {
                        _diagnostics.ReportError(_source, _current.Span, 1005, DiagnosticMessages.Format(1005, "export"));
                    }
                    else
                    {
                        _diagnostics.ReportError(_source, _current.Span, 1128, DiagnosticMessages.Format(1128));
                    }

                    NextToken();
                    continue;
                }

                var startPosition = _current.Start;
                var importTypeCountBeforeStatement = _importTypes?.Count ?? 0;
                StatementSyntax statement;
                try
                {
                    statement = ParseStatement();
                }
                catch (InsufficientExecutionStackException)
                {
                    TrimImportTypes(importTypeCountBeforeStatement);
                    _diagnostics.ReportError(
                        _source,
                        _current.Span,
                        1109,
                        "Expression expected.");
                    break;
                }
                statements.Add(statement);
                if (!isExternalModule || !hasAnyExport)
                {
                    var (containsModuleSyntax, containsExport) = GetTopLevelModuleFlags(statement);
                    isExternalModule |= containsModuleSyntax;
                    hasAnyExport |= containsExport;
                }
                if (_current.Start == startPosition && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }
        }
        finally
        {
            _inModuleElementContext = previousModuleElementContext;
            _inNamespaceBlock = previousNamespaceBlock;
            _parsingContexts = previousParsingContexts;
        }

        FlushReservedWordDiagnostics(isExternalModule);
        IReadOnlyList<ImportTypeSyntax> importTypes = [];
        if (_importTypes is { Count: > 0 } parsedImportTypes)
        {
            parsedImportTypes.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
            importTypes = parsedImportTypes.ToArray();
        }

        return new SourceFileSyntax(
            _source,
            statements,
            isExternalModule,
            hasAnyExport,
            _scanner.CommentDirectives,
            _isNoCheck)
        {
            ImportTypes = importTypes,
        };
    }

    // Provenance: pinned typescript-go internal/parser/parser.go
    // getCommentPragmas/extractPragmas and processPragmasIntoFields. Only leading
    // single-line @ts-check/@ts-nocheck pragmas participate; the last one wins.
    private static bool HasLeadingNoCheckPragma(SourceText source)
    {
        var bytes = source.Bytes;
        var position = 0;
        bool? enabled = null;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            position = 3;
        }

        if (position + 1 < bytes.Length && bytes[position] == (byte)'#' && bytes[position + 1] == (byte)'!')
        {
            position += 2;
            while (position < bytes.Length && !IsLineBreak(bytes, position))
            {
                position++;
            }
        }

        while (position < bytes.Length)
        {
            while (position < bytes.Length)
            {
                var current = bytes[position];
                if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f')
                {
                    position++;
                    continue;
                }

                if (current >= 0x80)
                {
                    var status = System.Text.Rune.DecodeFromUtf8(bytes[position..], out var rune, out var consumed);
                    if (status == System.Buffers.OperationStatus.Done && System.Text.Rune.IsWhiteSpace(rune))
                    {
                        position += consumed;
                        continue;
                    }
                }

                break;
            }

            if (position + 1 >= bytes.Length || bytes[position] != (byte)'/')
            {
                break;
            }

            if (bytes[position + 1] == (byte)'/')
            {
                var start = position;
                position += 2;
                while (position < bytes.Length && !IsLineBreak(bytes, position))
                {
                    position++;
                }

                var end = position;
                var cursor = start + 2;
                var tripleSlash = cursor < end && bytes[cursor] == (byte)'/';
                if (tripleSlash)
                {
                    cursor++;
                }

                while (cursor < end && bytes[cursor] is (byte)' ' or (byte)'\t')
                {
                    cursor++;
                }

                if (!(tripleSlash && cursor < end && bytes[cursor] == (byte)'<') &&
                    cursor < end &&
                    bytes[cursor] == (byte)'@')
                {
                    cursor++;
                    var nameStart = cursor;
                    while (cursor < end &&
                           bytes[cursor] is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or (byte)'-')
                    {
                        cursor++;
                    }

                    var name = bytes[nameStart..cursor];
                    if (AsciiEqualsIgnoreCase(name, "ts-check"u8))
                    {
                        enabled = true;
                    }
                    else if (AsciiEqualsIgnoreCase(name, "ts-nocheck"u8))
                    {
                        enabled = false;
                    }
                }

                continue;
            }

            if (bytes[position + 1] == (byte)'*')
            {
                position += 2;
                var close = bytes[position..].IndexOf("*/"u8);
                position = close < 0 ? bytes.Length : position + close + 2;
                continue;
            }

            break;
        }

        return enabled == false;
    }

    private static bool IsLineBreak(ReadOnlySpan<byte> bytes, int position) =>
        bytes[position] is (byte)'\r' or (byte)'\n' ||
        bytes[position] == 0xE2 &&
        position + 2 < bytes.Length &&
        bytes[position + 1] == 0x80 &&
        bytes[position + 2] is 0xA8 or 0xA9;

    private static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> value, ReadOnlySpan<byte> expected)
    {
        if (value.Length != expected.Length)
        {
            return false;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var left = value[index];
            if (left is >= (byte)'A' and <= (byte)'Z')
            {
                left = (byte)(left + ('a' - 'A'));
            }

            if (left != expected[index])
            {
                return false;
            }
        }

        return true;
    }

    // Mirrors the pinned binder's contextual identifier check for `await` inside an
    // [Await] context (class static blocks, async function signatures and bodies), and
    // internal/binder/binder.go checkContextualIdentifier's TS1262 rule for top-level
    // `await` bindings in an external module. The binder reports these only when the file
    // has no parse diagnostics, so they are buffered during parsing and flushed once a
    // clean parse completes. A single ordered list preserves source diagnostic ordering.
    private void RecordReservedAwaitIdentifier(TextSpan span) =>
        (_pendingReservedWordDiagnostics ??= []).Add(new PendingReservedAwaitIdentifier(span, IsTopLevelModuleCandidate: false));

    private void RecordTopLevelAwaitIdentifier(TextSpan span)
    {
        if (!IsSourceFileTopLevelBindingContext)
        {
            return;
        }

        (_pendingReservedWordDiagnostics ??= []).Add(new PendingReservedAwaitIdentifier(span, IsTopLevelModuleCandidate: true));
    }

    private void FlushReservedWordDiagnostics(bool isExternalModule)
    {
        if (HasBlockingParseDiagnostic())
        {
            return;
        }

        if (_pendingReservedWordDiagnostics is { Count: > 0 } pending)
        {
            foreach (var item in pending)
            {
                if (item.IsTopLevelModuleCandidate)
                {
                    if (isExternalModule)
                    {
                        _diagnostics.ReportError(_source, item.Span, 1262, DiagnosticMessages.Format(1262, "await"));
                    }

                    continue;
                }

                _diagnostics.ReportError(_source, item.Span, 1359, DiagnosticMessages.Format(1359, "await"));
            }
        }

    }

    private bool HasBlockingParseDiagnostic()
    {
        // Pinned typescript-go reports these grammar-only diagnostics from the checker
        // (for example TS1009 from checkGrammarForDisallowedTrailingComma), so they do not
        // prevent the checker from also reporting deferred diagnostics such as TS1108.
        for (var index = _diagnosticCountAtStart; index < _diagnosticBag.Diagnostics.Count; index++)
        {
            if (_diagnosticBag.Diagnostics[index].Code is not (1009 or 1071 or 1319 or 2404 or 2483))
            {
                return true;
            }
        }

        return false;
    }

    private StatementSyntax ParseStatement()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (LooksLikeDeclarationStart())
        {
            return ParseDeclaration();
        }

        var start = _current.Start;
        switch (_current.Kind)
        {
            case SyntaxKind.OpenBraceToken:
                return ParseBlock();
            case SyntaxKind.ReturnKeyword:
                return ParseReturnStatement();
            case SyntaxKind.IfKeyword:
                return ParseIfStatement();
            case SyntaxKind.WhileKeyword:
                return ParseWhileStatement();
            case SyntaxKind.ForKeyword:
                return ParseForStatement();
            case SyntaxKind.DoKeyword:
                return ParseDoStatement();
            case SyntaxKind.ThrowKeyword:
                return ParseThrowStatement();
            case SyntaxKind.WithKeyword:
                return ParseWithStatement();
            case SyntaxKind.SwitchKeyword:
                return ParseSwitchStatement();
            case SyntaxKind.TryKeyword:
            case SyntaxKind.CatchKeyword:
            case SyntaxKind.FinallyKeyword:
                return ParseTryStatement();
            case SyntaxKind.DebuggerKeyword:
                return ParseDebuggerStatement();
            case SyntaxKind.BreakKeyword:
                return ParseBreakOrContinue(SyntaxKind.BreakStatement);
            case SyntaxKind.ContinueKeyword:
                return ParseBreakOrContinue(SyntaxKind.ContinueStatement);
            case SyntaxKind.SemicolonToken:
                var token = ConsumeToken();
                return new EmptyStatementSyntax(_source, token.Span);
        }

        return ParseExpressionOrLabeledStatement();
    }

    private StatementSyntax ParseEmbeddedStatement()
    {
        var previousModuleElementContext = _inModuleElementContext;
        var previousNamespaceBlock = _inNamespaceBlock;
        _inModuleElementContext = false;
        _inNamespaceBlock = false;
        try
        {
            return ParseStatement();
        }
        finally
        {
            _inModuleElementContext = previousModuleElementContext;
            _inNamespaceBlock = previousNamespaceBlock;
        }
    }

    // Simplified port of Parser.scanStartOfDeclaration in internal/parser/parser.go.
    // Contextual keywords at statement start are disambiguated with bounded lookahead.
    private bool LooksLikeDeclarationStart()
    {
        var offset = 0;
        var token = _current;
        while (offset < 32)
        {
            switch (token.Kind)
            {
                case SyntaxKind.VarKeyword:
                case SyntaxKind.ConstKeyword:
                case SyntaxKind.FunctionKeyword:
                case SyntaxKind.ClassKeyword:
                case SyntaxKind.EnumKeyword:
                    return true;
                case SyntaxKind.LetKeyword:
                    var letFollowing = PeekKind(1);
                    return letFollowing is SyntaxKind.OpenBraceToken or SyntaxKind.OpenBracketToken ||
                        IsIdentifierToken(letFollowing);
                case SyntaxKind.InterfaceKeyword:
                case SyntaxKind.TypeKeyword:
                case SyntaxKind.DeferKeyword:
                    var following = PeekToken(offset + 1);
                    return !following.PrecedingLineBreak && IsIdentifierToken(following.Kind);
                case SyntaxKind.ModuleKeyword:
                case SyntaxKind.NamespaceKeyword:
                    following = PeekToken(offset + 1);
                    return !following.PrecedingLineBreak && (IsIdentifierToken(following.Kind) || following.Kind == SyntaxKind.StringLiteral);
                case SyntaxKind.AbstractKeyword:
                case SyntaxKind.AccessorKeyword:
                case SyntaxKind.AsyncKeyword:
                case SyntaxKind.DeclareKeyword:
                case SyntaxKind.PrivateKeyword:
                case SyntaxKind.ProtectedKeyword:
                case SyntaxKind.PublicKeyword:
                case SyntaxKind.ReadonlyKeyword:
                    var previous = token.Kind;
                    offset++;
                    following = PeekToken(offset);
                    if (following.PrecedingLineBreak)
                    {
                        return false;
                    }

                    if (previous == SyntaxKind.DeclareKeyword && following.Kind == SyntaxKind.TypeKeyword)
                    {
                        return true;
                    }

                    token = following;
                    continue;
                case SyntaxKind.GlobalKeyword:
                    following = PeekToken(offset + 1);
                    return following.Kind is SyntaxKind.OpenBraceToken or SyntaxKind.ExportKeyword || IsIdentifierToken(following.Kind);
                case SyntaxKind.ImportKeyword:
                    following = PeekToken(offset + 1);
                    return following.Kind is SyntaxKind.DeferKeyword or SyntaxKind.StringLiteral or SyntaxKind.AsteriskToken or SyntaxKind.OpenBraceToken || IsIdentifierToken(following.Kind);
                case SyntaxKind.UsingKeyword:
                    return IsUsingDeclarationAt(offset, disallowOf: false);
                case SyntaxKind.AwaitKeyword:
                    return IsAwaitUsingDeclarationAt(offset, disallowOf: false);
                case SyntaxKind.AtToken:
                    return true;
                case SyntaxKind.ExportKeyword:
                    if (offset == 0 && StartsWithUnconditionalExportDeclaration())
                    {
                        return true;
                    }

                    following = PeekToken(offset + 1);
                    if (following.Kind is SyntaxKind.EqualsToken or SyntaxKind.AsteriskToken or SyntaxKind.OpenBraceToken or SyntaxKind.DefaultKeyword or SyntaxKind.AsKeyword)
                    {
                        return true;
                    }

                    if (following.Kind == SyntaxKind.TypeKeyword)
                    {
                        var afterType = PeekToken(offset + 2);
                        return afterType.Kind is SyntaxKind.AsteriskToken or SyntaxKind.OpenBraceToken || !afterType.PrecedingLineBreak && IsIdentifierToken(afterType.Kind);
                    }

                    offset++;
                    token = following;
                    continue;
                case SyntaxKind.StaticKeyword:
                    offset++;
                    token = PeekToken(offset);
                    continue;
                default:
                    return false;
            }
        }

        return false;
    }

    private bool StartsWithUnconditionalExportDeclaration()
    {
        // Unambiguous ASCII export prefixes do not need a speculative token scan. Other
        // spacing, comments, Unicode, and contextual declarations use PeekToken below.
        var bytes = _source.Bytes;
        var position = _current.End;
        while ((uint)position < (uint)bytes.Length && bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        if ((uint)position >= (uint)bytes.Length)
        {
            return false;
        }

        return bytes[position] switch
        {
            (byte)'c' => MatchesAsciiKeyword(bytes, position, "const"u8) || MatchesAsciiKeyword(bytes, position, "class"u8),
            (byte)'l' => MatchesAsciiKeyword(bytes, position, "let"u8),
            (byte)'v' => MatchesAsciiKeyword(bytes, position, "var"u8),
            (byte)'f' => MatchesAsciiKeyword(bytes, position, "function"u8),
            (byte)'e' => MatchesAsciiKeyword(bytes, position, "enum"u8),
            (byte)'d' => MatchesAsciiKeyword(bytes, position, "default"u8),
            (byte)'a' => MatchesAsciiKeyword(bytes, position, "as"u8),
            _ => false,
        };
    }

    private static bool MatchesAsciiKeyword(ReadOnlySpan<byte> bytes, int position, ReadOnlySpan<byte> keyword)
    {
        if (bytes.Length - position < keyword.Length || !bytes.Slice(position, keyword.Length).SequenceEqual(keyword))
        {
            return false;
        }

        var end = position + keyword.Length;
        if (end == bytes.Length)
        {
            return true;
        }

        var next = bytes[end];
        return next < 0x80 && !IsAsciiIdentifierPart(next);
    }

    private static bool IsAsciiIdentifierPart(byte value) => value is
        >= (byte)'a' and <= (byte)'z' or
        >= (byte)'A' and <= (byte)'Z' or
        >= (byte)'0' and <= (byte)'9' or
        (byte)'_' or
        (byte)'$';

    private StatementSyntax ParseDeclaration()
    {
        var start = _current.Start;
        var firstTokenSpan = _current.Span;
        var parsedModifiers = ParseModifiers(out var modifierNodes);
        var statement = ParseDeclarationAfterModifiers(start, parsedModifiers);
        RecordCombinedDeclareAsyncModifierSpans(statement, in modifierNodes);
        var reportedContextError = ReportModuleElementContextErrorIfNeeded(statement, firstTokenSpan, parsedModifiers);
        if (!reportedContextError)
        {
            ValidateDeclarationModifiers(statement, firstTokenSpan, parsedModifiers, in modifierNodes);
        }

        return statement;
    }

    private StatementSyntax ParseDeclarationAfterModifiers(int start, ModifierParseResult parsedModifiers)
    {
        var modifiers = parsedModifiers.Modifiers;
        var decorators = parsedModifiers.Decorators;

        if (At(SyntaxKind.ImportKeyword))
        {
            return WithDecorators(ParseImportDeclarationOrEquals(start, modifiers), decorators);
        }

        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            if ((modifiers & SyntaxModifiers.Default) == 0 && At(SyntaxKind.EqualsToken))
            {
                NextToken();
                var previousAwaitContext = _awaitContext;
                _awaitContext = true;
                ExportAssignmentSyntax exportAssignment;
                try
                {
                    var expression = ParseAssignmentExpression();
                    ParseSemicolon();
                    exportAssignment = new ExportAssignmentSyntax(_source, SpanFrom(start), expression, isExportEquals: true);
                }
                finally
                {
                    _awaitContext = previousAwaitContext;
                }

                return WithDecorators(exportAssignment, decorators);
            }

            if (At(SyntaxKind.AsKeyword) && PeekKind(1) == SyntaxKind.NamespaceKeyword)
            {
                return WithDecorators(ParseNamespaceExportDeclaration(start, modifiers), decorators);
            }

            if ((modifiers & SyntaxModifiers.Default) == 0 &&
                (At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.AsteriskToken) ||
                 At(SyntaxKind.TypeKeyword) && PeekKind(1) is SyntaxKind.OpenBraceToken or SyntaxKind.AsteriskToken))
            {
                return WithDecorators(ParseExportDeclaration(start, modifiers), decorators);
            }

            if ((modifiers & SyntaxModifiers.Default) != 0 && !IsDeclarationKeywordAfterModifiers(_current.Kind))
            {
                if (At(SyntaxKind.EqualsToken))
                {
                    _diagnostics.ReportError(_source, _current.Span, 1109, DiagnosticMessages.Format(1109));
                    NextToken();
                }

                var previousAwaitContext = _awaitContext;
                _awaitContext = true;
                ExportAssignmentSyntax exportDefault;
                try
                {
                    var expression = ParseAssignmentExpression();
                    ParseSemicolon();
                    exportDefault = new ExportAssignmentSyntax(_source, SpanFrom(start), expression);
                }
                finally
                {
                    _awaitContext = previousAwaitContext;
                }

                return WithDecorators(exportDefault, decorators);
            }
        }

        switch (_current.Kind)
        {
            case SyntaxKind.InterfaceKeyword:
                return WithDecorators(ParseInterfaceDeclaration(start, modifiers), decorators);
            case SyntaxKind.TypeKeyword:
                return WithDecorators(ParseTypeAliasDeclaration(start, modifiers), decorators);
            case SyntaxKind.FunctionKeyword:
                return WithDecorators(ParseFunctionDeclaration(start, modifiers, allowAnonymous: (modifiers & SyntaxModifiers.Default) != 0), decorators);
            case SyntaxKind.ClassKeyword:
                return WithDecorators(ParseClassDeclaration(start, modifiers), decorators);
            case SyntaxKind.EnumKeyword:
                return WithDecorators(ParseEnumDeclaration(start, modifiers), decorators);
            case SyntaxKind.ConstKeyword when PeekKind(1) == SyntaxKind.EnumKeyword:
                NextToken();
                modifiers |= SyntaxModifiers.Const;
                return WithDecorators(ParseEnumDeclaration(start, modifiers), decorators);
            case SyntaxKind.ConstKeyword:
            case SyntaxKind.LetKeyword:
            case SyntaxKind.VarKeyword:
            case SyntaxKind.UsingKeyword:
                return WithDecorators(ParseVariableStatement(start, modifiers, consumeSemicolon: true), decorators);
            case SyntaxKind.AwaitKeyword when IsAwaitUsingDeclarationAt(0, disallowOf: false):
                return WithDecorators(ParseVariableStatement(start, modifiers, consumeSemicolon: true), decorators);
            case SyntaxKind.NamespaceKeyword:
            case SyntaxKind.ModuleKeyword:
            case SyntaxKind.GlobalKeyword:
                return WithDecorators(ParseModuleDeclaration(start, modifiers), decorators);
        }

        if (modifiers != SyntaxModifiers.None || decorators.Count != 0)
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1003, "Declaration expected.");
            return WithDecorators(new MissingDeclarationSyntax(_source, SpanFrom(start), modifiers), decorators);
        }

        var fallback = ParseExpression();
        ParseSemicolon();
        return WithDecorators(new ExpressionStatementSyntax(_source, SpanFrom(start), fallback), decorators);
    }

    private static bool IsDeclarationKeywordAfterModifiers(SyntaxKind kind) => kind is
        SyntaxKind.ClassKeyword or SyntaxKind.FunctionKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.EnumKeyword or
        SyntaxKind.AbstractKeyword;

    // Mirrors the pinned checker's module-element context and first-illegal-modifier rules,
    // using the parser's current statement-list context instead of AST parent pointers.
    private bool ReportModuleElementContextErrorIfNeeded(
        StatementSyntax statement,
        TextSpan firstTokenSpan,
        ModifierParseResult parsedModifiers)
    {
        if (_inModuleElementContext)
        {
            return false;
        }

        switch (statement)
        {
            case ImportDeclarationSyntax or ImportEqualsDeclarationSyntax:
                _diagnostics.ReportError(_source, firstTokenSpan, 1232, DiagnosticMessages.Format(1232));
                return true;
            case ExportDeclarationSyntax:
                _diagnostics.ReportError(_source, firstTokenSpan, 1233, DiagnosticMessages.Format(1233));
                return true;
            case ExportAssignmentSyntax { IsExportEquals: true }:
                _diagnostics.ReportError(_source, firstTokenSpan, 1231, DiagnosticMessages.Format(1231));
                return true;
            case ExportAssignmentSyntax:
                _diagnostics.ReportError(_source, firstTokenSpan, 1258, DiagnosticMessages.Format(1258));
                return true;
            case ModuleDeclarationSyntax module:
                var code = module.Keyword == SyntaxKind.GlobalKeyword || module.Name is LiteralExpressionSyntax ? 1234 : 1235;
                _diagnostics.ReportError(_source, firstTokenSpan, code, DiagnosticMessages.Format(code));
                return true;
            // The pinned parser represents `export as namespace` without an `export` modifier,
            // so it does not enter the module-element or illegal-modifier diagnostics.
            case NamespaceExportDeclarationSyntax:
                return false;
        }

        if (parsedModifiers.Modifiers == SyntaxModifiers.None)
        {
            return false;
        }

        var illegalModifierSpan = statement switch
        {
            FunctionDeclarationSyntax => parsedModifiers.FirstNonAsyncModifierSpan,
            ClassDeclarationSyntax => parsedModifiers.FirstNonAbstractModifierSpan,
            _ => parsedModifiers.FirstModifierSpan,
        };
        if (illegalModifierSpan is { } span)
        {
            _diagnostics.ReportError(_source, span, 1184, DiagnosticMessages.Format(1184));
            return true;
        }

        return false;
    }

    private void ValidateDeclarationModifiers(
        StatementSyntax statement,
        TextSpan firstTokenSpan,
        ModifierParseResult parsedModifiers,
        in ParsedModifierList modifierNodes)
    {
        if (modifierNodes.Count == 0)
        {
            return;
        }

        if (statement is ExportAssignmentSyntax assignment)
        {
            if (_inNamespaceBlock && !assignment.IsExportEquals)
            {
                _diagnostics.ReportError(_source, firstTokenSpan, 1319, DiagnosticMessages.Format(1319));
                return;
            }

            if (assignment.IsExportEquals)
            {
                for (var i = 0; i < modifierNodes.Count; i++)
                {
                    if (modifierNodes[i].Kind is not (SyntaxKind.ExportKeyword or SyntaxKind.DefaultKeyword))
                    {
                        _diagnostics.ReportError(_source, firstTokenSpan, 1120, DiagnosticMessages.Format(1120));
                        return;
                    }
                }
            }

            // In the pinned AST, `export` and `export default` belong to the export assignment
            // syntax itself rather than its modifier list.
            ValidateModifierGrammar(
                statement.Kind,
                in modifierNodes,
                ModifierParentKind.ModuleOrSource,
                isNamespaceContainer: false,
                isAbstractClass: false,
                isPrivateIdentifierMember: false,
                ignoreExportAndDefault: true);

            return;
        }

        // The pinned parser attaches modifiers to `export as namespace` for grammar checking,
        // but C# already reports the module-element context error for it in other contexts.
        if (statement is NamespaceExportDeclarationSyntax)
        {
            return;
        }

        ValidateModifierGrammar(
            statement.Kind,
            in modifierNodes,
            ModifierParentKind.ModuleOrSource,
            _inNamespaceBlock,
            isAbstractClass: false,
            isPrivateIdentifierMember: false);
    }

    // Mirrors the non-decorator subset of checkGrammarModifiers in the pinned checker.
    // The parser owns the modifier token list, so these pure grammar checks stay in the
    // parser alongside the module-element context checks.
    private bool ValidateModifierGrammar(
        SyntaxKind nodeKind,
        in ParsedModifierList modifiers,
        ModifierParentKind parentKind,
        bool isNamespaceContainer,
        bool isAbstractClass,
        bool isPrivateIdentifierMember,
        bool ignoreExportAndDefault = false)
    {
        var flags = SyntaxModifiers.None;
        TextSpan? lastStatic = null;
        TextSpan? lastDeclare = null;
        TextSpan? lastAsync = null;
        TextSpan? lastOverride = null;
        var deferDeclareAsyncConflict = false;
        const SyntaxModifiers accessibilityMask =
            SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected;

        for (var i = 0; i < modifiers.Count; i++)
        {
            var modifier = modifiers[i];
            var kind = modifier.Kind;
            if (ignoreExportAndDefault && kind is SyntaxKind.ExportKeyword or SyntaxKind.DefaultKeyword)
            {
                continue;
            }

            var span = modifier.Span;
            if (kind != SyntaxKind.ReadonlyKeyword)
            {
                if (nodeKind is SyntaxKind.PropertySignature or SyntaxKind.MethodSignature)
                {
                    _diagnostics.ReportError(
                        _source,
                        span,
                        1070,
                        DiagnosticMessages.Format(1070, ModifierTokenText(kind)));
                    return true;
                }

                if (nodeKind == SyntaxKind.IndexSignature &&
                    (kind != SyntaxKind.StaticKeyword || parentKind != ModifierParentKind.ClassLike))
                {
                    _diagnostics.ReportError(
                        _source,
                        span,
                        1071,
                        DiagnosticMessages.Format(1071, ModifierTokenText(kind)));
                    return true;
                }
            }

            switch (kind)
            {
                case SyntaxKind.OverrideKeyword:
                    if ((flags & SyntaxModifiers.Override) != 0)
                    {
                        return ReportModifierError(span, 1030, "override");
                    }

                    if ((flags & SyntaxModifiers.Declare) != 0)
                    {
                        return ReportModifierError(span, 1243, "override", "declare");
                    }

                    if ((flags & SyntaxModifiers.Readonly) != 0)
                    {
                        return ReportModifierError(span, 1029, "override", "readonly");
                    }

                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1029, "override", "accessor");
                    }

                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1029, "override", "async");
                    }

                    flags |= SyntaxModifiers.Override;
                    lastOverride = span;
                    break;
                case SyntaxKind.PublicKeyword:
                case SyntaxKind.PrivateKeyword:
                case SyntaxKind.ProtectedKeyword:
                    var visibility = ModifierTokenText(kind);
                    if ((flags & accessibilityMask) != 0)
                    {
                        _diagnostics.ReportError(_source, span, 1028, DiagnosticMessages.Format(1028));
                        return true;
                    }

                    if ((flags & SyntaxModifiers.Override) != 0)
                    {
                        return ReportModifierError(span, 1029, visibility, "override");
                    }

                    if ((flags & SyntaxModifiers.Static) != 0)
                    {
                        return ReportModifierError(span, 1029, visibility, "static");
                    }

                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1029, visibility, "accessor");
                    }

                    if ((flags & SyntaxModifiers.Readonly) != 0)
                    {
                        return ReportModifierError(span, 1029, visibility, "readonly");
                    }

                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1029, visibility, "async");
                    }

                    if (parentKind == ModifierParentKind.ModuleOrSource)
                    {
                        return ReportModifierError(span, 1044, visibility);
                    }

                    if ((flags & SyntaxModifiers.Abstract) != 0)
                    {
                        if (kind == SyntaxKind.PrivateKeyword)
                        {
                            return ReportModifierError(span, 1243, visibility, "abstract");
                        }

                        return ReportModifierError(span, 1029, visibility, "abstract");
                    }

                    if (isPrivateIdentifierMember)
                    {
                        _diagnostics.ReportError(_source, span, 18010, DiagnosticMessages.Format(18010));
                        return true;
                    }

                    flags |= modifier.Flag;
                    break;
                case SyntaxKind.StaticKeyword:
                    if ((flags & SyntaxModifiers.Static) != 0)
                    {
                        return ReportModifierError(span, 1030, "static");
                    }

                    if ((flags & SyntaxModifiers.Readonly) != 0)
                    {
                        return ReportModifierError(span, 1029, "static", "readonly");
                    }

                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1029, "static", "async");
                    }

                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1029, "static", "accessor");
                    }

                    if (parentKind == ModifierParentKind.ModuleOrSource)
                    {
                        return ReportModifierError(span, 1044, "static");
                    }

                    if (nodeKind == SyntaxKind.Parameter)
                    {
                        return ReportModifierError(span, 1090, "static");
                    }

                    if ((flags & SyntaxModifiers.Abstract) != 0)
                    {
                        return ReportModifierError(span, 1243, "static", "abstract");
                    }

                    if ((flags & SyntaxModifiers.Override) != 0)
                    {
                        return ReportModifierError(span, 1029, "static", "override");
                    }

                    flags |= SyntaxModifiers.Static;
                    lastStatic = span;
                    break;
                case SyntaxKind.AccessorKeyword:
                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1030, "accessor");
                    }

                    if ((flags & SyntaxModifiers.Readonly) != 0)
                    {
                        return ReportModifierError(span, 1243, "accessor", "readonly");
                    }

                    if ((flags & SyntaxModifiers.Declare) != 0)
                    {
                        return ReportModifierError(span, 1243, "accessor", "declare");
                    }

                    if (nodeKind != SyntaxKind.PropertyDeclaration)
                    {
                        _diagnostics.ReportError(_source, span, 1275, DiagnosticMessages.Format(1275));
                        return true;
                    }

                    flags |= SyntaxModifiers.Accessor;
                    break;
                case SyntaxKind.ReadonlyKeyword:
                    if ((flags & SyntaxModifiers.Readonly) != 0)
                    {
                        return ReportModifierError(span, 1030, "readonly");
                    }

                    if (nodeKind is not (SyntaxKind.PropertyDeclaration or SyntaxKind.PropertySignature or
                        SyntaxKind.IndexSignature or SyntaxKind.Parameter))
                    {
                        _diagnostics.ReportError(_source, span, 1024, DiagnosticMessages.Format(1024));
                        return true;
                    }

                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1243, "readonly", "accessor");
                    }

                    flags |= SyntaxModifiers.Readonly;
                    break;
                case SyntaxKind.ExportKeyword:
                    if ((flags & SyntaxModifiers.Export) != 0)
                    {
                        return ReportModifierError(span, 1030, "export");
                    }

                    if ((flags & SyntaxModifiers.Declare) != 0)
                    {
                        return ReportModifierError(span, 1029, "export", "declare");
                    }

                    if ((flags & SyntaxModifiers.Abstract) != 0)
                    {
                        return ReportModifierError(span, 1029, "export", "abstract");
                    }

                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1029, "export", "async");
                    }

                    if (parentKind == ModifierParentKind.ClassLike)
                    {
                        return ReportModifierError(span, 1031, "export");
                    }

                    if (nodeKind == SyntaxKind.Parameter)
                    {
                        return ReportModifierError(span, 1090, "export");
                    }

                    flags |= SyntaxModifiers.Export;
                    break;
                case SyntaxKind.DefaultKeyword:
                    if (isNamespaceContainer)
                    {
                        _diagnostics.ReportError(_source, span, 1319, DiagnosticMessages.Format(1319));
                        return true;
                    }

                    if ((flags & SyntaxModifiers.Export) == 0)
                    {
                        return ReportModifierError(span, 1029, "export", "default");
                    }

                    flags |= SyntaxModifiers.Default;
                    break;
                case SyntaxKind.DeclareKeyword:
                    if ((flags & SyntaxModifiers.Declare) != 0)
                    {
                        return ReportModifierError(span, 1030, "declare");
                    }

                    if ((flags & SyntaxModifiers.Async) != 0 &&
                        parentKind == ModifierParentKind.ModuleOrSource &&
                        nodeKind is SyntaxKind.FunctionDeclaration or SyntaxKind.ClassDeclaration)
                    {
                        // The checker determines the first modifier error from the declaration's
                        // ambient context (TS1038 for declare-before-async in ambient modules,
                        // otherwise TS1040), while still checking async return types.
                        flags |= SyntaxModifiers.Declare;
                        lastDeclare = span;
                        deferDeclareAsyncConflict = true;
                        break;
                    }

                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1040, "async");
                    }

                    if ((flags & SyntaxModifiers.Override) != 0)
                    {
                        return ReportModifierError(span, 1040, "override");
                    }

                    if (parentKind == ModifierParentKind.ClassLike && nodeKind != SyntaxKind.PropertyDeclaration)
                    {
                        return ReportModifierError(span, 1031, "declare");
                    }

                    if (nodeKind == SyntaxKind.Parameter)
                    {
                        return ReportModifierError(span, 1090, "declare");
                    }

                    if (isPrivateIdentifierMember)
                    {
                        return ReportModifierError(span, 18019, "declare");
                    }

                    if ((flags & SyntaxModifiers.Accessor) != 0)
                    {
                        return ReportModifierError(span, 1243, "declare", "accessor");
                    }

                    flags |= SyntaxModifiers.Declare;
                    lastDeclare = span;
                    break;
                case SyntaxKind.AbstractKeyword:
                    if ((flags & SyntaxModifiers.Abstract) != 0)
                    {
                        return ReportModifierError(span, 1030, "abstract");
                    }

                    if (nodeKind is not (SyntaxKind.ClassDeclaration or SyntaxKind.ConstructorType))
                    {
                        if (nodeKind is not (SyntaxKind.MethodDeclaration or SyntaxKind.PropertyDeclaration or
                            SyntaxKind.GetAccessor or SyntaxKind.SetAccessor))
                        {
                            _diagnostics.ReportError(_source, span, 1242, DiagnosticMessages.Format(1242));
                            return true;
                        }

                        if (!isAbstractClass)
                        {
                            var code = nodeKind == SyntaxKind.PropertyDeclaration ? 1253 : 1244;
                            _diagnostics.ReportError(_source, span, code, DiagnosticMessages.Format(code));
                            return true;
                        }

                        if ((flags & SyntaxModifiers.Static) != 0)
                        {
                            return ReportModifierError(span, 1243, "static", "abstract");
                        }

                        if ((flags & SyntaxModifiers.Private) != 0)
                        {
                            return ReportModifierError(span, 1243, "private", "abstract");
                        }

                        if ((flags & SyntaxModifiers.Async) != 0)
                        {
                            return ReportModifierError(lastAsync ?? span, 1243, "async", "abstract");
                        }

                        if ((flags & SyntaxModifiers.Override) != 0)
                        {
                            return ReportModifierError(span, 1029, "abstract", "override");
                        }

                        if ((flags & SyntaxModifiers.Accessor) != 0)
                        {
                            return ReportModifierError(span, 1029, "abstract", "accessor");
                        }
                    }

                    if (isPrivateIdentifierMember)
                    {
                        return ReportModifierError(span, 18019, "abstract");
                    }

                    flags |= SyntaxModifiers.Abstract;
                    break;
                case SyntaxKind.AsyncKeyword:
                    if ((flags & SyntaxModifiers.Async) != 0)
                    {
                        return ReportModifierError(span, 1030, "async");
                    }

                    if ((flags & SyntaxModifiers.Declare) != 0 &&
                        parentKind == ModifierParentKind.ModuleOrSource &&
                        nodeKind is SyntaxKind.FunctionDeclaration or SyntaxKind.ClassDeclaration)
                    {
                        flags |= SyntaxModifiers.Async;
                        lastAsync = span;
                        deferDeclareAsyncConflict = true;
                        break;
                    }

                    if ((flags & SyntaxModifiers.Declare) != 0)
                    {
                        return ReportModifierError(span, 1040, "async");
                    }

                    if (nodeKind == SyntaxKind.Parameter)
                    {
                        return ReportModifierError(span, 1090, "async");
                    }

                    if ((flags & SyntaxModifiers.Abstract) != 0)
                    {
                        return ReportModifierError(span, 1243, "async", "abstract");
                    }

                    flags |= SyntaxModifiers.Async;
                    lastAsync = span;
                    break;
                case SyntaxKind.InKeyword:
                case SyntaxKind.OutKeyword:
                    if (nodeKind != SyntaxKind.TypeParameter)
                    {
                        return ReportModifierError(span, 1274, ModifierTokenText(kind));
                    }

                    flags |= kind == SyntaxKind.InKeyword ? SyntaxModifiers.In : SyntaxModifiers.Out;
                    break;
            }
        }

        if (nodeKind == SyntaxKind.Constructor)
        {
            if ((flags & SyntaxModifiers.Static) != 0)
            {
                return ReportModifierError(lastStatic ?? default, 1089, "static");
            }

            if ((flags & SyntaxModifiers.Override) != 0)
            {
                return ReportModifierError(lastOverride ?? default, 1089, "override");
            }

            if ((flags & SyntaxModifiers.Async) != 0)
            {
                return ReportModifierError(lastAsync ?? default, 1089, "async");
            }

            return false;
        }

        if (nodeKind is SyntaxKind.ImportDeclaration or SyntaxKind.ImportEqualsDeclaration &&
            (flags & SyntaxModifiers.Declare) != 0)
        {
            return ReportModifierError(lastDeclare ?? default, 1079, "declare");
        }

        if (!deferDeclareAsyncConflict &&
            (flags & SyntaxModifiers.Async) != 0 &&
            nodeKind is not (SyntaxKind.FunctionDeclaration or SyntaxKind.MethodDeclaration))
        {
            return ReportModifierError(lastAsync ?? default, 1042, "async");
        }

        return false;
    }

    private static void RecordCombinedDeclareAsyncModifierSpans(
        StatementSyntax statement,
        in ParsedModifierList modifiers)
    {
        TextSpan? declareSpan = null;
        TextSpan? asyncSpan = null;
        for (var i = 0; i < modifiers.Count; i++)
        {
            var modifier = modifiers[i];
            if (modifier.Kind == SyntaxKind.DeclareKeyword)
            {
                declareSpan = modifier.Span;
            }
            else if (modifier.Kind == SyntaxKind.AsyncKeyword)
            {
                asyncSpan = modifier.Span;
            }
        }

        if (declareSpan is { } declare && asyncSpan is { } async)
        {
            CombinedDeclareAsyncModifierSpansByStatement.AddOrUpdate(
                statement,
                new CombinedDeclareAsyncModifierSpans(declare, async));
        }
    }

    internal static bool TryGetCombinedDeclareAsyncModifierSpans(
        StatementSyntax statement,
        out TextSpan declareSpan,
        out TextSpan asyncSpan)
    {
        if (CombinedDeclareAsyncModifierSpansByStatement.TryGetValue(statement, out var spans))
        {
            declareSpan = spans.DeclareSpan;
            asyncSpan = spans.AsyncSpan;
            return true;
        }

        declareSpan = default;
        asyncSpan = default;
        return false;
    }

    private bool ReportModifierError(TextSpan span, int code, params object?[] arguments)
    {
        _diagnostics.ReportError(_source, span, code, DiagnosticMessages.Format(code, arguments));
        return true;
    }

    private static string ModifierTokenText(SyntaxKind kind) => kind switch
    {
        SyntaxKind.ExportKeyword => "export",
        SyntaxKind.DefaultKeyword => "default",
        SyntaxKind.DeclareKeyword => "declare",
        SyntaxKind.AbstractKeyword => "abstract",
        SyntaxKind.AsyncKeyword => "async",
        SyntaxKind.PublicKeyword => "public",
        SyntaxKind.PrivateKeyword => "private",
        SyntaxKind.ProtectedKeyword => "protected",
        SyntaxKind.ReadonlyKeyword => "readonly",
        SyntaxKind.StaticKeyword => "static",
        SyntaxKind.ConstKeyword => "const",
        SyntaxKind.OverrideKeyword => "override",
        SyntaxKind.AccessorKeyword => "accessor",
        SyntaxKind.InKeyword => "in",
        SyntaxKind.OutKeyword => "out",
        _ => kind.GetText(),
    };

    private ModifierParseResult ParseModifiers(out ParsedModifierList modifierNodes)
    {
        if (!At(SyntaxKind.AtToken) && DeclarationModifierFlag(_current.Kind) == SyntaxModifiers.None)
        {
            modifierNodes = default;
            return new ModifierParseResult(SyntaxModifiers.None, []);
        }

        return ParseModifiersCore(out modifierNodes);
    }

    private ModifierParseResult ParseModifiersCore(out ParsedModifierList modifierNodes)
    {
        modifierNodes = default;
        var modifiers = SyntaxModifiers.None;
        List<DecoratorSyntax>? decorators = null;
        TextSpan? firstModifierSpan = null;
        TextSpan? firstNonAsyncModifierSpan = null;
        TextSpan? firstNonAbstractModifierSpan = null;
        while (true)
        {
            if (At(SyntaxKind.AtToken))
            {
                (decorators ??= []).Add(ParseDecorator());
                continue;
            }

            var modifier = DeclarationModifierFlag(_current.Kind);

            if (modifier == SyntaxModifiers.None)
            {
                break;
            }

            var modifierKind = _current.Kind;
            if (modifierKind == SyntaxKind.AsyncKeyword &&
                (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) ==
                    (SyntaxModifiers.Export | SyntaxModifiers.Default) &&
                PeekKind(1) != SyntaxKind.FunctionKeyword)
            {
                // In a default-exported async generic arrow or parenthesized arrow,
                // async starts the exported expression rather than modifying a declaration.
                break;
            }

            var modifierSpan = _current.Span;
            modifiers |= ConsumeModifier(modifier);
            modifierNodes.Add(new ParsedModifier(modifierKind, modifier, modifierSpan));
            firstModifierSpan ??= modifierSpan;
            if (modifier != SyntaxModifiers.Async)
            {
                firstNonAsyncModifierSpan ??= modifierSpan;
            }

            if (modifier != SyntaxModifiers.Abstract)
            {
                firstNonAbstractModifierSpan ??= modifierSpan;
            }
        }

        return new ModifierParseResult(
            modifiers,
            decorators is null ? [] : decorators,
            firstModifierSpan,
            firstNonAsyncModifierSpan,
            firstNonAbstractModifierSpan);
    }

    private static SyntaxModifiers DeclarationModifierFlag(SyntaxKind kind) => kind switch
    {
        SyntaxKind.ExportKeyword => SyntaxModifiers.Export,
        SyntaxKind.DefaultKeyword => SyntaxModifiers.Default,
        SyntaxKind.DeclareKeyword => SyntaxModifiers.Declare,
        SyntaxKind.AbstractKeyword => SyntaxModifiers.Abstract,
        SyntaxKind.AsyncKeyword => SyntaxModifiers.Async,
        SyntaxKind.PublicKeyword => SyntaxModifiers.Public,
        SyntaxKind.PrivateKeyword => SyntaxModifiers.Private,
        SyntaxKind.ProtectedKeyword => SyntaxModifiers.Protected,
        SyntaxKind.ReadonlyKeyword => SyntaxModifiers.Readonly,
        SyntaxKind.StaticKeyword => SyntaxModifiers.Static,
        SyntaxKind.OverrideKeyword => SyntaxModifiers.Override,
        SyntaxKind.AccessorKeyword => SyntaxModifiers.Accessor,
        _ => SyntaxModifiers.None,
    };

    private DecoratorSyntax ParseDecorator()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        Expect(SyntaxKind.AtToken, 1005, "'@' expected.");
        // Provenance: pinned typescript-go parseDecorator/parseMemberExpressionRest.
        // In decorator context, `[` starts a computed property name rather than an
        // element access (`@dec ["method"]() {}`), except after optional chaining.
        var expression = ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: true, allowElementAccess: false);
        return new DecoratorSyntax(_source, SpanFrom(start), expression);
    }

    private static T WithDecorators<T>(T node, IReadOnlyList<DecoratorSyntax> decorators)
        where T : SyntaxNode
    {
        if (decorators.Count != 0)
        {
            node.Decorators = decorators;
        }

        return node;
    }

    private SyntaxModifiers ConsumeModifier(SyntaxModifiers modifier)
    {
        NextToken();
        return modifier;
    }

    private InterfaceDeclarationSyntax ParseInterfaceDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.InterfaceKeyword, 1005, "'interface' expected.");
        var name = ParseBindingIdentifier("interface name");
        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.VarianceOnly);
        var extendsTypes = new SyntaxListBuilder<TypeSyntax>();
        // Mirrors internal/parser/parser.go parseHeritageClause/isListTerminator:
        // the heritage list ends before the interface body's opening brace.
        var seenExtendsClause = false;
        while (At(SyntaxKind.ExtendsKeyword))
        {
            var duplicateClause = seenExtendsClause;
            if (duplicateClause)
            {
                _diagnostics.ReportError(_source, _current.Span, 1172, DiagnosticMessages.Format(1172));
            }

            seenExtendsClause = true;
            NextToken();
            int? trailingCommaStart = null;
            if (HasHeritageClauseElement())
            {
                while (true)
                {
                    var heritageType = ParseTypeCore(allowConditional: false);
                    if (!duplicateClause)
                    {
                        extendsTypes.Add(heritageType);
                    }

                    trailingCommaStart = null;
                    if (At(SyntaxKind.CommaToken))
                    {
                        trailingCommaStart = _current.Start;
                        NextToken();
                        if (HasHeritageClauseElement())
                        {
                            continue;
                        }
                    }

                    break;
                }
            }
            else
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.FullStart, 0), 1097, DiagnosticMessages.Format(1097, "extends"));
            }

            if (extendsTypes.Count > 0 && trailingCommaStart is { } commaStart)
            {
                _diagnostics.ReportError(_source, new TextSpan(commaStart, 1), 1009, DiagnosticMessages.Format(1009));
            }
        }

        var members = ParseTypeMembers(SyntaxKind.OpenBraceToken, SyntaxKind.CloseBraceToken);
        return new InterfaceDeclarationSyntax(_source, SpanFrom(start), modifiers, name, typeParameters, extendsTypes.ToList(), members);
    }

    private TypeAliasDeclarationSyntax ParseTypeAliasDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.TypeKeyword, 1005, "'type' expected.");
        if (_current.PrecedingLineBreak)
        {
            _diagnostics.ReportError(_source, _current.Span, 1142, DiagnosticMessages.Format(1142));
        }

        var name = ParseBindingIdentifier("type alias name");
        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.VarianceOnly);
        Expect(SyntaxKind.EqualsToken, 1005, "'=' expected.");
        // Provenance: internal/parser/parser.go parseTypeAliasDeclaration and nextIsNotDot.
        TypeSyntax type = At(SyntaxKind.IntrinsicKeyword) && PeekKind(1) != SyntaxKind.DotToken
            ? new KeywordTypeSyntax(_source, ConsumeToken().Span, SyntaxKind.IntrinsicKeyword)
            : ParseType();
        ParseSemicolon();
        return new TypeAliasDeclarationSyntax(_source, SpanFrom(start), modifiers, name, typeParameters, type);
    }

    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameters(TypeParameterOwnerKind ownerKind = TypeParameterOwnerKind.Other) =>
        ParseTypeParameters(ownerKind, out _);

    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameters(
        TypeParameterOwnerKind ownerKind,
        out bool hasTrailingComma)
    {
        hasTrailingComma = false;
        var allowVariance = ownerKind is TypeParameterOwnerKind.VarianceOnly or TypeParameterOwnerKind.VarianceAndConst;
        var allowConst = ownerKind is TypeParameterOwnerKind.VarianceAndConst or TypeParameterOwnerKind.ConstOnly;
        var result = new SyntaxListBuilder<TypeParameterSyntax>();
        if (!At(SyntaxKind.LessThanToken))
        {
            return result.ToList();
        }

        NextToken();
        while (!At(SyntaxKind.GreaterThanToken) &&
               !At(SyntaxKind.EndOfFileToken) &&
               !AtTypeParameterListRecoveryToken())
        {
            var start = _current.Start;
            var modifiers = SyntaxModifiers.None;
            var seenIn = false;
            var seenOut = false;
            var seenConst = false;
            while (true)
            {
                var modifier = _current.Kind switch
                {
                    SyntaxKind.InKeyword => SyntaxModifiers.In,
                    SyntaxKind.OutKeyword => SyntaxModifiers.Out,
                    SyntaxKind.ConstKeyword => SyntaxModifiers.Const,
                    _ => DeclarationModifierFlag(_current.Kind),
                };
                if (modifier == SyntaxModifiers.None)
                {
                    break;
                }

                var modifierSpan = _current.Span;
                var modifierText = _source.ToString(modifierSpan);
                if (modifier is SyntaxModifiers.In or SyntaxModifiers.Out)
                {
                    if (!allowVariance)
                    {
                        _diagnostics.ReportError(
                            _source,
                            modifierSpan,
                            1274,
                            DiagnosticMessages.Format(1274, modifierText));
                    }

                    if (modifier == SyntaxModifiers.In)
                    {
                        if (seenIn)
                        {
                            _diagnostics.ReportError(
                                _source,
                                modifierSpan,
                                1030,
                                DiagnosticMessages.Format(1030, modifierText));
                        }
                        else if (seenOut)
                        {
                            _diagnostics.ReportError(
                                _source,
                                modifierSpan,
                                1029,
                                DiagnosticMessages.Format(1029, "in", "out"));
                        }

                        seenIn = true;
                    }
                    else
                    {
                        if (seenOut)
                        {
                            _diagnostics.ReportError(
                                _source,
                                modifierSpan,
                                1030,
                                DiagnosticMessages.Format(1030, modifierText));
                        }

                        seenOut = true;
                    }
                }
                else if (modifier == SyntaxModifiers.Const)
                {
                    if (!allowConst)
                    {
                        _diagnostics.ReportError(
                            _source,
                            modifierSpan,
                            1277,
                            DiagnosticMessages.Format(1277, modifierText));
                    }

                    if (seenConst)
                    {
                        _diagnostics.ReportError(
                            _source,
                            modifierSpan,
                            1030,
                            DiagnosticMessages.Format(1030, modifierText));
                    }

                    seenConst = true;
                }
                else
                {
                    _diagnostics.ReportError(
                        _source,
                        modifierSpan,
                        1273,
                        DiagnosticMessages.Format(1273, modifierText));
                }

                modifiers |= ConsumeModifier(modifier);
            }

            var name = ParseBindingIdentifier("type parameter name");
            TypeSyntax? constraint = null;
            TypeSyntax? @default = null;
            if (Take(SyntaxKind.ExtendsKeyword))
            {
                constraint = ParseType();
            }

            if (Take(SyntaxKind.EqualsToken))
            {
                @default = ParseType();
            }

            result.Add(new TypeParameterSyntax(_source, SpanFrom(start), modifiers, name, constraint, @default));
            if (Take(SyntaxKind.CommaToken))
            {
                if (At(SyntaxKind.GreaterThanToken))
                {
                    hasTrailingComma = true;
                }
            }
            else
            {
                if (At(SyntaxKind.GreaterThanToken) ||
                    At(SyntaxKind.EndOfFileToken) ||
                    AtTypeParameterListRecoveryToken())
                {
                    break;
                }

                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                if (_current.Start == start)
                {
                    NextToken();
                }
            }
        }

        ExpectGreaterThan();
        return result.ToList();

        bool AtTypeParameterListRecoveryToken() =>
            At(SyntaxKind.OpenParenToken) ||
            At(SyntaxKind.OpenBraceToken) ||
            At(SyntaxKind.ExtendsKeyword) ||
            At(SyntaxKind.ImplementsKeyword);
    }

    private FunctionDeclarationSyntax ParseFunctionDeclaration(
        int start,
        SyntaxModifiers modifiers,
        bool allowAnonymous = false,
        bool isFunctionExpression = false)
    {
        Expect(SyntaxKind.FunctionKeyword, 1005, "'function' expected.");
        var isGenerator = Take(SyntaxKind.AsteriskToken);
        var isAsync = (modifiers & SyntaxModifiers.Async) != 0;
        IdentifierNameSyntax name;
        if (isFunctionExpression)
        {
            // Mirrors parseFunctionExpression: async/generator expression names are parsed
            // in their own [Await]/[Yield] context, while plain expression names keep the
            // enclosing context (so `(function await() {})` inside a static block reports).
            var previousGenerator = _inGenerator;
            var previousAwait = _awaitContext;
            if (isGenerator)
            {
                _inGenerator = true;
            }

            if (isAsync)
            {
                _awaitContext = true;
            }

            try
            {
                name = At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken) || At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.ColonToken)
                    ? MissingIdentifier("function name", reportError: !allowAnonymous)
                    : ParseBindingIdentifier("function name", recordReservedAwait: true);
            }
            finally
            {
                _inGenerator = previousGenerator;
                _awaitContext = previousAwait;
            }
        }
        else
        {
            name = At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken) || At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.ColonToken)
                ? MissingIdentifier("function name", reportError: !allowAnonymous)
                : ParseBindingIdentifier("function name", recordReservedAwait: true);
            RecordTopLevelAwaitIdentifierIfBinding(name);
        }

        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
        var parameters = ParseParameters(isGenerator, isAsync);
        TypeSyntax? returnType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            returnType = ParseReturnType();
        }

        var body = ParseFunctionBlock(isGenerator, isAsync, reportBraceOrSemicolon: true);

        return new FunctionDeclarationSyntax(_source, SpanFrom(start), modifiers, isGenerator, name, typeParameters, parameters, returnType, body);
    }

    private BlockSyntax? ParseFunctionBlock(
        bool isGenerator,
        bool isAsync = false,
        bool reportBraceOrSemicolon = false)
    {
        if (!At(SyntaxKind.OpenBraceToken))
        {
            // Mirrors parseFunctionBlockOrSemicolon in pinned typescript-go
            // 89d5d5b2849a0db0957065889ca58536fa6d2e4a: ASI/missing-body cases consume a
            // semicolon when present, otherwise the missing-brace diagnostic is emitted at
            // the current token without consuming it so the enclosing list can recover.
            if (CanParseSemicolon())
            {
                ParseSemicolon();
                return null;
            }

            if (reportBraceOrSemicolon)
            {
                _diagnostics.ReportError(_source, _current.Span, 1144, DiagnosticMessages.Format(1144));
            }
            else
            {
                Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
            }

            // Provenance: pinned typescript-go internal/parser/parser.go parseBlock.
            // When a required body brace is missing and no semicolon/ASI terminates the
            // declaration, parseBlock still returns an empty missing Block node. Keeping
            // the node lets the emitter and checker see the recovered declaration (for
            // example, a constructor with a missing body prints as `constructor() { }`).
            return new BlockSyntax(_source, new TextSpan(_current.Start, 0), []);
        }

        var previous = _inGenerator;
        var previousAwait = _awaitContext;
        var previousDisallowIn = _disallowIn;
        _inGenerator = isGenerator;
        _awaitContext = isAsync;
        _disallowIn = false;
        _functionBodyDepth++;
        try
        {
            return ParseBlock();
        }
        finally
        {
            _functionBodyDepth--;
            _inGenerator = previous;
            _awaitContext = previousAwait;
            _disallowIn = previousDisallowIn;
        }
    }

    private BlockSyntax ParseClassStaticBlockBody()
    {
        // Mirrors parseClassStaticBlockBody: static block bodies are parsed in an
        // [Await] context with [Yield] disabled.
        var previousGenerator = _inGenerator;
        var previousAwait = _awaitContext;
        var previousDisallowIn = _disallowIn;
        _inGenerator = false;
        _awaitContext = true;
        _disallowIn = false;
        _functionBodyDepth++;
        try
        {
            return ParseBlock();
        }
        finally
        {
            _functionBodyDepth--;
            _inGenerator = previousGenerator;
            _awaitContext = previousAwait;
            _disallowIn = previousDisallowIn;
        }
    }

    private IReadOnlyList<ParameterSyntax> ParseParameters(
        bool isGenerator = false,
        bool isAsync = false,
        bool allowLegacyParameterDecorators = false)
    {
        var result = new SyntaxListBuilder<ParameterSyntax>();
        TextSpan? trailingCommaSpan = null;
        if (!At(SyntaxKind.OpenParenToken))
        {
            // Provenance: pinned typescript-go internal/parser/parser.go parseParameters.
            // When the opening parenthesis is missing, return a missing parameter list
            // without entering list recovery or expecting the matching ')'. This keeps
            // one TS1005 diagnostic at the recovery token and lets the enclosing construct
            // resume from the same token.
            Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
            return result.ToList();
        }

        NextToken();
        var previousGenerator = _inGenerator;
        var previousAwait = _awaitContext;
        var previousParsingContexts = PushParsingContext(ParsingContext.Parameters);
        _inGenerator = isGenerator;
        _awaitContext = isAsync;
        try
        {
            while (!At(SyntaxKind.CloseParenToken) && !At(SyntaxKind.EndOfFileToken))
            {
                if (!IsStartOfParameter())
                {
                    // Mirrors parsingContextErrors(PCParameters): a token that cannot start a
                    // parameter reports TS1138 and is skipped during list recovery.
                    _diagnostics.ReportError(_source, _current.Span, 1138, DiagnosticMessages.Format(1138));
                    // Mirrors abortParsingListOrMoveToNextToken(PCParameters): stop without
                    // consuming when an enclosing list can resume at the current token.
                    if (CurrentTokenResumesEnclosingList())
                    {
                        break;
                    }

                    NextToken();
                    continue;
                }

                var before = _current.Start;
                result.Add(ParseParameter(allowLegacyParameterDecorators));
                var commaToken = _current;
                if (!Take(SyntaxKind.CommaToken))
                {
                    if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.EndOfFileToken))
                    {
                        break;
                    }

                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == before)
                    {
                        NextToken();
                    }
                }
                else if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.EndOfFileToken))
                {
                    trailingCommaSpan = commaToken.Span;
                }
            }
        }
        finally
        {
            _inGenerator = previousGenerator;
            _awaitContext = previousAwait;
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        var parameters = new List<ParameterSyntax>(result.ToList());
        if (trailingCommaSpan is { } trailing && parameters.Count > 0)
        {
            var last = parameters[^1];
            parameters[^1] = WithDecorators(
                new ParameterSyntax(
                    last.Source,
                    last.Span,
                    last.Modifiers,
                    last.IsRest,
                    last.Name,
                    last.IsOptional,
                    last.Type,
                    last.Initializer,
                    trailing),
                last.Decorators);
        }

        return parameters;
    }

    private ParameterSyntax ParseParameter(bool allowLegacyParameterDecorators = false)
    {
        var start = _current.Start;
        var parsedModifiers = ParseParameterModifiers(out var modifierNodes);
        var modifiers = parsedModifiers.Modifiers;
        if (!At(SyntaxKind.ThisKeyword) &&
            (parsedModifiers.Decorators.Count == 0 || allowLegacyParameterDecorators))
        {
            ValidateModifierGrammar(
                SyntaxKind.Parameter,
                in modifierNodes,
                ModifierParentKind.Parameter,
                isNamespaceContainer: false,
                isAbstractClass: false,
                isPrivateIdentifierMember: false);
        }

        // Mirrors parseParameterEx in pinned typescript-go
        // 89d5d5b2849a0db0957065889ca58536fa6d2e4a: `this` is only a this-parameter
        // before the rest token. It accepts only a type annotation, and decorators or
        // modifiers on it report TS1433 after the type has been parsed.
        if (At(SyntaxKind.ThisKeyword))
        {
            var thisName = new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: true);
            TypeSyntax? thisType = null;
            if (Take(SyntaxKind.ColonToken))
            {
                thisType = ParseType();
            }

            if (parsedModifiers.FirstModifierOrDecoratorSpan is { } firstSpan)
            {
                _diagnostics.ReportError(_source, firstSpan, 1433, DiagnosticMessages.Format(1433));
            }

            return WithDecorators(
                new ParameterSyntax(_source, SpanFrom(start), modifiers, false, thisName, false, thisType, null),
                parsedModifiers.Decorators);
        }

        var isRest = Take(SyntaxKind.DotDotDotToken);
        var name = ParseParameterName();
        var isOptional = Take(SyntaxKind.QuestionToken);
        TypeSyntax? type = null;
        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.ColonToken))
        {
            type = ParseType();
        }

        if (Take(SyntaxKind.EqualsToken))
        {
            initializer = ParseAssignmentExpression();
        }

        return WithDecorators(
            new ParameterSyntax(_source, SpanFrom(start), modifiers, isRest, name, isOptional, type, initializer),
            parsedModifiers.Decorators);
    }

    private NameSyntax ParseParameterName()
    {
        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseObjectBindingPattern();
        }

        if (At(SyntaxKind.OpenBracketToken))
        {
            return ParseArrayBindingPattern();
        }

        if (IsIdentifierToken(_current.Kind))
        {
            return ParseBindingIdentifier("parameter name", recordReservedAwait: true);
        }

        if (At(SyntaxKind.PrivateIdentifier))
        {
            _diagnostics.ReportError(_source, _current.Span, 18009, DiagnosticMessages.Format(18009));
            return new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: false);
        }

        if (_current.Kind.IsReservedWord())
        {
            var text = _source.ToString(_current.Span);
            _diagnostics.ReportError(_source, _current.Span, 1359, DiagnosticMessages.Format(1359, text));
            return new IdentifierNameSyntax(_source, new TextSpan(_current.Start, 0));
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1003, DiagnosticMessages.Format(1003));
        return new IdentifierNameSyntax(_source, new TextSpan(_current.Start, 0));
    }

    private ClassDeclarationSyntax ParseClassDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.ClassKeyword, 1005, "'class' expected.");
        IdentifierNameSyntax? name = null;
        if (!At(SyntaxKind.OpenBraceToken) &&
            !At(SyntaxKind.ExtendsKeyword) &&
            !At(SyntaxKind.ImplementsKeyword) &&
            !At(SyntaxKind.LessThanToken) &&
            IsIdentifierToken(_current.Kind))
        {
            name = ParseBindingIdentifier("class name", recordReservedAwait: true);
            RecordTopLevelAwaitIdentifierIfBinding(name);
        }

        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.VarianceAndConst);
        var previousAwaitContext = _awaitContext;
        IReadOnlyList<HeritageClauseSyntax> heritageClauses;
        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            _awaitContext = true;
        }

        try
        {
            heritageClauses = ParseHeritageClauses();
        }
        finally
        {
            _awaitContext = previousAwaitContext;
        }
        var previousClassIsAbstract = _currentClassIsAbstract;
        var previousClassIsDeclaration = _currentClassIsDeclaration;
        _currentClassIsAbstract = (modifiers & SyntaxModifiers.Abstract) != 0;
        _currentClassIsDeclaration = true;
        IReadOnlyList<ClassElementSyntax> members;
        try
        {
            members = ParseClassMembers();
        }
        finally
        {
            _currentClassIsAbstract = previousClassIsAbstract;
            _currentClassIsDeclaration = previousClassIsDeclaration;
        }

        return new ClassDeclarationSyntax(_source, SpanFrom(start), modifiers, name, typeParameters, heritageClauses, members);
    }

    private ClassExpressionSyntax ParseClassExpression(SyntaxModifiers modifiers = SyntaxModifiers.None)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        Expect(SyntaxKind.ClassKeyword, 1005, "'class' expected.");
        IdentifierNameSyntax? name = null;
        if (IsIdentifierToken(_current.Kind) && !At(SyntaxKind.ImplementsKeyword))
        {
            // Provenance: internal/parser/parser.go parseNameOfClassDeclarationOrExpression.
            // A class expression name is optional; recovery tokens that cannot be a binding
            // identifier fall through to the required '{' diagnostic instead of TS1003.
            name = ParseBindingIdentifier("class name", recordReservedAwait: true);
        }

        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.VarianceAndConst);
        var previousAwaitContext = _awaitContext;
        IReadOnlyList<HeritageClauseSyntax> heritageClauses;
        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            _awaitContext = true;
        }

        try
        {
            heritageClauses = ParseHeritageClauses();
        }
        finally
        {
            _awaitContext = previousAwaitContext;
        }
        var previousClassIsAbstract = _currentClassIsAbstract;
        var previousClassIsDeclaration = _currentClassIsDeclaration;
        _currentClassIsAbstract = (modifiers & SyntaxModifiers.Abstract) != 0;
        _currentClassIsDeclaration = false;
        IReadOnlyList<ClassElementSyntax> members;
        try
        {
            members = ParseClassMembers();
        }
        finally
        {
            _currentClassIsAbstract = previousClassIsAbstract;
            _currentClassIsDeclaration = previousClassIsDeclaration;
        }

        return new ClassExpressionSyntax(_source, SpanFrom(start), name, typeParameters, heritageClauses, members, modifiers);
    }

    private IReadOnlyList<HeritageClauseSyntax> ParseHeritageClauses()
    {
        // Mirrors internal/parser/parser.go parseHeritageClauses/parseHeritageClause
        // and isValidHeritageClauseObjectLiteral for class heritage recovery.
        var clauses = new SyntaxListBuilder<HeritageClauseSyntax>();
        var seenExtendsClause = false;
        var seenImplementsClause = false;
        var reportedHeritageDuplicate = false;
        while (At(SyntaxKind.ExtendsKeyword) || At(SyntaxKind.ImplementsKeyword))
        {
            var start = _current.Start;
            var token = _current.Kind;
            var keywordSpan = _current.Span;
            var duplicateHeritageClause = false;
            if (!reportedHeritageDuplicate)
            {
                if (token == SyntaxKind.ExtendsKeyword && seenExtendsClause)
                {
                    _diagnostics.ReportError(_source, keywordSpan, 1172, DiagnosticMessages.Format(1172));
                    reportedHeritageDuplicate = true;
                    duplicateHeritageClause = true;
                }
                else if (token == SyntaxKind.ImplementsKeyword && seenImplementsClause)
                {
                    _diagnostics.ReportError(_source, keywordSpan, 1175, DiagnosticMessages.Format(1175));
                    reportedHeritageDuplicate = true;
                    duplicateHeritageClause = true;
                }
            }

            if (token == SyntaxKind.ExtendsKeyword)
            {
                seenExtendsClause = true;
            }
            else
            {
                seenImplementsClause = true;
            }

            NextToken();
            var types = new SyntaxListBuilder<ExpressionWithTypeArgumentsSyntax>();
            int? trailingCommaStart = null;
            if (HasHeritageClauseElement())
            {
                while (true)
                {
                    var typeStart = _current.Start;
                    var expression = ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: true, allowInstantiationExpression: false);
                    var typeArguments = At(SyntaxKind.LessThanToken) ? ParseTypeArguments() : [];
                    types.Add(new ExpressionWithTypeArgumentsSyntax(_source, SpanFrom(typeStart), expression, typeArguments));
                    trailingCommaStart = null;
                    if (At(SyntaxKind.CommaToken))
                    {
                        trailingCommaStart = _current.Start;
                        NextToken();
                        if (HasHeritageClauseElement())
                        {
                            continue;
                        }
                    }

                    break;
                }
            }

            if (types.Count == 0)
            {
                var keyword = token == SyntaxKind.ExtendsKeyword ? "extends" : "implements";
                _diagnostics.ReportError(_source, new TextSpan(_current.FullStart, 0), 1097, DiagnosticMessages.Format(1097, keyword));
            }
            else if (trailingCommaStart is { } commaStart)
            {
                _diagnostics.ReportError(_source, new TextSpan(commaStart, 1), 1009, DiagnosticMessages.Format(1009));
            }

            if (!duplicateHeritageClause)
            {
                clauses.Add(new HeritageClauseSyntax(_source, SpanFrom(start), token, types.ToList()));
            }
        }

        return clauses.ToList();
    }

    private bool HasHeritageClauseElement()
    {
        if (At(SyntaxKind.OpenBraceToken))
        {
            if (PeekKind(1) == SyntaxKind.CloseBraceToken)
            {
                var afterClose = PeekKind(2);
                return afterClose is SyntaxKind.CommaToken or SyntaxKind.OpenBraceToken or
                    SyntaxKind.ExtendsKeyword or SyntaxKind.ImplementsKeyword;
            }

            return true;
        }

        if (At(SyntaxKind.ExtendsKeyword) || At(SyntaxKind.ImplementsKeyword))
        {
            return false;
        }

        return IsStartOfExpressionKind(_current.Kind);
    }

    private IReadOnlyList<ClassElementSyntax> ParseClassMembers()
    {
        // Mirrors PCClassMembers list recovery from internal/parser/parser.go:
        // non-members report TS1068 and stop when an enclosing statement can resume.
        var members = new SyntaxListBuilder<ClassElementSyntax>();
        if (!At(SyntaxKind.OpenBraceToken))
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
            MatchSemicolon();
            return members.ToList();
        }

        NextToken();
        _classMemberListDepth++;
        var previousParsingContexts = PushParsingContext(ParsingContext.ClassMembers);
        try
        {
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                if (!LooksLikeClassElementStart())
                {
                    _diagnostics.ReportError(_source, _current.Span, 1068, DiagnosticMessages.Format(1068));
                    if (CanStartEnclosingStatement())
                    {
                        break;
                    }

                    var skipped = _current.Start;
                    NextToken();
                    if (_current.Start == skipped && !At(SyntaxKind.EndOfFileToken))
                    {
                        NextToken();
                    }

                    continue;
                }

                var before = _current.Start;
                members.Add(ParseClassElement());
                if (_current.Start == before && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }

            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
            return members.ToList();
        }
        finally
        {
            _classMemberListDepth--;
            _parsingContexts = previousParsingContexts;
        }
    }

    private bool LooksLikeClassElementStart()
    {
        // Mirrors Parser.scanClassMemberStart in internal/parser/parser.go.
        if (At(SyntaxKind.SemicolonToken) || At(SyntaxKind.AtToken))
        {
            return true;
        }

        // Common members end the property name at an immediate delimiter or line break.
        // Those bytes always scan to a token accepted by the full lookahead below, so
        // skip the speculative scan and let normal token consumption scan it once.
        if (IsLiteralPropertyName(_current.Kind))
        {
            var position = _current.End;
            if ((uint)position >= (uint)_source.Length ||
                _source[position] is (byte)':' or (byte)';' or (byte)',' or (byte)'(' or (byte)'}' or (byte)'\r' or (byte)'\n')
            {
                return true;
            }
        }

        var state = CaptureState();
        try
        {
            var idKind = SyntaxKind.Unknown;
            while (IsModifierKind(_current.Kind))
            {
                idKind = _current.Kind;
                if (IsClassMemberModifier(idKind))
                {
                    return true;
                }

                NextToken();
            }

            if (At(SyntaxKind.AsteriskToken))
            {
                return true;
            }

            if (IsLiteralPropertyName(_current.Kind))
            {
                idKind = _current.Kind;
                NextToken();
            }

            if (At(SyntaxKind.OpenBracketToken))
            {
                return true;
            }

            if (idKind != SyntaxKind.Unknown)
            {
                if (!idKind.IsKeyword() || idKind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword)
                {
                    return true;
                }

                if (_current.Kind is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken or SyntaxKind.ExclamationToken or
                    SyntaxKind.ColonToken or SyntaxKind.EqualsToken or SyntaxKind.QuestionToken)
                {
                    return true;
                }

                return CanParseSemicolon();
            }

            return false;
        }
        finally
        {
            RestoreState(state);
        }
    }

    private ClassElementSyntax ParseClassElement()
    {
        var start = _current.Start;
        if (At(SyntaxKind.SemicolonToken))
        {
            var token = ConsumeToken();
            return new SemicolonClassElementSyntax(_source, token.Span);
        }

        var parsedModifiers = ParseClassMemberModifiers(out var modifierNodes);
        var modifiers = parsedModifiers.Modifiers;
        var decorators = parsedModifiers.Decorators;

        if (At(SyntaxKind.StaticKeyword) && PeekKind(1) == SyntaxKind.OpenBraceToken)
        {
            NextToken();
            var body = ParseClassStaticBlockBody();
            if (decorators.Count > 0)
            {
                _diagnostics.ReportError(_source, decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
            }

            if (modifiers != SyntaxModifiers.None)
            {
                _diagnostics.ReportError(_source, new TextSpan(start, 0), 1184, DiagnosticMessages.Format(1184));
            }

            return WithDecorators(new ClassStaticBlockDeclarationSyntax(_source, SpanFrom(start), modifiers, body), decorators);
        }

        if ((At(SyntaxKind.GetKeyword) || At(SyntaxKind.SetKeyword)) && LooksLikeAccessorDeclaration())
        {
            var accessorKind = _current.Kind;
            NextToken();
            var name = ParsePropertyName();
            var parameters = ParseParameters(
                allowLegacyParameterDecorators:
                    _experimentalDecorators &&
                    _currentClassIsDeclaration &&
                    accessorKind == SyntaxKind.SetKeyword);
            TypeSyntax? returnType = null;
            if (Take(SyntaxKind.ColonToken))
            {
                returnType = ParseReturnType();
            }

            var body = ParseClassFunctionBody(isGenerator: false, reportBraceOrSemicolon: false);
            ClassElementSyntax accessor = accessorKind == SyntaxKind.GetKeyword
                ? new GetAccessorDeclarationSyntax(_source, SpanFrom(start), modifiers, name, parameters, returnType, body)
                : new SetAccessorDeclarationSyntax(_source, SpanFrom(start), modifiers, name, parameters, returnType, body);
            ValidateMemberModifiers(
                accessor.Kind,
                parsedModifiers,
                in modifierNodes,
                ModifierParentKind.ClassLike,
                IsPrivateIdentifierName(name),
                _currentClassIsAbstract);
            return WithDecorators(accessor, decorators);
        }

        if (IsConstructorDeclarationStart())
        {
            NextToken();
            var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
            var hasParameterList = At(SyntaxKind.OpenParenToken);
            var parameters = ParseParameters(
                allowLegacyParameterDecorators: _experimentalDecorators && _currentClassIsDeclaration);
            TypeSyntax? returnType = null;
            if (Take(SyntaxKind.ColonToken))
            {
                returnType = ParseReturnType();
            }

            var body = ParseClassFunctionBody(isGenerator: false, reportBraceOrSemicolon: true);
            var constructor = new ConstructorDeclarationSyntax(_source, SpanFrom(start), modifiers, typeParameters, parameters, returnType, body);
            if (hasParameterList)
            {
                // Provenance: pinned typescript-go checkSignatureDeclaration /
                // checkGrammarModifiers. A missing '(' produces blocking TS1005 before
                // checker grammar checks, so recovered constructor-form fields must not
                // leak parser-side modifier diagnostics or disturb same-position recovery.
                ValidateMemberModifiers(
                    SyntaxKind.Constructor,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.ClassLike,
                    isPrivateIdentifierMember: false,
                    _currentClassIsAbstract);
            }

            return WithDecorators(constructor, decorators);
        }

        if (At(SyntaxKind.OpenBracketToken) && LooksLikeIndexSignature())
        {
            NextToken();
            var parameterName = ParseBindingIdentifier("index signature parameter");
            Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
            var keyType = ParseType();
            Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
            var valueType = ParseIndexSignatureValueType();
            ConsumeMemberTerminator();
            var indexSignature = new ClassIndexSignatureSyntax(_source, SpanFrom(start), modifiers, parameterName, keyType, valueType);
            ValidateMemberModifiers(
                SyntaxKind.IndexSignature,
                parsedModifiers,
                in modifierNodes,
                ModifierParentKind.ClassLike,
                isPrivateIdentifierMember: false,
                _currentClassIsAbstract);
            return WithDecorators(indexSignature, decorators);
        }

        var isGenerator = Take(SyntaxKind.AsteriskToken);
        var memberName = ParsePropertyName();
        var isPrivateMember = IsPrivateIdentifierName(memberName);
        var questionTokenSpan = At(SyntaxKind.QuestionToken) ? _current.Span : (TextSpan?)null;
        var isOptional = Take(SyntaxKind.QuestionToken);
        var hasExclamation = !isOptional && !_current.PrecedingLineBreak && Take(SyntaxKind.ExclamationToken);
        if (isGenerator || At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken))
        {
            var isAsync = (modifiers & SyntaxModifiers.Async) != 0;
            var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
            var parameters = ParseParameters(
                isGenerator,
                isAsync,
                _experimentalDecorators && _currentClassIsDeclaration);
            TypeSyntax? returnType = null;
            if (Take(SyntaxKind.ColonToken))
            {
                returnType = ParseReturnType();
            }

            var body = ParseClassFunctionBody(isGenerator, isAsync, reportBraceOrSemicolon: true);
            var method = new MethodDeclarationSyntax(_source, SpanFrom(start), modifiers, isGenerator, memberName, isOptional, typeParameters, parameters, returnType, body);
            method.HasModifierGrammarError = ValidateMemberModifiers(
                SyntaxKind.MethodDeclaration,
                parsedModifiers,
                in modifierNodes,
                ModifierParentKind.ClassLike,
                isPrivateMember,
                _currentClassIsAbstract);
            return WithDecorators(method, decorators);
        }

        TypeSyntax? type = null;
        if (Take(SyntaxKind.ColonToken))
        {
            type = ParseType();
        }

        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.EqualsToken))
        {
            // Mirrors parsePropertyDeclaration: initializers are parsed with an implicit
            // function boundary (Yield/Await/DisallowIn cleared).
            var previousGenerator = _inGenerator;
            var previousAwait = _awaitContext;
            var previousDisallowIn = _disallowIn;
            _inGenerator = false;
            _awaitContext = false;
            _disallowIn = false;
            try
            {
                initializer = ParseAssignmentExpression();
            }
            finally
            {
                _disallowIn = previousDisallowIn;
                _inGenerator = previousGenerator;
                _awaitContext = previousAwait;
            }
        }

        ParseSemicolonAfterPropertyName(memberName, type, initializer);
        var property = new PropertyDeclarationSyntax(_source, SpanFrom(start), modifiers, memberName, isOptional, hasExclamation, type, initializer);
        var hadModifierError = ValidateMemberModifiers(
            SyntaxKind.PropertyDeclaration,
            parsedModifiers,
            in modifierNodes,
            ModifierParentKind.ClassLike,
            isPrivateMember,
            _currentClassIsAbstract);
        if (!hadModifierError &&
            (modifiers & SyntaxModifiers.Accessor) != 0 &&
            isOptional &&
            questionTokenSpan is { } optionalSpan)
        {
            _diagnostics.ReportError(_source, optionalSpan, 1276, DiagnosticMessages.Format(1276));
        }

        return WithDecorators(property, decorators);
    }

    private BlockSyntax? ParseClassFunctionBody(
        bool isGenerator,
        bool isAsync = false,
        bool reportBraceOrSemicolon = false)
    {
        return ParseFunctionBlock(isGenerator, isAsync, reportBraceOrSemicolon);
    }

    private void ConsumeMemberTerminator()
    {
        if (At(SyntaxKind.SemicolonToken))
        {
            NextToken();
            return;
        }

        if (At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.EndOfFileToken) || _current.PrecedingLineBreak)
        {
            return;
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
    }

    // Mirrors parseSemicolonAfterPropertyName in internal/parser/parser.go.
    private void ParseSemicolonAfterPropertyName(NameSyntax name, TypeSyntax? type, ExpressionSyntax? initializer)
    {
        if (At(SyntaxKind.AtToken) && !_current.PrecedingLineBreak)
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1436, DiagnosticMessages.Format(1436));
            return;
        }

        if (At(SyntaxKind.OpenParenToken))
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1441, DiagnosticMessages.Format(1441));
            NextToken();
            return;
        }

        if (type is not null && !CanParseSemicolon())
        {
            if (initializer is not null)
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
            }
            else
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1442, DiagnosticMessages.Format(1442));
            }

            return;
        }

        if (TryParseSemicolon())
        {
            return;
        }

        if (initializer is not null)
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
            return;
        }

        ReportErrorForMissingSemicolonAfter(name);
    }

    private static bool IsPrivateIdentifierName(NameSyntax name) =>
        name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier };

    private bool ValidateMemberModifiers(
        SyntaxKind nodeKind,
        ModifierParseResult parsedModifiers,
        in ParsedModifierList modifierNodes,
        ModifierParentKind parentKind,
        bool isPrivateIdentifierMember,
        bool isAbstractClass)
    {
        if (modifierNodes.Count == 0 ||
            nodeKind == SyntaxKind.Constructor && parsedModifiers.Decorators.Count != 0 ||
            _experimentalDecorators && parsedModifiers.Decorators.Count != 0 && isPrivateIdentifierMember)
        {
            return false;
        }

        return ValidateModifierGrammar(
            nodeKind,
            in modifierNodes,
            parentKind,
            isNamespaceContainer: false,
            isAbstractClass,
            isPrivateIdentifierMember);
    }

    private ModifierParseResult ParseClassMemberModifiers()
    {
        if (!At(SyntaxKind.AtToken) && ClassMemberModifierFlag(_current.Kind) == SyntaxModifiers.None)
        {
            return new ModifierParseResult(SyntaxModifiers.None, []);
        }

        return ParseClassMemberModifiersCore(out _);
    }

    private ModifierParseResult ParseClassMemberModifiers(out ParsedModifierList modifierNodes)
    {
        if (!At(SyntaxKind.AtToken) && ClassMemberModifierFlag(_current.Kind) == SyntaxModifiers.None)
        {
            modifierNodes = default;
            return new ModifierParseResult(SyntaxModifiers.None, []);
        }

        return ParseClassMemberModifiersCore(out modifierNodes);
    }

    private ModifierParseResult ParseClassMemberModifiersCore(out ParsedModifierList modifierNodes)
    {
        modifierNodes = default;
        var modifiers = SyntaxModifiers.None;
        List<DecoratorSyntax>? decorators = null;
        var hasSeenStaticModifier = false;
        while (true)
        {
            if (At(SyntaxKind.AtToken))
            {
                (decorators ??= []).Add(ParseDecorator());
                continue;
            }

            var modifier = ClassMemberModifierFlag(_current.Kind);

            if (modifier == SyntaxModifiers.None)
            {
                break;
            }

            var modifierKind = _current.Kind;
            if (modifierKind == SyntaxKind.StaticKeyword &&
                (PeekKind(1) == SyntaxKind.OpenBraceToken || hasSeenStaticModifier))
            {
                break;
            }

            if (!NextTokenCanFollowClassMemberModifier(modifierKind))
            {
                break;
            }

            var modifierSpan = _current.Span;
            modifiers |= ConsumeModifier(modifier);
            modifierNodes.Add(new ParsedModifier(modifierKind, modifier, modifierSpan));
            if (modifierKind == SyntaxKind.StaticKeyword)
            {
                hasSeenStaticModifier = true;
            }
        }

        return new ModifierParseResult(
            modifiers,
            decorators is null ? [] : decorators);
    }

    private static SyntaxModifiers ClassMemberModifierFlag(SyntaxKind kind) => kind switch
    {
        SyntaxKind.ExportKeyword => SyntaxModifiers.Export,
        SyntaxKind.PublicKeyword => SyntaxModifiers.Public,
        SyntaxKind.PrivateKeyword => SyntaxModifiers.Private,
        SyntaxKind.ProtectedKeyword => SyntaxModifiers.Protected,
        SyntaxKind.StaticKeyword => SyntaxModifiers.Static,
        SyntaxKind.ReadonlyKeyword => SyntaxModifiers.Readonly,
        SyntaxKind.AbstractKeyword => SyntaxModifiers.Abstract,
        SyntaxKind.OverrideKeyword => SyntaxModifiers.Override,
        SyntaxKind.DeclareKeyword => SyntaxModifiers.Declare,
        SyntaxKind.AccessorKeyword => SyntaxModifiers.Accessor,
        SyntaxKind.AsyncKeyword => SyntaxModifiers.Async,
        _ => SyntaxModifiers.None,
    };

    private ModifierParseResult ParseParameterModifiers(out ParsedModifierList modifierNodes)
    {
        // Provenance: mirrors parseModifiersEx(allowDecorators: true,
        // permitConstAsModifier: false, stopOnStartOfClassStaticBlock: false) in pinned
        // typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a.
        var modifiers = SyntaxModifiers.None;
        modifierNodes = default;
        List<DecoratorSyntax>? decorators = null;
        TextSpan? firstElementSpan = null;
        var hasLeadingModifier = false;
        var hasTrailingDecorator = false;
        var hasTrailingModifier = false;
        var hasSeenStaticModifier = false;
        while (true)
        {
            if (At(SyntaxKind.AtToken) && !hasTrailingModifier)
            {
                var decorator = ParseDecorator();
                (decorators ??= []).Add(decorator);
                firstElementSpan ??= decorator.Span;
                if (hasLeadingModifier)
                {
                    hasTrailingDecorator = true;
                }

                continue;
            }

            var modifierKind = _current.Kind;
            var modifier = ParameterModifierFlag(modifierKind);
            if (modifier == SyntaxModifiers.None ||
                modifierKind == SyntaxKind.StaticKeyword && hasSeenStaticModifier ||
                !CanFollowParameterModifier(modifierKind))
            {
                break;
            }

            var modifierSpan = _current.Span;
            modifiers |= ConsumeModifier(modifier);
            modifierNodes.Add(new ParsedModifier(modifierKind, modifier, modifierSpan));
            firstElementSpan ??= modifierSpan;
            if (modifierKind == SyntaxKind.StaticKeyword)
            {
                hasSeenStaticModifier = true;
            }

            if (hasTrailingDecorator)
            {
                hasTrailingModifier = true;
            }
            else
            {
                hasLeadingModifier = true;
            }
        }

        return new ModifierParseResult(
            modifiers,
            decorators is null ? [] : decorators,
            FirstModifierOrDecoratorSpan: firstElementSpan);
    }

    private static SyntaxModifiers ParameterModifierFlag(SyntaxKind kind) => kind switch
    {
        SyntaxKind.AbstractKeyword => SyntaxModifiers.Abstract,
        SyntaxKind.AccessorKeyword => SyntaxModifiers.Accessor,
        SyntaxKind.AsyncKeyword => SyntaxModifiers.Async,
        SyntaxKind.ConstKeyword => SyntaxModifiers.Const,
        SyntaxKind.DeclareKeyword => SyntaxModifiers.Declare,
        SyntaxKind.DefaultKeyword => SyntaxModifiers.Default,
        SyntaxKind.ExportKeyword => SyntaxModifiers.Export,
        SyntaxKind.InKeyword => SyntaxModifiers.In,
        SyntaxKind.OutKeyword => SyntaxModifiers.Out,
        SyntaxKind.OverrideKeyword => SyntaxModifiers.Override,
        SyntaxKind.PrivateKeyword => SyntaxModifiers.Private,
        SyntaxKind.ProtectedKeyword => SyntaxModifiers.Protected,
        SyntaxKind.PublicKeyword => SyntaxModifiers.Public,
        SyntaxKind.ReadonlyKeyword => SyntaxModifiers.Readonly,
        SyntaxKind.StaticKeyword => SyntaxModifiers.Static,
        _ => SyntaxModifiers.None,
    };

    private bool CanFollowParameterModifier(SyntaxKind modifierKind)
    {
        var next = PeekToken(1);
        switch (modifierKind)
        {
            case SyntaxKind.ConstKeyword:
                return next.Kind == SyntaxKind.EnumKeyword;
            case SyntaxKind.ExportKeyword:
                if (next.Kind == SyntaxKind.DefaultKeyword)
                {
                    return NextTokenCanFollowDefaultKeyword(2);
                }

                if (next.Kind == SyntaxKind.TypeKeyword)
                {
                    return CanFollowExportModifier(PeekToken(2));
                }

                return CanFollowExportModifier(next);
            case SyntaxKind.DefaultKeyword:
                return NextTokenCanFollowDefaultKeyword(1);
            case SyntaxKind.StaticKeyword:
                return CanFollowModifierToken(next.Kind);
            default:
                return !next.PrecedingLineBreak && CanFollowModifierToken(next.Kind);
        }
    }

    private bool NextTokenCanFollowDefaultKeyword(int offset)
    {
        var kind = PeekKind(offset);
        if (kind is SyntaxKind.ClassKeyword or SyntaxKind.FunctionKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.AtToken)
        {
            return true;
        }

        if (kind == SyntaxKind.AbstractKeyword)
        {
            return PeekKind(offset + 1) == SyntaxKind.ClassKeyword && !PeekToken(offset + 1).PrecedingLineBreak;
        }

        if (kind == SyntaxKind.AsyncKeyword)
        {
            return PeekKind(offset + 1) == SyntaxKind.FunctionKeyword && !PeekToken(offset + 1).PrecedingLineBreak;
        }

        return false;
    }

    private static bool CanFollowExportModifier(Token next) =>
        next.Kind == SyntaxKind.AtToken ||
        next.Kind is not (SyntaxKind.AsteriskToken or SyntaxKind.AsKeyword or SyntaxKind.OpenBraceToken) &&
        CanFollowModifierToken(next.Kind);

    private static bool CanFollowModifierToken(SyntaxKind kind)
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/parser/parser.go canFollowModifier includes OpenBraceToken so a
        // modifier before an object binding pattern is parsed on the parameter.
        return kind is SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken or SyntaxKind.AsteriskToken or
            SyntaxKind.DotDotDotToken || IsLiteralPropertyName(kind);
    }

    private bool NextTokenCanFollowClassMemberModifier(SyntaxKind modifierKind)
    {
        var next = PeekToken(1);
        if (modifierKind != SyntaxKind.StaticKeyword && next.PrecedingLineBreak)
        {
            return false;
        }

        return next.Kind is SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken or SyntaxKind.AsteriskToken or
            SyntaxKind.DotDotDotToken || IsLiteralPropertyName(next.Kind);
    }

    private bool LooksLikeAccessorDeclaration()
    {
        if (_current.Kind is not (SyntaxKind.GetKeyword or SyntaxKind.SetKeyword))
        {
            return false;
        }

        var state = CaptureState();
        try
        {
            NextToken();
            if (!IsPropertyNameStart(_current.Kind))
            {
                return false;
            }

            if (At(SyntaxKind.OpenBracketToken))
            {
                SkipBalanced(SyntaxKind.OpenBracketToken, SyntaxKind.CloseBracketToken);
            }
            else
            {
                NextToken();
            }

            return At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken);
        }
        finally
        {
            RestoreState(state);
        }
    }

    private bool IsConstructorDeclarationStart()
    {
        if (At(SyntaxKind.ConstructorKeyword))
        {
            // Provenance: pinned typescript-go internal/parser/parser.go
            // tryParseConstructorDeclaration commits the constructor branch for any
            // ConstructorKeyword; constructor parsing reports a missing '(' at the
            // following token and lets the enclosing class-member list recover.
            return true;
        }

        if (!At(SyntaxKind.StringLiteral) || PeekKind(1) != SyntaxKind.OpenParenToken)
        {
            return false;
        }

        var raw = _source.ToString(_current.Span);
        var decoded = JsStringLiteralDecoder.DecodeQuoted(_source.Slice(_current.Span));
        return (decoded.IsValid ? decoded.Value : UnquoteSimpleString(raw)) == "constructor";
    }

    private bool LooksLikeIndexSignature()
    {
        if (!At(SyntaxKind.OpenBracketToken))
        {
            return false;
        }

        var state = CaptureState();
        try
        {
            NextToken();
            var depth = 1;
            while (!At(SyntaxKind.EndOfFileToken))
            {
                if (At(SyntaxKind.OpenBracketToken))
                {
                    depth++;
                }
                else if (At(SyntaxKind.CloseBracketToken))
                {
                    depth--;
                    if (depth == 0)
                    {
                        return false;
                    }
                }
                else if (depth == 1 && At(SyntaxKind.ColonToken))
                {
                    return true;
                }

                NextToken();
            }

            return false;
        }
        finally
        {
            RestoreState(state);
        }
    }

    private void SkipBalanced(SyntaxKind open, SyntaxKind close)
    {
        if (!At(open))
        {
            return;
        }

        var depth = 0;
        while (!At(SyntaxKind.EndOfFileToken))
        {
            if (At(open))
            {
                depth++;
            }
            else if (At(close))
            {
                depth--;
                NextToken();
                if (depth == 0)
                {
                    return;
                }

                continue;
            }

            NextToken();
        }
    }

    private EnumDeclarationSyntax ParseEnumDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.EnumKeyword, 1005, "'enum' expected.");
        var name = ParseBindingIdentifier("enum name");
        var members = new SyntaxListBuilder<EnumMemberSyntax>();
        // Provenance: internal/parser/parser.go parseEnumDeclaration clears the
        // enclosing Yield/Await contexts while parsing enum members.
        var previousGenerator = _inGenerator;
        var previousAwaitContext = _awaitContext;
        var previousParsingContexts = _parsingContexts;
        _inGenerator = false;
        _awaitContext = false;
        try
        {
        if (Take(SyntaxKind.OpenBraceToken))
        {
            _parsingContexts |= ParsingContext.EnumMembers;
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var before = _current.Start;
                var memberStart = _current.Start;
                var memberName = ParsePropertyName();
                ExpressionSyntax? initializer = null;
                if (Take(SyntaxKind.EqualsToken))
                {
                    initializer = ParseAssignmentExpression();
                }

                members.Add(new EnumMemberSyntax(_source, SpanFrom(memberStart), memberName, initializer));
                if (Take(SyntaxKind.CommaToken))
                {
                    continue;
                }

                if (At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.EndOfFileToken))
                {
                    break;
                }

                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1357, DiagnosticMessages.Format(1357));
                if (_current.Start == before)
                {
                    NextToken();
                }
            }

            _parsingContexts = previousParsingContexts;
            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        }
        else
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        }
        }
        finally
        {
            _inGenerator = previousGenerator;
            _awaitContext = previousAwaitContext;
            _parsingContexts = previousParsingContexts;
        }

        return new EnumDeclarationSyntax(_source, SpanFrom(start), modifiers, name, members.ToList());
    }

    private StatementSyntax ParseModuleDeclaration(int start, SyntaxModifiers modifiers)
    {
        if (At(SyntaxKind.GlobalKeyword))
        {
            var globalToken = ConsumeToken();
            var globalName = new IdentifierNameSyntax(_source, globalToken.Span, isKeyword: true);
            var body = At(SyntaxKind.OpenBraceToken) ? ParseModuleBlock(inNamespaceBlock: false) : null;
            if (body is null)
            {
                ParseSemicolon();
            }

            return new ModuleDeclarationSyntax(_source, SpanFrom(start), modifiers, SyntaxKind.GlobalKeyword, globalName, body);
        }

        var keyword = _current.Kind;
        Expect(keyword, 1005, keyword == SyntaxKind.NamespaceKeyword ? "'namespace' expected." : "'module' expected.");
        if (keyword == SyntaxKind.ModuleKeyword && At(SyntaxKind.StringLiteral))
        {
            var literal = (LiteralExpressionSyntax)ParseLiteralExpression(allowNull: false);
            var body = At(SyntaxKind.OpenBraceToken) ? ParseModuleBlock(inNamespaceBlock: false) : null;
            if (body is null)
            {
                ParseSemicolon();
            }

            return new ModuleDeclarationSyntax(_source, SpanFrom(start), modifiers, keyword, literal, body);
        }

        return ParseModuleOrNamespaceDeclaration(start, modifiers, keyword);
    }

    private ModuleDeclarationSyntax ParseModuleOrNamespaceDeclaration(int start, SyntaxModifiers modifiers, SyntaxKind keyword)
    {
        var segments = new List<(int Start, IdentifierNameSyntax Name, SyntaxModifiers Modifiers)>();
        var segmentStart = start;
        var segmentModifiers = modifiers;
        while (true)
        {
            // Provenance: internal/parser/parser.go parseModuleOrNamespaceDeclaration.
            // Only the outer segment is a binding identifier; dotted segments are
            // identifier names and may be keywords.
            var name = segments.Count == 0
                ? ParseBindingIdentifier("namespace name")
                : ParseIdentifierName("namespace name");
            segments.Add((segmentStart, name, segmentModifiers));
            if (!Take(SyntaxKind.DotToken))
            {
                break;
            }

            segmentStart = _current.Start;
            segmentModifiers = SyntaxModifiers.Export;
        }

        // Provenance: internal/parser/parser.go parseModuleOrNamespaceDeclaration:
        // identifier namespace/module declarations always require a module block.
        var body = (SyntaxNode)ParseModuleBlock(inNamespaceBlock: true);

        var innermost = segments[^1];
        var declaration = new ModuleDeclarationSyntax(
            _source,
            SpanFrom(innermost.Start),
            innermost.Modifiers,
            keyword,
            innermost.Name,
            body);
        for (var index = segments.Count - 2; index >= 0; index--)
        {
            var segment = segments[index];
            declaration = new ModuleDeclarationSyntax(_source, SpanFrom(segment.Start), segment.Modifiers, keyword, segment.Name, declaration);
        }

        return declaration;
    }

    private ModuleBlockSyntax ParseModuleBlock(bool inNamespaceBlock)
    {
        var start = _current.Start;
        if (!At(SyntaxKind.OpenBraceToken))
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
            return new ModuleBlockSyntax(_source, new TextSpan(start, 0), []);
        }

        NextToken();
        var statements = new SyntaxListBuilder<StatementSyntax>();
        var previousModuleElementContext = _inModuleElementContext;
        var previousNamespaceBlock = _inNamespaceBlock;
        var previousParsingContexts = PushParsingContext(ParsingContext.BlockStatements);
        _inModuleElementContext = true;
        _inNamespaceBlock = inNamespaceBlock;
        _moduleBlockNestingDepth++;
        try
        {
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                // Mirrors PCBlockStatements list recovery in parseListIndex /
                // abortParsingListOrMoveToNextToken: tokens that cannot start a statement
                // report TS1128 and are skipped without synthesizing an empty statement.
                if (!IsStartOfStatement())
                {
                    _diagnostics.ReportError(_source, _current.Span, 1128, DiagnosticMessages.Format(1128));
                    // Mirrors abortParsingListOrMoveToNextToken(PCBlockStatements) in the
                    // pinned parser: an enclosing PCClassMembers list accepts the current
                    // token, so leave it unconsumed for the class member parser to resume.
                    if (ShouldAbortStatementListForEnclosingClassMember())
                    {
                        break;
                    }

                    NextToken();
                    continue;
                }

                var before = _current.Start;
                statements.Add(ParseStatement());
                if (_current.Start == before && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }
        }
        finally
        {
            _moduleBlockNestingDepth--;
            _inModuleElementContext = previousModuleElementContext;
            _inNamespaceBlock = previousNamespaceBlock;
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new ModuleBlockSyntax(_source, SpanFrom(start), statements.ToList());
    }

    private VariableStatementSyntax ParseVariableStatement(int start, SyntaxModifiers modifiers, bool consumeSemicolon)
    {
        var declarationList = ParseVariableDeclarationList();
        if (consumeSemicolon)
        {
            ParseSemicolon();
        }

        return new VariableStatementSyntax(_source, SpanFrom(start), modifiers, declarationList);
    }

    private VariableDeclarationListSyntax ParseVariableDeclarationList() =>
        ParseVariableDeclarationList(out _);

    private VariableDeclarationListSyntax ParseVariableDeclarationList(
        out bool hadTrailingComma,
        bool allowExclamation = true)
    {
        // Mirrors PCVariableDeclarations list termination (ASI and comma tracking)
        // from internal/parser/parser.go, plus TS1009 trailing-comma grammar validation.
        var start = _current.Start;
        var declarationKind = _current.Kind;
        var declarationKindEnd = _current.End;
        var isAwaitUsing = false;
        if (At(SyntaxKind.AwaitKeyword))
        {
            NextToken();
            Expect(SyntaxKind.UsingKeyword, 1005, "'using' expected.");
            declarationKind = SyntaxKind.UsingKeyword;
            isAwaitUsing = true;
        }
        else
        {
            NextToken();
        }

        if (At(SyntaxKind.OfKeyword) &&
            IsIdentifierToken(PeekKind(1)) &&
            PeekKind(2) == SyntaxKind.CloseParenToken)
        {
            _diagnostics.ReportError(
                _source,
                new TextSpan(declarationKindEnd, 0),
                1123,
                DiagnosticMessages.Format(1123));
            hadTrailingComma = false;
            return new VariableDeclarationListSyntax(
                _source,
                TextSpan.FromBounds(start, declarationKindEnd),
                declarationKind,
                [],
                isAwaitUsing);
        }

        var declarations = new SyntaxListBuilder<VariableDeclarationSyntax>();
        int? trailingCommaStart = null;
        if (!CanStartVariableDeclaration() && !IsVariableDeclarationListTerminator())
        {
            // Mirrors parsingContextErrors(PCVariableDeclarations): an empty declaration
            // list followed by a non-terminator reports the expected declarator here.
            // The semicolon recovery diagnostic is at the same position and is suppressed
            // by DiagnosticSink, matching the pinned parser.
            if (_current.Kind.IsKeyword())
            {
                var text = _source.ToString(_current.Span);
                _diagnostics.ReportError(_source, _current.Span, 1389, DiagnosticMessages.Format(1389, text));
            }
            else
            {
                _diagnostics.ReportError(_source, _current.Span, 1134, DiagnosticMessages.Format(1134));
            }
        }

        var previousParsingContexts = PushParsingContext(ParsingContext.VariableDeclarations);
        try
        {
            while (true)
            {
                if (!CanStartVariableDeclaration())
                {
                    break;
                }

                var declarationStart = _current.Start;
                declarations.Add(ParseVariableDeclaration(allowExclamation));
                if (_current.Start == declarationStart &&
                    !IsVariableDeclarationListTerminator() &&
                    !At(SyntaxKind.CommaToken))
                {
                    NextToken();
                }

                trailingCommaStart = null;
                if (At(SyntaxKind.CommaToken))
                {
                    trailingCommaStart = _current.Start;
                    NextToken();
                    continue;
                }

                if (IsVariableDeclarationListTerminator())
                {
                    break;
                }

                _diagnostics.ReportError(_source, _current.Span, 1005, "',' expected.");
                if (!CanStartVariableDeclaration())
                {
                    if (IsVariableDeclarationListTerminator() || CanStartEnclosingStatement())
                    {
                        break;
                    }

                    // Mirrors abortParsingListOrMoveToNextToken(PCVariableDeclarations): report the
                    // list recovery diagnostic (deduplicated at the previous position), then skip
                    // tokens until a declarator, list terminator, or enclosing statement resumes.
                    do
                    {
                        _diagnostics.ReportError(_source, _current.Span, 1134, DiagnosticMessages.Format(1134));
                        NextToken();
                    }
                    while (!CanStartVariableDeclaration() &&
                           !IsVariableDeclarationListTerminator() &&
                           !CanStartEnclosingStatement() &&
                           !At(SyntaxKind.EndOfFileToken));

                    if (!CanStartVariableDeclaration())
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        if (trailingCommaStart is { } commaStart)
        {
            _diagnostics.ReportError(_source, new TextSpan(commaStart, 1), 1009, DiagnosticMessages.Format(1009));
        }

        hadTrailingComma = trailingCommaStart is not null;
        return new VariableDeclarationListSyntax(_source, SpanFrom(start), declarationKind, declarations.ToList(), isAwaitUsing);
    }

    private bool CanStartVariableDeclaration() =>
        _current.Kind is SyntaxKind.OpenBraceToken or SyntaxKind.OpenBracketToken or SyntaxKind.PrivateIdentifier ||
        IsIdentifierToken(_current.Kind);

    private bool IsVariableDeclarationListTerminator() =>
        At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.EndOfFileToken) ||
        _current.PrecedingLineBreak || At(SyntaxKind.InKeyword) || At(SyntaxKind.OfKeyword) || At(SyntaxKind.EqualsGreaterThanToken);

    private VariableDeclarationSyntax ParseVariableDeclaration(bool allowExclamation)
    {
        var declarationStart = _current.Start;
        NameSyntax name;
        if (At(SyntaxKind.PrivateIdentifier))
        {
            // Provenance: pinned typescript-go internal/parser/parser.go
            // parseVariableDeclarationWorker reports TS18029 and consumes the private token.
            var token = ConsumeToken();
            _diagnostics.ReportError(_source, token.Span, 18029, DiagnosticMessages.Format(18029));
            name = new IdentifierNameSyntax(_source, token.Span, isKeyword: false);
        }
        else
        {
            name = ParseBindingNameOrPattern("variable name");
        }

        RecordTopLevelAwaitBindingNames(name);
        var hasExclamation = allowExclamation &&
            name is IdentifierNameSyntax &&
            !_current.PrecedingLineBreak &&
            Take(SyntaxKind.ExclamationToken);
        TypeSyntax? type = null;
        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.ColonToken))
        {
            type = ParseType();
        }

        if (Take(SyntaxKind.EqualsToken))
        {
            initializer = ParseAssignmentExpression();
        }

        return new VariableDeclarationSyntax(_source, SpanFrom(declarationStart), name, hasExclamation, type, initializer);
    }

    private BlockSyntax ParseBlock()
    {
        var start = _current.Start;
        var opensAnonymousModuleBody = _nextBlockOpensAnonymousModuleBody;
        _nextBlockOpensAnonymousModuleBody = false;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        var statements = new SyntaxListBuilder<StatementSyntax>();
        var previousModuleElementContext = _inModuleElementContext;
        var previousNamespaceBlock = _inNamespaceBlock;
        var previousParsingContexts = PushParsingContext(ParsingContext.BlockStatements);
        _inModuleElementContext = opensAnonymousModuleBody;
        _inNamespaceBlock = opensAnonymousModuleBody;
        try
        {
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                // Mirrors PCBlockStatements list recovery in parseListIndex /
                // abortParsingListOrMoveToNextToken: tokens that cannot start a statement
                // report TS1128 (deduplicated at the previous diagnostic's position) and are
                // skipped without synthesizing an empty statement.
                if (!IsStartOfStatement())
                {
                    _diagnostics.ReportError(_source, _current.Span, 1128, DiagnosticMessages.Format(1128));
                    // Mirrors abortParsingListOrMoveToNextToken(PCBlockStatements) in the
                    // pinned parser: an enclosing PCClassMembers list accepts the current
                    // token, so leave it unconsumed for the class member parser to resume.
                    if (ShouldAbortStatementListForEnclosingClassMember())
                    {
                        break;
                    }

                    NextToken();
                    continue;
                }

                var previous = _current.Start;
                statements.Add(ParseStatement());
                if (_current.Start == previous && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }
        }
        finally
        {
            _inModuleElementContext = previousModuleElementContext;
            _inNamespaceBlock = previousNamespaceBlock;
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        var block = new BlockSyntax(_source, SpanFrom(start), statements.ToList());
        if (At(SyntaxKind.EqualsToken))
        {
            _diagnostics.ReportError(_source, _current.Span, 2809, DiagnosticMessages.Format(2809));
            NextToken();
        }

        return block;
    }

    private bool ShouldAbortStatementListForEnclosingClassMember() =>
        _classMemberListDepth > 0 && LooksLikeClassElementStart();

    private bool CurrentTokenResumesEnclosingList()
    {
        // Mirrors isInSomeParsingContext(inErrorRecovery: true) in pinned
        // typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a. Source and
        // statement lists accept non-semicolon statement starts, while an enclosing
        // PCClassMembers list also accepts its terminator and member starts.
        if (!At(SyntaxKind.SemicolonToken) && IsStartOfStatement())
        {
            return true;
        }

        if (_classMemberListDepth == 0)
        {
            return false;
        }

        return At(SyntaxKind.CloseBraceToken) ||
            !At(SyntaxKind.SemicolonToken) && LooksLikeClassElementStart();
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        var start = _current.Start;
        _ = Expect(SyntaxKind.ReturnKeyword, 1005, "'return' expected.");

        ExpressionSyntax? expression = null;
        if (!At(SyntaxKind.SemicolonToken) && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken) && !_current.PrecedingLineBreak)
        {
            expression = ParseExpressionAllowIn();
        }

        ParseSemicolon();
        return new ReturnStatementSyntax(_source, SpanFrom(start), expression);
    }

    private IfStatementSyntax ParseIfStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        var thenStatement = ParseEmbeddedStatement();
        StatementSyntax? elseStatement = null;
        if (Take(SyntaxKind.ElseKeyword))
        {
            elseStatement = ParseEmbeddedStatement();
        }

        return new IfStatementSyntax(_source, SpanFrom(start), condition, thenStatement, elseStatement);
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new WhileStatementSyntax(_source, SpanFrom(start), condition, ParseEmbeddedStatement());
    }

    private StatementSyntax ParseForStatement()
    {
        var start = _current.Start;
        NextToken();
        var isAwait = Take(SyntaxKind.AwaitKeyword);
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        VariableDeclarationListSyntax? initializerDeclaration = null;
        ExpressionSyntax? initializerExpression = null;
        var initializerHadTrailingComma = false;
        var previousDisallowIn = _disallowIn;
        _disallowIn = true;
        try
        {
            if (At(SyntaxKind.ConstKeyword) || At(SyntaxKind.LetKeyword) || At(SyntaxKind.VarKeyword) ||
                At(SyntaxKind.UsingKeyword) && IsUsingDeclarationAt(0, disallowOf: true) ||
                At(SyntaxKind.AwaitKeyword) && IsAwaitUsingDeclarationAt(0, disallowOf: true))
            {
                initializerDeclaration = ParseVariableDeclarationList(
                    out initializerHadTrailingComma,
                    allowExclamation: false);
            }
            else if (!At(SyntaxKind.SemicolonToken))
            {
                initializerExpression = ParseExpression();
            }
        }
        finally
        {
            _disallowIn = previousDisallowIn;
        }

        if (At(SyntaxKind.InKeyword) || At(SyntaxKind.OfKeyword))
        {
            var isOf = At(SyntaxKind.OfKeyword);
            NextToken();
            ReportForInOrForOfDeclarationErrors(initializerDeclaration, isOf, initializerHadTrailingComma);
            var expression = isOf ? ParseAssignmentExpression() : ParseExpression();
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            var body = ParseEmbeddedStatement();
            return isOf
                ? new ForOfStatementSyntax(_source, SpanFrom(start), isAwait, initializerDeclaration, initializerExpression, expression, body)
                : new ForInStatementSyntax(_source, SpanFrom(start), initializerDeclaration, initializerExpression, expression, body);
        }

        Expect(SyntaxKind.SemicolonToken, 1005, "';' expected.");
        ExpressionSyntax? condition = null;
        if (!At(SyntaxKind.SemicolonToken))
        {
            condition = ParseExpression();
        }

        Expect(SyntaxKind.SemicolonToken, 1005, "';' expected.");
        ExpressionSyntax? incrementor = null;
        if (!At(SyntaxKind.CloseParenToken))
        {
            incrementor = ParseExpression();
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new ForStatementSyntax(_source, SpanFrom(start), initializerDeclaration, initializerExpression, condition, incrementor, ParseEmbeddedStatement());
    }

    // Mirrors the declaration-list checks in checkGrammarForInOrForOfStatement
    // (internal/checker/grammarchecks.go). These checks only inspect the parsed
    // initializer syntax, so they live with the parser.
    private void ReportForInOrForOfDeclarationErrors(
        VariableDeclarationListSyntax? declarationList,
        bool isForOf,
        bool hadTrailingComma)
    {
        if (declarationList is null || hadTrailingComma || declarationList.Declarations.Count == 0)
        {
            return;
        }

        if (declarationList.Declarations.Count > 1)
        {
            var code = isForOf ? 1188 : 1091;
            _diagnostics.ReportError(
                _source,
                declarationList.Declarations[1].Span,
                code,
                DiagnosticMessages.Format(code));
            return;
        }

        var first = declarationList.Declarations[0];
        if (first.Initializer is not null)
        {
            var code = isForOf ? 1190 : 1189;
            _diagnostics.ReportError(_source, first.Name.Span, code, DiagnosticMessages.Format(code));
            return;
        }

        if (first.Type is not null)
        {
            var code = isForOf ? 2483 : 2404;
            _diagnostics.ReportError(_source, first.Span, code, DiagnosticMessages.Format(code));
        }
    }

    private DoStatementSyntax ParseDoStatement()
    {
        var start = _current.Start;
        NextToken();
        var statement = ParseEmbeddedStatement();
        Expect(SyntaxKind.WhileKeyword, 1005, "'while' expected.");
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        // Provenance: internal/parser/parser.go parseDoStatement uses
        // parseOptional(SemicolonToken): ASI is accepted even without a line break.
        MatchSemicolon();
        return new DoStatementSyntax(_source, SpanFrom(start), statement, condition);
    }

    private ThrowStatementSyntax ParseThrowStatement()
    {
        var start = _current.Start;
        NextToken();
        var expression = ParseExpressionAllowIn();
        ParseSemicolon();
        return new ThrowStatementSyntax(_source, SpanFrom(start), expression);
    }

    private StatementSyntax ParseBreakOrContinue(SyntaxKind kind)
    {
        var start = _current.Start;
        ConsumeToken();
        IdentifierNameSyntax? label = null;
        if (!CanParseSemicolon())
        {
            label = ParseLabelIdentifier();
        }

        ParseSemicolon();
        var span = SpanFrom(start);
        return kind == SyntaxKind.BreakStatement
            ? new BreakStatementSyntax(_source, span, label)
            : new ContinueStatementSyntax(_source, span, label);
    }

    private IdentifierNameSyntax ParseLabelIdentifier()
    {
        // Mirrors parseIdentifierUnlessAtSemicolon followed by createIdentifierWithDiagnostic:
        // `await` in an [Await] context reports TS1003 and is left unconsumed.
        if (IsIdentifier(_current.Kind))
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        if (_current.Kind.IsReservedWord())
        {
            var text = _source.ToString(_current.Span);
            _diagnostics.ReportError(_source, _current.Span, 1359, DiagnosticMessages.Format(1359, text));
        }
        else
        {
            _diagnostics.ReportError(_source, _current.Span, 1003, DiagnosticMessages.Format(1003));
        }

        return new IdentifierNameSyntax(_source, new TextSpan(_current.Start, 0), isKeyword: false);
    }

    private WithStatementSyntax ParseWithStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var expression = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new WithStatementSyntax(_source, SpanFrom(start), expression, ParseEmbeddedStatement());
    }

    private SwitchStatementSyntax ParseSwitchStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var expression = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new SwitchStatementSyntax(_source, SpanFrom(start), expression, ParseCaseBlock());
    }

    private CaseBlockSyntax ParseCaseBlock()
    {
        var start = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        var clauses = new SyntaxListBuilder<CaseOrDefaultClauseSyntax>();
        var previousParsingContexts = PushParsingContext(ParsingContext.SwitchClauses);
        try
        {
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var before = _current.Start;
                if (At(SyntaxKind.CaseKeyword))
                {
                    clauses.Add(ParseCaseClause());
                }
                else if (At(SyntaxKind.DefaultKeyword))
                {
                    clauses.Add(ParseDefaultClause());
                }
                else
                {
                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1130, DiagnosticMessages.Format(1130));
                    // Provenance: internal/parser/parser.go parseCaseBlock / PCSwitchClauses.
                    // Abort the clause list without consuming so the enclosing statement list
                    // can resume on the unexpected token and report any unmatched brace.
                    return new CaseBlockSyntax(_source, SpanFrom(start), clauses.ToList());
                }

                if (_current.Start == before && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new CaseBlockSyntax(_source, SpanFrom(start), clauses.ToList());
    }

    private CaseClauseSyntax ParseCaseClause()
    {
        var start = _current.Start;
        NextToken();
        var expression = ParseExpression();
        Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
        var statements = ParseSwitchClauseStatements();
        return new CaseClauseSyntax(_source, SpanFrom(start), expression, statements);
    }

    private DefaultClauseSyntax ParseDefaultClause()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
        var statements = ParseSwitchClauseStatements();
        return new DefaultClauseSyntax(_source, SpanFrom(start), statements);
    }

    private IReadOnlyList<StatementSyntax> ParseSwitchClauseStatements()
    {
        var statements = new SyntaxListBuilder<StatementSyntax>();
        var previousModuleElementContext = _inModuleElementContext;
        var previousNamespaceBlock = _inNamespaceBlock;
        var previousParsingContexts = PushParsingContext(ParsingContext.SwitchClauseStatements);
        _inModuleElementContext = false;
        _inNamespaceBlock = false;
        try
        {
            while (!At(SyntaxKind.CaseKeyword) && !At(SyntaxKind.DefaultKeyword) &&
                   !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                if (!IsStartOfStatement())
                {
                    _diagnostics.ReportError(
                        _source,
                        _current.Span,
                        1129,
                        DiagnosticMessages.Format(1129));
                    NextToken();
                    continue;
                }

                var before = _current.Start;
                statements.Add(ParseStatement());
                if (_current.Start == before && !At(SyntaxKind.CaseKeyword) && !At(SyntaxKind.DefaultKeyword) &&
                    !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }
            }
        }
        finally
        {
            _inModuleElementContext = previousModuleElementContext;
            _inNamespaceBlock = previousNamespaceBlock;
            _parsingContexts = previousParsingContexts;
        }

        return statements.ToList();
    }

    private TryStatementSyntax ParseTryStatement()
    {
        var start = _current.Start;
        Expect(SyntaxKind.TryKeyword, 1005, "'try' expected.");
        var tryBlock = ParseRequiredBlock();
        CatchClauseSyntax? catchClause = null;
        if (At(SyntaxKind.CatchKeyword))
        {
            catchClause = ParseCatchClause();
        }

        BlockSyntax? finallyBlock = null;
        if (catchClause is null || At(SyntaxKind.FinallyKeyword))
        {
            if (!At(SyntaxKind.FinallyKeyword))
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1472, DiagnosticMessages.Format(1472));
            }
            else
            {
                NextToken();
            }

            finallyBlock = ParseRequiredBlock();
        }

        return new TryStatementSyntax(_source, SpanFrom(start), tryBlock, catchClause, finallyBlock);
    }

    private CatchClauseSyntax ParseCatchClause()
    {
        var start = _current.Start;
        Expect(SyntaxKind.CatchKeyword, 1005, "'catch' expected.");
        VariableDeclarationSyntax? variableDeclaration = null;
        if (Take(SyntaxKind.OpenParenToken))
        {
            variableDeclaration = ParseVariableDeclaration(allowExclamation: false);
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            if (variableDeclaration.Type is { } catchType &&
                catchType is not KeywordTypeSyntax { Keyword: SyntaxKind.AnyKeyword or SyntaxKind.UnknownKeyword })
            {
                _diagnostics.ReportError(_source, catchType.Span, 1196, DiagnosticMessages.Format(1196));
            }

            if (variableDeclaration.Initializer is { } catchInitializer)
            {
                _diagnostics.ReportError(_source, catchInitializer.Span, 1197, DiagnosticMessages.Format(1197));
            }
        }

        return new CatchClauseSyntax(_source, SpanFrom(start), variableDeclaration, ParseRequiredBlock());
    }

    private BlockSyntax ParseRequiredBlock()
    {
        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseBlock();
        }

        var position = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        return new BlockSyntax(_source, new TextSpan(position, 0), []);
    }

    private DebuggerStatementSyntax ParseDebuggerStatement()
    {
        var start = _current.Start;
        NextToken();
        ParseSemicolon();
        return new DebuggerStatementSyntax(_source, SpanFrom(start));
    }

    private StatementSyntax ParseExpressionOrLabeledStatement()
    {
        var start = _current.Start;
        var expression = ParseExpression();
        if (expression is IdentifierExpressionSyntax identifier && Take(SyntaxKind.ColonToken))
        {
            var label = new IdentifierNameSyntax(_source, identifier.Span);
            return new LabeledStatementSyntax(_source, SpanFrom(start), label, ParseEmbeddedStatement());
        }

        if (!TryParseSemicolon())
        {
            ReportErrorForMissingSemicolonAfter(expression);
        }

        return new ExpressionStatementSyntax(_source, SpanFrom(start), expression);
    }

    private void ReportErrorForMissingSemicolonAfter(ExpressionSyntax expression)
    {
        if (expression is IdentifierExpressionSyntax identifier)
        {
            ReportErrorForMissingSemicolonAfterIdentifier(identifier.Value, identifier.Span);
            return;
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
    }

    private void ReportErrorForMissingSemicolonAfter(NameSyntax name)
    {
        if (name is IdentifierNameSyntax identifier)
        {
            ReportErrorForMissingSemicolonAfterIdentifier(identifier.Value, identifier.Span);
            return;
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
    }

    private void ReportErrorForMissingSemicolonAfterIdentifier(string value, TextSpan span)
    {
        switch (value)
        {
            case "const":
            case "let":
            case "var":
                _diagnostics.ReportError(_source, span, 1440, DiagnosticMessages.Format(1440));
                return;
            case "declare":
                return;
            case "interface":
                ReportErrorForInvalidDeclarationName(2427, 1438, SyntaxKind.OpenBraceToken);
                return;
            case "is":
                _diagnostics.ReportError(
                    _source,
                    TextSpan.FromBounds(span.Start, _current.Start),
                    1228,
                    DiagnosticMessages.Format(1228));
                return;
            case "module":
            case "namespace":
                ReportErrorForInvalidDeclarationName(2819, 1437, SyntaxKind.OpenBraceToken);
                return;
            case "type":
                ReportErrorForInvalidDeclarationName(2457, 1439, SyntaxKind.EqualsToken);
                return;
            default:
                var suggestion = GetMissingSemicolonSpellingSuggestion(value);
                if (suggestion.Length != 0)
                {
                    _diagnostics.ReportError(
                        _source,
                        span,
                        1435,
                        DiagnosticMessages.Format(1435, suggestion));
                }
                else
                {
                    _diagnostics.ReportError(_source, span, 1434, DiagnosticMessages.Format(1434));
                }

                return;
        }
    }

    private static string GetMissingSemicolonSpellingSuggestion(string text)
    {
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var maximumLengthDifference = Math.Max(2, (int)(text.Length * 0.34));
        var bestDistance = Math.Floor(text.Length * 0.4) + 0.9;
        string? best = null;
        for (var kindValue = (int)SyntaxFacts.FirstKeyword;
             kindValue <= (int)SyntaxFacts.LastKeyword;
             kindValue++)
        {
            var kind = (SyntaxKind)kindValue;
            var candidate = kind.GetText();
            if (candidate.Length <= 2 || candidate == text)
            {
                continue;
            }

            if (Math.Abs(candidate.Length - text.Length) > maximumLengthDifference)
            {
                continue;
            }

            var distance = GetLevenshteinDistance(text, candidate, bestDistance);
            if (distance < 0)
            {
                continue;
            }
            if (distance < bestDistance ||
                distance == bestDistance &&
                (best is null || string.CompareOrdinal(candidate, best) < 0))
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        if (best is not null)
        {
            return best;
        }

        for (var kindValue = (int)SyntaxFacts.FirstKeyword;
             kindValue <= (int)SyntaxFacts.LastKeyword;
             kindValue++)
        {
            var kind = (SyntaxKind)kindValue;
            var keyword = kind.GetText();
            if (text.Length > keyword.Length + 2 &&
                text.StartsWith(keyword, StringComparison.Ordinal))
            {
                return keyword + " " + text[keyword.Length..];
            }
        }

        return string.Empty;
    }

    // Provenance: pinned typescript-go internal/core/core.go levenshteinWithMax. Matching
    // characters advance without cost, case-only substitutions cost 0.1, and other
    // substitutions cost 2, with unit insertion/deletion cost.
    private static double GetLevenshteinDistance(string left, string right, double maxValue)
    {
        var previous = new double[right.Length + 1];
        var current = new double[right.Length + 1];
        var big = maxValue + 0.01;
        for (var j = 0; j <= right.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            var minJ = Math.Max((int)Math.Ceiling(i - maxValue), 1);
            var maxJ = Math.Min((int)Math.Floor(maxValue + i), right.Length);
            var columnMinimum = (double)i;
            for (var j = 1; j < minJ; j++)
            {
                current[j] = big;
            }

            for (var j = minJ; j <= maxJ; j++)
            {
                var leftCharacter = left[i - 1];
                var rightCharacter = right[j - 1];
                var substitutionDistance = char.ToLowerInvariant(leftCharacter) ==
                    char.ToLowerInvariant(rightCharacter)
                    ? previous[j - 1] + 0.1
                    : previous[j - 1] + 2;
                var distance = leftCharacter == rightCharacter
                    ? previous[j - 1]
                    : Math.Min(
                        previous[j] + 1,
                        Math.Min(current[j - 1] + 1, substitutionDistance));
                current[j] = distance;
                columnMinimum = Math.Min(columnMinimum, distance);
            }

            for (var j = maxJ + 1; j <= right.Length; j++)
            {
                current[j] = big;
            }

            if (columnMinimum > maxValue)
            {
                return -1;
            }

            (previous, current) = (current, previous);
        }

        var result = previous[right.Length];
        return result > maxValue ? -1 : result;
    }

    private void ReportErrorForInvalidDeclarationName(
        int nameCode,
        int blankCode,
        SyntaxKind tokenIfBlankName)
    {
        if (At(tokenIfBlankName))
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), blankCode, DiagnosticMessages.Format(blankCode));
            if (blankCode == 1437 && tokenIfBlankName == SyntaxKind.OpenBraceToken)
            {
                // Pinned parser recovery leaves the anonymous namespace body to parse as
                // an enclosing block. Its exports are accepted like module-block members;
                // grammar checks are skipped for the file because TS1437 is a parse error.
                _nextBlockOpensAnonymousModuleBody = true;
            }
        }
        else
        {
            _diagnostics.ReportError(
                _source,
                new TextSpan(_current.Start, _current.Span.Length),
                nameCode,
                DiagnosticMessages.Format(nameCode, _source.ToString(_current.Span)));
        }
    }

    private StatementSyntax ParseImportDeclarationOrEquals(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.ImportKeyword, 1005, "'import' expected.");
        var diagnosticsBefore = _diagnostics.ReportCount;
        var clauseStart = _current.Start;
        var isTypeOnly = false;
        var isDeferred = false;
        // Provenance: internal/parser/parser.go
        // parseImportDeclarationOrImportEqualsDeclaration phase-modifier disambiguation.
        IdentifierNameSyntax? importBinding = IsIdentifier(_current.Kind)
            ? ParseBindingIdentifier("import name")
            : null;
        if (importBinding is { Value: "type" } &&
            (_current.Kind != SyntaxKind.FromKeyword ||
             IsIdentifier(_current.Kind) && PeekKind(1) is SyntaxKind.FromKeyword or SyntaxKind.EqualsToken) &&
            (IsIdentifier(_current.Kind) ||
             _current.Kind is SyntaxKind.AsteriskToken or SyntaxKind.OpenBraceToken))
        {
            isTypeOnly = true;
            importBinding = IsIdentifier(_current.Kind)
                ? ParseBindingIdentifier("import name")
                : null;
        }
        else if (importBinding is { Value: "defer" })
        {
            var shouldParseAsDeferModifier = _current.Kind == SyntaxKind.FromKeyword
                ? PeekKind(1) != SyntaxKind.StringLiteral
                : _current.Kind is not (SyntaxKind.CommaToken or SyntaxKind.EqualsToken);
            if (shouldParseAsDeferModifier)
            {
                isDeferred = true;
                importBinding = IsIdentifier(_current.Kind)
                    ? ParseBindingIdentifier("import name")
                    : null;
            }
        }

        if (importBinding is not null &&
            _current.Kind is not (SyntaxKind.CommaToken or SyntaxKind.FromKeyword) &&
            !isDeferred)
        {
            RecordTopLevelAwaitIdentifierIfBinding(importBinding);
            return ParseImportEqualsDeclaration(start, modifiers, isTypeOnly, importBinding);
        }

        var namedImports = new SyntaxListBuilder<ImportSpecifierSyntax>();
        IdentifierNameSyntax? defaultImport = importBinding;
        IdentifierNameSyntax? namespaceImport = null;
        var hasNamedImportsClause = false;

        if (At(SyntaxKind.StringLiteral))
        {
            var sideEffectSpecifier = ParseCurrentStringLiteralText();
            var sideEffectAttributes = TryParseImportAttributes();
            ParseSemicolon();
            return new ImportDeclarationSyntax(
                _source,
                SpanFrom(start),
                isTypeOnly,
                namedImports.ToList(),
                null,
                null,
                sideEffectSpecifier,
                sideEffectAttributes,
                hasParseError: _diagnostics.ReportCount > diagnosticsBefore);
        }

        if (defaultImport is not null)
        {
            RecordTopLevelAwaitIdentifierIfBinding(defaultImport);
            Take(SyntaxKind.CommaToken);
        }

        if (Take(SyntaxKind.AsteriskToken))
        {
            Expect(SyntaxKind.AsKeyword, 1005, "'as' expected.");
            namespaceImport = ParseBindingIdentifier("namespace import name");
            RecordTopLevelAwaitIdentifierIfBinding(namespaceImport);
        }
        else if (Take(SyntaxKind.OpenBraceToken))
        {
            hasNamedImportsClause = true;
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var before = _current.Start;
                var specifierStart = _current.Start;
                var (specifierTypeOnly, imported, local) = ParseImportOrExportSpecifier(isImport: true);
                var bindingName = local as IdentifierNameSyntax ?? new IdentifierNameSyntax(_source, local.Span);
                namedImports.Add(new ImportSpecifierSyntax(_source, SpanFrom(specifierStart), specifierTypeOnly, imported, bindingName));
                if (!Take(SyntaxKind.CommaToken) && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == before)
                    {
                        NextToken();
                    }
                }
            }

            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        }

        var importClauseSpan = defaultImport is not null || namespaceImport is not null || hasNamedImportsClause || isTypeOnly || isDeferred
            ? new TextSpan(clauseStart, _lastEnd - clauseStart)
            : (TextSpan?)null;
        Expect(SyntaxKind.FromKeyword, 1005, "'from' expected.");
        var moduleSpecifier = ParseCurrentStringLiteralText("Module specifier expected.");
        var importAttributes = TryParseImportAttributes();
        ParseSemicolon();
        return new ImportDeclarationSyntax(
            _source,
            SpanFrom(start),
            isTypeOnly,
            namedImports.ToList(),
            defaultImport,
            namespaceImport,
            moduleSpecifier,
            importAttributes,
            isDeferred,
            importClauseSpan,
            hasNamedImportsClause,
            _diagnostics.ReportCount > diagnosticsBefore);
    }

    private ImportEqualsDeclarationSyntax ParseImportEqualsDeclaration(int start, SyntaxModifiers modifiers, bool isTypeOnly, IdentifierNameSyntax name)
    {
        Expect(SyntaxKind.EqualsToken, 1005, "'=' expected.");
        SyntaxNode moduleReference;
        if (At(SyntaxKind.RequireKeyword) && PeekKind(1) == SyntaxKind.OpenParenToken)
        {
            var referenceStart = _current.Start;
            NextToken();
            Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
            var expression = At(SyntaxKind.StringLiteral) ? ParseLiteralExpression(allowNull: false) : ParseAssignmentExpression();
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            moduleReference = new ExternalModuleReferenceSyntax(_source, SpanFrom(referenceStart), expression);
        }
        else
        {
            moduleReference = ParseEntityName("module reference");
        }

        ParseSemicolon();
        return new ImportEqualsDeclarationSyntax(_source, SpanFrom(start), modifiers, isTypeOnly, name, moduleReference);
    }

    private NamespaceExportDeclarationSyntax ParseNamespaceExportDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.AsKeyword, 1005, "'as' expected.");
        Expect(SyntaxKind.NamespaceKeyword, 1005, "'namespace' expected.");
        var name = ParseBindingIdentifier("namespace name");
        ParseSemicolon();
        return new NamespaceExportDeclarationSyntax(_source, SpanFrom(start), modifiers, name);
    }

    private ExportDeclarationSyntax ParseExportDeclaration(int start, SyntaxModifiers modifiers)
    {
        _ = modifiers;
        var diagnosticsBefore = _diagnostics.ReportCount;
        var isTypeOnly = Take(SyntaxKind.TypeKeyword);
        var namedExports = new SyntaxListBuilder<ExportSpecifierSyntax>();
        NameSyntax? namespaceExport = null;
        var isNamespaceReexport = Take(SyntaxKind.AsteriskToken);
        var hasNamedExportsClause = !isNamespaceReexport;
        if (isNamespaceReexport)
        {
            if (Take(SyntaxKind.AsKeyword))
            {
                namespaceExport = ParseModuleExportName("namespace export name");
            }
        }
        else
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var before = _current.Start;
                var specifierStart = _current.Start;
                var (specifierTypeOnly, local, exported) = ParseImportOrExportSpecifier(isImport: false);
                namedExports.Add(new ExportSpecifierSyntax(_source, SpanFrom(specifierStart), local, exported, specifierTypeOnly));
                if (!Take(SyntaxKind.CommaToken) && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == before)
                    {
                        NextToken();
                    }
                }
            }

            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        }

        string? moduleSpecifier = null;
        if (isNamespaceReexport)
        {
            var hasFrom = Take(SyntaxKind.FromKeyword);
            if (!hasFrom)
            {
                _diagnostics.ReportError(_source, _current.Span, 1005, "'from' expected.");
            }

            if (hasFrom || At(SyntaxKind.StringLiteral))
            {
                moduleSpecifier = ParseCurrentStringLiteralText("Module specifier expected.");
            }
        }
        else if (At(SyntaxKind.FromKeyword) ||
                 At(SyntaxKind.StringLiteral) && !_current.PrecedingLineBreak)
        {
            Expect(SyntaxKind.FromKeyword, 1005, "'from' expected.");
            moduleSpecifier = ParseCurrentStringLiteralText("Module specifier expected.");
        }

        var importAttributes = moduleSpecifier is null ? null : TryParseImportAttributes();
        ParseSemicolon();
        return new ExportDeclarationSyntax(
            _source,
            SpanFrom(start),
            isTypeOnly,
            namedExports.ToList(),
            moduleSpecifier,
            namespaceExport,
            importAttributes,
            _diagnostics.ReportCount > diagnosticsBefore,
            hasNamedExportsClause);
    }

    private (bool IsTypeOnly, NameSyntax PropertyName, NameSyntax Name) ParseImportOrExportSpecifier(bool isImport)
    {
        var firstTokenWasReserved = _current.Kind.IsReservedWord();
        var firstWasTypeKeyword = At(SyntaxKind.TypeKeyword);
        var first = ParseModuleExportName(isImport ? "imported name" : "export name");
        var isTypeOnly = false;
        NameSyntax? propertyName = null;
        var name = first;
        var canParseAsKeyword = true;
        if (firstWasTypeKeyword && first.Kind == SyntaxKind.Identifier)
        {
            if (At(SyntaxKind.AsKeyword))
            {
                var firstAs = ParseIdentifierName("import or export name");
                if (At(SyntaxKind.AsKeyword))
                {
                    var secondAs = ParseIdentifierName("import or export name");
                    if (CanParseModuleExportName())
                    {
                        isTypeOnly = true;
                        propertyName = firstAs;
                        name = isImport
                            ? ParseImportLocalName()
                            : ParseModuleExportName("export name");
                        canParseAsKeyword = false;
                    }
                    else
                    {
                        propertyName = first;
                        name = secondAs;
                        canParseAsKeyword = false;
                    }
                }
                else if (CanParseModuleExportName())
                {
                    propertyName = first;
                    canParseAsKeyword = false;
                    name = isImport
                        ? ParseImportLocalName()
                        : ParseModuleExportName("export name");
                }
                else
                {
                    isTypeOnly = true;
                    name = firstAs;
                }
            }
            else if (CanParseModuleExportName())
            {
                isTypeOnly = true;
                name = isImport
                    ? ParseImportLocalName()
                    : ParseModuleExportName("export name");
            }
        }

        if (canParseAsKeyword && At(SyntaxKind.AsKeyword))
        {
            propertyName = name;
            NextToken();
            name = isImport
                ? ParseImportLocalName()
                : ParseModuleExportName("export alias");
        }

        if (isImport && name is not IdentifierNameSyntax)
        {
            _diagnostics.ReportError(_source, name.Span, 1003, "Identifier expected.");
            name = new IdentifierNameSyntax(_source, name.Span);
        }
        else if (isImport &&
                 firstTokenWasReserved &&
                 propertyName is null &&
                 name is IdentifierNameSyntax &&
                 name.Span == first.Span)
        {
            _diagnostics.ReportError(_source, name.Span, 1003, "Identifier expected.");
        }

        if (isImport && name is IdentifierNameSyntax importedLocalName)
        {
            RecordTopLevelAwaitIdentifierIfBinding(importedLocalName);
        }

        return (isTypeOnly, propertyName ?? name, name);
    }

    private NameSyntax ParseImportLocalName()
    {
        var isReservedWord = _current.Kind.IsReservedWord();
        var span = _current.Span;
        var name = ParseModuleExportName("local import name");
        if (isReservedWord)
        {
            _diagnostics.ReportError(_source, span, 1003, "Identifier expected.");
        }

        return name;
    }

    private NameSyntax ParseModuleExportName(string expected)
    {
        if (At(SyntaxKind.StringLiteral))
        {
            var token = ConsumeToken();
            return new LiteralNameSyntax(_source, token.Span, SyntaxKind.StringLiteral);
        }

        if (_current.Kind == SyntaxKind.Identifier || _current.Kind.IsKeyword())
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        _ = expected;
        return MissingIdentifier("Identifier");
    }

    private bool CanParseModuleExportName() => At(SyntaxKind.StringLiteral) || _current.Kind == SyntaxKind.Identifier || _current.Kind.IsKeyword();

    private ImportAttributesSyntax? TryParseImportAttributes()
    {
        if (!At(SyntaxKind.WithKeyword) && !(At(SyntaxKind.AssertKeyword) && !_current.PrecedingLineBreak))
        {
            return null;
        }

        var start = _current.Start;
        var keyword = _current.Kind;
        NextToken();
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        var attributes = new SyntaxListBuilder<ImportAttributeSyntax>();
        while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var before = _current.Start;
            var attributeStart = _current.Start;
            var name = ParseModuleExportName("import attribute name");
            Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
            var value = At(SyntaxKind.StringLiteral) ? ParseLiteralExpression(allowNull: false) : ParseAssignmentExpression();
            attributes.Add(new ImportAttributeSyntax(_source, SpanFrom(attributeStart), name, value));
            if (!Take(SyntaxKind.CommaToken) && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                if (_current.Start == before)
                {
                    NextToken();
                }
            }
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new ImportAttributesSyntax(_source, SpanFrom(start), keyword, attributes.ToList());
    }

    private string ParseCurrentStringLiteralText(string? expected = null)
    {
        if (At(SyntaxKind.StringLiteral))
        {
            return _source.ToString(ConsumeToken().Span);
        }

        _ = expected;
        // Provenance: pinned typescript-go internal/parser/parser.go parseModuleSpecifier
        // parses an expression, so a missing specifier produces `Expression expected`.
        _diagnostics.ReportError(
            _source,
            _current.Span,
            1109,
            DiagnosticMessages.Format(1109));
        return string.Empty;
    }

    private TypeSyntax ParseType() => ParseTypeCore(allowConditional: true);

    private TypeSyntax ParseTypeCore(bool allowConditional)
    {
        // Provenance: internal/parser/parser.go parseType clears NodeFlagsTypeExcludesFlags
        // (YieldContext | AwaitContext) for the entire type grammar and restores them after.
        var previousAwaitContext = _awaitContext;
        var previousGenerator = _inGenerator;
        _awaitContext = false;
        _inGenerator = false;
        try
        {
            return ParseTypeCoreWorker(allowConditional);
        }
        finally
        {
            _awaitContext = previousAwaitContext;
            _inGenerator = previousGenerator;
        }
    }

    private TypeSyntax ParseTypeCoreWorker(bool allowConditional)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        if (IsStartOfFunctionType(out var isConstructor))
        {
            return ParseFunctionOrConstructorType(start, isConstructor);
        }

        var checkType = ParseUnionType();
        if (!allowConditional || _current.PrecedingLineBreak || !Take(SyntaxKind.ExtendsKeyword))
        {
            return checkType;
        }

        var extendsType = ParseTypeCore(allowConditional: false);
        Expect(SyntaxKind.QuestionToken, 1005, "'?' expected.");
        var trueType = ParseType();
        Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
        var falseType = ParseType();
        return new ConditionalTypeSyntax(_source, TextSpan.FromBounds(checkType.Span.Start, falseType.Span.End), checkType, extendsType, trueType, falseType);
    }

    private TypeSyntax ParseUnionType()
    {
        var start = _current.Start;
        var leading = Take(SyntaxKind.BarToken);
        var first = ParseIntersectionType();
        if (!At(SyntaxKind.BarToken))
        {
            return first;
        }

        var types = new SyntaxListBuilder<TypeSyntax>();
        types.Add(first);
        while (Take(SyntaxKind.BarToken))
        {
            types.Add(ParseIntersectionType());
        }

        return new UnionTypeSyntax(_source, TextSpan.FromBounds(leading ? start : first.Span.Start, types[types.Count - 1].Span.End), types.ToList());
    }

    private TypeSyntax ParseIntersectionType()
    {
        var start = _current.Start;
        var leading = Take(SyntaxKind.AmpersandToken);
        var first = ParseTypeOperator();
        if (!At(SyntaxKind.AmpersandToken))
        {
            return first;
        }

        var types = new SyntaxListBuilder<TypeSyntax>();
        types.Add(first);
        while (Take(SyntaxKind.AmpersandToken))
        {
            types.Add(ParseTypeOperator());
        }

        return new IntersectionTypeSyntax(_source, TextSpan.FromBounds(leading ? start : first.Span.Start, types[types.Count - 1].Span.End), types.ToList());
    }

    private bool IsStartOfFunctionType(out bool isConstructor)
    {
        isConstructor = false;
        if (At(SyntaxKind.NewKeyword))
        {
            isConstructor = true;
            var next = PeekKind(1);
            return (next is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken) && LooksLikeFunctionType(1);
        }

        if (At(SyntaxKind.AbstractKeyword) && PeekKind(1) == SyntaxKind.NewKeyword)
        {
            isConstructor = true;
            var next = PeekKind(2);
            return (next is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken) && LooksLikeFunctionType(2);
        }

        return At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken) ? LooksLikeFunctionType(0) : false;
    }

    private bool LooksLikeFunctionType(int offset)
    {
        var state = CaptureState();
        try
        {
            for (var i = 0; i < offset; i++)
            {
                NextToken();
            }

            if (At(SyntaxKind.LessThanToken))
            {
                var angleDepth = 0;
                while (!At(SyntaxKind.EndOfFileToken))
                {
                    if (At(SyntaxKind.LessThanToken))
                    {
                        angleDepth++;
                    }
                    else if (At(SyntaxKind.GreaterThanToken) || At(SyntaxKind.GreaterThanGreaterThanToken))
                    {
                        angleDepth--;
                        if (angleDepth == 0)
                        {
                            NextToken();
                            break;
                        }
                    }

                    NextToken();
                }

                if (angleDepth != 0 || !At(SyntaxKind.OpenParenToken))
                {
                    return false;
                }
            }

            return LooksLikeFunctionTypeParameters();
        }
        finally
        {
            RestoreState(state);
        }
    }

    // Mirrors internal/parser/parser.go nextIsUnambiguouslyStartOfFunctionType /
    // skipParameterStart. A balanced parenthesized group followed by `=>` is not
    // necessarily a function type: in `x is (A | B) => ...`, `(A | B)` is the
    // asserted parenthesized type and the `=>` belongs to the enclosing arrow.
    private bool LooksLikeFunctionTypeParameters()
    {
        if (!At(SyntaxKind.OpenParenToken))
        {
            return false;
        }

        NextToken();
        if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.DotDotDotToken))
        {
            return true;
        }

        // Consume parameter modifiers only when another parameter-start token follows,
        // so contextual keyword parameter names such as `(readonly: T) => ...` stay
        // parameter names rather than being treated as modifiers.
        while (IsModifierKind(_current.Kind))
        {
            var next = PeekToken(1);
            if (next.PrecedingLineBreak ||
                !(next.Kind is SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken or
                    SyntaxKind.DotDotDotToken or SyntaxKind.ThisKeyword) &&
                !IsIdentifierToken(next.Kind))
            {
                break;
            }

            NextToken();
        }

        Take(SyntaxKind.DotDotDotToken);
        if (IsIdentifier(_current.Kind) || At(SyntaxKind.ThisKeyword))
        {
            NextToken();
        }
        else if (At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenBraceToken))
        {
            var reportsBefore = _diagnostics.ReportCount;
            var pendingAwaitCount = _pendingReservedWordDiagnostics?.Count ?? 0;
            try
            {
                if (At(SyntaxKind.OpenBraceToken))
                {
                    _ = ParseObjectBindingPattern();
                }
                else
                {
                    _ = ParseArrayBindingPattern();
                }
            }
            finally
            {
                if (_pendingReservedWordDiagnostics is { } pending && pending.Count > pendingAwaitCount)
                {
                    pending.RemoveRange(pendingAwaitCount, pending.Count - pendingAwaitCount);
                }
            }

            if (_diagnostics.ReportCount != reportsBefore)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (At(SyntaxKind.ColonToken) || At(SyntaxKind.CommaToken) ||
            At(SyntaxKind.QuestionToken) || At(SyntaxKind.EqualsToken))
        {
            return true;
        }

        if (At(SyntaxKind.CloseParenToken))
        {
            NextToken();
            return At(SyntaxKind.EqualsGreaterThanToken);
        }

        return false;
    }

    private FunctionTypeSyntax ParseFunctionOrConstructorType(int start, bool isConstructor)
    {
        var isAbstract = false;
        if (isConstructor)
        {
            isAbstract = Take(SyntaxKind.AbstractKeyword);
            Expect(SyntaxKind.NewKeyword, 1005, "'new' expected.");
        }

        var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
        var parameters = ParseParameters();
        Expect(SyntaxKind.EqualsGreaterThanToken, 1005, "'=>' expected.");
        var returnType = ParseReturnType();
        return new FunctionTypeSyntax(
            _source,
            SpanFrom(start),
            typeParameters,
            parameters,
            returnType,
            isConstructor,
            isAbstract);
    }

    private TypeSyntax ParseTypeOperator()
    {
        List<(int Start, SyntaxKind Kind)>? operators = null;
        while (At(SyntaxKind.KeyOfKeyword) || At(SyntaxKind.UniqueKeyword) || At(SyntaxKind.ReadonlyKeyword))
        {
            (operators ??= []).Add((_current.Start, _current.Kind));
            NextToken();
        }

        var inferStart = _current.Start;
        if (Take(SyntaxKind.InferKeyword))
        {
            var name = ParseBindingIdentifier("inferred type name");
            TypeSyntax? constraint = null;
            if (Take(SyntaxKind.ExtendsKeyword))
            {
                constraint = ParseTypeCore(allowConditional: false);
            }

            TypeSyntax inferred = new InferTypeSyntax(_source, SpanFrom(inferStart), name, constraint);
            return WrapTypeOperators(operators, inferred);
        }

        return WrapTypeOperators(operators, ParsePostfixType());
    }

    private TypeSyntax WrapTypeOperators(List<(int Start, SyntaxKind Kind)>? operators, TypeSyntax type)
    {
        if (operators is null)
        {
            return type;
        }

        for (var index = operators.Count - 1; index >= 0; index--)
        {
            var (start, kind) = operators[index];
            type = kind == SyntaxKind.KeyOfKeyword
                ? new KeyOfTypeSyntax(_source, TextSpan.FromBounds(start, type.Span.End), type)
                : new TypeOperatorSyntax(_source, TextSpan.FromBounds(start, type.Span.End), kind, type);
        }

        return type;
    }

    private TypeSyntax ParsePostfixType()
    {
        var type = ParsePrimaryType();
        while (!_current.PrecedingLineBreak && At(SyntaxKind.OpenBracketToken))
        {
            NextToken();
            if (Take(SyntaxKind.CloseBracketToken))
            {
                type = new ArrayTypeSyntax(_source, TextSpan.FromBounds(type.Span.Start, _lastEnd), type);
            }
            else
            {
                var index = ParseType();
                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                type = new IndexedAccessTypeSyntax(_source, TextSpan.FromBounds(type.Span.Start, _lastEnd), type, index);
            }
        }

        return type;
    }

    private TypeSyntax ParsePrimaryType()
    {
        var start = _current.Start;
        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseObjectOrMappedType();
        }

        if (_current.Kind is SyntaxKind.AnyKeyword or SyntaxKind.UnknownKeyword or SyntaxKind.NumberKeyword or SyntaxKind.StringKeyword or
            SyntaxKind.BooleanKeyword or SyntaxKind.UndefinedKeyword or SyntaxKind.NeverKeyword or
            SyntaxKind.ObjectKeyword or SyntaxKind.BigIntKeyword or SyntaxKind.SymbolKeyword)
        {
            if (PeekKind(1) == SyntaxKind.DotToken)
            {
                // Provenance: internal/parser/parser.go parseNonArrayType rewinds a
                // primitive keyword followed by '.' and parses a dotted type reference.
                var dottedName = ParseEntityName("type name");
                var dottedArguments = !_current.PrecedingLineBreak && At(SyntaxKind.LessThanToken)
                    ? ParseTypeArguments()
                    : [];
                return new TypeReferenceSyntax(_source, SpanFrom(start), dottedName, dottedArguments);
            }

            var keyword = _current.Kind;
            var token = ConsumeToken();
            return new KeywordTypeSyntax(_source, token.Span, keyword);
        }

        if (_current.Kind is SyntaxKind.VoidKeyword or SyntaxKind.NullKeyword)
        {
            var token = ConsumeToken();
            return new KeywordTypeSyntax(_source, token.Span, token.Kind);
        }

        if (At(SyntaxKind.MinusToken) && PeekKind(1) is SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral)
        {
            NextToken();
            var operand = ParseLiteralExpression(allowNull: false);
            var literal = new LiteralExpressionSyntax(_source, SpanFrom(start), operand.Kind);
            return new LiteralTypeSyntax(_source, SpanFrom(start), literal);
        }

        if (At(SyntaxKind.StringLiteral) || At(SyntaxKind.NumericLiteral) || At(SyntaxKind.BigIntLiteral) ||
            At(SyntaxKind.TrueKeyword) || At(SyntaxKind.FalseKeyword) || At(SyntaxKind.NoSubstitutionTemplateLiteral))
        {
            var literal = ParseLiteralExpression(allowNull: true);
            return new LiteralTypeSyntax(_source, literal.Span, literal);
        }

        if (At(SyntaxKind.TemplateHead))
        {
            return ParseTemplateLiteralType(start);
        }

        if (At(SyntaxKind.ThisKeyword))
        {
            var token = ConsumeToken();
            return new ThisTypeSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.TypeOfKeyword))
        {
            if (PeekKind(1) == SyntaxKind.ImportKeyword)
            {
                return ParseImportType(start, isTypeOf: true);
            }

            NextToken();
            var name = ParseEntityName("entity name", allowPrivateName: true);
            var queryTypeArguments = !_current.PrecedingLineBreak && At(SyntaxKind.LessThanToken) ? ParseTypeArguments() : [];
            return new TypeQuerySyntax(_source, SpanFrom(start), name, queryTypeArguments);
        }

        if (At(SyntaxKind.ImportKeyword))
        {
            return ParseImportType(start);
        }

        if (At(SyntaxKind.OpenBracketToken))
        {
            NextToken();
            var elements = new SyntaxListBuilder<TypeSyntax>();
            while (!At(SyntaxKind.CloseBracketToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var elementStart = _current.Start;
                var rest = Take(SyntaxKind.DotDotDotToken);
                TypeSyntax element;
                if ((IsIdentifierToken(_current.Kind) || _current.Kind.IsKeyword()) &&
                    (PeekKind(1) == SyntaxKind.ColonToken || PeekKind(1) == SyntaxKind.QuestionToken && PeekKind(2) == SyntaxKind.ColonToken))
                {
                    var tupleName = ParseIdentifierName("tuple member name");
                    var optional = Take(SyntaxKind.QuestionToken);
                    Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
                    var tupleType = ParseType();
                    element = new NamedTupleMemberSyntax(_source, SpanFrom(elementStart), rest, tupleName, optional, tupleType);
                }
                else
                {
                    element = ParseType();
                    if (Take(SyntaxKind.QuestionToken))
                    {
                        element = new OptionalTypeSyntax(_source, SpanFrom(elementStart), element);
                    }

                    if (rest)
                    {
                        element = new RestTypeSyntax(_source, SpanFrom(elementStart), element);
                    }
                }

                elements.Add(element);
                if (!Take(SyntaxKind.CommaToken))
                {
                    if (At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.EndOfFileToken))
                    {
                        break;
                    }

                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == elementStart)
                    {
                        NextToken();
                    }
                }
            }

            Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
            return new TupleTypeSyntax(_source, SpanFrom(start), elements.ToList());
        }

        if (At(SyntaxKind.OpenParenToken))
        {
            NextToken();
            var inner = ParseType();
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            return new ParenthesizedTypeSyntax(_source, SpanFrom(start), inner);
        }

        if (At(SyntaxKind.Identifier) || _current.Kind.IsKeyword())
        {
            var name = ParseEntityName("type name");
            var typeArguments = !_current.PrecedingLineBreak && At(SyntaxKind.LessThanToken)
                ? ParseTypeArguments()
                : [];
            return new TypeReferenceSyntax(_source, SpanFrom(start), name, typeArguments);
        }

        var missingSpan = At(SyntaxKind.EndOfFileToken)
            ? new TextSpan(_current.FullStart, 0)
            : _current.Span;
        _diagnostics.ReportError(_source, missingSpan, 1110, DiagnosticMessages.Format(1110));
        var missing = new Token(
            SyntaxKind.Identifier,
            missingSpan.Start,
            missingSpan.Start,
            missingSpan.Start,
            false);
        return new KeywordTypeSyntax(_source, missing.Span, SyntaxKind.AnyKeyword);
    }

    private IReadOnlyList<TypeSyntax> ParseTypeArguments()
    {
        var result = new SyntaxListBuilder<TypeSyntax>();
        if (!Take(SyntaxKind.LessThanToken))
        {
            return result.ToList();
        }

        while (!At(SyntaxKind.GreaterThanToken) && !At(SyntaxKind.GreaterThanGreaterThanToken) && !At(SyntaxKind.EndOfFileToken))
        {
            if (At(SyntaxKind.SemicolonToken) ||
                At(SyntaxKind.CloseParenToken) ||
                At(SyntaxKind.CloseBraceToken) ||
                At(SyntaxKind.CloseBracketToken))
            {
                break;
            }

            result.Add(ParseType());
            // Provenance: pinned typescript-go internal/parser/parser.go
            // isListTerminator(PCTypeArguments) treats every non-comma token as a list
            // terminator; parseBracketedList then reports a single `>` expected error.
            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        ExpectGreaterThan();
        return result.ToList();
    }

    private NameSyntax ParseEntityName(string expected, bool allowPrivateName = false)
    {
        _ = expected;
        var start = _current.Start;
        NameSyntax left = ParseIdentifierName("Identifier");
        while (Take(SyntaxKind.DotToken))
        {
            var right = allowPrivateName && At(SyntaxKind.PrivateIdentifier)
                ? ParsePrivateIdentifierName()
                : ParseIdentifierName("Identifier");
            left = new QualifiedNameSyntax(_source, SpanFrom(start), left, right);
        }

        return left;
    }

    private TypeSyntax ParseReturnType()
    {
        var start = _current.Start;
        if (At(SyntaxKind.AssertsKeyword))
        {
            // Provenance: pinned typescript-go internal/parser/parser.go parseType and
            // nextTokenIsIdentifierOrKeywordOnSameLine. A contextual `asserts` return type
            // is an assertion predicate only when followed by an identifier/keyword on the
            // same line; otherwise it is an ordinary type reference (and may be an alias).
            var following = PeekToken(1);
            if (!following.PrecedingLineBreak &&
                (following.Kind == SyntaxKind.Identifier || following.Kind.IsKeyword()))
            {
                NextToken();
                var parameterName = At(SyntaxKind.ThisKeyword)
                    ? new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: true)
                    : ParseBindingIdentifier("type predicate parameter");
                TypeSyntax? assertedType = null;
                if (Take(SyntaxKind.IsKeyword))
                {
                    assertedType = ParseType();
                }

                return new TypePredicateSyntax(_source, SpanFrom(start), true, parameterName, assertedType);
            }
        }

        if ((At(SyntaxKind.ThisKeyword) || IsIdentifierToken(_current.Kind)) && PeekKind(1) == SyntaxKind.IsKeyword)
        {
            var parameterName = At(SyntaxKind.ThisKeyword)
                ? new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: true)
                : ParseBindingIdentifier("type predicate parameter");
            NextToken();
            var predicateType = ParseType();
            return new TypePredicateSyntax(_source, SpanFrom(start), false, parameterName, predicateType);
        }

        return ParseType();
    }

    private ImportTypeSyntax ParseImportType(int start, bool isTypeOf = false)
    {
        if (isTypeOf)
        {
            Expect(SyntaxKind.TypeOfKeyword, 1005, "'typeof' expected.");
        }

        Expect(SyntaxKind.ImportKeyword, 1005, "'import' expected.");
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var argument = ParseType();
        TypeSyntax? attributes = null;
        if (Take(SyntaxKind.CommaToken) && !At(SyntaxKind.CloseParenToken))
        {
            attributes = ParseType();
            Take(SyntaxKind.CommaToken);
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        NameSyntax? qualifier = null;
        if (Take(SyntaxKind.DotToken))
        {
            qualifier = ParseEntityName("import type qualifier");
        }

        var typeArguments = ParseTypeArguments();
        var importType = new ImportTypeSyntax(_source, SpanFrom(start), argument, attributes, qualifier, typeArguments, isTypeOf);
        (_importTypes ??= new List<ImportTypeSyntax>(4)).Add(importType);
        return importType;
    }

    private TemplateLiteralTypeSyntax ParseTemplateLiteralType(int start)
    {
        if (_current.ContainsInvalidEscape)
        {
            ReScanTemplateToken(isTaggedTemplate: false);
        }

        var head = CreateTemplateLiteralToken(ConsumeToken());
        var spans = new SyntaxListBuilder<TemplateLiteralTypeSpanSyntax>();
        while (true)
        {
            var type = ParseType();
            if (!At(SyntaxKind.CloseBraceToken))
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "'}' expected.");
                var missingTail = new TemplateLiteralTokenSyntax(_source, new TextSpan(_current.Start, 0), SyntaxKind.TemplateTail);
                spans.Add(new TemplateLiteralTypeSpanSyntax(_source, SpanFrom(type.Span.Start), type, missingTail));
                break;
            }

            ReScanTemplateToken(isTaggedTemplate: false);
            var literal = CreateTemplateLiteralToken(ConsumeToken());
            spans.Add(new TemplateLiteralTypeSpanSyntax(_source, TextSpan.FromBounds(type.Span.Start, literal.Span.End), type, literal));
            if (literal.Kind == SyntaxKind.TemplateTail)
            {
                break;
            }
        }

        return new TemplateLiteralTypeSyntax(_source, SpanFrom(start), head, spans.ToList());
    }

    private TemplateLiteralTokenSyntax CreateTemplateLiteralToken(Token token) =>
        new(_source, token.Span, token.Kind);

    private TypeSyntax ParseObjectOrMappedType()
    {
        var start = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        // Mirrors nextIsStartOfMappedType: contextual type keywords are identifiers here.
        if (At(SyntaxKind.OpenBracketToken) && IsIdentifier(PeekKind(1)) && PeekKind(2) == SyntaxKind.InKeyword ||
            At(SyntaxKind.ReadonlyKeyword) && PeekKind(1) == SyntaxKind.OpenBracketToken && IsIdentifier(PeekKind(2)) && PeekKind(3) == SyntaxKind.InKeyword ||
            At(SyntaxKind.PlusToken) && PeekKind(1) == SyntaxKind.ReadonlyKeyword && PeekKind(2) == SyntaxKind.OpenBracketToken && IsIdentifier(PeekKind(3)) && PeekKind(4) == SyntaxKind.InKeyword ||
            At(SyntaxKind.MinusToken) && PeekKind(1) == SyntaxKind.ReadonlyKeyword && PeekKind(2) == SyntaxKind.OpenBracketToken && IsIdentifier(PeekKind(3)) && PeekKind(4) == SyntaxKind.InKeyword)
        {
            return ParseMappedType(start);
        }

        var members = ParseTypeMembersAfterOpenBrace();
        return new ObjectTypeSyntax(_source, SpanFrom(start), members);
    }

    private MappedTypeSyntax ParseMappedType(int start)
    {
        var modifiers = SyntaxModifiers.None;
        SyntaxKind? readonlyModifierToken = null;
        if (At(SyntaxKind.ReadonlyKeyword))
        {
            modifiers |= SyntaxModifiers.Readonly;
            readonlyModifierToken = _current.Kind;
            NextToken();
        }
        else if (At(SyntaxKind.PlusToken) || At(SyntaxKind.MinusToken))
        {
            readonlyModifierToken = _current.Kind;
            NextToken();
            Expect(SyntaxKind.ReadonlyKeyword, 1005, "'readonly' expected.");
            modifiers |= SyntaxModifiers.Readonly;
        }

        Expect(SyntaxKind.OpenBracketToken, 1005, "'[' expected.");
        var parameterName = ParseIdentifierName("mapped type parameter");
        Expect(SyntaxKind.InKeyword, 1005, "'in' expected.");
        var constraint = ParseType();
        TypeSyntax? nameType = null;
        if (Take(SyntaxKind.AsKeyword))
        {
            nameType = ParseType();
        }

        Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
        SyntaxKind? questionToken = null;
        SyntaxKind? questionModifierToken = null;
        if (At(SyntaxKind.PlusToken) || At(SyntaxKind.MinusToken))
        {
            questionModifierToken = _current.Kind;
            NextToken();
        }

        if (At(SyntaxKind.QuestionToken))
        {
            questionToken = _current.Kind;
            questionModifierToken ??= _current.Kind;
            NextToken();
        }

        TypeSyntax? valueType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            valueType = ParseType();
        }

        MatchSemicolonOrComma();
        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new MappedTypeSyntax(
            _source,
            SpanFrom(start),
            modifiers,
            parameterName,
            constraint,
            nameType,
            questionToken,
            valueType,
            readonlyModifierToken,
            questionModifierToken);
    }

    private IReadOnlyList<TypeElementSyntax> ParseTypeMembers(SyntaxKind openToken, SyntaxKind closeToken)
    {
        Expect(openToken, 1005, $"'{(openToken == SyntaxKind.OpenBraceToken ? "{" : openToken.GetText())}' expected.");
        return ParseTypeMembersAfterOpenBrace(closeToken);
    }

    private IReadOnlyList<TypeElementSyntax> ParseTypeMembersAfterOpenBrace(SyntaxKind closeToken = SyntaxKind.CloseBraceToken)
    {
        var members = new SyntaxListBuilder<TypeElementSyntax>();
        var previousParsingContexts = PushParsingContext(ParsingContext.TypeMembers);
        try
        {
        while (!At(closeToken) && !At(SyntaxKind.EndOfFileToken))
        {
            if (At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CommaToken))
            {
                NextToken();
                continue;
            }

            if (!LooksLikeTypeMemberStart())
            {
                // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
                // internal/parser/parser.go scanTypeMemberStart and
                // abortParsingListOrMoveToNextToken(PCTypeMembers). Stop at a token that can
                // resume an enclosing statement list so function/interface recovery sees it.
                _diagnostics.ReportError(_source, _current.Span, 1131, DiagnosticMessages.Format(1131));
                if (IsStartOfStatement())
                {
                    break;
                }

                var skipped = _current.Start;
                NextToken();
                if (_current.Start == skipped && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }

                continue;
            }

            var start = _current.Start;
            var parsedModifiers = ParseClassMemberModifiers(out var modifierNodes);
            var modifiers = parsedModifiers.Modifiers;
            var decorators = parsedModifiers.Decorators;
            var startsWithIdentifier = At(SyntaxKind.Identifier);
            if (!startsWithIdentifier && At(SyntaxKind.OpenBracketToken) && LooksLikeIndexSignature())
            {
                NextToken();
                var parameterName = ParseBindingIdentifier("index signature parameter");
                Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
                var keyType = ParseType();
                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                var valueType = ParseIndexSignatureValueType();
                ConsumeTypeMemberTerminator(closeToken);
                ValidateMemberModifiers(
                    SyntaxKind.IndexSignature,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.TypeMember,
                    isPrivateIdentifierMember: false,
                    isAbstractClass: false);
                members.Add(WithDecorators(new IndexSignatureSyntax(_source, SpanFrom(start), modifiers, parameterName, keyType, valueType), decorators));
                EnsureTypeMemberProgress(start);
                continue;
            }

            if (!startsWithIdentifier && At(SyntaxKind.NewKeyword) && PeekKind(1) is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken)
            {
                NextToken();
                var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
                var parameters = ParseParameters();
                TypeSyntax? returnType = null;
                if (Take(SyntaxKind.ColonToken))
                {
                    returnType = ParseReturnType();
                }

                ConsumeTypeMemberTerminator(closeToken);
                ValidateMemberModifiers(
                    SyntaxKind.ConstructSignature,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.TypeMember,
                    isPrivateIdentifierMember: false,
                    isAbstractClass: false);
                members.Add(WithDecorators(new ConstructSignatureSyntax(_source, SpanFrom(start), modifiers, typeParameters, parameters, returnType), decorators));
                EnsureTypeMemberProgress(start);
                continue;
            }

            if (!startsWithIdentifier && (At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken)))
            {
                // Provenance: pinned parser parseTypeMember/parseDelimitedList(PCTypeParameters)
                // reports TS1139 at the first token of an invalid type-parameter list and
                // aborts the member. A unary token before the closing brace is then seen as
                // expression recovery, producing TS1109 at that brace.
                if (At(SyntaxKind.LessThanToken) &&
                    !IsTypeParameterListStart(PeekKind(1)) &&
                    PeekKind(2) == closeToken)
                {
                    var invalidToken = PeekToken(1);
                    _diagnostics.ReportError(_source, invalidToken.Span, 1139, DiagnosticMessages.Format(1139));
                    NextToken();
                    NextToken();
                    _diagnostics.ReportError(_source, _current.Span, 1109, DiagnosticMessages.Format(1109));
                    break;
                }

                var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
                var parameters = ParseParameters();
                TypeSyntax? returnType = null;
                if (Take(SyntaxKind.ColonToken))
                {
                    returnType = ParseReturnType();
                }

                ConsumeTypeMemberTerminator(closeToken);
                ValidateMemberModifiers(
                    SyntaxKind.CallSignature,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.TypeMember,
                    isPrivateIdentifierMember: false,
                    isAbstractClass: false);
                members.Add(WithDecorators(new CallSignatureSyntax(_source, SpanFrom(start), modifiers, typeParameters, parameters, returnType), decorators));
                EnsureTypeMemberProgress(start);
                continue;
            }

            if (!startsWithIdentifier && (At(SyntaxKind.GetKeyword) || At(SyntaxKind.SetKeyword)) && LooksLikeAccessorDeclaration())
            {
                var accessorKind = _current.Kind == SyntaxKind.GetKeyword ? AccessorKind.Get : AccessorKind.Set;
                NextToken();
                var accessorName = ParsePropertyName();
                var parameters = ParseParameters();
                TypeSyntax? returnType = null;
                if (Take(SyntaxKind.ColonToken))
                {
                    returnType = ParseReturnType();
                }

                ConsumeTypeMemberTerminator(closeToken);
                ValidateMemberModifiers(
                    SyntaxKind.MethodSignature,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.TypeMember,
                    IsPrivateIdentifierName(accessorName),
                    isAbstractClass: false);
                members.Add(WithDecorators(new MethodSignatureSyntax(_source, SpanFrom(start), modifiers, accessorName, false, accessorKind, [], parameters, returnType), decorators));
                EnsureTypeMemberProgress(start);
                continue;
            }

            var isGenerator = !startsWithIdentifier && Take(SyntaxKind.AsteriskToken);
            var name = ParsePropertyName();
            var optional = Take(SyntaxKind.QuestionToken);
            if (isGenerator || At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken))
            {
                var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
                var parameters = ParseParameters();
                TypeSyntax? returnType = null;
                if (Take(SyntaxKind.ColonToken))
                {
                    returnType = ParseReturnType();
                }

                ConsumeTypeMemberTerminator(closeToken);
                ValidateMemberModifiers(
                    SyntaxKind.MethodSignature,
                    parsedModifiers,
                    in modifierNodes,
                    ModifierParentKind.TypeMember,
                    IsPrivateIdentifierName(name),
                    isAbstractClass: false);
                members.Add(WithDecorators(new MethodSignatureSyntax(_source, SpanFrom(start), modifiers, name, optional, AccessorKind.None, typeParameters, parameters, returnType), decorators));
                EnsureTypeMemberProgress(start);
                continue;
            }

            TypeSyntax? type = null;
            if (Take(SyntaxKind.ColonToken))
            {
                type = ParseType();
            }

            ExpressionSyntax? initializer = null;
            if (Take(SyntaxKind.EqualsToken))
            {
                initializer = ParseAssignmentExpression();
            }

            ConsumeTypeMemberTerminator(closeToken);
            ValidateMemberModifiers(
                SyntaxKind.PropertySignature,
                parsedModifiers,
                in modifierNodes,
                ModifierParentKind.TypeMember,
                IsPrivateIdentifierName(name),
                isAbstractClass: false);
            members.Add(WithDecorators(new PropertySignatureSyntax(_source, SpanFrom(start), modifiers, name, optional, type, initializer), decorators));
            EnsureTypeMemberProgress(start);
        }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(closeToken, 1005, closeToken == SyntaxKind.CloseBraceToken ? "'}' expected." : "Unterminated type declaration.");
        return members.ToList();
    }

    private bool LooksLikeTypeMemberStart()
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/parser/parser.go scanTypeMemberStart.
        if (At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken) ||
            At(SyntaxKind.GetKeyword) || At(SyntaxKind.SetKeyword))
        {
            return true;
        }

        if (!IsModifierKind(_current.Kind))
        {
            if (!IsLiteralPropertyName(_current.Kind))
            {
                return false;
            }

            // A member name followed immediately by an unambiguous continuation does not need
            // speculative scanning. The real member parse consumes that continuation token once;
            // spaced/commented forms fall through to the buffered lookahead below.
            var end = _current.End;
            var bytes = _source.Bytes;
            if ((uint)end >= (uint)bytes.Length)
            {
                return true;
            }

            if (bytes[end] is (byte)':' or (byte)'(' or (byte)',' or (byte)';' or (byte)'}' or (byte)'\r' or (byte)'\n')
            {
                return true;
            }

            var next = PeekToken(1);
            return next.Kind is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken or
                    SyntaxKind.QuestionToken or SyntaxKind.ColonToken or SyntaxKind.CommaToken or
                    SyntaxKind.SemicolonToken or SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken ||
                next.PrecedingLineBreak;
        }

        var state = CaptureState();
        try
        {
            var idToken = false;
            while (IsModifierKind(_current.Kind))
            {
                idToken = true;
                NextToken();
            }

            if (At(SyntaxKind.OpenBracketToken))
            {
                return true;
            }

            if (IsLiteralPropertyName(_current.Kind))
            {
                idToken = true;
                NextToken();
            }

            return idToken &&
                (_current.Kind is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken or
                    SyntaxKind.QuestionToken or SyntaxKind.ColonToken or SyntaxKind.CommaToken ||
                 CanParseSemicolon());
        }
        finally
        {
            RestoreState(state);
        }
    }

    private void ConsumeTypeMemberTerminator(SyntaxKind closeToken)
    {
        if (At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CommaToken))
        {
            NextToken();
            return;
        }

        if (At(closeToken) || At(SyntaxKind.EndOfFileToken) || _current.PrecedingLineBreak)
        {
            return;
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "';' expected.");
    }

    private void EnsureTypeMemberProgress(int start)
    {
        if (_current.Start == start && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.CloseParenToken) && !At(SyntaxKind.EndOfFileToken))
        {
            NextToken();
        }
    }

    private TypeSyntax ParseIndexSignatureValueType()
    {
        if (Take(SyntaxKind.ColonToken))
        {
            return ParseType();
        }

        // Missing value annotations are diagnosed semantically (TS1021) only when
        // the index key type itself is valid; TS suppresses that error when TS1268/1337
        // already reports an invalid key type.
        return new KeywordTypeSyntax(_source, new TextSpan(_current.Start, 0), SyntaxKind.AnyKeyword);
    }

    private NameSyntax ParsePropertyName()
    {
        if (_current.Kind == SyntaxKind.Identifier)
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierNameSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.OpenBracketToken))
        {
            var start = _current.Start;
            NextToken();
            var expression = ParseExpressionAllowIn();
            Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
            return new ComputedPropertyNameSyntax(_source, SpanFrom(start), expression);
        }

        if (At(SyntaxKind.StringLiteral) || At(SyntaxKind.NumericLiteral) || At(SyntaxKind.BigIntLiteral) || At(SyntaxKind.PrivateIdentifier))
        {
            var kind = _current.Kind;
            var token = ConsumeToken();
            return new LiteralNameSyntax(_source, token.Span, kind);
        }

        if (_current.Kind.IsKeyword())
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierNameSyntax(_source, token.Span, isKeyword: true);
        }

        return MissingIdentifier("Identifier");
    }

    private ExpressionSyntax ParseExpression()
    {
        var expression = ParseAssignmentExpression();
        while (Take(SyntaxKind.CommaToken))
        {
            var right = ParseAssignmentExpression();
            expression = new BinaryExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, right.Span.End), expression, SyntaxKind.CommaToken, right);
        }

        return expression;
    }

    private ExpressionSyntax ParseExpressionAllowIn()
    {
        var previousDisallowIn = _disallowIn;
        _disallowIn = false;
        try
        {
            return ParseExpression();
        }
        finally
        {
            _disallowIn = previousDisallowIn;
        }
    }

    private ExpressionSyntax ParseAssignmentExpression()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var arrow = TryParseArrowFunction();
        if (arrow is not null)
        {
            return arrow;
        }

        var left = ParseConditionalExpression();
        if (At(SyntaxKind.GreaterThanToken))
        {
            ReScanGreaterThanToken();
        }

        if (!IsAssignmentOperator(_current.Kind))
        {
            return left;
        }

        var operatorToken = _current.Kind;
        NextToken();
        var right = ParseAssignmentExpression();
        return new AssignmentExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, right.Span.End), left, operatorToken, right);
    }

    private ArrowFunctionSyntax? TryParseArrowFunction()
    {
        var start = _current.Start;
        if (IsIdentifier(_current.Kind) && PeekKind(1) == SyntaxKind.EqualsGreaterThanToken)
        {
            var singleArrow = PeekToken(1);
            if (singleArrow.PrecedingLineBreak)
            {
                _diagnostics.ReportError(_source, singleArrow.Span, 1200, DiagnosticMessages.Format(1200));
            }

            var parameter = new ParameterSyntax(_source, _current.Span, SyntaxModifiers.None, false, ParseBindingIdentifier("parameter", recordReservedAwait: true), false, null, null);
            NextToken();
            return ParseArrowBody(start, SyntaxModifiers.None, [parameter]);
        }

        if (At(SyntaxKind.AsyncKeyword))
        {
            if (IsIdentifier(PeekKind(1)) && PeekKind(2) == SyntaxKind.EqualsGreaterThanToken)
            {
                var asyncArrow = PeekToken(2);
                if (asyncArrow.PrecedingLineBreak)
                {
                    _diagnostics.ReportError(_source, asyncArrow.Span, 1200, DiagnosticMessages.Format(1200));
                }

                NextToken();
                var parameter = new ParameterSyntax(_source, _current.Span, SyntaxModifiers.None, false, ParseBindingIdentifier("parameter", recordReservedAwait: true), false, null, null);
                NextToken();
                return ParseArrowBody(start, SyntaxModifiers.Async, [parameter]);
            }

            if (PeekKind(1) == SyntaxKind.OpenParenToken)
            {
                var state = CaptureState();
                bool looksLikeArrow;
                try
                {
                    NextToken();
                    looksLikeArrow = LooksLikeArrowFunction();
                }
                finally
                {
                    RestoreState(state);
                }

                if (looksLikeArrow)
                {
                    NextToken();
                    var asyncParameters = ParseParameters(isGenerator: false, isAsync: true);
                    TypeSyntax? asyncReturnType = null;
                    if (Take(SyntaxKind.ColonToken))
                    {
                        asyncReturnType = ParseReturnType();
                    }

                    ExpectArrowToken();
                    return ParseArrowBody(start, SyntaxModifiers.Async, asyncParameters, asyncReturnType);
                }
            }

            if (PeekKind(1) == SyntaxKind.LessThanToken)
            {
                var state = CaptureState();
                bool looksLikeGenericArrow;
                try
                {
                    NextToken();
                    looksLikeGenericArrow = LooksLikeGenericArrowFunction();
                }
                finally
                {
                    RestoreState(state);
                }

                if (looksLikeGenericArrow)
                {
                    NextToken();
                    var asyncTypeParameters = ParseTypeParameters(
                        TypeParameterOwnerKind.ConstOnly,
                        out var asyncTypeParameterTrailingComma);
                    var asyncParameters = ParseParameters(isGenerator: false, isAsync: true);
                    TypeSyntax? asyncReturnType = null;
                    if (Take(SyntaxKind.ColonToken))
                    {
                        asyncReturnType = ParseReturnType();
                    }

                    ExpectArrowToken();
                    return ParseArrowBody(
                        start,
                        SyntaxModifiers.Async,
                        asyncParameters,
                        asyncReturnType,
                        asyncTypeParameters,
                        asyncTypeParameterTrailingComma);
                }
            }
        }

        if (At(SyntaxKind.LessThanToken) && LooksLikeGenericArrowFunction())
        {
            var typeParameters = ParseTypeParameters(
                TypeParameterOwnerKind.ConstOnly,
                out var typeParameterTrailingComma);
            var genericParameters = ParseParameters();
            TypeSyntax? genericReturnType = null;
            if (Take(SyntaxKind.ColonToken))
            {
                genericReturnType = ParseReturnType();
            }

            ExpectArrowToken();
            return ParseArrowBody(
                start,
                SyntaxModifiers.None,
                genericParameters,
                genericReturnType,
                typeParameters,
                typeParameterTrailingComma);
        }

        if (!At(SyntaxKind.OpenParenToken))
        {
            return null;
        }

        if (!LooksLikeArrowFunction())
        {
            return null;
        }

        var parameters = ParseParameters();
        TypeSyntax? returnType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            returnType = ParseReturnType();
        }

        ExpectArrowToken();
        return ParseArrowBody(start, SyntaxModifiers.None, parameters, returnType);
    }

    private void ExpectArrowToken()
    {
        if (At(SyntaxKind.EqualsGreaterThanToken) && _current.PrecedingLineBreak)
        {
            _diagnostics.ReportError(_source, _current.Span, 1200, DiagnosticMessages.Format(1200));
        }

        Expect(SyntaxKind.EqualsGreaterThanToken, 1005, "'=>' expected.");
    }

    private bool LooksLikeGenericArrowFunction()
    {
        if (!At(SyntaxKind.LessThanToken))
        {
            return false;
        }

        var state = CaptureState();
        try
        {
            var depth = 0;
            while (!At(SyntaxKind.EndOfFileToken))
            {
                if (At(SyntaxKind.LessThanToken))
                {
                    depth++;
                }
                else if (At(SyntaxKind.GreaterThanToken))
                {
                    depth--;
                    if (depth == 0)
                    {
                        NextToken();
                        return At(SyntaxKind.OpenParenToken) && LooksLikeArrowFunction();
                    }
                }

                NextToken();
            }

            return false;
        }
        finally
        {
            RestoreState(state);
        }
    }

    private bool LooksLikeArrowFunction()
    {
        var state = CaptureState();
        var depth = 0;
        var previousKind = SyntaxKind.OpenParenToken;
        try
        {
            // Mirrors nextIsParenthesizedArrowFunctionExpression: a parameter list must
            // begin with an identifier (in the current context), destructuring, rest, or
            // `this`. In an [Await]/[Yield] context, `(await) =>` and `(yield) =>` are
            // parenthesized expressions rather than arrow functions.
            var first = PeekToken(1);
            if (first.Kind is not (SyntaxKind.CloseParenToken or SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken or SyntaxKind.DotDotDotToken) &&
                !IsIdentifier(first.Kind) && first.Kind != SyntaxKind.ThisKeyword)
            {
                return false;
            }

            while (!At(SyntaxKind.EndOfFileToken))
            {
                if (At(SyntaxKind.TemplateHead))
                {
                    SkipTemplateLiteralTokens();
                    previousKind = SyntaxKind.TemplateTail;
                    continue;
                }

                if ((At(SyntaxKind.SlashToken) || At(SyntaxKind.SlashEqualsToken)) &&
                    CanStartRegularExpressionAfter(previousKind) &&
                    ReScanSlashToken() == SyntaxKind.RegularExpressionLiteral)
                {
                    previousKind = SyntaxKind.RegularExpressionLiteral;
                    NextToken();
                    continue;
                }

                if (At(SyntaxKind.OpenParenToken) || At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenBraceToken))
                {
                    previousKind = _current.Kind;
                    depth++;
                    NextToken();
                    continue;
                }

                if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.CloseBraceToken))
                {
                    previousKind = _current.Kind;
                    depth--;
                    NextToken();
                    if (depth != 0)
                    {
                        continue;
                    }

                    if (At(SyntaxKind.EqualsGreaterThanToken))
                    {
                        return true;
                    }

                    if (!At(SyntaxKind.ColonToken))
                    {
                        return false;
                    }

                    // Parse the return type with the real type grammar instead of balancing raw
                    // tokens. Template literal types contain `${...}` tokens whose closing brace
                    // is only re-scanned by ParseTemplateLiteralType, so raw token counting can
                    // drop to a negative depth and miss the arrow that follows the type.
                    var reportsBeforeReturnType = _diagnostics.ReportCount;
                    NextToken();
                    if (At(SyntaxKind.EndOfFileToken))
                    {
                        return false;
                    }

                    ParseReturnType();
                    return _diagnostics.ReportCount == reportsBeforeReturnType &&
                        At(SyntaxKind.EqualsGreaterThanToken);
                }

                if (depth == 0)
                {
                    return false;
                }

                previousKind = _current.Kind;
                NextToken();
            }

            return false;
        }
        finally
        {
            RestoreState(state);
        }
    }

    private void AbsorbFlattenableParenthesizedGroups(List<int> openStarts)
    {
        if (!At(SyntaxKind.OpenParenToken))
        {
            return;
        }

        var initialState = CaptureState();
        var openCount = 0;
        var followedByCloseParen = Array.Empty<bool>();
        var initialGroupClosed = false;
        try
        {
            while (At(SyntaxKind.OpenParenToken))
            {
                openCount++;
                NextToken();
            }

            followedByCloseParen = new bool[openCount + 1];
            var initialGroupAtDepth = new int[openCount + 1];
            for (var index = 1; index <= openCount; index++)
            {
                initialGroupAtDepth[index] = index;
            }

            var depth = openCount;
            var previousKind = SyntaxKind.OpenParenToken;
            while (!At(SyntaxKind.EndOfFileToken))
            {
                if (At(SyntaxKind.TemplateHead))
                {
                    SkipTemplateLiteralTokens();
                    previousKind = SyntaxKind.TemplateTail;
                    continue;
                }

                if ((At(SyntaxKind.SlashToken) || At(SyntaxKind.SlashEqualsToken)) &&
                    CanStartRegularExpressionAfter(previousKind) &&
                    ReScanSlashToken() == SyntaxKind.RegularExpressionLiteral)
                {
                    previousKind = SyntaxKind.RegularExpressionLiteral;
                    NextToken();
                    continue;
                }

                if (At(SyntaxKind.OpenParenToken) || At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenBraceToken))
                {
                    previousKind = _current.Kind;
                    depth++;
                    NextToken();
                    continue;
                }

                if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.CloseBraceToken))
                {
                    var completedDepth = depth;
                    var initialGroupIndex = completedDepth >= 1 && completedDepth <= openCount
                        ? initialGroupAtDepth[completedDepth]
                        : 0;
                    previousKind = _current.Kind;
                    depth--;
                    NextToken();
                    if (initialGroupIndex != 0)
                    {
                        initialGroupClosed = true;
                        followedByCloseParen[initialGroupIndex] = At(SyntaxKind.CloseParenToken);
                        initialGroupAtDepth[completedDepth] = 0;
                    }

                    if (depth <= 0)
                    {
                        break;
                    }

                    continue;
                }

                previousKind = _current.Kind;
                NextToken();
            }
        }
        finally
        {
            RestoreState(initialState);
        }

        for (var index = 1; index <= openCount; index++)
        {
            if (initialGroupClosed && !followedByCloseParen[index])
            {
                break;
            }

            if (LooksLikeArrowFunction())
            {
                break;
            }

            openStarts.Add(_current.Start);
            NextToken();
        }
    }

    private void SkipTemplateLiteralTokens()
    {
        // While only balancing tokens, the scanner still emits the `}` closing a
        // template `${...}` substitution as CloseBraceToken. Rescan it here exactly
        // like ParseTemplateExpression does, and recurse through nested templates so
        // template expressions inside arrow-parameter defaults do not unbalance the
        // enclosing parameter list.
        var templateBraceDepths = new Stack<int>();
        var braceDepth = 0;
        var previousKind = SyntaxKind.TemplateHead;
        NextToken();
        while (!At(SyntaxKind.EndOfFileToken))
        {
            if (At(SyntaxKind.TemplateHead))
            {
                templateBraceDepths.Push(braceDepth);
                braceDepth = 0;
                previousKind = SyntaxKind.TemplateHead;
                NextToken();
                continue;
            }

            if ((At(SyntaxKind.SlashToken) || At(SyntaxKind.SlashEqualsToken)) &&
                CanStartRegularExpressionAfter(previousKind) &&
                ReScanSlashToken() == SyntaxKind.RegularExpressionLiteral)
            {
                previousKind = SyntaxKind.RegularExpressionLiteral;
                NextToken();
                continue;
            }

            if (At(SyntaxKind.OpenBraceToken))
            {
                braceDepth++;
                previousKind = SyntaxKind.OpenBraceToken;
                NextToken();
                continue;
            }

            if (At(SyntaxKind.CloseBraceToken))
            {
                if (braceDepth > 0)
                {
                    braceDepth--;
                    previousKind = SyntaxKind.CloseBraceToken;
                    NextToken();
                    continue;
                }

                ReScanTemplateToken(false);
                var kind = _current.Kind;
                NextToken();
                previousKind = kind;
                if (kind == SyntaxKind.TemplateTail)
                {
                    if (templateBraceDepths.Count == 0)
                    {
                        return;
                    }

                    braceDepth = templateBraceDepths.Pop();
                }

                continue;
            }

            previousKind = _current.Kind;
            NextToken();
        }
    }

    private static bool CanStartRegularExpressionAfter(SyntaxKind kind) => kind is
        SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken or
        SyntaxKind.CommaToken or SyntaxKind.ColonToken or SyntaxKind.SemicolonToken or
        SyntaxKind.EqualsToken or SyntaxKind.QuestionToken or SyntaxKind.ExclamationToken or
        SyntaxKind.AmpersandToken or SyntaxKind.BarToken or SyntaxKind.CaretToken or SyntaxKind.TildeToken or
        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or
        SyntaxKind.PercentToken or SyntaxKind.LessThanToken or SyntaxKind.GreaterThanToken or
        SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken or
        SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or
        SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
        SyntaxKind.LessThanEqualsToken or SyntaxKind.GreaterThanEqualsToken or
        SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken or
        SyntaxKind.TemplateHead or SyntaxKind.TemplateMiddle or
        SyntaxKind.ReturnKeyword or SyntaxKind.ThrowKeyword or SyntaxKind.CaseKeyword or
        SyntaxKind.InKeyword or SyntaxKind.OfKeyword or SyntaxKind.NewKeyword or
        SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or
        SyntaxKind.AwaitKeyword or SyntaxKind.YieldKeyword or SyntaxKind.EqualsGreaterThanToken;

    private ArrowFunctionSyntax ParseArrowBody(
        int start,
        SyntaxModifiers modifiers,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType = null,
        IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
        bool hasTrailingTypeParameterComma = false)
    {
        var previous = _inGenerator;
        var previousAwait = _awaitContext;
        var previousDisallowIn = _disallowIn;
        _inGenerator = false;
        _awaitContext = (modifiers & SyntaxModifiers.Async) != 0;
        _disallowIn = false;
        var isBlockBody = At(SyntaxKind.OpenBraceToken);
        if (isBlockBody)
        {
            _functionBodyDepth++;
        }

        try
        {
            SyntaxNode body = isBlockBody ? ParseBlock() : ParseAssignmentExpression();
            return new ArrowFunctionSyntax(
                _source,
                SpanFrom(start),
                modifiers,
                parameters,
                returnType,
                body,
                typeParameters,
                hasTrailingTypeParameterComma);
        }
        finally
        {
            if (isBlockBody)
            {
                _functionBodyDepth--;
            }

            _inGenerator = previous;
            _awaitContext = previousAwait;
            _disallowIn = previousDisallowIn;
        }
    }

    private ExpressionSyntax ParseConditionalExpression()
    {
        var condition = ParseBinaryExpression(1);
        if (!Take(SyntaxKind.QuestionToken))
        {
            return condition;
        }

        var whenTrue = ParseAssignmentExpressionAllowIn();
        if (!Take(SyntaxKind.ColonToken))
        {
            // Mirrors parseConditionalExpressionRest: when the ':' is missing, the false
            // branch is a missing identifier rather than a parsed expression.
            Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
            var missingFalse = new IdentifierExpressionSyntax(_source, new TextSpan(_current.Start, 0));
            return new ConditionalExpressionSyntax(_source, TextSpan.FromBounds(condition.Span.Start, missingFalse.Span.End), condition, whenTrue, missingFalse);
        }

        var whenFalse = ParseAssignmentExpression();
        return new ConditionalExpressionSyntax(_source, TextSpan.FromBounds(condition.Span.Start, whenFalse.Span.End), condition, whenTrue, whenFalse);
    }

    private ExpressionSyntax ParseBinaryExpression(int minimumPrecedence)
    {
        var left = ParseUnaryExpression();
        while (true)
        {
            if (At(SyntaxKind.GreaterThanToken))
            {
                ReScanGreaterThanToken();
            }

            if (At(SyntaxKind.AsKeyword) || At(SyntaxKind.SatisfiesKeyword))
            {
                if (9 < minimumPrecedence)
                {
                    break;
                }

                var satisfies = At(SyntaxKind.SatisfiesKeyword);
                NextToken();
                var type = ParseType();
                left = new AsExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, type.Span.End), left, type, satisfies);
                continue;
            }

            if (_disallowIn && At(SyntaxKind.InKeyword))
            {
                break;
            }

            if (_isJsx && _current.PrecedingLineBreak && At(SyntaxKind.LessThanToken) &&
                LooksLikeJsxElementStart() &&
                left is JsxElementSyntax or JsxFragmentSyntax or JsxSelfClosingElementSyntax)
            {
                break;
            }

            var precedence = GetBinaryPrecedence(_current.Kind);
            if (precedence < minimumPrecedence)
            {
                break;
            }

            var operatorToken = _current.Kind;
            NextToken();
            var rightPrecedence = operatorToken == SyntaxKind.AsteriskAsteriskToken ? precedence : precedence + 1;
            var right = ParseBinaryExpression(rightPrecedence);
            left = new BinaryExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, right.Span.End), left, operatorToken, right);
        }

        return left;
    }

    private ExpressionSyntax ParseUnaryExpression(bool checkExponentiationLeftOperand = true)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        if (!_isJsx && At(SyntaxKind.LessThanToken))
        {
            NextToken();
            var type = ParseType();
            ExpectGreaterThan();
            var assertedExpression = ParseUnaryExpression(checkExponentiationLeftOperand: false);
            var assertion = new TypeAssertionExpressionSyntax(_source, SpanFrom(start), type, assertedExpression);
            if (checkExponentiationLeftOperand)
            {
                ReportInvalidExponentiationLeftOperand(assertion, SyntaxKind.LessThanToken, isTypeAssertion: true);
            }

            return assertion;
        }

        if (At(SyntaxKind.YieldKeyword) && IsYieldExpression())
        {
            NextToken();
            var isStar = Take(SyntaxKind.AsteriskToken);
            ExpressionSyntax? operand = null;
            if (isStar || !_current.PrecedingLineBreak && CanStartYieldArgument())
            {
                operand = ParseAssignmentExpression();
            }

            return new YieldExpressionSyntax(_source, SpanFrom(start), isStar, operand);
        }

        if (At(SyntaxKind.AwaitKeyword) && IsAwaitExpression())
        {
            var operatorToken = _current.Kind;
            NextToken();
            var operand = ParseUnaryExpression(checkExponentiationLeftOperand: false);
            var expression = new PrefixUnaryExpressionSyntax(_source, SpanFrom(start), operatorToken, operand);
            if (checkExponentiationLeftOperand)
            {
                ReportInvalidExponentiationLeftOperand(expression, operatorToken);
            }

            return expression;
        }

        if (_current.Kind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
        {
            return ParsePrefixUpdateExpression(start);
        }

        if (IsSimplePrefixUnaryOperator(_current.Kind))
        {
            return ParseSimplePrefixUnaryExpression(start, checkExponentiationLeftOperand);
        }

        return ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: true);
    }

    // Provenance: pinned typescript-go internal/parser/parser.go parseUpdateExpression.
    // Prefix updates take a LeftHandSideExpression rather than a full unary expression,
    // so an `await` operand is not consumed as an AwaitExpression (for example `++await x`).
    private ExpressionSyntax ParsePrefixUpdateExpression(int start)
    {
        var operatorToken = _current.Kind;
        NextToken();
        var operand = ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: true, allowPostfixUpdate: false);
        return new PrefixUnaryExpressionSyntax(_source, SpanFrom(start), operatorToken, operand);
    }

    private ExpressionSyntax ParseSimplePrefixUnaryExpression(int start, bool checkExponentiationLeftOperand)
    {
        var outerOperator = _current.Kind;
        NextToken();
        if (!IsSimplePrefixUnaryOperator(_current.Kind))
        {
            var operand = ParseUnaryExpression(checkExponentiationLeftOperand: false);
            var expression = new PrefixUnaryExpressionSyntax(_source, SpanFrom(start), outerOperator, operand);
            if (checkExponentiationLeftOperand)
            {
                ReportInvalidExponentiationLeftOperand(expression, outerOperator);
            }

            return expression;
        }

        // Flatten long `!`/`-`/`+`/`~`/`typeof`/`void`/`delete` chains so recursive
        // unary parsing cannot exhaust the execution stack.
        var operators = new List<(int Start, SyntaxKind Kind)>(8) { (start, outerOperator) };
        do
        {
            operators.Add((_current.Start, _current.Kind));
            NextToken();
        }
        while (IsSimplePrefixUnaryOperator(_current.Kind));

        ExpressionSyntax nested = ParseUnaryExpression(checkExponentiationLeftOperand: false);
        for (var index = operators.Count - 1; index >= 0; index--)
        {
            var (operatorStart, operatorToken) = operators[index];
            nested = new PrefixUnaryExpressionSyntax(
                _source,
                new TextSpan(operatorStart, Math.Max(0, _lastEnd - operatorStart)),
                operatorToken,
                nested);
        }

        if (checkExponentiationLeftOperand)
        {
            ReportInvalidExponentiationLeftOperand(nested, outerOperator);
        }

        return nested;
    }

    private static bool IsSimplePrefixUnaryOperator(SyntaxKind kind) => kind is
        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken or SyntaxKind.ExclamationToken or
        SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword;

    // Provenance: pinned typescript-go internal/parser/parser.go
    // parseUnaryExpressionOrHigher. An exponentiation left-hand side may be an
    // UpdateExpression, but not a prefix unary expression or type assertion.
    private void ReportInvalidExponentiationLeftOperand(
        ExpressionSyntax expression,
        SyntaxKind operatorToken,
        bool isTypeAssertion = false)
    {
        if (!At(SyntaxKind.AsteriskAsteriskToken))
        {
            return;
        }

        if (isTypeAssertion)
        {
            _diagnostics.ReportError(_source, expression.Span, 17007, DiagnosticMessages.Format(17007));
            return;
        }

        _diagnostics.ReportError(
            _source,
            expression.Span,
            17006,
            DiagnosticMessages.Format(17006, operatorToken.GetText()));
    }

    private static bool IsTypeParameterListStart(SyntaxKind kind) =>
        kind is SyntaxKind.InKeyword or SyntaxKind.OutKeyword or SyntaxKind.ConstKeyword or SyntaxKind.GreaterThanToken ||
        IsIdentifierToken(kind);

    private ExpressionSyntax ParseNewExpression()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        NextToken();
        if (At(SyntaxKind.DotToken) && PeekKind(1) == SyntaxKind.Identifier)
        {
            NextToken();
            var target = ConsumeToken();
            if (_source.ToString(target.Span) != "target")
            {
                _diagnostics.ReportError(_source, target.Span, 1003, "Identifier expected.");
            }

            return new MetaPropertySyntax(_source, SpanFrom(start));
        }

        var expression = ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: false);
        IReadOnlyList<TypeSyntax> typeArguments = At(SyntaxKind.LessThanToken) ? ParseTypeArguments() : [];

        IReadOnlyList<ExpressionSyntax> arguments = [];
        if (At(SyntaxKind.OpenParenToken))
        {
            arguments = ParseArguments(out _);
        }

        return new NewExpressionSyntax(_source, SpanFrom(start), expression, typeArguments, arguments);
    }

    private bool CanStartYieldArgument() => _current.Kind is not (
        SyntaxKind.SemicolonToken or SyntaxKind.CommaToken or SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken or
        SyntaxKind.CloseBraceToken or SyntaxKind.ColonToken or SyntaxKind.EndOfFileToken or SyntaxKind.ElseKeyword);

    private bool IsYieldExpression()
    {
        if (!At(SyntaxKind.YieldKeyword))
        {
            return false;
        }

        if (_inGenerator)
        {
            return true;
        }

        var next = PeekToken(1);
        return !next.PrecedingLineBreak &&
            (next.Kind.IsIdentifierOrKeyword() ||
             next.Kind is SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral or SyntaxKind.StringLiteral);
    }

    private ExpressionSyntax ParsePostfixExpression(
        ExpressionSyntax expression,
        bool allowCalls,
        bool allowPostfixUpdate = true,
        bool allowElementAccess = true,
        bool allowInstantiationExpression = true)
    {
        while (true)
        {
            if (At(SyntaxKind.QuestionDotToken) && PeekKind(1) == SyntaxKind.OpenParenToken)
            {
                NextToken();
                var arguments = ParseArguments(out var trailingCommaSpan);
                expression = new CallExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, [], arguments, isOptional: true, trailingCommaSpan: trailingCommaSpan);
                continue;
            }

            if (At(SyntaxKind.QuestionDotToken) && PeekKind(1) == SyntaxKind.LessThanToken && LooksLikeOptionalCallTypeArguments())
            {
                NextToken();
                var optionalTypeArguments = ParseTypeArguments();
                var arguments = ParseArguments(out var trailingCommaSpan);
                expression = new CallExpressionSyntax(
                    _source,
                    TextSpan.FromBounds(expression.Span.Start, _lastEnd),
                    expression,
                    optionalTypeArguments,
                    arguments,
                    isOptional: true,
                    trailingCommaSpan: trailingCommaSpan);
                continue;
            }

            IReadOnlyList<TypeSyntax> typeArguments = [];
            var parsedInstantiation = false;
            if (allowCalls && At(SyntaxKind.LessThanToken))
            {
                if (LooksLikeCallTypeArguments())
                {
                    typeArguments = ParseTypeArguments();
                }
                else if (allowInstantiationExpression && LooksLikeInstantiationExpressionTypeArguments())
                {
                    var operatorStart = _current.Start;
                    var instantiationTypeArguments = ParseTypeArguments();
                    expression = new InstantiationExpressionSyntax(
                        _source,
                        TextSpan.FromBounds(expression.Span.Start, _lastEnd),
                        expression,
                        instantiationTypeArguments);
                    if (At(SyntaxKind.DotToken) ||
                        At(SyntaxKind.QuestionDotToken) && PeekKind(1) != SyntaxKind.OpenParenToken &&
                        PeekKind(1) != SyntaxKind.OpenBracketToken)
                    {
                        _diagnostics.ReportError(
                            _source,
                            new TextSpan(operatorStart, 1),
                            1477,
                            DiagnosticMessages.Format(1477));
                    }

                    parsedInstantiation = true;
                }
            }

            if (!parsedInstantiation && allowCalls && At(SyntaxKind.OpenParenToken))
            {
                var arguments = ParseArguments(out var trailingCommaSpan);
                expression = new CallExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, typeArguments, arguments, trailingCommaSpan: trailingCommaSpan);
                continue;
            }

            if (!parsedInstantiation && (At(SyntaxKind.NoSubstitutionTemplateLiteral) || At(SyntaxKind.TemplateHead)))
            {
                if (At(SyntaxKind.NoSubstitutionTemplateLiteral) && _current.ContainsInvalidEscape)
                {
                    ReScanTemplateToken(isTaggedTemplate: true);
                }

                ExpressionSyntax template = At(SyntaxKind.NoSubstitutionTemplateLiteral)
                    ? ParseLiteralExpression(allowNull: false)
                    : ParseTemplateExpression(isTaggedTemplate: true);
                expression = new TaggedTemplateExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, template.Span.End), expression, typeArguments, template);
                continue;
            }

            var optional = At(SyntaxKind.QuestionDotToken);
            if (At(SyntaxKind.DotToken) || optional && PeekKind(1) != SyntaxKind.OpenBracketToken)
            {
                NextToken();
                var name = At(SyntaxKind.PrivateIdentifier) ? ParsePrivateIdentifierName() : ParseIdentifierName("property name");
                expression = new PropertyAccessExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, name.Span.End), expression, name, optional);
                continue;
            }

            if (optional || allowElementAccess && At(SyntaxKind.OpenBracketToken))
            {
                if (optional)
                {
                    NextToken();
                    Expect(SyntaxKind.OpenBracketToken, 1005, "'[' expected.");
                }
                else
                {
                    NextToken();
                }

                ExpressionSyntax argument;
                if (At(SyntaxKind.CloseBracketToken))
                {
                    var missingSpan = new TextSpan(_current.FullStart, 0);
                    _diagnostics.ReportError(_source, missingSpan, 1011, DiagnosticMessages.Format(1011));
                    argument = new OmittedExpressionSyntax(_source, missingSpan);
                }
                else
                {
                    argument = ParseExpressionAllowIn();
                }

                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                expression = new ElementAccessExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, argument, optional);
                continue;
            }

            if (allowPostfixUpdate && !_current.PrecedingLineBreak &&
                (At(SyntaxKind.PlusPlusToken) || At(SyntaxKind.MinusMinusToken)))
            {
                var operatorToken = ConsumeToken().Kind;
                expression = new PostfixUnaryExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, operatorToken);
                continue;
            }

            if (At(SyntaxKind.ExclamationToken) && !_current.PrecedingLineBreak)
            {
                var exclamation = ConsumeToken();
                expression = new NonNullExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, exclamation.End), expression);
                continue;
            }

            break;
        }

        return expression;
    }

    private ExpressionSyntax ParsePrimaryExpression()
    {
        var start = _current.Start;
        if (_isJsx && At(SyntaxKind.LessThanToken) && LooksLikeJsxElementStart())
        {
            return ParseJsxElementOrSelfClosingElementOrFragment(
                inExpressionContext: true,
                openingTag: null,
                mustBeUnary: false);
        }

        var kind = _current.Kind;
        if (kind == SyntaxKind.OpenBraceToken)
        {
            return ParseObjectLiteral();
        }

        if (kind == SyntaxKind.OpenBracketToken)
        {
            return ParseArrayLiteral();
        }

        if (kind == SyntaxKind.OpenParenToken)
        {
            var openStarts = new List<int>(4) { start };
            NextToken();
            AbsorbFlattenableParenthesizedGroups(openStarts);

            var inner = ParseExpressionAllowIn();
            for (var index = openStarts.Count - 1; index >= 0; index--)
            {
                Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
                inner = new ParenthesizedExpressionSyntax(
                    _source,
                    new TextSpan(openStarts[index], Math.Max(0, _lastEnd - openStarts[index])),
                    inner);
            }

            return inner;
        }

        if (kind is SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral or SyntaxKind.NoSubstitutionTemplateLiteral or
            SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword)
        {
            if (kind == SyntaxKind.NoSubstitutionTemplateLiteral && _current.ContainsInvalidEscape)
            {
                ReScanTemplateToken(isTaggedTemplate: false);
            }

            return ParseLiteralExpression(allowNull: true);
        }

        // `async` is a contextual keyword and also a valid identifier. It must be
        // treated as a function-expression prefix before the generic identifier
        // path consumes it (for example `OK(async function (...) {})`).
        if (At(SyntaxKind.AsyncKeyword) && PeekKind(1) == SyntaxKind.FunctionKeyword)
        {
            return ParseFunctionExpression();
        }

        if (IsIdentifier(_current.Kind))
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierExpressionSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.PrivateIdentifier))
        {
            var token = ConsumeToken();
            return new IdentifierExpressionSyntax(_source, token.Span, SyntaxKind.PrivateIdentifier);
        }

        if (At(SyntaxKind.ImportKeyword) && PeekKind(1) == SyntaxKind.DotToken)
        {
            // Provenance: internal/parser/parser.go parseMemberExpressionOrHigher's
            // nextTokenIsDot branch: `import.*` is a metaproperty expression node.
            var metaStart = ConsumeToken().Span.Start;
            NextToken();
            var metaName = ParseIdentifierName("identifier");
            return new MetaPropertySyntax(_source, SpanFrom(metaStart), metaName.Value == "defer");
        }

        if (At(SyntaxKind.ImportKeyword) && PeekKind(1) is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken)
        {
            var token = ConsumeToken();
            return new IdentifierExpressionSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.ThisKeyword))
        {
            return new ThisExpressionSyntax(_source, ConsumeToken().Span);
        }

        if (At(SyntaxKind.SuperKeyword))
        {
            var superExpression = new SuperExpressionSyntax(_source, ConsumeToken().Span);
            if (!At(SyntaxKind.OpenParenToken) &&
                !At(SyntaxKind.DotToken) &&
                !At(SyntaxKind.OpenBracketToken))
            {
                _diagnostics.ReportError(
                    _source,
                    _current.Span,
                    1034,
                    DiagnosticMessages.Format(1034));
            }

            return superExpression;
        }

        if (At(SyntaxKind.TemplateHead))
        {
            return ParseTemplateExpression(isTaggedTemplate: false);
        }

        if (At(SyntaxKind.SlashToken) || At(SyntaxKind.SlashEqualsToken))
        {
            if (ReScanSlashToken() == SyntaxKind.RegularExpressionLiteral)
            {
                var token = ConsumeToken();
                return new RegularExpressionLiteralSyntax(_source, token.Span);
            }
        }

        if (At(SyntaxKind.FunctionKeyword))
        {
            return ParseFunctionExpression();
        }

        if (At(SyntaxKind.ClassKeyword))
        {
            return ParseClassExpression();
        }

        if (At(SyntaxKind.NewKeyword))
        {
            return ParseNewExpression();
        }

        if (At(SyntaxKind.AtToken))
        {
            return ParseDecoratedExpression();
        }

        ReportExpressionExpected();
        return new OmittedExpressionSyntax(_source, new TextSpan(_current.Start, 0));
    }

    private void ReportExpressionExpected()
    {
        var span = At(SyntaxKind.EndOfFileToken)
            ? new TextSpan(_current.FullStart, 0)
            : _current.Span;
        _diagnostics.ReportError(_source, span, 1109, DiagnosticMessages.Format(1109));
    }

    private LiteralExpressionSyntax ParseLiteralExpression(bool allowNull)
    {
        var token = ConsumeToken();
        var kind = token.Kind switch
        {
            SyntaxKind.StringLiteral => SyntaxKind.StringLiteralExpression,
            SyntaxKind.NoSubstitutionTemplateLiteral => SyntaxKind.NoSubstitutionTemplateLiteral,
            SyntaxKind.NumericLiteral => SyntaxKind.NumericLiteralExpression,
            SyntaxKind.BigIntLiteral => SyntaxKind.BigIntLiteralExpression,
            SyntaxKind.TrueKeyword => SyntaxKind.TrueLiteralExpression,
            SyntaxKind.FalseKeyword => SyntaxKind.FalseLiteralExpression,
            SyntaxKind.NullKeyword when allowNull => SyntaxKind.NullLiteralExpression,
            _ => SyntaxKind.StringLiteralExpression,
        };
        return new LiteralExpressionSyntax(_source, token.Span, kind);
    }

    private ArrayLiteralExpressionSyntax ParseArrayLiteral()
    {
        var start = _current.Start;
        NextToken();
        var elements = new SyntaxListBuilder<ExpressionSyntax>();
        var trailingComma = false;
        var previousParsingContexts = PushParsingContext(ParsingContext.ArrayLiteralMembers);
        try
        {
        while (!At(SyntaxKind.CloseBracketToken) && !At(SyntaxKind.EndOfFileToken))
        {
            if (At(SyntaxKind.CommaToken))
            {
                var comma = ConsumeToken();
                elements.Add(new OmittedExpressionSyntax(_source, new TextSpan(comma.Start, 0)));
                trailingComma = false;
                continue;
            }

            if (!At(SyntaxKind.DotDotDotToken) &&
                !At(SyntaxKind.DotToken) &&
                !IsStartOfExpressionKind(_current.Kind))
            {
                _diagnostics.ReportError(_source, _current.Span, 1137, DiagnosticMessages.Format(1137));
                if (At(SyntaxKind.CloseBracketToken) ||
                    At(SyntaxKind.EndOfFileToken) ||
                    At(SyntaxKind.SemicolonToken) ||
                    CanStartEnclosingStatement())
                {
                    break;
                }

                var skipped = _current.Start;
                NextToken();
                if (_current.Start == skipped && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }

                continue;
            }

            var before = _current.Start;
            var elementStart = _current.Start;
            if (Take(SyntaxKind.DotDotDotToken))
            {
                elements.Add(new SpreadElementSyntax(_source, SpanFrom(elementStart), ParseAssignmentExpression()));
            }
            else
            {
                elements.Add(ParseAssignmentExpression());
            }

            if (!Take(SyntaxKind.CommaToken))
            {
                if (At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.EndOfFileToken))
                {
                    trailingComma = false;
                    break;
                }

                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                if (_current.Start == before)
                {
                    NextToken();
                }

                continue;
            }

            trailingComma = true;
        }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
        return new ArrayLiteralExpressionSyntax(_source, SpanFrom(start), elements.ToList(), trailingComma);
    }

    private ObjectLiteralExpressionSyntax ParseObjectLiteral()
    {
        var start = _current.Start;
        NextToken();
        var properties = new SyntaxListBuilder<ObjectLiteralElementSyntax>();
        var previousParsingContexts = PushParsingContext(ParsingContext.ObjectLiteralMembers);
        try
        {
        while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
        {
            if (!At(SyntaxKind.DotDotDotToken) &&
                !At(SyntaxKind.DotToken) &&
                !At(SyntaxKind.OpenBracketToken) &&
                !At(SyntaxKind.AsteriskToken) &&
                !IsLiteralPropertyName(_current.Kind))
            {
                _diagnostics.ReportError(_source, _current.Span, 1136, DiagnosticMessages.Format(1136));
                if (At(SyntaxKind.CloseBraceToken) ||
                    At(SyntaxKind.EndOfFileToken) ||
                    At(SyntaxKind.SemicolonToken) ||
                    CanStartEnclosingStatement())
                {
                    break;
                }

                var skipped = _current.Start;
                NextToken();
                if (_current.Start == skipped && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }

                continue;
            }

            var before = _current.Start;
            var propertyStart = _current.Start;
            if (Take(SyntaxKind.DotDotDotToken))
            {
                var spreadExpression = ParseAssignmentExpression();
                properties.Add(new SpreadAssignmentSyntax(_source, SpanFrom(propertyStart), spreadExpression));
            }
            else
            {
                var parsedModifiers = ParseClassMemberModifiers();
                var modifiers = parsedModifiers.Modifiers;
                var decorators = parsedModifiers.Decorators;
                var startsWithIdentifier = At(SyntaxKind.Identifier);

                if (!startsWithIdentifier && (At(SyntaxKind.GetKeyword) || At(SyntaxKind.SetKeyword)) && LooksLikeAccessorDeclaration())
                {
                    var accessorKind = _current.Kind;
                    NextToken();
                    var accessorName = ParsePropertyName();
                    var parameters = ParseParameters();
                    TypeSyntax? returnType = null;
                    if (Take(SyntaxKind.ColonToken))
                    {
                        returnType = ParseReturnType();
                    }

                    var accessorBody = ParseClassFunctionBody(isGenerator: false);
                    ObjectLiteralElementSyntax accessor = accessorKind == SyntaxKind.GetKeyword
                        ? new GetAccessorDeclarationSyntax(_source, SpanFrom(propertyStart), modifiers, accessorName, parameters, returnType, accessorBody)
                        : new SetAccessorDeclarationSyntax(_source, SpanFrom(propertyStart), modifiers, accessorName, parameters, returnType, accessorBody);
                    properties.Add(WithDecorators(accessor, decorators));
                    goto MemberParsed;
                }

                var isGenerator = !startsWithIdentifier && Take(SyntaxKind.AsteriskToken);
                var tokenIsIdentifier = IsIdentifier(_current.Kind);
                var name = ParsePropertyName();
                var isOptional = Take(SyntaxKind.QuestionToken);
                if (!isOptional && !_current.PrecedingLineBreak)
                {
                    Take(SyntaxKind.ExclamationToken);
                }

                if (isGenerator || At(SyntaxKind.OpenParenToken) || At(SyntaxKind.LessThanToken))
                {
                    var isAsync = (modifiers & SyntaxModifiers.Async) != 0;
                    var typeParameters = ParseTypeParameters(TypeParameterOwnerKind.ConstOnly);
                    var parameters = ParseParameters(isGenerator, isAsync);
                    TypeSyntax? returnType = null;
                    if (Take(SyntaxKind.ColonToken))
                    {
                        returnType = ParseReturnType();
                    }

                    var body = ParseClassFunctionBody(isGenerator, isAsync);
                    var method = new MethodDeclarationSyntax(
                        _source,
                        SpanFrom(propertyStart),
                        modifiers,
                        isGenerator,
                        name,
                        isOptional,
                        typeParameters,
                        parameters,
                        returnType,
                        body);
                    properties.Add(WithDecorators(method, decorators));
                    goto MemberParsed;
                }

                // Mirrors parseObjectLiteralElement: only an identifier token can start a
                // shorthand property; `{ await }` inside an [Await] context requires a `:`.
                var isShorthandPropertyAssignment = tokenIsIdentifier && !At(SyntaxKind.ColonToken);
                if (isShorthandPropertyAssignment)
                {
                    var identifier = name as IdentifierNameSyntax;
                    if (identifier is null)
                    {
                        _diagnostics.ReportError(_source, name.Span, 1003, "Identifier expected.");
                        identifier = new IdentifierNameSyntax(_source, name.Span);
                    }

                    ExpressionSyntax? initializer = null;
                    var hasEquals = Take(SyntaxKind.EqualsToken);
                    if (hasEquals)
                    {
                        initializer = ParseAssignmentExpressionAllowIn();
                    }

                    properties.Add(WithDecorators(
                        new ShorthandPropertyAssignmentSyntax(_source, SpanFrom(propertyStart), identifier, initializer, hasEquals),
                        decorators));
                }
                else
                {
                    Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
                    var initializer = ParseAssignmentExpressionAllowIn();
                    properties.Add(WithDecorators(new PropertyAssignmentSyntax(_source, SpanFrom(propertyStart), name, initializer), decorators));
                }
            }

        MemberParsed:
            if (!Take(SyntaxKind.CommaToken))
            {
                if (At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.EndOfFileToken))
                {
                    break;
                }

                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                if (At(SyntaxKind.SemicolonToken) && !_current.PrecedingLineBreak)
                {
                    // Provenance: pinned typescript-go parseDelimitedList for
                    // PCObjectLiteralMembers skips a same-line semicolon after reporting
                    // the missing comma so the closing-bracket error lands at EOF.
                    NextToken();
                }
                else if (_current.Start == before)
                {
                    NextToken();
                }
            }
        }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new ObjectLiteralExpressionSyntax(_source, SpanFrom(start), properties.ToList());
    }

    private ExpressionSyntax ParseAssignmentExpressionAllowIn()
    {
        if (!_disallowIn)
        {
            return ParseAssignmentExpression();
        }

        var previousDisallowIn = _disallowIn;
        _disallowIn = false;
        try
        {
            return ParseAssignmentExpression();
        }
        finally
        {
            _disallowIn = previousDisallowIn;
        }
    }

    private ExpressionSyntax ParseFunctionExpression()
    {
        var start = _current.Start;
        var modifiers = SyntaxModifiers.None;
        if (At(SyntaxKind.AsyncKeyword))
        {
            modifiers |= ConsumeModifier(SyntaxModifiers.Async);
        }

        var declaration = ParseFunctionDeclaration(start, modifiers, allowAnonymous: true, isFunctionExpression: true);
        return new FunctionExpressionSyntax(_source, declaration.Span, declaration);
    }

    private ExpressionSyntax ParseDecoratedExpression()
    {
        var parsedModifiers = ParseModifiers(out _);
        if (At(SyntaxKind.ClassKeyword))
        {
            return WithDecorators(ParseClassExpression(parsedModifiers.Modifiers), parsedModifiers.Decorators);
        }

        _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1109, DiagnosticMessages.Format(1109));
        return new IdentifierExpressionSyntax(_source, new TextSpan(_current.Start, 0));
    }

    private IReadOnlyList<ExpressionSyntax> ParseArguments(out TextSpan? trailingCommaSpan)
    {
        // Mirrors PCArgumentExpressions error recovery in parseDelimitedList:
        // TS1135 at the first non-expression token and resynchronization in the
        // enclosing statement context.
        trailingCommaSpan = null;
        var result = new SyntaxListBuilder<ExpressionSyntax>();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var previousParsingContexts = PushParsingContext(ParsingContext.ArgumentExpressions);
        try
        {
        while (!At(SyntaxKind.CloseParenToken) && !At(SyntaxKind.EndOfFileToken))
        {
            if (At(SyntaxKind.SemicolonToken))
            {
                break;
            }

            if (!At(SyntaxKind.DotDotDotToken) && !IsStartOfExpressionKind(_current.Kind))
            {
                _diagnostics.ReportError(_source, _current.Span, 1135, DiagnosticMessages.Format(1135));
                if (At(SyntaxKind.CloseBraceToken) || CanStartEnclosingStatement())
                {
                    break;
                }

                var skipped = _current.Start;
                NextToken();
                if (_current.Start == skipped && !At(SyntaxKind.EndOfFileToken))
                {
                    NextToken();
                }

                continue;
            }

            var before = _current.Start;
            var argumentStart = _current.Start;
            if (Take(SyntaxKind.DotDotDotToken))
            {
                result.Add(new SpreadElementSyntax(_source, SpanFrom(argumentStart), ParseAssignmentExpressionAllowIn()));
            }
            else
            {
                result.Add(ParseAssignmentExpressionAllowIn());
            }

            if (!At(SyntaxKind.CommaToken))
            {
                if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.EndOfFileToken) || At(SyntaxKind.SemicolonToken))
                {
                    break;
                }

                _diagnostics.ReportError(_source, _current.Span, 1005, "',' expected.");
                if (_current.Start == before)
                {
                    NextToken();
                }

                continue;
            }

            var comma = ConsumeToken();
            if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.EndOfFileToken) || At(SyntaxKind.SemicolonToken))
            {
                trailingCommaSpan = comma.Span;
            }
        }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return result.ToList();
    }

    private static bool IsStartOfExpressionKind(SyntaxKind kind)
    {
        switch (kind)
        {
            case SyntaxKind.ThisKeyword:
            case SyntaxKind.SuperKeyword:
            case SyntaxKind.NullKeyword:
            case SyntaxKind.TrueKeyword:
            case SyntaxKind.FalseKeyword:
            case SyntaxKind.NumericLiteral:
            case SyntaxKind.BigIntLiteral:
            case SyntaxKind.StringLiteral:
            case SyntaxKind.NoSubstitutionTemplateLiteral:
            case SyntaxKind.TemplateHead:
            case SyntaxKind.OpenParenToken:
            case SyntaxKind.OpenBracketToken:
            case SyntaxKind.OpenBraceToken:
            case SyntaxKind.FunctionKeyword:
            case SyntaxKind.ClassKeyword:
            case SyntaxKind.NewKeyword:
            case SyntaxKind.SlashToken:
            case SyntaxKind.SlashEqualsToken:
            case SyntaxKind.ImportKeyword:
            case SyntaxKind.PlusToken:
            case SyntaxKind.MinusToken:
            case SyntaxKind.TildeToken:
            case SyntaxKind.ExclamationToken:
            case SyntaxKind.DeleteKeyword:
            case SyntaxKind.TypeOfKeyword:
            case SyntaxKind.VoidKeyword:
            case SyntaxKind.PlusPlusToken:
            case SyntaxKind.MinusMinusToken:
            case SyntaxKind.LessThanToken:
            case SyntaxKind.AwaitKeyword:
            case SyntaxKind.YieldKeyword:
            case SyntaxKind.PrivateIdentifier:
            case SyntaxKind.AtToken:
                return true;
        }

        if (GetBinaryPrecedence(kind) >= 0)
        {
            return true;
        }

        return kind.IsIdentifierKind();
    }

    private bool IsStartOfStatement()
    {
        if (LooksLikeDeclarationStart())
        {
            return true;
        }

        if (_current.Kind is SyntaxKind.AccessorKeyword or SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or
            SyntaxKind.ProtectedKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ReadonlyKeyword)
        {
            var next = PeekToken(1);
            return next.PrecedingLineBreak || !next.Kind.IsIdentifierOrKeyword();
        }

        if (_current.Kind is SyntaxKind.ReturnKeyword or SyntaxKind.IfKeyword or SyntaxKind.WhileKeyword or SyntaxKind.ForKeyword or
            SyntaxKind.DoKeyword or SyntaxKind.ThrowKeyword or SyntaxKind.WithKeyword or SyntaxKind.SwitchKeyword or SyntaxKind.TryKeyword or
            SyntaxKind.CatchKeyword or SyntaxKind.FinallyKeyword or SyntaxKind.DebuggerKeyword or SyntaxKind.BreakKeyword or
            SyntaxKind.ContinueKeyword or SyntaxKind.SemicolonToken)
        {
            return true;
        }

        // Mirrors the pinned parser's isStartOfStatement() case for `import`:
        // it starts a statement only as a declaration or as an import expression
        // (`import(`, `import<`, `import.`), rather than an arbitrary token.
        if (_current.Kind == SyntaxKind.ImportKeyword)
        {
            var next = PeekToken(1);
            return next.Kind is SyntaxKind.StringLiteral or SyntaxKind.AsteriskToken or SyntaxKind.OpenBraceToken or
                SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken or SyntaxKind.DotToken ||
                next.Kind.IsIdentifierOrKeyword();
        }

        return IsStartOfExpressionKind(_current.Kind);
    }

    private bool CanStartEnclosingStatement()
    {
        // Provenance: pinned typescript-go internal/parser/parser.go
        // isInSomeParsingContext -> isListElement(PCSourceElements, inErrorRecovery: true).
        // An enclosing source or statement list can resume on any statement start (including
        // an expression statement); semicolons are left to the current list's own recovery.
        return !At(SyntaxKind.SemicolonToken) && IsStartOfStatement();
    }

    private IdentifierNameSyntax ParseIdentifierName(string expected)
    {
        if (At(SyntaxKind.Identifier) || _current.Kind.IsKeyword())
        {
            var token = ConsumeIdentifierToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        return MissingIdentifier(expected);
    }

    private IdentifierNameSyntax ParseBindingIdentifier(string expected, bool recordReservedAwait = false)
    {
        if (IsIdentifierToken(_current.Kind))
        {
            var token = ConsumeIdentifierToken();
            if (recordReservedAwait && _awaitContext && token.Kind == SyntaxKind.AwaitKeyword)
            {
                RecordReservedAwaitIdentifier(token.Span);
            }

            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        return MissingIdentifier(expected);
    }

    // Mirrors ast.IsInTopLevelContext together with the module-boundary containers used
    // by the parser: names directly in source statements belong to the source-file scope,
    // while nested functions, class members, and namespace/module blocks do not.
    private bool IsSourceFileTopLevelBindingContext =>
        _moduleBlockNestingDepth == 0 && _functionBodyDepth == 0 && _classMemberListDepth == 0;

    private void RecordTopLevelAwaitIdentifierIfBinding(IdentifierNameSyntax? name)
    {
        if (name is null)
        {
            return;
        }

        // Preserve lazy identifier decoding for ordinary top-level variable names.
        var rawText = name.Source.Slice(name.Span);
        if (!name.IsKeyword && rawText.IndexOf((byte)'\\') < 0)
        {
            return;
        }

        if (string.Equals(name.Value, "await", StringComparison.Ordinal))
        {
            RecordTopLevelAwaitIdentifier(name.Span);
        }
    }

    private void RecordTopLevelAwaitBindingNames(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                RecordTopLevelAwaitIdentifierIfBinding(identifier);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    RecordTopLevelAwaitBindingNames(element.Name);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    RecordTopLevelAwaitBindingNames(element.Name);
                }

                break;
        }
    }

    private NameSyntax ParseBindingNameOrPattern(string expected)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.OpenBracketToken))
        {
            // Provenance: internal/parser/parser.go parseArrayBindingPattern and
            // parseObjectBindingPattern clear DisallowInContext for the whole pattern,
            // including default initializers and computed property names.
            var previousDisallowIn = _disallowIn;
            _disallowIn = false;
            try
            {
                return At(SyntaxKind.OpenBraceToken)
                    ? ParseObjectBindingPattern()
                    : ParseArrayBindingPattern();
            }
            finally
            {
                _disallowIn = previousDisallowIn;
            }
        }

        return ParseBindingIdentifier(expected, recordReservedAwait: true);
    }

    private ParsingContext PushParsingContext(ParsingContext context)
    {
        var previous = _parsingContexts;
        _parsingContexts = previous | context;
        return previous;
    }

    // Provenance: pinned typescript-go internal/parser/parser.go isListElement.
    private bool IsListElement(ParsingContext context, bool inErrorRecovery)
    {
        switch (context)
        {
            case ParsingContext.SourceElements:
            case ParsingContext.BlockStatements:
            case ParsingContext.SwitchClauseStatements:
                return !(At(SyntaxKind.SemicolonToken) && inErrorRecovery) && IsStartOfStatement();
            case ParsingContext.SwitchClauses:
                return At(SyntaxKind.CaseKeyword) || At(SyntaxKind.DefaultKeyword);
            case ParsingContext.TypeMembers:
                return LooksLikeTypeMemberStart();
            case ParsingContext.ClassMembers:
                return (At(SyntaxKind.SemicolonToken) && !inErrorRecovery) ||
                    !At(SyntaxKind.SemicolonToken) && LooksLikeClassElementStart();
            case ParsingContext.EnumMembers:
                return At(SyntaxKind.OpenBracketToken) || IsLiteralPropertyName(_current.Kind);
            case ParsingContext.ObjectBindingElements:
                return At(SyntaxKind.OpenBracketToken) ||
                    At(SyntaxKind.DotDotDotToken) ||
                    IsLiteralPropertyName(_current.Kind);
            case ParsingContext.VariableDeclarations:
                return CanStartVariableDeclaration();
            case ParsingContext.ArrayBindingElements:
                return At(SyntaxKind.CommaToken) ||
                    At(SyntaxKind.DotDotDotToken) ||
                    At(SyntaxKind.OpenBraceToken) ||
                    At(SyntaxKind.OpenBracketToken) ||
                    At(SyntaxKind.PrivateIdentifier) ||
                    IsIdentifierToken(_current.Kind);
            case ParsingContext.ArgumentExpressions:
                return At(SyntaxKind.DotDotDotToken) || IsStartOfExpressionKind(_current.Kind);
            case ParsingContext.ObjectLiteralMembers:
                return At(SyntaxKind.OpenBracketToken) ||
                    At(SyntaxKind.AsteriskToken) ||
                    At(SyntaxKind.DotDotDotToken) ||
                    At(SyntaxKind.DotToken) ||
                    IsLiteralPropertyName(_current.Kind);
            case ParsingContext.ArrayLiteralMembers:
                return At(SyntaxKind.CommaToken) ||
                    At(SyntaxKind.DotToken) ||
                    At(SyntaxKind.DotDotDotToken) ||
                    IsStartOfExpressionKind(_current.Kind);
            case ParsingContext.Parameters:
                return IsStartOfParameter();
            default:
                return false;
        }
    }

    // Provenance: pinned typescript-go internal/parser/parser.go isListTerminator.
    private bool IsListTerminator(ParsingContext context)
    {
        if (At(SyntaxKind.EndOfFileToken))
        {
            return true;
        }

        switch (context)
        {
            case ParsingContext.BlockStatements:
            case ParsingContext.SwitchClauses:
            case ParsingContext.TypeMembers:
            case ParsingContext.ClassMembers:
            case ParsingContext.EnumMembers:
            case ParsingContext.ObjectLiteralMembers:
            case ParsingContext.ObjectBindingElements:
                return At(SyntaxKind.CloseBraceToken);
            case ParsingContext.SwitchClauseStatements:
                return At(SyntaxKind.CloseBraceToken) ||
                    At(SyntaxKind.CaseKeyword) ||
                    At(SyntaxKind.DefaultKeyword);
            case ParsingContext.VariableDeclarations:
                return CanParseSemicolon() ||
                    At(SyntaxKind.InKeyword) ||
                    At(SyntaxKind.OfKeyword) ||
                    At(SyntaxKind.EqualsGreaterThanToken);
            case ParsingContext.ArrayLiteralMembers:
            case ParsingContext.ArrayBindingElements:
                return At(SyntaxKind.CloseBracketToken);
            case ParsingContext.ArgumentExpressions:
                return At(SyntaxKind.CloseParenToken) || At(SyntaxKind.SemicolonToken);
            case ParsingContext.Parameters:
                return At(SyntaxKind.CloseParenToken) || At(SyntaxKind.CloseBracketToken);
            default:
                return false;
        }
    }

    // Provenance: pinned typescript-go internal/parser/parser.go isInSomeParsingContext.
    private bool IsInSomeParsingContext()
    {
        var bits = (uint)_parsingContexts;
        while (bits != 0)
        {
            var bit = bits & (0u - bits);
            bits &= bits - 1;
            var context = (ParsingContext)bit;
            if (IsListElement(context, inErrorRecovery: true) || IsListTerminator(context))
            {
                return true;
            }
        }

        return false;
    }

    // Provenance: pinned typescript-go internal/parser/parser.go
    // abortParsingListOrMoveToNextToken and parsingContextErrors.
    private bool AbortParsingListOrMoveToNextToken(ParsingContext context)
    {
        if (context == ParsingContext.ObjectBindingElements)
        {
            _diagnostics.ReportError(_source, _current.Span, 1180, DiagnosticMessages.Format(1180));
        }
        else if (context == ParsingContext.ArrayBindingElements)
        {
            _diagnostics.ReportError(_source, _current.Span, 1181, DiagnosticMessages.Format(1181));
        }

        if (IsInSomeParsingContext())
        {
            return true;
        }

        NextToken();
        return false;
    }

    private ObjectBindingPatternSyntax ParseObjectBindingPattern()
    {
        var start = _current.Start;
        NextToken();
        var elements = new SyntaxListBuilder<BindingElementSyntax>();
        TextSpan? trailingCommaSpan = null;
        var previousParsingContexts = PushParsingContext(ParsingContext.ObjectBindingElements);
        try
        {
            while (true)
            {
                if (IsListElement(ParsingContext.ObjectBindingElements, inErrorRecovery: false))
                {
                    var elementStart = _current.Start;
                    trailingCommaSpan = null;
                    elements.Add(ParseObjectBindingElement());
                    if (At(SyntaxKind.CommaToken))
                    {
                        var comma = ConsumeToken();
                        if (IsListTerminator(ParsingContext.ObjectBindingElements))
                        {
                            trailingCommaSpan = comma.Span;
                        }

                        continue;
                    }

                    if (IsListTerminator(ParsingContext.ObjectBindingElements))
                    {
                        break;
                    }

                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == elementStart)
                    {
                        NextToken();
                    }

                    continue;
                }

                if (IsListTerminator(ParsingContext.ObjectBindingElements))
                {
                    break;
                }

                if (AbortParsingListOrMoveToNextToken(ParsingContext.ObjectBindingElements))
                {
                    break;
                }
            }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new ObjectBindingPatternSyntax(_source, SpanFrom(start), elements.ToList(), trailingCommaSpan);
    }

    private BindingElementSyntax ParseObjectBindingElement()
    {
        var elementStart = _current.Start;
        // Mirrors internal/parser/parser.go parseObjectBindingElement: rest elements use
        // the same property-name/colon/initializer grammar as ordinary binding elements.
        // The checker owns TS2462/TS2566/TS1186 diagnostics for the invalid rest forms.
        var isRest = Take(SyntaxKind.DotDotDotToken);
        var tokenIsBindingIdentifier = IsIdentifierToken(_current.Kind);
        var first = ParsePropertyName();
        NameSyntax? propertyName = null;
        NameSyntax name;
        if (tokenIsBindingIdentifier &&
            first is IdentifierNameSyntax identifier &&
            !At(SyntaxKind.ColonToken))
        {
            name = identifier;
            if (_awaitContext && identifier.Value == "await")
            {
                RecordReservedAwaitIdentifier(identifier.Span);
            }
        }
        else
        {
            // Provenance: pinned typescript-go parseObjectBindingElement keeps the parsed
            // property name and still calls parseIdentifierOrPattern after a missing colon.
            propertyName = first;
            if (!Take(SyntaxKind.ColonToken))
            {
                _diagnostics.ReportError(_source, _current.Span, 1005, "':' expected.");
            }

            name = ParseBindingNameOrPattern("Identifier");
        }

        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.EqualsToken))
        {
            initializer = ParseAssignmentExpression();
        }

        return new BindingElementSyntax(_source, SpanFrom(elementStart), propertyName, name, isRest, initializer);
    }

    private ArrayBindingPatternSyntax ParseArrayBindingPattern()
    {
        var start = _current.Start;
        NextToken();
        var elements = new SyntaxListBuilder<BindingElementSyntax>();
        TextSpan? trailingCommaSpan = null;
        var previousParsingContexts = PushParsingContext(ParsingContext.ArrayBindingElements);
        try
        {
            while (true)
            {
                if (IsListElement(ParsingContext.ArrayBindingElements, inErrorRecovery: false))
                {
                    var elementStart = _current.Start;
                    trailingCommaSpan = null;
                    elements.Add(ParseArrayBindingElement());
                    if (At(SyntaxKind.CommaToken))
                    {
                        var comma = ConsumeToken();
                        if (IsListTerminator(ParsingContext.ArrayBindingElements))
                        {
                            trailingCommaSpan = comma.Span;
                        }

                        continue;
                    }

                    if (IsListTerminator(ParsingContext.ArrayBindingElements))
                    {
                        break;
                    }

                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "',' expected.");
                    if (_current.Start == elementStart)
                    {
                        NextToken();
                    }

                    continue;
                }

                if (IsListTerminator(ParsingContext.ArrayBindingElements))
                {
                    break;
                }

                if (AbortParsingListOrMoveToNextToken(ParsingContext.ArrayBindingElements))
                {
                    break;
                }
            }
        }
        finally
        {
            _parsingContexts = previousParsingContexts;
        }

        Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
        return new ArrayBindingPatternSyntax(_source, SpanFrom(start), elements.ToList(), trailingCommaSpan);
    }

    private BindingElementSyntax ParseArrayBindingElement()
    {
        var elementStart = _current.Start;
        if (At(SyntaxKind.CommaToken))
        {
            // Go parseArrayBindingElement returns a nameless element without consuming the
            // comma; parseDelimitedList consumes it next. Retain the synthetic comma name
            // used by existing emitters/checkers; the binder skips omitted elements.
            var comma = _current;
            return new BindingElementSyntax(
                _source,
                comma.Span,
                null,
                new IdentifierNameSyntax(_source, comma.Span),
                false,
                null);
        }

        var isRest = Take(SyntaxKind.DotDotDotToken);
        var name = ParseBindingNameOrPattern("Identifier");
        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.EqualsToken))
        {
            initializer = ParseAssignmentExpression();
        }

        return new BindingElementSyntax(_source, SpanFrom(elementStart), null, name, isRest, initializer);
    }

    private bool LooksLikeJsxElementStart()
    {
        if (!At(SyntaxKind.LessThanToken))
        {
            return false;
        }

        var next = PeekKind(1);
        return next == SyntaxKind.GreaterThanToken ||
            next == SyntaxKind.Identifier ||
            next == SyntaxKind.PrivateIdentifier ||
            next.IsKeyword();
    }

    private ExpressionSyntax ParseJsxElementOrSelfClosingElementOrFragment(
        bool inExpressionContext,
        JsxOpeningElementSyntax? openingTag,
        bool mustBeUnary)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var start = _current.Start;
        var fullStart = _current.FullStart;
        var opening = ParseJsxOpeningOrSelfClosingElementOrOpeningFragment(inExpressionContext);
        ExpressionSyntax result;
        var malformedClosingFragment = false;
        if (opening is JsxOpeningElementSyntax openingElement)
        {
            var children = ParseJsxChildren(openingElement);
            JsxClosingElementSyntax closingElement;
            if (children.Count > 0 &&
                children[^1] is JsxElementSyntax lastElement &&
                !JsxTagNamesAreEquivalent(lastElement.OpeningElement.TagName, lastElement.ClosingElement.TagName) &&
                JsxTagNamesAreEquivalent(openingElement.TagName, lastElement.ClosingElement.TagName))
            {
                var end = lastElement.Children.Count > 0
                    ? lastElement.Children[^1].Span.End
                    : lastElement.OpeningElement.Span.End;
                var missingTagName = new IdentifierNameSyntax(_source, new TextSpan(end, 0));
                var missingClosing = new JsxClosingElementSyntax(_source, new TextSpan(end, 0), missingTagName);
                var repairedLastElement = new JsxElementSyntax(
                    _source,
                    TextSpan.FromBounds(lastElement.OpeningElement.Span.Start, end),
                    lastElement.OpeningElement,
                    lastElement.Children,
                    missingClosing);
                var repairedChildren = new List<ExpressionSyntax>(children);
                repairedChildren[^1] = repairedLastElement;
                children = repairedChildren;
                closingElement = lastElement.ClosingElement;
            }
            else
            {
                closingElement = ParseJsxClosingElement(openingElement, openingTag, inExpressionContext);
            }

            result = new JsxElementSyntax(_source, SpanFrom(start), openingElement, children, closingElement);
        }
        else if (opening is JsxOpeningFragmentSyntax openingFragment)
        {
            var children = ParseJsxChildren(openingTag: null, openingFragmentFullStart: fullStart);
            var closingFragment = ParseJsxClosingFragment(inExpressionContext, out malformedClosingFragment);
            result = new JsxFragmentSyntax(_source, SpanFrom(start), openingFragment, children, closingFragment);
        }
        else
        {
            result = opening;
        }

        if (!mustBeUnary && !malformedClosingFragment && inExpressionContext && At(SyntaxKind.LessThanToken) && LooksLikeJsxElementStart())
        {
            var invalidElement = ParseJsxElementOrSelfClosingElementOrFragment(
                inExpressionContext: true,
                openingTag: null,
                mustBeUnary: false);
            var span = TextSpan.FromBounds(result.Span.Start, invalidElement.Span.End);
            _diagnostics.ReportError(_source, span, 2657, DiagnosticMessages.Format(2657));
            result = new BinaryExpressionSyntax(_source, span, result, SyntaxKind.CommaToken, invalidElement);
        }

        return result;
    }

    private ExpressionSyntax ParseJsxOpeningOrSelfClosingElementOrOpeningFragment(bool inExpressionContext)
    {
        var start = _current.Start;
        Expect(SyntaxKind.LessThanToken, 1005, "'<' expected.");
        if (At(SyntaxKind.GreaterThanToken))
        {
            ConsumeTokenAndScanJsxToken();
            return new JsxOpeningFragmentSyntax(_source, SpanFrom(start));
        }

        var tagName = ParseJsxElementName();
        IReadOnlyList<TypeSyntax> typeArguments = At(SyntaxKind.LessThanToken) ? ParseTypeArguments() : [];
        var attributes = ParseJsxAttributes();
        if (At(SyntaxKind.GreaterThanToken))
        {
            ConsumeTokenAndScanJsxToken();
            return new JsxOpeningElementSyntax(_source, SpanFrom(start), tagName, typeArguments, attributes);
        }

        if (At(SyntaxKind.SlashToken))
        {
            NextToken();
        }
        else
        {
            Expect(SyntaxKind.SlashToken, 1005, "'/' expected.");
        }

        if (At(SyntaxKind.GreaterThanToken))
        {
            if (inExpressionContext)
            {
                ConsumeToken();
            }
            else
            {
                ConsumeTokenAndScanJsxToken();
            }
        }
        else
        {
            Expect(SyntaxKind.GreaterThanToken, 1005, "'>' expected.");
        }

        return new JsxSelfClosingElementSyntax(_source, SpanFrom(start), tagName, typeArguments, attributes);
    }

    private JsxClosingElementSyntax ParseJsxClosingElement(
        JsxOpeningElementSyntax openingElement,
        JsxOpeningElementSyntax? parentOpeningElement,
        bool inExpressionContext)
    {
        var start = _current.Start;
        ConsumeJsxClosingTagStart();
        var tagName = ParseJsxElementName();
        var namesMatch = JsxTagNamesAreEquivalent(openingElement.TagName, tagName);
        if (At(SyntaxKind.GreaterThanToken))
        {
            if (inExpressionContext || !namesMatch)
            {
                ConsumeToken();
            }
            else
            {
                ConsumeTokenAndScanJsxToken();
            }
        }
        else
        {
            Expect(SyntaxKind.GreaterThanToken, 1005, "'>' expected.");
        }

        if (!namesMatch)
        {
            var expectedTag = GetJsxTagNameText(openingElement.TagName);
            if (parentOpeningElement is not null && JsxTagNamesAreEquivalent(tagName, parentOpeningElement.TagName))
            {
                _diagnostics.ReportError(_source, openingElement.TagName.Span, 17008, DiagnosticMessages.Format(17008, expectedTag));
            }
            else
            {
                _diagnostics.ReportError(_source, tagName.Span, 17002, DiagnosticMessages.Format(17002, expectedTag));
            }
        }

        return new JsxClosingElementSyntax(_source, SpanFrom(start), tagName);
    }

    private JsxClosingFragmentSyntax ParseJsxClosingFragment(bool inExpressionContext, out bool malformed)
    {
        malformed = false;
        var start = _current.Start;
        if (At(SyntaxKind.EndOfFileToken))
        {
            return new JsxClosingFragmentSyntax(_source, SpanFrom(start));
        }

        ConsumeJsxClosingTagStart();
        if (At(SyntaxKind.GreaterThanToken))
        {
            if (inExpressionContext)
            {
                ConsumeToken();
            }
            else
            {
                ConsumeTokenAndScanJsxToken();
            }
        }
        else if (At(SyntaxKind.EndOfFileToken))
        {
            malformed = true;
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "'</' expected.");
        }
        else
        {
            malformed = true;
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 17015, DiagnosticMessages.Format(17015));
            while (!At(SyntaxKind.GreaterThanToken) && !At(SyntaxKind.EndOfFileToken))
            {
                ConsumeToken();
            }

            if (At(SyntaxKind.GreaterThanToken))
            {
                ConsumeToken();
            }

            _diagnostics.ReportError(_source, new TextSpan(_lastEnd, 0), 17014, DiagnosticMessages.Format(17014));
        }

        return new JsxClosingFragmentSyntax(_source, SpanFrom(start));
    }

    private void ConsumeJsxClosingTagStart()
    {
        if (At(SyntaxKind.LessThanSlashToken))
        {
            NextToken();
            return;
        }

        if (At(SyntaxKind.LessThanToken) && PeekKind(1) == SyntaxKind.SlashToken)
        {
            NextToken();
            NextToken();
            return;
        }

        Expect(SyntaxKind.LessThanSlashToken, 1005, "'</' expected.");
    }

    private IReadOnlyList<ExpressionSyntax> ParseJsxChildren(
        JsxOpeningElementSyntax? openingTag,
        int? openingFragmentFullStart = null)
    {
        var children = new SyntaxListBuilder<ExpressionSyntax>();
        while (true)
        {
            if (!At(SyntaxKind.EndOfFileToken))
            {
                _hasBufferedNext = false;
                _scanner.ReScanJsxToken();
                _current = _scanner.Token;
            }

            if (At(SyntaxKind.EndOfFileToken) || At(SyntaxKind.LessThanSlashToken))
            {
                break;
            }

            var before = _current.Start;
            switch (_current.Kind)
            {
                case SyntaxKind.JsxText:
                case SyntaxKind.JsxTextAllWhiteSpaces:
                {
                    var textToken = _current;
                    _lastEnd = textToken.End;
                    _hasBufferedNext = false;
                    _scanner.ScanJsxToken();
                    _current = _scanner.Token;
                    children.Add(new JsxTextSyntax(_source, textToken.Span, textToken.Kind == SyntaxKind.JsxTextAllWhiteSpaces));
                    break;
                }
                case SyntaxKind.OpenBraceToken:
                    children.Add(ParseJsxExpression(inExpressionContext: false));
                    break;
                case SyntaxKind.LessThanToken:
                    children.Add(ParseJsxElementOrSelfClosingElementOrFragment(
                        inExpressionContext: false,
                        openingTag,
                        mustBeUnary: false));
                    break;
                default:
                    _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1003, DiagnosticMessages.Format(1003));
                    ConsumeTokenAndScanJsxToken();
                    break;
            }

            if (_current.Start == before && !At(SyntaxKind.EndOfFileToken) && !At(SyntaxKind.LessThanSlashToken))
            {
                NextToken();
            }

            if (openingTag is not null && children.Count > 0 &&
                children[^1] is JsxElementSyntax childElement &&
                !JsxTagNamesAreEquivalent(childElement.OpeningElement.TagName, childElement.ClosingElement.TagName) &&
                JsxTagNamesAreEquivalent(openingTag.TagName, childElement.ClosingElement.TagName))
            {
                break;
            }
        }

        if (At(SyntaxKind.EndOfFileToken))
        {
            if (openingTag is null)
            {
                // Provenance: pinned typescript-go internal/parser/parser.go parseJsxChild
                // reports TS17014 at the opening fragment's full start at EOF before the
                // closing-fragment parser reports the missing `</` sequence.
                if (openingFragmentFullStart is { } fragmentFullStart)
                {
                    _diagnostics.ReportError(
                        _source,
                        new TextSpan(fragmentFullStart, 0),
                        17014,
                        DiagnosticMessages.Format(17014));
                }

                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "'</' expected.");
            }
            else
            {
                var tag = GetJsxTagNameText(openingTag.TagName);
                _diagnostics.ReportError(_source, openingTag.TagName.Span, 17008, DiagnosticMessages.Format(17008, tag));
            }
        }

        return children.ToList();
    }

    private JsxExpressionSyntax ParseJsxExpression(bool inExpressionContext)
    {
        var start = _current.Start;
        if (At(SyntaxKind.OpenBraceToken))
        {
            NextToken();
        }
        else
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        }

        var isSpread = false;
        ExpressionSyntax? expression = null;
        if (!At(SyntaxKind.CloseBraceToken))
        {
            if (!inExpressionContext)
            {
                isSpread = Take(SyntaxKind.DotDotDotToken);
            }

            if (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                expression = ParseExpression();
            }
        }

        if (inExpressionContext)
        {
            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        }
        else if (At(SyntaxKind.CloseBraceToken))
        {
            ConsumeTokenAndScanJsxToken();
        }
        else
        {
            _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, DiagnosticMessages.Format(1005, "}"));
        }

        return new JsxExpressionSyntax(_source, SpanFrom(start), isSpread, expression);
    }

    private JsxAttributesSyntax ParseJsxAttributes()
    {
        var start = _current.Start;
        var properties = new SyntaxListBuilder<ObjectLiteralElementSyntax>();
        while (!At(SyntaxKind.GreaterThanToken) && !At(SyntaxKind.SlashToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var before = _current.Start;
            if (At(SyntaxKind.OpenBraceToken))
            {
                properties.Add(ParseJsxSpreadAttribute());
            }
            else if (_current.Kind == SyntaxKind.Identifier ||
                _current.Kind == SyntaxKind.PrivateIdentifier ||
                _current.Kind.IsKeyword())
            {
                properties.Add(ParseJsxAttribute());
            }
            else if (IsStartOfStatement())
            {
                // Mirrors parseListIndex/abortParsingListOrMoveToNextToken for
                // PCJsxAttributes: leave a token that belongs to an enclosing list
                // untouched so the surrounding expression list performs recovery.
                break;
            }
            else
            {
                // Mirrors isListElement/abortParsingListOrMoveToNextToken for PCJsxAttributes.
                _diagnostics.ReportError(_source, _current.Span, 1003, DiagnosticMessages.Format(1003));
                NextToken();
            }

            if (_current.Start == before && !At(SyntaxKind.GreaterThanToken) &&
                !At(SyntaxKind.SlashToken) && !At(SyntaxKind.EndOfFileToken))
            {
                NextToken();
            }
        }

        return new JsxAttributesSyntax(_source, SpanFrom(start), properties.ToList());
    }

    private JsxAttributeSyntax ParseJsxAttribute()
    {
        var start = _current.Start;
        var name = ParseJsxAttributeName();
        ExpressionSyntax? initializer = null;
        if (At(SyntaxKind.EqualsToken))
        {
            ConsumeTokenAndScanJsxAttributeValue();
            if (At(SyntaxKind.StringLiteral))
            {
                initializer = ParseLiteralExpression(allowNull: false);
            }
            else if (At(SyntaxKind.OpenBraceToken))
            {
                initializer = ParseJsxExpression(inExpressionContext: true);
            }
            else if (At(SyntaxKind.LessThanToken))
            {
                initializer = ParseJsxElementOrSelfClosingElementOrFragment(
                    inExpressionContext: true,
                    openingTag: null,
                    mustBeUnary: false);
            }
            else
            {
                _diagnostics.ReportError(_source, _current.Span, 1145, DiagnosticMessages.Format(1145));
            }
        }

        return new JsxAttributeSyntax(_source, SpanFrom(start), name, initializer);
    }

    private JsxSpreadAttributeSyntax ParseJsxSpreadAttribute()
    {
        var start = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        Expect(SyntaxKind.DotDotDotToken, 1005, "'...' expected.");
        var expression = ParseExpression();
        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new JsxSpreadAttributeSyntax(_source, SpanFrom(start), expression);
    }

    private NameSyntax ParseJsxAttributeName()
    {
        var start = _current.Start;
        ScanCurrentJsxIdentifier();
        var first = ParseJsxIdentifierName();
        if (Take(SyntaxKind.ColonToken))
        {
            ScanCurrentJsxIdentifier();
            var second = ParseJsxIdentifierName();
            return new JsxNamespacedNameSyntax(_source, SpanFrom(start), first, second);
        }

        return first;
    }

    private ExpressionSyntax ParseJsxElementName()
    {
        var start = _current.Start;
        var expression = ParseJsxTagName();
        if (expression is JsxNamespacedNameSyntax)
        {
            return expression;
        }

        while (Take(SyntaxKind.DotToken))
        {
            IdentifierNameSyntax right;
            if (At(SyntaxKind.PrivateIdentifier))
            {
                // Provenance: pinned typescript-go internal/parser/parser.go
                // parseJsxElementName -> parseRightSideOfDot with
                // allowPrivateIdentifiers: false consumes the private token and
                // reports a missing identifier immediately after it.
                var privateToken = ConsumeToken();
                var missingSpan = new TextSpan(privateToken.End, 0);
                _diagnostics.ReportError(_source, missingSpan, 1003, DiagnosticMessages.Format(1003));
                right = new IdentifierNameSyntax(_source, missingSpan);
            }
            else
            {
                right = ParseJsxIdentifierName();
            }

            expression = new PropertyAccessExpressionSyntax(_source, SpanFrom(start), expression, right);
        }

        return expression;
    }

    private ExpressionSyntax ParseJsxTagName()
    {
        var start = _current.Start;
        ScanCurrentJsxIdentifier();
        if (At(SyntaxKind.ThisKeyword))
        {
            var thisToken = ConsumeToken();
            if (!Take(SyntaxKind.ColonToken))
            {
                return new ThisExpressionSyntax(_source, thisToken.Span);
            }

            ScanCurrentJsxIdentifier();
            var namespacedName = ParseJsxIdentifierName();
            var thisName = new IdentifierNameSyntax(_source, thisToken.Span, isKeyword: true);
            return new JsxNamespacedNameSyntax(_source, SpanFrom(start), thisName, namespacedName);
        }

        var first = ParseJsxIdentifierName();
        if (Take(SyntaxKind.ColonToken))
        {
            ScanCurrentJsxIdentifier();
            var second = ParseJsxIdentifierName();
            return new JsxNamespacedNameSyntax(_source, SpanFrom(start), first, second);
        }

        return first;
    }

    private IdentifierNameSyntax ParseJsxIdentifierName()
    {
        if (_current.Kind == SyntaxKind.Identifier ||
            _current.Kind == SyntaxKind.PrivateIdentifier ||
            _current.Kind.IsKeyword())
        {
            if (_source.Slice(_current.Span).IndexOf((byte)'\\') >= 0)
            {
                _diagnostics.ReportError(
                    _source,
                    _current.Span,
                    17021,
                    DiagnosticMessages.Format(17021));
            }

            var token = ConsumeToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        return MissingIdentifier("Identifier");
    }

    private void ScanCurrentJsxIdentifier()
    {
        if (_current.Kind == SyntaxKind.Identifier ||
            _current.Kind == SyntaxKind.PrivateIdentifier ||
            _current.Kind.IsKeyword())
        {
            _hasBufferedNext = false;
            _scanner.ScanJsxIdentifier();
            _current = _scanner.Token;
        }
    }

    private static bool JsxTagNamesAreEquivalent(ExpressionSyntax left, ExpressionSyntax right) =>
        string.Equals(GetJsxTagNameText(left), GetJsxTagNameText(right), StringComparison.Ordinal);

    private static string GetJsxTagNameText(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.Value,
        IdentifierExpressionSyntax name => name.Value,
        JsxNamespacedNameSyntax namespaced => $"{namespaced.Namespace.Value}:{namespaced.Name.Value}",
        PropertyAccessExpressionSyntax access => $"{GetJsxTagNameText(access.Expression)}.{access.Name.Value}",
        ThisExpressionSyntax => "this",
        _ => expression.Text,
    };

    private Token ConsumeTokenAndScanJsxToken()
    {
        var token = _current;
        _lastEnd = token.End;
        _hasBufferedNext = false;
        _scanner.ScanJsxToken();
        _current = _scanner.Token;
        return token;
    }

    private Token ConsumeTokenAndScanJsxAttributeValue()
    {
        var token = _current;
        _lastEnd = token.End;
        _hasBufferedNext = false;
        _scanner.ScanJsxAttributeValue();
        _current = _scanner.Token;
        return token;
    }

    private IdentifierNameSyntax ParsePrivateIdentifierName()
    {
        if (At(SyntaxKind.PrivateIdentifier))
        {
            return new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: false);
        }

        return MissingIdentifier("private identifier");
    }

    private IdentifierNameSyntax MissingIdentifier(string expected, bool reportError = true)
    {
        var token = reportError
            ? AddMissingToken(SyntaxKind.Identifier, $"{expected} expected.")
            : new Token(SyntaxKind.Identifier, _current.Start, _current.Start, _current.Start, false);
        return new IdentifierNameSyntax(_source, token.Span);
    }

    private Token AddMissingToken(SyntaxKind kind, string message, int code = 1003)
    {
        var position = _current.Start;
        // Provenance: pinned typescript-go internal/parser/parser.go
        // parseExpectedWithDiagnostic -> parseErrorAtCurrentToken uses the current
        // token range (zero-width only for EOF), not an always-empty span.
        _diagnostics.ReportError(_source, _current.Span, code, message);
        return new Token(kind, position, position, position, false);
    }

    private Token Expect(SyntaxKind kind, int code, string message)
    {
        if (At(kind))
        {
            return ConsumeToken();
        }

        var position = _current.Start;
        _diagnostics.ReportError(_source, new TextSpan(position, 0), code, message);
        return new Token(kind, position, position, position, false);
    }

    private void ExpectGreaterThan()
    {
        Expect(SyntaxKind.GreaterThanToken, 1005, "'>' expected.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Take(SyntaxKind kind)
    {
        if (!At(kind))
        {
            return false;
        }

        NextToken();
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Token ConsumeToken()
    {
        var token = _current;
        _lastEnd = token.End;
        NextToken();
        return token;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Token ConsumeIdentifierToken()
    {
        // Provenance: pinned typescript-go Parser.createIdentifierWithDiagnostic consumes
        // identifier-or-keyword tokens via nextTokenWithoutCheck. A keyword spelling with
        // an escape is valid in identifier/name positions; TS1260 is only produced when
        // the token is consumed as a grammar keyword or modifier.
        var token = _current;
        _lastEnd = token.End;
        AdvanceToken();
        return token;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MatchSemicolon()
    {
        if (At(SyntaxKind.SemicolonToken))
        {
            ConsumeToken();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MatchSemicolonOrComma()
    {
        if (At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CommaToken))
        {
            ConsumeToken();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void NextToken()
    {
        if (_current.Kind.IsKeyword() && _current.ContainsEscape)
        {
            _diagnostics.ReportError(_source, _current.Span, 1260, DiagnosticMessages.Format(1260));
        }

        AdvanceToken();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AdvanceToken()
    {
        if (_hasBufferedNext)
        {
            _hasBufferedNext = false;
            _scanner.RestoreState(_bufferedNextState);
            _current = _bufferedNext;
            return;
        }

        _scanner.NextToken();
        _current = _scanner.Token;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool At(SyntaxKind kind) => _current.Kind == kind;

    private Token PeekToken(int offset)
    {
        if (offset <= 0)
        {
            return _current;
        }

        if (offset == 1 && _hasBufferedNext)
        {
            return _bufferedNext;
        }

        var state = CaptureState();
        var canBuffer = offset == 1;
        var buffered = false;
        var bufferedToken = default(Token);
        var bufferedState = default(ScannerState);
        try
        {
            var reportsBefore = _diagnostics.ReportCount;
            var result = _current;
            for (var i = 0; i < offset; i++)
            {
                _scanner.NextToken();
                result = _scanner.Token;
                if (result.Kind == SyntaxKind.EndOfFileToken)
                {
                    break;
                }
            }

            if (canBuffer && _diagnostics.ReportCount == reportsBefore)
            {
                buffered = true;
                bufferedToken = result;
                bufferedState = _scanner.CaptureState();
            }

            return result;
        }
        finally
        {
            RestoreStateCore(state);
            if (buffered)
            {
                _hasBufferedNext = true;
                _bufferedNext = bufferedToken;
                _bufferedNextState = bufferedState;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SyntaxKind PeekKind(int offset) => PeekToken(offset).Kind;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsIdentifierToken(SyntaxKind kind) => kind.IsIdentifierKind();

    // Mirrors the pinned parser's isIdentifier(): `await` and `yield` are keywords, not
    // identifiers, while their respective context flags are active.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsIdentifier(SyntaxKind kind) => kind.IsIdentifierKind() &&
        !(kind == SyntaxKind.AwaitKeyword && _awaitContext) &&
        !(kind == SyntaxKind.YieldKeyword && _inGenerator);

    // Mirrors the pinned parser's isAwaitExpression(): `await` is always an await
    // expression inside an [Await] context, and otherwise only when followed on the
    // same line by an identifier, keyword, or literal.
    private bool IsAwaitExpression()
    {
        if (!At(SyntaxKind.AwaitKeyword))
        {
            return false;
        }

        if (_awaitContext)
        {
            return true;
        }

        var next = PeekToken(1);
        return !next.PrecedingLineBreak &&
            (next.Kind == SyntaxKind.Identifier || next.Kind.IsKeyword() ||
             next.Kind is SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral or SyntaxKind.StringLiteral);
    }

    private bool CanParseSemicolon() =>
        At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.EndOfFileToken) || _current.PrecedingLineBreak;

    private bool TryParseSemicolon()
    {
        if (!CanParseSemicolon())
        {
            return false;
        }

        if (At(SyntaxKind.SemicolonToken))
        {
            ConsumeToken();
        }

        return true;
    }

    private void ParseSemicolon()
    {
        if (!TryParseSemicolon())
        {
            Expect(SyntaxKind.SemicolonToken, 1005, "';' expected.");
        }
    }

    // Mirrors the pinned parser's isUsingDeclaration / isAwaitUsingDeclaration
    // lookahead. A bare 'using' remains an identifier unless a binding identifier
    // or object binding pattern follows on the same line.
    private bool IsUsingDeclarationAt(int offset, bool disallowOf)
    {
        if (PeekKind(offset) != SyntaxKind.UsingKeyword)
        {
            return false;
        }

        var next = PeekToken(offset + 1);
        if (next.PrecedingLineBreak)
        {
            return false;
        }

        if (disallowOf && next.Kind == SyntaxKind.OfKeyword)
        {
            var afterOf = PeekToken(offset + 2);
            return afterOf.Kind is SyntaxKind.EqualsToken or SyntaxKind.SemicolonToken or SyntaxKind.ColonToken;
        }

        return IsIdentifierToken(next.Kind) || next.Kind == SyntaxKind.OpenBraceToken;
    }

    private bool IsAwaitUsingDeclarationAt(int offset, bool disallowOf) =>
        PeekKind(offset) == SyntaxKind.AwaitKeyword &&
        PeekKind(offset + 1) == SyntaxKind.UsingKeyword &&
        IsUsingDeclarationAt(offset + 1, disallowOf);

    private static bool IsPropertyNameStart(SyntaxKind kind) => kind == SyntaxKind.Identifier ||
        kind == SyntaxKind.PrivateIdentifier || kind is SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral ||
        kind == SyntaxKind.OpenBracketToken || kind.IsKeyword();

    private static bool IsLiteralPropertyName(SyntaxKind kind) =>
        kind is SyntaxKind.Identifier or SyntaxKind.PrivateIdentifier or SyntaxKind.StringLiteral or
            SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral || kind.IsKeyword();

    private static bool IsModifierKind(SyntaxKind kind) => kind is
        SyntaxKind.AbstractKeyword or SyntaxKind.AccessorKeyword or SyntaxKind.AsyncKeyword or
        SyntaxKind.ConstKeyword or SyntaxKind.DeclareKeyword or SyntaxKind.DefaultKeyword or
        SyntaxKind.ExportKeyword or SyntaxKind.InKeyword or SyntaxKind.PrivateKeyword or
        SyntaxKind.ProtectedKeyword or SyntaxKind.PublicKeyword or SyntaxKind.ReadonlyKeyword or
        SyntaxKind.OutKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.StaticKeyword;

    private static bool IsClassMemberModifier(SyntaxKind kind) => kind is
        SyntaxKind.ExportKeyword or SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword or
        SyntaxKind.ReadonlyKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.StaticKeyword or
        SyntaxKind.AccessorKeyword;

    // Mirrors isStartOfParameter(false) / isStartOfType(inStartOfParameter: true) from
    // internal/parser/parser.go.
    private bool IsStartOfParameter() => _current.Kind is
        SyntaxKind.DotDotDotToken or SyntaxKind.OpenBraceToken or SyntaxKind.OpenBracketToken or
        SyntaxKind.PrivateIdentifier or SyntaxKind.AtToken or
        SyntaxKind.AnyKeyword or SyntaxKind.UnknownKeyword or SyntaxKind.StringKeyword or SyntaxKind.NumberKeyword or
        SyntaxKind.BigIntKeyword or SyntaxKind.BooleanKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.SymbolKeyword or
        SyntaxKind.UniqueKeyword or SyntaxKind.VoidKeyword or SyntaxKind.UndefinedKeyword or SyntaxKind.NullKeyword or
        SyntaxKind.ThisKeyword or SyntaxKind.TypeOfKeyword or SyntaxKind.NeverKeyword or SyntaxKind.LessThanToken or
        SyntaxKind.BarToken or SyntaxKind.AmpersandToken or SyntaxKind.NewKeyword or SyntaxKind.StringLiteral or
        SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or
        SyntaxKind.ObjectKeyword or SyntaxKind.AsteriskToken or SyntaxKind.QuestionToken or SyntaxKind.ExclamationToken or
        SyntaxKind.InferKeyword or SyntaxKind.ImportKeyword or SyntaxKind.AssertsKeyword or
        SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.TemplateHead ||
        IsIdentifierToken(_current.Kind) || IsModifierKind(_current.Kind);

    private static string UnquoteSimpleString(string text) =>
        text.Length >= 2 && text[0] == text[^1] && text[0] is '\'' or '"' ? text[1..^1] : text;

    private void ReScanGreaterThanToken()
    {
        _hasBufferedNext = false;
        _scanner.ReScanGreaterThanToken();
        _current = _scanner.Token;
    }

    private void ReScanLessThanToken()
    {
        _hasBufferedNext = false;
        _scanner.ReScanLessThanToken();
        _current = _scanner.Token;
    }

    private SyntaxKind ReScanSlashToken()
    {
        _hasBufferedNext = false;
        var kind = _scanner.ReScanSlashToken(reportErrors: true);
        _current = _scanner.Token;
        return kind;
    }

    private SyntaxKind ReScanTemplateToken(bool isTaggedTemplate)
    {
        _hasBufferedNext = false;
        var kind = _scanner.ReScanTemplateToken(isTaggedTemplate);
        _current = _scanner.Token;
        return kind;
    }

    private bool LooksLikeCallTypeArguments() =>
        LooksLikeTypeArguments(static token => token.Kind is SyntaxKind.OpenParenToken or
            SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.TemplateHead);

    private bool LooksLikeOptionalCallTypeArguments()
    {
        if (!At(SyntaxKind.QuestionDotToken) || PeekKind(1) != SyntaxKind.LessThanToken)
        {
            return false;
        }

        var state = CaptureState();
        try
        {
            NextToken();
            return LooksLikeTypeArguments(static token => token.Kind == SyntaxKind.OpenParenToken);
        }
        finally
        {
            RestoreState(state);
        }
    }

    private bool LooksLikeInstantiationExpressionTypeArguments() =>
        LooksLikeTypeArguments(static token => CanFollowTypeArgumentsInExpression(token));

    // Mirrors canFollowTypeArgumentsInExpression in internal/parser/parser.go. It prefers
    // type-argument interpretation for calls/templates, after line breaks, before binary
    // operators (except the ambiguous +, -, <, and > forms), and before tokens that cannot
    // start an expression. This covers standalone instantiation expressions used as call
    // arguments, assignments, array elements, conditional branches, and return values.
    private static bool CanFollowTypeArgumentsInExpression(Token token)
    {
        switch (token.Kind)
        {
            case SyntaxKind.OpenParenToken or SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.TemplateHead:
                return true;
            case SyntaxKind.LessThanToken or SyntaxKind.GreaterThanToken or SyntaxKind.PlusToken or SyntaxKind.MinusToken:
                return false;
        }

        return token.PrecedingLineBreak ||
            GetBinaryPrecedence(token.Kind) >= 0 ||
            !IsStartOfExpressionKind(token.Kind);
    }

    private bool LooksLikeTypeArguments(Func<Token, bool> follower)
    {
        if (!At(SyntaxKind.LessThanToken) || _current.PrecedingLineBreak)
        {
            return false;
        }

        var state = CaptureState();
        var reportsBefore = _diagnostics.ReportCount;
        try
        {
            // A raw token-balance scan cannot distinguish generic arguments from chained
            // comparisons when a later `>` is followed by `(`. Parse the candidate list
            // speculatively with the real type grammar and accept it only when every token
            // belongs to a valid type argument list.
            NextToken();
            if (At(SyntaxKind.GreaterThanToken) || At(SyntaxKind.EndOfFileToken))
            {
                return false;
            }

            var count = 0;
            while (true)
            {
                var before = _current.Start;
                ParseType();
                count++;
                if (_diagnostics.ReportCount != reportsBefore)
                {
                    return false;
                }

                if (!At(SyntaxKind.CommaToken))
                {
                    break;
                }

                NextToken();
                if (At(SyntaxKind.GreaterThanToken) || At(SyntaxKind.EndOfFileToken) || _current.Start == before)
                {
                    return false;
                }
            }

            if (count == 0 || !At(SyntaxKind.GreaterThanToken))
            {
                return false;
            }

            // The expression parser rescans a closing '>' into >> / >= etc. when those
            // bytes are adjacent. Such a token is a binary operator, not a type-argument
            // terminator, so do not commit to the speculative generic parse.
            var closingEnd = _current.End;
            if ((uint)closingEnd < (uint)_source.Length && _source[closingEnd] is (byte)'>' or (byte)'=')
            {
                return false;
            }

            NextToken();
            return _diagnostics.ReportCount == reportsBefore && follower(_current);
        }
        finally
        {
            RestoreState(state);
        }
    }

    private TemplateExpressionSyntax ParseTemplateExpression(bool isTaggedTemplate)
    {
        if (!isTaggedTemplate && _current.ContainsInvalidEscape)
        {
            ReScanTemplateToken(isTaggedTemplate: false);
        }

        var start = _current.Start;
        var head = CreateTemplateLiteralToken(ConsumeToken());
        var spans = new SyntaxListBuilder<TemplateSpanSyntax>();
        while (true)
        {
            var expression = ParseExpressionAllowIn();
            if (!At(SyntaxKind.CloseBraceToken))
            {
                _diagnostics.ReportError(_source, new TextSpan(_current.Start, 0), 1005, "'}' expected.");
                var missingTail = new TemplateLiteralTokenSyntax(_source, new TextSpan(_current.Start, 0), SyntaxKind.TemplateTail);
                spans.Add(new TemplateSpanSyntax(_source, SpanFrom(expression.Span.Start), expression, missingTail));
                break;
            }

            ReScanTemplateToken(isTaggedTemplate);
            var literal = CreateTemplateLiteralToken(ConsumeToken());
            spans.Add(new TemplateSpanSyntax(_source, TextSpan.FromBounds(expression.Span.Start, literal.Span.End), expression, literal));
            if (literal.Kind == SyntaxKind.TemplateTail)
            {
                break;
            }
        }

        return new TemplateExpressionSyntax(_source, SpanFrom(start), head, spans.ToList());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ParserState CaptureState()
    {
        _diagnostics.BeginSpeculative();
        return new(_scanner.CaptureState(), _current, _lastEnd, _importTypes?.Count ?? 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RestoreState(ParserState state)
    {
        _hasBufferedNext = false;
        RestoreStateCore(state);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RestoreStateCore(ParserState state)
    {
        _scanner.RestoreState(state.ScannerState);
        _current = state.Current;
        _lastEnd = state.LastEnd;
        TrimImportTypes(state.ImportTypeCount);
        _diagnostics.EndSpeculative();
    }

    private void TrimImportTypes(int count)
    {
        if (_importTypes is { } importTypes && importTypes.Count > count)
        {
            importTypes.RemoveRange(count, importTypes.Count - count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private TextSpan SpanFrom(int start) => new(start, Math.Max(0, _lastEnd - start));

    private static (bool IsExternalModule, bool HasExport) GetTopLevelModuleFlags(SyntaxNode node)
    {
        switch (node.Kind)
        {
            case SyntaxKind.ImportDeclaration:
                return (true, false);
            case SyntaxKind.ImportEqualsDeclaration:
            {
                // Mirrors internal/ast/parseoptions.go isAnExternalModuleIndicatorNode:
                // an import-equals declaration only marks the file as an external module
                // when it has an export modifier or an ExternalModuleReference.
                var importEquals = (ImportEqualsDeclarationSyntax)node;
                var hasExport = (importEquals.Modifiers & SyntaxModifiers.Export) != 0;
                return (hasExport || importEquals.ModuleReference is ExternalModuleReferenceSyntax, hasExport);
            }
            case SyntaxKind.ExportDeclaration:
            case SyntaxKind.ExportAssignment:
            case SyntaxKind.NamespaceExportDeclaration:
                return (true, true);
            case SyntaxKind.InterfaceDeclaration:
                return ExportedDeclarationFlags(((InterfaceDeclarationSyntax)node).Modifiers);
            case SyntaxKind.TypeAliasDeclaration:
                return ExportedDeclarationFlags(((TypeAliasDeclarationSyntax)node).Modifiers);
            case SyntaxKind.VariableStatement:
                return ExportedDeclarationFlags(((VariableStatementSyntax)node).Modifiers);
            case SyntaxKind.FunctionDeclaration:
                return ExportedDeclarationFlags(((FunctionDeclarationSyntax)node).Modifiers);
            case SyntaxKind.ClassDeclaration:
                return ExportedDeclarationFlags(((ClassDeclarationSyntax)node).Modifiers);
            case SyntaxKind.EnumDeclaration:
                return ExportedDeclarationFlags(((EnumDeclarationSyntax)node).Modifiers);
            case SyntaxKind.ModuleDeclaration:
                return ExportedDeclarationFlags(((ModuleDeclarationSyntax)node).Modifiers);
            default:
                return (false, false);
        }
    }

    private static (bool IsExternalModule, bool HasExport) ExportedDeclarationFlags(SyntaxModifiers modifiers) =>
        (modifiers & SyntaxModifiers.Export) != 0 ? (true, true) : (false, false);

    private static bool IsAssignmentOperator(SyntaxKind kind) => kind is
        SyntaxKind.EqualsToken or SyntaxKind.PlusEqualsToken or SyntaxKind.MinusEqualsToken or SyntaxKind.AsteriskEqualsToken or
        SyntaxKind.AsteriskAsteriskEqualsToken or SyntaxKind.SlashEqualsToken or SyntaxKind.PercentEqualsToken or
        SyntaxKind.LessThanLessThanEqualsToken or SyntaxKind.GreaterThanGreaterThanEqualsToken or SyntaxKind.GreaterThanGreaterThanGreaterThanEqualsToken or
        SyntaxKind.AmpersandEqualsToken or SyntaxKind.BarEqualsToken or SyntaxKind.CaretEqualsToken or
        SyntaxKind.AmpersandAmpersandEqualsToken or SyntaxKind.BarBarEqualsToken or SyntaxKind.QuestionQuestionEqualsToken;

    private static int GetBinaryPrecedence(SyntaxKind kind) => kind switch
    {
        // Provenance: pinned typescript-go internal/ast/precedence.go defines
        // OperatorPrecedenceCoalesce = OperatorPrecedenceLogicalOR so mixed `??`/`||`
        // chains parse left-associatively and the checker can diagnose each adjacency.
        SyntaxKind.QuestionQuestionToken => 2,
        SyntaxKind.BarBarToken => 2,
        SyntaxKind.AmpersandAmpersandToken => 3,
        SyntaxKind.BarToken => 4,
        SyntaxKind.CaretToken => 5,
        SyntaxKind.AmpersandToken => 6,
        SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken => 7,
        SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword => 8,
        SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken => 9,
        SyntaxKind.PlusToken or SyntaxKind.MinusToken => 10,
        SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken => 11,
        SyntaxKind.AsteriskAsteriskToken => 12,
        _ => -1,
    };

    private readonly record struct ParserState(ScannerState ScannerState, Token Current, int LastEnd, int ImportTypeCount);

    private readonly record struct ParsedModifier(SyntaxKind Kind, SyntaxModifiers Flag, TextSpan Span);

    private sealed record CombinedDeclareAsyncModifierSpans(TextSpan DeclareSpan, TextSpan AsyncSpan);

    // Most declaration and member modifier lists contain one to three entries. Keep those
    // entries inline in the caller frame so validation does not allocate and grow a List<T>.
    private struct ParsedModifierList
    {
        private ParsedModifier _first;
        private ParsedModifier _second;
        private ParsedModifier _third;
        private List<ParsedModifier>? _overflow;
        private int _count;

        public readonly int Count => _count;

        public readonly ParsedModifier this[int index] => index switch
        {
            0 => _first,
            1 => _second,
            2 => _third,
            _ => _overflow![index],
        };

        public void Add(ParsedModifier modifier)
        {
            switch (_count)
            {
                case 0:
                    _first = modifier;
                    break;
                case 1:
                    _second = modifier;
                    break;
                case 2:
                    _third = modifier;
                    break;
                default:
                    if (_overflow is null)
                    {
                        _overflow = new List<ParsedModifier>(4) { _first, _second, _third };
                    }

                    _overflow.Add(modifier);
                    break;
            }

            _count++;
        }
    }

    private enum ModifierParentKind
    {
        ModuleOrSource,
        ClassLike,
        TypeMember,
        Parameter,
    }

    private readonly record struct ModifierParseResult(
        SyntaxModifiers Modifiers,
        IReadOnlyList<DecoratorSyntax> Decorators,
        TextSpan? FirstModifierSpan = null,
        TextSpan? FirstNonAsyncModifierSpan = null,
        TextSpan? FirstNonAbstractModifierSpan = null,
        TextSpan? FirstModifierOrDecoratorSpan = null);

    // Mirrors the pinned parser's diagnostic deduplication in parseErrorAtRange:
    // another diagnostic at the exact previous position is suppressed. Speculative
    // lookahead also discards scanner/parser diagnostics until the state is restored.
    private sealed class DiagnosticSink
    {
        private readonly DiagnosticBag _bag;
        private bool _hasLastPosition;
        private int _lastPosition;
        private int _speculativeDepth;

        public int ReportCount { get; private set; }

        public int Count => _bag.Count;

        public DiagnosticSink(DiagnosticBag bag)
        {
            _bag = bag;
            if (bag.Diagnostics.Count > 0)
            {
                _hasLastPosition = true;
                _lastPosition = bag.Diagnostics[^1].Span.Start;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginSpeculative() => _speculativeDepth++;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EndSpeculative()
        {
            if (_speculativeDepth > 0)
            {
                _speculativeDepth--;
            }
        }

        public void ReportError(SourceText source, TextSpan span, int code, string message)
        {
            ReportCount++;
            if (_speculativeDepth > 0)
            {
                return;
            }

            if (_hasLastPosition && _lastPosition == span.Start)
            {
                return;
            }

            _bag.ReportError(source, span, code, message);
            _hasLastPosition = true;
            _lastPosition = span.Start;
        }
    }

}

