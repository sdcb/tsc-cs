namespace TypeScriptCS.Tests;

public sealed class DefaultFunctionOverloadRegressionTests
{
    [Fact]
    public void OverloadedDefaultFunctionDeclarationsShareOneImplementation()
    {
        const string source = """
            export default function insert<T>(data: T[], index: number): (T | undefined)[];
            export default function insert<T>(
              data: T[],
              index: number,
              value: T | T[],
            ): T[];
            export default function insert<T>(
              data: T[],
              index: number,
              value?: T | T[],
            ): (T | undefined)[] {
              return data;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void OverloadedDefaultFunctionResolvesAgainstItsOverloads()
    {
        const string source = """
            export default function insert<T>(data: T[], index: number): (T | undefined)[];
            export default function insert<T>(data: T[], index: number, value: T | T[]): T[];
            export default function insert<T>(
              data: T[],
              index: number,
              value?: T | T[],
            ): (T | undefined)[] {
              return data;
            }
            const removed: (string | undefined)[] = insert(["a"], 0);
            const added: number[] = insert([1], 0, 2);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void DuplicateDefaultFunctionImplementationsStillReportErrors()
    {
        const string source = """
            export default function insert(data: string[]): string[] { return data; }
            export default function insert(data: number[]): number[] { return data; }
            """;

        Assert.Equal(
            [
                (1, 2323, "Cannot redeclare exported variable 'default'."),
                (1, 2393, "Duplicate function implementation."),
                (2, 2323, "Cannot redeclare exported variable 'default'."),
                (2, 2393, "Duplicate function implementation."),
            ],
            TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2018"));
    }

    [Fact]
    public void OverloadSignatureReportsDuplicateImplementationsOnEveryDeclaration()
    {
        const string source = """
            export default function pick(value: any): any;
            export default function pick(value: any): any { return value; }
            export default function pick(value: any): any { return value; }
            """;

        Assert.Equal(
            [
                (1, 2393, "Duplicate function implementation."),
                (2, 2323, "Cannot redeclare exported variable 'default'."),
                (2, 2393, "Duplicate function implementation."),
                (3, 2323, "Cannot redeclare exported variable 'default'."),
                (3, 2393, "Duplicate function implementation."),
            ],
            TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2018"));
    }
}

