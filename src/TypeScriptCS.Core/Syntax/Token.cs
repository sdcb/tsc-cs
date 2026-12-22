using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public readonly record struct Token(SyntaxKind Kind, int FullStart, int Start, int End, bool PrecedingLineBreak)
{
    public TextSpan Span => TextSpan.FromBounds(Start, End);

    public bool IsMissing => Start == End;

    internal bool ContainsInvalidEscape { get; init; }

    internal bool Unterminated { get; init; }
}
