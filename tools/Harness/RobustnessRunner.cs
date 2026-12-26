using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TypeScriptCS.Processes;

namespace TypeScriptCS.Harness;

internal static class RobustnessRunner
{
    private static readonly string[] CompilerArguments = ["--project", ".", "--noEmit", "--pretty", "false"];
    private static readonly string[] Backends = ["oracle", "candidate"];

    private static readonly Regex FileDiagnosticPattern = new(
        @"^.+\(\d+,\d+\): (?<category>error|warning|message) TS\d+: ",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GlobalDiagnosticPattern = new(
        @"^(?<category>error|warning|message) TS\d+: ",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal))
        {
            PrintHelp();
            return 0;
        }

        RobustnessOptions options;
        try
        {
            options = RobustnessOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }

        if (!File.Exists(options.OracleExecutable))
        {
            Console.Error.WriteLine($"Oracle executable not found: {options.OracleExecutable}");
            return 2;
        }

        if (!File.Exists(options.CandidateExecutable))
        {
            Console.Error.WriteLine($"Candidate executable not found: {options.CandidateExecutable}");
            return 2;
        }

        var definitions = RobustnessCorpus.All
            .Where(definition => options.Profile == RobustnessProfile.Full || definition.IncludeInSample)
            .Where(definition => options.Filter.IsMatch(definition.Id))
            .ToArray();
        if (definitions.Length == 0)
        {
            Console.Error.WriteLine("No robustness cases matched the selected profile and --filter.");
            return 2;
        }

