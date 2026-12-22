using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public readonly record struct Token(SyntaxKind Kind, int FullStart, int Start, int End, bool PrecedingLineBreak)
{
    internal Token(
        SyntaxKind kind,
        int fullStart,
        int start,
        int end,
        bool precedingLineBreak,
        bool containsInvalidEscape,
        bool unterminated)
        : this(kind, fullStart, start, end, precedingLineBreak)
    {
        ContainsInvalidEscape = containsInvalidEscape;
        Unterminated = unterminated;
    }

    public TextSpan Span => new(Start, Math.Max(0, End - Start));

    public bool IsMissing => Start == End;

    internal bool ContainsInvalidEscape { get; init; }

    internal bool Unterminated { get; init; }
}
