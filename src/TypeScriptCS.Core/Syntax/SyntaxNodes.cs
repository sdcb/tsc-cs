using System.Runtime.CompilerServices;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

[Flags]
public enum SyntaxModifiers
{
    None = 0,
    Export = 1 << 0,
    Default = 1 << 1,
    Declare = 1 << 2,
    Abstract = 1 << 3,
    Async = 1 << 4,
    Public = 1 << 5,
    Private = 1 << 6,
    Protected = 1 << 7,
    Readonly = 1 << 8,
    Static = 1 << 9,
    Const = 1 << 10,
    Override = 1 << 11,
    Accessor = 1 << 12,
    In = 1 << 13,
    Out = 1 << 14,
}

public enum AccessorKind
{
    None,
    Get,
    Set,
}

public abstract class SyntaxNode
{
    private const byte HasDecoratorsFlag = 1 << 0;
    private static readonly ConditionalWeakTable<SyntaxNode, IReadOnlyList<DecoratorSyntax>> DecoratorLists = new();
    private byte _flags;

    protected const byte DerivedFlag1 = 1 << 1;
    protected const byte DerivedFlag2 = 1 << 2;

    protected SyntaxNode(SyntaxKind kind, SourceText source, TextSpan span)
    {
        Kind = kind;
        Source = source;
        Span = span;
    }

    public SyntaxKind Kind { get; }

    public SourceText Source { get; }

    public TextSpan Span { get; }

    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    public override int GetHashCode()
    {
        var hash = Source.IdentityHashCode;
        hash = unchecked(hash * 397 ^ (int)Kind);
        hash = unchecked(hash * 397 ^ Span.Start);
        return unchecked(hash * 397 ^ Span.Length);
    }

    public virtual string Text => Source.ToString(Span);

    // Decorators are kept separate from SyntaxModifiers because almost every node has
    // none. Keeping the rare list out of the node shrinks every syntax allocation; the
    // flag keeps the common HasDecorators check allocation- and lookup-free.
    public IReadOnlyList<DecoratorSyntax> Decorators
    {
        get => HasFlag(HasDecoratorsFlag) && DecoratorLists.TryGetValue(this, out var decorators)
            ? decorators
            : [];
        internal set
        {
            if (value.Count == 0)
            {
                SetFlag(HasDecoratorsFlag, false);
                return;
            }

            DecoratorLists.AddOrUpdate(this, value);
            SetFlag(HasDecoratorsFlag, true);
        }
    }

    public bool HasDecorators => HasFlag(HasDecoratorsFlag);

    protected bool HasFlag(byte flag) => (_flags & flag) != 0;

    protected void SetFlag(byte flag, bool enabled) => _flags = enabled
        ? (byte)(_flags | flag)
        : (byte)(_flags & ~flag);
}

public abstract class NameSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : ExpressionSyntax(kind, source, span)
{
    public override string Value => Text;
}

public sealed class IdentifierNameSyntax : NameSyntax
{
    private string? _decodedText;

    public IdentifierNameSyntax(SourceText source, TextSpan span, bool isKeyword = false)
        : base(SyntaxKind.Identifier, source, span)
    {
        SetFlag(DerivedFlag1, isKeyword);
    }

    public bool IsKeyword => HasFlag(DerivedFlag1);
    public override string Text => Value;
    public override string Value => _decodedText ??= DecodeIdentifierValue(Source.ToString(Span));

    internal static string DecodeIdentifierValue(string text)
    {
        if (text.IndexOf('\\') < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            if (text[index] != '\\' ||
                !TryReadUnicodeEscape(text, ref index, out var codePoint))
            {
                builder.Append(text[index++]);
                continue;
            }

            if (codePoint is >= 0xD800 and <= 0xDBFF &&
                index < text.Length &&
                text[index] == '\\')
            {
                var nextIndex = index;
                if (TryReadUnicodeEscape(text, ref nextIndex, out var lowCodePoint) &&
                    lowCodePoint is >= 0xDC00 and <= 0xDFFF)
                {
                    codePoint = 0x10000 + ((codePoint - 0xD800) << 10) + (lowCodePoint - 0xDC00);
                    index = nextIndex;
                }
            }

            if (codePoint <= 0xFFFF)
            {
                builder.Append((char)codePoint);
            }
            else
            {
                builder.Append(char.ConvertFromUtf32(codePoint));
            }
        }

        return builder.ToString();
    }

    private static bool TryReadUnicodeEscape(string text, ref int index, out int codePoint)
    {
        codePoint = 0;
        if (index + 2 >= text.Length || text[index] != '\\' || text[index + 1] != 'u')
        {
            return false;
        }

        var cursor = index + 2;
        if (text[cursor] == '{')
        {
            cursor++;
            var digits = 0;
            while (cursor < text.Length)
            {
                if (text[cursor] == '}')
                {
                    if (digits == 0 || codePoint > 0x10FFFF)
                    {
                        return false;
                    }

                    index = cursor + 1;
                    return true;
                }

                var value = HexValue(text[cursor]);
                if (value < 0 || digits >= 6)
                {
                    return false;
                }

                codePoint = codePoint * 16 + value;
                digits++;
                cursor++;
            }

            return false;
        }

        if (cursor + 4 > text.Length)
        {
            return false;
        }

        for (var offset = 0; offset < 4; offset++)
        {
            var value = HexValue(text[cursor + offset]);
            if (value < 0)
            {
                return false;
            }

            codePoint = codePoint * 16 + value;
        }

        index = cursor + 4;
        return true;
    }

    private static int HexValue(char value) =>
        value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'f' => value - 'a' + 10,
            >= 'A' and <= 'F' => value - 'A' + 10,
            _ => -1,
        };
}

