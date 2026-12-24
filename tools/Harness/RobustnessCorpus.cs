using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TypeScriptCS.Harness;

internal sealed record RobustnessCaseDefinition(
    string Id,
    string Category,
    string Description,
    bool IncludeInSample,
    uint SeedSalt);

internal sealed class GeneratedRobustnessCase
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }
    public required uint GeneratorSeed { get; init; }
    public required string CaseFingerprint { get; init; }
    public required List<GeneratedRobustnessFile> Files { get; init; }
}

internal sealed class GeneratedRobustnessFile
{
    public required string RelativePath { get; init; }
    public required long Bytes { get; init; }
    public required string Sha256 { get; init; }
    public required byte[] Content { get; init; }
}

internal static class RobustnessCorpus
{
    private static readonly string[] TokenSoup =
    [
        "type", "interface", "class", "extends", "implements", "readonly", "infer", "keyof", "typeof", "unique",
        "declare", "abstract", "namespace", "enum", "const", "let", "var", "function", "async", "await",
        "return", "if", "else", "switch", "case", "default", "export", "import", "from", "as", "satisfies",
        "T", "U", "x", "y", "value", "<div>", "</div>", "<>", "</>", "{", "}", "(", ")", "[", "]",
        "<", ">", "=>", ":", ";", ",", ".", "...", "?", "?.", "??", "??=", "|", "&", "=", "+", "-",
        "*", "/", "%", "++", "--", "==", "===", "!=", "!==", "!", "~", "@", "#", "`", "'text'",
        "\"text\"", "123", "0x2a", "/re/g", "// comment\n", "/* comment */", "\r\n", "\n", "\t",
        "{/*x*/}", "日本語", "😀", "\0", "\u0001", "\u007f",
    ];

    public static readonly RobustnessCaseDefinition[] All =
    [
        new("malformed-utf8-nul-controls-ts", "malformed-utf8", "NUL, C0 controls, and DEL in TypeScript source", true, 1),
        new("malformed-utf8-overlong-ts", "malformed-utf8", "Overlong, lone-continuation, truncated, and FE/FF byte sequences", true, 2),
        new("malformed-utf8-surrogates-ts", "malformed-utf8", "Encoded UTF-16 surrogates and out-of-range scalar values", false, 3),
        new("malformed-utf8-bom-mixed-ts", "malformed-utf8", "UTF-8 BOM mixed with malformed sequences and valid Unicode", false, 4),
        new("malformed-utf8-controls-tsx", "malformed-utf8", "Malformed bytes and controls inside TSX attributes and children", true, 5),
        new("malformed-utf8-random-tsx", "malformed-utf8", "Seed-driven raw byte mutations in TS/TSX", false, 6),
        new("deep-parentheses-ts", "deep-nesting", "2,048 nested expression parentheses", true, 7),
        new("deep-prefix-type-operators-ts", "deep-nesting", "1,024 keyof, 512 readonly, and 512 unique type operators", true, 8),
        new("deep-union-chain-ts", "deep-nesting", "1,024 left-nested parenthesized union types", true, 9),
        new("deep-arrow-types-ts", "deep-nesting", "512 nested arrow function types", true, 10),
        new("deep-jsx-elements-tsx", "deep-nesting", "512 nested JSX elements", true, 11),
        new("deep-binary-add-chain-ts", "deep-nesting", "4,096-term left-associative addition chain", true, 12),
        new("deep-binary-logical-chain-ts", "deep-nesting", "2,048-term left-associative logical AND chain", false, 13),
        new("long-identifier-ts", "long-tokens", "65,536-character identifier", true, 14),
        new("long-string-ts", "long-tokens", "1 MiB escape-heavy string literal", true, 15),
        new("long-comment-ts", "long-tokens", "1 MiB block comment and 256 KiB line comment", true, 16),
        new("limits-diagnostic-storm-ts", "limits", "2,048 malformed declarations producing many diagnostics", true, 17),
        new("large-flat-module-ts", "large-input", "8,192 generated top-level declarations", false, 18),
        new("graph-chain-128-ts", "module-graph", "128-module linear import chain", true, 19),
        new("graph-diamond-192-ts", "module-graph", "192-module layered diamond import graph", false, 20),
        new("fuzz-token-soup-01", "token-soup", "Deterministic 128-token TSX soup", true, 21),
        new("fuzz-token-soup-02", "token-soup", "Deterministic 192-token TS soup", true, 22),
        new("fuzz-token-soup-03", "token-soup", "Deterministic 256-token TSX soup", false, 23),
        new("fuzz-token-soup-04", "token-soup", "Deterministic 384-token TS soup", false, 24),
        new("fuzz-token-soup-05", "token-soup", "Deterministic 512-token TSX soup", false, 25),
        new("fuzz-token-soup-06", "token-soup", "Deterministic 768-token TS soup", false, 26),
        new("fuzz-token-soup-large-ts", "token-soup", "Deterministic 4,096-token TS soup", false, 27),
    ];

