using System.Diagnostics;
using System.Text.Json.Serialization;
using TypeScriptCS.Processes;

namespace TypeScriptCS.Conformance;

internal sealed class UpstreamLockFile
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("upstream")]
    public UpstreamLockEntry? Upstream { get; set; }
}

internal sealed class UpstreamLockEntry
{
    [JsonPropertyName("commit")]
    public string? Commit { get; set; }

    [JsonPropertyName("submodule")]
    public UpstreamSubmoduleLock? Submodule { get; set; }
}

internal sealed class UpstreamSubmoduleLock
{
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("commit")]
    public string? Commit { get; set; }
}

internal sealed class ProvenanceInfo
{
    public required string UpstreamRoot { get; init; }
    public required string TypeScriptSubmoduleRoot { get; init; }
    public string? LockFile { get; init; }
    public string? ExpectedUpstreamCommit { get; init; }
    public string? ExpectedTypeScriptSubmoduleCommit { get; init; }
    public string? UpstreamCommit { get; init; }
    public string? TypeScriptSubmoduleCommit { get; init; }
    public bool UpstreamWorktreeClean { get; init; }
    public bool TypeScriptSubmoduleWorktreeClean { get; init; }
    public bool GitVerified { get; init; }
    public bool LockMatches { get; init; }
}

internal static class ProvenanceReader
{
    internal static ProvenanceInfo Read(string upstreamRoot, string? lockPath)
    {
        var fullUpstreamRoot = Path.GetFullPath(upstreamRoot);
        if (!Directory.Exists(fullUpstreamRoot))
        {
            throw new ArgumentException($"Upstream checkout not found: {fullUpstreamRoot}");
        }

        UpstreamLockFile? lockFile = null;
        string? fullLockPath = null;
        if (!string.IsNullOrEmpty(lockPath))
        {
            fullLockPath = Path.GetFullPath(lockPath);
            if (!File.Exists(fullLockPath))
            {
                throw new ArgumentException($"Upstream lock file not found: {fullLockPath}");
            }

            lockFile = System.Text.Json.JsonSerializer.Deserialize<UpstreamLockFile>(File.ReadAllText(fullLockPath));
            if (lockFile?.Upstream is null)
            {
                throw new InvalidOperationException($"Invalid upstream lock file: {fullLockPath}");
            }
        }

        var submoduleRelative = lockFile?.Upstream?.Submodule?.Path ?? "_submodules/TypeScript";
        var tsRoot = Path.GetFullPath(Path.Combine(fullUpstreamRoot, submoduleRelative));
        if (!Directory.Exists(tsRoot))
        {
            throw new InvalidOperationException(
                $"TypeScript submodule checkout not found at {tsRoot}. Initialize the pinned submodule before running conformance.");
        }

        var expectedUpstream = lockFile?.Upstream?.Commit;
        var expectedTypeScript = lockFile?.Upstream?.Submodule?.Commit;
        var actualUpstream = TryReadGitHead(fullUpstreamRoot);
        var actualTypeScript = TryReadGitHead(tsRoot);
        var upstreamClean = TryIsGitClean(fullUpstreamRoot);
        var typeScriptClean = TryIsGitClean(tsRoot);
        if (expectedUpstream is not null &&
            !string.Equals(expectedUpstream, actualUpstream, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Upstream commit mismatch: expected {expectedUpstream}, found {actualUpstream} at {fullUpstreamRoot}.");
        }

        if (expectedTypeScript is not null &&
            !string.Equals(expectedTypeScript, actualTypeScript, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"TypeScript submodule commit mismatch: expected {expectedTypeScript}, found {actualTypeScript} at {tsRoot}.");
        }

        if (!upstreamClean || !typeScriptClean)
        {
            throw new InvalidOperationException(
                $"Pinned upstream worktree must be clean (typescript-go={upstreamClean}, TypeScript={typeScriptClean}).");
        }

        var upstreamCommit = actualUpstream;
        var typeScriptCommit = actualTypeScript;
        var gitVerified = actualUpstream is not null && actualTypeScript is not null && upstreamClean && typeScriptClean;
        var lockMatches = expectedUpstream is null ||
                          string.Equals(expectedUpstream, actualUpstream, StringComparison.OrdinalIgnoreCase);
        lockMatches &= expectedTypeScript is null ||
                       string.Equals(expectedTypeScript, actualTypeScript, StringComparison.OrdinalIgnoreCase);

        return new ProvenanceInfo
        {
            UpstreamRoot = PathUtil.ToSlash(fullUpstreamRoot),
            TypeScriptSubmoduleRoot = PathUtil.ToSlash(tsRoot),
            LockFile = fullLockPath is null ? null : PathUtil.ToSlash(fullLockPath),
            ExpectedUpstreamCommit = expectedUpstream,
            ExpectedTypeScriptSubmoduleCommit = expectedTypeScript,
            UpstreamCommit = upstreamCommit,
            TypeScriptSubmoduleCommit = typeScriptCommit,
            UpstreamWorktreeClean = upstreamClean,
            TypeScriptSubmoduleWorktreeClean = typeScriptClean,
            GitVerified = gitVerified,
            LockMatches = lockMatches,
        };
    }

    private static string? TryReadGitHead(string directory)
        => TryReadGitOutput(directory, "rev-parse", "HEAD")?.Trim() is { Length: 40 } head ? head : null;

    private static bool TryIsGitClean(string directory)
        => TryReadGitOutput(directory, "status", "--porcelain", "--untracked-files=normal") is { Length: 0 };

    private static string? TryReadGitOutput(string directory, params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }
            using var job = ProcessTreeJob.TryAttach(process);
            try
            {
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(5000) || process.ExitCode != 0)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    return null;
                }

                _ = errorTask.GetAwaiter().GetResult();
                return outputTask.GetAwaiter().GetResult();
            }
            finally
            {
                ProcessTreeJob.KillIfRunning(process);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
