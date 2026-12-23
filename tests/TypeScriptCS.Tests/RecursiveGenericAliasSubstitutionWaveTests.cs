using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RecursiveGenericAliasSubstitutionWaveTests
{
    [Fact]
    public void TerminatesWhenConditionalAliasBranchContainsItselfInGenericArguments()
    {
        const string source = """
            type IsAny<T> = 0 extends 1 & T ? true : false;
            type IsNever<T> = [T] extends [never] ? true : false;
            type Simplify<T> = { [K in keyof T]: T[K] } & {};
            type Omit<T, K extends PropertyKey> = { [P in keyof T as P extends K ? never : P]: T[P] };
            type If<Type extends boolean, IfBranch, ElseBranch> =
              IsNever<Type> extends true ? ElseBranch : Type extends true ? IfBranch : ElseBranch;
            type IsEqual<A, B> =
              (<G>() => G extends A ? 1 : 2) extends
              (<G>() => G extends B ? 1 : 2) ? true : false;
            type _Merge<Destination, Source> = Simplify<Omit<Destination, keyof Source> & Source>;
            type Merge<Destination, Source> =
              Destination extends unknown
                ? Source extends unknown
                  ? If<IsEqual<Destination, Source>, Destination, _Merge<Destination, Source>>
                  : never
                : never;
            type DefaultExceptOptions = { requireExactProps: false };
            type ExceptOptions = { requireExactProps?: boolean };
            type OptionalKeysOf<Type extends object> = {
              [Key in keyof Type]-?: undefined extends Type[Key] ? Key : never;
            }[keyof Type];
            type RequiredKeysOf<Type extends object> = Type extends unknown
              ? Exclude<keyof Type, OptionalKeysOf<Type>>
              : never;
            type ApplyDefaultOptions<
              Options extends object,
              Defaults extends Simplify<Omit<Required<Options>, RequiredKeysOf<Options>> & Partial<Record<RequiredKeysOf<Options>, never>>>,
              SpecifiedOptions extends Options,
            > = _ApplyDefaultOptions<Options, Defaults, SpecifiedOptions> extends infer Result extends Required<Options>
              ? Result
              : never;
            type _ApplyDefaultOptions<Options, Defaults, SpecifiedOptions> =
              If<IsAny<SpecifiedOptions>, Defaults,
                If<IsNever<SpecifiedOptions>, Defaults,
                  Merge<Defaults, {
                    [Key in keyof SpecifiedOptions
                    as undefined extends Required<Options>[Key & keyof Options] ? Key : undefined extends SpecifiedOptions[Key] ? never : Key
                    ]: SpecifiedOptions[Key]
                  }>>>;
            type _Except<ObjectType, KeysType extends keyof ObjectType, Options extends Required<ExceptOptions>> = {
              [KeyType in keyof ObjectType as KeyType extends KeysType ? never : KeyType]: ObjectType[KeyType];
            } & (Options['requireExactProps'] extends true ? Partial<Record<KeysType, never>> : {});
            type Except<ObjectType, KeysType extends keyof ObjectType, Options extends ExceptOptions = {}> =
              _Except<ObjectType, KeysType, ApplyDefaultOptions<ExceptOptions, DefaultExceptOptions, Options>>;

            type Foo = { a: number; b: string };
            type FooWithoutA = Except<Foo, 'a'>;
            declare const value: FooWithoutA;
            const b: string = value.b;
            """;

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-recursive-generic-alias", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var diagnostics = Compiler.CompileProject(ProjectLoader.Load(directory)).Diagnostics;
            Assert.Empty(diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