    public static GeneratedRobustnessCase Generate(RobustnessCaseDefinition definition, uint rootSeed)
    {
        var generatorSeed = DeterministicRandom.DeriveSeed(rootSeed, definition.SeedSalt);
        var sources = definition.Id switch
        {
            "malformed-utf8-nul-controls-ts" => GenerateNulControls(),
            "malformed-utf8-overlong-ts" => GenerateOverlongUtf8(),
            "malformed-utf8-surrogates-ts" => GenerateSurrogateUtf8(),
            "malformed-utf8-bom-mixed-ts" => GenerateBomMixedUtf8(),
            "malformed-utf8-controls-tsx" => GenerateControlTsx(),
            "malformed-utf8-random-tsx" => GenerateRandomBytesTsx(generatorSeed),
            "deep-parentheses-ts" => GenerateDeepParentheses(),
            "deep-prefix-type-operators-ts" => GenerateDeepPrefixTypeOperators(),
            "deep-union-chain-ts" => GenerateDeepUnionChain(),
            "deep-arrow-types-ts" => GenerateDeepArrowTypes(),
            "deep-jsx-elements-tsx" => GenerateDeepJsxElements(),
            "deep-binary-add-chain-ts" => GenerateBinaryChain("+", "1"),
            "deep-binary-logical-chain-ts" => GenerateBinaryChain("&&", "flag", "declare const flag: boolean;\n"),
            "long-identifier-ts" => GenerateLongIdentifier(),
            "long-string-ts" => GenerateLongString(),
            "long-comment-ts" => GenerateLongComment(),
            "limits-diagnostic-storm-ts" => GenerateDiagnosticStorm(),
            "large-flat-module-ts" => GenerateLargeFlatModule(),
            "graph-chain-128-ts" => GenerateChainGraph(generatorSeed),
            "graph-diamond-192-ts" => GenerateDiamondGraph(generatorSeed),
            "fuzz-token-soup-01" => GenerateTokenSoup(generatorSeed, 128, ".tsx"),
            "fuzz-token-soup-02" => GenerateTokenSoup(generatorSeed, 192, ".ts"),
            "fuzz-token-soup-03" => GenerateTokenSoup(generatorSeed, 256, ".tsx"),
            "fuzz-token-soup-04" => GenerateTokenSoup(generatorSeed, 384, ".ts"),
            "fuzz-token-soup-05" => GenerateTokenSoup(generatorSeed, 512, ".tsx"),
            "fuzz-token-soup-06" => GenerateTokenSoup(generatorSeed, 768, ".ts"),
            "fuzz-token-soup-large-ts" => GenerateTokenSoup(generatorSeed, 4096, ".ts"),
            _ => throw new InvalidOperationException($"Unknown robustness case '{definition.Id}'."),
        };

        return Build(definition, generatorSeed, sources);
    }

