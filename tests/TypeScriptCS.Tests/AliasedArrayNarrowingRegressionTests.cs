namespace TypeScriptCS.Tests;

public sealed class AliasedArrayNarrowingRegressionTests
{
    [Fact]
    public void GenericObjectGuardSequenceKeepsAliasedArrayLength()
    {
        const string source = """
            declare function isFileList(value: unknown): value is FileList;
            function clone<T>(data: T): T {
              if (data === null || typeof data !== 'object') return data;
              if (data instanceof Date) return data;
              if (isFileList(data)) return data;
              const isArray = Array.isArray(data);
              const prototype = Object.getPrototypeOf(data);
              if (!isArray && prototype && prototype.constructor !== Object) return data;
              const copy = isArray ? new Array(data.length) : Object.create(prototype);
              for (const key of Object.keys(data)) {
                (copy as any)[key] = (data as Record<string, unknown>)[key];
              }
              return copy as T;
            }
            void clone;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void AliasedArrayConditionPreservesFalseBranchAndRejectsMissingProperty()
    {
        const string source = """
            function inspect<T>(value: T) {
              const isArray = Array.isArray(value);
              if (isArray) {
                value.length;
                value.missing;
              } else {
                value.length;
                value.missing;
              }
            }
            void inspect;
            """;

        Assert.Equal(
            [(5, 2339), (7, 2339), (8, 2339)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void GenericObjectGuardSequencePreservesNonArrayBranchAndPropertyErrors()
    {
        const string source = """
            declare function isFileList(value: unknown): value is FileList;
            function inspect<T>(data: T) {
              if (data === null || typeof data !== 'object') return;
              if (data instanceof Date) return;
              if (isFileList(data)) return;
              const isArray = Array.isArray(data);
              const prototype = Object.getPrototypeOf(data);
              if (!isArray && prototype && prototype.constructor !== Object) return;
              if (isArray) {
                data.length;
                data.missing;
              } else {
                data.length;
                data.missing;
              }
              void prototype;
            }
            void inspect;
            """;

        Assert.Equal(
            [(11, 2339), (13, 2339), (14, 2339)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2020");
}

