using TypeScriptCS;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using System.Diagnostics;

const string SupportedRootExtensions = "'.ts', '.tsx', '.d.ts', '.cts', '.d.cts', '.mts', '.d.mts'";

if (!TryExpandResponseFiles(args, out var expandedArgs, out var responseFileError))
{
    Console.WriteLine(responseFileError);
    return CompilerExitCodes.UsageOrConfigurationError;
}

if (!CommandLineOptions.TryParse(expandedArgs.ToArray(), out var commandLine, out var parseError))
{
    Console.WriteLine(parseError);
    return CompilerExitCodes.UsageOrConfigurationError;
}

if (commandLine.Project is not null && commandLine.Files.Count > 0)
{
    Console.WriteLine("error TS5042: Option 'project' cannot be mixed with source files on a command line.");
    return CompilerExitCodes.UsageOrConfigurationError;
}

if (commandLine.Composite == true)
{
    Console.WriteLine(
        "error TS6230: Option 'composite' can only be specified in 'tsconfig.json' file or set to 'false' or 'null' on command line.");
    return CompilerExitCodes.UsageOrConfigurationError;
}

if (commandLine.Version)
{
    Console.WriteLine($"Version {CompilerVersion.Version}");
    return 0;
}

if (commandLine.Help)
{
    PrintHelp();
    return 0;
}

if (commandLine.Project is null &&
    commandLine.Files.Count > 0 &&
    commandLine.IgnoreConfig != true &&
    FindConfigFile(Environment.CurrentDirectory) is not null)
{
    Console.WriteLine(
        "error TS5112: tsconfig.json is present but will not be loaded if files are specified on commandline. Use '--ignoreConfig' to skip this error.");
    return CompilerExitCodes.UsageOrConfigurationError;
}

