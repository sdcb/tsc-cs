using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationEmitterAdvancedTests
{
    [Fact]
    public void EmitsClassesConstructorsParametersAndModifiers()
    {
        const string source =
            "export class Account {\n" +
            "    private balance: number = 0;\n" +
            "    readonly owner?: string;\n" +
            "    constructor(public name: string, private id?: number) {}\n" +
            "    deposit<T>(amount: T): void {}\n" +
            "    get value(): number { return this.balance; }\n" +
            "}\n";

        Assert.Equal(
            "export declare class Account {\n" +
            "    name: string;\n" +
            "    private id?;\n" +
            "    private balance;\n" +
            "    readonly owner?: string;\n" +
            "    constructor(name: string, id?: number | undefined);\n" +
            "    deposit<T>(amount: T): void;\n" +
            "    get value(): number;\n" +
            "}\n",
            Emit(source));
    }

    [Fact]
    public void EmitsNonExportedTypeAliasesNeededByExportedInterfaces()
    {
        const string source = "type T = { x: number };\nexport interface I { f: T }\n";

        Assert.Equal(
            "type T = {\n    x: number;\n};\nexport interface I {\n    f: T;\n}\nexport {};\n",
            Emit(source));
    }

    [Fact]
    public void EmitsAmbientModulesEnumsAndSignatures()
    {
        Assert.Equal("declare module \"foo\";\n", Emit("declare module \"foo\";\n"));
        Assert.Equal(
            "export declare enum Direction {\n    Up = 0,\n    Down = 2\n}\n",
            Emit("export enum Direction { Up, Down = 2 }\n"));

        var objectOutput = Emit("export interface Callable { (x: string): number; new (x: string): object; run?(flag: boolean): void; }\n");
        Assert.Contains("(x: string): number;", objectOutput);
        Assert.Contains("new (x: string): object;", objectOutput);
        Assert.Contains("run?(flag: boolean): void;", objectOutput);
    }

    [Fact]
    public void KeepsSpaceBetweenAnonymousFunctionKeywordAndParameters()
    {
        Assert.Equal(
            "export default function (): number;\n",
            Emit("export default function () { return 1; }\n"));
    }

    [Fact]
    public void FormatsObjectBindingPatternWithSpacesInsideBraces()
    {
        Assert.Equal(
            "declare function bar({ a1, b1 }: {\n    a1: number;\n    b1: boolean;\n}): void;\n",
            Emit("declare function bar({ a1, b1 }: { a1: number; b1: boolean }): void;\n"));
    }

    private static string Emit(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
