using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CliAud0065RegressionTests
{
    private const string OkJavaScriptSha256 = "B40DEDDE60828BF61D1FADBFC3BB7EA2E0421E9511D22F1B5FB44AE5BA07DBB3";
    private const string OkDeclarationSha256 = "C7E9E54E2EC45385B4D2FFBD699FED034CA8EAB0DDB6998497F78FB237E72F0A";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly OptionDescriptor[] BooleanOptionCases =
    [
        new("--noEmit", false, static (options, value) => options.NoEmit = value, static options => options.NoEmit),
        new("--declaration", false, static (options, value) => options.Declaration = value, static options => options.Declaration),
        new("--declarationMap", false, static (options, value) => options.DeclarationMap = value, static options => options.DeclarationMap),
        new("--emitDeclarationOnly", false, static (options, value) => options.EmitDeclarationOnly = value, static options => options.EmitDeclarationOnly),
        new("--sourceMap", false, static (options, value) => options.SourceMap = value, static options => options.SourceMap),
        new("--inlineSourceMap", false, static (options, value) => options.InlineSourceMap = value, static options => options.InlineSourceMap),
        new("--inlineSources", false, static (options, value) => options.InlineSources = value, static options => options.InlineSources),
        new("--removeComments", false, static (options, value) => options.RemoveComments = value, static options => options.RemoveComments),
        new("--noEmitOnError", false, static (options, value) => options.NoEmitOnError = value, static options => options.NoEmitOnError),
        new("--noCheck", false, static (options, value) => options.NoCheck = value, static options => options.NoCheck),
        new("--noResolve", false, static (options, value) => options.NoResolve = value, static options => options.NoResolve),
        new("--noEmitHelpers", false, static (options, value) => options.NoEmitHelpers = value, static options => options.NoEmitHelpers),
        new("--strict", true, static (options, value) => options.Strict = value, static options => options.Strict),
        new("--strictNullChecks", true, static (options, value) => options.StrictNullChecks = value, static options => options.StrictNullChecks),
        new("--strictPropertyInitialization", true, static (options, value) => options.StrictPropertyInitialization = value, static options => options.StrictPropertyInitialization),
        new("--noUncheckedIndexedAccess", true, static (options, value) => options.NoUncheckedIndexedAccess = value, static options => options.NoUncheckedIndexedAccess),
        new("--exactOptionalPropertyTypes", true, static (options, value) => options.ExactOptionalPropertyTypes = value, static options => options.ExactOptionalPropertyTypes),
        new("--composite", true, static (options, value) => options.Composite = value, static options => options.Composite),
        new("--skipLibCheck", false, static (options, value) => options.SkipLibCheck = value, static options => options.SkipLibCheck),
        new("--skipDefaultLibCheck", false, static (options, value) => options.SkipDefaultLibCheck = value, static options => options.SkipDefaultLibCheck),
        new("--allowJs", false, static (options, value) => options.AllowJs = value, static options => options.AllowJs),
        new("--resolveJsonModule", true, static (options, value) => options.ResolveJsonModule = value, static options => options.ResolveJsonModule),
        new("--isolatedModules", true, static (options, value) => options.IsolatedModules = value, static options => options.IsolatedModules),
        new("--verbatimModuleSyntax", true, static (options, value) => options.VerbatimModuleSyntax = value, static options => options.VerbatimModuleSyntax),
        new("--experimentalDecorators", true, static (options, value) => options.ExperimentalDecorators = value, static options => options.ExperimentalDecorators),
        new("--emitDecoratorMetadata", true, static (options, value) => options.EmitDecoratorMetadata = value, static options => options.EmitDecoratorMetadata),
        new("--useDefineForClassFields", true, static (options, value) => options.UseDefineForClassFields = value, static options => options.UseDefineForClassFields),
        new("--preserveConstEnums", true, static (options, value) => options.PreserveConstEnums = value, static options => options.PreserveConstEnums),
        new("--allowImportingTsExtensions", false, static (options, value) => options.AllowImportingTsExtensions = value, static options => options.AllowImportingTsExtensions),
        new("--rewriteRelativeImportExtensions", false, static (options, value) => options.RewriteRelativeImportExtensions = value, static options => options.RewriteRelativeImportExtensions),
        new("--noLib", false, static (options, value) => options.NoLib = value, static options => options.NoLib),
    ];

    [Fact]
    public void VersionAndHelpPreserveExplicitBooleanValues()
    {
        var omitted = Parse();
        AssertBooleanOption(omitted.Version, specified: false, value: null);
        AssertBooleanOption(omitted.Help, specified: false, value: null);
        AssertBooleanOption(omitted.IgnoreConfig, specified: false, value: null);

        AssertBooleanOption(Parse("--version").Version, specified: true, value: true);
        AssertBooleanOption(Parse("-v", "true").Version, specified: true, value: true);
        AssertBooleanOption(Parse("--version", "false").Version, specified: true, value: false);
        AssertBooleanOption(Parse("--version", "null").Version, specified: true, value: null);
        AssertBooleanOption(Parse("--help").Help, specified: true, value: true);
        AssertBooleanOption(Parse("-h", "true").Help, specified: true, value: true);
        AssertBooleanOption(Parse("--help", "false").Help, specified: true, value: false);
        AssertBooleanOption(Parse("?", "null").Help, specified: true, value: null);
        AssertBooleanOption(Parse("--ignoreConfig", "false").IgnoreConfig, specified: true, value: false);
        AssertBooleanOption(Parse("--ignoreConfig", "null").IgnoreConfig, specified: true, value: null);

        var falseVersion = Parse("--version", "false", "bad.ts");
        Assert.Equal("bad.ts", Assert.Single(falseVersion.Files));
        var nullHelp = Parse("--help", "null", "bad.ts");
        Assert.Equal("bad.ts", Assert.Single(nullHelp.Files));

        var repeatedFalse = Parse("--version", "true", "--version", "false");
        AssertBooleanOption(repeatedFalse.Version, specified: true, value: false);
        var repeatedTrue = Parse("--version", "false", "--version");
        AssertBooleanOption(repeatedTrue.Version, specified: true, value: true);

        var followedByOption = Parse("--version", "--ignoreConfig", "bad.ts");
        AssertBooleanOption(followedByOption.Version, specified: true, value: true);
        AssertBooleanOption(followedByOption.IgnoreConfig, specified: true, value: true);
        Assert.Equal("bad.ts", Assert.Single(followedByOption.Files));
    }

    [Fact]
    public void ApplyToMapsEverySupportedBooleanOptionForOmittedTrueFalseAndNull()
    {
        Assert.Equal(31, BooleanOptionCases.Length);
        foreach (var option in BooleanOptionCases)
        {
            var omittedTrue = new CompilerOptions();
            option.Set(omittedTrue, true);
            Parse().ApplyTo(omittedTrue);
            AssertBooleanValue(option, "omitted over true", true, option.Get(omittedTrue));

            var omittedFalse = new CompilerOptions();
            option.Set(omittedFalse, false);
            Parse().ApplyTo(omittedFalse);
            AssertBooleanValue(option, "omitted over false", false, option.Get(omittedFalse));

            var bareFlag = new CompilerOptions();
            option.Set(bareFlag, false);
            Parse(option.Flag).ApplyTo(bareFlag);
            AssertBooleanValue(option, "bare flag", true, option.Get(bareFlag));

            var explicitTrue = new CompilerOptions();
            option.Set(explicitTrue, false);
            Parse(option.Flag, "true").ApplyTo(explicitTrue);
            AssertBooleanValue(option, "explicit true", true, option.Get(explicitTrue));

            var explicitFalse = new CompilerOptions();
            option.Set(explicitFalse, true);
            Parse(option.Flag, "false").ApplyTo(explicitFalse);
            AssertBooleanValue(option, "explicit false", false, option.Get(explicitFalse));

            var explicitNull = new CompilerOptions();
            option.Set(explicitNull, true);
            Parse(option.Flag, "null").ApplyTo(explicitNull);
            AssertBooleanValue(option, "explicit null", option.IsTristate ? null : false, option.Get(explicitNull));
        }

        var withFalseFile = Parse("--strict", "false", "bad.ts");
        AssertBooleanOption(withFalseFile.Strict, specified: true, value: false);
        Assert.Equal("bad.ts", Assert.Single(withFalseFile.Files));
    }

    [Fact]
    public void EmptyDeclarationDirNormalizesToCurrentDirectory()
    {
        var options = Parse("--declarationDir", string.Empty);
        var compilerOptions = new CompilerOptions
        {
            DeclarationDir = Path.Combine(Path.GetTempPath(), "typescriptcs-inherited-declarations"),
        };

        options.ApplyTo(compilerOptions);

        Assert.Equal(Path.GetFullPath("."), compilerOptions.DeclarationDir);
    }

    [Theory]
    [InlineData("--version", "false")]
    [InlineData("--version", "null")]
    [InlineData("--help", "false")]
    [InlineData("--help", "null")]
    public async Task HelpOrVersionFalseOrNullDoesNotMaskDiagnostics(string flag, string value)
    {
        using var workspace = Workspace.Create();
        workspace.Write("bad.ts", "const x: number = \"no\";\n");

        var result = await RunCliAsync(
            workspace.Root,
            flag,
            value,
            "--ignoreConfig",
            "--noEmit",
            "bad.ts",
            "--pretty",
            "false");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("bad.ts(1,7): error TS2322: Type 'string' is not assignable to type 'number'.\n", result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public async Task HelpOrVersionTrueStillExitsBeforeCompilation()
    {
        using var workspace = Workspace.Create();
        workspace.Write("bad.ts", "const x: number = \"no\";\n");

        var version = await RunCliAsync(workspace.Root, "--version", "true");
        Assert.Equal(0, version.ExitCode);
        Assert.Equal($"Version {CompilerVersion.Version}\n", version.Stdout);
        Assert.Equal(string.Empty, version.Stderr);

        var help = await RunCliAsync(workspace.Root, "--help", "true");
        Assert.Equal(0, help.ExitCode);
        Assert.StartsWith("tscs compiler\n", help.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("TS2322", help.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, help.Stderr);
    }

    [Fact]
    public async Task ExplicitNullClearsNoEmitOverrideAndRestoresEmission()
    {
        using var workspace = Workspace.Create();
        workspace.Write(
            "tsconfig.json",
            "{\"compilerOptions\":{\"noEmit\":true,\"skipLibCheck\":true},\"files\":[\"ok.ts\"]}\n");
        workspace.Write("ok.ts", "export const x = 1;\n");

        var omitted = await RunCliAsync(workspace.Root, "-p", "tsconfig.json", "--pretty", "false");
        Assert.Equal(0, omitted.ExitCode);
        Assert.Equal(string.Empty, omitted.Stdout);
        Assert.Equal(string.Empty, omitted.Stderr);
        Assert.False(workspace.FileExists("ok.js"));

        var explicitNull = await RunCliAsync(
            workspace.Root,
            "-p",
            "tsconfig.json",
            "--noEmit",
            "null",
            "--pretty",
            "false");
        Assert.Equal(0, explicitNull.ExitCode);
        Assert.Equal(string.Empty, explicitNull.Stdout);
        Assert.Equal(string.Empty, explicitNull.Stderr);
        AssertFileSha256(workspace.PathOf("ok.js"), OkJavaScriptSha256);

        workspace.DeleteFile("ok.js");
        var explicitFalse = await RunCliAsync(
            workspace.Root,
            "-p",
            "tsconfig.json",
            "--noEmit",
            "false",
            "--pretty",
            "false");
        Assert.Equal(0, explicitFalse.ExitCode);
        AssertFileSha256(workspace.PathOf("ok.js"), OkJavaScriptSha256);
    }

    [Fact]
    public async Task ExplicitNullClearsStrictOverrideAndRestoresDiagnostic()
    {
        using var workspace = Workspace.Create();
        workspace.Write(
            "tsconfig.json",
            "{\"compilerOptions\":{\"strict\":false},\"files\":[\"badstrict.ts\"]}\n");
        workspace.Write("badstrict.ts", "function f(x) { return x; }\n");

        var omitted = await RunCliAsync(workspace.Root, "-p", "tsconfig.json", "--pretty", "false");
        Assert.Equal(0, omitted.ExitCode);
        Assert.Equal(string.Empty, omitted.Stdout);
        Assert.Equal(string.Empty, omitted.Stderr);

        var explicitNull = await RunCliAsync(
            workspace.Root,
            "-p",
            "tsconfig.json",
            "--strict",
            "null",
            "--pretty",
            "false");
        Assert.Equal(2, explicitNull.ExitCode);
        Assert.Equal(
            "badstrict.ts(1,12): error TS7006: Parameter 'x' implicitly has an 'any' type.\n",
            explicitNull.Stdout);
        Assert.Equal(string.Empty, explicitNull.Stderr);
        Assert.True(workspace.FileExists("badstrict.js"));

        workspace.DeleteFile("badstrict.js");
        var explicitFalse = await RunCliAsync(
            workspace.Root,
            "-p",
            "tsconfig.json",
            "--strict",
            "false",
            "--pretty",
            "false");
        Assert.Equal(0, explicitFalse.ExitCode);
        Assert.Equal(string.Empty, explicitFalse.Stdout);
    }

    [Fact]
    public async Task EmptyDeclarationDirEmitsCurrentDirectoryInConfigAndDirectModes()
    {
        using (var configWorkspace = Workspace.Create())
        {
            configWorkspace.Write(
                "tsconfig.json",
                "{\"compilerOptions\":{\"declaration\":true,\"declarationDir\":\"decls\",\"skipLibCheck\":true},\"files\":[\"ok.ts\"]}\n");
            configWorkspace.Write("ok.ts", "export const x = 1;\n");

            var result = await RunCliAsync(
                configWorkspace.Root,
                "-p",
                "tsconfig.json",
                "--declarationDir",
                string.Empty,
                "--pretty",
                "false");

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(string.Empty, result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
            Assert.False(Directory.Exists(configWorkspace.PathOf("decls")));
            AssertDeclarationOutputs(configWorkspace);
        }

        using (var directWorkspace = Workspace.Create())
        {
            directWorkspace.Write("ok.ts", "export const x = 1;\n");

            var result = await RunCliAsync(
                directWorkspace.Root,
                "--ignoreConfig",
                "--declaration",
                "--declarationDir",
                string.Empty,
                "--pretty",
                "false",
                "ok.ts");

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(string.Empty, result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
            AssertDeclarationOutputs(directWorkspace);
        }

        using (var controlWorkspace = Workspace.Create())
        {
            controlWorkspace.Write("ok.ts", "const x = 1;\n");

            var result = await RunCliAsync(
                controlWorkspace.Root,
                "--ignoreConfig",
                "--noEmit",
                "--pretty",
                "false",
                "--declarationDir",
                string.Empty,
                "ok.ts");

            Assert.Equal(2, result.ExitCode);
            Assert.Equal(
                "error TS5069: Option 'declarationDir' cannot be specified without specifying option 'declaration' or option 'composite'.\n",
                result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
        }
    }

    [Fact]
    public async Task ExplicitNullAlsoClearsRepresentativeNonNullableOptions()
    {
        using (var noCheck = Workspace.Create())
        {
            noCheck.Write(
                "tsconfig.json",
                "{\"compilerOptions\":{\"noCheck\":true,\"skipLibCheck\":true},\"files\":[\"bad.ts\"]}\n");
            noCheck.Write("bad.ts", "const x: number = \"no\";\n");

            var result = await RunCliAsync(
                noCheck.Root,
                "-p",
                "tsconfig.json",
                "--noCheck",
                "null",
                "--pretty",
                "false");

            Assert.Equal(2, result.ExitCode);
            Assert.Equal(
                "bad.ts(1,7): error TS2322: Type 'string' is not assignable to type 'number'.\n",
                result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
        }

        using (var declaration = Workspace.Create())
        {
            declaration.Write(
                "tsconfig.json",
                "{\"compilerOptions\":{\"declaration\":true,\"skipLibCheck\":true},\"files\":[\"ok.ts\"]}\n");
            declaration.Write("ok.ts", "export const x = 1;\n");

            var result = await RunCliAsync(
                declaration.Root,
                "-p",
                "tsconfig.json",
                "--declaration",
                "null",
                "--pretty",
                "false");

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(string.Empty, result.Stdout);
            Assert.False(declaration.FileExists("ok.d.ts"));
            AssertFileSha256(declaration.PathOf("ok.js"), OkJavaScriptSha256);
        }
    }

    private static global::CommandLineOptions Parse(params string[] args)
    {
        Assert.True(
            global::CommandLineOptions.TryParse(args, out var options, out var error),
            error ?? "CommandLineOptions.TryParse failed without an error message.");
        return options;
    }

    private static void AssertBooleanOption(global::BooleanOption option, bool specified, bool? value)
    {
        Assert.Equal(specified, option.IsSpecified);
        Assert.Equal(value, option.Value);
        Assert.Equal(specified && value == true, option.IsTrue);
    }

    private static void AssertBooleanValue(
        OptionDescriptor option,
        string scenario,
        bool? expected,
        bool? actual)
    {
        Assert.True(
            expected == actual,
            $"{option.Flag} ({scenario}): expected {expected?.ToString() ?? "null"}, got {actual?.ToString() ?? "null"}.");
    }

    private static void AssertDeclarationOutputs(Workspace workspace)
    {
        AssertFileSha256(workspace.PathOf("ok.js"), OkJavaScriptSha256);
        AssertFileSha256(workspace.PathOf("ok.d.ts"), OkDeclarationSha256);
        Assert.Equal("export declare const x = 1;\n", workspace.Read("ok.d.ts"));
    }

    private static void AssertFileSha256(string path, string expected)
    {
        Assert.True(File.Exists(path), $"Expected file '{path}' to exist.");
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
    }

    private static async Task<CliResult> RunCliAsync(string workingDirectory, params string[] arguments)
    {
        var cliAssembly = Path.Combine(AppContext.BaseDirectory, "tscs.dll");
        Assert.True(File.Exists(cliAssembly), $"Missing CLI test build '{cliAssembly}'.");
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrWhiteSpace(host))
        {
            host = "dotnet";
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = host,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(cliAssembly);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the CLI process.");
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillProcessTree(process);
                throw new TimeoutException($"CLI probe timed out: {string.Join(' ', arguments)}");
            }

            var stdout = (await stdoutTask).Replace("\r\n", "\n");
            var stderr = (await stderrTask).Replace("\r\n", "\n");
            return new CliResult(process.ExitCode, stdout, stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                KillProcessTree(process);
            }
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private sealed record OptionDescriptor(
        string Flag,
        bool IsTristate,
        Action<CompilerOptions, bool> Set,
        Func<CompilerOptions, bool?> Get);

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

    private sealed class Workspace : IDisposable
    {
        private Workspace(string root)
        {
            Root = root;
        }

        public string Root { get; }

        public static Workspace Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "typescriptcs-cli-aud0065", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return new Workspace(root);
        }

        public string PathOf(string relative) =>
            Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        public void Write(string relative, string content)
        {
            var path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, Utf8NoBom);
        }

        public bool FileExists(string relative) => File.Exists(PathOf(relative));

        public void DeleteFile(string relative) => File.Delete(PathOf(relative));

        public string Read(string relative) => File.ReadAllText(PathOf(relative), Utf8NoBom);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