var cliStarted = Stopwatch.GetTimestamp();
CompilerProject project;
var commandLineApplied = false;
var projectLoadStarted = Stopwatch.GetTimestamp();
try
{
    if (commandLine.Project is not null)
    {
        var projectArgument = commandLine.Project.Length == 0 ? "." : commandLine.Project;
        var fullProjectPath = Path.GetFullPath(projectArgument);
        if (!File.Exists(fullProjectPath) && !Directory.Exists(fullProjectPath))
        {
            Console.WriteLine(
                $"error TS5058: The specified path does not exist: '{fullProjectPath.Replace('\\', '/')}'.");
            return CompilerExitCodes.UsageOrConfigurationError;
        }

        if (Directory.Exists(fullProjectPath) &&
            !File.Exists(Path.Combine(fullProjectPath, "tsconfig.json")))
        {
            Console.WriteLine(
                $"error TS5081: Cannot find a tsconfig.json file at the current directory: {Path.Combine(fullProjectPath, "tsconfig.json").Replace('\\', '/')}.");
            return CompilerExitCodes.UsageOrConfigurationError;
        }

        project = ProjectLoader.Load(fullProjectPath, commandLine.ApplyTo);
        commandLineApplied = true;
    }
    else if (commandLine.Files.Count > 0)
    {
        var files = new List<string>();
        var diagnostics = new List<Diagnostic>();
        foreach (var requestedFile in commandLine.Files)
        {
            var displayPath = requestedFile.Replace('\\', '/');
            var extension = Path.GetExtension(requestedFile).ToLowerInvariant();
            if (extension.Length == 0)
            {
                string? resolved = null;
                foreach (var candidateExtension in GetProbedRootExtensions(commandLine.AllowJs == true))
                {
                    var candidate = Path.GetFullPath(requestedFile + candidateExtension);
                    if (File.Exists(candidate))
                    {
                        resolved = candidate;
                        break;
                    }
                }

                if (resolved is not null)
                {
                    files.Add(resolved);
                    continue;
                }

                diagnostics.Add(CreateRootFileDiagnostic(
                    6231,
                    DiagnosticMessages.Format(6231, displayPath, SupportedRootExtensions)));
                continue;
            }

            if (IsJavaScriptRootExtension(extension))
            {
                if (commandLine.AllowJs != true)
                {
                    diagnostics.Add(CreateRootFileDiagnostic(
                        6504,
                        DiagnosticMessages.Format(6504, displayPath)));
                    continue;
                }
            }
            else if (!IsSupportedRootExtension(extension))
            {
                diagnostics.Add(CreateRootFileDiagnostic(
                    6054,
                    DiagnosticMessages.Format(6054, displayPath, SupportedRootExtensions)));
                continue;
            }

            var fullPath = Path.GetFullPath(requestedFile);
            if (File.Exists(fullPath))
            {
                files.Add(fullPath);
                continue;
            }

            diagnostics.Add(CreateRootFileDiagnostic(
                6053,
                $"File '{displayPath}' not found."));
        }

        var pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var orderedFiles = files
            .Distinct(pathComparer)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var normalizedDiagnostics = diagnostics
            .GroupBy(static diagnostic => (
                diagnostic.FilePath,
                diagnostic.Span.Start,
                diagnostic.Span.Length,
                diagnostic.Code,
                diagnostic.Severity,
                diagnostic.Message))
            .Select(static group => group.First())
            .OrderBy(static diagnostic => diagnostic.Code)
            .ThenBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .ToList();
        project = new CompilerProject
        {
            ConfigPath = string.Empty,
            Directory = Environment.CurrentDirectory,
            SourceFiles = orderedFiles,
            FileInclusionReasons = orderedFiles.ToDictionary(
                static file => file,
                static _ => "Root file specified for compilation",
                StringComparer.OrdinalIgnoreCase),
            Options = new CompilerOptions(),
            ConfigDiagnostics = normalizedDiagnostics,
        };
    }
    else
    {
        var configPath = FindConfigFile(Environment.CurrentDirectory) ??
            Path.Combine(Environment.CurrentDirectory, "tsconfig.json");
        if (!File.Exists(configPath))
        {
            Console.WriteLine(
                $"error TS5081: Cannot find a tsconfig.json file at the current directory: {configPath.Replace('\\', '/')}.");
            return CompilerExitCodes.UsageOrConfigurationError;
        }

        project = ProjectLoader.Load(configPath, commandLine.ApplyTo);
        commandLineApplied = true;
    }
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(exception.Message);
    return CompilerExitCodes.UsageOrConfigurationError;
}
var projectLoadElapsed = Stopwatch.GetElapsedTime(projectLoadStarted);

if (!commandLineApplied)
{
    commandLine.ApplyTo(project.Options);
}
CompilationResult result;
CompilationPhaseTimings phaseTimings;
try
{
    var compilation = LargeStackExecution.Run(() =>
    {
        var compiled = Compiler.CompileProject(project, emit: true, out var timings);
        return (Result: compiled, Timings: timings);
    });
    result = compilation.Result;
    phaseTimings = compilation.Timings;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(exception.Message);
    return CompilerExitCodes.UsageOrConfigurationError;
}

foreach (var diagnostic in result.Diagnostics.OrderBy(static item => item.FilePath, StringComparer.Ordinal).ThenBy(static item => item.Span.Start))
{
    WriteDiagnostic(diagnostic, Environment.CurrentDirectory);
}

if (commandLine.PhaseTimings)
{
    var cliElapsed = Stopwatch.GetElapsedTime(cliStarted);
    Console.Error.WriteLine(
        $"phases load={projectLoadElapsed.TotalMilliseconds:F3}ms {phaseTimings.Format()} cli={cliElapsed.TotalMilliseconds:F3}ms");
}

if (commandLine.WorkMetrics)
{
    Console.Error.WriteLine(CompilationWorkMetrics.FromResult(result).Format());
}

return CompilerExitCodes.FromResult(result, project.Options);

