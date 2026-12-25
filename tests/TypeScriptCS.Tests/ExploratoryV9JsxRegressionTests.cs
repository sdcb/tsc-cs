using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExploratoryV9JsxRegressionTests
{
    [Fact]
    public void GenericJsxAttributesAndChildrenUseInferredLiteralAndPolymorphicThisContexts()
    {
        const string source = """
            namespace JSX {
                export interface Element {}
                export interface ElementAttributesProperty { props: {}; }
                export interface ElementChildrenAttribute { children: {}; }
                export interface IntrinsicAttributes {}
                export interface IntrinsicElements { [key: string]: Element }
            }
            const Elem = <T,U=never>(p: { prop: T, children: (t: T) => T }) => <div></div>;
            Elem({prop: {a: "x"}, children: i => ({a: "z"})});
            const q = <Elem prop={{a: "x"}} children={i => ({a: "z"})} />
            const qq = <Elem prop={{a: "x"}}>{i => ({a: "z"})}</Elem>

            interface LitProps<T> { prop: T, children: (x: this) => T }
            const ElemLit = <T extends string>(p: LitProps<T>) => <div></div>;
            ElemLit({prop: "x", children: () => "x"});
            const j = <ElemLit prop="x" children={() => "x"} />
            const jj = <ElemLit prop="x">{() => "x"}</ElemLit>

            // Should error
            const arg = <ElemLit prop="x" children={p => "y"} />
            const argchild = <ElemLit prop="x">{p => "y"}</ElemLit>
            const mismatched = <ElemLit prop="x">{() => 12}</ElemLit>
            """;

        var diagnostics = CompileProject(
            new Dictionary<string, string> { ["file.tsx"] = source },
            ["file.tsx"]);

        Assert.Equal(
            [
                ("file.tsx", 20, 46, 2322, "Type '\"y\"' is not assignable to type '\"x\"'."),
                ("file.tsx", 21, 42, 2322, "Type '\"y\"' is not assignable to type '\"x\"'."),
                ("file.tsx", 22, 45, 2322, "Type 'number' is not assignable to type '\"x\"'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ScriptTsxJsxNamespaceIsProgramGlobalAndAmbientExportVariableReportsTs7005()
    {
        var diagnostics = CompileProject(
            new Dictionary<string, string>
            {
                ["file.tsx"] = """
                    declare namespace JSX {
                        interface Element { }
                        interface IntrinsicElements {
                            [s: string]: any;
                        }
                    }
                    """,
                ["test.d.ts"] = "export var React;\n",
                ["react-consumer.tsx"] = """
                    import {React} from "./test";
                    // Should emit test_1.React.createElement
                    //  and React.__spread
                    var foo: any;
                    var spread1 = <div x='' {...foo} y='' />;
                    """,
            },
            ["file.tsx", "test.d.ts", "react-consumer.tsx"],
            moduleKind: "commonjs",
            jsx: "react");

        Assert.Equal(
            [("test.d.ts", 1, 12, 7005, "Variable 'React' implicitly has an 'any' type.")],
            diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] CompileProject(
        IReadOnlyDictionary<string, string> files,
        string[] entryFiles,
        string moduleKind = "esnext",
        string jsx = "preserve")
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = moduleKind,
                ["jsx"] = jsx,
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = entryFiles,
        });

        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-exploratory-v9-jsx",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetFileName(diagnostic.FilePath),
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

