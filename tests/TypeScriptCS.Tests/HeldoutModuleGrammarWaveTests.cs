using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutModuleGrammarWaveTests
{
    [Fact]
    public void ReportsFrozenModuleElementsInWrongContext3Diagnostics()
    {
        const string source = """
            namespace P {
                {
                    namespace M { }
                    export namespace N {
                        export interface I { }
                    }

                    namespace Q.K { }

                    declare module "ambient" {

                    }

                    export = M;

                    var v;
                    function foo() { }
                    export * from "ambient";
                    export { foo };
                    export { baz as b } from "ambient";
                    export default v;
                    export default class C { }
                    export function bee() { }
                    import I = M;
                    import I2 = require("foo");
                    import * as Foo from "ambient";
                    import bar from "ambient";
                    import { baz } from "ambient";
                    import "ambient";
                }
            }
            """;

        (int Line, int Column, int Code, string Message)[] expected =
        [
            (3, 9, 1235, "A namespace declaration is only allowed at the top level of a namespace or module."),
            (4, 9, 1235, "A namespace declaration is only allowed at the top level of a namespace or module."),
            (8, 9, 1235, "A namespace declaration is only allowed at the top level of a namespace or module."),
            (10, 9, 1234, "An ambient module declaration is only allowed at the top level in a file."),
            (14, 9, 1231, "An export assignment must be at the top level of a file or module declaration."),
            (18, 9, 1233, "An export declaration can only be used at the top level of a namespace or module."),
            (19, 9, 1233, "An export declaration can only be used at the top level of a namespace or module."),
            (20, 9, 1233, "An export declaration can only be used at the top level of a namespace or module."),
            (21, 9, 1258, "A default export must be at the top level of a file or module declaration."),
            (22, 9, 1184, "Modifiers cannot appear here."),
            (23, 9, 1184, "Modifiers cannot appear here."),
            (24, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
            (25, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
            (26, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
            (27, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
            (28, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
            (29, 9, 1232, "An import declaration can only be used at the top level of a namespace or module."),
        ];

        Assert.Equal(expected, ParseDiagnostics(source));
    }

    [Fact]
    public void KeepsLegalTopLevelAndModuleBlockDeclarationsValid()
    {
        const string source = """
            import def, { a } from "pkg";
            import "side-effect";
            export * from "pkg";
            export { a };
            export default def;
            declare module "ambient" {
                export interface X { }
            }
            declare global { interface Window { } }
            declare namespace Ambient { export interface Thing { } }
            declare function ambientFn(): void;
            declare class AmbientClass { }
            declare const ambientValue: number;
            namespace Outer.Inner {
                import Alias = require("pkg");
                export { Alias };
                export = Alias;
                namespace Nested { }
                declare module "ambient-inner" { }
                declare global { }
                export function f() { }
                export class C { }
                abstract class AbstractClass { }
                async function asyncFunction() { }
                const enum Kind { A }
            }
            export namespace Exported {
                import X = require("pkg");
                export const x = 1;
            }
            """;

        Assert.Empty(ParseDiagnostics(source));
    }

    [Fact]
    public void ReportsModuleOnlyDeclarationsAndIllegalModifiersInNestedStatements()
    {
        const string source = """
            {
                namespace InBlock { }
                export namespace ExportedNamespace { }
                declare module "block-ambient" { }
                declare global { }
                export default class ExportedClass { }
                export function exportedFunction() { }
                export const exportedValue = 1;
                export interface ExportedInterface { }
                export type ExportedType = number;
                export enum ExportedEnum { A }
                declare function declaredFunction(): void;
                abstract class AllowedAbstract { }
                async function allowedAsync() { }
                const enum AllowedConstEnum { A }
            }
            function wrapper() {
                namespace InFunction { }
                export function innerExport() { }
                if (true)
                    export = value;
                for (;;)
                    export * from "pkg";
                switch (value) {
                    case 1:
                        import "side-effect";
                        break;
                }
                label: export { value };
            }
            export namespace AfterInvalid {
                import Alias = require("pkg");
                export const ok = 1;
                namespace Nested { export const nested = 1; }
            }
            """;

        (int Line, int Column, int Code)[] expected =
        [
            (2, 5, 1235),
            (3, 5, 1235),
            (4, 5, 1234),
            (5, 5, 1234),
            (6, 5, 1184),
            (7, 5, 1184),
            (8, 5, 1184),
            (9, 5, 1184),
            (10, 5, 1184),
            (11, 5, 1184),
            (12, 5, 1184),
            (18, 5, 1235),
            (19, 5, 1184),
            (21, 9, 1231),
            (23, 9, 1233),
            (26, 13, 1232),
            (29, 12, 1233),
        ];

        var actual = ParseDiagnostics(source)
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ReportsTheFirstIllegalModifierInsideBlocks()
    {
        const string source = """
            {
                async function allowed() { }
                abstract class Allowed { }
                const enum AllowedEnum { A }
                async export function oddOrder() { }
                abstract export class OddClass { }
                declare export function declaredExported() { }
            }
            """;

        (int Line, int Column, int Code)[] expected =
        [
            (5, 11, 1184),
            (6, 14, 1184),
            (7, 5, 1184),
        ];

        var actual = ParseDiagnostics(source)
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();
        Assert.Equal(expected, actual);
    }

    private static IReadOnlyList<(int Line, int Column, int Code, string Message)> ParseDiagnostics(string source)
    {
        var sourceText = SourceText.FromString(source, "index.ts");
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(sourceText, diagnostics);
        return diagnostics.Diagnostics
            .Select(diagnostic =>
            {
                var position = sourceText.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}
