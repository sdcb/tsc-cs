using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class BindingPatternRecoveryRegressionTests
{
    private const string PropertyDestructuringExpected =
        "Property destructuring pattern expected.";
    private const string ArrayElementDestructuringExpected =
        "Array element destructuring pattern expected.";
    private const string IdentifierExpected = "Identifier expected.";
    private const string CommaExpected = "',' expected.";
    private const string ColonExpected = "':' expected.";
    private const string DeclarationOrStatementExpected =
        "Declaration or statement expected.";

    [Fact]
    public void ObjectBindingPatternRecoveryReportsTs1180AndResynchronizes()
    {
        Assert.Equal(
            [(1, 13, 1180, PropertyDestructuringExpected)],
            Compile("const {...a,,} = {};"));
        Assert.Equal(
            [(1, 13, 1180, PropertyDestructuringExpected)],
            Compile("const {...a,, b} = {};"));
        Assert.Equal(
            [(1, 19, 1180, PropertyDestructuringExpected)],
            Compile("const {...a, /*c*/,} = {};"));
        Assert.Equal(
            [(1, 21, 1180, PropertyDestructuringExpected)],
            Compile("try {} catch ({...a,,}) {}"));
        Assert.Equal(
            [(1, 18, 1180, PropertyDestructuringExpected)],
            Compile("function f({...a,,}: object) {}"));
        Assert.Equal(
            [
                (1, 14, 1180, PropertyDestructuringExpected),
                (1, 16, 1128, DeclarationOrStatementExpected),
                (1, 18, 1128, DeclarationOrStatementExpected),
            ],
            Compile("const {...a, ; } = {};"));
    }

    [Fact]
    public void ArrayBindingPatternRecoveryReportsTs1181AndRespectsAbortTerminators()
    {
        Assert.Equal(
            [(1, 14, 1181, ArrayElementDestructuringExpected)],
            Compile("const [...a, ;"));
        Assert.Equal(
            [
                (1, 14, 1181, ArrayElementDestructuringExpected),
                (1, 16, 1128, DeclarationOrStatementExpected),
            ],
            Compile("const [...a, } = [];"));
        Assert.Equal(
            [(1, 19, 1181, ArrayElementDestructuringExpected)],
            Compile("function f([...a, ) {}"));
    }

    [Fact]
    public void ArrayAndObjectLiteralRecoveryStopsAtEnclosingSemicolon()
    {
        Assert.Equal(
            [(1, 22, 1137, "Expression or comma expected.")],
            Compile("const [...a = []] = [;"));
        Assert.Equal(
            [(1, 27, 1136, "Property assignment expected.")],
            Compile("const { ...x: y = {} } = {;"));
    }

    [Fact]
    public void BindingPatternMissingTerminatorsAbortAtEnclosingLists()
    {
        Assert.Equal(
            [(1, 17, 1005, CommaExpected)],
            Compile("function f({...a) {}"));
        Assert.Equal(
            [(1, 17, 1005, CommaExpected)],
            Compile("function f([...a) {}"));
        Assert.Equal(
            [(1, 22, 1005, CommaExpected)],
            Compile("const {x: {...a} = {};"));
        Assert.Equal(
            [(1, 22, 1005, CommaExpected)],
            Compile("const [x, [...a] = [];"));
        Assert.Equal(
            [
                (1, 20, 1005, CommaExpected),
                (1, 22, 1180, PropertyDestructuringExpected),
            ],
            Compile("try {} catch ({...a) {}"));
    }

    [Fact]
    public void ObjectBindingElementMissingColonContinuesWithIdentifierOrPattern()
    {
        Assert.Equal(
            [(1, 11, 1003, IdentifierExpected)],
            Compile("const {...{a}} = {};"));
        Assert.Equal(
            [(1, 16, 1003, IdentifierExpected)],
            Compile("function f({...{a}}: any) {}"));
        Assert.Equal(
            [(1, 19, 1005, ColonExpected)],
            Compile("const {...default {a}} = {};"));
        Assert.Equal(
            [(1, 19, 1005, ColonExpected)],
            Compile("const {...default [a]} = {};"));
        Assert.Equal(
            [(1, 16, 1005, ColonExpected)],
            Compile("const {... \"x\" {a}} = {};"));

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const {...default foo} = {};"),
            diagnostics);
        var pattern = Assert.IsType<ObjectBindingPatternSyntax>(
            Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements))
                .DeclarationList.Declarations[0].Name);
        var element = Assert.Single(pattern.Elements);
        Assert.True(element.IsRest);
        Assert.Equal("default", element.PropertyName!.Value);
        Assert.Equal("foo", element.Name.Value);

        diagnostics = new DiagnosticBag();
        file = Parser.ParseSourceFile(
            SourceText.FromString("const {...{a}} = {};"),
            diagnostics);
        pattern = Assert.IsType<ObjectBindingPatternSyntax>(
            Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements))
                .DeclarationList.Declarations[0].Name);
        element = Assert.Single(pattern.Elements);
        Assert.NotNull(element.PropertyName);
        var nested = Assert.IsType<ObjectBindingPatternSyntax>(element.Name);
        Assert.Equal("a", Assert.Single(nested.Elements).Name.Value);
    }

    [Fact]
    public void ObjectBindingMissingPropertyNameUsesIdentifierExpectedMessage()
    {
        Assert.Equal(
            [(1, 11, 1003, IdentifierExpected)],
            Compile("const {...} = {};"));
        Assert.Equal(
            [(1, 19, 1003, IdentifierExpected)],
            Compile("const { ... /*c*/ } = {};"));
        Assert.Equal(
            [(1, 11, 1003, IdentifierExpected)],
            Compile("const {...: y} = {};"));
    }

    [Fact]
    public void ArrayElisionsDoNotCreateCommaBindingsOrTupleAccesses()
    {
        Assert.Empty(Compile("const [,,] = [];"));
        Assert.Empty(Compile("const [,,,] = [];"));
        Assert.Empty(Compile("const [,,...a] = [];"));
        Assert.Empty(Compile("const [,a,,...rest] = [1,2,3,4];"));
        Assert.Empty(Compile("const [,] = [] as unknown as [];"));
        Assert.Empty(Compile("const [,,] = [] as unknown as [];"));
        Assert.Equal(
            [(1, 11, 2462, "A rest element must be last in a destructuring pattern.")],
            Compile("const [...a,,,] = [];"));
        Assert.Equal(
            [(1, 10, 2493, "Tuple type '[]' of length '0' has no element at index '1'.")],
            Compile("const [, a] = [] as unknown as [];"));
    }

    [Fact]
    public void BindingPatternInitializersInferTupleArityForRestAndNestedPatterns()
    {
        const string restNotLast = "A rest element must be last in a destructuring pattern.";
        Assert.Equal(
            [
                (1, 11, 2462, restNotLast),
                (1, 14, 2493, "Tuple type '[]' of length '0' has no element at index '1'."),
            ],
            Compile("const [...a, b] = [];"));
        Assert.Equal(
            [(1, 10, 2493, "Tuple type '[]' of length '0' has no element at index '1'.")],
            Compile("const [, a, , ...rest] = [];"));
        Assert.Equal(
            [(1, 15, 2493, "Tuple type '[]' of length '0' has no element at index '0'.")],
            Compile("const [a, ...[b,]] = [[1, 2]];"));
        Assert.Equal(
            [
                (1, 14, 2462, restNotLast),
                (1, 16, 2493, "Tuple type '[]' of length '0' has no element at index '1'."),
            ],
            Compile("const {x:[...a,b]} = {x:[]};"));
    }

    [Fact]
    public void ObjectBindingDefaultsKeepLiteralInferenceWithPatternContext()
    {
        var diagnostics = Compile("""
            const { x = 1 } = {};
            const ok: 1 = x;
            const bad: 2 = x;
            """);
        Assert.Equal(
            [(3, 7, 2322, "Type '1' is not assignable to type '2'.")],
            diagnostics);
    }

    [Fact]
    public void ForInPatternsAndObjectTypedParametersStillReportMissingProperties()
    {
        const string restNotLast = "A rest element must be last in a destructuring pattern.";
        const string restTypes = "Rest types may only be created from object types.";
        const string forInLhs =
            "The left-hand side of a 'for...in' statement cannot be a destructuring pattern.";
        Assert.Equal(
            [
                (1, 16, 2462, restNotLast),
                (1, 18, 2339, "Property 'b' does not exist on type '{}'."),
            ],
            Compile("function f({...a,b}: object) {}"));
        Assert.Equal(
            [
                (1, 12, 2491, forInLhs),
                (1, 16, 2462, restNotLast),
                (1, 16, 2700, restTypes),
                (1, 18, 2339, "Property 'b' does not exist on type 'String'."),
            ],
            Compile("for (const {...a,b} in {}) {}"));
        Assert.Equal(
            [
                (1, 12, 2491, forInLhs),
                (1, 13, 2339, "Property 'a' does not exist on type 'String'."),
                (1, 15, 2339, "Property 'b' does not exist on type 'String'."),
            ],
            Compile("for (const {a,b} in {}) {}"));
    }

    [Fact]
    public void AssignmentDestructuringReportsRestGrammarTupleBoundsAndComputedKeyErrors()
    {
        const string restNotLast = "A rest element must be last in a destructuring pattern.";
        const string trailingComma =
            "A rest parameter or binding pattern may not have a trailing comma.";
        Assert.Equal(
            [
                (1, 5, 2304, "Cannot find name 'a'."),
                (1, 6, 1013, trailingComma),
            ],
            Compile("[...a,] = [];"));
        Assert.Equal(
            [
                (1, 6, 2304, "Cannot find name 'a'."),
                (1, 7, 1013, trailingComma),
            ],
            Compile("({...a,} = {});"));
        Assert.Equal(
            [
                (1, 2, 2462, restNotLast),
                (1, 5, 2304, "Cannot find name 'a'."),
                (1, 7, 2304, "Cannot find name 'b'."),
                (1, 7, 2493, "Tuple type '[]' of length '0' has no element at index '1'."),
            ],
            Compile("[...a,b] = [];"));
        Assert.Equal(
            [
                (1, 9, 2304, "Cannot find name 'a'."),
                (1, 9, 2538, "Type 'any' cannot be used as an index type."),
            ],
            Compile("const {[a]: { ... /*c*/ b }} = {};"));
    }

    [Fact]
    public void RestParameterTrailingCommaPreservesDecoratorExpressions()
    {
        Assert.Equal(
            [
                (1, 14, 2304, "Cannot find name 'dec'."),
                (1, 32, 1013, "A rest parameter or binding pattern may not have a trailing comma."),
            ],
            Compile("class C { m(@dec ...a: number[],) {} }", experimentalDecorators: true));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool experimentalDecorators = false) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            experimentalDecorators: experimentalDecorators);
}
