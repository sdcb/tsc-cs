using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6TypeRelationDiagnosticsRegressionTests
{
    [Fact]
    public void FormatsAnonymousConstructorTypeInAssignmentDiagnostic()
    {
        var diagnostics = CompileCheck("""
            var Person:new () => {name: string;} = function () {return {name:"joe"};};

            declare var Person2:{new() : {name:string;};};

            Person = Person2;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((1, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '() => { name: string; }' is not assignable to type 'new () => { name: string; }'.\n" +
            "  Type '() => { name: string; }' provides no match for the signature 'new (): { name: string; }'.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsIntersectionPropertyFailureChain()
    {
        var source = new IntersectionType([
            new ObjectType(null, () => [new TsProperty("fooProp", PrimitiveType.String, false, false)]),
            new ObjectType("Bar", () => [new TsProperty("barProp", PrimitiveType.String, false, false)]),
        ]);
        var target = new ObjectType("FooBar", () =>
        [
            new TsProperty("fooProp", PrimitiveType.Boolean, false, false),
            new TsProperty("barProp", PrimitiveType.String, false, false),
        ]);

        var assignable = TypeRelations.TryCheckAssignable(source, target, out var failure);

        Assert.False(assignable);
        Assert.Equal(2322, failure.PreferredCode);
        Assert.Equal(
            "Type '{ fooProp: string; } & Bar' is not assignable to type 'FooBar'.\n" +
            "  Types of property 'fooProp' are incompatible.\n" +
            "    Type 'string' is not assignable to type 'boolean'.",
            failure.Format());
    }

    [Fact]
    public void LiteralIsAssignableToConcreteKeyOf()
    {
        var diagnostics = CompileCheck("""
            declare let key: keyof { integer: "integer"; float: "float" };
            key = "integer";
            """);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v6-type-relation-diagnostics",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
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

