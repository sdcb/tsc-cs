using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ObjectRestLoweringWaveTests
{
    private const string RestHelper =
        "var __rest = (this && this.__rest) || function (s, e) {\n" +
        "    var t = {};\n" +
        "    for (var p in s) if (Object.prototype.hasOwnProperty.call(s, p) && e.indexOf(p) < 0)\n" +
        "        t[p] = s[p];\n" +
        "    if (s != null && typeof Object.getOwnPropertySymbols === \"function\")\n" +
        "        for (var i = 0, p = Object.getOwnPropertySymbols(s); i < p.length; i++) {\n" +
        "            if (e.indexOf(p[i]) < 0 && Object.prototype.propertyIsEnumerable.call(s, p[i]))\n" +
        "                t[p[i]] = s[p[i]];\n" +
        "        }\n" +
        "    return t;\n" +
        "};";

    [Fact]
    public void RegistryArrowLowersWithInlineHelperAndBlockBody()
    {
        var source = Lines(
            "export function registry(registrations: any[] = []) {",
            "    return registrations.forEach(({ token, options, ...provider }: any) =>",
            "        register(token, provider as any, options));",
            "}",
            "declare function register(...args: any[]): any;");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function registry(registrations = []) {",
                "    return registrations.forEach((_a) => {",
                "        var { token, options } = _a, provider = __rest(_a, [\"token\", \"options\"]);",
                "        return register(token, provider, options);",
                "    });",
                "}"),
            output);
    }

    [Fact]
    public void ImportHelpersCommonJsMatchesTsyringeRegistryOutput()
    {
        var source = Lines(
            "import Provider from \"../providers/provider\";",
            "import InjectionToken from \"../providers/injection-token\";",
            "import RegistrationOptions from \"../types/registration-options\";",
            "import {instance as globalContainer} from \"../dependency-container\";",
            "",
            "/**",
            " * Class decorator factory that allows constructor dependencies to be registered at runtime.",
            " *",
            " * @return {Function} The class decorator",
            " */",
            "function registry(",
            "  registrations: ({",
            "    token: InjectionToken;",
            "    options?: RegistrationOptions;",
            "  } & Provider<any>)[] = []",
            "): (target: any) => any {",
            "  return function(target: any): any {",
            "    registrations.forEach(({token, options, ...provider}) =>",
            "      globalContainer.register(token, provider as any, options)",
            "    );",
            "",
            "    return target;",
            "  };",
            "}",
            "",
            "export default registry;");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "const tslib_1 = require(\"tslib\");",
                "const dependency_container_1 = require(\"../dependency-container\");",
                "/**",
                " * Class decorator factory that allows constructor dependencies to be registered at runtime.",
                " *",
                " * @return {Function} The class decorator",
                " */",
                "function registry(registrations = []) {",
                "    return function (target) {",
                "        registrations.forEach((_a) => {",
                "            var { token, options } = _a, provider = tslib_1.__rest(_a, [\"token\", \"options\"]);",
                "            return dependency_container_1.instance.register(token, provider, options);",
                "        });",
                "        return target;",
                "    };",
                "}",
                "exports.default = registry;"),
            output);
    }

    [Fact]
    public void ImportHelpersTslibAndTempNameConflictsUseNextSuffixes()
    {
        var source = Lines(
            "const tslib_1 = 1;",
            "const _a = 2;",
            "export const f = ({ x, ...rest }: any) => [tslib_1, _a, x, rest];");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2017") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.f = void 0;",
                "const tslib_2 = require(\"tslib\");",
                "const tslib_1 = 1;",
                "const _a = 2;",
                "const f = (_b) => {",
                "    var { x } = _b, rest = tslib_2.__rest(_b, [\"x\"]);",
                "    return [tslib_1, _a, x, rest];",
                "};",
                "exports.f = f;"),
            output);
    }

    [Theory]
    [InlineData("es2018")]
    [InlineData("es2019")]
    [InlineData("esnext")]
    public void Es2018AndAboveKeepNativeObjectRestWithoutHelpers(string target)
    {
        var source = Lines(
            "export function pick({ a, ...rest }: any) {",
            "    return [a, rest];",
            "}");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("esnext", target) { ImportHelpers = true });

        Assert.Contains("({ a, ...rest })", output);
        Assert.DoesNotContain("__rest", output);
        Assert.DoesNotContain("tslib", output);
    }

    [Fact]
    public void Es2017IsTheDownlevelBoundary()
    {
        var source = Lines(
            "export function pick({ a, ...rest }: any) {",
            "    return [a, rest];",
            "}");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Contains("var __rest = (this && this.__rest)", output);
        Assert.Contains("export function pick(_a) {", output);
        Assert.Contains("var { a } = _a, rest = __rest(_a, [\"a\"]);", output);
    }

    [Fact]
    public void NoObjectRestDoesNotRequestOrEmitRestHelper()
    {
        var source = Lines(
            "export function noObjectRest({ a, b }: any, ...args: any[]) {",
            "    const [first, ...tail] = args;",
            "    return [a, b, first, tail];",
            "}");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("esnext", "es2017") { ImportHelpers = true });

        Assert.Contains("function noObjectRest({ a, b }, ...args)", output);
        Assert.DoesNotContain("__rest", output);
        Assert.DoesNotContain("tslib", output);
    }

    [Fact]
    public void NestedArrayComputedDefaultAndTemplateBindingsMatchOracle()
    {
        var source = Lines(
            "declare function get(): any;",
            "declare function key(): string;",
            "export function more(input: any) {",
            "    const { [\"a-b\"]: dashed, [key()]: dyn, [`tpl`]: tpl, 2: two, ...rest } = input;",
            "    const [{ x, ...xr }, mid = get(), after, ...tail] = input;",
            "    for (const { f, ...fr } = input; f; f = 0) { console.log(fr); }",
            "    return [dashed, dyn, tpl, two, rest, x, xr, mid, after, tail];",
            "}",
            "export function assignDefaults(input: any) {",
            "    let inner: any, rest: any, a: any, b: any;",
            "    ({ nested: { x: a, ...inner } = {}, ...rest } = input);",
            "    ({ a = get(), ...b } = input);",
            "    return [a, inner, rest, b];",
            "}",
            "export function comma(input: any) {",
            "    let a: any, r: any;",
            "    return ([a, r] = [1, 2], ({ a, ...r } = input), a);",
            "}");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function more(input) {",
                "    const _a = input, { [\"a-b\"]: dashed } = _a, _b = key(), dyn = _a[_b], { [`tpl`]: tpl, 2: two } = _a, rest = __rest(_a, [\"a-b\", typeof _b === \"symbol\" ? _b : _b + \"\", `tpl`, \"2\"]);",
                "    const [_c, _d, after, ...tail] = input, { x } = _c, xr = __rest(_c, [\"x\"]), mid = _d === void 0 ? get() : _d;",
                "    for (const { f } = input, fr = __rest(input, [\"f\"]); f; f = 0) {",
                "        console.log(fr);",
                "    }",
                "    return [dashed, dyn, tpl, two, rest, x, xr, mid, after, tail];",
                "}",
                "export function assignDefaults(input) {",
                "    var _a, _b;",
                "    let inner, rest, a, b;",
                "    (_a = input.nested, _b = _a === void 0 ? {} : _a, { x: a } = _b, inner = __rest(_b, [\"x\"]), rest = __rest(input, [\"nested\"]));",
                "    ({ a = get() } = input, b = __rest(input, [\"a\"]));",
                "    return [a, inner, rest, b];",
                "}",
                "export function comma(input) {",
                "    let a, r;",
                "    return ([a, r] = [1, 2], ({ a } = input, r = __rest(input, [\"a\"])), a);",
                "}"),
            output);
    }

    [Fact]
    public void NumericPropertyExclusionKeysUseJavaScriptNumberFormatting()
    {
        var source = Lines(
            "export function nums(input: any) {",
            "    const { 1e3: a, 1.50: b, .5: c, 0x10: d, ...r } = input;",
            "    return [a, b, c, d, r];",
            "}");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function nums(input) {",
                "    const { 1e3: a, 1.50: b, .5: c, 0x10: d } = input, r = __rest(input, [\"1000\", \"1.5\", \"0.5\", \"16\"]);",
                "    return [a, b, c, d, r];",
                "}"),
            output);
    }

    [Fact]
    public void FollowingParametersAndAllLevelPatternFlatteningMatchOracle()
    {
        var source = Lines(
            "declare function get(): any;",
            "export function p1({ a, ...ra }: any = get(), { b }: any = get(), plain: any = get()) {",
            "    return [a, ra, b, plain];",
            "}",
            "export const p2 = ({ a, ...ra }: any = get(), { b }: any = get(), plain: any = get()) => [a, ra, b, plain];",
            "export function p3({ a, ...ra }: any, { b, ...rb }: any) {",
            "    return [a, ra, b, rb];",
            "}");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function p1(_a = get(), _b, plain) {",
                "    var { a } = _a, ra = __rest(_a, [\"a\"]);",
                "    var _c = _b === void 0 ? get() : _b, b = _c.b;",
                "    if (plain === void 0) { plain = get(); }",
                "    return [a, ra, b, plain];",
                "}",
                "export const p2 = (_a = get(), _b, plain) => {",
                "    var { a } = _a, ra = __rest(_a, [\"a\"]);",
                "    var _c = _b === void 0 ? get() : _b, b = _c.b;",
                "    if (plain === void 0) { plain = get(); }",
                "    return [a, ra, b, plain];",
                "};",
                "export function p3(_a, _b) {",
                "    var { a } = _a, ra = __rest(_a, [\"a\"]);",
                "    var b = _b.b, rb = __rest(_b, [\"b\"]);",
                "    return [a, ra, b, rb];",
                "}"),
            output);
    }

    [Fact]
    public void AssignmentPatternsHoistTempsAndTrackUsedResults()
    {
        var source = Lines(
            "declare function get(): any;",
            "export const arrowAssign1 = () => ({ a, ...r } = obj);",
            "export const arrowAssign2 = () => ({ a, ...r } = get());",
            "export const arrowAssign3 = () => ({ a: { x, ...inner }, ...outer } = get());",
            "const obj: any = {};",
            "let a: any, r: any, x: any, inner: any, outer: any;",
            "export function arrays(input: any) {",
            "    let x: any, y: any, r: any, tail: any, rest: any;",
            "    ([{ a, ...r }, x, ...tail] = input);",
            "    const value = ([{ a, ...r }, x, ...tail] = input);",
            "    ({ [key()]: x, ...rest } = input);",
            "    return [a, r, x, tail, rest, value];",
            "}",
            "declare function key(): string;",
            "export const topAssign = ({ a, ...r } = get());");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "var _a;",
                "export const arrowAssign1 = () => ({ a } = obj, r = __rest(obj, [\"a\"]), obj);",
                "export const arrowAssign2 = () => {",
                "    var _a;",
                "    return (_a = get(), { a } = _a, r = __rest(_a, [\"a\"]), _a);",
                "};",
                "export const arrowAssign3 = () => {",
                "    var _a, _b;",
                "    return (_a = get(), _b = _a.a, { x } = _b, inner = __rest(_b, [\"x\"]), outer = __rest(_a, [\"a\"]), _a);",
                "};",
                "const obj = {};",
                "let a, r, x, inner, outer;",
                "export function arrays(input) {",
                "    var _a, _b, _c, _d;",
                "    let x, y, r, tail, rest;",
                "    ([_a, x, ...tail] = input, { a } = _a, r = __rest(_a, [\"a\"]));",
                "    const value = ([_b, x, ...tail] = input, { a } = _b, r = __rest(_b, [\"a\"]), input);",
                "    (_c = input, _d = key(), x = _c[_d], rest = __rest(_c, [typeof _d === \"symbol\" ? _d : _d + \"\"]));",
                "    return [a, r, x, tail, rest, value];",
                "}",
                "export const topAssign = (_a = get(), { a } = _a, r = __rest(_a, [\"a\"]), _a);"),
            output);
    }

    [Fact]
    public void ForOfAndCatchLowerIntoBodyPrologue()
    {
        var source = Lines(
            "export function loops(items: any[]) {",
            "    let out: any[] = [];",
            "    for (const { a, ...r } of items) {",
            "        out.push(a, r);",
            "    }",
            "    try { throw { x: 1, y: 2 }; }",
            "    catch ({ x, ...rest }) { out.push(x, rest); }",
            "    return out;",
            "}");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function loops(items) {",
                "    let out = [];",
                "    for (let _a of items) {",
                "        const { a } = _a, r = __rest(_a, [\"a\"]);",
                "        out.push(a, r);",
                "    }",
                "    try {",
                "        throw { x: 1, y: 2 };",
                "    }",
                "    catch (_b) {",
                "        var { x } = _b, rest = __rest(_b, [\"x\"]);",
                "        out.push(x, rest);",
                "    }",
                "    return out;",
                "}"),
            output);
    }

    [Fact]
    public void ExportedDestructuringMatchesOracleInEsModuleAndCommonJs()
    {
        var source = Lines(
            "declare function get(): any;",
            "declare function key(): string;",
            "export const { a, b: renamed, ...rest } = get();",
            "export const { nested: { x, ...inner }, [key()]: computed, ...outer } = get();",
            "export const [{ first, ...tail }] = get();",
            "export function use() { return [a, renamed, rest, x, inner, computed, outer, first, tail]; }");

        var esm = Emit(
            source,
            new JavaScriptEmitOptions("esnext", "es2017") { ImportHelpers = true });
        Assert.Equal(
            Lines(
                "var _a, _b, _c, _d, _e;",
                "import { __rest } from \"tslib\";",
                "export const { a, b: renamed } = (_a = get(), _a), rest = __rest(_a, [\"a\", \"b\"]);",
                "export const { x } = (_b = get(), _c = _b.nested, _c), inner = __rest(_c, [\"x\"]), computed = (_d = key(), _b[_d]), outer = __rest(_b, [\"nested\", typeof _d === \"symbol\" ? _d : _d + \"\"]);",
                "export const [_e] = get(), { first } = _e, tail = __rest(_e, [\"first\"]);",
                "export function use() { return [a, renamed, rest, x, inner, computed, outer, first, tail]; }"),
            esm);

        var commonJs = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2017") { ImportHelpers = true });
        Assert.Equal(
            Lines(
                "\"use strict\";",
                "var _a, _b, _c, _d, _e;",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.tail = exports.first = exports.outer = exports.computed = exports.inner = exports.x = exports.rest = exports.renamed = exports.a = void 0;",
                "exports.use = use;",
                "const tslib_1 = require(\"tslib\");",
                "({ a: exports.a, b: exports.renamed } = (_a = get(), _a), exports.rest = tslib_1.__rest(_a, [\"a\", \"b\"]));",
                "({ x: exports.x } = (_b = get(), _c = _b.nested, _c), exports.inner = tslib_1.__rest(_c, [\"x\"]), exports.computed = (_d = key(), _b[_d]), exports.outer = tslib_1.__rest(_b, [\"nested\", typeof _d === \"symbol\" ? _d : _d + \"\"]));",
                "[_e] = get(), { first: exports.first } = _e, exports.tail = tslib_1.__rest(_e, [\"first\"]);",
                "function use() { return [exports.a, exports.renamed, exports.rest, exports.x, exports.inner, exports.computed, exports.outer, exports.first, exports.tail]; }"),
            commonJs);
    }

    [Fact]
    public void AsyncDownlevelArrowAndFunctionObjectRestMatchOracle()
    {
        var source = Lines(
            "export async function f({ a, ...r }: any) { return [a, r]; }",
            "export const g = async ({ a, ...r }: any) => [a, r];",
            "export const h = async ({ a, ...r }: any) => { return [a, r]; };",
            "export class C {",
            "    async m({ a, ...r }: any) { return [a, r]; }",
            "}",
            "export const arrowAssignAsync = async () => ({ a, ...r } = get());",
            "declare function get(): any;",
            "let a: any, r: any;");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2015"));

        Assert.Contains("var __awaiter = (this && this.__awaiter)", output);
        Assert.True(
            output.IndexOf("var __awaiter =", StringComparison.Ordinal) <
            output.IndexOf("var __rest =", StringComparison.Ordinal));
        Assert.Contains(
            "export const g = (_a) => __awaiter(void 0, void 0, void 0, function* () {\n" +
            "    var { a } = _a, r = __rest(_a, [\"a\"]);\n" +
            "    return [a, r];\n" +
            "});",
            output);
        Assert.Contains(
            "export const arrowAssignAsync = () => __awaiter(void 0, void 0, void 0, function* () {\n" +
            "    var _a;\n" +
            "    return (_a = get(), { a } = _a, r = __rest(_a, [\"a\"]), _a);\n" +
            "});",
            output);
        Assert.Contains(
            "export function f(_a) {\n" +
            "    return __awaiter(this, void 0, void 0, function* () { var { a } = _a, r = __rest(_a, [\"a\"]); return [a, r]; });\n" +
            "}",
            output);
        Assert.Contains(
            "export const h = (_a) => __awaiter(void 0, void 0, void 0, function* () { var { a } = _a, r = __rest(_a, [\"a\"]); return [a, r]; });",
            output);
        Assert.Contains(
            "    m(_a) {\n" +
            "        return __awaiter(this, void 0, void 0, function* () { var { a } = _a, r = __rest(_a, [\"a\"]); return [a, r]; });\n" +
            "    }",
            output);
        Assert.DoesNotContain("object-rest temp:", output);
    }

    [Fact]
    public void EmptyBodyAndSingleLineFormattingMatchesOracle()
    {
        var source = Lines(
            "export function empty({ a, ...r }: any) {}",
            "export const emptyArrow = ({ a, ...r }: any) => undefined;");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                RestHelper,
                "export function empty(_a) { var { a } = _a, r = __rest(_a, [\"a\"]); }",
                "export const emptyArrow = (_a) => {",
                "    var { a } = _a, r = __rest(_a, [\"a\"]);",
                "    return undefined;",
                "};"),
            output);
    }

    [Fact]
    public void ObjectLiteralSpreadLowersToNestedObjectAssignBelowEs2018()
    {
        var source = Lines(
            "const base = { a: 1 };",
            "const src = { a: 2, b: 3 };",
            "const obj = { __proto__: base, ...src, [\"b\"]: 4 };",
            "const arr = [{ ...base }, { ...src, c: 5 }];",
            "const f = () => ({ ...base, x: 1 });");

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2017"));

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "const base = { a: 1 };",
                "const src = { a: 2, b: 3 };",
                "const obj = Object.assign(Object.assign({ __proto__: base }, src), { [\"b\"]: 4 });",
                "const arr = [Object.assign({}, base), Object.assign(Object.assign({}, src), { c: 5 })];",
                "const f = () => (Object.assign(Object.assign({}, base), { x: 1 }));"),
            output);

        Assert.Equal(
            "\"use strict\";\n" + source,
            Emit(source, new JavaScriptEmitOptions("esnext", "es2022")));
    }

    [Fact]
    public void SourceMapAndCrlfInputStayValidAndStable()
    {
        var source = Lines(
            "export function registry(registrations: any[]) {",
            "    return registrations.forEach(({ token, options, ...provider }: any) =>",
            "        register(token, provider, options));",
            "}",
            "declare function register(...args: any[]): any;")
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "registry.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(
                new JavaScriptEmitOptions("commonjs", "es2017") { ImportHelpers = true })
            .EmitWithSourceMap(file, "registry.js", "../src/registry.ts");

        Assert.Equal(
            string.Join(
                "\n",
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.registry = registry;",
                "const tslib_1 = require(\"tslib\");",
                "function registry(registrations) {",
                "    return registrations.forEach((_a) => {",
                "        var { token, options } = _a, provider = tslib_1.__rest(_a, [\"token\", \"options\"]);",
                "        return register(token, provider, options);",
                "    });",
                "}",
                "//# sourceMappingURL=registry.js.map"),
            result.JavaScript);
        Assert.DoesNotContain("\r", result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"registry.js\",\"sourceRoot\":\"\",\"sources\":[\"../src/registry.ts\"],\"names\":[],\"mappings\":\";;;;AAAA,kBAAyB,aAAoB;IACzC,OAAO,aAAa,CAAC,OAAO,CAAC,CAAC,EAAoC,EAAE,EAAE;cAAtC,KAAK,EAAE,OAAO,SAAK,QAAQ;eACvD,QAAQ,CAAC,KAAK,EAAE,QAAQ,EAAE,OAAO,CAAC;KAAA,CAAC,CAAC;AAC5C,CAAC\"}",
            result.SourceMap);
    }

    private static string Emit(string source, JavaScriptEmitOptions options)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(options).Emit(file);
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";
}
