namespace TypeScriptCS.Tests;

public sealed class React19JsxNamespaceRegressionTests
{
    [Fact]
    public void NestedReactJsxNamespaceInheritsOuterNamespaceMembers()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2018",
                "module": "esnext",
                "moduleResolution": "bundler",
                "jsx": "react",
                "esModuleInterop": true,
                "strict": true,
                "noEmit": true,
                "skipLibCheck": false,
                "types": []
              },
              "files": ["index.tsx", "react.d.ts"]
            }
            """,
            ("react.d.ts", """
                export = React;
                export as namespace React;
                declare namespace React {
                  const createElement: any;
                  interface Attributes { key?: string | null }
                  interface ReactElement<P = any> { type: any; props: P; key: string | null }
                  type ReactNode = ReactElement | string | number | boolean | null | undefined;
                  namespace JSX {
                    interface Element extends React.ReactElement<any> {}
                    interface IntrinsicAttributes extends React.Attributes {}
                    interface ElementChildrenAttribute { children: {} }
                    interface IntrinsicElements {
                      div: {
                        onClick?: (event: { target: { value: string } }) => void;
                        children?: React.ReactNode;
                      };
                    }
                  }
                }
                """),
            ("index.tsx", """
                import React from './react';

                function Chip(props: { on: boolean; children: React.ReactNode }) {
                  return <div />;
                }

                const view = <Chip key="a" on={true}>ok</Chip>;
                const node: React.ReactNode = view;
                const div = (
                  <div onClick={(event) => {
                    const value: string = event.target.value;
                    void value;
                  }} />
                );
                void node;
                void div;
                """));

        var result = TypeScriptCS.Compilation.Compiler.CompileProject(
            TypeScriptCS.Project.ProjectLoader.Load(project.Directory),
            emit: false);
        Assert.False(
            result.HasErrors,
            string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-react19-jsx", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
