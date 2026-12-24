using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TypeResolutionCachingWaveTests
{
    [Fact]
    public void InterfaceAndClassInstantiationsCacheEquivalentArgumentsAndSeparateDifferentOnes()
    {
        const string source = """
            interface Box<T> {
              value: T;
              nested?: Box<T>;
            }

            class Store<T> {
              value!: T;
              items!: T[];
            }
            """;

        var model = ParseAndCheck(source);
        var boxSymbol = Assert.IsType<InterfaceSymbol>(model.Types["Box"]);
        var storeSymbol = Assert.IsType<ClassSymbol>(model.Types["Store"]);

        var stringBox = Assert.IsType<ObjectType>(boxSymbol.Instantiate([PrimitiveType.String]));
        var stringBoxAgain = Assert.IsType<ObjectType>(boxSymbol.Instantiate([PrimitiveType.String]));
        Assert.Same(stringBox, stringBoxAgain);
        Assert.Same(GetPropertyType(stringBox, "value"), PrimitiveType.String);

        var numberBox = Assert.IsType<ObjectType>(boxSymbol.Instantiate([PrimitiveType.Number]));
        Assert.NotSame(stringBox, numberBox);
        Assert.Same(GetPropertyType(numberBox, "value"), PrimitiveType.Number);

        var unionA = new UnionType([PrimitiveType.String, PrimitiveType.Number]);
        var unionB = new UnionType([PrimitiveType.Number, PrimitiveType.String]);
        var unionBoxA = Assert.IsType<ObjectType>(boxSymbol.Instantiate([unionA]));
        var unionBoxB = Assert.IsType<ObjectType>(boxSymbol.Instantiate([unionB]));
        Assert.Same(unionBoxA, unionBoxB);
        Assert.True(TypeRelations.AreEqual(unionBoxA, unionBoxB));

        var stringStore = Assert.IsType<ObjectType>(storeSymbol.Instantiate([PrimitiveType.String]));
        var stringStoreAgain = Assert.IsType<ObjectType>(storeSymbol.Instantiate([PrimitiveType.String]));
        Assert.Same(stringStore, stringStoreAgain);
        Assert.Same(GetPropertyType(stringStore, "value"), PrimitiveType.String);
        var stringStoreItems = Assert.IsType<ArrayType>(GetPropertyType(stringStore, "items"));
        Assert.Same(stringStoreItems.ElementType, PrimitiveType.String);

        var numberStore = Assert.IsType<ObjectType>(storeSymbol.Instantiate([PrimitiveType.Number]));
        Assert.NotSame(stringStore, numberStore);
        Assert.Same(GetPropertyType(numberStore, "value"), PrimitiveType.Number);
        var numberStoreItems = Assert.IsType<ArrayType>(GetPropertyType(numberStore, "items"));
        Assert.Same(numberStoreItems.ElementType, PrimitiveType.Number);
    }

    [Fact]
    public void GenericAliasInstantiationCacheKeepsRecursiveReferencesAndSeparatesArguments()
    {
        const string source = "type Json<T> = T | Json<T[]>;";

        var model = ParseAndCheck(source);
        var json = Assert.IsType<TypeAliasSymbol>(model.Types["Json"]);

        var stringJson = json.Instantiate([PrimitiveType.String]);
        var stringJsonAgain = json.Instantiate([PrimitiveType.String]);
        Assert.Same(stringJson, stringJsonAgain);

        var union = Assert.IsType<UnionType>(stringJson);
        Assert.Contains(union.Types, static member => member is PrimitiveType { DisplayName: "string" });
        Assert.Contains(
            union.Types,
            static member => member.GetType().Name == "TypeAliasReference" && member.DisplayName == "Json<string[]>");

        var numberJson = json.Instantiate([PrimitiveType.Number]);
        Assert.NotSame(stringJson, numberJson);
        var numberUnion = Assert.IsType<UnionType>(numberJson);
        Assert.Contains(numberUnion.Types, static member => member is PrimitiveType { DisplayName: "number" });
    }

    [Fact]
    public void DeepAndNestedSubstitutionStillReplacesEveryAffectedIdentity()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var mapper = TypeMapper.Simple(t, PrimitiveType.String);

        TsType deep = t;
        for (var i = 0; i < 20; i++)
        {
            deep = new ArrayType(deep);
        }

        var substitutedDeep = TypeRelations.Substitute(deep, mapper);
        var current = substitutedDeep;
        for (var i = 0; i < 20; i++)
        {
            current = Assert.IsType<ArrayType>(current).ElementType;
        }

        Assert.Same(PrimitiveType.String, current);

        var unaffected = new ArrayType(new TypeParameterType("U"));
        Assert.Same(unaffected, TypeRelations.Substitute(unaffected, mapper));

        var shape = new ObjectType(null, () =>
        [
            new TsProperty(
                "entry",
                new TupleType([t, new UnionType([t, PrimitiveType.Number])]),
                false,
                false),
            new TsProperty("keep", u, false, false),
        ]);
        var substitutedShape = TypeRelations.Substitute(shape, mapper);
        var substitutedObject = Assert.IsType<ObjectType>(substitutedShape);
        var entry = Assert.IsType<TupleType>(GetPropertyType(substitutedObject, "entry"));
        Assert.Same(entry.ElementTypes[0], PrimitiveType.String);
        var entryUnion = Assert.IsType<UnionType>(entry.ElementTypes[1]);
        Assert.Contains(entryUnion.Types, static member => member is PrimitiveType { DisplayName: "string" });
        Assert.Contains(entryUnion.Types, static member => member is PrimitiveType { DisplayName: "number" });
        Assert.Same(GetPropertyType(substitutedObject, "keep"), u);
    }

    [Fact]
    public void RepeatedAndNestedRelationsDoNotLeakRecursiveState()
    {
        const string source = """
            type Select<T> = T extends string ? "s" : "n";
            interface Box<T> { value: T }
            type Resolved = Box<Select<"x">>;
            type Expected = Box<"s">;
            type Wrong = Box<"n">;
            """;

        var model = ParseAndCheck(source);
        var resolved = GetAliasType(model, "Resolved");
        var expected = GetAliasType(model, "Expected");
        var wrong = GetAliasType(model, "Wrong");

        for (var i = 0; i < 4; i++)
        {
            Assert.True(TypeRelations.IsAssignableTo(resolved, expected));
            Assert.True(TypeRelations.IsAssignableTo(resolved, expected));
            Assert.False(TypeRelations.IsAssignableTo(resolved, wrong));
            Assert.False(TypeRelations.IsAssignableTo(wrong, expected));
        }
    }

    [Fact]
    public void CompiledDiagnosticsPreserveInheritedSelfReferencesAndMultipleInheritanceChecks()
    {
        const string selfReferenceSource = """
            interface Base<T> {
              value: T;
              self?: Base<T>;
            }
            interface Derived extends Base<string> {
              own: number;
              next?: Derived;
            }
            declare const derived: Derived;
            const goodValue: string = derived.value;
            const goodSelf: Base<string> | undefined = derived.self;
            const badValue: number = derived.value;
            """;

        var selfReferenceDiagnostics = CompileCheck(selfReferenceSource);
        var typeError = Assert.Single(selfReferenceDiagnostics);
        Assert.Equal(2322, typeError.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", typeError.Message);

        const string conflictSource = """
            interface Left { value: string }
            interface Right { value: number }
            interface Conflict extends Left, Right {}
            """;

        var conflictDiagnostics = CompileCheck(conflictSource);
        Assert.Contains(conflictDiagnostics, static diagnostic => diagnostic.Code == 2320);
        Assert.DoesNotContain(conflictDiagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void TypeOnlyImportsAreAllowedInComputedTypeMemberNamesAndMissingMembersStillDiagnose()
    {
        var diagnostics = CompileFiles(
            ("a.ts",
                "export const isVariadic = Symbol.for('@test/isVariadic');\n" +
                "export type isVariadic = typeof isVariadic;\n" +
                "export type Only = string;\n"),
            ("index.ts",
                "import type * as symbols from './a';\n" +
                "import type { isVariadic, Only } from './a';\n" +
                "export interface Valid {\n" +
                "  plain: string;\n" +
                "  [symbols.isVariadic]?: boolean;\n" +
                "  [isVariadic]?: boolean;\n" +
                "}\n" +
                "export interface Invalid {\n" +
                "  plain: string;\n" +
                "  [symbols.missing]?: boolean;\n" +
                "  [Only]?: boolean;\n" +
                "}\n" +
                "declare const valid: Valid;\n" +
                "declare const invalid: Invalid;\n" +
                "export const usedValid = valid.plain;\n" +
                "export const usedInvalid = invalid.plain;\n"));

        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code is 1361 or 2464);
        var missingMember = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 2339);
        Assert.Contains("Property 'missing' does not exist", missingMember.Message);
        var typeAsValue = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 2693);
        Assert.Contains("'Only' only refers to a type", typeAsValue.Message);
    }

    [Fact]
    public void TypeOnlyImportStillReportsTs1361ForActualValueUse()
    {
        var diagnostics = CompileFiles(
            ("a.ts", "export const isVariadic = Symbol.for('@test/isVariadic');\n"),
            ("index.ts",
                "import type * as symbols from './a';\n" +
                "export const runtime = symbols.isVariadic;\n"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1361, diagnostic.Code);
        Assert.Contains("'symbols' cannot be used as a value", diagnostic.Message);
    }

    private static TsType GetPropertyType(ObjectType type, string name) =>
        type.Properties.Single(property => property.Name == name).Type;

    private static TsType GetAliasType(SemanticModel model, string name) =>
        Assert.IsType<TypeAliasSymbol>(model.Types[name]).Instantiate([]);

    private static SemanticModel ParseAndCheck(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        var model = new Checker(file, diagnostics).Check();
        Assert.Empty(model.Diagnostics.Diagnostics);
        return model;
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        return CompileFiles(("index.ts", source));
    }

    private static IReadOnlyList<Diagnostic> CompileFiles(params (string Path, string Content)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-type-resolution-cache-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
