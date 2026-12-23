using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserExtraWaveTests
{
    private const string AwaitReservedMessage = "Identifier expected. 'await' is a reserved word that cannot be used here.";

    private const string ClassStaticBlock22Source = """
let await: "any";
class C {
  static {
    let await: any; // illegal, cannot declare a new binding for await
  }
  static {
    let { await } = {} as any; // illegal, cannot declare a new binding for await
  }
  static {
    let { await: other } = {} as any; // legal
  }
  static {
    let await; // illegal, cannot declare a new binding for await
  }
  static {
    function await() { }; // illegal
  }
  static {
    class await { }; // illegal
  }

  static {
    class D {
      await = 1; // legal
      x = await; // legal (initializers have an implicit function boundary)
    };
  }
  static {
    (function await() { }); // legal, 'await' in function expression name not bound inside of static block
  }
  static {
    (class await { }); // legal, 'await' in class expression name not bound inside of static block
  }
  static {
    (function () { return await; }); // legal, 'await' is inside of a new function boundary
  }
  static {
    (() => await); // legal, 'await' is inside of a new function boundary
  }

  static {
    class E {
      constructor() { await; }
      method() { await; }
      get accessor() {
        await;
        return 1;
      }
      set accessor(v: any) {
        await;
      }
      propLambda = () => { await; }
      propFunc = function () { await; }
    }
  }
  static {
    class S {
      static method() { await; }
      static get accessor() {
        await;
        return 1;
      }
      static set accessor(v: any) {
        await;
      }
      static propLambda = () => { await; }
      static propFunc = function () { await; }
    }
  }
}
""";

    private const string ClassStaticBlock26Source = """
class C {
    static {
        await; // illegal
    }
    static {
        await (1); // illegal
    }
    static {
        ({ [await]: 1 }); // illegal
    }
    static {
        class D {
            [await] = 1; // illegal (computed property names are evaluated outside of a class body
        };
    }
    static {
        ({ await }); // illegal short-hand property reference
    }
    static {
        await: // illegal, 'await' cannot be used as a label
        break await; // illegal, 'await' cannot be used as a label
    }
    static {
        function f(await) { }
        const ff = (await) => { }
        const fff = await => { }
    }
}
""";

    [Fact]
    public void ReportsReservedAwaitBindingsInStaticBlocksLikeOracle()
    {
        // probe/classStaticBlock22: the pinned binder reports TS1359 for illegal bindings
        // in the static block's [Await] context, including function/class expression names.
        var diagnostics = ParseDiagnostics(ClassStaticBlock22Source);

        Assert.Equal(
            [
                (4, 9, 1359, AwaitReservedMessage),
                (7, 11, 1359, AwaitReservedMessage),
                (13, 9, 1359, AwaitReservedMessage),
                (16, 14, 1359, AwaitReservedMessage),
                (19, 11, 1359, AwaitReservedMessage),
                (29, 15, 1359, AwaitReservedMessage),
                (32, 12, 1359, AwaitReservedMessage),
            ],
            diagnostics);
    }

    [Fact]
    public void ParsesAwaitAsIdentifierInsideNestedStaticBlockBoundaries()
    {
        var source = SourceText.FromString(ClassStaticBlock22Source, "index.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        var classDeclaration = Assert.IsType<ClassDeclarationSyntax>(file.Statements[1]);
        var blocks = classDeclaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
        Assert.Equal(13, blocks.Length);

        // Field initializers in a nested class have an implicit function boundary.
        var nestedClass = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(blocks[6].Body.Statements.OfType<ClassDeclarationSyntax>()));
        var fields = nestedClass.Members.OfType<PropertyDeclarationSyntax>().ToArray();
        Assert.Equal(["await", "x"], fields.Select(static field => field.Name.Value).ToArray());
        AssertIsIdentifier(fields[1].Initializer, "await");

        // A function expression body is a new boundary: `return await;` uses the identifier.
        var functionStatement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(blocks[9].Body.Statements));
        var parenthesizedFunction = Assert.IsType<ParenthesizedExpressionSyntax>(functionStatement.Expression);
        var functionExpression = Assert.IsType<FunctionExpressionSyntax>(parenthesizedFunction.Expression);
        var returnStatement = Assert.IsType<ReturnStatementSyntax>(Assert.Single(functionExpression.Declaration.Body!.Statements));
        AssertIsIdentifier(returnStatement.Expression, "await");

        // An arrow expression body is a new boundary: `() => await` uses the identifier.
        var arrowStatement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(blocks[10].Body.Statements));
        var parenthesizedArrow = Assert.IsType<ParenthesizedExpressionSyntax>(arrowStatement.Expression);
        var arrow = Assert.IsType<ArrowFunctionSyntax>(parenthesizedArrow.Expression);
        AssertIsIdentifier(Assert.IsType<IdentifierExpressionSyntax>(arrow.Body), "await");

        // Method and constructor bodies in a nested class are new boundaries as well.
        var classE = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(blocks[11].Body.Statements));
        var constructor = Assert.IsType<ConstructorDeclarationSyntax>(classE.Members[0]);
        var constructorStatement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(constructor.Body!.Statements));
        AssertIsIdentifier(constructorStatement.Expression, "await");
        var method = Assert.IsType<MethodDeclarationSyntax>(classE.Members[1]);
        var methodStatement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(method.Body!.Statements));
        AssertIsIdentifier(methodStatement.Expression, "await");
    }

    [Fact]
    public void ReportsStaticBlockAwaitRecoveryDiagnosticsLikeOracle()
    {
        // probe/classStaticBlock26: oracle diagnostics for illegal await expressions,
        // labels, and property names inside static blocks.
        var diagnostics = ParseDiagnostics(ClassStaticBlock26Source);

        Assert.Equal(
            [
                (3, 14, 1109, "Expression expected."),
                (9, 18, 1109, "Expression expected."),
                (13, 19, 1109, "Expression expected."),
                (17, 18, 1005, "':' expected."),
                (20, 14, 1109, "Expression expected."),
                (21, 15, 1003, "Identifier expected."),
                (21, 20, 1109, "Expression expected."),
                (25, 26, 1109, "Expression expected."),
                (25, 28, 1005, "';' expected."),
                (26, 27, 1109, "Expression expected."),
            ],
            diagnostics);
    }

    [Fact]
    public void RecoversStaticBlockAwaitLabelsAndArrowsWithoutEmptyStatements()
    {
        var source = SourceText.FromString(ClassStaticBlock26Source, "index.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        var classDeclaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        var blocks = classDeclaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
        Assert.Equal(7, blocks.Length);

        // `await:` is not a label: the compiler skips the stray ':' and leaves
        // `await`, `break`, `await` as the three statements in the block.
        var labelStatements = blocks[5].Body.Statements;
        Assert.Collection(
            labelStatements,
            static statement => Assert.Equal(SyntaxKind.AwaitKeyword, Assert.IsType<PrefixUnaryExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(statement).Expression).OperatorToken),
            static statement => Assert.Equal(0, Assert.IsType<BreakStatementSyntax>(statement).Label!.Span.Length),
            static statement => Assert.Equal(SyntaxKind.AwaitKeyword, Assert.IsType<PrefixUnaryExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(statement).Expression).OperatorToken));

        // Recovered `=>` tokens are skipped instead of synthesizing empty statements.
        var arrowStatements = blocks[6].Body.Statements;
        Assert.Collection(
            arrowStatements,
            static statement => Assert.IsType<FunctionDeclarationSyntax>(statement),
            static statement => Assert.IsType<VariableStatementSyntax>(statement),
            static statement => Assert.IsType<BlockSyntax>(statement),
            static statement => Assert.IsType<VariableStatementSyntax>(statement),
            static statement => Assert.IsType<BlockSyntax>(statement));
        Assert.DoesNotContain(
            arrowStatements,
            static statement => statement is ExpressionStatementSyntax { Expression: OmittedExpressionSyntax });
    }

    [Fact]
    public void RecoversConditionalJsxExpressionInsideJsxChildrenLikeOracle()
    {
        // probe/jsxAndTypeAssertion line 18: a missing ':' at the end of a JSX
        // conditional must not cascade into an extra TS1109/TS1005 at EOF.
        var diagnostics = ParseDiagnostics(
            "<foo>{<foo><foo>{/foo/.test(x) ? <foo><foo></foo> : <foo><foo></foo>}</foo>}</foo>\n",
            "index.tsx");

        Assert.Equal(
            [
                (1, 2, 17008, "JSX element 'foo' has no corresponding closing tag."),
                (1, 8, 17008, "JSX element 'foo' has no corresponding closing tag."),
                (1, 13, 17008, "JSX element 'foo' has no corresponding closing tag."),
                (1, 69, 1381, "Unexpected token. Did you mean `{'}'}` or `&rbrace;`?"),
                (1, 76, 1381, "Unexpected token. Did you mean `{'}'}` or `&rbrace;`?"),
                (2, 1, 1005, "':' expected."),
                (2, 1, 1005, "'</' expected."),
            ],
            diagnostics);
    }

    [Fact]
    public void MissingConditionalColonLeavesMissingFalseBranch()
    {
        var diagnostics = ParseDiagnostics("const x = flag ? 1;\n");

        Assert.Equal([(1, 19, 1005, "':' expected.")], diagnostics);
    }

    private static void AssertIsIdentifier(ExpressionSyntax? expression, string expected)
    {
        var identifier = Assert.IsType<IdentifierExpressionSyntax>(expression);
        Assert.Equal(expected, identifier.Value);
    }

    private static (int Line, int Column, int Code, string Message)[] ParseDiagnostics(string sourceText, string path = "index.ts")
    {
        var source = SourceText.FromString(sourceText, path);
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(source, diagnostics);
        diagnostics.SortAndDeduplicate();
        return diagnostics.Diagnostics
            .Select(diagnostic =>
            {
                var position = source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}
