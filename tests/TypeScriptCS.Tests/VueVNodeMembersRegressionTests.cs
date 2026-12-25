using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class VueVNodeMembersRegressionTests
{
    [Fact]
    public void ExtraPropsInstantiationResolvesAllMembersDuringRecursiveTypeQuery()
    {
        var diagnostics = CompileProject(
            ("a.ts", """
                import type { VNode } from './vnode'

                export const readProps = (vnode: VNode) => vnode.props
                """),
            ("vnode.ts", """
                import { TeleportImpl } from './teleport'

                export interface HostNode {
                  node: true
                }

                export interface HostElement extends HostNode {
                  element: true
                }

                export type VNodeTypes = string | VNode | typeof TeleportImpl

                export interface VNode<
                  N = HostNode,
                  E = HostElement,
                  ExtraProps = { [key: string]: any },
                > {
                  type: VNodeTypes
                  props: ExtraProps | null
                  children: VNode[] | null
                  el: N | null
                  target: E | null
                  shapeFlag: number
                }
                """),
            ("teleport.ts", """
                import type { VNode, HostNode, HostElement } from './vnode'

                export type TeleportVNode = VNode<HostNode, HostElement, TeleportProps>

                export interface TeleportProps {
                  to: string
                }

                export const TeleportImpl = {
                  process(vnode: TeleportVNode) {
                    return [
                      vnode.props,
                      vnode.children,
                      vnode.el,
                      vnode.target,
                      vnode.shapeFlag,
                    ]
                  },
                }
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RecursiveDefaultInstantiationStillResolvesItsMembers()
    {
        const string source = """
            interface Node<T = { value: string }> {
              current: T
              next: Node
              sibling: Node<T> | null
            }

            declare const node: Node
            node.next.current.value
            node.sibling?.current.value
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] CompileProject(
        params (string Path, string Content)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2016",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-vue-vnode-members",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(directory, file.Path), file.Content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
