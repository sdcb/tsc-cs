using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class CheckerFuzzRobustnessTests
{
    private static readonly string[] Leaves =
    [
        "T", "string", "number", "boolean", "unknown", "any", "never",
        "undefined", "void", "unique symbol", "'literal'", "42",
    ];

    [Fact]
    public void DeterministicGeneratedTypeGraphsCheckWithoutExceptions()
    {
        var random = new DeterministicRandom(0xC0DE_2026u);
        for (var index = 0; index < 120; index++)
        {
            var first = GenerateType(random, depth: 0);
            var second = GenerateType(random, depth: 0);
            var source = $$"""
                type First<T> = {{first}};
                type Second<T> = {{second}};
                declare const input: First<string>;
                const output: Second<number> = input;
                function compare<U>(left: First<U>, right: Second<U>) {
                  return left === right ? left : right;
                }
                """;
            var bytes = Encoding.UTF8.GetBytes(source);
            var firstRun = Check(bytes, $"/fuzz/type-graph-{index}.ts");
            Assert.NotNull(firstRun.Semantics);
            Assert.Empty(firstRun.SyntaxDiagnostics);
            AssertDiagnosticBounds(firstRun.Source, firstRun.Diagnostics);

            if ((index & 7) == 0)
            {
                var secondRun = Check(bytes, $"/fuzz/type-graph-{index}.ts");
                Assert.Equal(
                    firstRun.Diagnostics.Select(static diagnostic => (diagnostic.Code, diagnostic.Span.Start, diagnostic.Span.Length)),
                    secondRun.Diagnostics.Select(static diagnostic => (diagnostic.Code, diagnostic.Span.Start, diagnostic.Span.Length)));
            }
        }
    }

    [Fact]
    public void DeepGeneratedTypeGraphsStayBoundedUnderResourceLimits()
    {
        var random = new DeterministicRandom(0xBADC0DEu);
        for (var index = 0; index < 12; index++)
        {
            var type = GenerateType(random, depth: 0, maxDepth: 7);
            var source = $"type Deep<T> = {type};\ndeclare const value: Deep<string>;\nconst copy: Deep<number> = value;\n";
            var result = Check(Encoding.UTF8.GetBytes(source), $"/fuzz/deep-type-{index}.ts");
            Assert.Empty(result.SyntaxDiagnostics);
            AssertDiagnosticBounds(result.Source, result.Diagnostics);
        }
    }

    private static string GenerateType(DeterministicRandom random, int depth, int maxDepth = 4)
    {
        if (depth >= maxDepth || random.Next(5) == 0)
        {
            return Leaves[random.Next(Leaves.Length)];
        }

        var left = GenerateType(random, depth + 1, maxDepth);
        var right = GenerateType(random, depth + 1, maxDepth);
        return random.Next(10) switch
        {
            0 => $"(({left}) | ({right}))",
            1 => $"(({left}) & ({right}))",
            2 => $"({left})[]",
            3 => $"[head: {left}, tail?: {right}]",
            4 => $"{{ readonly value: {left}; next?: {right} }}",
            5 => $"Promise<{left}>",
            6 => $"Record<string, {left}>",
            7 => $"({{ [K in keyof {{ value: {left} }}]?: {right} }})",
            8 => $"({left} extends {right} ? {left} : {right})",
            _ => $"((...items: ({left})[]) => {right})",
        };
    }

    private static CheckResult Check(byte[] bytes, string path)
    {
        var source = SourceText.FromUtf8(bytes, path);
        var syntaxDiagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, syntaxDiagnostics);
        var checkerDiagnostics = new DiagnosticBag();
        var semantics = new Checker(syntax, checkerDiagnostics).Check();
        return new CheckResult(
            source,
            syntax,
            semantics,
            syntaxDiagnostics.Diagnostics,
            syntaxDiagnostics.Diagnostics.Concat(checkerDiagnostics.Diagnostics).ToArray());
    }

    private static void AssertDiagnosticBounds(SourceText source, IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Assert.InRange(diagnostic.Span.Start, 0, source.Length);
            Assert.InRange(diagnostic.Span.Length, 0, source.Length - diagnostic.Span.Start);
            Assert.InRange(diagnostic.Code, 1000, 99999);
            var start = source.GetLinePosition(diagnostic.Span.Start);
            var end = source.GetLinePosition(diagnostic.Span.End);
            Assert.InRange(start.Line, 0, source.LineCount - 1);
            Assert.InRange(end.Line, start.Line, source.LineCount - 1);
        }
    }

    private sealed record CheckResult(
        SourceText Source,
        SourceFileSyntax Syntax,
        SemanticModel Semantics,
        IReadOnlyList<Diagnostic> SyntaxDiagnostics,
        IReadOnlyList<Diagnostic> Diagnostics);

    private sealed class DeterministicRandom(uint seed)
    {
        private uint _state = seed == 0 ? 0x9E37_79B9u : seed;

        public int Next(int exclusiveUpperBound)
        {
            Assert.True(exclusiveUpperBound > 0);
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int)(_state % (uint)exclusiveUpperBound);
        }
    }
}
