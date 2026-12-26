using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AmbientExportEqualsNamespaceOwnerRegressionTests
{
    [Fact]
    public void AmbientExportEqualsPreservesNamespaceLocalTypeResolution()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "ambient-namespace-owner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "module": "commonjs",
                    "strict": true,
                    "noEmit": true,
                    "skipLibCheck": true
                  },
                  "files": ["main.ts", "globals.d.ts"]
                }
                """);
            File.WriteAllText(
                Path.Combine(directory, "globals.d.ts"),
                """
                declare namespace Ns {
                  type Arg = string;
                  function f(x: Arg): void;
                }
                declare module "ns" { export = Ns; }
                """);
            File.WriteAllText(
                Path.Combine(directory, "main.ts"),
                """
                import { f } from "ns";
                f(1);
                """);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2345, diagnostic.Code);
            Assert.Contains(
                "Argument of type 'number' is not assignable to parameter of type 'string'.",
                diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
