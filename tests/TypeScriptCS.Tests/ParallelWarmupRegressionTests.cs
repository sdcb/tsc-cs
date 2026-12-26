using System.Reflection;
using System.Text;
using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class ParallelWarmupRegressionTests
{
    private static readonly string[] StringProperties =
    {
        "length", "toString", "valueOf", "charAt", "charCodeAt", "concat",
        "indexOf", "lastIndexOf", "localeCompare", "slice", "substring", "substr",
        "toUpperCase", "toLowerCase", "toLocaleUpperCase", "toLocaleLowerCase", "trim",
        "trimStart", "trimEnd", "repeat", "startsWith", "endsWith", "includes", "replace",
        "split", "at",
    };

    private static readonly string[] NumberProperties =
    {
        "toString", "toFixed", "toExponential", "toPrecision", "toLocaleString", "valueOf",
    };

    private static readonly string[] BooleanProperties = { "valueOf", "toString" };
    private static readonly string[] BigIntProperties = { "toString", "toLocaleString", "valueOf" };
    private static readonly string[] SymbolProperties = { "description", "toString", "valueOf" };

    [Fact]
    public void PrepareForParallelModuleCheckingMaterializesSharedRelationState()
    {
        var assembly = typeof(Compiler).Assembly;
        var checkerType = assembly.GetType("TypeScriptCS.Semantic.Checker", throwOnError: true)!;
        var prepare = checkerType.GetMethod(
            "PrepareForParallelModuleChecking",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        prepare.Invoke(null, null);

        var typeRelations = assembly.GetType("TypeScriptCS.Semantic.TypeRelations", throwOnError: true)!;
        var objectType = assembly.GetType("TypeScriptCS.Semantic.ObjectType", throwOnError: true)!;
        var stateProperty = objectType.GetProperty(
            "RelationThisBindState",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var dictionaryProperty = objectType.GetProperty(
            "RelationBoundPropertyTypes",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

        var apparentTypes = new (string FieldName, string[] ExpectedKeys)[]
        {
            ("t_stringApparentType", StringProperties),
            ("t_numberApparentType", NumberProperties),
            ("t_booleanApparentType", BooleanProperties),
            ("t_bigIntApparentType", BigIntProperties),
            ("t_symbolApparentType", SymbolProperties),
        };
        foreach (var (fieldName, expectedKeys) in apparentTypes)
        {
            var field = typeRelations.GetField(
                fieldName,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
            var apparent = ((Lazy<ObjectType>)field.GetValue(null)!).Value;
            Assert.Equal(2, Convert.ToInt32(stateProperty.GetValue(apparent)));

            var bound = (Dictionary<string, TsType>?)dictionaryProperty.GetValue(apparent);
            Assert.NotNull(bound);
            Assert.Equal(apparent.Properties.Count, bound!.Count);
            foreach (var property in apparent.Properties)
            {
                Assert.True(bound.TryGetValue(property.Name, out var cached), "missing " + property.Name);
                Assert.Same(property.Type, cached);
            }

            foreach (var expectedKey in expectedKeys)
            {
                Assert.True(bound.ContainsKey(expectedKey), "missing expected key " + expectedKey);
            }
        }

        var flowEmptyField = checkerType.GetField(
            "FlowEmptyObjectType",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        var flowEmpty = (ObjectType)flowEmptyField.GetValue(null)!;
        Assert.Equal(1, Convert.ToInt32(stateProperty.GetValue(flowEmpty)));
    }

    [Fact]
    public void SharedPolymorphicApparentRelationsMatchSequentialChecking()
    {
        var cases = BuildSpreadCases();
        var relativeFiles = new List<string>();
        var files = new List<(string Path, string Content)>();
        AddFile(files, relativeFiles, "src/f000.ts",
            "export interface Leaf0 { x: string }\n" +
            "export interface Root0 { leaf: Leaf0; values: readonly number[] }\n" +
            "export const root0: Root0 = { leaf: { x: \"fine\" }, values: [1, 2, 3] };\n");
        for (var slot = 0; slot < 16; slot++)
        {
            var builder = new StringBuilder();
            for (var caseIndex = slot; caseIndex < cases.Count; caseIndex += 16)
            {
                var item = cases[caseIndex];
                builder.Append("export interface ICase").Append(caseIndex)
                    .Append(" { ").Append(item.Property).Append(": ").Append(item.TargetType).Append(" }\n");
                builder.Append("export const v").Append(caseIndex).Append(": ICase").Append(caseIndex)
                    .Append(" = ").Append(item.Initializer).Append(";\n");
            }

            AddFile(files, relativeFiles, $"src/f{slot + 1:D3}.ts", builder.ToString());
        }

        using var parallelProject = TemporaryProject.Create(CreateConfig(relativeFiles), [.. files]);
        var sequentialFiles = new List<(string Path, string Content)>(files)
        {
            ("src/blocker.ts", "export {};\ndeclare global { interface ParallelBlocker {} }\n"),
        };
        using var sequentialProject = TemporaryProject.Create(
            CreateConfig([.. relativeFiles, "src/blocker.ts"]),
            [.. sequentialFiles]);

        var sequential = Compiler.CompileProject(ProjectLoader.Load(sequentialProject.Directory));
        var expectedSnapshot = ProjectSnapshot(sequential, "blocker.ts");
        Assert.Equal(36, sequential.Diagnostics.Count());
        Assert.Equal(36, sequential.EmittedFiles.Count);

        for (var run = 0; run < 3; run++)
        {
            var parallel = Compiler.CompileProject(ProjectLoader.Load(parallelProject.Directory));
            Assert.Equal(36, parallel.Diagnostics.Count());
            Assert.Equal(34, parallel.EmittedFiles.Count);
            Assert.Equal(expectedSnapshot, ProjectSnapshot(parallel, excludedFile: null));
        }
    }

    private sealed record SpreadCase(string Property, string TargetType, string Initializer);

    private static List<SpreadCase> BuildSpreadCases()
    {
        var cases = new List<SpreadCase>
        {
            new("length", "number", "\"x\""),
        };
        foreach (var property in StringProperties)
        {
            if (property != "length")
            {
                cases.Add(new(property, "number", "\"x\""));
            }
        }

        foreach (var property in NumberProperties)
        {
            cases.Add(new(property, "number", "1"));
        }

        foreach (var property in BooleanProperties)
        {
            cases.Add(new(property, "number", "true"));
        }

        foreach (var property in BigIntProperties)
        {
            cases.Add(new(property, "number", "1n"));
        }

        return cases;
    }

    private static void AddFile(List<(string Path, string Content)> files, List<string> relativeFiles, string path, string content)
    {
        files.Add((path, content));
        relativeFiles.Add(path);
    }

    private static string CreateConfig(IReadOnlyList<string> files) =>
        JsonSerializer.Serialize(new
        {
            compilerOptions = new
            {
                target = "es2022",
                module = "esnext",
                moduleResolution = "bundler",
                lib = new[] { "es5" },
                strict = true,
                skipLibCheck = true,
                declaration = true,
                rootDir = "src",
                outDir = "out",
            },
            files,
        });

    private static string ProjectSnapshot(CompilationResult result, string? excludedFile)
    {
        var builder = new StringBuilder();
        foreach (var file in result.Files)
        {
            var fileName = Path.GetFileName(file.Source.FilePath);
            if (fileName == excludedFile)
            {
                continue;
            }

            builder.Append("file:").Append(fileName).Append('\n');
            builder.Append("types:").AppendJoin(',', file.Semantics.Types.Keys).Append('\n');
            builder.Append("values:").AppendJoin(',', file.Semantics.Values.Keys).Append('\n');
            foreach (var diagnostic in file.Diagnostics.Diagnostics)
            {
                builder.Append(FormatDiagnostic(diagnostic)).Append('\n');
            }
        }

        foreach (var emitted in result.EmittedFiles)
        {
            var fileName = Path.GetFileName(emitted);
            if (fileName.StartsWith("blocker.", StringComparison.Ordinal))
            {
                continue;
            }

            builder.Append("emit:").Append(fileName).Append('\n')
                .Append(File.ReadAllText(emitted)).Append('\n');
        }

        return builder.ToString();
    }

    private static string FormatDiagnostic(Diagnostic diagnostic) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Path.GetFileName(diagnostic.FilePath)}:{diagnostic.Span.Start}:{diagnostic.Span.Length}:{diagnostic.Code}:{diagnostic.Severity}:{diagnostic.Message}");

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}

