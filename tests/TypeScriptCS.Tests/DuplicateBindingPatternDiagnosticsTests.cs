using TypeScriptCS.Compilation;

namespace TypeScriptCS.Tests;

public sealed class DuplicateBindingPatternDiagnosticsTests
{
    [Fact]
    public void ReportsPairedTs2300ForDuplicateNestedParameterBindings()
    {
        var path = Path.Combine(Path.GetTempPath(), "typescriptcs-duplicate-bindings.ts");
        try
        {
            File.WriteAllText(
                path,
                "function h([a, [b], [[c]], {x = 10, y: [a, b, c], z: {a1, b1}}]) { }\n");
            var compilation = Compiler.CompileFile(path);
            var duplicates = compilation.Diagnostics.Diagnostics.Where(static diagnostic => diagnostic.Code == 2300).ToArray();

            Assert.Equal(6, duplicates.Length);
            Assert.Equal(2, duplicates.Count(static diagnostic => diagnostic.Message.Contains("'a'")));
            Assert.Equal(2, duplicates.Count(static diagnostic => diagnostic.Message.Contains("'b'")));
            Assert.Equal(2, duplicates.Count(static diagnostic => diagnostic.Message.Contains("'c'")));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
