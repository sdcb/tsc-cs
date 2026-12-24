using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualReturnWideningWave11Tests
{
    [Fact]
    public void PreservesNonFreshLiteralUnionInInferredObjectLiteralProperty()
    {
        const string source = """
            type SyncParseReturnType<T> = { status: "valid" | "dirty"; value: T } | { status: "aborted" };
            type ParseReturnType<T> = SyncParseReturnType<T> | Promise<SyncParseReturnType<T>>;
            declare const parseStatus: { value: "valid" | "dirty" };
            declare const INVALID: { status: "aborted" };
            declare function doTransform(): any;
            class Impl<T> {
              _output!: T;
              inner(): Promise<SyncParseReturnType<T>> { return null!; }
              parse(): ParseReturnType<this["_output"]> {
                return this.inner().then((base) => {
                  if (base.status === "aborted") return INVALID;
                  return Promise.resolve(doTransform()).then((result) => ({
                    status: parseStatus.value,
                    value: result,
                  }));
                });
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext");
}
