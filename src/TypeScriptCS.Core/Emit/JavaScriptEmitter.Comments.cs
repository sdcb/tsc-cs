using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private readonly record struct SourceComment(int Start, int End, bool IsLine);

    private static readonly IReadOnlyList<SourceComment> EmptySourceComments = Array.Empty<SourceComment>();
    private SourceText? _allCommentsSource;
    private Dictionary<int, int>? _blockCommentStartByEnd;
    private Stack<HashSet<string>>? _syntheticCatchScopes;

    private string AllocateOptionalCatchName(CatchClauseSyntax catchClause)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        if (_syntheticCatchScopes is { } scopes)
        {
            foreach (var scope in scopes)
            {
                active.UnionWith(scope);
            }
        }

        for (var index = 0; ; index++)
        {
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var candidate = FormatTempVariableName(index);
            if (!active.Contains(candidate) &&
                !BlockContainsIdentifier(catchClause.Block, candidate))
            {
                return candidate;
            }
        }
    }

    private static bool BlockContainsIdentifier(BlockSyntax block, string name)
    {
        var bytes = block.Source.Bytes;
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
        var start = Math.Clamp(block.Span.Start, 0, bytes.Length);
        var end = Math.Clamp(block.Span.End, start, bytes.Length);
        for (var position = start; position + nameBytes.Length <= end; position++)
        {
            if (!bytes.Slice(position, nameBytes.Length).SequenceEqual(nameBytes))
            {
                continue;
            }

            var before = position > start ? bytes[position - 1] : (byte)' ';
            var after = position + nameBytes.Length < end ? bytes[position + nameBytes.Length] : (byte)' ';
            var leftBoundary = !(char.IsLetterOrDigit((char)before) || before is (byte)'_' or (byte)'$');
            var rightBoundary = !(char.IsLetterOrDigit((char)after) || after is (byte)'_' or (byte)'$');
            if (leftBoundary && rightBoundary)
            {
                return true;
            }
        }

        return false;
    }

    private void EnsureSourceCommentIndex(SourceText source)
    {
        if (!_sourceMayHaveComments || ReferenceEquals(_allCommentsSource, source))
        {
            return;
        }

        _allCommentsSource = source;
        _blockCommentStartByEnd = new Dictionary<int, int>();
        foreach (var comment in ScanCommentsInRange(source, 0, source.Bytes.Length))
        {
            if (!comment.IsLine)
            {
                _blockCommentStartByEnd[comment.End] = comment.Start;
            }
        }
    }

    private bool TryFindBlockCommentStart(SourceText source, int commentEnd, out int commentStart)
    {
        if (!_sourceMayHaveComments)
        {
            commentStart = -1;
            return false;
        }

        EnsureSourceCommentIndex(source);
        if (_blockCommentStartByEnd is not null &&
            _blockCommentStartByEnd.TryGetValue(commentEnd, out commentStart))
        {
            return true;
        }

        commentStart = -1;
        return false;
    }

    // Scan comments in a range bounded by adjacent AST nodes or container tokens.
    // Strings are skipped so parameter/type-argument ranges cannot be mistaken for comments.
    private static IReadOnlyList<SourceComment> ScanCommentsInRange(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        List<SourceComment>? comments = null;
        var position = lower;
        while (position + 1 < upper)
        {
            if (bytes[position] is (byte)'\'' or (byte)'"' or (byte)'`')
            {
                var quote = bytes[position++];
                while (position < upper)
                {
                    if (bytes[position] == (byte)'\\')
                    {
                        position += 2;
                        continue;
                    }

                    if (bytes[position++] == quote)
                    {
                        break;
                    }
                }

                continue;
            }

            if (bytes[position] != (byte)'/' || bytes[position + 1] is not ((byte)'/' or (byte)'*'))
            {
                position++;
                continue;
            }

            var commentStart = position;
            if (bytes[position + 1] == (byte)'/')
            {
                position += 2;
                while (position < upper && bytes[position] is not (byte)'\r' and not (byte)'\n')
                {
                    position++;
                }

                (comments ??= []).Add(new SourceComment(commentStart, position, IsLine: true));
                continue;
            }

            position += 2;
            while (position + 1 < upper && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
            {
                position++;
            }

            position = Math.Min(upper, position + 2);
            (comments ??= []).Add(new SourceComment(commentStart, position, IsLine: false));
        }

        return comments ?? EmptySourceComments;
    }

    // Mirrors Printer.writeCommentRangeWorker for multiline comments: continuation
    // lines keep their offset relative to the first comment line, rebased onto the
    // current output indentation.
    private void WriteMultilineBlockComment(SourceText source, int commentStart, int commentEnd)
    {
        var bytes = source.Bytes;
        var lineStart = commentStart;
        while (lineStart > 0 && bytes[lineStart - 1] != (byte)'\n')
        {
            lineStart--;
        }

        var firstIndent = CalculateIndent(bytes, lineStart, commentStart);
        var text = source.ToString(commentStart, commentEnd - commentStart)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var lines = text.Split('\n');
        _writer.Write(lines[0].Trim());
        for (var i = 1; i < lines.Length; i++)
        {
            _writer.WriteLine();
            var content = lines[i].Trim();
            if (content.Length == 0)
            {
                continue;
            }

            var sourceIndent = CalculateIndent(lines[i]);
            var spaces = Math.Max(0, _writer.IndentLevel * 4 - firstIndent + sourceIndent);
            _writer.WriteRaw(new string(' ', spaces));
            _writer.Write(content);
        }
    }

    private static int CalculateIndent(ReadOnlySpan<byte> bytes, int start, int end)
    {
        var indent = 0;
        for (var position = Math.Clamp(start, 0, bytes.Length); position < Math.Min(end, bytes.Length); position++)
        {
            var value = bytes[position];
            if (value == (byte)' ')
            {
                indent++;
            }
            else if (value == (byte)'\t')
            {
                indent += 4 - (indent % 4);
            }
            else if (value is (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                continue;
            }
            else
            {
                break;
            }
        }

        return indent;
    }

    private static int CalculateIndent(string line)
    {
        var indent = 0;
        foreach (var character in line)
        {
            if (character == ' ')
            {
                indent++;
            }
            else if (character == '\t')
            {
                indent += 4 - (indent % 4);
            }
            else
            {
                break;
            }
        }

        return indent;
    }

    private bool WriteSourceComment(SourceText source, SourceComment comment)
    {
        if (!_emittedLeadingComments.Add(comment.Start))
        {
            return false;
        }

        MapSourcePosition(comment.Start);
        if (comment.IsLine)
        {
            _writer.Write(source.ToString(comment.Start, comment.End - comment.Start));
        }
        else
        {
            WriteMultilineBlockComment(source, comment.Start, comment.End);
        }

        MapSourcePosition(comment.End);
        return true;
    }

    // Emit comments from a bounded trivia gap. Same-line comments stay attached to
    // the preceding token; comments on later lines begin at the current output indent.
    private bool EmitCommentsInRange(
        SourceText source,
        int start,
        int end,
        bool pendingBlockSpace = true,
        bool spaceBeforeInlineComment = true,
        bool preserveTrailingBlockCommentLineBreak = true)
    {
        if (_options.RemoveComments || !_sourceMayHaveComments)
        {
            return false;
        }

        var comments = ScanCommentsInRange(source, start, end);
        if (comments.Count == 0)
        {
            return false;
        }

        var wroteAny = false;
        var pendingSpace = false;
        var previousEnd = start;
        for (var i = 0; i < comments.Count; i++)
        {
            var comment = comments[i];
            var startsNewLine = HasLineBreakBetween(source, previousEnd, comment.Start);
            if (_emittedLeadingComments.Contains(comment.Start))
            {
                previousEnd = comment.End;
                continue;
            }

            if (startsNewLine)
            {
                if (!_writer.IsAtStartOfLine)
                {
                    _writer.WriteLine();
                }

                pendingSpace = false;
            }
            else if (pendingSpace || (!_writer.IsAtStartOfLine && spaceBeforeInlineComment))
            {
                _writer.Write(' ');
                pendingSpace = false;
            }

            WriteSourceComment(source, comment);
            wroteAny = true;
            var nextStart = i + 1 < comments.Count ? comments[i + 1].Start : end;
            if (comment.IsLine ||
                (preserveTrailingBlockCommentLineBreak &&
                 HasLineBreakBetween(source, comment.End, nextStart)))
            {
                _writer.WriteLine();
            }
            else
            {
                pendingSpace = pendingBlockSpace;
            }

            previousEnd = comment.End;
        }

        if (pendingSpace)
        {
            _writer.Write(' ');
        }

        return wroteAny;
    }

    // Delimited single-line lists write a space after each comma before leading
    // comments of the next sibling. If those comments start on a later line, the
    // oracle preserves that space before the forced line break.
    private bool EmitCommentsInSiblingGap(SourceText source, int start, int end)
    {
        if (!_sourceMayHaveComments)
        {
            return false;
        }

        SourceComment? firstComment = null;
        foreach (var comment in ScanCommentsInRange(source, start, end))
        {
            if (!_emittedLeadingComments.Contains(comment.Start))
            {
                firstComment = comment;
                break;
            }
        }

        if (firstComment is { } commentToEmit &&
            !_writer.IsAtStartOfLine &&
            HasLineBreakBetween(source, start, commentToEmit.Start))
        {
            _writer.Write(' ');
        }

        return EmitCommentsInRange(source, start, end);
    }

    private bool EmitInlineCommentsInRange(SourceText source, int start, int end)
    {
        if (!_sourceMayHaveComments)
        {
            return false;
        }

        var wroteAny = false;
        foreach (var comment in ScanCommentsInRange(source, start, end))
        {
            if (!WriteSourceComment(source, comment))
            {
                continue;
            }

            wroteAny = true;
            if (comment.IsLine)
            {
                _writer.WriteLine();
            }
            else
            {
                _writer.Write(' ');
            }
        }

        return wroteAny;
    }

    private static bool IsInsideComment(IReadOnlyList<SourceComment> comments, int position)
    {
        foreach (var comment in comments)
        {
            if (position >= comment.Start && position < comment.End)
            {
                return true;
            }
        }

        return false;
    }

    private static int FindLastByteOutsideComments(SourceText source, int start, int end, byte value)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        var comments = ScanCommentsInRange(source, lower, upper);
        for (var position = upper - 1; position >= lower; position--)
        {
            if (bytes[position] == value && !IsInsideComment(comments, position))
            {
                return position;
            }
        }

        return -1;
    }

    private static int FindFirstByteOutsideComments(SourceText source, int start, int end, byte value)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        var comments = ScanCommentsInRange(source, lower, upper);
        for (var position = lower; position < upper; position++)
        {
            if (bytes[position] == value && !IsInsideComment(comments, position))
            {
                return position;
            }
        }

        return -1;
    }
}