static void WriteDiagnostic(Diagnostic diagnostic, string projectDirectory)
{
    var severity = diagnostic.Severity switch
    {
        DiagnosticSeverity.Error => "error",
        DiagnosticSeverity.Warning => "warning",
        _ => "message",
    };
    if (string.IsNullOrEmpty(diagnostic.FilePath))
    {
        Console.WriteLine($"{severity} TS{diagnostic.Code}: {diagnostic.Message}");
        return;
    }

    var source = TypeScriptCS.Text.SourceText.FromFile(diagnostic.FilePath);
    var position = source.GetLinePosition(diagnostic.Span.Start);
    var displayPath = Path.GetRelativePath(projectDirectory, diagnostic.FilePath).Replace('\\', '/');
    Console.WriteLine($"{displayPath}({position.Line + 1},{position.Character + 1}): {severity} TS{diagnostic.Code}: {diagnostic.Message}");
}

static void PrintHelp()
{
    Console.WriteLine("tscs compiler");
    Console.WriteLine();
    Console.WriteLine("Usage: tscs [options] [files...]");
    Console.WriteLine("  -p, --project <path>  Compile a tsconfig.json project.");
    Console.WriteLine("  --noEmit              Type-check without writing output.");
    Console.WriteLine("  --declaration         Emit declaration files.");
    Console.WriteLine("  --declarationMap      Emit declaration source maps.");
    Console.WriteLine("  --emitDeclarationOnly Emit declaration files only.");
    Console.WriteLine("  --sourceMap           Emit .js.map source maps.");
    Console.WriteLine("  --inlineSources       Include source text in source maps.");
    Console.WriteLine("  --jsx <mode>          JSX mode: preserve, react, react-jsx, react-jsxdev, react-native.");
    Console.WriteLine("  --jsxFactory <name>   Classic JSX factory function.");
    Console.WriteLine("  --jsxFragmentFactory <name> Classic JSX fragment expression.");
    Console.WriteLine("  --jsxImportSource <name> Automatic JSX runtime package.");
    Console.WriteLine("  --outDir <path>       Redirect output files to a directory.");
    Console.WriteLine("  --declarationDir <path> Redirect declaration files to a directory.");
    Console.WriteLine("  --rootDir <path>      Set the common source directory.");
    Console.WriteLine("  --noEmitOnError       Skip emit when any diagnostic is an error.");
    Console.WriteLine("  --noEmitHelpers       Do not emit runtime helper functions.");
    Console.WriteLine("  --moduleResolution <kind> Module resolution strategy (node16, nodenext, bundler).");
    Console.WriteLine("  --resolveJsonModule   Allow importing JSON modules.");
    Console.WriteLine("  --rewriteRelativeImportExtensions Rewrite relative .ts imports in emitted JS.");
    Console.WriteLine("  --skipLibCheck        Skip type checking of declaration files.");
    Console.WriteLine("  --experimentalDecorators Emit legacy decorators.");
    Console.WriteLine("  --useDefineForClassFields Use define semantics for class fields.");
    Console.WriteLine("  --pretty <boolean>    Accepted for tsc compatibility.");
    Console.WriteLine("  --workMetrics         Print deterministic module/symbol/work counts to stderr.");
    Console.WriteLine("  -v, --version         Print the compiler version.");
}

static string? FindConfigFile(string startDirectory)
{
    var directory = new DirectoryInfo(startDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, "tsconfig.json");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        directory = directory.Parent;
    }

    return null;
}

static Diagnostic CreateRootFileDiagnostic(int code, string message) =>
    new(
        string.Empty,
        default,
        DiagnosticSeverity.Error,
        code,
        message +
        "\n  The file is in the program because:" +
        "\n    Root file specified for compilation");

static bool IsJavaScriptRootExtension(string extension) =>
    extension is ".js" or ".jsx" or ".mjs" or ".cjs";

static bool IsSupportedRootExtension(string extension) =>
    extension is ".ts" or ".tsx" or ".cts" or ".mts" or ".json";

static string[] GetProbedRootExtensions(bool allowJs) =>
    allowJs
        ? [".ts", ".tsx", ".d.ts", ".cts", ".d.cts", ".mts", ".d.mts", ".js", ".jsx", ".mjs", ".cjs"]
        : [".ts", ".tsx", ".d.ts", ".cts", ".d.cts", ".mts", ".d.mts"];

