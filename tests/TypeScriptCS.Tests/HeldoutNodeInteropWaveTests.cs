using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutNodeInteropWaveTests
{
    [Fact]
    public void ESMNamespaceDefaultFromCommonJsIsModuleExportsObject()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["src/a.cts", "src/foo.mts"]
            }
            """;

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-node-interop", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "src", "a.cts"), """
                export const a: number = 1;
                export default 'string';
                """);
            File.WriteAllText(Path.Combine(directory, "src", "foo.mts"), """
                import d, { a } from './a.cjs';
                import * as ns from './a.cjs';
                export { d, a, ns };

                const fromDefault: number = d.a;
                const fromNamespaceDefault: number = ns.default.a;
                const nestedDefault: string = ns.default.default;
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
