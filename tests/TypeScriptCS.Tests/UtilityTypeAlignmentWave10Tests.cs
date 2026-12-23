using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UtilityTypeAlignmentWave10Tests
{
    [Fact]
    public void NormalizesGenericParamsBeforeMappingArrayCallbacks()
    {
        const string source = """
            type Flatten<T> = { [K in keyof T]: T[K] } & {};
            type Omit<T, K extends PropertyKey> = Pick<T, Exclude<keyof T, K>>;
            type Normalize<T> = T extends undefined
              ? never
              : T extends Record<any, any>
                ? Flatten<
                    { [K in keyof Omit<T, "error" | "message">]: T[K] } &
                    ("error" extends keyof T ? { error?: Exclude<T["error"], string> } : unknown)
                  >
                : never;
            interface Params {
              truthy?: string[];
              falsy?: string[];
              case?: "sensitive" | "insensitive" | undefined;
              error?: string | (() => string);
            }
            declare function normalizeParams<T>(params: T): Normalize<T>;
            export function run(params?: string | Params) {
              const normalized = normalizeParams(params);
              const error: string | (() => string) | undefined = normalized.error;
              let truthyArray = normalized.truthy ?? ["true"];
              truthyArray = truthyArray.map((value) => typeof value === "string" ? value.toLowerCase() : value);
              return [truthyArray, error] as const;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesOptionalLiteralUnionWhenPickingThroughOmit()
    {
        const string source = """
            interface GeneratorParams {
              target?: "draft-7" | "draft-2020-12";
              unrepresentable?: "throw" | "any";
              metadata?: { registry: Record<string, any> };
            }
            interface EmitParams {
              cycles?: "ref" | "throw";
              external?: { uri(id: string): string } | undefined;
            }
            interface ToJSONSchemaParams extends Omit<GeneratorParams & EmitParams, "external"> {}
            declare const params: ToJSONSchemaParams;
            declare function acceptGenerator(value: GeneratorParams): void;
            acceptGenerator(params);
            declare function flatten(params: Pick<ToJSONSchemaParams, "target">): void;
            declare const target: "draft-7" | "draft-2020-12";
            flatten({ target });
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["exactOptionalPropertyTypes"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-utility-alignment-wave10", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

