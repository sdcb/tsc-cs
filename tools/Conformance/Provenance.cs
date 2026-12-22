using System.Diagnostics;
using System.Text.Json.Serialization;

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
        if (expectedUpstream is not null && actualUpstream is not null &&
            !string.Equals(expectedUpstream, actualUpstream, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Upstream commit mismatch: expected {expectedUpstream}, found {actualUpstream} at {fullUpstreamRoot}.");
        }

        if (expectedTypeScript is not null && actualTypeScript is not null &&
            !string.Equals(expectedTypeScript, actualTypeScript, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"TypeScript submodule commit mismatch: expected {expectedTypeScript}, found {actualTypeScript} at {tsRoot}.");
        }

        var upstreamCommit = actualUpstream ?? expectedUpstream;
        var typeScriptCommit = actualTypeScript ?? expectedTypeScript;
        var gitVerified = actualUpstream is not null && actualTypeScript is not null;
        var lockMatches = expectedUpstream is null || actualUpstream is null ||
                          string.Equals(expectedUpstream, actualUpstream, StringComparison.OrdinalIgnoreCase);
        lockMatches &= expectedTypeScript is null || actualTypeScript is null ||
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
            GitVerified = gitVerified,
            LockMatches = lockMatches,
        };
    }

    private static string? TryReadGitHead(string directory)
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
            startInfo.ArgumentList.Add("rev-parse");
            startInfo.ArgumentList.Add("HEAD");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(5000) || process.ExitCode != 0)
            {
                return null;
            }

            var value = output.Trim();
            return value.Length == 40 ? value : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