public sealed class LiteralNameSyntax(SourceText source, TextSpan span, SyntaxKind kind)
    : NameSyntax(kind, source, span)
{
    private string? _decodedText;

    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public sealed class ComputedPropertyNameSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : NameSyntax(SyntaxKind.ComputedPropertyName, source, span)
{
    private string? _decodedText;

    public ExpressionSyntax Expression { get; } = expression;
    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public sealed class QualifiedNameSyntax(SourceText source, TextSpan span, NameSyntax left, IdentifierNameSyntax right)
    : NameSyntax(SyntaxKind.QualifiedName, source, span)
{
    private string? _decodedText;

    public NameSyntax Left { get; } = left;
    public IdentifierNameSyntax Right { get; } = right;
    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public sealed class DecoratorSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : SyntaxNode(SyntaxKind.Decorator, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class BindingElementSyntax(
    SourceText source,
    TextSpan span,
    NameSyntax? propertyName,
    NameSyntax name,
    bool isRest,
    ExpressionSyntax? initializer)
    : SyntaxNode(SyntaxKind.BindingElement, source, span)
{
    public NameSyntax? PropertyName { get; } = propertyName;
    public NameSyntax Name { get; } = name;
    public bool IsRest { get; } = isRest;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class ObjectBindingPatternSyntax(
    SourceText source,
    TextSpan span,
    IReadOnlyList<BindingElementSyntax> elements,
    TextSpan? trailingCommaSpan = null)
    : NameSyntax(SyntaxKind.ObjectBindingPattern, source, span)
{
    private string? _decodedText;

    public IReadOnlyList<BindingElementSyntax> Elements { get; } = elements;
    public TextSpan? TrailingCommaSpan { get; } = trailingCommaSpan;
    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public sealed class ArrayBindingPatternSyntax(
    SourceText source,
    TextSpan span,
    IReadOnlyList<BindingElementSyntax> elements,
    TextSpan? trailingCommaSpan = null)
    : NameSyntax(SyntaxKind.ArrayBindingPattern, source, span)
{
    private string? _decodedText;

    public IReadOnlyList<BindingElementSyntax> Elements { get; } = elements;
    public TextSpan? TrailingCommaSpan { get; } = trailingCommaSpan;
    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public abstract class StatementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public abstract class ExpressionSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span)
{
    public virtual string Value => Text;
}

public abstract class TypeSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public abstract class TypeElementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public sealed class SourceFileSyntax(
    SourceText source,
    IReadOnlyList<StatementSyntax> statements,
    bool isExternalModule,
    bool hasAnyExport,
    IReadOnlyList<CommentDirective>? commentDirectives = null,
    bool isNoCheck = false)
    : SyntaxNode(SyntaxKind.SourceFile, source, new TextSpan(0, source.Length))
{
    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
    public bool IsExternalModule { get; } = isExternalModule;
    public bool HasAnyExport { get; } = hasAnyExport;
    public IReadOnlyList<CommentDirective> CommentDirectives { get; } = commentDirectives ?? [];
    public bool IsNoCheck { get; } = isNoCheck;
    internal IReadOnlyList<ImportTypeSyntax> ImportTypes { get; init; } = [];
}

public sealed class TypeParameterSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    TypeSyntax? constraint,
    TypeSyntax? @default)
    : SyntaxNode(SyntaxKind.TypeParameter, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public TypeSyntax? Constraint { get; } = constraint;
    public TypeSyntax? Default { get; } = @default;
}

public sealed class InterfaceDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<TypeSyntax> extends,
    IReadOnlyList<TypeElementSyntax> members)
    : StatementSyntax(SyntaxKind.InterfaceDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<TypeSyntax> Extends { get; } = extends;
    public IReadOnlyList<TypeElementSyntax> Members { get; } = members;
}

public sealed class TypeAliasDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    TypeSyntax type)
    : StatementSyntax(SyntaxKind.TypeAliasDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public TypeSyntax Type { get; } = type;
}

public sealed class VariableStatementSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    VariableDeclarationListSyntax declarationList)
    : StatementSyntax(SyntaxKind.VariableStatement, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public VariableDeclarationListSyntax DeclarationList { get; } = declarationList;
}

public sealed class VariableDeclarationListSyntax(
    SourceText source,
    TextSpan span,
    SyntaxKind declarationKind,
    IReadOnlyList<VariableDeclarationSyntax> declarations,
    bool isAwaitUsing = false)
    : SyntaxNode(SyntaxKind.VariableDeclarationList, source, span)
{
    public SyntaxKind DeclarationKind { get; } = declarationKind;
    public IReadOnlyList<VariableDeclarationSyntax> Declarations { get; } = declarations;
    public bool IsAwaitUsing { get; } = isAwaitUsing;
    public bool IsUsing => DeclarationKind == SyntaxKind.UsingKeyword;
}

public sealed class VariableDeclarationSyntax : SyntaxNode
{
    public VariableDeclarationSyntax(
        SourceText source,
        TextSpan span,
        NameSyntax name,
        bool hasExclamation,
        TypeSyntax? type,
        ExpressionSyntax? initializer)
        : base(SyntaxKind.VariableDeclaration, source, span)
    {
        Name = name;
        Type = type;
        Initializer = initializer;
        SetFlag(DerivedFlag2, hasExclamation);
    }

    public NameSyntax Name { get; }
    public bool HasExclamation => HasFlag(DerivedFlag2);
    public TypeSyntax? Type { get; }
    public ExpressionSyntax? Initializer { get; }
}

public sealed class ParameterSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isRest,
    NameSyntax name,
    bool isOptional,
    TypeSyntax? type,
    ExpressionSyntax? initializer,
    TextSpan? trailingCommaSpan = null)
    : SyntaxNode(SyntaxKind.Parameter, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public bool IsRest { get; } = isRest;
    public NameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public TypeSyntax? Type { get; } = type;
    public ExpressionSyntax? Initializer { get; } = initializer;
    public TextSpan? TrailingCommaSpan { get; } = trailingCommaSpan;
}

public sealed class FunctionDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isGenerator,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : StatementSyntax(SyntaxKind.FunctionDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public bool IsGenerator { get; } = isGenerator;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class BlockSyntax(SourceText source, TextSpan span, IReadOnlyList<StatementSyntax> statements)
    : StatementSyntax(SyntaxKind.Block, source, span)
{
    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
}

public sealed class ExpressionStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : StatementSyntax(SyntaxKind.ExpressionStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class ReturnStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax? expression)
    : StatementSyntax(SyntaxKind.ReturnStatement, source, span)
{
    public ExpressionSyntax? Expression { get; } = expression;
}

public sealed class IfStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, StatementSyntax thenStatement, StatementSyntax? elseStatement)
    : StatementSyntax(SyntaxKind.IfStatement, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public StatementSyntax ThenStatement { get; } = thenStatement;
    public StatementSyntax? ElseStatement { get; } = elseStatement;
}

public sealed class WhileStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, StatementSyntax statement)
    : StatementSyntax(SyntaxKind.WhileStatement, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class ForStatementSyntax(
    SourceText source,
    TextSpan span,
    VariableDeclarationListSyntax? initializerDeclaration,
    ExpressionSyntax? initializerExpression,
    ExpressionSyntax? condition,
    ExpressionSyntax? incrementor,
    StatementSyntax statement)
    : StatementSyntax(SyntaxKind.ForStatement, source, span)
{
    public VariableDeclarationListSyntax? InitializerDeclaration { get; } = initializerDeclaration;
    public ExpressionSyntax? InitializerExpression { get; } = initializerExpression;
    public ExpressionSyntax? Condition { get; } = condition;
    public ExpressionSyntax? Incrementor { get; } = incrementor;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class ForInStatementSyntax(
    SourceText source,
    TextSpan span,
    VariableDeclarationListSyntax? initializerDeclaration,
    ExpressionSyntax? initializerExpression,
    ExpressionSyntax expression,
    StatementSyntax statement)
    : StatementSyntax(SyntaxKind.ForInStatement, source, span)
{
    public VariableDeclarationListSyntax? InitializerDeclaration { get; } = initializerDeclaration;
    public ExpressionSyntax? InitializerExpression { get; } = initializerExpression;
    public ExpressionSyntax Expression { get; } = expression;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class ForOfStatementSyntax(
    SourceText source,
    TextSpan span,
    bool isAwait,
    VariableDeclarationListSyntax? initializerDeclaration,
    ExpressionSyntax? initializerExpression,
    ExpressionSyntax expression,
    StatementSyntax statement)
    : StatementSyntax(SyntaxKind.ForOfStatement, source, span)
{
    public bool IsAwait { get; } = isAwait;
    public VariableDeclarationListSyntax? InitializerDeclaration { get; } = initializerDeclaration;
    public ExpressionSyntax? InitializerExpression { get; } = initializerExpression;
    public ExpressionSyntax Expression { get; } = expression;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class DoStatementSyntax(SourceText source, TextSpan span, StatementSyntax statement, ExpressionSyntax condition)
    : StatementSyntax(SyntaxKind.DoStatement, source, span)
{
    public StatementSyntax Statement { get; } = statement;
    public ExpressionSyntax Condition { get; } = condition;
}

public sealed class ThrowStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : StatementSyntax(SyntaxKind.ThrowStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class BreakStatementSyntax(SourceText source, TextSpan span, IdentifierNameSyntax? label)
    : StatementSyntax(SyntaxKind.BreakStatement, source, span)
{
    public IdentifierNameSyntax? Label { get; } = label;
}

public sealed class ContinueStatementSyntax(SourceText source, TextSpan span, IdentifierNameSyntax? label)
    : StatementSyntax(SyntaxKind.ContinueStatement, source, span)
{
    public IdentifierNameSyntax? Label { get; } = label;
}

public sealed class LabeledStatementSyntax(SourceText source, TextSpan span, IdentifierNameSyntax label, StatementSyntax statement)
    : StatementSyntax(SyntaxKind.LabeledStatement, source, span)
{
    public IdentifierNameSyntax Label { get; } = label;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class WithStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, StatementSyntax statement)
    : StatementSyntax(SyntaxKind.WithStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class SwitchStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, CaseBlockSyntax caseBlock)
    : StatementSyntax(SyntaxKind.SwitchStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public CaseBlockSyntax CaseBlock { get; } = caseBlock;
    public IReadOnlyList<CaseOrDefaultClauseSyntax> Clauses => CaseBlock.Clauses;
}

public sealed class CaseBlockSyntax(SourceText source, TextSpan span, IReadOnlyList<CaseOrDefaultClauseSyntax> clauses)
    : SyntaxNode(SyntaxKind.CaseBlock, source, span)
{
    public IReadOnlyList<CaseOrDefaultClauseSyntax> Clauses { get; } = clauses;
}

public abstract class CaseOrDefaultClauseSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span)
{
    public abstract IReadOnlyList<StatementSyntax> Statements { get; }
}

public sealed class CaseClauseSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax expression,
    IReadOnlyList<StatementSyntax> statements)
    : CaseOrDefaultClauseSyntax(SyntaxKind.CaseClause, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public override IReadOnlyList<StatementSyntax> Statements { get; } = statements;
}

public sealed class DefaultClauseSyntax(SourceText source, TextSpan span, IReadOnlyList<StatementSyntax> statements)
    : CaseOrDefaultClauseSyntax(SyntaxKind.DefaultClause, source, span)
{
    public override IReadOnlyList<StatementSyntax> Statements { get; } = statements;
}

public sealed class TryStatementSyntax(
    SourceText source,
    TextSpan span,
    BlockSyntax tryBlock,
    CatchClauseSyntax? catchClause,
    BlockSyntax? finallyBlock)
    : StatementSyntax(SyntaxKind.TryStatement, source, span)
{
    public BlockSyntax TryBlock { get; } = tryBlock;
    public CatchClauseSyntax? CatchClause { get; } = catchClause;
    public BlockSyntax? FinallyBlock { get; } = finallyBlock;
}

public sealed class CatchClauseSyntax(
    SourceText source,
    TextSpan span,
    VariableDeclarationSyntax? variableDeclaration,
    BlockSyntax block)
    : SyntaxNode(SyntaxKind.CatchClause, source, span)
{
    public VariableDeclarationSyntax? VariableDeclaration { get; } = variableDeclaration;
    public VariableDeclarationSyntax? Variable => VariableDeclaration;
    public BlockSyntax Block { get; } = block;
}

public sealed class DebuggerStatementSyntax(SourceText source, TextSpan span)
    : StatementSyntax(SyntaxKind.DebuggerStatement, source, span);

public sealed class EmptyStatementSyntax(SourceText source, TextSpan span)
    : StatementSyntax(SyntaxKind.EmptyStatement, source, span);

public sealed class ImportSpecifierSyntax(SourceText source, TextSpan span, bool isTypeOnly, NameSyntax importedName, IdentifierNameSyntax localName)
    : SyntaxNode(SyntaxKind.ImportSpecifier, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public NameSyntax ImportedName { get; } = importedName;
    public IdentifierNameSyntax LocalName { get; } = localName;
}

public sealed class ImportDeclarationSyntax(
    SourceText source,
    TextSpan span,
    bool isTypeOnly,
    IReadOnlyList<ImportSpecifierSyntax> namedImports,
    IdentifierNameSyntax? defaultImport,
    IdentifierNameSyntax? namespaceImport,
    string moduleSpecifier,
    ImportAttributesSyntax? importAttributes = null,
    bool isDeferred = false,
    TextSpan? importClauseSpan = null,
    bool hasNamedImportsClause = false,
    bool hasParseError = false)
    : StatementSyntax(SyntaxKind.ImportDeclaration, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IReadOnlyList<ImportSpecifierSyntax> NamedImports { get; } = namedImports;
    public IdentifierNameSyntax? DefaultImport { get; } = defaultImport;
    public IdentifierNameSyntax? NamespaceImport { get; } = namespaceImport;
    public string ModuleSpecifier { get; } = moduleSpecifier;
    public ImportAttributesSyntax? ImportAttributes { get; } = importAttributes;
    public bool IsDeferred { get; } = isDeferred;
    public TextSpan? ImportClauseSpan { get; } = importClauseSpan;
    public bool HasNamedImportsClause { get; } = hasNamedImportsClause;
    public bool HasParseError { get; } = hasParseError;
}

public sealed class ExportSpecifierSyntax(SourceText source, TextSpan span, NameSyntax localName, NameSyntax exportedName, bool isTypeOnly = false)
    : SyntaxNode(SyntaxKind.ExportSpecifier, source, span)
{
    public NameSyntax LocalName { get; } = localName;
    public NameSyntax ExportedName { get; } = exportedName;
    public bool IsTypeOnly { get; } = isTypeOnly;
}

public sealed class ExportDeclarationSyntax(
    SourceText source,
    TextSpan span,
    bool isTypeOnly,
    IReadOnlyList<ExportSpecifierSyntax> namedExports,
    string? moduleSpecifier,
    NameSyntax? namespaceExport = null,
    ImportAttributesSyntax? importAttributes = null,
    bool hasParseError = false,
    bool hasNamedExportsClause = false)
    : StatementSyntax(SyntaxKind.ExportDeclaration, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IReadOnlyList<ExportSpecifierSyntax> NamedExports { get; } = namedExports;
    public string? ModuleSpecifier { get; } = moduleSpecifier;
    public NameSyntax? NamespaceExport { get; } = namespaceExport;
    public ImportAttributesSyntax? ImportAttributes { get; } = importAttributes;
    public bool HasParseError { get; } = hasParseError;
    public bool HasNamedExportsClause { get; } = hasNamedExportsClause;
}

public sealed class ExportAssignmentSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, bool isExportEquals = false)
    : StatementSyntax(SyntaxKind.ExportAssignment, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public bool IsExportEquals { get; } = isExportEquals;
}

public sealed class ImportAttributeSyntax(SourceText source, TextSpan span, NameSyntax name, ExpressionSyntax value)
    : SyntaxNode(SyntaxKind.ImportAttribute, source, span)
{
    public NameSyntax Name { get; } = name;
    public ExpressionSyntax Value { get; } = value;
}

public sealed class ImportAttributesSyntax(
    SourceText source,
    TextSpan span,
    SyntaxKind keyword,
    IReadOnlyList<ImportAttributeSyntax> attributes)
    : SyntaxNode(SyntaxKind.ImportAttributes, source, span)
{
    public SyntaxKind Keyword { get; } = keyword;
    public IReadOnlyList<ImportAttributeSyntax> Attributes { get; } = attributes;
}

public sealed class ExternalModuleReferenceSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : SyntaxNode(SyntaxKind.ExternalModuleReference, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class ImportEqualsDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isTypeOnly,
    IdentifierNameSyntax name,
    SyntaxNode moduleReference)
    : StatementSyntax(SyntaxKind.ImportEqualsDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IdentifierNameSyntax Name { get; } = name;
    public SyntaxNode ModuleReference { get; } = moduleReference;
}

public sealed class NamespaceExportDeclarationSyntax(SourceText source, TextSpan span, SyntaxModifiers modifiers, IdentifierNameSyntax name)
    : StatementSyntax(SyntaxKind.NamespaceExportDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
}

public sealed class MissingDeclarationSyntax(SourceText source, TextSpan span, SyntaxModifiers modifiers)
    : StatementSyntax(SyntaxKind.MissingDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
}

public sealed class ModuleBlockSyntax(SourceText source, TextSpan span, IReadOnlyList<StatementSyntax> statements)
    : SyntaxNode(SyntaxKind.ModuleBlock, source, span)
{
    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
}

public sealed class ModuleDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    SyntaxKind keyword,
    SyntaxNode name,
    SyntaxNode? body)
    : StatementSyntax(SyntaxKind.ModuleDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public SyntaxKind Keyword { get; } = keyword;
    public SyntaxNode Name { get; } = name;
    public SyntaxNode? Body { get; } = body;
    public string NameText => Name.Text;
    public ModuleBlockSyntax? ModuleBlock => Body as ModuleBlockSyntax;
}

public sealed class EnumMemberSyntax(SourceText source, TextSpan span, NameSyntax name, ExpressionSyntax? initializer)
    : SyntaxNode(SyntaxKind.EnumMember, source, span)
{
    public NameSyntax Name { get; } = name;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class EnumDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    IReadOnlyList<EnumMemberSyntax> members)
    : StatementSyntax(SyntaxKind.EnumDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<EnumMemberSyntax> Members { get; } = members;
}

public sealed class ExpressionWithTypeArgumentsSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax expression,
    IReadOnlyList<TypeSyntax> typeArguments)
    : SyntaxNode(SyntaxKind.ExpressionWithTypeArguments, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
}

