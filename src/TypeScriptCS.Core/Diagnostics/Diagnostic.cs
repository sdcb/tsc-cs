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

    public void Report(SourceText source, TextSpan span, DiagnosticSeverity severity, int code, string message)
    {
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

    public void SortAndDeduplicate()
    {
        _diagnostics.Sort(static (left, right) =>
        {
            var fileComparison = string.CompareOrdinal(left.FilePath, right.FilePath);
            return fileComparison != 0 ? fileComparison : left.Span.Start.CompareTo(right.Span.Start);
        });
    }
}
