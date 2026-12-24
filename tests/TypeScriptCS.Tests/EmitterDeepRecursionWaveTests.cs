using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitterDeepRecursionWaveTests
{
    private const int Depth = 1000;

    [Fact]
    public void EmitsDeepParenthesizedAndPrefixExpressionChains()
    {
        var parenthesized = "const x = " + new string('(', Depth) + "0" + new string(')', Depth) + ";\n";
        Assert.Equal("\"use strict\";\n" + parenthesized, Emit(parenthesized));

        var prefix = "const x = " + new string('!', Depth) + "value;\n";
        Assert.Equal("\"use strict\";\n" + prefix, Emit(prefix));
    }

    [Fact]
    public void EmitsDeepLeftAssociativeBinaryChains()
    {
        var expression = string.Join(" + ", Enumerable.Repeat("a", Depth));
        var source = "const x = " + expression + ";\n";
        Assert.Equal("\"use strict\";\n" + source, Emit(source));
    }

    [Fact]
    public void EmitsDeepPropertyAccessAndCallChains()
    {
        var propertyExpression = "a" + string.Concat(Enumerable.Repeat(".b", Depth));
        var propertySource = "const x = " + propertyExpression + ";\n";
        Assert.Equal("\"use strict\";\n" + propertySource, Emit(propertySource));

        var callExpression = "a" + string.Concat(Enumerable.Repeat("()", Depth));
        var callSource = "const x = " + callExpression + ";\n";
        Assert.Equal("\"use strict\";\n" + callSource, Emit(callSource));
    }

    private static string Emit(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "esnext")).Emit(file);
    }
}
