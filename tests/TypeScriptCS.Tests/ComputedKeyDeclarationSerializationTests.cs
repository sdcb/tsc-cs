using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ComputedKeyDeclarationSerializationTests
{
    [Fact]
    public void ReportsTs4023ForSpreadTypeUsingUnnameableExternalComputedKey()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "emitDeclarationOnly": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["type.ts", "index.ts"]
            }
            """,
            ("type.ts", """
                export namespace Foo {
                  export const sym = Symbol();
                }
                export type Type = { x?: { [Foo.sym]: 0 } };
                """),
            ("index.ts", """
                import { type Type } from "./type";

                export const foo = { ...({} as Type) };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 4023);
        var index = result.Files.Single(file => Path.GetFileName(file.Source.FilePath) == "index.ts");
        var position = index.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(3, position.Line + 1);
        Assert.Equal(14, position.Character + 1);
        Assert.StartsWith(
            "Exported variable 'foo' has or is using name 'Foo' from external module \"",
            diagnostic.Message,
            StringComparison.Ordinal);
        Assert.EndsWith("/type\" but cannot be named.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitsAccessibleComputedKeyImportAndSpreadMembers()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "emitDeclarationOnly": true,
                "skipDefaultLibCheck": true
              },
              "files": ["type.ts", "index.ts"]
            }
            """,
            ("type.ts", """
                export namespace Foo {
                  export const sym = Symbol();
                }
                export type Type = { x?: { [Foo.sym]: 0 } };
                export interface Interface { x?: { [Foo.sym]: 0 } }
                """),
            ("index.ts", """
                import { Type, Foo } from "./type";
                export const foo = { ...({} as Type) };
                export const bar = Foo.sym;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            """
            import { Foo } from "./type";
            export declare const foo: {
                x?: {
                    [Foo.sym]: 0;
                };
            };
            export declare const bar: symbol;

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(project.Directory, "index.d.ts")));
        Assert.Equal(
            """
            export declare namespace Foo {
                const sym: unique symbol;
            }
            export type Type = {
                x?: {
                    [Foo.sym]: 0;
                };
            };
            export interface Interface {
                x?: {
                    [Foo.sym]: 0;
                };
            }

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(project.Directory, "type.d.ts")));
    }

    [Fact]
    public void FoldsStaticComputedKeysAndRetainsNonLiteralKeyDeclarations()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "emitDeclarationOnly": true,
                "skipDefaultLibCheck": true
              },
              "files": ["local.ts"]
            }
            """,
            ("local.ts", """
                const literal = "x";
                const dashed = "foo-bar";
                const numeric = 12;
                const typed: string = "y";
                declare const ambient: string;
                export const a = { [literal]: 1 };
                export const b = { [dashed]: 1 };
                export const c = { [numeric]: 1 };
                export const d = { [typed]: 2 };
                export const e = { [ambient]: 3 };
                export const f = { ["direct"]: 1 };
                export const g = { [1]: 1 };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            """
            declare const typed: string;
            declare const ambient: string;
            export declare const a: {
                x: number;
            };
            export declare const b: {
                "foo-bar": number;
            };
            export declare const c: {
                12: number;
            };
            export declare const d: {
                [typed]: number;
            };
            export declare const e: {
                [ambient]: number;
            };
            export declare const f: {
                direct: number;
            };
            export declare const g: {
                [1]: number;
            };
            export {};

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(project.Directory, "local.d.ts")));
    }

    [Fact]
    public void DeclarationOnlyJsonImportsStripJsonAttributesAndDoNotCopyJson()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "declaration": true,
                "emitDeclarationOnly": true,
                "resolveJsonModule": true,
                "outDir": "out",
                "skipLibCheck": true
              },
              "files": ["index.ts", "data.json"]
            }
            """,
            ("index.ts", "import data from \"./data.json\" with { type: \"json\" };\nexport { data };\n"),
            ("data.json", "{\"a\":1}\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            ["index.d.ts"],
            Directory.GetFiles(Path.Combine(project.Directory, "out"))
                .Select(static path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray());
        Assert.Equal(
            "import data from \"./data.json\";\nexport { data };\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-computed-key-declarations", Guid.NewGuid().ToString("N"));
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
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
