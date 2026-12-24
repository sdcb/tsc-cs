using TypeScriptCS;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using System.Diagnostics;

if (args is ["--version"] or ["-v"])
{
    Console.WriteLine($"Version {CompilerVersion.Version}");
    return 0;
}

if (args is ["--help"] or ["-h"] or ["?"])
{
    PrintHelp();
    return 0;
}

if (!CommandLineOptions.TryParse(args, out var commandLine, out var parseError))
{
    Console.Error.WriteLine(parseError);
    return CompilerExitCodes.UsageOrConfigurationError;
}

var cliStarted = Stopwatch.GetTimestamp();
CompilerProject project;
var projectLoadStarted = Stopwatch.GetTimestamp();
try
{
    if (commandLine.Project is not null)
    {
        project = ProjectLoader.Load(commandLine.Project);
    }
    else if (commandLine.Files.Count > 0)
    {
        var files = commandLine.Files.Select(Path.GetFullPath).Order(StringComparer.Ordinal).ToArray();
        project = new CompilerProject
        {
            ConfigPath = string.Empty,
            Directory = Environment.CurrentDirectory,
            SourceFiles = files,
            Options = new CompilerOptions(),
        };
    }
    else
    {
        project = ProjectLoader.Load(Environment.CurrentDirectory);
    }
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(exception.Message);
    return CompilerExitCodes.UsageOrConfigurationError;
}
var projectLoadElapsed = Stopwatch.GetElapsedTime(projectLoadStarted);

commandLine.ApplyTo(project.Options);
CompilationResult result;
CompilationPhaseTimings phaseTimings;
try
{
    result = Compiler.CompileProject(project, emit: true, out phaseTimings);
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(exception.Message);
    return CompilerExitCodes.UsageOrConfigurationError;
}

foreach (var diagnostic in result.Diagnostics.OrderBy(static item => item.FilePath, StringComparer.Ordinal).ThenBy(static item => item.Span.Start))
{
    WriteDiagnostic(diagnostic, project.Directory);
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
    Console.WriteLine("TypeScriptCS compiler");
    Console.WriteLine();
    Console.WriteLine("Usage: tsc-cs [options] [files...]");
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

internal sealed class CommandLineOptions
{
    public string? Project { get; private set; }
    public List<string> Files { get; } = [];
    public bool? NoEmit { get; private set; }
    public bool? Declaration { get; private set; }
    public bool? DeclarationMap { get; private set; }
    public bool? EmitDeclarationOnly { get; private set; }
    public bool? SourceMap { get; private set; }
    public bool? InlineSources { get; private set; }
    public bool? NoEmitOnError { get; private set; }
    public bool PhaseTimings { get; private set; }
    public bool WorkMetrics { get; private set; }

    public bool? NoEmitHelpers { get; private set; }
    public bool? AllowImportingTsExtensions { get; private set; }
    public bool? RewriteRelativeImportExtensions { get; private set; }
    public bool? Strict { get; private set; }
    public string? ModuleResolution { get; private set; }
    public bool? Composite { get; private set; }
    public bool? SkipLibCheck { get; private set; }
    public bool? ResolveJsonModule { get; private set; }
    public bool? IsolatedModules { get; private set; }
    public bool? VerbatimModuleSyntax { get; private set; }
    public bool? ExperimentalDecorators { get; private set; }
    public bool? EmitDecoratorMetadata { get; private set; }
    public bool? UseDefineForClassFields { get; private set; }
    public bool? PreserveConstEnums { get; private set; }
    public bool? NoLib { get; private set; }
    public bool? StrictNullChecks { get; private set; }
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
                case "-p":
                case "--project":
                    if (!TryTakeValue(args, ref i, argument, out var project, out error))
                    {
                        return false;
                    }

                    options.Project = project;
                    break;
                case "--noEmit":
                    options.NoEmit = true;
                    break;
                case "--declaration":
                    options.Declaration = true;
                    break;
                case "--declarationMap":
                    options.Declaration = true;
                    options.DeclarationMap = true;
                    break;
                case "--emitDeclarationOnly":
                    options.Declaration = true;
                    options.EmitDeclarationOnly = true;
                    break;
                case "--sourceMap":
                    options.SourceMap = true;
                    break;
                case "--inlineSources":
                    options.InlineSources = true;
                    break;
                case "--noEmitOnError":
                    options.NoEmitOnError = true;
                    break;
                case "--phaseTimings":
                    options.PhaseTimings = true;
                    break;
                case "--workMetrics":
                    options.WorkMetrics = true;
                    break;
                case "--noEmitHelpers":
                    options.NoEmitHelpers = true;
                    break;
                case "--strict":
                    options.Strict = true;
                    break;
                case "--strictNullChecks":
                    options.StrictNullChecks = true;
                    break;
                case "--exactOptionalPropertyTypes":
                    options.ExactOptionalPropertyTypes = true;
                    break;
                case "--composite":
                    options.Composite = true;
                    break;
                case "--skipLibCheck":
                    options.SkipLibCheck = true;
                    break;
                case "--resolveJsonModule":
                    options.ResolveJsonModule = true;
                    break;
                case "--isolatedModules":
                    options.IsolatedModules = true;
                    break;
                case "--verbatimModuleSyntax":
                    options.VerbatimModuleSyntax = true;
                    break;
                case "--experimentalDecorators":
                    options.ExperimentalDecorators = true;
                    break;
                case "--emitDecoratorMetadata":
                    options.EmitDecoratorMetadata = true;
                    break;
                case "--useDefineForClassFields":
                    options.UseDefineForClassFields = true;
                    break;
                case "--preserveConstEnums":
                    options.PreserveConstEnums = true;
                    break;
                case "--allowImportingTsExtensions":
                    options.AllowImportingTsExtensions = true;
                    break;
                case "--rewriteRelativeImportExtensions":
                    options.RewriteRelativeImportExtensions = true;
                    break;
                case "--noLib":
                    options.NoLib = true;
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
                    if (!TryTakeValue(args, ref i, argument, out _, out error))
                    {
                        return false;
                    }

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

                    options.Lib = lib.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    break;
                case "--target":
                    if (!TryTakeValue(args, ref i, argument, out var target, out error))
                    {
                        return false;
                    }

                    options.Target = target.ToLowerInvariant();
                    break;
                case "--module":
                    if (!TryTakeValue(args, ref i, argument, out var module, out error))
                    {
                        return false;
                    }

                    options.Module = module.ToLowerInvariant();
                    break;
                case "--moduleResolution":
                    if (!TryTakeValue(args, ref i, argument, out var moduleResolution, out error))
                    {
                        return false;
                    }

                    options.ModuleResolution = moduleResolution.ToLowerInvariant();
                    break;
                default:
                    if (argument.StartsWith('-', StringComparison.Ordinal))
                    {
                        error = $"Unknown compiler option '{argument}'.";
                        return false;
                    }

                    options.Files.Add(argument);
                    break;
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

        if (InlineSources is not null)
        {
            compilerOptions.InlineSources = InlineSources.Value;
        }

        if (NoEmitOnError is not null)
        {
            compilerOptions.NoEmitOnError = NoEmitOnError.Value;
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
            compilerOptions.OutDir = Path.GetFullPath(OutDir);
        }

        if (DeclarationDir is not null)
        {
            compilerOptions.DeclarationDir = Path.GetFullPath(DeclarationDir);
        }

        if (RootDir is not null)
        {
            compilerOptions.RootDir = Path.GetFullPath(RootDir);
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
            error = $"Compiler option '{option}' expects a value.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }
}
