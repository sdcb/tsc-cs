using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

/// <summary>
/// Carries the active checker diagnostics while types are lazily materialized through
/// <see cref="TypeOperations"/>. The pinned checker reports a circular mapped property at the
/// current member-request node, so the deferred evaluator also tracks that request span.
/// </summary>
internal sealed class SemanticDiagnosticContext
{
    [ThreadStatic]
    private static SemanticDiagnosticContext? t_current;

    private readonly HashSet<(int NameStart, int TypeStart)> _reportedMappedCycles = new();
    private readonly Stack<MemberRequestLocation> _memberRequests = new();

    private SemanticDiagnosticContext(SourceText source, DiagnosticBag diagnostics)
    {
        Source = source;
        Diagnostics = diagnostics;
    }

    public static SemanticDiagnosticContext? Current => t_current;

    public SourceText Source { get; }

    public DiagnosticBag Diagnostics { get; }

    public MemberRequestLocation? CurrentMemberRequest =>
        _memberRequests.Count > 0 ? _memberRequests.Peek() : null;

    public static SemanticDiagnosticContext? Push(SourceText source, DiagnosticBag diagnostics)
    {
        var previous = t_current;
        t_current = new SemanticDiagnosticContext(source, diagnostics);
        return previous;
    }

    public static void Restore(SemanticDiagnosticContext? previous) => t_current = previous;

    public void ReportError(TextSpan span, int code, string message) =>
        Diagnostics.ReportError(Source, span, code, message);

    private void PushMemberRequest(string? propertyName, TextSpan span) =>
        _memberRequests.Push(new MemberRequestLocation(propertyName, span));

    internal static MemberRequestScope PushMemberRequestScope(string? propertyName, TextSpan span)
    {
        var context = t_current;
        context?.PushMemberRequest(propertyName, span);
        return new MemberRequestScope(context);
    }

    private void PopMemberRequest()
    {
        if (_memberRequests.Count > 0)
        {
            _memberRequests.Pop();
        }
    }

    public bool TryRecordMappedCycle(int nameStart, int typeStart) =>
        _reportedMappedCycles.Add((nameStart, typeStart));

    internal readonly struct MemberRequestScope(SemanticDiagnosticContext? context) : IDisposable
    {
        public void Dispose() => context?.PopMemberRequest();
    }
}

internal readonly record struct MemberRequestLocation(string? PropertyName, TextSpan Span);
