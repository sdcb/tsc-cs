namespace TypeScriptCS.Tests;

public sealed class IndexSignatureWriteApplicabilityRegressionTests
{
    [Fact]
    public void ReadonlyIndexWritesPropagateAcrossUnionAndIntersectionIndexSignatures()
    {
        const string source = """
            declare const unionMixed:
              | { readonly [k: string]: number }
              | { [k: string]: number };
            unionMixed["x"] = 1;
            declare const unionMixedRev:
              | { [k: string]: number }
              | { readonly [k: string]: number };
            unionMixedRev["x"] = 1;
            declare const unionAllDot:
              | { readonly [k: string]: number }
              | { readonly [k: string]: number };
            unionAllDot.x = 1;
            declare const unionAllElement:
              | { readonly [k: string]: number }
              | { readonly [k: string]: number };
            unionAllElement["x"] = 1;
            declare const intersectionDot: { readonly [k: string]: number } & { y: number };
            intersectionDot.x = 1;
            declare const intersectionElement: { readonly [k: string]: number } & { y: number };
            intersectionElement["x"] = 1;
            declare const intersectionMutable: { readonly [k: string]: number } & { [k: string]: number };
            intersectionMutable["x"] = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [
                (4, 1, 2542, "Index signature in type '{ readonly [k: string]: number; } | { [k: string]: number; }' only permits reading."),
                (8, 1, 2542, "Index signature in type '{ [k: string]: number; } | { readonly [k: string]: number; }' only permits reading."),
                (12, 1, 2542, "Index signature in type '{ readonly [k: string]: number; } | { readonly [k: string]: number; }' only permits reading."),
                (16, 1, 2542, "Index signature in type '{ readonly [k: string]: number; } | { readonly [k: string]: number; }' only permits reading."),
                (18, 1, 2542, "Index signature in type '{ readonly [k: string]: number; } & { y: number; }' only permits reading."),
                (20, 1, 2542, "Index signature in type '{ readonly [k: string]: number; } & { y: number; }' only permits reading."),
            ],
            diagnostics);
    }

    [Fact]
    public void ApplicableIndexSelectionPrefersNumberForCanonicalNumericStringKeys()
    {
        const string source = """
            declare const readonlyStringMutableNumber: { readonly [k: string]: number; [k: number]: number };
            readonlyStringMutableNumber["0"] = 1;
            declare const readonlyNumberMutableString: { readonly [k: number]: number; [k: string]: number };
            readonlyNumberMutableString["0"] = 1;
            declare const readonlyNumberOnly: { readonly [k: number]: number };
            readonlyNumberOnly["0"] = 1;
            class C {
              static readonly [k: number]: number;
            }
            C["0"] = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(4, 1, 2542), (6, 1, 2542), (10, 1, 2542)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Index signature in type '{ readonly [k: number]: number; [k: string]: number; }' only permits reading.",
            diagnostics[0].Message);
        Assert.Equal("Index signature in type 'typeof C' only permits reading.", diagnostics[2].Message);
    }

    [Fact]
    public void ApplicableIndexSelectionHandlesGenericTemplateUnionAnyNeverAndEnumKeys()
    {
        const string source = """
            declare const map: { readonly [k: string]: number };
            function generic<K extends string>(key: K) {
              map[key] = 1;
            }
            declare const unionKey: "a" | "b";
            map[unionKey] = 1;
            declare const anyKey: any;
            map[anyKey] = 1;
            declare const neverKey: never;
            map[neverKey] = 1;
            declare enum E { A }
            map[E.A] = 1;
            declare const numberMap: { readonly [k: number]: number };
            declare const numericTemplateKey: `${number}`;
            numberMap[numericTemplateKey] = 1;
            declare const templateReceiver: { readonly [k: `data-${string}`]: number };
            templateReceiver["data-x"] = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(3, 3, 2542), (6, 1, 2542), (8, 1, 2542), (10, 1, 2542), (12, 1, 2542), (15, 1, 2542), (17, 1, 2542)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("Index signature in type '{ readonly [k: number]: number; }' only permits reading.", diagnostics[5].Message);
        Assert.Equal("Index signature in type '{ readonly [k: `data-${string}`]: number; }' only permits reading.", diagnostics[6].Message);
    }

    [Fact]
    public void NonCanonicalNumericStringsFallBackToReadonlyStringIndex()
    {
        const string source = """
            declare const map: { [k: number]: number; readonly [k: string]: number };
            map["01"] = 1;
            map["+1"] = 1;
            map["-0"] = 1;
            map["Infinity"] = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 1, 2542), (3, 1, 2542), (4, 1, 2542)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "Index signature in type '{ [k: number]: number; readonly [k: string]: number; }' only permits reading.",
            diagnostic.Message));
    }

    [Fact]
    public void IndexedAccessUsesApplicableSignatureValueType()
    {
        const string source = """
            declare const map: { [k: string]: string; [k: number]: number };
            const numericStringValue: number = map["0"];
            const numericStringToWrongType: string = map["0"];
            const ordinaryStringValue: string = map["x"];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(3, 7, 2322, "Type 'number' is not assignable to type 'string'.")],
            diagnostics);
    }

    [Fact]
    public void CompositeElementAccessPrefersExplicitWritableProperties()
    {
        const string source = """
            declare const unionString:
              | { readonly [key: string]: number; writable: number }
              | { readonly [key: string]: number; writable: number };
            unionString["writable"] = 1;
            declare const intersectionString: { readonly [key: string]: number } & { writable: number };
            intersectionString["writable"] = 1;
            declare const unionNumber:
              | { readonly [key: number]: number; 0: number }
              | { readonly [key: number]: number; 0: number };
            unionNumber[0] = 1;
            declare const intersectionNumber: { readonly [key: number]: number } & { 0: number };
            intersectionNumber[0] = 1;
            declare const unionTemplate:
              | { readonly [key: `data-${string}`]: number; "data-known": number }
              | { readonly [key: `data-${string}`]: number; "data-known": number };
            unionTemplate["data-known"] = 1;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void CompositeElementAccessReportsExplicitReadonlyPropertyAsTS2540()
    {
        const string unionSource = """
            declare const target:
              | { readonly [key: string]: number; readonly locked: number }
              | { readonly [key: string]: number; readonly locked: number };
            target.locked = 1;
            target["locked"] = 2;
            """;
        Assert.Equal(
            [(4, 8, 2540, "Cannot assign to 'locked' because it is a read-only property."),
             (5, 8, 2540, "Cannot assign to 'locked' because it is a read-only property.")],
            TestCompiler.CompileDiagnosticsWithPositions(unionSource));

        const string intersectionSource = """
            declare const target: { readonly [key: string]: number } & { readonly locked: number };
            target.locked = 1;
            target["locked"] = 2;
            """;
        Assert.Equal(
            [(2, 8, 2540, "Cannot assign to 'locked' because it is a read-only property."),
             (3, 8, 2540, "Cannot assign to 'locked' because it is a read-only property.")],
            TestCompiler.CompileDiagnosticsWithPositions(intersectionSource));
    }

    [Fact]
    public void GenericNumberKeysDoNotSelectReadonlyNumberIndexSignatures()
    {
        const string source = """
            declare const both: { readonly [key: number]: number; [key: string]: number };
            declare const readonlyNumberOnly: { readonly [key: number]: number };
            function write<K extends number>(key: K) {
              both[key] = 1;
              readonlyNumberOnly[key] = 1;
            }
            function writeLiteral<K extends 0 | 1>(key: K) {
              both[key] = 1;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