public sealed class HeritageClauseSyntax(
    SourceText source,
    TextSpan span,
    SyntaxKind token,
    IReadOnlyList<ExpressionWithTypeArgumentsSyntax> types)
    : SyntaxNode(SyntaxKind.HeritageClause, source, span)
{
    public SyntaxKind Token { get; } = token;
    public IReadOnlyList<ExpressionWithTypeArgumentsSyntax> Types { get; } = types;
}

public abstract class ClassElementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : ObjectLiteralElementSyntax(kind, source, span);

public sealed class SemicolonClassElementSyntax(SourceText source, TextSpan span)
    : ClassElementSyntax(SyntaxKind.SemicolonClassElement, source, span);

public sealed class ClassStaticBlockDeclarationSyntax(SourceText source, TextSpan span, SyntaxModifiers modifiers, BlockSyntax body)
    : ClassElementSyntax(SyntaxKind.ClassStaticBlockDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public BlockSyntax Body { get; } = body;
}

public sealed class ConstructorDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : ClassElementSyntax(SyntaxKind.Constructor, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class PropertyDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    NameSyntax name,
    bool isOptional,
    bool hasExclamation,
    TypeSyntax? type,
    ExpressionSyntax? initializer)
    : ClassElementSyntax(SyntaxKind.PropertyDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public NameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public bool HasExclamation { get; } = hasExclamation;
    public TypeSyntax? Type { get; } = type;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class MethodDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isGenerator,
    NameSyntax name,
    bool isOptional,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : ClassElementSyntax(SyntaxKind.MethodDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    internal bool HasModifierGrammarError { get; set; }
    public bool IsGenerator { get; } = isGenerator;
    public NameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class GetAccessorDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    NameSyntax name,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : ClassElementSyntax(SyntaxKind.GetAccessor, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public NameSyntax Name { get; } = name;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class SetAccessorDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    NameSyntax name,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : ClassElementSyntax(SyntaxKind.SetAccessor, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public NameSyntax Name { get; } = name;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class ClassIndexSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax parameterName,
    TypeSyntax keyType,
    TypeSyntax valueType)
    : ClassElementSyntax(SyntaxKind.IndexSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax ParameterName { get; } = parameterName;
    public TypeSyntax KeyType { get; } = keyType;
    public TypeSyntax ValueType { get; } = valueType;
}

public sealed class ClassDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax? name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<HeritageClauseSyntax> heritageClauses,
    IReadOnlyList<ClassElementSyntax> members)
    : StatementSyntax(SyntaxKind.ClassDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax? Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<HeritageClauseSyntax> HeritageClauses { get; } = heritageClauses;
    public IReadOnlyList<ClassElementSyntax> Members { get; } = members;
}

public sealed class ClassExpressionSyntax(
    SourceText source,
    TextSpan span,
    IdentifierNameSyntax? name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<HeritageClauseSyntax> heritageClauses,
    IReadOnlyList<ClassElementSyntax> members,
    SyntaxModifiers modifiers = SyntaxModifiers.None)
    : ExpressionSyntax(SyntaxKind.ClassExpression, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax? Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<HeritageClauseSyntax> HeritageClauses { get; } = heritageClauses;
    public IReadOnlyList<ClassElementSyntax> Members { get; } = members;
}

// Type syntax.

public sealed class KeywordTypeSyntax(SourceText source, TextSpan span, SyntaxKind keyword)
    : TypeSyntax(KeywordToTypeKind(keyword), source, span)
{
    public SyntaxKind Keyword => Kind switch
    {
        SyntaxKind.AnyType => SyntaxKind.AnyKeyword,
        SyntaxKind.UnknownType => SyntaxKind.UnknownKeyword,
        SyntaxKind.NumberType => SyntaxKind.NumberKeyword,
        SyntaxKind.StringType => SyntaxKind.StringKeyword,
        SyntaxKind.BooleanType => SyntaxKind.BooleanKeyword,
        SyntaxKind.VoidType => SyntaxKind.VoidKeyword,
        SyntaxKind.UndefinedType => SyntaxKind.UndefinedKeyword,
        SyntaxKind.NullType => SyntaxKind.NullKeyword,
        SyntaxKind.NeverType => SyntaxKind.NeverKeyword,
        SyntaxKind.ObjectKeywordType => SyntaxKind.ObjectKeyword,
        SyntaxKind.BigIntType => SyntaxKind.BigIntKeyword,
        SyntaxKind.SymbolType => SyntaxKind.SymbolKeyword,
        _ => keyword,
    };

    private static SyntaxKind KeywordToTypeKind(SyntaxKind keyword) => keyword switch
    {
        SyntaxKind.AnyKeyword => SyntaxKind.AnyType,
        SyntaxKind.UnknownKeyword => SyntaxKind.UnknownType,
        SyntaxKind.NumberKeyword => SyntaxKind.NumberType,
        SyntaxKind.StringKeyword => SyntaxKind.StringType,
        SyntaxKind.BooleanKeyword => SyntaxKind.BooleanType,
        SyntaxKind.VoidKeyword => SyntaxKind.VoidType,
        SyntaxKind.UndefinedKeyword => SyntaxKind.UndefinedType,
        SyntaxKind.NullKeyword => SyntaxKind.NullType,
        SyntaxKind.NeverKeyword => SyntaxKind.NeverType,
        SyntaxKind.ObjectKeyword => SyntaxKind.ObjectKeywordType,
        SyntaxKind.BigIntKeyword => SyntaxKind.BigIntType,
        SyntaxKind.SymbolKeyword => SyntaxKind.SymbolType,
        _ => keyword,
    };
}

public sealed class TypeReferenceSyntax(SourceText source, TextSpan span, NameSyntax typeName, IReadOnlyList<TypeSyntax> typeArguments)
    : TypeSyntax(SyntaxKind.TypeReference, source, span)
{
    public NameSyntax TypeName { get; } = typeName;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
}

public sealed class ArrayTypeSyntax(SourceText source, TextSpan span, TypeSyntax elementType, bool isReadonly = false, SyntaxKind? operatorKeyword = null)
    : TypeSyntax(SyntaxKind.ArrayType, source, span)
{
    public TypeSyntax ElementType { get; } = elementType;
    public bool IsReadonly { get; } = isReadonly;
    public SyntaxKind? OperatorKeyword { get; } = operatorKeyword;
}

public sealed class TupleTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> elements, bool isReadonly = false)
    : TypeSyntax(SyntaxKind.TupleType, source, span)
{
    public IReadOnlyList<TypeSyntax> Elements { get; } = elements;
    public bool IsReadonly { get; } = isReadonly;
}

public sealed class UnionTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> types)
    : TypeSyntax(SyntaxKind.UnionType, source, span)
{
    public IReadOnlyList<TypeSyntax> Types { get; } = types;
}

