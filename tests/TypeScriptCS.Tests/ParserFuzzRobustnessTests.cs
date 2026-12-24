using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserFuzzRobustnessTests
{
    private static readonly string[] ValidSeeds =
    [
        """
        interface Box<T extends string = string> {
          readonly value: T;
          map<U>(fn: (value: T) => U): Box<U>;
        }
        const result = value satisfies Box<"ok">;
        """,
        """
        type Selected<T> = {
          readonly [K in keyof T as K extends string ? `get${Capitalize<K>}` : never]-?: T[K];
        };
        declare const selected: Selected<{ name: string; count: number }>;
        """,
        """
        @sealed
        class Example<T> extends Base<T> {
          accessor #state = 1;
          static { this.ready ??= true; }
          async *items(input?: readonly T[]): AsyncGenerator<T> {
            yield* input ?? [];
          }
        }
        """,
        """
        export const view = <Props extends { id: string }>(props: Props) => (
          <section data-id={props.id}>
            <>{props.children}</>
          </section>
        );
        """,
        """
        function* walk(node: Node): Generator<string> {
          for (const child of node.children ?? []) {
            yield child.kind === "leaf" ? child.name : yield* walk(child);
          }
        }
        """,
        """
        const pattern = /(?<name>[a-z]+)k<name>/giu;
        const template = `prefix-${(value as string | undefined) ?? "fallback"}-${pattern.source}`;
        const regex = /😀/v;
        """,
    ];

    private static readonly string[] TokenSoup =
    [
        "type", "interface", "class", "extends", "implements", "readonly", "infer", "keyof", "typeof",
        "T", "U", "x", "y", "<", ">", "(", ")", "{", "}", "[", "]", "=>", ":", ";", ",", ".", "...", "?",
        ".", "?.", "??", "??=", "|", "&", "=", "+", "-", "*", "/", "%", "++", "--", "==", "===",
        "!", "~", "@", "#", "`", ", ", "'text'", "\"text\"", "123", "/re/g", "// comment\n",
        "/* comment */", "\r\n", "\0", "<!--", "-->", "</", "/>",
    ];

    [Fact]
    public void DeterministicMutationsPreserveDiagnosticAndSpanInvariants()
    {
        var random = new DeterministicRandom(0x5EED_2026);
        var cases = 0;
        foreach (var seed in ValidSeeds)
        {
            var bytes = Encoding.UTF8.GetBytes(seed);
            var variants = new List<(string Path, byte[] Bytes)>();
            for (var index = 0; index < 20; index++)
            {
                variants.Add(($"/fuzz/seed-{index}.tsx", Mutate(bytes, random)));
            }

            foreach (var (path, mutated) in variants)
            {
                AssertParseInvariants(path, mutated, verifyDeterminism: true);
                cases++;
            }
        }

        Assert.Equal(ValidSeeds.Length * 20, cases);
    }

    [Fact]
    public void MalformedUtf8AndControlBytesStayBounded()
    {
        byte[][] cases =
        [
            [0x00, 0x00, 0x00],
            [0xFF, 0xFE, 0xFD, 0xFC],
            [0xC0, 0xAF, 0xE0, 0x80, 0xAF, 0xF0, 0x80, 0x80, 0xAF],
            [0xED, 0xA0, 0x80, 0xED, 0xB0, 0x80],
            [0xEF, 0xBB, 0xBF, 0x63, 0x6F, 0x6E, 0x73, 0x74, 0x20, 0xFF, 0x78, 0x3D, 0x31, 0x3B],
            [0x2F, 0x2F, 0x20, 0xE2, 0x82, 0x0A, 0x63, 0x6F, 0x6E, 0x73, 0x74, 0x20, 0x78],
            [0x60, 0xF0, 0x9F, 0x98, 0x80, 0x24, 0x7B, 0x00, 0x7D, 0x60],
            [0x2F, 0x2A, 0xE4, 0xB8, 0x2A, 0x2F, 0x0D, 0x0A, 0x2F, 0x2F, 0xE4, 0xB8],
        ];

        for (var index = 0; index < cases.Length; index++)
        {
            var parsed = AssertParseInvariants($"/fuzz/damaged-{index}.tsx", cases[index], verifyDeterminism: true);
            Assert.NotNull(parsed);
            if (index < 4)
            {
                Assert.NotEmpty(parsed.Diagnostics);
            }
        }
    }

    [Fact]
    public void RandomTokenSoupIsDeterministicAndSpanSafe()
    {
        var random = new DeterministicRandom(0xC0FFEE26u);
        for (var caseIndex = 0; caseIndex < 160; caseIndex++)
        {
            var tokenCount = 8 + random.Next(64);
            var builder = new StringBuilder();
            for (var tokenIndex = 0; tokenIndex < tokenCount; tokenIndex++)
            {
                builder.Append(TokenSoup[random.Next(TokenSoup.Length)]);
                if (random.Next(3) != 0)
                {
                    builder.Append(random.Next(4) == 0 ? '\n' : ' ');
                }
            }

            var bytes = Encoding.UTF8.GetBytes(builder.ToString());
            AssertParseInvariants($"/fuzz/soup-{caseIndex}.tsx", bytes, verifyDeterminism: true);
        }
    }

    [Fact]
    public void ValidSeedCorpusParsesAndChecksWithoutExceptions()
    {
        foreach (var seed in ValidSeeds)
        {
            var bytes = Encoding.UTF8.GetBytes(seed);
            var source = SourceText.FromUtf8(bytes, "/fuzz/valid.tsx");
            var diagnostics = new DiagnosticBag();
            var syntax = Parser.ParseSourceFile(source, diagnostics);

            _ = new Checker(syntax, diagnostics).Check();
            AssertDiagnosticBounds(source, diagnostics.Diagnostics);
        }
    }

    private static ParsedResult AssertParseInvariants(string path, byte[] bytes, bool verifyDeterminism)
    {
        var source = SourceText.FromUtf8(bytes, path);
        var first = Parse(source);
        Assert.InRange(first.Syntax.Span.Start, 0, source.Length);
        Assert.InRange(first.Syntax.Span.End, first.Syntax.Span.Start, source.Length);
        AssertDiagnosticBounds(source, first.Diagnostics);

        if (verifyDeterminism)
        {
            var second = Parse(SourceText.FromUtf8(bytes, path));
            Assert.Equal(first.Syntax.Statements.Count, second.Syntax.Statements.Count);
            Assert.Equal(
                first.Diagnostics.Select(static diagnostic => (diagnostic.Code, diagnostic.Span.Start, diagnostic.Span.Length)),
                second.Diagnostics.Select(static diagnostic => (diagnostic.Code, diagnostic.Span.Start, diagnostic.Span.Length)));
        }

        return first;
    }

    private static ParsedResult Parse(SourceText source)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, diagnostics);
        return new ParsedResult(syntax, diagnostics.Diagnostics);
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
            Assert.InRange(start.Character, 0, source.Length * 2);
            Assert.InRange(end.Character, 0, source.Length * 2);
        }
    }

    private static byte[] Mutate(byte[] seed, DeterministicRandom random)
    {
        var buffer = seed.ToList();
        var mutationCount = 1 + random.Next(5);
        for (var mutation = 0; mutation < mutationCount; mutation++)
        {
            var op = random.Next(5);
            if (buffer.Count == 0)
            {
                buffer.Add((byte)random.Next(256));
                continue;
            }

            var index = random.Next(buffer.Count);
            switch (op)
            {
                case 0:
                    buffer.RemoveRange(index, buffer.Count - index);
                    break;
                case 1:
                    var length = Math.Min(1 + random.Next(Math.Min(12, buffer.Count)), buffer.Count - index);
                    buffer.RemoveRange(index, length);
                    break;
                case 2:
                    var copyLength = Math.Min(1 + random.Next(8), buffer.Count - index);
                    buffer.InsertRange(index, buffer.GetRange(index, copyLength));
                    break;
                case 3:
                    byte[] damaged = [0x00, 0xFF, 0xC0, 0xAF, 0xED, 0xA0, 0x80, (byte)'`', (byte)'>', (byte)'{'];
                    buffer.Insert(index, damaged[random.Next(damaged.Length)]);
                    break;
                default:
                    buffer[index] = (byte)random.Next(256);
                    break;
            }

            if (buffer.Count > 4096)
            {
                buffer.RemoveRange(4096, buffer.Count - 4096);
            }
        }

        return buffer.ToArray();
    }

    private sealed record ParsedResult(SourceFileSyntax Syntax, IReadOnlyList<Diagnostic> Diagnostics);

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
