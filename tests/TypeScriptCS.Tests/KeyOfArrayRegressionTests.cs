namespace TypeScriptCS.Tests;

public sealed class KeyOfArrayRegressionTests
{
    [Fact]
    public void KeyOfArrayIncludesInterfaceMembersAndRejectsBogusStrings()
    {
        const string source = """
            type K = keyof Array<unknown>;
            const a: K = 'entries';
            const b: K = 'every';
            const c: K = 'filter';
            const bogus: K = 'bogus';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("bogus", diagnostic.Message);
    }

    [Fact]
    public void KeyOfReadonlyArrayUsesReadonlyArrayInterfaceKeys()
    {
        const string source = """
            type K = keyof ReadonlyArray<unknown>;
            const entries: K = 'entries';
            const every: K = 'every';
            const filter: K = 'filter';
            const map: K = 'map';
            const concat: K = 'concat';
            const length: K = 'length';
            const index: K = 0;
            const push: K = 'push';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((9, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("push", diagnostic.Message);
    }

    [Fact]
    public void KeyOfNonPrimitiveObjectIsNever()
    {
        const string source = """
            type ObjectKeys = keyof object;
            declare const keys: ObjectKeys;
            const neverValue: never = keys;
            void neverValue;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void KeyOfArrayUsesSymbolTypeForComputedInterfaceMembers()
    {
        const string source = """
            type K = keyof Array<unknown>;
            const iteratorKey: K = Symbol.iterator;
            const bogus: K = '[Symbol.iterator]';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("[Symbol.iterator]", diagnostic.Message);
    }

    [Fact]
    public void KeyOfBracketedStringLiteralPropertyRemainsAStringKey()
    {
        const string source = """
            interface Bracketed {
                '[Symbol.iterator]': number;
            }

            type K = keyof Bracketed;
            const literalKey: K = '[Symbol.iterator]';
            const symbolKey: K = Symbol.iterator;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((7, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("symbol", diagnostic.Message);
    }

    [Fact]
    public void KeyOfGenericTypeParameterKeepsArrayKeysAfterSubstitution()
    {
        const string source = """
            type Keys<T> = keyof T;
            type ArrayKeys = Keys<Array<unknown>>;
            type ReadonlyKeys = Keys<ReadonlyArray<unknown>>;
            type ConstrainedKeys<T extends unknown[]> = keyof T;

            declare const values: Array<unknown>;
            function readKey<T>(value: T, key: keyof T): keyof T {
                return key;
            }

            const a: ArrayKeys = 'entries';
            const b: ArrayKeys = 'every';
            const c: ArrayKeys = 'filter';
            const readonlyEntries: ReadonlyKeys = 'entries';
            const constrained: ConstrainedKeys<unknown[]> = 'map';
            const inferred = readKey(values, 'every');
            const bogus: ArrayKeys = 'bogus';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("bogus", diagnostic.Message);
    }

    [Fact]
    public void KeyOfArrayIntersectionRetainsResolverBackedArrayKeys()
    {
        const string source = """
            type Keys<T> = keyof (T & { extra: string });
            type K = Keys<Array<unknown>>;
            const entries: K = 'entries';
            const filter: K = 'filter';
            const extra: K = 'extra';
            const bogus: K = 'bogus';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("bogus", diagnostic.Message);
    }

    [Fact]
    public void KeyOfArrayIncludesGlobalScriptDeclarationMerges()
    {
        const string source = """
            interface Array<T> {
                mergedArrayMember: T;
                mergedArrayMethod(): T;
            }

            interface ReadonlyArray<T> {
                mergedReadonlyMember: T;
            }

            type ArrayKeys = keyof Array<unknown>;
            type ReadonlyKeys = keyof ReadonlyArray<unknown>;
            const member: ArrayKeys = 'mergedArrayMember';
            const method: ArrayKeys = 'mergedArrayMethod';
            const entries: ArrayKeys = 'entries';
            const readonlyMember: ReadonlyKeys = 'mergedReadonlyMember';
            const readonlyEntries: ReadonlyKeys = 'entries';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void KeyOfArrayIncludesGlobalModuleDeclarationMerges()
    {
        const string source = """
            export {};

            declare global {
                interface Array<T> {
                    globalMergedMember: T;
                }
            }

            type ArrayKeys = keyof Array<unknown>;
            const member: ArrayKeys = 'globalMergedMember';
            const entries: ArrayKeys = 'entries';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.Empty(diagnostics);
    }
}