public sealed class IntersectionTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> types)
    : TypeSyntax(SyntaxKind.IntersectionType, source, span)
{
    public IReadOnlyList<TypeSyntax> Types { get; } = types;
}

public sealed class ParenthesizedTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.ParenthesizedType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class LiteralTypeSyntax(SourceText source, TextSpan span, ExpressionSyntax literal)
    : TypeSyntax(SyntaxKind.LiteralType, source, span)
{
    public ExpressionSyntax Literal { get; } = literal;
}

public sealed class ObjectTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeElementSyntax> members)
    : TypeSyntax(SyntaxKind.TypeLiteral, source, span)
{
    public IReadOnlyList<TypeElementSyntax> Members { get; } = members;
}

public sealed class PropertySignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    NameSyntax name,
    bool isOptional,
    TypeSyntax? type,
    ExpressionSyntax? initializer = null)
    : TypeElementSyntax(SyntaxKind.PropertySignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public NameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public TypeSyntax? Type { get; } = type;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class MethodSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    NameSyntax name,
    bool isOptional,
    AccessorKind accessorKind,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType)
    : TypeElementSyntax(SyntaxKind.MethodSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public NameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public AccessorKind AccessorKind { get; } = accessorKind;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
}

public sealed class CallSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType)
    : TypeElementSyntax(SyntaxKind.CallSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
}

