using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8UmdGlobalConflictTests
{
    [Fact]
    public void ReportsBlockScopedGlobalConflictWithUmdNamespaceExport()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {
                  "compilerOptions": {
                    "strict": true,
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "target": "es2018",
                    "noEmit": true
                  },
                  "files": ["global.d.ts", "module.d.ts", "some_module.ts", "emits.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "global.d.ts"), """
                declare global {
                    const React: typeof import("./module");
                }
                export { };
                """);
            File.WriteAllText(Path.Combine(directory, "module.d.ts"), """
                export = React;
                export as namespace React;
                declare namespace React {
                    function createRef(): any;
                }
                """);
            File.WriteAllText(Path.Combine(directory, "some_module.ts"), "export { };\nReact.createRef;\n");
            File.WriteAllText(Path.Combine(directory, "emits.ts"), "React.createRef;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics.Where(static diagnostic => diagnostic.Code == 2451).ToArray();

            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, static diagnostic => Assert.Equal(
                "Cannot redeclare block-scoped variable 'React'.",
                diagnostic.Message));
            Assert.Equal(
                ["global.d.ts", "module.d.ts"],
                diagnostics.Select(static diagnostic => Path.GetFileName(diagnostic.FilePath)).Order().ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
