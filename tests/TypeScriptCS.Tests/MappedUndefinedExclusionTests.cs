namespace TypeScriptCS.Tests;

public sealed class MappedUndefinedExclusionTests
{
    [Fact]
    public void RemovesUndefinedFromRequiredMappedProperties()
    {
        const string source = """
            type Mutable = {
                limit?: number | undefined;
                methods?: string[] | undefined;
                jitter?: boolean | undefined;
            };
            type Normalized = {
                [K in Exclude<keyof Mutable, 'jitter'>]-?: K extends 'jitter'
                    ? Mutable[K]
                    : Exclude<Mutable[K], undefined>;
            } & Pick<Mutable, 'jitter'>;
            declare const normalized: Normalized;
            const limit: number = normalized.limit;
            const methods: string[] = normalized.methods;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.True(diagnostics.Length == 0, string.Join("\n", diagnostics.Select(static item => $"{item.Line}:{item.Column}:{item.Code}:{item.Message}")));
    }

    [Fact]
    public void DistinguishesDirectGenericAndConditionalExcludeCases()
    {
        const string source = """
            type M = { limit?: number | undefined; jitter?: boolean | undefined };
            type Direct = Exclude<M['limit'], undefined>;
            declare const direct: Direct;
            const directCheck: number = direct;
            type Generic<K extends keyof M> = Exclude<M[K], undefined>;
            type Applied = Generic<'limit'>;
            declare const applied: Applied;
            const appliedCheck: number = applied;
            type Conditional<K extends keyof M> = K extends 'jitter' ? M[K] : Exclude<M[K], undefined>;
            type CondApplied = Conditional<'limit'>;
            declare const condApplied: CondApplied;
            const condCheck: number = condApplied;
            type MappedWithoutConditional = {[K in Exclude<keyof M, 'jitter'>]-?: Exclude<M[K], undefined>};
            declare const mappedWithoutConditional: MappedWithoutConditional;
            const mappedCheck: number = mappedWithoutConditional.limit;
            type IntersectionM = Omit<M, 'jitter'> & { methods?: string[] | undefined };
            type GenericIntersection<K extends keyof IntersectionM> = Exclude<IntersectionM[K], undefined>;
            type IntersectionApplied = GenericIntersection<'limit'>;
            declare const intersectionApplied: IntersectionApplied;
            const intersectionCheck: number = intersectionApplied;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.True(diagnostics.Length == 0, string.Join("\n", diagnostics.Select(static item => $"{item.Line}:{item.Column}:{item.Code}:{item.Message}")));
    }
}
