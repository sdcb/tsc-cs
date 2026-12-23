using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationEmitterPrecisionTests
{
    private const string CastReusesTypeNodeSource =
        "type P = { } & { name: string }\n" +
        "export let vLet = null! as P\n" +
        "export const vConst = null! as P\n" +
        "export function fn(p = null! as P) {}\n" +
        "export function fnWithRequiredDefaultParam(p = null! as P, req: number) {}\n" +
        "export class C {\n" +
        "    field = null! as P;\n" +
        "    optField? = null! as P;\n" +
        "    readonly roFiled = null! as P;\n" +
        "    method(p = null! as P) {}\n" +
        "    methodWithRequiredDefault(p = null! as P, req: number) {}\n" +
        "    constructor(public ctorField = null! as P) {}\n" +
        "    get x() { return null! as P }\n" +
        "    set x(v) { }\n" +
        "}\n" +
        "export default null! as P;\n" +
        "export function fnWithPartialAnnotationOnDefaultparam(x: P = null! as P, b: number) {}\n";

    [Fact]
    public void MatchesStrictNullDeclarationNormalization()
    {
        Assert.Equal(
            "type P = {} & {\n" +
            "    name: string;\n" +
            "};\n" +
            "export declare let vLet: P;\n" +
            "export declare const vConst: P;\n" +
            "export declare function fn(p?: P): void;\n" +
            "export declare function fnWithRequiredDefaultParam(p: P | undefined, req: number): void;\n" +
            "export declare class C {\n" +
            "    ctorField: P;\n" +
            "    field: P;\n" +
            "    optField?: P;\n" +
            "    readonly roFiled: P;\n" +
            "    method(p?: P): void;\n" +
            "    methodWithRequiredDefault(p: P | undefined, req: number): void;\n" +
            "    constructor(ctorField?: P);\n" +
            "    get x(): P;\n" +
            "    set x(v: P);\n" +
            "}\n" +
            "declare const _default: P;\n" +
            "export default _default;\n" +
            "export declare function fnWithPartialAnnotationOnDefaultparam(x: P | undefined, b: number): void;\n",
            Emit(CastReusesTypeNodeSource, strictNullChecks: true));
    }

    [Fact]
    public void OmitsImplicitUndefinedWhenStrictNullChecksIsFalse()
    {
        Assert.Equal(
            "type P = {} & {\n" +
            "    name: string;\n" +
            "};\n" +
            "export declare let vLet: P;\n" +
            "export declare const vConst: P;\n" +
            "export declare function fn(p?: P): void;\n" +
            "export declare function fnWithRequiredDefaultParam(p: P, req: number): void;\n" +
            "export declare class C {\n" +
            "    ctorField: P;\n" +
            "    field: P;\n" +
            "    optField?: P;\n" +
            "    readonly roFiled: P;\n" +
            "    method(p?: P): void;\n" +
            "    methodWithRequiredDefault(p: P, req: number): void;\n" +
            "    constructor(ctorField?: P);\n" +
            "    get x(): P;\n" +
            "    set x(v: P);\n" +
            "}\n" +
            "declare const _default: P;\n" +
            "export default _default;\n" +
            "export declare function fnWithPartialAnnotationOnDefaultparam(x: P, b: number): void;\n",
            Emit(CastReusesTypeNodeSource, strictNullChecks: false));
    }

    private static string Emit(string source, bool strictNullChecks)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter(strictNullChecks).Emit(syntax);
    }
}
