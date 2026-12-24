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
        if (_diagnostics.Count == 0 || source.LineCount == 0)
        {
            return;
        }

        HashSet<int>? suppressedLines = null;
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
            var position = 0;
            while (position < bytes.Length && bytes[position] is (byte)' ' or (byte)'\t')
            {
                position++;
            }

            var isLineComment = position + 1 < bytes.Length && bytes[position] == '/' && bytes[position + 1] == '/';
            var isBlockComment = position + 1 < bytes.Length && bytes[position] == '/' && bytes[position + 1] == '*';
            if ((isLineComment || isBlockComment) &&
                bytes[position..].IndexOf("@ts-ignore"u8) >= 0)
            {
                suppressedLines ??= [];
                suppressedLines.Add(line + 1);
            }
        }

        if (suppressedLines is null)
        {
            return;
        }

        _diagnostics.RemoveAll(diagnostic =>
            string.Equals(diagnostic.FilePath, source.FilePath, StringComparison.OrdinalIgnoreCase) &&
            suppressedLines.Contains(source.GetLinePosition(diagnostic.Span.Start).Line));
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
