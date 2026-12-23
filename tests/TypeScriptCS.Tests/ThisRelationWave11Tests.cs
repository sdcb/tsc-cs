using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ThisRelationWave11Tests
{
    [Fact]
    public void RelatesZodEffectsReturnThroughPolymorphicThisInRefine()
    {
        const string source = """
            interface ZodTypeDef { description?: string }
            interface ZodEffectsDef<T> extends ZodTypeDef { schema: T }
            class ZodType<Output = any, Def extends ZodTypeDef = ZodTypeDef, Input = Output> {
              readonly _def!: Def;
              constructor(def: Def) { this._def = def; }
              refine(): ZodEffects<this, Output, Input> { return null!; }
            }
            class ZodAny extends ZodType<any, ZodTypeDef, any> {
              static create(): ZodAny { return new ZodAny({}); }
            }
            class ZodEffects<T extends ZodType<any, ZodTypeDef, any>, Output = any, Input = any>
              extends ZodType<Output, ZodEffectsDef<T>, Input>
            {
              constructor(def: ZodEffectsDef<T>) { super(def); }
            }
            function custom<T>(): ZodType<T, ZodTypeDef, T> {
              return ZodAny.create().refine();
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true, exactOptionalPropertyTypes: true));
    }

    [Fact]
    public void RelatesPolymorphicThisInsideConditionalAndMappedStandardSchemaMembers()
    {
        const string source = """
            type output<T> = T extends { _zod: { output: any } }
              ? Required<T["_zod"]>["output"]
              : unknown;
            interface Internals<O = unknown, I = unknown> { output: O; input: I; self?: this }
            interface Pipe<A, B> { a: A; b: B }
            interface StandardProps<Output> {
              validate: (value: unknown) => { value: Output } | Promise<{ value: Output }>;
            }
            interface ZType<O = unknown, I = unknown, Int extends Internals<O, I> = Internals<O, I>> {
              _zod: Int;
              "~standard": StandardProps<output<this>>;
              pipe<T extends ZType<any, output<this>>>(target: T | ZType<any, output<this>>): Pipe<this, T>;
            }
            interface StringFormat<F extends string = string> extends ZType {
              _zod: StringFormatInternals<F>;
            }
            interface StringFormatInternals<F extends string = string> extends Internals<string, string> {
              def: StringFormatDef<F>;
            }
            interface StringFormatDef<F extends string = string> { format: F }
            interface ISODateTime extends StringFormat {
              _zod: ISODateTimeInternals;
            }
            interface ISODateTimeInternals extends StringFormatInternals {
              def: ISODateTimeDef;
            }
            interface ISODateTimeDef extends StringFormatDef<"datetime"> { precision: number }
            declare const iso: ISODateTime;
            export const format: StringFormat<string> = iso;
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void AcceptsCovariantGenericMethodConstraintForSameDeclarationInstantiations()
    {
        const string source = """
            interface A<T> { v: T }
            interface B<T> extends A<T> {
              pipe<U extends A<T>>(t: U | A<T>): U;
            }
            interface B2 extends B<unknown[]> {}
            declare const b2: B2;
            export const ok: B<unknown> = b2;
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void RejectsNarrowerGenericMethodConstraintOnSeparateDeclaration()
    {
        const string source = """
            interface A<T> { v: T }
            interface B<T> {
              pipe<U extends A<T>>(t: U | A<T>): U;
            }
            interface B2 extends B<unknown[]> {
              pipe<U extends A<unknown[]>>(t: U | A<unknown[]>): U;
            }
            declare const b2: B2;
            export const bad: B<unknown> = b2;
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict,
        bool exactOptionalPropertyTypes = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-this-relation-wave11", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            var compilerOptions = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            };
            if (strict)
            {
                compilerOptions["strict"] = true;
            }

            if (exactOptionalPropertyTypes)
            {
                compilerOptions["exactOptionalPropertyTypes"] = true;
            }

            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = compilerOptions,
                ["files"] = new[] { "index.ts" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}

