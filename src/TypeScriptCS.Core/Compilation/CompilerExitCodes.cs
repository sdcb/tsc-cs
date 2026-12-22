using TypeScriptCS.Project;

namespace TypeScriptCS.Compilation;

/// <summary>Exit status mapping measured from the pinned typescript-go CLI.</summary>
public static class CompilerExitCodes
{
    public const int Success = 0;
    public const int DiagnosticsSuppressedOutput = 1;
    public const int Diagnostics = 2;
    public const int UsageOrConfigurationError = 1;

    public static int FromResult(CompilationResult result, CompilerOptions options, bool emitRequested = true)
    {
        if (!result.HasErrors)
        {
            return Success;
        }

        return options.NoEmitOnError && emitRequested && !options.NoEmit
            ? DiagnosticsSuppressedOutput
            : Diagnostics;
    }
}
