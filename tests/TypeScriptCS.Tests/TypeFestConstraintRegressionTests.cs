using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeFestConstraintRegressionTests
{
    [Fact]
    public void GenericConditionalTrueBranchDoesNotCheckConstraintsWithUnnarrowedParameter()
    {
        var diagnostics = CompileMultiFile(
            ("defs.ts", """
                export type UnknownArray = readonly unknown[];
                export type SetRequired<BaseType, Keys extends keyof BaseType> = _SetRequired<BaseType, Keys>;
                type _SetRequired<BaseType, Keys extends keyof BaseType> =
                  BaseType extends UnknownArray
                    ? ArrayRequired<BaseType, Keys> extends infer ResultantArray
                      ? ResultantArray
                      : never
                    : BaseType;
                type ArrayRequired<TArray extends UnknownArray, Keys> = TArray;
                """),
            ("index.ts", """
                import type {SetRequired} from "./defs";
                type RenameOnce<BaseType extends object, RenameMap extends Record<PropertyKey, PropertyKey>> =
                  ApplyRequired<BaseType, RenameMap, RenameNaive<BaseType, RenameMap>>;
                type ApplyRequired<
                  BaseType extends object,
                  RenameMap extends Record<PropertyKey, PropertyKey>,
                  Renamed,
                > = SetRequired<Renamed, "x" & keyof Renamed>;
                type RenameNaive<BaseType extends object, RenameMap extends Record<PropertyKey, PropertyKey>> = {
                  [Key in keyof BaseType as Key]: BaseType[Key];
                };
                export type Rename<
                  BaseType extends object,
                  RenameMap extends Record<PropertyKey, PropertyKey>,
                > = RenameOnce<BaseType, RenameMap>;
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void HomomorphicMappedTemplateOverIntersectionKeepsSourceConstraint()
    {
        var diagnostics = CompileCheck("""
            type UnknownArray = readonly unknown[];
            type IsTuple<TArray extends UnknownArray> =
              TArray extends unknown ? number extends TArray["length"] ? false : true : false;
            type TupleToObject<TArray extends UnknownArray> = {
              [Key in keyof TArray as Key & (IsTuple<TArray> extends true ? never : number)]: TArray[Key];
            };
            type ConditionalKeys<Base> =
              (Base extends UnknownArray ? TupleToObject<Base> : Base) extends infer _Base
                ? _Base
                : never;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RebindableTupleMappedTemplateKeepsDeclaredConstraint()
    {
        var diagnostics = CompileCheck("""
            type IsOptionalKeyOf<Type extends object, Key extends keyof Type> =
              Key extends keyof Type ? (Type extends Record<Key, Type[Key]> ? false : true) : false;
            type OptionalKeysOf<Type extends object> = Type extends unknown
              ? (keyof {[Key in keyof Type as IsOptionalKeyOf<Type, Key> extends false ? never : Key]: never}) & keyof Type
              : never;
            type OptionalTupleKeys = OptionalKeysOf<[false, false]>;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void IntersectionCheckTypeContainingTypeParameterKeepsNestedConditionalDeferred()
    {
        var diagnostics = CompileCheck("""
            type SkipEmptyWord<Word extends string> = Word extends "" ? [] : [Word];
            type Words<Sentence extends string, Options = {}> = WordsImplementation<Sentence, Options>;
            type WordsImplementation<
              Sentence extends string,
              Options,
              LastCharacter extends string = "",
              CurrentWord extends string = "",
            > = Sentence extends `${infer FirstCharacter}${infer RemainingCharacters}`
              ? WordsImplementation<RemainingCharacters, Options, FirstCharacter, `${CurrentWord}${FirstCharacter}`>
              : [...SkipEmptyWord<CurrentWord>];
            type CamelCaseFromArray<Words extends string[], Options> = Words;
            type CamelCase<Type, Options extends {preserveConsecutiveUppercase?: boolean} = {}> = Type extends string
              ? CamelCaseFromArray<Words<Type extends Uppercase<Type> ? Lowercase<Type> : Type, Options>, Options>
              : Type;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ArrayAndReadonlyArrayRecursiveAliasesResolveStructurally()
    {
        var diagnostics = CompileCheck("""
            type Recursive<T> = Array<Recursive<T>>;
            type ReadonlyRecursive<T> = ReadonlyArray<ReadonlyRecursive<T>>;
            declare const nested: Recursive<string>;
            const nestedOk: Recursive<string> = [nested];
            const nestedInferred = [nested];
            declare const readonlyNested: ReadonlyRecursive<number>;
            const readonlyNestedOk: ReadonlyRecursive<number> = [readonlyNested];
            const readonlyNestedInferred = [readonlyNested];
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RecursiveArrayAliasesStillRejectMismatchedElements()
    {
        var diagnostics = CompileCheck("""
            type Recursive<T> = Array<Recursive<T>>;
            type ReadonlyRecursive<T> = ReadonlyArray<ReadonlyRecursive<T>>;
            const bad: Recursive<string> = [1];
            const readonlyBad: ReadonlyRecursive<string> = [1];
            """);

        Assert.Collection(
            diagnostics,
            diagnostic => Assert.Equal(2322, diagnostic.Code),
            diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void MappedTemplateStillReportsRealConstraintViolation()
    {
        var diagnostics = CompileCheck("""
            type ObjectBox<T extends object> = T;
            type InvalidMapped<T extends string> = {
              [Key in keyof T]: ObjectBox<T>;
            };
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2344, diagnostic.Code);
    }

    [Fact]
    public void DirectConstraintViolationStillReportsTs2344()
    {
        var diagnostics = CompileCheck("""
            type StringBox<T extends string> = T;
            type Invalid = StringBox<number>;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2344, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true, sortByFile: false);

    private static IReadOnlyList<Diagnostic> CompileMultiFile(params (string Name, string Source)[] files)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "lib": ["es2022"],
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "strict": true,
                    "skipLibCheck": false,
                    "allowImportingTsExtensions": true,
                    "noEmit": true,
                    "types": []
                  },
                  "files": ["index.ts"]
                }
                """;
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (name, source) in files)
            {
                File.WriteAllText(Path.Combine(directory, name), source);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false)
                .Diagnostics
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

