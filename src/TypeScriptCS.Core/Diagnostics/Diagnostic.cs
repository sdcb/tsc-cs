using TypeScriptCS.Text;

namespace TypeScriptCS.Diagnostics;

public enum DiagnosticSeverity
{
    Suggestion,
    Message,
    Warning,
    Error,
}

public enum CommentDirectiveKind
{
    Ignore,
    ExpectError,
}

public readonly record struct CommentDirective(TextSpan Span, CommentDirectiveKind Kind);

public sealed record Diagnostic(
    string FilePath,
    TextSpan Span,
    DiagnosticSeverity Severity,
    int Code,
    string Message);

public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly HashSet<Diagnostic> _parseDiagnostics = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _usedExpectErrorDirectiveStarts = [];
    private bool _reportedUnusedExpectErrorDirectives;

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

        _parseDiagnostics.RemoveWhere(diagnostic => !_diagnostics.Contains(
            diagnostic,
            ReferenceEqualityComparer.Instance));
    }

    internal void ReplaceWith(IReadOnlyList<Diagnostic> diagnostics)
    {
        _diagnostics.Clear();
        _diagnostics.AddRange(diagnostics);
        _parseDiagnostics.RemoveWhere(diagnostic => !diagnostics.Contains(
            diagnostic,
            ReferenceEqualityComparer.Instance));
    }

    internal void MarkParseDiagnosticBoundary()
    {
        _parseDiagnostics.Clear();
        foreach (var diagnostic in _diagnostics)
        {
            _parseDiagnostics.Add(diagnostic);
        }
    }

    internal List<Diagnostic> ExtractParseGrammarDiagnostics()
    {
        var extracted = new List<Diagnostic>();
        for (var index = _diagnostics.Count - 1; index >= 0; index--)
        {
            if (_diagnostics[index].Code is
                1009 or 1028 or 1029 or 1030 or 1031 or 1044 or 1070 or 1071 or 1090 or 1184 or 1231 or 1232 or 1233 or 1234 or 1235 or 1242 or 1243 or 1244 or 1253 or 1258 or 1274 or 1275 or 1276 or 1319 or 18010 or 2404 or 2483)
            {
                extracted.Add(_diagnostics[index]);
                _diagnostics.RemoveAt(index);
            }
        }

        extracted.Reverse();
        return extracted;
    }

    internal void AppendRange(IReadOnlyList<Diagnostic> diagnostics)
    {
        if (diagnostics.Count > 0)
        {
            _diagnostics.AddRange(diagnostics);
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

    internal void RemoveSuppressedByComments(
        SourceText source,
        IReadOnlyList<CommentDirective> directives,
        bool reportUnused,
        bool consumeExpectErrors = true)
    {
        if (directives.Count == 0)
        {
            return;
        }

        if (source.LineCount == 0)
        {
            return;
        }

        Dictionary<int, CommentDirective>? directivesByLine = null;
        foreach (var directive in directives)
        {
            var line = source.GetLinePosition(directive.Span.Start).Line;
            directivesByLine ??= [];
            directivesByLine[line] = directive;
        }

        if (directivesByLine is not null)
        {
            for (var index = _diagnostics.Count - 1; index >= 0; index--)
            {
                var diagnostic = _diagnostics[index];
                if (!string.Equals(diagnostic.FilePath, source.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (_parseDiagnostics.Contains(diagnostic) &&
                    diagnostic.Code is not (1009 or 1029 or 1030 or 1044 or 1070 or 1071 or 1184 or 1231 or 1232 or 1233 or 1234 or 1235 or 1242 or 1243 or 1244 or 1253 or 1258 or 1275 or 1276 or 1319 or 2404 or 2483))
                {
                    continue;
                }

                var diagnosticLine = source.GetLinePosition(diagnostic.Span.Start).Line;
                for (var line = diagnosticLine - 1; line >= 0; line--)
                {
                    if (directivesByLine.TryGetValue(line, out var directive))
                    {
                        if (consumeExpectErrors && directive.Kind == CommentDirectiveKind.ExpectError)
                        {
                            _usedExpectErrorDirectiveStarts.Add(directive.Span.Start);
                        }

                        _diagnostics.RemoveAt(index);
                        _parseDiagnostics.Remove(diagnostic);

                        break;
                    }

                    if (!IsBlankOrCommentOnlyLine(source, line))
                    {
                        break;
                    }
                }
            }
        }

        if (reportUnused && !_reportedUnusedExpectErrorDirectives && directivesByLine is not null)
        {
            _reportedUnusedExpectErrorDirectives = true;
            var added = false;
            // Provenance: pinned typescript-go internal/compiler/program.go returns
            // directivesByLine and reports unused TS2578 entries from that final-per-line map.
            // An earlier directive overwritten by a later same-line comment is not reported.
            foreach (var directive in directivesByLine.Values)
            {
                if (directive.Kind != CommentDirectiveKind.ExpectError ||
                    !_usedExpectErrorDirectiveStarts.Add(directive.Span.Start))
                {
                    continue;
                }

                _diagnostics.Add(new Diagnostic(
                    source.FilePath,
                    directive.Span,
                    DiagnosticSeverity.Error,
                    2578,
                    DiagnosticMessages.Format(2578)));
                added = true;
            }

            if (added)
            {
                SortAndDeduplicate();
            }
        }
    }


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
        return current == '/' && next == '/';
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
