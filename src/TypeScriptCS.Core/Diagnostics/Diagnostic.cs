using TypeScriptCS.Text;

namespace TypeScriptCS.Diagnostics;

public enum DiagnosticSeverity
{
    Suggestion,
    Message,
    Warning,
    Error,
}

public sealed record Diagnostic(
    string FilePath,
    TextSpan Span,
    DiagnosticSeverity Severity,
    int Code,
    string Message);

public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _diagnostics = [];

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public bool HasErrors => _diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    public bool HasWarnings => _diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning);

    internal bool SuppressFurtherReports { get; set; }

    public int Count => _diagnostics.Count;

    public void Truncate(int count)
    {
        if (count < 0 || count > _diagnostics.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (count < _diagnostics.Count)
        {
            _diagnostics.RemoveRange(count, _diagnostics.Count - count);
        }
    }

    public void Report(SourceText source, TextSpan span, DiagnosticSeverity severity, int code, string message)
    {
        if (SuppressFurtherReports)
        {
            return;
        }

        _diagnostics.Add(new Diagnostic(source.FilePath, span, severity, code, message));
    }

    public void ReportError(SourceText source, TextSpan span, int code, string message)
    {
        Report(source, span, DiagnosticSeverity.Error, code, message);
    }

    public void AddRange(DiagnosticBag other)
    {
        _diagnostics.AddRange(other._diagnostics);
    }

    internal void RemoveSuppressedByComments(SourceText source)
    {
        if (source.LineCount == 0)
        {
            return;
        }

        HashSet<int>? directiveLines = null;
        for (var line = 0; line < source.LineCount; line++)
        {
            var start = source.GetLineStart(line);
            var nextStart = line + 1 < source.LineCount ? source.GetLineStart(line + 1) : source.Length;
            var end = nextStart;
            while (end > start && source[end - 1] is (byte)'\r' or (byte)'\n')
            {
                end--;
            }

            var bytes = source.Bytes[start..end];
            var directiveBytes = GetDirectiveCommentBytes(bytes);
            if (directiveBytes.Length == 0)
            {
                continue;
            }

            directiveLines ??= [];
            directiveLines.Add(line);
        }

        if (directiveLines is null)
        {
            return;
        }

        for (var index = _diagnostics.Count - 1; index >= 0; index--)
        {
            var diagnostic = _diagnostics[index];
            if (!string.Equals(diagnostic.FilePath, source.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var diagnosticLine = source.GetLinePosition(diagnostic.Span.Start).Line;
            for (var line = diagnosticLine - 1; line >= 0; line--)
            {
                if (directiveLines.Contains(line))
                {
                    _diagnostics.RemoveAt(index);
                    break;
                }

                if (!IsBlankOrCommentOnlyLine(source, line))
                {
                    break;
                }
            }
        }
    }

    private static ReadOnlySpan<byte> GetDirectiveCommentBytes(ReadOnlySpan<byte> bytes)
    {
        var firstNonWhitespace = 0;
        while (firstNonWhitespace < bytes.Length && bytes[firstNonWhitespace] is (byte)' ' or (byte)'\t')
        {
            firstNonWhitespace++;
        }

        // Preserve block-comment directive support (including multi-line block comments whose
        // opening line carries the directive).
        if (firstNonWhitespace + 1 < bytes.Length &&
            bytes[firstNonWhitespace] == '/' &&
            bytes[firstNonWhitespace + 1] == '*')
        {
            return HasDirectiveMarker(bytes[firstNonWhitespace..])
                ? bytes[firstNonWhitespace..]
                : ReadOnlySpan<byte>.Empty;
        }

        // Line comments may follow code on the same line (for example `cond ? a : // @ts-expect-error`).
        // Skip quoted strings and templates so directive-like text inside literals is ignored.
        var inSingle = false;
        var inDouble = false;
        var inTemplate = false;
        for (var i = 0; i < bytes.Length; i++)
        {
            var current = bytes[i];
            if (inSingle || inDouble || inTemplate)
            {
                if (current == (byte)'\\')
                {
                    i++;
                    continue;
                }

                if (inSingle && current == (byte)'\'') inSingle = false;
                else if (inDouble && current == (byte)'"') inDouble = false;
                else if (inTemplate && current == (byte)'`') inTemplate = false;
                continue;
            }

            if (current == (byte)'\'') inSingle = true;
            else if (current == (byte)'"') inDouble = true;
            else if (current == (byte)'`') inTemplate = true;
            else if (current == (byte)'/' && i + 1 < bytes.Length && bytes[i + 1] == '/')
            {
                var comment = bytes[i..];
                return HasDirectiveMarker(comment) ? comment : ReadOnlySpan<byte>.Empty;
            }
            else if (current == (byte)'/' && i + 1 < bytes.Length && bytes[i + 1] == '*')
            {
                var close = bytes[(i + 2)..].IndexOf("*/"u8);
                if (close < 0)
                {
                    return ReadOnlySpan<byte>.Empty;
                }

                var end = i + 2 + close + 2;
                var comment = bytes[i..end];
                if (HasDirectiveMarker(comment))
                {
                    return comment;
                }

                i = end - 1;
            }
        }

        return ReadOnlySpan<byte>.Empty;
    }

    private static bool HasDirectiveMarker(ReadOnlySpan<byte> commentBytes) =>
        commentBytes.IndexOf("@ts-ignore"u8) >= 0 ||
        commentBytes.IndexOf("@ts-expect-error"u8) >= 0;

    private static bool IsBlankOrCommentOnlyLine(SourceText source, int line)
    {
        var start = source.GetLineStart(line);
        var nextStart = line + 1 < source.LineCount ? source.GetLineStart(line + 1) : source.Length;
        var end = nextStart;
        while (end > start && source[end - 1] is (byte)'\r' or (byte)'\n')
        {
            end--;
        }

        var position = start;
        while (position < end && source[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        if (position >= end)
        {
            return true;
        }

        var current = source[position];
        var next = position + 1 < end ? source[position + 1] : (byte)0;
        return current == '*' ||
            current == '/' && (next == '/' || next == '*');
    }

    public void SortAndDeduplicate()
    {
        _diagnostics.Sort(static (left, right) =>
        {
            var fileComparison = string.CompareOrdinal(left.FilePath, right.FilePath);
            if (fileComparison != 0)
            {
                return fileComparison;
            }

            var startComparison = left.Span.Start.CompareTo(right.Span.Start);
            if (startComparison != 0)
            {
                return startComparison;
            }

            var lengthComparison = left.Span.Length.CompareTo(right.Span.Length);
            if (lengthComparison != 0)
            {
                return lengthComparison;
            }

            var codeComparison = left.Code.CompareTo(right.Code);
            return codeComparison != 0 ? codeComparison : string.CompareOrdinal(left.Message, right.Message);
        });

        if (_diagnostics.Count < 2)
        {
            return;
        }

        var writeIndex = 1;
        for (var readIndex = 1; readIndex < _diagnostics.Count; readIndex++)
        {
            if (_diagnostics[readIndex] == _diagnostics[writeIndex - 1])
            {
                continue;
            }

            _diagnostics[writeIndex++] = _diagnostics[readIndex];
        }

        if (writeIndex < _diagnostics.Count)
        {
            _diagnostics.RemoveRange(writeIndex, _diagnostics.Count - writeIndex);
        }
    }
}