        var totalStopwatch = Stopwatch.StartNew();
        var workRoot = Path.GetFullPath(options.OutputDirectory);
        var casesRoot = Path.Combine(workRoot, "cases");
        FileStream outputLock;
        try
        {
            Directory.CreateDirectory(workRoot);
            outputLock = new FileStream(
                Path.Combine(workRoot, ".robustness.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Unable to acquire output directory lock '{workRoot}': {exception.Message}");
            return 2;
        }

        try
        {
            if (Directory.Exists(casesRoot))
            {
                Directory.Delete(casesRoot, recursive: true);
            }

            Directory.CreateDirectory(casesRoot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outputLock.Dispose();
            Console.Error.WriteLine($"Unable to prepare output directory '{workRoot}': {exception.Message}");
            return 2;
        }

        var generatedCases = definitions
            .Select(definition => RobustnessCorpus.Generate(definition, options.Seed))
            .ToList();
        var corpusFingerprint = RobustnessCorpus.ComputeCorpusFingerprint(generatedCases);
        RobustnessToolInfo oracleInfo;
        RobustnessToolInfo candidateInfo;
        try
        {
            oracleInfo = CreateToolInfo(options.OracleExecutable, usesDotnet: false);
            candidateInfo = CreateToolInfo(options.CandidateExecutable, options.CandidateUsesDotnet);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outputLock.Dispose();
            Console.Error.WriteLine($"Unable to inspect compiler binaries: {exception.Message}");
            return 2;
        }

        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Robustness: profile={ProfileName(options.Profile)} seed={options.Seed} (0x{options.Seed:X8}) cases={generatedCases.Count} timeout={options.TimeoutMs} ms budget={(options.MaxRuntimeMs == 0 ? "unlimited" : $"{options.MaxRuntimeMs} ms")}"));
        Console.WriteLine($"Corpus: {corpusFingerprint}");

        var results = new List<RobustnessCaseResult>(generatedCases.Count);
        foreach (var generated in generatedCases)
        {
            try
            {
                WriteCaseFiles(generated, casesRoot);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                outputLock.Dispose();
                Console.Error.WriteLine($"Unable to write case '{generated.Id}': {exception.Message}");
                return 2;
            }

            var caseDirectory = Path.Combine(casesRoot, generated.Id);
            var oracle = await RunBackendOrBudgetAsync(
                options.OracleExecutable,
                usesDotnet: false,
                Path.Combine(caseDirectory, "oracle"),
                options,
                totalStopwatch).ConfigureAwait(false);
            var candidate = await RunBackendOrBudgetAsync(
                options.CandidateExecutable,
                options.CandidateUsesDotnet,
                Path.Combine(caseDirectory, "candidate"),
                options,
                totalStopwatch).ConfigureAwait(false);
            var failureReason = DescribeFailure(oracle, candidate);
            var result = new RobustnessCaseResult
            {
                Id = generated.Id,
                Category = generated.Category,
                Description = generated.Description,
                GeneratorSeed = generated.GeneratorSeed,
                GeneratorSeedHex = $"0x{generated.GeneratorSeed:X8}",
                CaseFingerprint = generated.CaseFingerprint,
                Files = generated.Files.Select(static file => new RobustnessFileInfo
                {
                    Path = file.RelativePath,
                    Bytes = file.Bytes,
                    Sha256 = file.Sha256,
                }).ToList(),
                Oracle = oracle,
                Candidate = candidate,
                Passed = failureReason is null,
                FailureReason = failureReason,
            };
            results.Add(result);
            PrintCaseResult(result);
        }

        totalStopwatch.Stop();
        var oracleAfter = CreateToolInfo(options.OracleExecutable, usesDotnet: false);
        var candidateAfter = CreateToolInfo(options.CandidateExecutable, options.CandidateUsesDotnet);
        var oracleUnchanged = string.Equals(oracleInfo.PayloadDigest, oracleAfter.PayloadDigest, StringComparison.Ordinal);
        var candidateUnchanged = string.Equals(candidateInfo.PayloadDigest, candidateAfter.PayloadDigest, StringComparison.Ordinal);
        var budgetExceeded = options.MaxRuntimeMs > 0 && totalStopwatch.ElapsedMilliseconds > options.MaxRuntimeMs;
        var totals = BuildTotals(results);
        var report = new RobustnessReport
        {
            SchemaVersion = 1,
            TimestampUtc = DateTimeOffset.UtcNow,
            Profile = ProfileName(options.Profile),
            Seed = options.Seed,
            SeedHex = $"0x{options.Seed:X8}",
            CorpusFingerprint = corpusFingerprint,
            TimeoutMs = options.TimeoutMs,
            MaxRuntimeMs = options.MaxRuntimeMs,
            TotalWallTimeMs = Math.Round(totalStopwatch.Elapsed.TotalMilliseconds, 2),
            Passed = totals.FailedCases == 0 && !budgetExceeded && oracleUnchanged && candidateUnchanged,
            CacheDirectory = casesRoot,
            OraclePayloadUnchangedDuringRun = oracleUnchanged,
            CandidatePayloadUnchangedDuringRun = candidateUnchanged,
            Oracle = oracleInfo,
            Candidate = candidateInfo,
            Machine = new MachineInfo
            {
                MachineName = Environment.MachineName,
                OperatingSystem = RuntimeInformation.OSDescription,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                LogicalProcessorCount = Environment.ProcessorCount,
                DotnetVersion = Environment.Version.ToString(),
            },
            Totals = totals,
            Cases = results,
        };

        var reportPath = Path.Combine(workRoot, "robustness.json");
        try
        {
            await File.WriteAllTextAsync(
                reportPath,
                JsonSerializer.Serialize(report, RobustnessJsonContext.Default.RobustnessReport),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outputLock.Dispose();
            Console.Error.WriteLine($"Unable to write robustness report '{reportPath}': {exception.Message}");
            return 2;
        }

        Console.WriteLine();
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Robustness: {(report.Passed ? "PASS" : "FAIL")} {totals.PassedCases}/{totals.Cases} cases, {totals.NormalExits}/{totals.BackendRuns} normal exits, {totals.TimedOut} timeouts, {totals.AbnormalExits} abnormal exits, diagnostics oracle={totals.OracleDiagnostics} candidate={totals.CandidateDiagnostics}, wall={report.TotalWallTimeMs / 1000:F2} s"));
        if (totals.StartErrors != 0 || totals.BudgetSkipped != 0)
        {
            Console.WriteLine($"Additional failures: start errors={totals.StartErrors}, budget skipped={totals.BudgetSkipped}");
        }
        if (budgetExceeded)
        {
            Console.WriteLine($"Additional failure: overall runtime budget exceeded ({totalStopwatch.ElapsedMilliseconds} ms > {options.MaxRuntimeMs} ms).");
        }
        if (!oracleUnchanged || !candidateUnchanged)
        {
            Console.WriteLine($"Additional failure: binary payload changed during run (oracle={oracleUnchanged}, candidate={candidateUnchanged}).");
        }

        Console.WriteLine($"Report: {reportPath}");
        outputLock.Dispose();
        return report.Passed ? 0 : 1;
    }

    private static async Task<RobustnessProcessResult> RunBackendOrBudgetAsync(
        string executable,
        bool usesDotnet,
        string directory,
        RobustnessOptions options,
        Stopwatch totalStopwatch)
    {
        var effectiveTimeoutMs = options.TimeoutMs;
        if (options.MaxRuntimeMs > 0)
        {
            var remainingMs = options.MaxRuntimeMs - totalStopwatch.ElapsedMilliseconds;
            if (remainingMs <= 0)
            {
                return new RobustnessProcessResult
                {
                    Outcome = "budget-skipped",
                    ExitCode = null,
                    ExitCodeHex = null,
                    TimedOut = false,
                    AbnormalExit = false,
                    WallTimeMs = 0,
                    Diagnostics = DiagnosticCounts.Empty,
                    StandardOutputChars = 0,
                    StandardErrorChars = 0,
                    Error = $"runtime budget of {options.MaxRuntimeMs} ms exhausted before process start",
                    OutputPreview = null,
                };
            }

            effectiveTimeoutMs = (int)Math.Min(options.TimeoutMs, Math.Max(1, remainingMs));
        }

        return await ExecuteProcessAsync(executable, directory, usesDotnet, effectiveTimeoutMs).ConfigureAwait(false);
    }

    private static async Task<RobustnessProcessResult> ExecuteProcessAsync(
        string executable,
        string workingDirectory,
        bool usesDotnet,
        int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        Process? process = null;
        var stdoutState = new StreamCaptureState();
        var stderrState = new StreamCaptureState();
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = usesDotnet ? "dotnet" : executable,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (usesDotnet)
            {
                startInfo.ArgumentList.Add(executable);
            }

            foreach (var argument in CompilerArguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            startInfo.Environment["DOTNET_gcServer"] = "0";
            startInfo.Environment["COMPlus_gcServer"] = "0";
            process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                stopwatch.Stop();
                return StartErrorResult("process did not start", stopwatch.Elapsed.TotalMilliseconds);
            }
            using var job = ProcessTreeJob.TryAttach(process);

            using var streamCts = new CancellationTokenSource();
            var stdoutTask = stdoutState.ReadAsync(process.StandardOutput, streamCts.Token);
            var stderrTask = stderrState.ReadAsync(process.StandardError, streamCts.Token);
            var timedOut = false;
            using (var timeoutCts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
                {
                    if (!process.HasExited)
                    {
                        timedOut = true;
                        KillProcessTree(process);
                        await WaitForExitAfterKillAsync(process).ConfigureAwait(false);
                    }
                }
            }

            var exitCode = TryGetExitCode(process);
            stopwatch.Stop();
            if (!await WaitForStreamsAsync(stdoutTask, stderrTask).ConfigureAwait(false))
            {
                streamCts.Cancel();
                await DrainCanceledStreamsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            }

            var stdout = stdoutState.Snapshot();
            var stderr = stderrState.Snapshot();
            var diagnostics = DiagnosticCounts.Combine(stdout.Diagnostics, stderr.Diagnostics);
            var abnormalExit = !timedOut && exitCode is { } code && IsAbnormalExitCode(code);
            var outcome = timedOut
                ? "timeout"
                : abnormalExit
                    ? "abnormal-exit"
                    : exitCode is null
                        ? "abnormal-exit"
                        : "ok";
            var error = outcome switch
            {
                "timeout" => $"timed out after {timeoutMs} ms",
                "abnormal-exit" when exitCode is { } failedCode => $"abnormal exit {failedCode} ({FormatExitCodeHex(failedCode)})",
                "abnormal-exit" => "process did not expose an exit code",
                _ => null,
            };
            var outputPreview = outcome == "ok"
                ? null
                : BuildOutputPreview(stdout, stderr, workingDirectory);
            return new RobustnessProcessResult
            {
                Outcome = outcome,
                ExitCode = exitCode,
                ExitCodeHex = exitCode is { } capturedCode && IsAbnormalExitCode(capturedCode)
                    ? FormatExitCodeHex(capturedCode)
                    : null,
                TimedOut = timedOut,
                AbnormalExit = outcome == "abnormal-exit",
                WallTimeMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2),
                Diagnostics = diagnostics,
                StandardOutputChars = stdout.CharCount,
                StandardErrorChars = stderr.CharCount,
                Error = error,
                OutputPreview = outputPreview,
            };
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            stopwatch.Stop();
            return StartErrorResult(exception.Message, stopwatch.Elapsed.TotalMilliseconds);
        }
        finally
        {
            try
            {
                if (process is { HasExited: false })
                {
                    KillProcessTree(process);
                    process.WaitForExit(5000);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
            }
            process?.Dispose();
        }
    }

    private static RobustnessProcessResult StartErrorResult(string message, double wallTimeMs) => new()
    {
        Outcome = "start-error",
        ExitCode = null,
        ExitCodeHex = null,
        TimedOut = false,
        AbnormalExit = false,
        WallTimeMs = Math.Round(wallTimeMs, 2),
        Diagnostics = DiagnosticCounts.Empty,
        StandardOutputChars = 0,
        StandardErrorChars = 0,
        Error = $"failed to start: {message}",
        OutputPreview = null,
    };

    private static bool IsAbnormalExitCode(int exitCode) => exitCode < 0 || exitCode >= 128;

    private static string FormatExitCodeHex(int exitCode) =>
        exitCode < 0
            ? $"0x{unchecked((uint)exitCode):X8}"
            : $"0x{exitCode:X8}";

    private static int? TryGetExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            return;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }

