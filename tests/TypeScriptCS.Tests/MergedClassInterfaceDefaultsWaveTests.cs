using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MergedClassInterfaceDefaultsWaveTests
{
    [Fact]
    public void UsesDefaultsFromMergedInterfaceForClassTypeArguments()
    {
        var diagnostics = CompileCheck("""
            interface Component<P = {}, S = {}> {}
            declare class Component<P, S> {
                constructor(props: P, context?: any);
                render(): {};
                props: Readonly<{ children?: {} }> & Readonly<P>;
            }

            interface RouteProps {
                children?: (props: { x: number }) => any;
            }

            class MyComponent<T extends RouteProps = RouteProps> extends Component<T> {}
            type OneArgument = Component<string>;
            type ZeroArguments = Component;
            declare const one: OneArgument;
            declare const zero: ZeroArguments;
            declare const component: MyComponent;
            const route = component.props.children;
            void one; void zero; void route;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StillRejectsTooManyClassTypeArguments()
    {
        var diagnostics = CompileCheck("""
            interface Component<P = {}, S = {}> {}
            declare class Component<P, S> {}
            type TooMany = Component<string, string, string>;
            """);

        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2314);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["strictNullChecks"] = true,
                ["noImplicitAny"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-merged-class-defaults", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
