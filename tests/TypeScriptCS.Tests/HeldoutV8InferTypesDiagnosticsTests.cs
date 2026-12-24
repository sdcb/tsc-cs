namespace TypeScriptCS.Tests;

/// <summary>
/// Regression coverage for held-out v8 <c>inferTypes1.ts</c>: generic type-argument
/// constraint diagnostics (TS2344), illegal <c>infer</c> declaration grammar (TS1338),
/// conditional false-branch name lookup (TS2304), and mapped-type key constraints (TS2322).
/// </summary>
public sealed class HeldoutV8InferTypesDiagnosticsTests
{
    [Fact]
    public void ReportsBuiltInAndInferredTypeArgumentConstraintDiagnostics()
    {
        const string source = """
            type T17 = ReturnType<string>;
            type T18 = ReturnType<Function>;
            type U13 = InstanceType<string>;
            type U14 = InstanceType<Function>;
            type ArgumentType<T extends (x: any) => any> = T extends (a: infer A) => any ? A : any;
            type T24 = ArgumentType<(x: string, y: string) => number>;
            type T25 = ArgumentType<Function>;
            type T70<T extends string> = { x: T };
            type T72<T extends number> = { y: T };
            type T73<T> = T extends T72<infer U> ? T70<U> : never;
            """;

        Assert.Equal(
            [
                (1, 23, 2344, "Type 'string' does not satisfy the constraint '(...args: any) => any'."),
                (
                    2,
                    23,
                    2344,
                    "Type 'Function' does not satisfy the constraint '(...args: any) => any'.\n" +
                    "  Type 'Function' provides no match for the signature '(...args: any): any'."
                ),
                (3, 25, 2344, "Type 'string' does not satisfy the constraint 'abstract new (...args: any) => any'."),
                (
                    4,
                    25,
                    2344,
                    "Type 'Function' does not satisfy the constraint 'abstract new (...args: any) => any'.\n" +
                    "  Type 'Function' provides no match for the signature 'new (...args: any): any'."
                ),
                (
                    6,
                    25,
                    2344,
                    "Type '(x: string, y: string) => number' does not satisfy the constraint '(x: any) => any'.\n" +
                    "  Target signature provides too few arguments. Expected 2 or more, but got 1."
                ),
                (
                    7,
                    25,
                    2344,
                    "Type 'Function' does not satisfy the constraint '(x: any) => any'.\n" +
                    "  Type 'Function' provides no match for the signature '(x: any): any'."
                ),
                (
                    10,
                    44,
                    2344,
                    "Type 'U' does not satisfy the constraint 'string'.\n" +
                    "  Type 'number' is not assignable to type 'string'."
                ),
            ],
            Compile(source));
    }

    [Fact]
    public void AllowsLegalGenericConstraintInferAndMappedUsages()
    {
        const string source = """
            type Wrap2<T extends (...args: any) => any> = ReturnType<T>;
            type Str<T extends string> = T;
            type NarrowConstraint<T> = T extends string ? Str<T> : never;
            type T70<T extends string> = { x: T };
            type T71<T> = T extends T70<infer U> ? T70<U> : never;
            type T72<T extends number> = { y: T };
            type T74<T extends number, U extends string> = { x: T, y: U };
            type T75<T> = T extends T74<infer U, infer U> ? T70<U> | T72<U> | T74<U, U> : never;
            type Foo<T extends string, U extends T> = [T, U];
            type Bar<T> = T extends Foo<infer X, infer Y> ? Foo<X, Y> : never;
            type LegalMap<T, K extends keyof T> = { [P in K]: T[P] };
            type NarrowMap<T> = T extends string ? { [P in T]: void } : never;
            type LegalNarrowMap<T> = T extends keyof any ? { [P in T]: void } : never;
            type Fix<S extends string> = S extends `[${infer Head}]${infer Tail}` ? Fix<Tail> : S;
            type Remapped<T> = { [K in keyof T as `get${string & K}`]-?: T[K] };
            type Filtered<T, K extends PropertyKey> = { [P in keyof T as P extends K ? never : P]: T[P] };
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void ReportsIllegalInferDeclarationsAndFalseBranchNames()
    {
        const string source = """
            type T60 = infer U;
            type T61<T> = (infer A) extends infer B ? infer C : infer D;
            type T62<T> = U extends (infer U)[] ? U : U;
            type T63<T> = T extends ((infer A) extends infer B ? infer C : infer D) ? string : number;
            """;

        const string illegalInfer =
            "'infer' declarations are only permitted in the 'extends' clause of a conditional type.";
        Assert.Equal(
            [
                (1, 12, 1338, illegalInfer),
                (2, 16, 1338, illegalInfer),
                (2, 43, 1338, illegalInfer),
                (2, 53, 1338, illegalInfer),
                (3, 15, 2304, "Cannot find name 'U'."),
                (3, 43, 2304, "Cannot find name 'U'."),
            ],
            Compile(source));
    }

    [Fact]
    public void ReportsMappedTypeKeyConstraintViolationWithoutConcreteInstantiationFalsePositives()
    {
        const string invalid = "type B<T> = string extends T ? { [P in T]: void; } : T;";
        Assert.Equal(
            [
                (1, 40, 2322, "Type 'T' is not assignable to type 'string | number | symbol'."),
            ],
            Compile(invalid));

        const string legal = """
            type Legal<T> = T extends string ? { [P in T]: void } : never;
            type Concrete = Legal<number>;
            """;
        Assert.Empty(Compile(legal));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);
}
