namespace TypeScriptCS.Tests;

public sealed class HeldoutV7PartialTypePredicateTests
{
    [Fact]
    public void TypePredicateSelectsPartialObjectOverEmptyObjectConstituent()
    {
        const string source = """
            type Obj = {} | undefined;
            type User = { email: string; name: string };
            type PartialUser = Partial<User>;
            declare function isUser(obj: Obj): obj is PartialUser;
            function getUserName(obj: Obj) {
                if (isUser(obj)) {
                    return obj.name;
                }
                return '';
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void TypePredicateStillKeepsRicherUnionConstituentOverBaseInterface()
    {
        const string source = """
            interface Base { id: string }
            interface Parsed extends Base { parsed: true }
            declare function isBase(x: unknown): x is Base;
            function f(x: Parsed) {
              if (isBase(x)) {
                x.parsed;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
