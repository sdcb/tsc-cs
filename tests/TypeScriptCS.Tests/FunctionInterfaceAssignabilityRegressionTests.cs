namespace TypeScriptCS.Tests;

public sealed class FunctionInterfaceAssignabilityRegressionTests
{
    [Fact]
    public void FunctionTypeSatisfiesInterfaceExtendingFunctionWithOptionalProperties()
    {
        const string source = """
            interface SchedulerJob extends Function {
              id?: number;
              flags?: number;
            }

            type SchedulerJobs = SchedulerJob | SchedulerJob[];

            declare function queue(jobs: SchedulerJobs): void;

            queue(() => {});
            queue(() => 42);

            const job: SchedulerJob = () => {};
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void CallableConstructableAndExpandoSourcesSatisfyOptionalFunctionInterface()
    {
        const string source = """
            interface CallableSource {
              (): void;
              marker?: string;
            }

            class Constructed {}

            interface OptionalJob extends Function {
              id?: number;
              flags?: number;
            }

            declare const callableSource: CallableSource;
            const fromCallable: OptionalJob = callableSource;
            const fromConstructor: OptionalJob = Constructed;
            const fromAssigned: OptionalJob = Object.assign(() => {}, { flags: 1 });

            const expando = () => {};
            expando.id = 1;
            const fromExpando: OptionalJob = expando;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void RequiredUserPropertyOnFunctionInterfaceStillRejectsFunction()
    {
        const string source = """
            interface RequiredJob extends Function {
              id: number;
            }

            const job: RequiredJob = () => {};
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("RequiredJob", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncompatibleOptionalOverrideOfFunctionMemberStillRejectsFunction()
    {
        const string source = """
            interface OptionalApply extends Function {
              apply?: number;
            }

            const job: OptionalApply = () => {};
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([2430, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void IntersectionSourceKeepsExplicitPropertyConflictAndUsesFunctionMembersForTheRest()
    {
        const string source = """
            interface OptionalConflict extends Function {
              id?: number;
            }

            declare const conflicting: (() => void) & { id: string };
            const job: OptionalConflict = conflicting;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Types of property 'id' are incompatible.", diagnostic.Message, StringComparison.Ordinal);
    }
}
