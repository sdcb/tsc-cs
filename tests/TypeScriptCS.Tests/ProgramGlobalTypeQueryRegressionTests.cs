using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ProgramGlobalTypeQueryRegressionTests
{
    [Fact]
    public void ResolvesIncludedDeclarationGlobalsInTypeQueries()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-program-global-query",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "strict": true,
                    "noEmit": true,
                    "skipLibCheck": true,
                    "types": [],
                    "rootDir": "."
                  },
                  "files": ["env.d.ts", "index.ts"]
                }
                """);
            File.WriteAllText(
                Path.Combine(directory, "env.d.ts"),
                "declare var globalThing: { value: number; nested: { label: string } };\n");
            File.WriteAllText(
                Path.Combine(directory, "index.ts"),
                """
                type GlobalThing = typeof globalThing;
                type Nested = typeof globalThing.nested;
                const value: GlobalThing['value'] = 1;
                const label: Nested['label'] = 'ok';
                void value;
                void label;
                """);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