public sealed class ConstructSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType)
    : TypeElementSyntax(SyntaxKind.ConstructSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
}

public sealed class IndexSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax parameterName,
    TypeSyntax keyType,
    TypeSyntax valueType)
    : TypeElementSyntax(SyntaxKind.IndexSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax ParameterName { get; } = parameterName;
    public TypeSyntax KeyType { get; } = keyType;
    public TypeSyntax ValueType { get; } = valueType;
}

public sealed class ConditionalTypeSyntax(SourceText source, TextSpan span, TypeSyntax checkType, TypeSyntax extendsType, TypeSyntax trueType, TypeSyntax falseType)
    : TypeSyntax(SyntaxKind.ConditionalType, source, span)
{
    public TypeSyntax CheckType { get; } = checkType;
    public TypeSyntax ExtendsType { get; } = extendsType;
    public TypeSyntax TrueType { get; } = trueType;
    public TypeSyntax FalseType { get; } = falseType;
}

public sealed class InferTypeSyntax(SourceText source, TextSpan span, IdentifierNameSyntax name, TypeSyntax? constraint)
    : TypeSyntax(SyntaxKind.InferType, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public TypeSyntax? Constraint { get; } = constraint;
}

public sealed class MappedTypeSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax typeParameterName,
    TypeSyntax constraint,
    TypeSyntax? nameType,
    SyntaxKind? questionToken,
    TypeSyntax? type,
    SyntaxKind? readonlyModifierToken = null,
    SyntaxKind? questionModifierToken = null)
    : TypeSyntax(SyntaxKind.MappedType, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public SyntaxKind? ReadonlyModifierToken { get; } = readonlyModifierToken;
    public IdentifierNameSyntax TypeParameterName { get; } = typeParameterName;
    public TypeSyntax Constraint { get; } = constraint;
    public TypeSyntax? NameType { get; } = nameType;
    public SyntaxKind? QuestionToken { get; } = questionToken;
    public SyntaxKind? QuestionModifierToken { get; } = questionModifierToken;
    public TypeSyntax? Type { get; } = type;
}