static bool TryExpandResponseFiles(
    string[] args,
    out List<string> expanded,
    out string? error)
{
    var expandedList = new List<string>();
    string? failure = null;
    var activeFiles = new HashSet<string>(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    void Expand(IReadOnlyList<string> input)
    {
        foreach (var argument in input)
        {
            if (argument.Length > 0 && argument[0] == '@')
            {
                var specifier = argument[1..];
                var fullPath = Path.GetFullPath(
                    Path.IsPathRooted(specifier)
                        ? specifier
                        : Path.Combine(Environment.CurrentDirectory, specifier));
                if (!activeFiles.Add(fullPath))
                {
                    continue;
                }

                try
                {
                    if (!File.Exists(fullPath))
                    {
                        failure ??= $"error TS5083: {DiagnosticMessages.Format(5083, fullPath.Replace('\\', '/'))}";
                        continue;
                    }

                    var text = File.ReadAllText(fullPath);
                    var fileArguments = new List<string>();
                    var position = 0;
                    while (position < text.Length)
                    {
                        while (position < text.Length && text[position] <= ' ')
                        {
                            position++;
                        }

                        if (position >= text.Length)
                        {
                            break;
                        }

                        if (text[position] == '"')
                        {
                            position++;
                            var start = position;
                            while (position < text.Length && text[position] != '"')
                            {
                                position++;
                            }

                            if (position >= text.Length)
                            {
                                failure ??= $"error TS6045: {DiagnosticMessages.Format(6045, fullPath.Replace('\\', '/'))}";
                                break;
                            }

                            fileArguments.Add(text[start..position]);
                            position++;
                            continue;
                        }

                        var tokenStart = position;
                        while (position < text.Length && text[position] > ' ')
                        {
                            position++;
                        }

                        fileArguments.Add(text[tokenStart..position]);
                    }

                    Expand(fileArguments);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failure ??= $"error TS5083: {DiagnosticMessages.Format(5083, fullPath.Replace('\\', '/'))}";
                }
                finally
                {
                    activeFiles.Remove(fullPath);
                }

                continue;
            }

            expandedList.Add(argument);
        }
    }

    Expand(args);
    expanded = expandedList;
    error = failure;
    return failure is null;
}

internal sealed class CommandLineOptions
{
    public bool Version { get; private set; }
    public bool Help { get; private set; }
    public string? Project { get; private set; }
    public List<string> Files { get; } = [];
    public bool? NoEmit { get; private set; }
    public bool? Declaration { get; private set; }
    public bool? DeclarationMap { get; private set; }
    public bool? EmitDeclarationOnly { get; private set; }
    public bool? SourceMap { get; private set; }
    public bool? InlineSourceMap { get; private set; }
    public bool? InlineSources { get; private set; }
    public bool? RemoveComments { get; private set; }
    public string? NewLine { get; private set; }
    public bool? NoEmitOnError { get; private set; }
    public bool? NoCheck { get; private set; }
    public bool? NoResolve { get; private set; }
    public bool PhaseTimings { get; private set; }
    public bool WorkMetrics { get; private set; }

    public bool? NoEmitHelpers { get; private set; }
    public bool? AllowImportingTsExtensions { get; private set; }
    public bool? RewriteRelativeImportExtensions { get; private set; }
    public bool? Strict { get; private set; }
    public string? ModuleResolution { get; private set; }
    public bool? Composite { get; private set; }
    public bool? IgnoreConfig { get; private set; }
    public bool? SkipLibCheck { get; private set; }
    public bool? SkipDefaultLibCheck { get; private set; }
    public bool? AllowJs { get; private set; }
    public bool? ResolveJsonModule { get; private set; }
    public bool? IsolatedModules { get; private set; }
    public bool? VerbatimModuleSyntax { get; private set; }
    public bool? ExperimentalDecorators { get; private set; }
    public bool? EmitDecoratorMetadata { get; private set; }
    public bool? UseDefineForClassFields { get; private set; }
    public bool? PreserveConstEnums { get; private set; }
    public bool? NoLib { get; private set; }
    public bool? StrictNullChecks { get; private set; }
    public bool? StrictPropertyInitialization { get; private set; }
    public bool? NoUncheckedIndexedAccess { get; private set; }
    public bool? ExactOptionalPropertyTypes { get; private set; }
    public string? OutDir { get; private set; }
    public string? DeclarationDir { get; private set; }
    public string? RootDir { get; private set; }
    public string? Target { get; private set; }
    public string? Module { get; private set; }
    public string? Jsx { get; private set; }
    public string? JsxFactory { get; private set; }
    public string? JsxFragmentFactory { get; private set; }
    public string? JsxImportSource { get; private set; }
    public IReadOnlyList<string>? Lib { get; private set; }

    public static bool TryParse(string[] args, out CommandLineOptions options, out string? error)
    {
        options = new CommandLineOptions();
        error = null;
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            switch (argument)
            {
                case "--version":
                case "-v":
                    options.Version = true;
                    break;
                case "--help":
                case "-h":
                case "?":
                    options.Help = true;
                    break;
                case "-p":
                case "--project":
                    if (!TryTakeValue(args, ref i, argument, out var project, out error))
                    {
                        return false;
                    }

                    options.Project = project;
                    break;
                case "--noEmit":
                    options.NoEmit = ReadBooleanValue(args, ref i);
                    break;
                case "--declaration":
                    options.Declaration = ReadBooleanValue(args, ref i);
                    break;
                case "--declarationMap":
                    options.DeclarationMap = ReadBooleanValue(args, ref i);
                    break;
                case "--emitDeclarationOnly":
                    options.EmitDeclarationOnly = ReadBooleanValue(args, ref i);
                    break;
                case "--sourceMap":
                    options.SourceMap = ReadBooleanValue(args, ref i);
                    break;
                case "--inlineSourceMap":
                    options.InlineSourceMap = ReadBooleanValue(args, ref i);
                    break;
                case "--inlineSources":
                    options.InlineSources = ReadBooleanValue(args, ref i);
                    break;
                case "--removeComments":
                    options.RemoveComments = ReadBooleanValue(args, ref i);
                    break;
                case "--newLine":
                    if (!TryTakeValue(args, ref i, argument, out var newLine, out error))
                    {
                        return false;
                    }

                    newLine = newLine.ToLowerInvariant();
                    if (CompilerOptionSchema.TryGetEnumValueError("newLine", newLine, out var newLineError))
                    {
                        error = "error TS6046: " + newLineError;
                        return false;
                    }

                    options.NewLine = newLine;
                    break;
                case "--noEmitOnError":
                    options.NoEmitOnError = ReadBooleanValue(args, ref i);
                    break;
                case "--noCheck":
                    options.NoCheck = ReadBooleanValue(args, ref i);
                    break;
                case "--noResolve":
                    options.NoResolve = ReadBooleanValue(args, ref i);
                    break;
                case "--phaseTimings":
                    options.PhaseTimings = true;
                    break;
                case "--workMetrics":
                    options.WorkMetrics = true;
                    break;
                case "--noEmitHelpers":
                    options.NoEmitHelpers = ReadBooleanValue(args, ref i);
                    break;
                case "--strict":
                    options.Strict = ReadBooleanValue(args, ref i);
                    break;
                case "--strictNullChecks":
                    options.StrictNullChecks = ReadBooleanValue(args, ref i);
                    break;
                case "--strictPropertyInitialization":
                    options.StrictPropertyInitialization = ReadBooleanValue(args, ref i);
                    break;
                case "--noUncheckedIndexedAccess":
                    options.NoUncheckedIndexedAccess = ReadBooleanValue(args, ref i);
                    break;
                case "--exactOptionalPropertyTypes":
                    options.ExactOptionalPropertyTypes = ReadBooleanValue(args, ref i);
                    break;
                case "--composite":
                    options.Composite = ReadBooleanValue(args, ref i);
                    break;
                case "--ignoreConfig":
                    options.IgnoreConfig = ReadBooleanValue(args, ref i);
                    break;
                case "--skipLibCheck":
                    options.SkipLibCheck = ReadBooleanValue(args, ref i);
                    break;
                case "--skipDefaultLibCheck":
                    options.SkipDefaultLibCheck = ReadBooleanValue(args, ref i);
                    break;
                case "--allowJs":
                    options.AllowJs = ReadBooleanValue(args, ref i);
                    break;
                case "--resolveJsonModule":
                    options.ResolveJsonModule = ReadBooleanValue(args, ref i);
                    break;
                case "--isolatedModules":
                    options.IsolatedModules = ReadBooleanValue(args, ref i);
                    break;
                case "--verbatimModuleSyntax":
                    options.VerbatimModuleSyntax = ReadBooleanValue(args, ref i);
                    break;
                case "--experimentalDecorators":
                    options.ExperimentalDecorators = ReadBooleanValue(args, ref i);
                    break;
                case "--emitDecoratorMetadata":
                    options.EmitDecoratorMetadata = ReadBooleanValue(args, ref i);
                    break;
                case "--useDefineForClassFields":
                    options.UseDefineForClassFields = ReadBooleanValue(args, ref i);
                    break;
                case "--preserveConstEnums":
                    options.PreserveConstEnums = ReadBooleanValue(args, ref i);
                    break;
                case "--allowImportingTsExtensions":
                    options.AllowImportingTsExtensions = ReadBooleanValue(args, ref i);
                    break;
                case "--rewriteRelativeImportExtensions":
                    options.RewriteRelativeImportExtensions = ReadBooleanValue(args, ref i);
                    break;
                case "--noLib":
                    options.NoLib = ReadBooleanValue(args, ref i);
                    break;
                case "--outDir":
                    if (!TryTakeValue(args, ref i, argument, out var outDir, out error))
                    {
                        return false;
                    }

                    options.OutDir = outDir;
                    break;
                case "--declarationDir":
                    if (!TryTakeValue(args, ref i, argument, out var declarationDir, out error))
                    {
                        return false;
                    }

                    options.DeclarationDir = declarationDir;
                    break;
                case "--rootDir":
                    if (!TryTakeValue(args, ref i, argument, out var rootDir, out error))
                    {
                        return false;
                    }

                    options.RootDir = rootDir;
                    break;
                case "--jsx":
                    if (!TryTakeValue(args, ref i, argument, out var jsx, out error))
                    {
                        return false;
                    }

                    jsx = jsx.ToLowerInvariant();
                    if (CompilerOptionSchema.TryGetEnumValueError("jsx", jsx, out var jsxError))
                    {
                        error = "error TS6046: " + jsxError;
                        return false;
                    }

                    options.Jsx = jsx;
                    break;
                case "--jsxFactory":
                    if (!TryTakeValue(args, ref i, argument, out var jsxFactory, out error))
                    {
                        return false;
                    }

                    options.JsxFactory = jsxFactory;
                    break;
                case "--jsxFragmentFactory":
                    if (!TryTakeValue(args, ref i, argument, out var jsxFragmentFactory, out error))
                    {
                        return false;
                    }

                    options.JsxFragmentFactory = jsxFragmentFactory;
                    break;
                case "--jsxImportSource":
                    if (!TryTakeValue(args, ref i, argument, out var jsxImportSource, out error))
                    {
                        return false;
                    }

                    options.JsxImportSource = jsxImportSource;
                    break;
                case "--pretty":
                    _ = ReadBooleanValue(args, ref i);
                    break;
                case "--checkers":
                    if (!TryTakeValue(args, ref i, argument, out _, out error))
                    {
                        return false;
                    }

                    break;
                case "--lib":
                    if (!TryTakeValue(args, ref i, argument, out var lib, out error))
                    {
                        return false;
                    }

                    var libraries = lib.Split(
                        ',',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    foreach (var library in libraries)
                    {
                        if (CompilerOptionSchema.TryGetLibValueError(library, out var libError))
                        {
                            error = "error TS6046: " + libError;
                            return false;
                        }
                    }

                    options.Lib = libraries;
                    break;
                case "--target":
                    if (!TryTakeValue(args, ref i, argument, out var target, out error))
                    {
                        return false;
                    }

                    target = target.ToLowerInvariant();
                    if (CompilerOptionSchema.TryGetEnumValueError("target", target, out var targetError))
                    {
                        error = "error TS6046: " + targetError;
                        return false;
                    }

                    options.Target = target;
                    break;
                case "--module":
                    if (!TryTakeValue(args, ref i, argument, out var module, out error))
                    {
                        return false;
                    }

                    module = module.ToLowerInvariant();
                    if (CompilerOptionSchema.TryGetEnumValueError("module", module, out var moduleError))
                    {
                        error = "error TS6046: " + moduleError;
                        return false;
                    }

                    options.Module = module;
                    break;
                case "--moduleResolution":
                    if (!TryTakeValue(args, ref i, argument, out var moduleResolution, out error))
                    {
                        return false;
                    }

                    moduleResolution = moduleResolution.ToLowerInvariant();
                    if (CompilerOptionSchema.TryGetEnumValueError("moduleResolution", moduleResolution, out var resolutionError))
                    {
                        error = "error TS6046: " + resolutionError;
                        return false;
                    }

                    options.ModuleResolution = moduleResolution;
                    break;
                default:
                    if (argument.StartsWith('-', StringComparison.Ordinal))
                    {
                        error = $"error TS5023: Unknown compiler option '{argument}'.";
                        return false;
                    }

                    options.Files.Add(argument);
                    break;
            }
        }

        return true;
    }

    private static bool? ReadBooleanValue(string[] args, ref int index)
    {
        if (index + 1 < args.Length)
        {
            if (args[index + 1] == "false")
            {
                index++;
                return false;
            }

            if (args[index + 1] == "true")
            {
                index++;
                return true;
            }

            if (args[index + 1] == "null")
            {
                index++;
                return null;
            }
        }

        return true;
    }


    public void ApplyTo(CompilerOptions compilerOptions)
    {
        if (NoEmit is not null)
        {
            compilerOptions.NoEmit = NoEmit.Value;
        }

        if (Declaration is not null)
        {
            compilerOptions.Declaration = Declaration.Value;
        }

        if (DeclarationMap is not null)
        {
            compilerOptions.DeclarationMap = DeclarationMap.Value;
        }

        if (EmitDeclarationOnly is not null)
        {
            compilerOptions.EmitDeclarationOnly = EmitDeclarationOnly.Value;
        }

        if (SourceMap is not null)
        {
            compilerOptions.SourceMap = SourceMap.Value;
        }

        if (InlineSourceMap is not null)
        {
            compilerOptions.InlineSourceMap = InlineSourceMap.Value;
        }

        if (InlineSources is not null)
        {
            compilerOptions.InlineSources = InlineSources.Value;
        }

        if (RemoveComments is not null)
        {
            compilerOptions.RemoveComments = RemoveComments.Value;
        }

        if (NewLine is not null)
        {
            compilerOptions.NewLine = NewLine;
        }

        if (NoEmitOnError is not null)
        {
            compilerOptions.NoEmitOnError = NoEmitOnError.Value;
        }

        if (NoCheck is not null)
        {
            compilerOptions.NoCheck = NoCheck.Value;
        }

        if (NoResolve is not null)
        {
            compilerOptions.NoResolve = NoResolve.Value;
        }

        if (NoEmitHelpers is not null)
        {
            compilerOptions.NoEmitHelpers = NoEmitHelpers.Value;
        }

        if (AllowImportingTsExtensions is not null)
        {
            compilerOptions.AllowImportingTsExtensions = AllowImportingTsExtensions.Value;
        }

        if (RewriteRelativeImportExtensions is not null)
        {
            compilerOptions.RewriteRelativeImportExtensions = RewriteRelativeImportExtensions.Value;
        }

        if (Strict is not null)
        {
            compilerOptions.Strict = Strict.Value;
        }

        if (StrictNullChecks is not null)
        {
            compilerOptions.StrictNullChecks = StrictNullChecks.Value;
        }

        if (StrictPropertyInitialization is not null)
        {
            compilerOptions.StrictPropertyInitialization = StrictPropertyInitialization.Value;
        }

        if (NoUncheckedIndexedAccess is not null)
        {
            compilerOptions.NoUncheckedIndexedAccess = NoUncheckedIndexedAccess.Value;
        }

        if (ExactOptionalPropertyTypes is not null)
        {
            compilerOptions.ExactOptionalPropertyTypes = ExactOptionalPropertyTypes.Value;
        }

        if (Composite is not null)
        {
            compilerOptions.Composite = Composite.Value;
        }

        if (SkipLibCheck is not null)
        {
            compilerOptions.SkipLibCheck = SkipLibCheck.Value;
        }

        if (SkipDefaultLibCheck is not null)
        {
            compilerOptions.SkipDefaultLibCheck = SkipDefaultLibCheck.Value;
        }

        if (AllowJs is not null)
        {
            compilerOptions.AllowJs = AllowJs.Value;
        }

        if (ResolveJsonModule is not null)
        {
            compilerOptions.ResolveJsonModule = ResolveJsonModule.Value;
        }

        if (IsolatedModules is not null)
        {
            compilerOptions.IsolatedModules = IsolatedModules.Value;
        }

        if (VerbatimModuleSyntax is not null)
        {
            compilerOptions.VerbatimModuleSyntax = VerbatimModuleSyntax.Value;
        }

        if (ExperimentalDecorators is not null)
        {
            compilerOptions.ExperimentalDecorators = ExperimentalDecorators.Value;
        }

        if (EmitDecoratorMetadata is not null)
        {
            compilerOptions.EmitDecoratorMetadata = EmitDecoratorMetadata.Value;
        }

        if (UseDefineForClassFields is not null)
        {
            compilerOptions.UseDefineForClassFields = UseDefineForClassFields.Value;
        }

        if (PreserveConstEnums is not null)
        {
            compilerOptions.PreserveConstEnums = PreserveConstEnums.Value;
        }

        if (NoLib is not null)
        {
            compilerOptions.NoLib = NoLib.Value;
        }

        if (OutDir is not null)
        {
            compilerOptions.OutDir = OutDir.Length == 0 ? null : Path.GetFullPath(OutDir);
        }

        if (DeclarationDir is not null)
        {
            compilerOptions.DeclarationDir = DeclarationDir.Length == 0 ? string.Empty : Path.GetFullPath(DeclarationDir);
        }

        if (RootDir is not null)
        {
            compilerOptions.RootDir = RootDir.Length == 0 ? null : Path.GetFullPath(RootDir);
        }

        if (Target is not null)
        {
            compilerOptions.Target = Target;
        }

        if (Module is not null)
        {
            compilerOptions.Module = Module;
        }

        if (ModuleResolution is not null)
        {
            compilerOptions.ModuleResolution = ModuleResolution;
        }

        if (Jsx is not null)
        {
            compilerOptions.Jsx = Jsx.ToLowerInvariant();
        }

        if (JsxFactory is not null)
        {
            compilerOptions.JsxFactory = JsxFactory;
        }

        if (JsxFragmentFactory is not null)
        {
            compilerOptions.JsxFragmentFactory = JsxFragmentFactory;
        }

        if (JsxImportSource is not null)
        {
            compilerOptions.JsxImportSource = JsxImportSource;
        }

        if (Lib is not null)
        {
            compilerOptions.Lib = Lib;
        }
    }

    private static bool TryTakeValue(string[] args, ref int index, string option, out string value, out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            error = $"error TS6044: Compiler option '{option.TrimStart('-')}' expects an argument.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }
}
