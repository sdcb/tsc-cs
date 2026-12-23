using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class JsxGenericContextWaveTests
{
    [Fact]
    public void ContextualizesConstrainedAggregateCallbacksFromInferredState()
    {
        Assert.Empty(CompileCheck(ConstrainedAggregateSource(), jsx: false));
    }

    [Fact]
    public void ContextualizesConstrainedJsxCallbackFromInferredState()
    {
        Assert.Empty(CompileCheck(ConstrainedJsxSource("s => s"), jsx: true));
    }

    [Fact]
    public void RejectsInvalidMemberInConstrainedAggregateCallback()
    {
        var diagnostics = CompileCheck(
            ConstrainedAggregateSource("s => { const wrong: string = s; return s; }"),
            jsx: false);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("Type 'number'", diagnostic.Message);
        });
    }

    [Fact]
    public void RejectsInvalidMemberInConstrainedJsxCallback()
    {
        var diagnostics = CompileCheck(
            ConstrainedJsxSource("s => { const wrong: string = s; return s; }"),
            jsx: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number'", diagnostic.Message);
    }

    private static string ConstrainedAggregateSource(string actionBody = "s => s") => $$"""
        interface ActionsObject<State> {
          [prop: string]: (state: State) => State;
        }
        interface Options<State, Actions> {
          state?: State;
          view?: (state: State, actions: Actions) => any;
          actions: string | Actions;
        }
        declare function app<State, Actions extends ActionsObject<State>>(obj: Options<State, Actions>): void;
        app({
          state: 100,
          actions: { foo: {{actionBody}} },
          view: (s, a) => undefined as any,
        });

        type ActionsArray<State> = ((state: State) => State)[];
        declare function app3<State, Actions extends ActionsArray<State>>(obj: Options<State, Actions>): void;
        app3({
          state: 100,
          actions: [{{actionBody}}],
          view: (s, a) => undefined as any,
        });
        """;

    private static string ConstrainedJsxSource(string callback) => $$"""
        namespace JSX {
          export interface Element {}
          export interface IntrinsicElements {}
        }
        interface ActionsObjectOr<State> {
          [prop: string]: ((state: State) => State) | State;
        }
        interface Options<State, Actions> {
          state?: State;
          view?: (state: State, actions: Actions) => any;
          actions: string | Actions;
        }
        declare function App4<State, Actions extends ActionsObjectOr<State>>(
          props: Options<State, Actions>["actions"] & { state: State }
        ): JSX.Element;
        const value = <App4 state={100} foo={ {{callback}} } />;
        """;

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, bool jsx)
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (jsx)
        {
            options["jsx"] = "preserve";
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = options,
            ["files"] = new[] { jsx ? "index.tsx" : "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-jsx-generic-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, jsx ? "index.tsx" : "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