        try
        {
            process.Kill();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static async Task WaitForExitAfterKillAsync(Process process)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }

    private static async Task<bool> WaitForStreamsAsync(Task stdoutTask, Task stderrTask)
    {
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task DrainCanceledStreamsAsync(Task stdoutTask, Task stderrTask)
    {
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
        }
    }

    private static string? BuildOutputPreview(StreamCaptureSnapshot stdout, StreamCaptureSnapshot stderr, string workingDirectory)
    {
        if (stdout.CharCount == 0 && stderr.CharCount == 0)
        {
            return null;
        }

        var preview = stdout.FormatPreview("stdout") + "\n" + stderr.FormatPreview("stderr");
        preview = preview.Replace(workingDirectory, "<workspace>", StringComparison.OrdinalIgnoreCase);
        preview = preview.Replace(workingDirectory.Replace('\\', '/'), "<workspace>", StringComparison.OrdinalIgnoreCase);
        return preview.Length <= 9000 ? preview : preview[..9000] + "\n... <preview truncated>";
    }

    private static void WriteCaseFiles(GeneratedRobustnessCase generated, string casesRoot)
    {
        foreach (var backend in Backends)
        {
            var backendRoot = Path.Combine(casesRoot, generated.Id, backend);
            Directory.CreateDirectory(backendRoot);
            foreach (var file in generated.Files)
            {
                var target = Path.GetFullPath(Path.Combine(backendRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                var rootPrefix = Path.GetFullPath(backendRoot) + Path.DirectorySeparatorChar;
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!target.StartsWith(rootPrefix, comparison))
                {
                    throw new InvalidOperationException($"Generated path escaped case root: {file.RelativePath}");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, file.Content);
            }
        }
    }

    internal static RobustnessToolInfo CreateToolInfo(string executable, bool usesDotnet)
    {
        var payload = BuildToolPayload(executable, usesDotnet);
        return new RobustnessToolInfo
        {
            Executable = executable,
            ExecutableBytes = new FileInfo(executable).Length,
            ExecutableSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(executable))).ToLowerInvariant(),
            UsesDotnet = usesDotnet,
            Payload = payload.Entries,
            PayloadDigest = payload.Digest,
        };
    }

    internal static (List<RobustnessPayloadEntry> Entries, string Digest) BuildToolPayload(
        string executable,
        bool usesDotnet)
    {
        var directory = Path.GetDirectoryName(executable)!;
        var fileName = Path.GetFileName(executable);
        var isManagedTscs = usesDotnet ||
            fileName.Equals("tscs.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("tscs.dll", StringComparison.OrdinalIgnoreCase);
        var candidates = isManagedTscs
            ? new[]
            {
                "tscs.exe",
                "tscs.dll",
                "TypeScriptCS.Core.dll",
                "tscs.deps.json",
                "tscs.runtimeconfig.json",
            }
            : new[] { fileName };
        var entries = candidates
            .Select(name => (Name: name, FullPath: Path.Combine(directory, name)))
            .Where(static candidate => File.Exists(candidate.FullPath))
            .OrderBy(static candidate => candidate.Name, StringComparer.Ordinal)
            .Select(static candidate => new RobustnessPayloadEntry
            {
                Name = candidate.Name,
                SizeBytes = new FileInfo(candidate.FullPath).Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(candidate.FullPath))).ToLowerInvariant(),
            })
            .ToList();
        var builder = new StringBuilder();
        foreach (var entry in entries)
        {
            builder.Append(entry.Name)
                .Append('\0')
                .Append(entry.SizeBytes.ToString(CultureInfo.InvariantCulture))
                .Append('\0')
                .Append(entry.Sha256)
                .Append('\n');
        }

        return (entries, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant());
    }

    private static string? DescribeFailure(RobustnessProcessResult oracle, RobustnessProcessResult candidate)
    {
        var failures = new List<string>(2);
        if (oracle.Outcome != "ok")
        {
            failures.Add($"oracle: {oracle.Error ?? oracle.Outcome}");
        }

        if (candidate.Outcome != "ok")
        {
            failures.Add($"candidate: {candidate.Error ?? candidate.Outcome}");
        }

        return failures.Count == 0 ? null : string.Join("; ", failures);
    }

    private static RobustnessTotals BuildTotals(IReadOnlyList<RobustnessCaseResult> results)
    {
        var processes = results.SelectMany(static item => new[] { item.Oracle, item.Candidate }).ToArray();
        return new RobustnessTotals
        {
            Cases = results.Count,
            PassedCases = results.Count(static item => item.Passed),
            FailedCases = results.Count(static item => !item.Passed),
            BackendRuns = processes.Length,
            NormalExits = processes.Count(static item => item.Outcome == "ok"),
            TimedOut = processes.Count(static item => item.TimedOut),
            AbnormalExits = processes.Count(static item => item.AbnormalExit),
            StartErrors = processes.Count(static item => item.Outcome == "start-error"),
            BudgetSkipped = processes.Count(static item => item.Outcome == "budget-skipped"),
            OracleDiagnostics = results.Sum(static item => item.Oracle.Diagnostics.Total),
            CandidateDiagnostics = results.Sum(static item => item.Candidate.Diagnostics.Total),
            OracleWallTimeMs = Math.Round(results.Sum(static item => item.Oracle.WallTimeMs), 2),
            CandidateWallTimeMs = Math.Round(results.Sum(static item => item.Candidate.WallTimeMs), 2),
        };
    }

    private static void PrintCaseResult(RobustnessCaseResult result)
    {
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"[{(result.Passed ? "PASS" : "FAIL")}] {result.Id,-34} oracle {FormatProcess(result.Oracle)} | candidate {FormatProcess(result.Candidate)}"));
        if (!result.Passed)
        {
            Console.WriteLine($"       {result.FailureReason}");
        }
    }

    private static string FormatProcess(RobustnessProcessResult process) => process.Outcome switch
    {
        "ok" => string.Create(
            CultureInfo.InvariantCulture,
            $"exit={process.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} diag={process.Diagnostics.Total} {process.WallTimeMs:F1} ms"),
        "timeout" => string.Create(
            CultureInfo.InvariantCulture,
            $"TIMEOUT exit={process.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} diag={process.Diagnostics.Total} {process.WallTimeMs:F1} ms"),
        "abnormal-exit" => string.Create(
            CultureInfo.InvariantCulture,
            $"ABNORMAL exit={process.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} diag={process.Diagnostics.Total} {process.WallTimeMs:F1} ms"),
        "budget-skipped" => "SKIPPED(budget)",
        "start-error" => "START-ERROR",
        _ => process.Outcome,
    };

    private static string ProfileName(RobustnessProfile profile) =>
        profile == RobustnessProfile.Sample ? "sample" : "full";

    private static void PrintHelp()
    {
        Console.WriteLine("TypeScriptCS deterministic robustness harness");
        Console.WriteLine();
        Console.WriteLine("tscs-harness robustness --oracle <tsgo> --candidate <tscs> [options]");
        Console.WriteLine("  --profile <sample|full>  Deterministic corpus subset (default full).");
        Console.WriteLine("  --seed <n>              Corpus seed in decimal or 0x form (default 20261225).");
        Console.WriteLine("  --timeout-ms <n>        Per-process timeout (default 10000).");
        Console.WriteLine("  --max-runtime-ms <n>    Overall runtime budget; 0 disables (default 60000).");
        Console.WriteLine("  --filter <re>           Robustness case-ID regex.");
        Console.WriteLine("  --output <dir>          Generated corpus and robustness.json directory.");
        Console.WriteLine("  --candidate-dotnet      Run --candidate as a managed DLL with dotnet.");
        Console.WriteLine();
        Console.WriteLine("Normal compiler diagnostics exits (including 1 and 2) pass. Timeouts, negative");
        Console.WriteLine("exit codes, and exit codes >= 128 fail. Diagnostic counts are reported, not compared.");
    }

    private static string? GetDiagnosticCategory(string line)
    {
        var fileMatch = FileDiagnosticPattern.Match(line);
        if (fileMatch.Success)
        {
            return fileMatch.Groups["category"].Value;
        }

        var globalMatch = GlobalDiagnosticPattern.Match(line);
        return globalMatch.Success ? globalMatch.Groups["category"].Value : null;
    }

    private sealed class StreamCaptureState
    {
        private const int PreviewLimit = 2048;
        private const int LinePrefixLimit = 4096;

        private readonly StringBuilder _head = new(PreviewLimit);
        private readonly char[] _tail = new char[PreviewLimit];
        private long _charCount;
        private int _tailStart;
        private int _tailLength;
        private int _errors;
        private int _warnings;
        private int _messages;

        public async Task ReadAsync(StreamReader reader, CancellationToken cancellationToken)
        {
            var buffer = new char[2048];
            var linePrefix = new StringBuilder(256);
            try
            {
                while (true)
                {
                    var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    for (var index = 0; index < read; index++)
                    {
                        var value = buffer[index];
                        _charCount++;
                        if (_head.Length < PreviewLimit)
                        {
                            _head.Append(value);
                        }

                        _tail[(_tailStart + _tailLength) % PreviewLimit] = value;
                        if (_tailLength < PreviewLimit)
                        {
                            _tailLength++;
                        }
                        else
                        {
                            _tailStart = (_tailStart + 1) % PreviewLimit;
                        }

                        if (value == '\n')
                        {
                            CountLine(linePrefix);
                        }
                        else if (linePrefix.Length < LinePrefixLimit)
                        {
                            linePrefix.Append(value);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }

            CountLine(linePrefix);
        }

        public StreamCaptureSnapshot Snapshot() => new(
            _charCount,
            new DiagnosticCounts
            {
                Total = _errors + _warnings + _messages,
                Errors = _errors,
                Warnings = _warnings,
                Messages = _messages,
            },
            _head.ToString(),
            GetTailText());

        private void CountLine(StringBuilder linePrefix)
        {
            if (linePrefix.Length == 0)
            {
                return;
            }

            var line = linePrefix.ToString().TrimEnd('\r');
            linePrefix.Clear();
            switch (GetDiagnosticCategory(line))
            {
                case "error":
                    _errors++;
                    break;
                case "warning":
                    _warnings++;
                    break;
                case "message":
                    _messages++;
                    break;
            }
        }

        private string GetTailText()
        {
            var count = Math.Min(_tailLength, PreviewLimit);
            var builder = new StringBuilder(count);
            for (var index = 0; index < count; index++)
            {
                builder.Append(_tail[(_tailStart + index) % PreviewLimit]);
            }

            return builder.ToString();
        }
    }

    private sealed record StreamCaptureSnapshot(
        long CharCount,
        DiagnosticCounts Diagnostics,
        string Head,
        string Tail)
    {
        public string FormatPreview(string label)
        {
            if (CharCount == 0)
            {
                return $"{label}: <empty>";
            }

            const int previewLimit = 2048;
            string text;
            if (CharCount <= previewLimit)
            {
                text = Head;
            }
            else if (CharCount <= previewLimit * 2L)
            {
                var overlap = (int)(previewLimit * 2L - CharCount);
                text = Head + Tail[overlap..];
            }
            else
            {
                text = Head + $"\n... [{CharCount - previewLimit * 2L} chars omitted] ...\n" + Tail;
            }

            return $"{label}: {text}";
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(RobustnessReport))]
internal sealed partial class RobustnessJsonContext : JsonSerializerContext;

internal sealed class RobustnessReport
{
    public required int SchemaVersion { get; init; }
    public required DateTimeOffset TimestampUtc { get; init; }
    public required string Profile { get; init; }
    public required uint Seed { get; init; }
    public required string SeedHex { get; init; }
    public required string CorpusFingerprint { get; init; }
    public required int TimeoutMs { get; init; }
    public required int MaxRuntimeMs { get; init; }
    public required double TotalWallTimeMs { get; init; }
    public required bool Passed { get; init; }
    public required string CacheDirectory { get; init; }
    public required bool OraclePayloadUnchangedDuringRun { get; init; }
    public required bool CandidatePayloadUnchangedDuringRun { get; init; }
    public required RobustnessToolInfo Oracle { get; init; }
    public required RobustnessToolInfo Candidate { get; init; }
    public required MachineInfo Machine { get; init; }
    public required RobustnessTotals Totals { get; init; }
    public required List<RobustnessCaseResult> Cases { get; init; }
}

internal sealed class RobustnessToolInfo
{
    public required string Executable { get; init; }
    public required long ExecutableBytes { get; init; }
    public required string ExecutableSha256 { get; init; }
    public required bool UsesDotnet { get; init; }
    public required List<RobustnessPayloadEntry> Payload { get; init; }
    public required string PayloadDigest { get; init; }
}

internal sealed class RobustnessPayloadEntry
{
    public required string Name { get; init; }
    public required long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
}

internal sealed class RobustnessTotals
{
    public required int Cases { get; init; }
    public required int PassedCases { get; init; }
    public required int FailedCases { get; init; }
    public required int BackendRuns { get; init; }
    public required int NormalExits { get; init; }
    public required int TimedOut { get; init; }
    public required int AbnormalExits { get; init; }
    public required int StartErrors { get; init; }
    public required int BudgetSkipped { get; init; }
    public required int OracleDiagnostics { get; init; }
    public required int CandidateDiagnostics { get; init; }
    public required double OracleWallTimeMs { get; init; }
    public required double CandidateWallTimeMs { get; init; }
}

internal sealed class RobustnessCaseResult
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }
    public required uint GeneratorSeed { get; init; }
    public required string GeneratorSeedHex { get; init; }
    public required string CaseFingerprint { get; init; }
    public required List<RobustnessFileInfo> Files { get; init; }
    public required RobustnessProcessResult Oracle { get; init; }
    public required RobustnessProcessResult Candidate { get; init; }
    public required bool Passed { get; init; }
    public string? FailureReason { get; init; }
}

internal sealed class RobustnessFileInfo
{
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public required string Sha256 { get; init; }
}

internal sealed class RobustnessProcessResult
{
    public required string Outcome { get; init; }
    public int? ExitCode { get; init; }
    public string? ExitCodeHex { get; init; }
    public required bool TimedOut { get; init; }
    public required bool AbnormalExit { get; init; }
    public required double WallTimeMs { get; init; }
    public required DiagnosticCounts Diagnostics { get; init; }
    public required long StandardOutputChars { get; init; }
    public required long StandardErrorChars { get; init; }
    public string? Error { get; init; }
    public string? OutputPreview { get; init; }
}

internal sealed class DiagnosticCounts
{
    public static readonly DiagnosticCounts Empty = new()
    {
        Total = 0,
        Errors = 0,
        Warnings = 0,
        Messages = 0,
    };

    public required int Total { get; init; }
    public required int Errors { get; init; }
    public required int Warnings { get; init; }
    public required int Messages { get; init; }

    public static DiagnosticCounts Combine(DiagnosticCounts left, DiagnosticCounts right) => new()
    {
        Total = left.Total + right.Total,
        Errors = left.Errors + right.Errors,
        Warnings = left.Warnings + right.Warnings,
        Messages = left.Messages + right.Messages,
    };
}

