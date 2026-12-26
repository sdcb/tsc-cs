namespace TypeScriptCS.Tests;

public sealed class Aud0143To0146DeferredTypesRegressionTests
{
    [Fact]
    public void HomomorphicArrayAndTupleRemappingUsesObjectMembersAndTupleApparentKeys()
    {
        const string source = """
            type Remap<T> = { [K in keyof T as "mapped"]: true };
            type ArrayResult = Remap<string[]>;
            type TupleResult = Remap<[string, number]>;
            declare const arrayResult: ArrayResult;
            declare const tupleResult: TupleResult;

            const arrayValue: true = arrayResult.mapped;
            const tupleValue: true = tupleResult.mapped;
            const arrayConstruct: ArrayResult = { mapped: true };
            const tupleConstruct: TupleResult = { mapped: true };

            type Keep<T> = { [K in keyof T]: true };
            declare const kept: Keep<string[]>;
            const keptLength: number = kept.length;
            const keptItem: true = kept[0];
            const keptConstruct: Keep<string[]> = [true, true];

            type Prefix<T> = {
              [K in keyof T as K extends string ? `x_${K}` : never]: K;
            };
            declare const tupleKeys: Prefix<[string, number]>;
            const zero: "0" = tupleKeys.x_0;
            const one: "1" = tupleKeys.x_1;
            const length: "length" = tupleKeys.x_length;
            const map: "map" = tupleKeys.x_map;
            const push: "push" = tupleKeys.x_push;

            type NumericRemap = keyof { [P in string as P]: number };
            const numericKey: NumericRemap = 7;
            type TupleKey = keyof [string, number?];
            const mapKey: TupleKey = "map";
            const pushKey: TupleKey = "push";
            const indexKey: TupleKey = 7;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            sortByFile: false));
    }

    [Fact]
    public void HomomorphicMappedAnyKeepsKeyDomainButUsesStringIndexValues()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type M<T> = { [K in keyof T]: K };
            type K = keyof M<any>;
            declare const key: K;
            declare const sym: unique symbol;
            const asSymbol: K = sym;
            const asNumber: K = 0;
            const asString: K = "x";

            declare const mapped: M<any>;
            const atZero: string = mapped[0];
            const atX: string = mapped.x;

            type MapKeys<T extends string[] | number[]> = { [K in keyof T]: K };
            declare const arrayMapped: MapKeys<any>;
            const asArray: number[] = arrayMapped;
            const first: number = arrayMapped[0];
            const totalLength: number = arrayMapped.length;

            type One<T extends string[]> = { [K in keyof T]: K };
            declare const single: One<any>;
            const singleArray: number[] = single;
            """, target: "esnext", sortByFile: false));

        var sources = new[]
        {
            """
            type Mixed<T extends string[] | { tag: 1 }> = { [K in keyof T]: K };
            declare const mapped: Mixed<any>;
            const bad: number = mapped[0];
            """,
            """
            type ArrayIntersection<T extends string[] & { tag: "x" }> = { [K in keyof T]: K };
            declare const mapped: ArrayIntersection<any>;
            const bad: number = mapped[0];
            """,
            """
            type TwoArrays<T extends string[] & number[]> = { [K in keyof T]: K };
            declare const mapped: TwoArrays<any>;
            const bad: number = mapped[0];
            """,
            """
            type AnyUnion<T extends string[] | any> = { [K in keyof T]: K };
            declare const mapped: AnyUnion<any>;
            const bad: number = mapped[0];
            """,
        };

        foreach (var source in sources)
        {
            Assert.Equal(
                [(3, 7, 2322, "Type 'string' is not assignable to type 'number'.")],
                TestCompiler.CompileDiagnosticsWithPositions(
                    source,
                    target: "esnext",
                    sortByFile: false));
        }
    }

    [Fact]
    public void DeferredConditionalsKeepSourceTargetAndAnyBranchSemantics()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type RestArray<T> = [...T[]] extends [...string[]] ? T : never;
            function checkRest<T>(value: RestArray<T>) {
              const asString: string = value;
            }

            type Narrowed<T> = [T] extends [string] ? T : never;
            function keep<T>(value: Narrowed<T>) {
              const same: T = value;
              const asString: string = value;
            }
            """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 9, 2322, "Type 'Cond<T>' is not assignable to type 'number'.\n  Type 'string' is not assignable to type 'number'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Cond<T> = [T] extends [string] ? any : string;
                function check<T>(value: Cond<T>) {
                  const asNumber: number = value;
                }
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 9, 2322, "Type '1' is not assignable to type 'Cond<T>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Cond<T> = [T] extends [string] ? 1 : 2;
                function check<T>() {
                  const value: Cond<T> = 1;
                }
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 9, 2322, "Type 'Cond<T>' is not assignable to type 'boolean'.\n  Type 'number' is not assignable to type 'boolean'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Cond<T> = [[T]] extends [[string]] ? number : any;
                function check<T>(value: Cond<T>) {
                  const asBoolean: boolean = value;
                }
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 9, 2322, "Type '1 | 2' is not assignable to type '1'.\n  Type '2' is not assignable to type '1'."),
                (4, 9, 2322, "Type '1 | 2' is not assignable to type '2'.\n  Type '1' is not assignable to type '2'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Cond<T extends string> = `x-${T}` extends `x-${string}` ? 1 : 2;
                function check<T extends string>(value: Cond<T>) {
                  const asOne: 1 = value;
                  const asTwo: 2 = value;
                }
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 9, 2322, "Type '[T[keyof T]] extends [string] ? 1 : 2' is not assignable to type '1'.\n  Type '1 | 2' is not assignable to type '1'.\n    Type '2' is not assignable to type '1'."),
                (4, 9, 2322, "Type '[T[keyof T]] extends [string] ? 1 : 2' is not assignable to type '2'.\n  Type '1 | 2' is not assignable to type '2'.\n    Type '1' is not assignable to type '2'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type M<T> = { [K in keyof T]: [T[K]] extends [string] ? 1 : 2 };
                function check<T>(value: M<T>) {
                  const one: 1 = null! as M<T>[keyof T];
                  const two: 2 = null! as M<T>[keyof T];
                }
                """, target: "esnext", sortByFile: false));
    }

    [Fact]
    public void IndexedAccessOverGenericMappedTypeSimplifiesBeforeUnionTarget()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type M<T> = {
              [K in keyof T]: [T[K]] extends [string] ? { s: [T[K]] } : { n: [T[K]] };
            };
            function check<T>(value: M<T>[keyof T]) {
              const branch: { s: [T[keyof T]] } | { n: [T[keyof T]] } = value;
            }
            """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 9, 2322, "Type '1 | 2' is not assignable to type '1'.\n  Type '2' is not assignable to type '1'."),
                (5, 9, 2322, "Type '1 | 2' is not assignable to type '2'.\n  Type '1' is not assignable to type '2'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type M<T> = { [K in keyof T]: [T[K]] extends [string] ? 1 : 2 };
                function check<T>(value: M<T>[keyof T]) {
                  const both: 1 | 2 = value;
                  const one: 1 = value;
                  const two: 2 = value;
                }
                """, target: "esnext", sortByFile: false));
    }

    [Fact]
    public void SelfIndexedRecursiveMappedAliasesReportCircularPropertiesOnAccess()
    {
        Assert.Equal(
            [
                (4, 23, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
                (5, 23, 2615, "Type of property 'label' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number; label: string }
                declare const leaf: Self<Leaf>;
                const value: number = leaf.value;
                const label: string = leaf.label;
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 19, 2615, "Type of property 'a' circularly references itself in mapped type 'Self<Pair, string>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T, U> = { [K in keyof T]: Self<T, U>[K] };
                interface Pair { a: number }
                declare const pair: Self<Pair, string>;
                const a: number = pair.a;
                const again: Self<Pair, string> = pair;
                """, target: "esnext", sortByFile: false));
    }

    [Fact]
    public void SelfIndexedMappedPropertiesReportOnElementOptionalAndDestructuringRequests()
    {
        Assert.Equal(
            [
                (4, 23, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
                (5, 23, 2615, "Type of property 'label' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number; label: string }
                declare const leaf: Self<Leaf>;
                const value: number = leaf["value"];
                const label: string = leaf["label"];
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 9, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
                (4, 16, 2615, "Type of property 'label' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number; label: string }
                declare const leaf: Self<Leaf>;
                const { value, label } = leaf;
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 11, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number }
                declare const leaf: Self<Leaf> | undefined;
                const a = leaf?.value;
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 11, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number }
                declare const leaf: Self<Leaf> | undefined;
                const a = leaf?.["value"];
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (4, 23, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Self<T> = { [K in keyof T]: Self<T>[K] };
                interface Leaf { value: number }
                declare const leaf: Self<Leaf>;
                const first: number = leaf.value;
                const second: number = leaf["value"];
                """, target: "esnext", sortByFile: false));
    }

    [Fact]
    public void SelfIndexedMappedAliasesResolveQualifiedReferencesAndKeepUntouchedControlsClean()
    {
        Assert.Equal(
            [
                (6, 19, 2615, "Type of property 'value' circularly references itself in mapped type 'Self<Leaf>'."),
                (7, 19, 2615, "Type of property 'label' circularly references itself in mapped type 'Self<Leaf>'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                namespace N {
                  export type Self<T> = { [K in keyof T]: N.Self<T>[K] };
                }
                interface Leaf { value: number; label: string }
                declare const leaf: N.Self<Leaf>;
                const a: number = leaf.value;
                const b: string = leaf.label;
                """, target: "esnext", sortByFile: false));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type Self<T> = { [K in keyof T]: Self<T>[K] };
            type Inner<T> = { [K in keyof T]: Inner<T>[K] };
            type Outer<T> = Inner<T>;
            interface Leaf { value: number }
            declare const leaf: Outer<Leaf>;
            declare const unused: Self<Leaf>;
            type Keys = keyof Self<Leaf>;
            declare function identity(value: Self<Leaf>): Self<Leaf>;
            identity(leaf);
            """, target: "esnext", sortByFile: false));
    }

    [Fact]
    public void RecursiveMappedAliasesUseExistingInstantiationSlotsAndKeepRealCycles()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type M<T> = { [K in keyof T]: T[K] };
            interface Box {
              value: number;
              next: M<Box>;
            }
            declare const box: M<Box>;
            const value: number = box.value;
            const next: M<Box> = box.next;
            const nextNext: M<Box> = box.next.next;

            type Pair<T, U> = { [K in keyof T]: T[K] };
            interface PairBox {
              value: number;
              next: Pair<PairBox, string>;
            }
            declare const pairBox: Pair<PairBox, string>;
            const pairNext: Pair<PairBox, string> = pairBox.next;

            type SelfIndexed<T> = { [K in keyof T]: SelfIndexed<T>[K] };
            interface Leaf { value: number }
            declare const selfIndexed: SelfIndexed<Leaf>;

            type SelfIndexedPair<T, U> = { [K in keyof T]: SelfIndexedPair<T, U>[K] };
            declare const selfIndexedPair: SelfIndexedPair<Leaf, string>;

            type Loop<T> = { [K in keyof T as "x"]: Loop<T> };
            type LoopTuple = Loop<[string]>;
            declare const loop: LoopTuple;
            const loopValue: LoopTuple = loop.x;

            type LoopPair<T, U> = { [K in keyof T as "x"]: LoopPair<T, U> };
            declare const loopPair: LoopPair<[string], number>;
            const loopPairValue: LoopPair<[string], number> = loopPair.x;
            """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (5, 3, 2502, "'each' is referenced directly or indirectly in its own type annotation."),
                (5, 9, 2615, "Type of property 'each' circularly references itself in mapped type '{ [P in keyof Widget]: undefined extends Widget[P] ? never : P; }'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type NonOptionalKeys<T> = { [P in keyof T]: undefined extends T[P] ? never : P }[keyof T];
                type Child<T> = { [P in NonOptionalKeys<T>]: T[P] };
                interface Widget {
                  value: number;
                  each: Child<Widget>;
                }
                type WidgetChild = Child<Widget>;
                declare const widget: WidgetChild;
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (1, 6, 2456, "Type alias 'Recurse' circularly references itself."),
                (2, 9, 2313, "Type parameter 'K' has a circular constraint."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Recurse = {
                  [K in keyof Recurse]: Recurse[K];
                };
                """, target: "esnext", sortByFile: false));

        Assert.Equal(
            [
                (3, 19, 2589, "Type instantiation is excessively deep and possibly infinite."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions("""
                type Circular<T> = { [P in keyof T]: Circular<T> };
                type Tup = [number, number, number, number];
                function foo(arg: Circular<Tup>): Tup {
                  return arg;
                }
                """, target: "esnext", sortByFile: false));
    }
}
