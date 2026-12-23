using TypeScriptCS.Compilation;

namespace TypeScriptCS.Tests;

public sealed class ZodSemanticWaveTests
{
    [Fact]
    public void ReentrantGenericInterfaceResolutionDoesNotPoisonAnotherInstantiation()
    {
        const string source = """
            export {};

            type Collapse<T> = { [K in keyof T]: T[K] };
            type Identity<T> = { [K in keyof T]: T[K] };
            type Check<T> = (input: Payload<T>) => void;
            type Probe = Identity<Payload<unknown>>;
            type RawIssue<T> = T extends any ? Collapse<{ code?: string; schema?: Schema }> : never;

            interface Issue {
              code?: string;
            }

            interface Schema {
              run(payload: Payload<any>): void;
            }

            interface Payload<T = unknown> {
              value: T;
              issues: RawIssue<Issue>[];
            }

            declare const payload: Payload<any>;
            payload.value;
            payload.issues;
            """;

        CompileAndAssertNoDiagnostics(source);
    }

    [Fact]
    public void RecursiveInterfacesStillResolveTheirMembers()
    {
        const string source = """
            interface Node {
              value: string;
              next?: Node;
            }

            interface Left {
              left: string;
              right?: Right;
            }

            interface Right {
              right: string;
              left?: Left;
            }

            declare const node: Node;
            declare const left: Left;
            declare const right: Right;
            node.value;
            left.left;
            left.right?.right;
            right.right;
            right.left?.left;
            """;

        CompileAndAssertNoDiagnostics(source);
    }

    private static void CompileAndAssertNoDiagnostics(string source)
    {
        var path = Path.Combine(Path.GetTempPath(), $"typescriptcs-zod-wave-{Guid.NewGuid():N}.ts");
        try
        {
            File.WriteAllText(path, source);
            var compilation = Compiler.CompileFile(path);
            Assert.Empty(compilation.Diagnostics.Diagnostics);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
