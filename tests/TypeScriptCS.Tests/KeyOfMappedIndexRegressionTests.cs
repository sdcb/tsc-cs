namespace TypeScriptCS.Tests;

public sealed class KeyOfMappedIndexRegressionTests
{
    [Fact]
    public void MappedStringKeysExcludeImplicitNumber()
    {
        const string source = """
            type Mapped = { [P in string]: string | number };
            type RecordAlias = Record<string, string | number>;
            type ReadonlyAlias = Readonly<RecordAlias>;

            declare const mappedKey: keyof Mapped;
            declare const recordKey: keyof RecordAlias;
            declare const readonlyKey: keyof ReadonlyAlias;

            const mappedString: string = mappedKey;
            const recordString: string = recordKey;
            const readonlyString: string = readonlyKey;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }
}