public sealed class IndexedAccessTypeSyntax(SourceText source, TextSpan span, TypeSyntax objectType, TypeSyntax indexType)
    : TypeSyntax(SyntaxKind.IndexedAccessType, source, span)
{
    public TypeSyntax ObjectType { get; } = objectType;
    public TypeSyntax IndexType { get; } = indexType;
}

public sealed class KeyOfTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.KeyOfType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class TypeOperatorSyntax(SourceText source, TextSpan span, SyntaxKind operatorToken, TypeSyntax type)
    : TypeSyntax(SyntaxKind.TypeOperator, source, span)
{
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public TypeSyntax Type { get; } = type;
}

public sealed class TypeQuerySyntax(
    SourceText source,
    TextSpan span,
    NameSyntax expressionName,
    IReadOnlyList<TypeSyntax>? typeArguments = null)
    : TypeSyntax(SyntaxKind.TypeQuery, source, span)
{
    public NameSyntax ExpressionName { get; } = expressionName;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments ?? [];
}

public sealed class ThisTypeSyntax(SourceText source, TextSpan span)
    : TypeSyntax(SyntaxKind.ThisType, source, span);

public sealed class TypePredicateSyntax(
    SourceText source,
    TextSpan span,
    bool isAsserts,
    IdentifierNameSyntax parameterName,
    TypeSyntax? type)
    : TypeSyntax(SyntaxKind.TypePredicate, source, span)
{
    public bool IsAsserts { get; } = isAsserts;
    public IdentifierNameSyntax ParameterName { get; } = parameterName;
    public TypeSyntax? Type { get; } = type;
}

public sealed class FunctionTypeSyntax(
    SourceText source,
    TextSpan span,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    bool isConstructor = false,
    bool isAbstract = false)
    : TypeSyntax(isConstructor ? SyntaxKind.ConstructorType : SyntaxKind.FunctionType, source, span)
{
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public bool IsConstructor { get; } = isConstructor;
    public bool IsAbstract { get; } = isAbstract;
}

public sealed class RestTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.RestType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class OptionalTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.OptionalType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class NamedTupleMemberSyntax(
    SourceText source,
    TextSpan span,
    bool isRest,
    IdentifierNameSyntax name,
    bool isOptional,
    TypeSyntax type)
    : TypeSyntax(SyntaxKind.NamedTupleMember, source, span)
{
    public bool IsRest { get; } = isRest;
    public IdentifierNameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public TypeSyntax Type { get; } = type;
}

public sealed class ImportTypeSyntax(
    SourceText source,
    TextSpan span,
    TypeSyntax argument,
    TypeSyntax? attributes,
    NameSyntax? qualifier,
    IReadOnlyList<TypeSyntax> typeArguments,
    bool isTypeOf = false)
    : TypeSyntax(SyntaxKind.ImportType, source, span)
{
    public TypeSyntax Argument { get; } = argument;
    public TypeSyntax? Attributes { get; } = attributes;
    public NameSyntax? Qualifier { get; } = qualifier;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public bool IsTypeOf { get; } = isTypeOf;
}

public class TemplateLiteralTokenSyntax(SourceText source, TextSpan span, SyntaxKind kind)
    : SyntaxNode(kind, source, span)
{
    private string? _rawText;

    public string RawText => _rawText ??= ComputeRawText();

    private string ComputeRawText()
    {
        var endLength = Kind switch
        {
            SyntaxKind.TemplateHead or SyntaxKind.TemplateMiddle => 2,
            SyntaxKind.TemplateTail or SyntaxKind.NoSubstitutionTemplateLiteral => 1,
            _ => 0,
        };

        var text = Text;
        if (endLength != 0 && text.Length >= 1 + endLength && text[^endLength..] == (endLength == 2 ? "${" : "`"))
        {
            return text[1..^endLength];
        }

        return text.Length >= 1 ? text[1..] : string.Empty;
    }
}

public sealed class TemplateLiteralTypeSpanSyntax(
    SourceText source,
    TextSpan span,
    TypeSyntax type,
    TemplateLiteralTokenSyntax literal)
    : SyntaxNode(SyntaxKind.TemplateLiteralTypeSpan, source, span)
{
    public TypeSyntax Type { get; } = type;
    public TemplateLiteralTokenSyntax Literal { get; } = literal;
}

public sealed class TemplateLiteralTypeSyntax(
    SourceText source,
    TextSpan span,
    TemplateLiteralTokenSyntax head,
    IReadOnlyList<TemplateLiteralTypeSpanSyntax> spans)
    : TypeSyntax(SyntaxKind.TemplateLiteralType, source, span)
{
    public TemplateLiteralTokenSyntax Head { get; } = head;
    public IReadOnlyList<TemplateLiteralTypeSpanSyntax> Spans { get; } = spans;
}

// Expression syntax.

public sealed class IdentifierExpressionSyntax(
    SourceText source,
    TextSpan span,
    SyntaxKind kind = SyntaxKind.Identifier)
    : ExpressionSyntax(kind, source, span)
{
    private string? _decodedText;

    public override string Text => Value;
    public override string Value => _decodedText ??= IdentifierNameSyntax.DecodeIdentifierValue(Source.ToString(Span));
}

public sealed class LiteralExpressionSyntax(SourceText source, TextSpan span, SyntaxKind kind, string? value = null)
    : ExpressionSyntax(kind, source, span)
{
    private readonly string? _value = value;
    private string? _decodedText;
    private string? _cookedValue;

    public override string Text => _decodedText ??= Source.ToString(Span);
    public override string Value => _value ?? Text;
    public string CookedValue => _cookedValue ??= Kind switch
    {
        SyntaxKind.StringLiteralExpression => JsStringLiteralDecoder.DecodeQuoted(Source.Slice(Span)).Value,
        SyntaxKind.NoSubstitutionTemplateLiteral => JsStringLiteralDecoder.DecodeTemplate(Source.Slice(Span)).Value,
        _ => Text,
    };
}

public sealed class ThisExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.ThisKeyword, source, span);

public sealed class SuperExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.SuperKeyword, source, span);

