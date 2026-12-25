namespace TypeScriptCS.Tests;

public sealed class ClassMemberVisibilityRelationRegressionTests
{
    [Fact]
    public void ProtectedAndPrivateMembersAreNotAssignableToPublicMappedShapes()
    {
        const string source = """
            class ProtectedStore {
                protected _store = 1;
            }
            class SecretStore {
                private _secret = 1;
            }
            declare const protectedStore: ProtectedStore;
            declare const secretStore: SecretStore;
            const protectedTarget: Partial<{ _store: number }> = protectedStore;
            const secretTarget: Partial<{ _secret: number }> = secretStore;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal([(9, 7, 2322), (10, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type 'ProtectedStore' is not assignable to type 'Partial<{ _store: number; }>'.\n" +
            "  Property '_store' is protected in type 'ProtectedStore' but public in type 'Partial<{ _store: number; }>'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type 'SecretStore' is not assignable to type 'Partial<{ _secret: number; }>'.\n" +
            "  Property '_secret' is private in type 'SecretStore' but not in type 'Partial<{ _secret: number; }>'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void ProtectedMethodsUseTheSameVisibilityRelation()
    {
        const string source = """
            class C {
                protected m(): number { return 1; }
            }
            declare const value: C;
            const target: Partial<{ m: () => number }> = value;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'C' is not assignable to type 'Partial<{ m: () => number; }>'.\n" +
            "  Property 'm' is protected in type 'C' but public in type 'Partial<{ m: () => number; }>'.",
            diagnostic.Message);
    }

    [Fact]
    public void InheritedProtectedMemberFailsArgumentVisibilityCheck()
    {
        const string source = """
            class Disposable {
                protected _store = 1;
            }
            class Service extends Disposable {
                readonly active = true;
            }
            declare function stub(value: Partial<{ readonly _store: number; readonly active: boolean }>): void;
            declare const service: Service;
            stub(service);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((9, 6, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Argument of type 'Service' is not assignable to parameter of type 'Partial<{ readonly _store: number; readonly active: boolean; }>'.\n" +
            "  Property '_store' is protected in type 'Service' but public in type 'Partial<{ readonly _store: number; readonly active: boolean; }>'.",
            diagnostic.Message);
    }

    [Fact]
    public void InheritedPrivateAndProtectedMembersRemainAssignableInBothDirections()
    {
        const string source = """
            class Base {
                protected p = 1;
                private q = 2;
            }
            class Derived extends Base {}
            declare const base: Base;
            declare const derived: Derived;
            const baseFromDerived: Base = derived;
            const derivedFromBase: Derived = base;
            const same: Base = base;
            const value: Base & Base = base;
            const sameFromIntersection: Base = value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
    }

    [Fact]
    public void PublicSourcesDoNotSatisfyPrivateOrProtectedTargetMembers()
    {
        const string source = """
            class PrivateTarget {
                private p = 1;
            }
            class ProtectedTarget {
                protected q = 1;
            }
            declare const privateSource: { p: number };
            declare const protectedSource: { q: number };
            const privateResult: PrivateTarget = privateSource;
            const protectedResult: ProtectedTarget = protectedSource;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal([(9, 7, 2322), (10, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type '{ p: number; }' is not assignable to type 'PrivateTarget'.\n" +
            "  Property 'p' is private in type 'PrivateTarget' but not in type '{ p: number; }'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '{ q: number; }' is not assignable to type 'ProtectedTarget'.\n" +
            "  Property 'q' is protected but type '{ q: number; }' is not a class derived from 'ProtectedTarget'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void SeparatePrivateDeclarationsAreIncompatible()
    {
        const string source = """
            class A {
                private p = 1;
            }
            class B {
                private p = 1;
            }
            declare const b: B;
            const a: A = b;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((8, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'B' is not assignable to type 'A'.\n" +
            "  Types have separate declarations of a private property 'p'.",
            diagnostic.Message);
    }

    [Fact]
    public void ProtectedOverridesRespectDeclaringClassDerivation()
    {
        const string validSource = """
            class Base {
                protected p = 1;
            }
            class Derived extends Base {
                protected p = 2;
            }
            class Inherit extends Base {}
            class Middle extends Base {
                protected p = 3;
            }
            class Leaf extends Middle {
                protected p = 4;
            }
            declare const derived: Derived;
            declare const inherit: Inherit;
            declare const leaf: Leaf;
            const baseFromDerived: Base = derived;
            const inheritFromDerived: Inherit = derived;
            const baseFromLeaf: Base = leaf;
            """;
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(validSource));

        const string invalidSource = """
            class Base {
                protected p = 1;
            }
            class Override extends Base {
                protected p = 2;
            }
            class Inherit extends Base {}
            declare const base: Base;
            declare const inherit: Inherit;
            const derivedFromBase: Override = base;
            const overrideFromInherit: Override = inherit;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(invalidSource);

        Assert.Equal([(10, 7, 2322), (11, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type 'Base' is not assignable to type 'Override'.\n" +
            "  Property 'p' is protected but type 'Base' is not a class derived from 'Override'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type 'Inherit' is not assignable to type 'Override'.\n" +
            "  Property 'p' is protected but type 'Base' is not a class derived from 'Override'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void UnrelatedProtectedClassesRemainIncompatible()
    {
        const string source = """
            class A {
                protected p = 1;
            }
            class B {
                protected p = 1;
            }
            declare const b: B;
            const a: A = b;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((8, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'B' is not assignable to type 'A'.\n" +
            "  Property 'p' is protected but type 'B' is not a class derived from 'A'.",
            diagnostic.Message);
    }

    [Fact]
    public void InheritedNonPublicMembersUseEffectiveRelationTypeInDiagnostics()
    {
        const string source = """
            class Disposable {
                protected _store = 1;
            }
            class EmptyDerived extends Disposable {}
            class Secret {
                private _secret = 1;
            }
            class EmptySecret extends Secret {}
            declare const protectedValue: EmptyDerived;
            declare const privateValue: EmptySecret;
            const protectedTarget: Partial<{ readonly _store: number }> = protectedValue;
            const privateTarget: Partial<{ readonly _secret: number }> = privateValue;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal([(11, 7, 2322), (12, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type 'EmptyDerived' is not assignable to type 'Partial<{ readonly _store: number; }>'.\n" +
            "  Property '_store' is protected in type 'Disposable' but public in type 'Partial<{ readonly _store: number; }>'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type 'EmptySecret' is not assignable to type 'Partial<{ readonly _secret: number; }>'.\n" +
            "  Property '_secret' is private in type 'Secret' but not in type 'Partial<{ readonly _secret: number; }>'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void EmptyDerivedPrivateTargetUsesBaseClassInDiagnostic()
    {
        const string source = """
            class Base {
                private p = 1;
            }
            class Target extends Base {}
            declare const source: { p: number };
            const target: Target = source;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((6, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '{ p: number; }' is not assignable to type 'Target'.\n" +
            "  Property 'p' is private in type 'Base' but not in type '{ p: number; }'.",
            diagnostic.Message);
    }

    [Fact]
    public void MappedPartialOfSameClassDoesNotIntroduceNonPublicKeys()
    {
        const string source = """
            class C {
                protected p = 1;
                private q = 2;
            }
            declare const value: C;
            const target: Partial<C> = value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
    }
}

