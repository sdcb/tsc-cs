using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7LegacyDecoratorGlobalTypesTests
{
    private const string BaseGlobals = """
        interface Object { }
        interface Array<T> { }
        interface String { }
        interface Boolean { }
        interface Number { }
        interface Function { }
        interface RegExp { }
        interface IArguments { }
        """;

    [Fact]
    public void RequiresTypedPropertyDescriptorForLegacyMethodDecoratorsWithoutLib()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", BaseGlobals),
            ("b.ts", "declare function dec(t, k, d);\nclass C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DoesNotRequireTypedPropertyDescriptorForLegacyPropertyDecoratorsWithoutLib()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", BaseGlobals),
            ("b.ts", "declare function dec(t, k);\nclass C { @dec field = 1; }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateProject(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
        foreach (var (relativePath, content) in files)
        {
            File.WriteAllText(Path.Combine(directory, relativePath), content);
        }

        return directory;
    }
}
