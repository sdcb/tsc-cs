using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class SemanticConformanceTests
{
    [Fact]
    public async Task OptionalFunctionArgumentCaseCompletesWithoutRecursiveResolution()
    {
        const string source = """
            interface Promise<T> {
                then<U>(onFulfill?: (value: T) => U, onReject?: (reason: any) => U): Promise<U>;
            }

            var a = function then<U>(onFulfill?: (value: string) => U, onReject?: (reason: any) => U): Promise<U> { return null };
            var b = function then<U>(onFulFill?: (value: number) => U, onReject?: (reason: any) => U): Promise<U> { return null };
            a = b;
            """;
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2015","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}""",
            ("index.ts", source));

        var result = await Task.Run(() => Compiler.CompileProject(ProjectLoader.Load(project.Directory)))
            .WaitAsync(TimeSpan.FromSeconds(5));

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 2304);
        var positions = diagnostics.Select(static diagnostic => diagnostic.Span.Start).ToArray();
        var sourceText = Assert.Single(result.Files).Source;
        Assert.Equal(4, sourceText.GetLinePosition(positions[0]).Line);
        Assert.Equal(104, sourceText.GetLinePosition(positions[0]).Character);
        Assert.Equal(5, sourceText.GetLinePosition(positions[1]).Line);
        Assert.Equal(104, sourceText.GetLinePosition(positions[1]).Character);
        Assert.Equal(6, sourceText.GetLinePosition(positions[2]).Line);
        Assert.Equal(0, sourceText.GetLinePosition(positions[2]).Character);
        Assert.Contains("<U>(onFulFill?: (value: number) => U", diagnostics[2].Message);
        Assert.Contains("<U>(onFulfill?: (value: string) => U", diagnostics[2].Message);
    }

    [Fact]
    public void AssignabilityCycleGuardTerminatesForRecursiveNamedObjects()
    {
        ObjectType? left = null;
        ObjectType? right = null;
        left = new ObjectType("Node", () => [new TsProperty("next", left!, false, false)]);
        right = new ObjectType("Node", () => [new TsProperty("next", right!, false, false)]);

        Assert.True(TypeRelations.IsAssignableTo(left, right));

        ObjectType? mismatchedLeft = null;
        ObjectType? mismatchedRight = null;
        mismatchedLeft = new ObjectType("Node", () =>
        [
            new TsProperty("next", mismatchedLeft!, false, false),
            new TsProperty("value", PrimitiveType.Number, false, false),
        ]);
        mismatchedRight = new ObjectType("Node", () =>
        [
            new TsProperty("next", mismatchedRight!, false, false),
            new TsProperty("value", PrimitiveType.String, false, false),
        ]);

        Assert.False(TypeRelations.IsAssignableTo(mismatchedLeft, mismatchedRight));
    }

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
