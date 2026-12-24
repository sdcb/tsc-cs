namespace TypeScriptCS.Tests;

public sealed class HeldoutV8ThisPredicateDisplayTests
{
    [Fact]
    public void DisplaysThisTypePredicatesInFunctionSignatures()
    {
        const string source = """
            class RoyalGuard {
                isLeader(): this is LeadGuard {
                    return this instanceof LeadGuard;
                }
                isFollower(): this is FollowerGuard {
                    return this instanceof FollowerGuard;
                }
            }
            class LeadGuard extends RoyalGuard {
                lead(): void {};
            }
            class FollowerGuard extends RoyalGuard {
                follow(): void {};
            }
            let a: RoyalGuard = new FollowerGuard();
            a.isFollower = a.isLeader;
            a.isLeader = a.isFollower;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false);

        Assert.Equal(2, diagnostics.Length);
        Assert.Equal(
            "Type '() => this is LeadGuard' is not assignable to type '() => this is FollowerGuard'.\n" +
            "  Type predicate 'this is LeadGuard' is not assignable to 'this is FollowerGuard'.\n" +
            "    Property 'follow' is missing in type 'LeadGuard' but required in type 'FollowerGuard'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '() => this is FollowerGuard' is not assignable to type '() => this is LeadGuard'.\n" +
            "  Type predicate 'this is FollowerGuard' is not assignable to 'this is LeadGuard'.\n" +
            "    Property 'lead' is missing in type 'FollowerGuard' but required in type 'LeadGuard'.",
            diagnostics[1].Message);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
    }
}