    public static string ComputeCorpusFingerprint(IEnumerable<GeneratedRobustnessCase> cases)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var item in cases.OrderBy(static item => item.Id, StringComparer.Ordinal))
        {
            AppendLengthPrefixed(hash, Encoding.UTF8.GetBytes(item.Id));
            AppendLengthPrefixed(hash, Encoding.UTF8.GetBytes(item.CaseFingerprint));
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static GeneratedRobustnessCase Build(
        RobustnessCaseDefinition definition,
        uint generatorSeed,
        IReadOnlyList<GeneratedSource> sources)
    {
        var hasJsx = sources.Any(static source =>
            source.RelativePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
            source.RelativePath.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase));
        var allSources = sources.ToList();
        allSources.Add(new GeneratedSource("tsconfig.json", CreateTsConfig(hasJsx)));
        allSources.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));

        var files = new List<GeneratedRobustnessFile>(allSources.Count);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var source in allSources)
        {
            var sha256 = Convert.ToHexString(SHA256.HashData(source.Content)).ToLowerInvariant();
            files.Add(new GeneratedRobustnessFile
            {
                RelativePath = source.RelativePath,
                Bytes = source.Content.LongLength,
                Sha256 = sha256,
                Content = source.Content,
            });
            AppendLengthPrefixed(hash, Encoding.UTF8.GetBytes(source.RelativePath));
            AppendLengthPrefixed(hash, source.Content);
        }

        return new GeneratedRobustnessCase
        {
            Id = definition.Id,
            Category = definition.Category,
            Description = definition.Description,
            GeneratorSeed = generatorSeed,
            CaseFingerprint = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
            Files = files,
        };
    }

    private static IReadOnlyList<GeneratedSource> GenerateNulControls()
    {
        byte[] controls = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x0B, 0x0C, 0x0E, 0x0F, 0x10, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x7F];
        var bytes = new List<byte>();
        bytes.AddRange(Utf8("export const before = 1;\n/*"));
        bytes.AddRange(controls);
        bytes.AddRange(Utf8("*/\n"));
        bytes.AddRange(controls);
        bytes.AddRange(Utf8("\nexport const after = 2;\n"));
        return [new("src/index.ts", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateOverlongUtf8()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Utf8("export const marker = \""));
        bytes.AddRange(Raw(0xC0, 0xAF, 0xE0, 0x80, 0xAF, 0xF0, 0x80, 0x80, 0xAF, 0x80, 0xBF));
        bytes.AddRange(Utf8("\";\nconst "));
        bytes.AddRange(Raw(0xC0, 0xAF, 0xE0, 0x9F, 0xBF, 0xF0, 0x8F, 0xBF, 0xBF));
        bytes.AddRange(Utf8(" = 1;\n// "));
        bytes.AddRange(Raw(0xC2, 0xE2, 0x82, 0xF0, 0x9F, 0x98, 0xFE, 0xFF));
        bytes.AddRange(Utf8("\nexport const ok = 3;\n"));
        return [new("src/index.ts", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateSurrogateUtf8()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Utf8("export const surrogateText = \""));
        bytes.AddRange(Raw(0xED, 0xA0, 0x80, 0xED, 0xB0, 0x80, 0xED, 0xBF, 0xBF));
        bytes.AddRange(Utf8(" valid 😀 \" + '\"' + \""));
        bytes.AddRange(Raw(0xF4, 0x90, 0x80, 0x80, 0xF5, 0x80, 0x80, 0x80, 0xF8, 0x88, 0x80, 0x80, 0x80));
        bytes.AddRange(Utf8("\";\nconst "));
        bytes.AddRange(Raw(0xFC, 0x84, 0x80, 0x80, 0x80, 0x80, 0xED, 0xA0, 0x80));
        bytes.AddRange(Utf8(" = 1;\n"));
        return [new("src/index.ts", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateBomMixedUtf8()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Raw(0xEF, 0xBB, 0xBF));
        bytes.AddRange(Utf8("export const bomOk = '日本語😀';\n/* valid "));
        bytes.AddRange(Raw(0x80, 0xC0, 0xAF));
        bytes.AddRange(Utf8(" */\nexport const template = `ok${"));
        bytes.AddRange(Raw(0xE4, 0xB8, 0xFF, 0xED, 0xA0, 0x80));
        bytes.AddRange(Utf8("}`;\n"));
        return [new("src/index.ts", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateControlTsx()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Utf8("export const view = (\n  <section data-raw=\""));
        bytes.AddRange(Raw(0x00, 0x01, 0x08, 0x0B, 0x0C, 0x1F, 0x7F));
        bytes.AddRange(Utf8("\">\n    child"));
        bytes.AddRange(Raw(0xFF, 0xFE, 0xC0, 0xAF, 0xED, 0xA0, 0x80));
        bytes.AddRange(Utf8("\n  </section>\n);\n"));
        return [new("src/index.tsx", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateRandomBytesTsx(uint seed)
    {
        var random = new DeterministicRandom(seed);
        var bytes = new List<byte>();
        bytes.AddRange(Utf8("export const randomBytes = \""));
        for (var index = 0; index < 2048; index++)
        {
            bytes.Add(random.NextByte());
        }

        bytes.AddRange(Utf8("\";\nexport const view = <div>{\""));
        for (var index = 0; index < 512; index++)
        {
            bytes.Add(random.NextByte());
        }

        bytes.AddRange(Utf8("\"}</div>;\n"));
        return [new("src/index.tsx", bytes.ToArray())];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDeepParentheses()
    {
        const int depth = 2048;
        var builder = new StringBuilder(depth * 2 + 64);
        builder.Append("export const deepParens = ");
        builder.Append('(', depth);
        builder.Append('1');
        builder.Append(')', depth);
        builder.Append(";\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDeepPrefixTypeOperators()
    {
        var builder = new StringBuilder(40_000);
        builder.Append("declare const anchor: { a: { b: number } };\nexport type KeyofChain = ");
        for (var index = 0; index < 1024; index++)
        {
            builder.Append("keyof ");
        }

        builder.Append("typeof anchor;\nexport type ReadonlyChain = ");
        for (var index = 0; index < 512; index++)
        {
            builder.Append("readonly ");
        }

        builder.Append("number[];\nexport type UniqueChain = ");
        for (var index = 0; index < 512; index++)
        {
            builder.Append("unique ");
        }

        builder.Append("symbol;\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDeepUnionChain()
    {
        const int depth = 1024;
        var builder = new StringBuilder(depth * 16);
        builder.Append("export type DeepUnion = ");
        builder.Append('(', depth - 2);
        builder.Append("\"u0000\" | \"u0001\"");
        for (var index = 2; index < depth; index++)
        {
            builder.Append(") | \"");
            builder.Append(index.ToString("D4", CultureInfo.InvariantCulture));
            builder.Append('"');
        }

        builder.Append(";\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDeepArrowTypes()
    {
        const int depth = 512;
        var builder = new StringBuilder(depth * 20);
        builder.Append("export type DeepArrow = ");
        for (var index = 0; index < depth; index++)
        {
            builder.Append("(x: ");
        }

        builder.Append("number");
        for (var index = 0; index < depth; index++)
        {
            builder.Append(") => number");
        }

        builder.Append(";\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDeepJsxElements()
    {
        const int depth = 512;
        var builder = new StringBuilder(depth * 12 + 128);
        builder.Append("export const deepJsx = (\n");
        for (var index = 0; index < depth; index++)
        {
            builder.Append("<div>");
        }

        builder.Append("<span data-depth=\"512\" />");
        for (var index = 0; index < depth; index++)
        {
            builder.Append("</div>");
        }

        builder.Append("\n);\n");
        const string jsxTypes = """
            declare namespace JSX {
              interface IntrinsicElements {
                div: { children?: unknown };
                span: { children?: unknown; "data-depth"?: string };
              }
            }
            """;
        return
        [
            new("src/index.tsx", Utf8(builder.ToString())),
            new("src/jsx.d.ts", Utf8(jsxTypes)),
        ];
    }

    private static IReadOnlyList<GeneratedSource> GenerateBinaryChain(string operatorText, string operand, string prefix = "")
    {
        var terms = operatorText == "+" ? 4096 : 2048;
        var builder = new StringBuilder(terms * (operatorText.Length + operand.Length + 2) + prefix.Length + 64);
        builder.Append(prefix);
        builder.Append(operatorText == "+" ? "export const deepSum = " : "export const deepAnd = ");
        builder.Append(operand);
        for (var index = 1; index < terms; index++)
        {
            builder.Append(' ').Append(operatorText).Append(' ').Append(operand);
        }

        builder.Append(";\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateLongIdentifier()
    {
        var name = "longIdentifier_" + new string('x', 65_536);
        var source = $"export const {name} = 1;\nexport const useIt = {name} + 1;\n";
        return [new("src/index.ts", Utf8(source))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateLongString()
    {
        const int targetLength = 1024 * 1024;
        var builder = new StringBuilder(targetLength + 128);
        builder.Append("export const longString = \"");
        var bodyLength = 0;
        while (bodyLength < targetLength)
        {
            builder.Append("0123456789abcdef\\\\");
            bodyLength += 18;
        }

        builder.Append("\";\nexport const marker = longString.length;\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateLongComment()
    {
        const int blockTarget = 1024 * 1024;
        const int lineTarget = 256 * 1024;
        var builder = new StringBuilder(blockTarget + lineTarget + 256);
        builder.Append("/* 日本語 ");
        for (var length = 0; length < blockTarget; length += 25)
        {
            builder.Append("comment-0123456789abcdef ");
        }

        builder.Append("*/\n// ");
        for (var length = 0; length < lineTarget; length += 18)
        {
            builder.Append("line-0123456789- ");
        }

        builder.Append("\nexport const afterComments = 1;\n");
        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateDiagnosticStorm()
    {
        const int lines = 2048;
        var builder = new StringBuilder(lines * 20);
        for (var index = 0; index < lines; index++)
        {
            builder.Append("export const = ;\n");
        }

        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateLargeFlatModule()
    {
        const int declarations = 8192;
        var builder = new StringBuilder(declarations * 32);
        for (var index = 0; index < declarations; index++)
        {
            builder.Append("export const flat");
            builder.Append(index.ToString("D5", CultureInfo.InvariantCulture));
            builder.Append(": number = ");
            builder.Append((index % 17).ToString(CultureInfo.InvariantCulture));
            builder.Append(";\n");
        }

        return [new("src/index.ts", Utf8(builder.ToString()))];
    }

    private static IReadOnlyList<GeneratedSource> GenerateChainGraph(uint seed)
    {
        const int count = 128;
        var random = new DeterministicRandom(seed);
        var files = new List<GeneratedSource>(count + 1);
        for (var index = 0; index < count; index++)
        {
            var moduleName = $"m{index:D3}";
            var nodeName = $"node{index:D3}";
            var typeName = $"Node{index:D3}";
            var builder = new StringBuilder(256);
            if (index > 0)
            {
                builder.Append($"import {{ node{index - 1:D3} }} from \"./m{index - 1:D3}\";\n");
            }

            builder.Append($"export interface {typeName} {{ id: number;");
            if (index > 0)
            {
                builder.Append(" previous: number;");
            }

            builder.Append(" }\n");
            var id = index * 17 + random.Next(97);
            builder.Append($"export const {nodeName}: {typeName} = {{ id: {id}");
            if (index > 0)
            {
                builder.Append($", previous: node{index - 1:D3}.id");
            }

            builder.Append(" };\n");
            files.Add(new($"src/{moduleName}.ts", Utf8(builder.ToString())));
        }

        files.Add(new(
            "src/index.ts",
            Utf8("import { node127 } from \"./m127\";\nexport const chainResult: number = node127.id + node127.previous;\n")));
        return files;
    }

    private static IReadOnlyList<GeneratedSource> GenerateDiamondGraph(uint seed)
    {
        const int layers = 8;
        const int width = 24;
        var random = new DeterministicRandom(seed);
        var files = new List<GeneratedSource>(layers * width + 1);
        for (var layer = 0; layer < layers; layer++)
        {
            for (var index = 0; index < width; index++)
            {
                var builder = new StringBuilder(512);
                var moduleName = $"l{layer}m{index:D2}";
                var nodeName = $"layer{layer}Node{index:D2}";
                var typeName = $"Layer{layer}Node{index:D2}";
                if (layer > 0)
                {
                    var left = (index * 7 + layer) % width;
                    var right = (left + 1 + (index % 3)) % width;
                    if (right == left)
                    {
                        right = (right + 1) % width;
                    }

                    var leftName = $"layer{layer - 1}Node{left:D2}";
                    var rightName = $"layer{layer - 1}Node{right:D2}";
                    builder.Append($"import {{ {leftName} }} from \"./l{layer - 1}m{left:D2}\";\n");
                    builder.Append($"import {{ {rightName} }} from \"./l{layer - 1}m{right:D2}\";\n");
                    builder.Append($"export interface {typeName} {{ id: number; left: number; right: number; }}\n");
                    builder.Append($"export const {nodeName}: {typeName} = {{ id: {layer * 1000 + index * 10 + random.Next(10)}, left: {leftName}.id, right: {rightName}.id }};\n");
                }
                else
                {
                    builder.Append($"export interface {typeName} {{ id: number; }}\n");
                    builder.Append($"export const {nodeName}: {typeName} = {{ id: {index * 10 + random.Next(10)} }};\n");
                }

                files.Add(new($"src/{moduleName}.ts", Utf8(builder.ToString())));
            }
        }

        var entry = new StringBuilder(2048);
        for (var index = 0; index < width; index++)
        {
            entry.Append($"import {{ layer{layers - 1}Node{index:D2} }} from \"./l{layers - 1}m{index:D2}\";\n");
        }

        entry.Append("export const diamondTotal: number = ");
        for (var index = 0; index < width; index++)
        {
            if (index > 0)
            {
                entry.Append(" + ");
            }

            entry.Append($"layer{layers - 1}Node{index:D2}.id");
        }

        entry.Append(";\n");
        files.Add(new("src/index.ts", Utf8(entry.ToString())));
        return files;
    }

    private static IReadOnlyList<GeneratedSource> GenerateTokenSoup(uint seed, int tokenCount, string extension)
    {
        var random = new DeterministicRandom(seed);
        var builder = new StringBuilder(tokenCount * 6);
        for (var index = 0; index < tokenCount; index++)
        {
            builder.Append(TokenSoup[random.Next(TokenSoup.Length)]);
            if (index + 1 >= tokenCount)
            {
                continue;
            }

            switch (random.Next(6))
            {
                case 0:
                    builder.Append('\n');
                    break;
                case 1:
                    builder.Append("\r\n");
                    break;
                case 2:
                    builder.Append('\t');
                    break;
                case 3:
                    builder.Append(' ');
                    break;
            }
        }

        builder.Append('\n');
        return [new($"src/index{extension}", Utf8(builder.ToString()))];
    }

    private static byte[] CreateTsConfig(bool includeJsx)
    {
        var builder = new StringBuilder(512);
        builder.Append("{\n");
        builder.Append("  \"compilerOptions\": {\n");
        builder.Append("    \"target\": \"es2022\",\n");
        builder.Append("    \"module\": \"esnext\",\n");
        builder.Append("    \"moduleResolution\": \"bundler\",\n");
        builder.Append("    \"lib\": [\"es5\"],\n");
        builder.Append("    \"strict\": true,\n");
        builder.Append("    \"skipLibCheck\": true,\n");
        builder.Append("    \"noEmit\": true,\n");
        if (includeJsx)
        {
            builder.Append("    \"jsx\": \"preserve\",\n");
        }

        builder.Append("    \"rootDir\": \"src\",\n");
        builder.Append("    \"outDir\": \"out\"\n");
        builder.Append("  },\n");
        builder.Append("  \"include\": [\"src/**/*.ts\", \"src/**/*.tsx\"]\n");
        builder.Append("}\n");
        return Utf8(builder.ToString());
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);

    private static byte[] Raw(params byte[] bytes) => bytes;

    private static void AppendLengthPrefixed(IncrementalHash hash, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
        hash.AppendData(length);
        hash.AppendData(data);
    }

    private sealed record GeneratedSource(string RelativePath, byte[] Content);
}

internal sealed class DeterministicRandom(uint seed)
{
    private uint _state = seed == 0 ? 0x9E37_79B9u : seed;

    public static uint DeriveSeed(uint rootSeed, uint salt)
    {
        unchecked
        {
            var value = rootSeed ^ (salt * 0x9E37_79B9u);
            value ^= value >> 16;
            value *= 0x7FEB_352Du;
            value ^= value >> 15;
            value *= 0x846C_A68Bu;
            value ^= value >> 16;
            return value == 0 ? 0x9E37_79B9u : value;
        }
    }

    public uint NextUInt()
    {
        unchecked
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return _state;
        }
    }

    public int Next(int exclusiveUpperBound)
    {
        if (exclusiveUpperBound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
        }

        return (int)(NextUInt() % (uint)exclusiveUpperBound);
    }

    public byte NextByte() => (byte)(NextUInt() >> 24);
}

