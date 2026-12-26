using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UnusedPrivatePropertyRegressionTests
{
    [Fact]
    public void ReportsOnlyUnusedPrivateFieldsWhenKnownLiteralUnionIndexReadsSelectProperties()
    {
        var diagnostics = CompileCheck(
            """
            class C1 {
                private a = "a";
                private b = "b";

                private c = "c";
                private d = "d";

                getValue(key: "a" | "b") {
                    return this[key];
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [
                (5, 13, 6133, "'c' is declared but its value is never read."),
                (6, 13, 6133, "'d' is declared but its value is never read."),
            ],
            diagnostics);
    }

    [Fact]
    public void ArbitraryStringIndexingDoesNotCountAsReadingEveryPrivateField()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private a = "a";
                private b = "b";

                read(key: string) {
                    return (this as any)[key];
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [
                (2, 13, 6133, "'a' is declared but its value is never read."),
                (3, 13, 6133, "'b' is declared but its value is never read."),
            ],
            diagnostics);
    }

    [Fact]
    public void PureWritesDoNotCountAsReadsAndPublicFieldsAreNotReported()
    {
        const string source = """
            class C {
                private written = 0;
                public visible = 1;

                set(value: number) {
                    this.written = value;
                }
            }
            """;

        var enabled = CompileCheck(source, noUnusedLocals: true);
        Assert.Equal(
            [(2, 13, 6133, "'written' is declared but its value is never read.")],
            enabled);

        Assert.Empty(CompileCheck(source, noUnusedLocals: false));
    }

    [Fact]
    public void CountsSemanticReadsAndReportsUnusedPrivateMethods()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private directUsed = 1;
                private otherUsed = 2;
                private compoundUsed = 3;
                private destructuredUsed = 4;
                private static staticUsed = 5;

                private direct() { return this.directUsed; }
                private fromOther(other: C) { return other.otherUsed; }
                private compound() { this.compoundUsed += 1; }
                private destructure() {
                    const { destructuredUsed } = this;
                    return destructuredUsed;
                }
                private static readStatic() { return this.staticUsed; }
                private unusedMethod() {}

                run() {
                    this.direct();
                    this.fromOther(this);
                    this.compound();
                    this.destructure();
                    C.readStatic();
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [(16, 13, 6133, "'unusedMethod' is declared but its value is never read.")],
            diagnostics);
    }

    [Fact]
    public void CountsReadsFromFieldInitializersAndLexicalArrowInitializers()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private direct = 1;
                private fromDirect = this.direct;
                private arrow = 2;
                private fromArrow = () => this.arrow;

                read() {
                    return this.fromDirect + this.fromArrow();
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DoesNotFalsePositiveOnPrivateFieldsUsedInsideAbstractClassMethods()
    {
        var diagnostics = CompileCheck(
            """
            abstract class Base {
                private value = 1;
                read() { return this.value; }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsAllUnusedPrivateMemberKindsAndUsesTs6138ForParameterProperties()
    {
        const string source = """
            class C {
                #field = 1;
                #method() {}
                get #hashGetter() { return 1; }
                set #hashSetter(v: number) {}
                private method() {}
                private get getter() { return 1; }
                private set setter(v: number) {}
                private get pair() { return 1; }
                private set pair(v: number) {}
                constructor(private property = 1) {}
            }
            """;

        var diagnostics = CompileCheck(source, noUnusedLocals: true);
        Assert.Equal(
            [
                (2, 5, 6133, "'#field' is declared but its value is never read."),
                (3, 5, 6133, "'#method' is declared but its value is never read."),
                (4, 9, 6133, "'#hashGetter' is declared but its value is never read."),
                (5, 9, 6133, "'#hashSetter' is declared but its value is never read."),
                (6, 13, 6133, "'method' is declared but its value is never read."),
                (7, 17, 6133, "'getter' is declared but its value is never read."),
                (8, 17, 6133, "'setter' is declared but its value is never read."),
                (9, 17, 6133, "'pair' is declared but its value is never read."),
                (11, 25, 6138, "Property 'property' is declared but its value is never read."),
            ],
            diagnostics);

        Assert.Empty(CompileCheck(source, noUnusedLocals: false));
    }

    [Fact]
    public void CountsHashReadsOtherReceiversAccessorsWritesAndInitializers()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                #field = 1;
                static #staticField = 2;
                private method() {}
                #hashMethod() {}
                private get getter() { return 1; }
                private set setter(v: number) {}
                private arrow = () => this.#field;
                private fromDirect = this.#field;
                constructor(private property = 1) {}
                static staticHelper() { return this.#staticField; }
                run(other: C) {
                    this.method();
                    this.#hashMethod();
                    other.#field;
                    this["getter"];
                    this.setter = 3;
                    return this.property + this.arrow.length + this.fromDirect + C.staticHelper();
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void CountsPrivateIdentifierInOperatorOptionalCallsAndStaticReads()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                #inField = 1;
                #method() {}
                static #staticField = 2;
                private static field = 3;
                run(other: C) {
                    const has = #inField in other;
                    other.#method?.();
                    return has ? C.#staticField + C.field : 0;
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PureWritesDirectSelfRecursionAndWidenedStringIndexKeysDoNotCountAsReads()
    {
        var recursiveWrites = CompileUnusedCheck(
            """
            class C {
                private written = 0;
                #hashWritten = 0;
                constructor(private property = 1) {}
                private recursive() { this.recursive(); }
                private get selfGetter() { return this.selfGetter; }
                run() {
                    this.written = 2;
                    this.#hashWritten = 2;
                    this.property = 2;
                }
            }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [
                (2, 13, 6133, "'written' is declared but its value is never read."),
                (3, 5, 6133, "'#hashWritten' is declared but its value is never read."),
                (4, 25, 6138, "Property 'property' is declared but its value is never read."),
                (5, 13, 6133, "'recursive' is declared but its value is never read."),
                (6, 17, 6133, "'selfGetter' is declared but its value is never read."),
            ],
            recursiveWrites);

        var widenedIndex = CompileUnusedCheck(
            """
            class C {
                private x = 1;
                private y = 2;
                read(key: "x" | string) { return this[key]; }
            }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [
                (2, 13, 6133, "'x' is declared but its value is never read."),
                (3, 13, 6133, "'y' is declared but its value is never read."),
            ],
            widenedIndex);

        var literalKeyUnion = CompileCheck(
            """
            class C {
                private x = 1;
                private y = 2;
                read(key: "x" | "y") { return this[key]; }
            }
            """,
            noUnusedLocals: true);
        Assert.Empty(literalKeyUnion);
    }

    [Fact]
    public void ReportsAbstractClassExpressionsAndNestedClassesButSkipsAmbientDeclarations()
    {
        var diagnostics = CompileCheck(
            """
            abstract class Base {
                private field = 1;
                private method() {}
            }
            const Expr = class {
                #field = 1;
                private method() {}
            };
            function make() {
                class Local {
                    private get value() { return 1; }
                }
                return Local;
            }
            declare class Ambient {
                private field: number;
                private method(): void;
            }
            declare namespace AmbientNs {
                class Nested { private field: number; }
            }
            const StaticExpr = class {
                static #secret = 1;
                static read() { return StaticExpr.#secret; }
            };
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [
                (2, 13, 6133, "'field' is declared but its value is never read."),
                (3, 13, 6133, "'method' is declared but its value is never read."),
                (6, 5, 6133, "'#field' is declared but its value is never read."),
                (7, 13, 6133, "'method' is declared but its value is never read."),
                (11, 21, 6133, "'value' is declared but its value is never read."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsOverloadsDuplicateAccessorsAndParameterPropertiesPerPinnedRules()
    {
        var overloadsAndAccessors = CompileCheck(
            """
            class C {
                private overload(x: string): void;
                private overload(x: number): void;
                private overload(x: any) {}
                private get paired() { return 1; }
                private set paired(v: number) {}
                private get duplicate() { return 1; }
                private get duplicate() { return 2; }
                run() { return this.duplicate; }
            }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [
                (2, 13, 6133, "'overload' is declared but its value is never read."),
                (3, 13, 6133, "'overload' is declared but its value is never read."),
                (4, 13, 6133, "'overload' is declared but its value is never read."),
                (5, 17, 6133, "'paired' is declared but its value is never read."),
                (7, 17, 2300, "Duplicate identifier 'duplicate'."),
                (8, 17, 2300, "Duplicate identifier 'duplicate'."),
                (8, 17, 6133, "'duplicate' is declared but its value is never read."),
            ],
            overloadsAndAccessors);

        var duplicateFieldsAndMethods = CompileUnusedCheck(
            """
            class C {
                private field = 1;
                private field = 2;
                private method() {}
                private method() {}
                run() {
                    this.field;
                    this.method();
                }
            }
            """,
            noUnusedLocals: true);
        Assert.Empty(duplicateFieldsAndMethods);

        var accessMismatchDuplicate = CompileUnusedCheck(
            """
            class C { public m() {} private m() {} run() { this.m(); } }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 33, 6133, "'m' is declared but its value is never read.")],
            accessMismatchDuplicate);

        var parameterProperties = CompileCheck(
            """
            class C {
                constructor(private read = 1, private written = 2, private destructured = 3) {}
                run(src: { written: number }) {
                    const { destructured } = this;
                    this.written = 3;
                    return this.read + destructured;
                }
            }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [(2, 43, 6138, "Property 'written' is declared but its value is never read.")],
            parameterProperties);

        var pairedAccessors = CompileCheck(
            """
            class C {
                private get x() { return 1; }
                private set x(v: number) {}
                private get y() { return 1; }
                private set y(v: number) {}
                run() { return this.y; }
            }
            """,
            noUnusedLocals: true);
        Assert.Equal(
            [(2, 17, 6133, "'x' is declared but its value is never read.")],
            pairedAccessors);
    }

    [Fact]
    public void ReportsComputedPrivateMemberOnlyWhenItsConstantKeyIsNotRead()
    {
        var diagnostics = CompileCheck(
            """
            declare const key: "x";
            class C {
                private [key] = 1;
                read() { return this[key]; }
            }
            class D {
                private [key] = 1;
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [(7, 13, 6133, "'[key]' is declared but its value is never read.")],
            diagnostics);
    }

    [Fact]
    public void OptionalPrivateAccessDoesNotProduceFalseUnusedDiagnostics()
    {
        var unusedOnly = CompileUnusedCheck(
            """
            class C {
                #x = 1;
                #m?() {}
                run(other?: C) {
                    other?.#x;
                    return this.#m?.();
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(unusedOnly);
    }

    [Fact]
    public void ReportsLoopNestedClassMembersWhilePreservingUsedControls()
    {
        var unusedOnly = CompileUnusedCheck(
            """
            for (let i = 0; i < 1; i++) {
                class C {
                    private unused = 1;
                    private used = 2;
                    read() { return this.used; }
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [(3, 17, 6133, "'unused' is declared but its value is never read.")],
            unusedOnly);
    }

    [Fact]
    public void PrivateAccessorWritesAndAutoAccessorsCountAsReferences()
    {
        var propertyAndSetter = CompileUnusedCheck(
            "class C { private x = 1; private set x(v: number) {} m() { this.x = 2; } }",
            noUnusedLocals: true);
        Assert.Empty(propertyAndSetter);

        var parameterAndAccessor = CompileUnusedCheck(
            "class C { private get x() { return 1; } private set x(v: number) {} constructor(private x = 1) {} m() { this.x = 1; } }",
            noUnusedLocals: true);
        Assert.Empty(parameterAndAccessor);

        var autoAccessor = CompileUnusedCheck(
            "class C { private accessor x = 1; m() { this.x = 2; } } class D { private static accessor y = 1; static m() { this.y = 2; } }",
            noUnusedLocals: true);
        Assert.Empty(autoAccessor);

        var unusedAutoAccessor = CompileUnusedCheck(
            "class C { private accessor x = 1; }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 28, 6133, "'x' is declared but its value is never read.")],
            unusedAutoAccessor);
    }

    [Fact]
    public void ClassExpressionStaticHashReadsThroughAliasIifeAndNamedAlias()
    {
        var localAlias = CompileUnusedCheck(
            "const C = class { static #x = 1; m() { const self = C; return typeof self.#x; } };",
            noUnusedLocals: true);
        Assert.Empty(localAlias);

        var iife = CompileUnusedCheck(
            "const C = (() => class { static #x = 1; m() { return C.#x; } })();",
            noUnusedLocals: true);
        Assert.Empty(iife);

        var namedAlias = CompileUnusedCheck(
            "const C = class Inner { static #x = 1; m() { const self = Inner; return self.#x; } };",
            noUnusedLocals: true);
        Assert.Empty(namedAlias);

        var unusedControl = CompileUnusedCheck(
            "const C = class { static #x = 1; };",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 26, 6133, "'#x' is declared but its value is never read.")],
            unusedControl);
    }

    [Fact]
    public void AnnotatedDefaultsAndArrowDefaultsCountSelfReferences()
    {
        var annotatedOtherDefault = CompileUnusedCheck(
            "class C { private m(other: C, x = other.m(other)): void {} }",
            noUnusedLocals: true);
        Assert.Empty(annotatedOtherDefault);

        var arrowDefault = CompileUnusedCheck(
            "class C { private m(x = (() => this.m())()): void {} }",
            noUnusedLocals: true);
        Assert.Empty(arrowDefault);

        var directThisDefault = CompileUnusedCheck(
            "class C { private m(x = this.m()): void {} }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 19, 6133, "'m' is declared but its value is never read.")],
            directThisDefault);

        var annotatedOtherBody = CompileUnusedCheck(
            "class C { private m(other: C): void { other.m(); } }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 19, 6133, "'m' is declared but its value is never read.")],
            annotatedOtherBody);
    }

    [Fact]
    public void CountsNegativeLocalConstAndUniqueSymbolComputedPropertyReads()
    {
        var negative = CompileUnusedCheck(
            "class C { private [-1] = 1; m() { return this[-1]; } }",
            noUnusedLocals: true);
        Assert.Empty(negative);

        var localConst = CompileUnusedCheck(
            "function f() { const key = \"x\"; class C { private [key] = 1; m() { return this[key]; } } return C; }",
            noUnusedLocals: true);
        Assert.Empty(localConst);

        var uniqueSymbol = CompileUnusedCheck(
            "const sym: unique symbol = Symbol(); class C { private [sym] = 1; m() { return this[sym]; } }",
            noUnusedLocals: true);
        Assert.Empty(uniqueSymbol);

        var unusedLocalConst = CompileUnusedCheck(
            "function f() { const key = \"x\"; class C { private [key] = 1; } return C; }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 51, 6133, "'[key]' is declared but its value is never read.")],
            unusedLocalConst);

        var unusedUniqueSymbol = CompileUnusedCheck(
            "const sym: unique symbol = Symbol(); class C { private [sym] = 1; }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 56, 6133, "'[sym]' is declared but its value is never read.")],
            unusedUniqueSymbol);
    }

    [Fact]
    public void NestedPrivateIdentifierShadowingDoesNotMarkOuterMember()
    {
        var shadowed = CompileUnusedCheck(
            "class Outer { #x = 1; make() { return class Inner { #x = 2; read(o: Outer) { return o.#x; } }; } }",
            noUnusedLocals: true);
        Assert.Equal(
            [
                (1, 15, 6133, "'#x' is declared but its value is never read."),
                (1, 53, 6133, "'#x' is declared but its value is never read."),
            ],
            shadowed);

        var notShadowed = CompileUnusedCheck(
            "class Outer { #x = 1; make() { return class Inner { read(o: Outer) { return o.#x; } }; } }",
            noUnusedLocals: true);
        Assert.Empty(notShadowed);
    }

    [Fact]
    public void DuplicateAndAccessorGroupsShareBinderSymbolReferences()
    {
        var propertyAccessorsUsed = CompileUnusedCheck(
            "class C { private x = 1; private get x() { return 1; } private set x(v: number) {} m() { return this.x; } }",
            noUnusedLocals: true);
        Assert.Empty(propertyAccessorsUsed);

        var propertyAccessorsUnused = CompileUnusedCheck(
            "class C { private x = 1; private get x() { return 1; } private set x(v: number) {} }",
            noUnusedLocals: true);
        Assert.Equal(
            [
                (1, 19, 6133, "'x' is declared but its value is never read."),
                (1, 38, 6133, "'x' is declared but its value is never read."),
            ],
            propertyAccessorsUnused);

        var accessorsPropertyUsed = CompileUnusedCheck(
            "class C { private get x() { return 1; } private set x(v: number) {} private x = 1; m() { return this.x; } }",
            noUnusedLocals: true);
        Assert.Empty(accessorsPropertyUsed);

        var readonlyDuplicate = CompileUnusedCheck(
            "class C { private readonly x = 1; private x = 2; m() { return this.x; } }",
            noUnusedLocals: true);
        Assert.Empty(readonlyDuplicate);

        var optionalMethodDuplicate = CompileUnusedCheck(
            "class C { private m?() {} private m() {} run() { this.m(); } }",
            noUnusedLocals: true);
        Assert.Empty(optionalMethodDuplicate);
    }

    [Fact]
    public void GenericConstraintIndexDoesNotCountAsPrivateMemberRead()
    {
        var constrained = CompileUnusedCheck(
            "class C { private x = 1; m<K extends \"x\">(k: K) { return this[k]; } }",
            noUnusedLocals: true);
        Assert.Equal(
            [(1, 19, 6133, "'x' is declared but its value is never read.")],
            constrained);

        var literalUnionControl = CompileUnusedCheck(
            "class C { private x = 1; private y = 2; m(k: \"x\" | \"y\") { return this[k]; } }",
            noUnusedLocals: true);
        Assert.Empty(literalUnionControl);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool noUnusedLocals)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["strict"] = true,
            ["noUnusedLocals"] = noUnusedLocals,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-unused-private-property",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] CompileUnusedCheck(
        string source,
        bool noUnusedLocals) =>
        CompileCheck(source, noUnusedLocals)
            .Where(static diagnostic => diagnostic.Code is 6133 or 6138)
            .ToArray();
}
