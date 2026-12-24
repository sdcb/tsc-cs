using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImportedConstDiscriminantTests
{
    [Fact]
    public void NarrowsUnionUsingImportedConstObjectProperty()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-imported-const-discriminant",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "module": "esnext",
                    "strict": true,
                    "noEmit": true,
                    "skipLibCheck": true
                  },
                  "files": ["mod.ts", "index.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "mod.ts"), "export const PartType = { ATTRIBUTE: 1, CHILD: 2 } as const;\n");
            File.WriteAllText(Path.Combine(directory, "index.ts"), """
                import {PartType} from './mod';
                interface ChildPartInfo { readonly type: typeof PartType.CHILD; }
                interface AttributePartInfo { readonly type: typeof PartType.ATTRIBUTE; readonly name: string; }
                type PartInfo = ChildPartInfo | AttributePartInfo;
                function read(partInfo: PartInfo) {
                  if (partInfo.type !== PartType.ATTRIBUTE || partInfo.name !== 'class') {
                    throw new Error();
                  }
                  return partInfo.name;
                }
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
