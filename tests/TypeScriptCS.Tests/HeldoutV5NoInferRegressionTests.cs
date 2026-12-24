using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5NoInferRegressionTests
{
    [Fact]
    public void NoInferMatchesPinnedOracleDiagnostics()
    {
        const string source = """
            // NoInfer<T> is erased for primitives

            type T00 = NoInfer<string>;
            type T01 = NoInfer<string | number | boolean>;
            type T02 = NoInfer<undefined>;
            type T03 = NoInfer<"foo">;
            type T04 = NoInfer<`foo${string}`>;
            type T05 = NoInfer<`foo${string}` & `${string}bar`>;
            type T06 = NoInfer<{}>;

            // NoInfer<T> is preserved for object types

            type T10 = NoInfer<string[]>;
            type T11 = NoInfer<{ x: string }>;

            // NoInfer is erased if it has no effect

            type T20<T> = NoInfer<NoInfer<T>>;
            type T21<T> = NoInfer<NoInfer<T> & string>;
            type T22<T> = NoInfer<NoInfer<T> & string[]>;

            // keyof NoInfer<T> is transformed into NoInfer<keyof T>

            type T30 = keyof NoInfer<{ a: string, b: string }>;
            type T31<T> = keyof NoInfer<T>;
            type T32 = { [K in keyof NoInfer<{ a: string, b: string }>]: K };

            declare function foo1<T extends string>(a: T, b: NoInfer<T>): void
            declare function foo2<T extends string>(a: T, b: NoInfer<T>[]): void
            declare function foo3<T extends string>(a: T, b: NoInfer<T[]>): void
            declare function foo4<T extends string>(a: T, b: { x: NoInfer<T> }): void
            declare function foo5<T extends string>(a: T, b: NoInfer<{ x: T }>): void

            foo1('foo', 'foo') // ok
            foo1('foo', 'bar') // error
            foo2('foo', ['bar']) // error
            foo3('foo', ['bar']) // error
            foo4('foo', { x: 'bar' }) // error
            foo5('foo', { x: 'bar' }) // error

            declare class Animal { move(): void }
            declare class Dog extends Animal { woof(): void }
            declare function doSomething<T>(value: T, getDefault: () => NoInfer<T>): void;

            doSomething(new Animal(), () => new Animal()); // ok
            doSomething(new Animal(), () => new Dog()); // ok
            doSomething(new Dog(), () => new Animal()); // error

            declare function assertEqual<T>(actual: T, expected: NoInfer<T>): boolean;

            assertEqual({ x: 1 }, { x: 3 }); // ok
            const g = { x: 3, y: 2 };
            assertEqual(g, { x: 3 }); // error

            declare function invoke<T, R>(func: (value: T) => R, value: NoInfer<T>): R;
            declare function test(value: { x: number; }): number;

            invoke(test, { x: 1, y: 2 }); // error
            test({ x: 1, y: 2 }); // error

            type Component<Props> = { props: Props; };
            declare function doWork<Props>(Component: Component<Props>, props: NoInfer<Props>): void;
            declare const comp: Component<{ foo: number }>;

            doWork(comp, { foo: 42 }); // ok
            doWork(comp, {}); // error

            declare function mutate<T>(callback: (a: NoInfer<T>, b: number) => T): T;
            const mutate1 = mutate((a, b) => b);

            declare class ExampleClass<T> {}
            class OkClass<T> {
                constructor(private clazz: ExampleClass<T>, private _value: NoInfer<T>) {}

                get value(): T {
                    return this._value; // ok
                }
            }
            class OkClass2<T> {
                constructor(private clazz: ExampleClass<T>, public _value: NoInfer<T>) {}
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [
                (35, 13, 2345, "Argument of type '\"bar\"' is not assignable to parameter of type '\"foo\"'."),
                (36, 14, 2322, "Type '\"bar\"' is not assignable to type '\"foo\"'."),
                (37, 14, 2322, "Type '\"bar\"' is not assignable to type '\"foo\"'."),
                (38, 15, 2322, "Type '\"bar\"' is not assignable to type '\"foo\"'."),
                (39, 15, 2322, "Type '\"bar\"' is not assignable to type '\"foo\"'."),
                (47, 30, 2741, "Property 'woof' is missing in type 'Animal' but required in type 'Dog'."),
                (53, 16, 2741, "Property 'y' is missing in type '{ x: number; }' but required in type '{ x: number; y: number; }'."),
                (58, 22, 2353, "Object literal may only specify known properties, and 'y' does not exist in type '{ x: number; }'."),
                (59, 14, 2353, "Object literal may only specify known properties, and 'y' does not exist in type '{ x: number; }'."),
                (66, 14, 2741, "Property 'foo' is missing in type '{}' but required in type '{ foo: number; }'."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = true,
            ["declaration"] = true,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "noInfer.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-noinfer", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "noInfer.ts"), source);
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
            Directory.Delete(directory, recursive: true);
        }
    }
}