public sealed class MetaPropertySyntax(SourceText source, TextSpan span, bool isDeferredImport = false)
    : ExpressionSyntax(SyntaxKind.MetaProperty, source, span)
{
    public bool IsDeferredImport { get; } = isDeferredImport;
}

public sealed class RegularExpressionLiteralSyntax : ExpressionSyntax
{
    private string? _pattern;
    private string? _flags;

    public RegularExpressionLiteralSyntax(SourceText source, TextSpan span)
        : base(SyntaxKind.RegularExpressionLiteral, source, span)
    {
    }

    public string Pattern => _pattern ?? Split().Pattern;
    public string Flags => _flags ?? Split().Flags;

    private (string Pattern, string Flags) Split()
    {
        var text = Text;
        if (text.Length < 2 || text[0] != '/')
        {
            _pattern = string.Empty;
            _flags = string.Empty;
            return (_pattern, _flags);
        }

        var inEscape = false;
        var inClass = false;
        for (var i = 1; i < text.Length; i++)
        {
            var ch = text[i];
            if (inEscape)
            {
                inEscape = false;
                continue;
            }

            if (ch == '\\')
            {
                inEscape = true;
            }
            else if (ch == '[')
            {
                inClass = true;
            }
            else if (ch == ']')
            {
                inClass = false;
            }
            else if (ch == '/' && !inClass)
            {
                _pattern = text[1..i];
                _flags = text[(i + 1)..];
                return (_pattern, _flags);
            }
        }

        _pattern = text[1..];
        _flags = string.Empty;
        return (_pattern, _flags);
    }
}

public abstract class ObjectLiteralElementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public sealed class PropertyAssignmentSyntax(SourceText source, TextSpan span, NameSyntax name, ExpressionSyntax initializer)
    : ObjectLiteralElementSyntax(SyntaxKind.PropertyAssignment, source, span)
{
    public NameSyntax Name { get; } = name;
    public ExpressionSyntax Initializer { get; } = initializer;
}

public sealed class ShorthandPropertyAssignmentSyntax(
    SourceText source,
    TextSpan span,
    IdentifierNameSyntax name,
    ExpressionSyntax? initializer = null,
    bool hasEqualsToken = false)
    : ObjectLiteralElementSyntax(SyntaxKind.ShorthandPropertyAssignment, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public ExpressionSyntax? Initializer { get; } = initializer;
    public ExpressionSyntax? ObjectAssignmentInitializer => Initializer;
    public bool HasEqualsToken { get; } = hasEqualsToken;
}

public sealed class SpreadAssignmentSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ObjectLiteralElementSyntax(SyntaxKind.SpreadAssignment, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class SpreadElementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.SpreadElement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class OmittedExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.OmittedExpression, source, span);

public sealed class ObjectLiteralExpressionSyntax(SourceText source, TextSpan span, IReadOnlyList<ObjectLiteralElementSyntax> properties)
    : ExpressionSyntax(SyntaxKind.ObjectLiteralExpression, source, span)
{
    public IReadOnlyList<ObjectLiteralElementSyntax> Properties { get; } = properties;
}

// JSX syntax. The shapes mirror the pinned typescript-go AST while keeping the
// repository's public Syntax suffix and expression/name split.
public sealed class JsxTextSyntax(
    SourceText source,
    TextSpan span,
    bool containsOnlyTriviaWhiteSpaces)
    : ExpressionSyntax(containsOnlyTriviaWhiteSpaces ? SyntaxKind.JsxTextAllWhiteSpaces : SyntaxKind.JsxText, source, span)
{
    public override string Value => Text;
    public string RawText => Text;
    public bool ContainsOnlyTriviaWhiteSpaces { get; } = containsOnlyTriviaWhiteSpaces;
    public bool IsAllWhiteSpaces => ContainsOnlyTriviaWhiteSpaces;
}

public sealed class JsxNamespacedNameSyntax(
    SourceText source,
    TextSpan span,
    IdentifierNameSyntax @namespace,
    IdentifierNameSyntax name)
    : NameSyntax(SyntaxKind.JsxNamespacedName, source, span)
{
    private string? _decodedText;

    public IdentifierNameSyntax Namespace { get; } = @namespace;
    public IdentifierNameSyntax Name { get; } = name;
    public override string Text => Value;
    public override string Value => _decodedText ??= Source.ToString(Span);
}

public sealed class JsxAttributesSyntax(
    SourceText source,
    TextSpan span,
    IReadOnlyList<ObjectLiteralElementSyntax> properties)
    : ExpressionSyntax(SyntaxKind.JsxAttributes, source, span)
{
    public IReadOnlyList<ObjectLiteralElementSyntax> Properties { get; } = properties;
    public IReadOnlyList<ObjectLiteralElementSyntax> Attributes => Properties;
}

public sealed class JsxAttributeSyntax(
    SourceText source,
    TextSpan span,
    NameSyntax name,
    ExpressionSyntax? initializer)
    : ObjectLiteralElementSyntax(SyntaxKind.JsxAttribute, source, span)
{
    public NameSyntax Name { get; } = name;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class JsxSpreadAttributeSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ObjectLiteralElementSyntax(SyntaxKind.JsxSpreadAttribute, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class JsxOpeningElementSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax tagName,
    IReadOnlyList<TypeSyntax> typeArguments,
    JsxAttributesSyntax attributes)
    : ExpressionSyntax(SyntaxKind.JsxOpeningElement, source, span)
{
    public ExpressionSyntax TagName { get; } = tagName;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public JsxAttributesSyntax Attributes { get; } = attributes;
}

public sealed class JsxSelfClosingElementSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax tagName,
    IReadOnlyList<TypeSyntax> typeArguments,
    JsxAttributesSyntax attributes)
    : ExpressionSyntax(SyntaxKind.JsxSelfClosingElement, source, span)
{
    public ExpressionSyntax TagName { get; } = tagName;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public JsxAttributesSyntax Attributes { get; } = attributes;
}

public sealed class JsxClosingElementSyntax(SourceText source, TextSpan span, ExpressionSyntax tagName)
    : ExpressionSyntax(SyntaxKind.JsxClosingElement, source, span)
{
    public ExpressionSyntax TagName { get; } = tagName;
}

public sealed class JsxOpeningFragmentSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.JsxOpeningFragment, source, span);

public sealed class JsxClosingFragmentSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.JsxClosingFragment, source, span);

public sealed class JsxElementSyntax(
    SourceText source,
    TextSpan span,
    JsxOpeningElementSyntax openingElement,
    IReadOnlyList<ExpressionSyntax> children,
    JsxClosingElementSyntax closingElement)
    : ExpressionSyntax(SyntaxKind.JsxElement, source, span)
{
    public JsxOpeningElementSyntax OpeningElement { get; } = openingElement;
    public JsxOpeningElementSyntax OpeningTag => OpeningElement;
    public IReadOnlyList<ExpressionSyntax> Children { get; } = children;
    public JsxClosingElementSyntax ClosingElement { get; } = closingElement;
    public ExpressionSyntax TagName => OpeningElement.TagName;
}

