using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForLoopFlowRegressionTests
{
    [Fact]
    public void MergesLoopCarriedAssignmentsBeforeNarrowingOrElseBranch()
    {
        const string source = """
            interface Rect { x: number; y: number; width: number; height: number; }
            export function collapse(rects: Rect[]) {
              const sorted = rects.slice().sort((a, b) => a.y - b.y);
              let previous: Rect | null = null;
              for (let i = 0; i < sorted.length; i++) {
                const rect = sorted[i];
                if (!previous || rect.y - previous.y > previous.height / 2) {
                  void rect;
                }
                previous = rect;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsLoopEntryUnionInsteadOfInitializerNull()
    {
        const string source = """
            interface Rect { y: number; height: number; }
            export function inspect(rects: Rect[]) {
              let previous: Rect | null = null;
              for (let i = 0; i < rects.length; i++) {
                const invalid: string = previous;
                previous = rects[i];
                void invalid;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Rect | null' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ForInOfAndForAwaitReplayIteratedTargetAtLoopHeader()
    {
        Assert.Empty(CompileCheck("""
            let x: number | string;
            for (x of [1] as number[]) {
              x.toFixed();
              x = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            let x: string | number;
            for (x in { a: 1 }) {
              x.toUpperCase();
              x = 1;
            }
            """));

        Assert.Empty(CompileCheck("""
            interface Both extends AsyncIterable<number>, Iterable<number> {}
            async function f(src: Both) {
              let x: number | string;
              for await (x of src) {
                x.toFixed();
                x = "s";
              }
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let holder: { x: number | string };
            for (holder.x of [1] as number[]) {
              holder.x.toFixed();
              holder.x = "s";
            }
            """));
    }

    [Fact]
    public void ForOfAndForAwaitReplayDestructuredTargetsAtLoopHeader()
    {
        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            for ([a, b] of [[1, 1]] as [number, number][]) {
              a.toFixed();
              b.toFixed();
              a = "s";
              b = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            for ({ x: a, y: b } of [{ x: 1, y: 1 }] as { x: number; y: number }[]) {
              a.toFixed();
              b.toFixed();
              a = "s";
              b = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            for ([{ x: a }, [b]] of [[{ x: 1 }, [2]]] as [{ x: number }, [number]][]) {
              a.toFixed();
              b.toFixed();
              a = "s";
              b = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            interface PairSource extends AsyncIterable<[number, number]>, Iterable<[number, number]> {}
            async function f(src: PairSource) {
              let a: number | string;
              let b: number | string;
              for await ([a, b] of src) {
                a.toFixed();
                b.toFixed();
                a = "s";
                b = "s";
              }
            }
            """));

        Assert.Empty(CompileCheck("""
            interface NumberRows extends AsyncIterable<number[]>, Iterable<number[]> {}
            async function f(src: NumberRows) {
              let a: number | string;
              let rest: number[] | string;
              for await ([a, ...rest] of src) {
                a.toFixed();
                rest.push(0);
                a = "s";
                rest = "s";
              }
            }
            """));
    }

    [Fact]
    public void ForOfDestructuringReplayHandlesDefaultsRestPathsAndContinue()
    {
        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            for ([a = 1] of [[undefined]] as (number | undefined)[][]) {
              a.toFixed();
              a = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare const src: { a?: number }[];
            for ({ a = 1 } of src) {
              a.toFixed();
              a = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare const src: (number | undefined)[][][];
            for ([[a = 1]] of src) {
              a.toFixed();
              a = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let rest: number[] | string;
            for ([a, ...rest] of [[1, 2, 3]] as number[][]) {
              a.toFixed();
              rest.push(0);
              a = "s";
              rest = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let holder: { a: number | string };
            declare let arr: (number | string)[];
            declare const src: { x: number; y: number }[];
            for ({ x: holder.a, y: arr[0] } of src) {
              holder.a.toFixed();
              arr[0].toFixed();
              holder.a = "s";
              arr[0] = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare const cond: boolean;
            declare let a: number | string;
            declare let b: number | string;
            for ([a, b] of [[1, 1]] as [number, number][]) {
              if (cond) {
                a = "s";
                b = "s";
                continue;
              }
              a.toFixed();
              b.toFixed();
              a = "s";
              b = "s";
            }
            """));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare const rows: [number, number][];
            for ([...[a, b]] of rows) {
              a.toFixed();
              b.toFixed();
              a = "s";
              b = "s";
            }
            """));
    }

    [Fact]
    public void DestructuringReplayPreservesOracleDiagnosticsWithoutDuplicates()
    {
        var mismatchedPattern = Assert.Single(CompileCheck("""
            declare let a: number;
            for ([a] of [["s"]] as [string][]) {
              a.toFixed();
            }
            """));
        Assert.Equal((2, 7, 2322), (mismatchedPattern.Line, mismatchedPattern.Column, mismatchedPattern.Code));

        var bodyReassignments = CompileCheck("""
            declare let a: number;
            declare let b: number;
            for ([a, b] of [[1, 1]] as [number, number][]) {
              a.toFixed();
              a = "s";
              b = "s";
            }
            """);
        Assert.Equal(
            [(5, 3, 2322), (6, 3, 2322)],
            bodyReassignments.Select(static diagnostic =>
                (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());

        var missingTarget = Assert.Single(CompileCheck("""
            declare const rows: [number][];
            for ([missing] of rows) {}
            """));
        Assert.Equal((2, 7, 2304), (missingTarget.Line, missingTarget.Column, missingTarget.Code));

        var constantTarget = Assert.Single(CompileCheck("""
            declare const src: [number][];
            const a = 1;
            for ([a] of src) {
              a.toFixed();
            }
            """));
        Assert.Equal((3, 7, 2588), (constantTarget.Line, constantTarget.Column, constantTarget.Code));

        var readonlyTarget = Assert.Single(CompileCheck("""
            declare const src: { x: number }[];
            declare const holder: { readonly a: number | string };
            for ({ x: holder.a } of src) {
              void holder.a;
            }
            """));
        Assert.Equal((3, 18, 2540), (readonlyTarget.Line, readonlyTarget.Column, readonlyTarget.Code));

        var postLoop = Assert.Single(CompileCheck("""
            declare let a: number | string;
            for ([a] of [[1]] as [number][]) {
              a.toFixed();
              a = "s";
            }
            a.toFixed();
            """));
        Assert.Equal((6, 3, 2339), (postLoop.Line, postLoop.Column, postLoop.Code));

        var invalidForIn = Assert.Single(CompileCheck("""
            declare let a: any;
            declare let b: any;
            for ([a, b] in { x: 1 }) {}
            """));
        Assert.Equal((3, 6, 2491), (invalidForIn.Line, invalidForIn.Column, invalidForIn.Code));

        var tupleRest = Assert.Single(CompileCheck("""
            declare let first: number | string;
            declare let rest: [number, number] | string;
            declare const rows: [number, number, number][];
            for ([first, ...rest] of rows) {
              first.toFixed();
              rest[0].toFixed();
              first = "s";
              rest = "s";
            }
            """));
        Assert.Equal((6, 11, 2339), (tupleRest.Line, tupleRest.Column, tupleRest.Code));
        Assert.Contains(
            "Property 'toFixed' does not exist on type 'string | number'.",
            tupleRest.Message,
            StringComparison.Ordinal);

        var objectRest = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let rest: { y: number } | string;
            for ({ x: a, ...rest } of [{ x: 1, y: 2 }] as { x: number; y: number }[]) {
              a.toFixed();
              rest.y.toFixed();
              a = "s";
              rest = "s";
            }
            """));
        Assert.Equal((5, 8, 2339), (objectRest.Line, objectRest.Column, objectRest.Code));
        Assert.Contains(
            "Property 'y' does not exist on type 'string | { y: number; }'.",
            objectRest.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultExpressionReferencesEarlierDestructuringTargetUsePrePatternFlow()
    {
        var objectLoop = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare const rows: { x?: number; y?: number }[];
            for ({ x: a = 1, y: b = a } of rows) {
              a.toFixed();
              b.toFixed();
              b = "s";
            }
            """));
        Assert.Equal((6, 5, 2339), (objectLoop.Line, objectLoop.Column, objectLoop.Code));
        Assert.Contains(
            "Property 'toFixed' does not exist on type 'string | number'.",
            objectLoop.Message,
            StringComparison.Ordinal);

        var arrayLoop = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare const rows: (number | undefined)[][];
            for ([a = 1, b = a] of rows) {
              a.toFixed();
              b.toFixed();
            }
            """));
        Assert.Equal((6, 5, 2339), (arrayLoop.Line, arrayLoop.Column, arrayLoop.Code));

        var oneTime = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare const row: { x?: number; y?: number };
            ({ x: a = 1, y: b = a } = row);
            a.toFixed();
            b.toFixed();
            """));
        Assert.Equal((6, 3, 2339), (oneTime.Line, oneTime.Column, oneTime.Code));

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare const rows: { x?: number; y?: number }[];
            for ({ x: a = 1, y: b = 2 } of rows) {
              a.toFixed();
              b.toFixed();
              b = "s";
            }
            """));
    }

    [Fact]
    public void DefaultExpressionAssignmentsPreserveExternalAndPathFlowEffects()
    {
        var loop = CompileCheck("""
            declare let a: number | string;
            declare let c: number | string;
            declare let d: number | string;
            declare let some: number | string;
            declare const rows: { x?: number; y?: number }[];
            if (typeof c === "number") {
              for ({ x: a = 1, y: d = (c = some) } of rows) {
                c.toFixed();
                d.toFixed();
              }
            }
            """);
        Assert.Equal([(8, 7, 2339), (9, 7, 2339)], loop.Select(static item => (item.Line, item.Column, item.Code)).ToArray());

        var oneTime = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare let c: number | string;
            declare let some: number | string;
            declare const row: { x?: number; y?: number };
            if (typeof c === "number") {
              ({ x: a = 1, y: b = (c = some) } = row);
              c.toFixed();
            }
            """));
        Assert.Equal(2339, oneTime.Code);

        var path = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number | string;
            declare let holder: { c: number | string };
            declare let some: number | string;
            declare const rows: { x?: number; y?: number }[];
            if (typeof holder.c === "number") {
              for ({ x: a = 1, y: b = (holder.c = some) } of rows) {
                holder.c.toFixed();
              }
            }
            """));
        Assert.Equal(2339, path.Code);

        var call = Assert.Single(CompileCheck("""
            declare function makeUnion(): number | string;
            declare let a: number | string;
            declare let b: number | string;
            declare let c: number | string;
            declare const rows: { x?: number; y?: number }[];
            if (typeof c === "number") {
              for ({ x: a = 1, y: b = (c = makeUnion()) } of rows) {
                c.toFixed();
              }
            }
            """));
        Assert.Equal(2339, call.Code);
    }

    [Fact]
    public void LoopHeaderSnapshotMergesPrenarrowedTargetsWithIteratorUpdates()
    {
        var stringLength = Assert.Single(CompileCheck("""
            declare let a: number | string;
            declare let b: number;
            declare const rows: { x?: number; y?: number }[];
            if (typeof a === "string") {
              for ({ x: a = 1, y: b = a.length } of rows) {
                a.toFixed();
                b.toFixed();
              }
            }
            """));
        Assert.Equal(2339, stringLength.Code);

        var pathLength = Assert.Single(CompileCheck("""
            declare let holder: { a: number | string; b: number };
            declare const rows: { x?: number; y?: number }[];
            if (typeof holder.a === "string") {
              for ({ x: holder.a = 1, y: holder.b = holder.a.length } of rows) {
                holder.a.toFixed();
                holder.b.toFixed();
              }
            }
            """));
        Assert.Equal(2339, pathLength.Code);

        Assert.Empty(CompileCheck("""
            declare let a: number | string;
            declare let b: number;
            declare const row: { x?: number; y?: number };
            if (typeof a === "string") {
              ({ x: a = 1, y: b = a.length } = row);
              a.toFixed();
              b.toFixed();
            }
            """));

        var forAwait = CompileCheck("""
            interface Rows extends AsyncIterable<[number?, number?]>, Iterable<[number?, number?]> {}
            async function f(rows: Rows) {
              let a: number | string;
              let b: number | string;
              for await ([a = 1, b = a] of rows) {
                a.toFixed();
                b.toFixed();
              }
            }
            """);
        Assert.Contains(forAwait, static item => item.Code == 2454);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);
}
