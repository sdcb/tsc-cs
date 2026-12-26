using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7LegacyDecoratorGlobalTypesTests
{
    private const string BaseGlobals = """
        interface Object { }
        interface Array<T> { }
        interface String { }
        interface Boolean { }
        interface Number { }
        interface Function { }
        interface RegExp { }
        interface IArguments { }
        """;

    private const string LegacyDecorators =
        "declare function dec(target: any, key: any, descriptor?: any): void;\n";

    [Fact]
    public void RequiresTypedPropertyDescriptorForLegacyMethodDecoratorsWithoutLib()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", BaseGlobals),
            ("b.ts", "declare function dec(t, k, d);\nclass C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DoesNotRequireTypedPropertyDescriptorForLegacyPropertyDecoratorsWithoutLib()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", BaseGlobals),
            ("b.ts", "declare function dec(t, k);\nclass C { @dec field = 1; }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MissingCoreGlobalsDoNotRequireTypedPropertyDescriptor()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["main.ts"]}""",
            ("main.ts", "declare function dec(t, k, d);\nclass C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostics = result.Diagnostics.ToArray();
            Assert.Equal(8, diagnostics.Length);
            Assert.All(diagnostics, static diagnostic => Assert.Equal(2318, diagnostic.Code));
            Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Message.Contains("TypedPropertyDescriptor"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MissingStrictOptionalGlobalsDoNotRequireTypedPropertyDescriptor()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":true,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", BaseGlobals),
            ("b.ts", "declare function dec(t, k, d);\nclass C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Equal(
                new[]
                {
                    "Cannot find global type 'CallableFunction'.",
                    "Cannot find global type 'NewableFunction'.",
                },
                result.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("if (true) { class C { @dec method() {} } }")]
    [InlineData("for (;;) { class C { @dec method() {} } }")]
    [InlineData("try { class C { @dec method() {} } } catch {}")]
    [InlineData("switch (1) { case 1: class C { @dec method() {} } }")]
    [InlineData("const f = () => { class C { @dec method() {} } };")]
    [InlineData("const f = function() { class C { @dec method() {} } };")]
    [InlineData("class Outer { method() { class C { @dec method() {} } } }")]
    public void RequiresTypedPropertyDescriptorForNestedLegacyMethodDecorators(string source)
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", "declare function dec(t, k, d);\n" + source + "\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("@dec get value() { return 1; }")]
    [InlineData("@dec set value(v: number) {}")]
    [InlineData("@dec accessor value = 1;")]
    public void RequiresTypedPropertyDescriptorForLegacyAccessorDecorators(string member)
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", "declare function dec(t, k, d);\nclass C { " + member + " }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true,"noCheck":true},"files":["globals.ts","main.ts"]}""", "")]
    [InlineData("""{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""", "// @ts-nocheck\n")]
    public void SkippedCheckingDoesNotRequireTypedPropertyDescriptor(string config, string prefix)
    {
        var directory = CreateProject(
            config,
            ("globals.ts", BaseGlobals),
            ("main.ts", prefix + "declare function dec(t, k, d);\nclass C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("export {};\ninterface TypedPropertyDescriptor<T> {}\nclass C { @dec method() {} }\n")]
    [InlineData("export {};\ntype TypedPropertyDescriptor<T> = {};\nclass C { @dec method() {} }\n")]
    [InlineData("export {};\nclass TypedPropertyDescriptor<T> {}\nclass C { @dec method() {} }\n")]
    [InlineData("function f() { type TypedPropertyDescriptor<T> = {}; class C { @dec method() {} } }\n")]
    [InlineData("{ interface TypedPropertyDescriptor<T> {} class C { @dec method() {} } }\n")]
    [InlineData("const f = () => { type TypedPropertyDescriptor<T> = {}; class C { @dec method() {} } };\n")]
    [InlineData("function f<TypedPropertyDescriptor>() { class C { @dec method() {} } }\n")]
    [InlineData("namespace N { interface TypedPropertyDescriptor<T> {} export class C { @dec method() {} } }\n")]
    public void LocalTypedPropertyDescriptorDeclarationsDoNotSatisfyGlobalLookup(string source)
    {
        var main = LegacyDecorators + source;
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", main));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImportedTypedPropertyDescriptorAliasDoesNotSatisfyGlobalLookup()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","other.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("other.ts", "export interface TypedPropertyDescriptor<T> {}\n"),
            ("main.ts", "export {};\nimport type { TypedPropertyDescriptor } from './other';\n" +
                LegacyDecorators + "class C { @dec method() {} }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("interface TypedPropertyDescriptor<T> {}\n")]
    [InlineData("export {};\ndeclare global { interface TypedPropertyDescriptor<T> {} }\n")]
    public void GlobalTypedPropertyDescriptorDeclarationsSatisfyLegacyDecoratorLookup(string source)
    {
        var main = source + LegacyDecorators + "class C { @dec method() {} }\n";
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", main));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("const X = class { static { class C { @dec get p() { return 1; } } } };\n")]
    [InlineData("const X = class { f = (() => { class C { @dec set p(v: number) {} } return C; })(); };\n")]
    [InlineData("const X = class { static m() { class C { @dec m() {} } } };\n")]
    public void RequiresTypedPropertyDescriptorForClassExpressionMemberBodies(string source)
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", LegacyDecorators + source));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("const X = class { static { class C { @dec p = 1; } } };\n")]
    [InlineData("const X = class { f = (() => { class C { @dec p = 1; } return C; })(); };\n")]
    public void ClassExpressionFieldOnlyMemberBodiesDoNotRequireTypedPropertyDescriptor(string source)
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", LegacyDecorators + source));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RequiresTypedPropertyDescriptorForNamespaceControlFlowDecorators()
    {
        var directory = CreateProject(
            """{"compilerOptions":{"target":"es2015","strict":false,"experimentalDecorators":true,"noLib":true,"noEmit":true},"files":["globals.ts","main.ts"]}""",
            ("globals.ts", BaseGlobals),
            ("main.ts", LegacyDecorators +
                "namespace N { if (1) { for (;;) { try { switch (1) { case 1: class C { @dec set p(v: number) {} } } } finally {} } } }\n"));
        try
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2318, diagnostic.Code);
            Assert.Equal("Cannot find global type 'TypedPropertyDescriptor'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateProject(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
        foreach (var (relativePath, content) in files)
        {
            File.WriteAllText(Path.Combine(directory, relativePath), content);
        }

        return directory;
    }
}
