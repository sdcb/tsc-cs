using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TemplateLiteralTypesWave12Tests
{
    [Fact]
    public void ExpandsLiteralUnionsAndBooleanPlaceholders()
    {
        const string source = """
            type A = `a${'x' | 'y'}`;
            declare const a: A;
            const aUnion: 'ax' | 'ay' = a;
            const aSingle: 'ax' = a;
            const aFromX: A = 'ax';
            const aFromZ: A = 'az';

            type E = `a${'x' | 'y'}-${'1' | '2'}`;
            declare const e: E;
            const eUnion: 'ax-1' | 'ax-2' | 'ay-1' | 'ay-2' = e;
            const eSingle: 'ax-1' = e;
            const eFromOk: E = 'ay-2';
            const eFromBad: E = 'ax-3';

            type F = `a${boolean}-b`;
            declare const f: F;
            const fUnion: 'afalse-b' | 'atrue-b' = f;
            const fSingle: 'atrue-b' = f;
            const fFromTrue: F = 'atrue-b';
            const fFromFalse: F = 'afalse-b';
            const fFromBad: F = 'aTrue-b';
            const fFromBad2: F = 'a1-b';

            type Folded = `a${null}b${undefined}c`;
            declare const folded: Folded;
            const foldedOk: 'anullbundefinedc' = folded;
            const foldedBad: 'anullc' = folded;
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal(
            [
                2322, // aSingle
                2322, // aFromZ
                2322, // eSingle
                2322, // eFromBad
                2322, // fSingle
                2322, // fFromBad
                2322, // fFromBad2
                2322, // foldedBad
            ],
            diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type '\"ax\" | \"ay\"' is not assignable to type '\"ax\"'.", diagnostics[0].Message);
        Assert.Contains("Type '\"ax-1\" | \"ax-2\" | \"ay-1\" | \"ay-2\"' is not assignable to type '\"ax-1\"'.", diagnostics[2].Message);
        Assert.Contains("Type '\"afalse-b\" | \"atrue-b\"' is not assignable to type '\"atrue-b\"'.", diagnostics[4].Message);
        Assert.Contains("Type '\"anullbundefinedc\"' is not assignable to type '\"anullc\"'.", diagnostics[7].Message);
    }

    [Fact]
    public void PreservesNumberAndBigIntPatternsAndValidatesStringLiterals()
    {
        const string source = """
            type B = `${number}-id`;
            declare const b: B;
            const bToStr: string = b;
            const bDisplay: number = b;
            const bFrom123: B = '123-id';
            const bFromNeg: B = '-123-id';
            const bFromDec: B = '1.5-id';
            const bFromExp: B = '1e3-id';
            const bFromHex: B = '0x10-id';
            const bFromBad: B = 'x-id';
            const bFromEmpty: B = '-id';

            type G = `a${bigint}-b`;
            declare const g: G;
            const gToStr: string = g;
            const gDisplay: number = g;
            const gFrom123: G = 'a123-b';
            const gFromNeg: G = 'a-123-b';
            const gFromHex: G = 'a0x10-b';
            const gFromPlus: G = 'a+1-b';
            const gFromBad: G = 'a12x-b';
            const gFromDec: G = 'a1.5-b';
            const gFromExp: G = 'a1e3-b';
            const gFromEmpty: G = 'a-b';
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal(9, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Contains("Type '`${number}-id`' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Contains("Type '\"x-id\"' is not assignable to type '`${number}-id`'.", diagnostics[1].Message);
        Assert.Contains("Type '\"-id\"' is not assignable to type '`${number}-id`'.", diagnostics[2].Message);
        Assert.Contains("Type '`a${bigint}-b`' is not assignable to type 'number'.", diagnostics[3].Message);
        Assert.Contains("Type '\"a+1-b\"' is not assignable to type '`a${bigint}-b`'.", diagnostics[4].Message);
        Assert.Contains("Type '\"a12x-b\"' is not assignable to type '`a${bigint}-b`'.", diagnostics[5].Message);
        Assert.Contains("Type '\"a1.5-b\"' is not assignable to type '`a${bigint}-b`'.", diagnostics[6].Message);
        Assert.Contains("Type '\"a1e3-b\"' is not assignable to type '`a${bigint}-b`'.", diagnostics[7].Message);
        Assert.Contains("Type '\"a-b\"' is not assignable to type '`a${bigint}-b`'.", diagnostics[8].Message);
    }

    [Fact]
    public void PreservesStringPatternsAndCollapsesStringOnlyPatterns()
    {
        const string source = """
            type C = `a${string}`;
            declare const c: C;
            const cToStr: string = c;
            const cDisplay: number = c;
            const cFromAbc: C = 'abc';
            const cFromA: C = 'a';
            const cFromBc: C = 'bc';

            type S = `${string}`;
            declare const s: S;
            const sToStr: string = s;
            const sDisplay: number = s;

            type D = `a${never}`;
            declare const d: D;
            const dToNever: never = d;
            const dFromString: D = 'a';
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type '`a${string}`' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Contains("Type '\"bc\"' is not assignable to type '`a${string}`'.", diagnostics[1].Message);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostics[2].Message);
        Assert.Contains("Type 'string' is not assignable to type 'never'.", diagnostics[3].Message);
    }

    [Fact]
    public void SubstitutesGenericAliasArgumentsAndFlattensNestedTemplates()
    {
        const string source = """
            type Wrap<T extends string> = `wrap-${T}`;
            type WA = Wrap<'x' | 'y'>;
            declare const wa: WA;
            const waUnion: 'wrap-x' | 'wrap-y' = wa;
            const waSingle: 'wrap-x' = wa;
            const waFromX: WA = 'wrap-x';
            const waFromZ: WA = 'wrap-z';
            type WS = Wrap<string>;
            declare const ws: WS;
            const wsToStr: string = ws;
            const wsDisplay: number = ws;
            type WN = Wrap<never>;
            declare const wn: WN;
            const wnToNever: never = wn;
            type WNum = Wrap<`${number}`>;
            declare const wnum: WNum;
            const wnumOk: WNum = 'wrap-12';
            const wnumBad: WNum = 'wrap-x';
            const wnumDisplay: number = wnum;
            type WBad = Wrap<number>;

            type Nested = `w-${`${number}`}`;
            declare const nested: Nested;
            const nestedOk: Nested = 'w-12';
            const nestedBad: Nested = 'w-x';
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal(
            [2322, 2322, 2322, 2322, 2322, 2344, 2322],
            diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type '`wrap-${string}`' is not assignable to type 'number'.", diagnostics[2].Message);
        Assert.Contains("Type '\"wrap-x\"' is not assignable to type '`wrap-${number}`'.", diagnostics[3].Message);
        Assert.Contains("Type '`wrap-${number}`' is not assignable to type 'number'.", diagnostics[4].Message);
        Assert.Contains("Type 'number' does not satisfy the constraint 'string'.", diagnostics[5].Message);
        Assert.Contains("Type '\"w-x\"' is not assignable to type '`w-${number}`'.", diagnostics[6].Message);
    }

    [Fact]
    public void RelatesTemplateLiteralPatterns()
    {
        const string source = """
            type T1 = `a${number}`;
            type T2 = `a${string}`;
            type T3 = `a${number}`;
            type T4 = `b${number}`;
            declare const t1: T1;
            declare const t2: T2;
            const t1ToT2: T2 = t1;
            const t2ToT1: T1 = t2;
            const t1ToT3: T3 = t1;
            const t1ToT4: T4 = t1;
            type N = `${number}`;
            declare const n: N;
            const nToT1: T1 = n;
            const t1ToN: N = t1;
            const nLiteral: N = '123';
            const nBadLiteral: N = 'abc';
            type Big = `${bigint}`;
            declare const big: Big;
            const bigToNum: N = big;
            const numToBig: Big = n;
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal(
            [2322, 2322, 2322, 2322, 2322, 2322, 2322],
            diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type '`a${string}`' is not assignable to type '`a${number}`'.", diagnostics[0].Message);
        Assert.Contains("Type '`a${number}`' is not assignable to type '`b${number}`'.", diagnostics[1].Message);
        Assert.Contains("Type '`${number}`' is not assignable to type '`a${number}`'.", diagnostics[2].Message);
        Assert.Contains("Type '`a${number}`' is not assignable to type '`${number}`'.", diagnostics[3].Message);
        Assert.Contains("Type '\"abc\"' is not assignable to type '`${number}`'.", diagnostics[4].Message);
        Assert.Contains("Type '`${bigint}`' is not assignable to type '`${number}`'.", diagnostics[5].Message);
        Assert.Contains("Type '`${number}`' is not assignable to type '`${bigint}`'.", diagnostics[6].Message);
    }

    [Fact]
    public void ResolvesUpstreamShapedTemplateLiteralAndSubstitutesPlaceholders()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString("type X = `a-${T}-b`;\n"), diagnostics);
        var resolver = new TypeResolver(file.Source, diagnostics, new Dictionary<string, TypeSymbol>(), new Dictionary<string, ValueSymbol>());
        var templateSyntax = Assert.IsType<TemplateLiteralTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements)).Type);
        var parameter = new TypeParameterType("T", PrimitiveType.String);

        var resolved = resolver.ResolveType(templateSyntax, new Dictionary<string, TsType> { ["T"] = parameter });

        var template = Assert.IsType<TemplateLiteralType>(resolved);
        Assert.Equal(["a-", "-b"], template.Texts);
        Assert.Equal([parameter], template.Types);
        Assert.Equal(TypeFlags.TemplateLiteral, TypeFlagsClassifier.GetFlags(template));
        Assert.Equal("`a-${T}-b`", template.DisplayName);

        var expanded = TypeMapper.Simple(parameter, new UnionType([
            new LiteralType(new ExpressionSyntaxValue("\"x\""), PrimitiveType.String),
            new LiteralType(new ExpressionSyntaxValue("\"y\""), PrimitiveType.String),
        ]));
        var substituted = TypeRelations.Substitute(template, expanded);
        var union = Assert.IsType<UnionType>(substituted);
        Assert.Equal(["\"a-x-b\"", "\"a-y-b\""], union.Types.Select(static type => type.DisplayName).ToArray());

        var narrowed = TypeRelations.Substitute(template, TypeMapper.Simple(parameter, PrimitiveType.String));
        var narrowedTemplate = Assert.IsType<TemplateLiteralType>(narrowed);
        Assert.Equal(["`a-${string}-b`"], new[] { narrowedTemplate.DisplayName });
    }

    [Fact]
    public void ReportsTooComplexTemplateLiteralUnionCap()
    {
        var letters = string.Join(" | ", Enumerable.Range(0, 20).Select(index => $"'v{index}'"));
        var placeholder = "$" + "{" + letters + "}";
        var source = $"type Huge = `{placeholder}-{placeholder}-{placeholder}-{placeholder}`;";

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        var declaration = Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.IsType<TemplateLiteralTypeSyntax>(declaration.Type);
        var resolver = new TypeResolver(file.Source, diagnostics, new Dictionary<string, TypeSymbol>(), new Dictionary<string, ValueSymbol>());
        var resolved = resolver.ResolveType(declaration.Type!);

        Assert.Equal(ErrorType.Instance, resolved);
        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(2590, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        new Checker(file, diagnostics).Check();
        return diagnostics.Diagnostics
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }
}