public sealed class JsxFragmentSyntax(
    SourceText source,
    TextSpan span,
    JsxOpeningFragmentSyntax openingFragment,
    IReadOnlyList<ExpressionSyntax> children,
    JsxClosingFragmentSyntax closingFragment)
    : ExpressionSyntax(SyntaxKind.JsxFragment, source, span)
{
    public JsxOpeningFragmentSyntax OpeningFragment { get; } = openingFragment;
    public IReadOnlyList<ExpressionSyntax> Children { get; } = children;
    public JsxClosingFragmentSyntax ClosingFragment { get; } = closingFragment;
}

public sealed class JsxExpressionSyntax(
    SourceText source,
    TextSpan span,
    bool isSpread,
    ExpressionSyntax? expression)
    : ExpressionSyntax(SyntaxKind.JsxExpression, source, span)
{
    public bool IsSpread { get; } = isSpread;
    public ExpressionSyntax? Expression { get; } = expression;
}

public sealed class ArrayLiteralExpressionSyntax(SourceText source, TextSpan span, IReadOnlyList<ExpressionSyntax> elements, bool hasTrailingComma = false)
    : ExpressionSyntax(SyntaxKind.ArrayLiteralExpression, source, span)
{
    public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;
    public bool HasTrailingComma { get; } = hasTrailingComma;
}

public sealed class ParenthesizedExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.ParenthesizedExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class PrefixUnaryExpressionSyntax(SourceText source, TextSpan span, SyntaxKind operatorToken, ExpressionSyntax operand)
    : ExpressionSyntax(SyntaxKind.PrefixUnaryExpression, source, span)
{
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Operand { get; } = operand;
}

public sealed class PostfixUnaryExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax operand, SyntaxKind operatorToken)
    : ExpressionSyntax(SyntaxKind.PostfixUnaryExpression, source, span)
{
    public ExpressionSyntax Operand { get; } = operand;
    public SyntaxKind OperatorToken { get; } = operatorToken;
}

public sealed class BinaryExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax left, SyntaxKind operatorToken, ExpressionSyntax right)
    : ExpressionSyntax(SyntaxKind.BinaryExpression, source, span)
{
    public ExpressionSyntax Left { get; } = left;
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Right { get; } = right;
}

public sealed class ConditionalExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse)
    : ExpressionSyntax(SyntaxKind.ConditionalExpression, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public ExpressionSyntax WhenTrue { get; } = whenTrue;
    public ExpressionSyntax WhenFalse { get; } = whenFalse;
}

public sealed class CallExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IReadOnlyList<TypeSyntax> typeArguments, IReadOnlyList<ExpressionSyntax> arguments, bool isOptional = false, TextSpan? trailingCommaSpan = null)
    : ExpressionSyntax(SyntaxKind.CallExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
    public bool IsOptional { get; } = isOptional;
    public TextSpan? TrailingCommaSpan { get; } = trailingCommaSpan;
}

public sealed class PropertyAccessExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IdentifierNameSyntax name, bool isOptional = false)
    : ExpressionSyntax(SyntaxKind.PropertyAccessExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IdentifierNameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
}

public sealed class ElementAccessExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, ExpressionSyntax argumentExpression, bool isOptional = false)
    : ExpressionSyntax(SyntaxKind.ElementAccessExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public ExpressionSyntax ArgumentExpression { get; } = argumentExpression;
    public bool IsOptional { get; } = isOptional;
}

public sealed class NewExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IReadOnlyList<TypeSyntax> typeArguments, IReadOnlyList<ExpressionSyntax> arguments)
    : ExpressionSyntax(SyntaxKind.NewExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
}

public sealed class AssignmentExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax left, SyntaxKind operatorToken, ExpressionSyntax right)
    : ExpressionSyntax(SyntaxKind.BinaryExpression, source, span)
{
    public ExpressionSyntax Left { get; } = left;
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Right { get; } = right;
}

public sealed class TemplateSpanSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax expression,
    TemplateLiteralTokenSyntax literal)
    : SyntaxNode(SyntaxKind.TemplateSpan, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public TemplateLiteralTokenSyntax Literal { get; } = literal;
}

public sealed class TemplateExpressionSyntax(
    SourceText source,
    TextSpan span,
    TemplateLiteralTokenSyntax head,
    IReadOnlyList<TemplateSpanSyntax> spans)
    : ExpressionSyntax(SyntaxKind.TemplateExpression, source, span)
{
    public TemplateLiteralTokenSyntax Head { get; } = head;
    public IReadOnlyList<TemplateSpanSyntax> Spans { get; } = spans;
}

public sealed class TaggedTemplateExpressionSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax tag,
    IReadOnlyList<TypeSyntax> typeArguments,
    ExpressionSyntax template)
    : ExpressionSyntax(SyntaxKind.TaggedTemplateExpression, source, span)
{
    public ExpressionSyntax Tag { get; } = tag;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public ExpressionSyntax Template { get; } = template;
}

public sealed class ArrowFunctionSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    SyntaxNode body,
    IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
    bool hasTrailingTypeParameterComma = false)
    : ExpressionSyntax(SyntaxKind.ArrowFunction, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters ?? [];
    public bool HasTrailingTypeParameterComma { get; } = hasTrailingTypeParameterComma;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public SyntaxNode Body { get; } = body;
}

public sealed class AsExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, TypeSyntax type, bool isSatisfies = false)
    : ExpressionSyntax(isSatisfies ? SyntaxKind.SatisfiesExpression : SyntaxKind.AsExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public TypeSyntax Type { get; } = type;
}

public sealed class NonNullExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.NonNullExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class InstantiationExpressionSyntax(
    SourceText source,
    TextSpan span,
    ExpressionSyntax expression,
    IReadOnlyList<TypeSyntax> typeArguments)
    : ExpressionSyntax(SyntaxKind.InstantiationExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
}

public sealed class TypeAssertionExpressionSyntax(SourceText source, TextSpan span, TypeSyntax type, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.TypeAssertionExpression, source, span)
{
    public TypeSyntax Type { get; } = type;
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class YieldExpressionSyntax(SourceText source, TextSpan span, bool isStar, ExpressionSyntax? expression)
    : ExpressionSyntax(SyntaxKind.YieldExpression, source, span)
{
    public bool IsStar { get; } = isStar;
    public ExpressionSyntax? Expression { get; } = expression;
}

public sealed class FunctionExpressionSyntax(SourceText source, TextSpan span, FunctionDeclarationSyntax declaration)
    : ExpressionSyntax(SyntaxKind.FunctionExpression, source, span)
{
    public FunctionDeclarationSyntax Declaration { get; } = declaration;
}
