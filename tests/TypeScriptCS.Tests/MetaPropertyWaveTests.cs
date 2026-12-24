using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class MetaPropertyWaveTests
{
    [Fact]
    public void ParsesAndPreservesImportMeta()
    {
        const string source = "const env = import.meta.env?.MODE;\n";
        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements)).DeclarationList.Declarations[0];
        var access = Assert.IsType<PropertyAccessExpressionSyntax>(declaration.Initializer);
        var optional = Assert.IsType<PropertyAccessExpressionSyntax>(access.Expression);
        var meta = Assert.IsType<MetaPropertySyntax>(optional.Expression);
        Assert.Equal("import.meta", source[meta.Span.Start..meta.Span.End]);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "esnext")).Emit(file);
        Assert.Equal("\"use strict\";\n" + source, output);
    }

    [Fact]
    public void KeepsDynamicImportAsCallExpression()
    {
        var (file, diagnostics) = Parse("const loaded = import('./lazy.js');\n");

        Assert.Empty(diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements)).DeclarationList.Declarations[0];
        var call = Assert.IsType<CallExpressionSyntax>(declaration.Initializer);
        var callee = Assert.IsType<IdentifierExpressionSyntax>(call.Expression);
        Assert.Equal("import", callee.Value);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void KeepsNewTargetAsMetaProperty()
    {
        var (file, diagnostics) = Parse("function C() { return new.target; }\n");

        Assert.Empty(diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(file.Statements));
        var returnStatement = Assert.IsType<ReturnStatementSyntax>(Assert.Single(function.Body!.Statements));
        Assert.IsType<MetaPropertySyntax>(returnStatement.Expression);
    }

    private static (SourceFileSyntax File, IReadOnlyList<Diagnostic> Diagnostics) Parse(string source)
    {
        var bag = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), bag);
        return (file, bag.Diagnostics);
    }
}
