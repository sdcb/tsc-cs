using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8NoLibGlobalTypesTests
{
    [Fact]
    public void MissingCoreGlobalsSuppressSemanticDiagnosticsInNoLibMode()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """{"compilerOptions":{"target":"es2015","experimentalDecorators":true,"emitDecoratorMetadata":true,"noLib":true,"isolatedModules":true,"noEmit":true},"files":["index.ts"]}""");
            File.WriteAllText(
                Path.Combine(directory, "index.ts"),
                "export class B {\n    @Decorate\n    member: Map<string, number>;\n}\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Equal(
                [
                    "Array", "Boolean", "CallableFunction", "Function", "IArguments",
                    "NewableFunction", "Number", "Object", "RegExp", "String",
                ],
                result.Diagnostics.Select(static diagnostic => diagnostic.Message.Split('\'')[1]).ToArray());
            Assert.All(result.Diagnostics, static diagnostic => Assert.Equal(2318, diagnostic.Code));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
