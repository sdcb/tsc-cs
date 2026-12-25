namespace TypeScriptCS.Tests;

public sealed class ExploratoryV9ControlFlowRegressionTests
{
    [Fact]
    public void CapturedArrowUsesEvolvingAnyFlowOnlyPastLastAssignment()
    {
        const string source = """
            function f() {
                let x;
                x = "abc";
                const before = () => x;
                x = 42;
                const after = () => x;
                return [before, after];
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal([(2, 9, 7034), (4, 26, 7005)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void CapturedArrowPreservesMutableLocalNarrowingWithoutNestedAssignments()
    {
        const string source = """
            function f() {
                let i: number | undefined;
                i = 0;
                return (k: number) => k === i + 1;
            }
            function g(map: Map<string, number[]>, values: number[]) {
                let foo = map.get("a");
                if (foo == null) {
                    foo = [];
                }
                values.forEach(v => foo.push(v));
            }
            function h() {
                let r;
                r = "b";
                return () => r;
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void CapturedVarDeclarationDoesNotInheritOuterNarrowing()
    {
        const string source = """
            function f() {
                var foo: string | undefined;
                foo = "";
                return () => foo.toLocaleLowerCase();
            }
            """;

        var diagnostics = Compile(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 18, 18048), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'foo' is possibly 'undefined'.", diagnostic.Message);
    }

    [Fact]
    public void UnassignedTypeofConditionReturnsDeclaredType()
    {
        const string source = """
            var value: string | number;
            var str: string;
            var num: number;
            if ("string" === typeof value) {
                str = value;
            } else {
                num = value;
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal(
            [(4, 25, 2454), (7, 5, 2322), (7, 11, 2454)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Type 'string | number' is not assignable to type 'number'.\n  Type 'string' is not assignable to type 'number'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void InstanceofConflictAndForeignUnionProduceDiagnostics()
    {
        const string source = """
            interface I { global: string; }
            declare var result: I;
            declare var result2: I;
            if (!(result instanceof RegExp)) {
                result = result2;
            } else if (!result.global) {
            }

            interface OnChanges { onChanges(changes: Record<string, unknown>): void; }
            interface Validator { validate(): null | Record<string, unknown>; }
            class C { validate() { return {}; } }
            function foo() {
                let v: Validator & Partial<OnChanges> = null as any;
                if (v instanceof C) {
                    v;
                }
                if (v.onChanges) {
                    v.onChanges({});
                }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal([(6, 20, 2339), (17, 11, 2339), (18, 11, 2339)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.StartsWith("Property 'global' does not exist on type 'never'.", diagnostics[0].Message);
        Assert.Contains("Property 'onChanges' does not exist", diagnostics[1].Message);
        Assert.Contains("C", diagnostics[1].Message);
        Assert.Equal(diagnostics[1].Message, diagnostics[2].Message);
    }

    [Fact]
    public void AliasedConditionsRequireStableAnnotatedTargets()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: "bar"; bar: number };
            function annotated(obj: Obj) {
                const isFoo: boolean = obj.kind === "foo";
                if (isFoo) {
                    obj.foo;
                }
            }
            function reassigned(obj: Obj) {
                const isFoo = obj.kind === "foo";
                obj = obj;
                if (isFoo) {
                    obj.foo;
                }
            }
            function mutablePath(outer: { obj: Obj }) {
                const isFoo = outer.obj.kind === "foo";
                if (isFoo) {
                    outer.obj.foo;
                }
            }
            function reassignedTypeof(obj: { readonly x: string | number }) {
                const isString = typeof obj.x === "string";
                obj = { x: 42 };
                if (isString) {
                    const s: string = obj.x;
                }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal([(5, 13, 2339), (12, 13, 2339), (18, 19, 2339), (25, 15, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void ConstAndDestructuredDiscriminantAliasesNarrowOriginalObject()
    {
        const string source = """
            type Obj = { kind: "foo"; foo?: string } | { kind: "bar"; bar?: number };
            function directAlias(obj: Obj) {
                const kind = obj.kind;
                if (kind === "foo") {
                    obj.foo;
                } else {
                    obj.bar;
                }
            }
            function destructured(obj: Obj) {
                const { kind: k } = obj;
                switch (k) {
                    case "foo": obj.foo; break;
                    case "bar": obj.bar; break;
                }
            }
            function mixed(obj: Obj) {
                const { kind } = obj;
                const isFoo = kind == "foo";
                if (isFoo && obj.foo) {
                    const value: string = obj.foo;
                }
            }
            """;

        Assert.Empty(Compile(source));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);
}

