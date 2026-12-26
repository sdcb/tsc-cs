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

internal static class Program
{
    private static readonly Regex WorkMetricsLinePattern = new(
        @"^work modules=(?<modules>\d+) libraries=(?<libraries>\d+) statements=(?<statements>\d+) types=(?<types>\d+) values=(?<values>\d+) diagnostics=(?<diagnostics>\d+) emitted=(?<emitted>\d+)\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "robustness", StringComparison.OrdinalIgnoreCase))
        {
            return await RobustnessRunner.RunAsync(args[1..]);
        }

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        HarnessOptions options;
        try
        {
            options = HarnessOptions.Parse(args);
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

        var oracleBefore = RobustnessRunner.CreateToolInfo(options.OracleExecutable, usesDotnet: false);
        var candidateBefore = RobustnessRunner.CreateToolInfo(options.CandidateExecutable, options.CandidateUsesDotnet);

        var workRoot = Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(workRoot);
        var workloads = Workload.All.Where(workload => options.Filter.IsMatch(workload.Name)).ToArray();
        if (workloads.Length == 0)
        {
            Console.Error.WriteLine("No workloads matched --filter.");
            return 2;
        }

        var noiseControl = await RunNoiseControlAsync(options, workRoot);
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Noise control (Go vs Go): version p95 {noiseControl.Version.P95RelativeDifference * 100:F1}%, medium p95 {noiseControl.Medium.P95RelativeDifference * 100:F1}%"));
        var summaries = new List<WorkloadSummary>();
        foreach (var workload in workloads)
        {
            Console.WriteLine($"Preparing {workload.Name}...");
            var workloadDirectory = Path.Combine(workRoot, workload.Name);
            FixtureBuilder.Prepare(workload, workloadDirectory);
            var workMetrics = await RunWorkMetricsGateAsync(workload, options, workloadDirectory);
            var observations = new List<RunObservation>();
            var totalRuns = options.Warmups + options.Samples;
            for (var iteration = 0; iteration < totalRuns; iteration++)
            {
                var oracleFirst = (iteration & 1) == 0;
                var first = oracleFirst ? "oracle" : "candidate";
                var second = oracleFirst ? "candidate" : "oracle";
                var firstObservation = await ExecuteAsync(
                    workload,
                    first,
                    GetExecutable(options, first),
                    Path.Combine(workloadDirectory, first),
                    options.ServerGc,
                    options.CandidateUsesDotnet && first == "candidate");
                var secondObservation = await ExecuteAsync(
                    workload,
                    second,
                    GetExecutable(options, second),
                    Path.Combine(workloadDirectory, second),
                    options.ServerGc,
                    options.CandidateUsesDotnet && second == "candidate");
                EnsureEquivalent(workload, firstObservation, secondObservation);
                if (iteration >= options.Warmups)
                {
                    observations.Add(firstObservation);
                    observations.Add(secondObservation);
                }
            }

            var summary = Summarize(workload, observations, workMetrics);
            summaries.Add(summary);
            PrintSummary(summary);
        }

        var report = new HarnessReport
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            OracleExecutable = Path.GetFullPath(options.OracleExecutable),
            CandidateExecutable = Path.GetFullPath(options.CandidateExecutable),
            OracleExecutableBytes = oracleBefore.ExecutableBytes,
            CandidateExecutableBytes = candidateBefore.ExecutableBytes,
            OracleExecutableSha256 = oracleBefore.ExecutableSha256,
            CandidateExecutableSha256 = candidateBefore.ExecutableSha256,
            OraclePayloadDigest = oracleBefore.PayloadDigest,
            CandidatePayloadDigest = candidateBefore.PayloadDigest,
            OraclePayload = oracleBefore.Payload,
            CandidatePayload = candidateBefore.Payload,
            OraclePayloadUnchangedDuringRun = string.Equals(
                oracleBefore.PayloadDigest,
                RobustnessRunner.CreateToolInfo(options.OracleExecutable, usesDotnet: false).PayloadDigest,
                StringComparison.Ordinal),
            CandidatePayloadUnchangedDuringRun = string.Equals(
                candidateBefore.PayloadDigest,
                RobustnessRunner.CreateToolInfo(options.CandidateExecutable, options.CandidateUsesDotnet).PayloadDigest,
                StringComparison.Ordinal),
            Samples = options.Samples,
            Warmups = options.Warmups,
            ServerGc = options.ServerGc,
            CandidateUsesDotnet = options.CandidateUsesDotnet,
            Machine = new MachineInfo
            {
                MachineName = Environment.MachineName,
                OperatingSystem = RuntimeInformation.OSDescription,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                LogicalProcessorCount = Environment.ProcessorCount,
                DotnetVersion = Environment.Version.ToString(),
            },
            Workloads = summaries,
            NoiseControl = noiseControl,
        };
        var reportPath = Path.Combine(workRoot, "summary.json");
        await File.WriteAllTextAsync(
            reportPath,
            JsonSerializer.Serialize(report, HarnessJsonContext.Default.HarnessReport),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine();
        Console.WriteLine($"Report: {reportPath}");
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Binary size: Go {report.OracleExecutableBytes / 1048576.0:F2} MiB, C# {report.CandidateExecutableBytes / 1048576.0:F2} MiB"));
        if (!report.OraclePayloadUnchangedDuringRun || !report.CandidatePayloadUnchangedDuringRun)
        {
            Console.Error.WriteLine(
                $"Binary payload changed during run: oracle={report.OraclePayloadUnchangedDuringRun}, candidate={report.CandidatePayloadUnchangedDuringRun}.");
            return 1;
        }
        return 0;
    }

    private static async Task<NoiseControlSummary> RunNoiseControlAsync(HarnessOptions options, string workRoot)
    {
        var versionResult = await RunNoiseGroupAsync(
            Workload.All.Single(static workload => workload.Name == "version"),
            options,
            Path.Combine(workRoot, "_noise-control", "version"));
        var mediumResult = await RunNoiseGroupAsync(
            Workload.All.Single(static workload => workload.Name == "medium"),
            options,
            Path.Combine(workRoot, "_noise-control", "medium"));
        return new NoiseControlSummary
        {
            Version = versionResult,
            Medium = mediumResult,
        };
    }

    private static async Task<NoiseGroupSummary> RunNoiseGroupAsync(Workload workload, HarnessOptions options, string directory)
    {
        FixtureBuilder.Prepare(workload, directory);
        var relativeDifferences = new List<double>();
        var absoluteDifferences = new List<double>();
        for (var iteration = 0; iteration < options.Warmups + options.Samples; iteration++)
        {
            var oracleFirst = (iteration & 1) == 0;
            var firstLabel = oracleFirst ? "oracle" : "control";
            var secondLabel = oracleFirst ? "control" : "oracle";
            var first = await ExecuteAsync(workload, firstLabel, options.OracleExecutable, Path.Combine(directory, "oracle"), options.ServerGc, candidateUsesDotnet: false);
            var second = await ExecuteAsync(workload, secondLabel, options.OracleExecutable, Path.Combine(directory, "candidate"), options.ServerGc, candidateUsesDotnet: false);
            EnsureEquivalent(workload, first, second);
            if (iteration < options.Warmups)
            {
                continue;
            }

            absoluteDifferences.Add(Math.Abs(first.ElapsedMilliseconds - second.ElapsedMilliseconds));
            relativeDifferences.Add(Math.Abs(first.ElapsedMilliseconds - second.ElapsedMilliseconds) / Math.Max(first.ElapsedMilliseconds, 0.001));
        }

        var sortedRelative = relativeDifferences.Order().ToArray();
        var sortedAbsolute = absoluteDifferences.Order().ToArray();
        var p95Index = Math.Clamp((int)Math.Ceiling(sortedRelative.Length * 0.95) - 1, 0, sortedRelative.Length - 1);
        return new NoiseGroupSummary
        {
            Samples = sortedRelative.Length,
            P95RelativeDifference = sortedRelative[p95Index],
            MedianRelativeDifference = Median(sortedRelative),
            MedianAbsoluteDifferenceMs = Median(sortedAbsolute),
            MaxAbsoluteDifferenceMs = sortedAbsolute[^1],
        };
    }

    private static double Median(IReadOnlyList<double> sortedValues)
    {
        var middle = sortedValues.Count / 2;
        return (sortedValues.Count & 1) == 0
            ? (sortedValues[middle - 1] + sortedValues[middle]) / 2
            : sortedValues[middle];
    }

    private static string GetExecutable(HarnessOptions options, string backend) => backend == "oracle" ? options.OracleExecutable : options.CandidateExecutable;

    private static async Task<RunObservation> ExecuteAsync(
        Workload workload,
        string backend,
        string executable,
        string directory,
        bool serverGc,
        bool candidateUsesDotnet)
    {
        var outputDirectory = Path.Combine(directory, "out");
        if (Directory.Exists(outputDirectory))
        {
            Directory.Delete(outputDirectory, recursive: true);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = candidateUsesDotnet ? "dotnet" : executable,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (candidateUsesDotnet)
        {
            startInfo.ArgumentList.Add(executable);
        }

        foreach (var argument in workload.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["DOTNET_gcServer"] = serverGc ? "1" : "0";
        startInfo.Environment["COMPlus_gcServer"] = serverGc ? "1" : "0";
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using var job = ProcessTreeJob.TryAttach(process);
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            stopwatch.Stop();
            var cpu = process.TotalProcessorTime;
            long peakWorkingSet;
            try
            {
                process.Refresh();
                peakWorkingSet = OperatingSystem.IsWindows()
                    ? WindowsProcessMetrics.GetPeakWorkingSet(process.Handle)
                    : process.PeakWorkingSet64;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                peakWorkingSet = 0;
            }

            var stdout = NormalizeText(await stdoutTask, directory);
            var stderr = NormalizeText(await stderrTask, directory);
            var artifacts = SnapshotArtifacts(outputDirectory);
            return new RunObservation
            {
                Backend = backend,
                ExitCode = process.ExitCode,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
                ProcessorMilliseconds = cpu.TotalMilliseconds,
                PeakWorkingSetBytes = peakWorkingSet,
                StandardOutput = stdout,
                StandardError = stderr,
                Artifacts = artifacts,
                OutputFingerprint = ComputeFingerprint(process.ExitCode, stdout, stderr, artifacts),
            };
        }
        finally
        {
            ProcessTreeJob.KillIfRunning(process);
        }
    }

    private static async Task<WorkMetricsSummary?> RunWorkMetricsGateAsync(
        Workload workload,
        HarnessOptions options,
        string workloadDirectory)
    {
        if (workload.Name == "version")
        {
            return null;
        }

        var directory = Path.Combine(workloadDirectory, "candidate");
        var outputDirectory = Path.Combine(directory, "out");
        if (Directory.Exists(outputDirectory))
        {
            Directory.Delete(outputDirectory, recursive: true);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = options.CandidateUsesDotnet ? "dotnet" : options.CandidateExecutable,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (options.CandidateUsesDotnet)
        {
            startInfo.ArgumentList.Add(options.CandidateExecutable);
        }

        foreach (var argument in workload.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("--workMetrics");
        startInfo.Environment["DOTNET_gcServer"] = options.ServerGc ? "1" : "0";
        startInfo.Environment["COMPlus_gcServer"] = options.ServerGc ? "1" : "0";
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using var job = ProcessTreeJob.TryAttach(process);
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(stdout))
            {
                throw new InvalidOperationException(
                    $"{workload.Name}: work-metrics preflight failed (exit {process.ExitCode}).\nstdout:\n{stdout}\nstderr:\n{stderr}");
            }

            var match = WorkMetricsLinePattern.Match(stderr);
            if (!match.Success)
            {
                throw new InvalidOperationException(
                    $"{workload.Name}: work-metrics preflight did not produce the expected metrics line.\nstderr:\n{stderr}");
            }

            var metrics = new WorkMetricsSummary
            {
                Modules = int.Parse(match.Groups["modules"].Value, CultureInfo.InvariantCulture),
                Libraries = int.Parse(match.Groups["libraries"].Value, CultureInfo.InvariantCulture),
                TopLevelStatements = int.Parse(match.Groups["statements"].Value, CultureInfo.InvariantCulture),
                TypeSymbols = int.Parse(match.Groups["types"].Value, CultureInfo.InvariantCulture),
                ValueSymbols = int.Parse(match.Groups["values"].Value, CultureInfo.InvariantCulture),
                Diagnostics = int.Parse(match.Groups["diagnostics"].Value, CultureInfo.InvariantCulture),
                EmittedFiles = int.Parse(match.Groups["emitted"].Value, CultureInfo.InvariantCulture),
            };
            var artifacts = SnapshotArtifacts(outputDirectory);
            var expectedModules = workload.Name switch
            {
                "medium" => workload.MediumFileCount,
                "declarations" => workload.MediumFileCount + (workload.IncludeGeneric ? 1 : 0),
                "huge-file" => 1,
                _ => workload.MediumFileCount + (workload.IncludeGeneric ? 1 : 0) + (workload.HugeFileLines > 0 ? 1 : 0),
            };
            var minimumStatements = workload.MediumFileCount > 0
                ? workload.MediumFileCount * 48 + (workload.IncludeGeneric ? 3 : 0)
                : workload.HugeFileLines;
            if (metrics.Modules != expectedModules ||
                metrics.TopLevelStatements < minimumStatements ||
                metrics.TypeSymbols < workload.MediumFileCount * 24 ||
                metrics.ValueSymbols < workload.MediumFileCount * 24 + workload.HugeFileLines ||
                metrics.Diagnostics != 0 ||
                metrics.EmittedFiles == 0 ||
                metrics.EmittedFiles != artifacts.Count)
            {
                throw new InvalidOperationException(
                    $"{workload.Name}: work-metrics gate failed: modules={metrics.Modules}/{expectedModules} statements={metrics.TopLevelStatements}/{minimumStatements} types={metrics.TypeSymbols}/{workload.MediumFileCount * 24} values={metrics.ValueSymbols}/{workload.MediumFileCount * 24 + workload.HugeFileLines} diagnostics={metrics.Diagnostics} emitted={metrics.EmittedFiles}/{artifacts.Count}.");
            }

            Console.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Work metrics gate: modules={metrics.Modules} libraries={metrics.Libraries} statements={metrics.TopLevelStatements} types={metrics.TypeSymbols} values={metrics.ValueSymbols} diagnostics={metrics.Diagnostics} emitted={metrics.EmittedFiles}"));
            return metrics;
        }
        finally
        {
            ProcessTreeJob.KillIfRunning(process);
        }
    }

    private static void EnsureEquivalent(Workload workload, RunObservation first, RunObservation second)
    {
        if (first.ExitCode != second.ExitCode)
        {
            throw new InvalidOperationException($"{workload.Name}: exit codes differ ({first.Backend}={first.ExitCode}, {second.Backend}={second.ExitCode}).");
        }

        if (!string.Equals(first.StandardOutput, second.StandardOutput, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{workload.Name}: standard output differs between {first.Backend} and {second.Backend}.\n--- {first.Backend} ---\n{first.StandardOutput}\n--- {second.Backend} ---\n{second.StandardOutput}");
        }

        if (!string.Equals(first.StandardError, second.StandardError, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{workload.Name}: standard error differs between {first.Backend} and {second.Backend}.");
        }

        if (!ArtifactsEqual(first.Artifacts, second.Artifacts))
        {
            var firstKeys = string.Join(", ", first.Artifacts.Keys);
            var secondKeys = string.Join(", ", second.Artifacts.Keys);
            var different = first.Artifacts.Keys.Concat(second.Artifacts.Keys).Distinct()
                .Where(path => !first.Artifacts.TryGetValue(path, out var left) || !second.Artifacts.TryGetValue(path, out var right) || left != right);
            throw new InvalidOperationException($"{workload.Name}: emitted artifacts differ ({first.Backend}: [{firstKeys}], {second.Backend}: [{secondKeys}]). Different paths: {string.Join(", ", different)}");
        }
    }

    private static WorkloadSummary Summarize(
        Workload workload,
        IReadOnlyList<RunObservation> observations,
        WorkMetricsSummary? workMetrics)
    {
        var oracle = observations.Where(static item => item.Backend == "oracle").ToArray();
        var candidate = observations.Where(static item => item.Backend == "candidate").ToArray();
        return new WorkloadSummary
        {
            Name = workload.Name,
            OracleElapsedMs = MetricSummary.From(oracle.Select(static item => item.ElapsedMilliseconds)),
            CandidateElapsedMs = MetricSummary.From(candidate.Select(static item => item.ElapsedMilliseconds)),
            OracleCpuMs = MetricSummary.From(oracle.Select(static item => item.ProcessorMilliseconds)),
            CandidateCpuMs = MetricSummary.From(candidate.Select(static item => item.ProcessorMilliseconds)),
            OraclePeakWorkingSetBytes = MetricSummary.From(oracle.Select(static item => (double)item.PeakWorkingSetBytes)),
            CandidatePeakWorkingSetBytes = MetricSummary.From(candidate.Select(static item => (double)item.PeakWorkingSetBytes)),
            ElapsedRatio = MetricSummary.From(candidate.Select(static item => item.ElapsedMilliseconds)).Median /
                            MetricSummary.From(oracle.Select(static item => item.ElapsedMilliseconds)).Median,
            OutputFingerprint = oracle[0].OutputFingerprint,
            WorkMetrics = workMetrics,
        };
    }

    private static void PrintSummary(WorkloadSummary summary)
    {
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{summary.Name,-14} Go {summary.OracleElapsedMs.Median,8:F2} ms  C# {summary.CandidateElapsedMs.Median,8:F2} ms  ratio {summary.ElapsedRatio,5:F3}  RSS {summary.CandidatePeakWorkingSetBytes.Median / 1048576,6:F1} / {summary.OraclePeakWorkingSetBytes.Median / 1048576,6:F1} MiB"));
    }

    private static string NormalizeText(string text, string directory)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var normalizedDirectory = directory.Replace('\\', '/');
        text = text.Replace(directory, "<workspace>", StringComparison.OrdinalIgnoreCase)
            .Replace(normalizedDirectory, "<workspace>", StringComparison.OrdinalIgnoreCase);
        if (text.StartsWith("Version ", StringComparison.Ordinal))
        {
            text = "Version <compiler>" + text[(text.IndexOf('\n') is var newline && newline >= 0 ? newline : text.Length)..];
        }

        return text;
    }

    private static SortedDictionary<string, string> SnapshotArtifacts(string outputDirectory)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(outputDirectory))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tsbuildinfo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(outputDirectory, file).Replace('\\', '/');
            result[relative] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        }

        return result;
    }

    private static bool ArtifactsEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static string ComputeFingerprint(int exitCode, string stdout, string stderr, IReadOnlyDictionary<string, string> artifacts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(exitCode.ToString(CultureInfo.InvariantCulture)));
        hash.AppendData(Encoding.UTF8.GetBytes(stdout));
        hash.AppendData(Encoding.UTF8.GetBytes(stderr));
        foreach (var artifact in artifacts)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(artifact.Key));
            hash.AppendData(Encoding.UTF8.GetBytes(artifact.Value));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void PrintHelp()
    {
        Console.WriteLine("TypeScriptCS differential performance harness");
        Console.WriteLine();
        Console.WriteLine("Performance:");
        Console.WriteLine("  tscs-harness --oracle <tsgo> --candidate <tscs> [options]");
        Console.WriteLine("  --samples <n>   Measured paired samples (default 5).");
        Console.WriteLine("  --warmups <n>   Unrecorded warmup pairs (default 3).");
        Console.WriteLine("  --output <dir>  Fixture, raw artifact, and summary directory.");
        Console.WriteLine("  --filter <re>   Workload regex (version, medium, declarations, huge-file).");
        Console.WriteLine("  --server-gc     Request Server GC from .NET executables.");
        Console.WriteLine("  --candidate-dotnet  Run --candidate as a managed DLL with dotnet.");
        Console.WriteLine();
        Console.WriteLine("Robustness:");
        Console.WriteLine("  tscs-harness robustness --oracle <tsgo> --candidate <tscs> [options]");
        Console.WriteLine("  --profile <sample|full>  Deterministic corpus subset (default full).");
        Console.WriteLine("  --seed <n>              Corpus seed in decimal or 0x form (default 20261225).");
        Console.WriteLine("  --timeout-ms <n>        Per-process timeout (default 10000).");
        Console.WriteLine("  --max-runtime-ms <n>    Overall runtime budget; 0 disables (default 60000).");
        Console.WriteLine("  --filter <re>           Robustness case-ID regex.");
        Console.WriteLine("  --output <dir>          Generated corpus and robustness.json directory.");
        Console.WriteLine("  --candidate-dotnet      Run --candidate as a managed DLL with dotnet.");
    }
}

internal sealed class HarnessOptions
{
    public required string OracleExecutable { get; init; }
    public required string CandidateExecutable { get; init; }
    public required string OutputDirectory { get; init; }
    public int Samples { get; init; } = 5;
    public int Warmups { get; init; } = 3;
    public bool ServerGc { get; init; }
    public bool CandidateUsesDotnet { get; init; }
    public Regex Filter { get; init; } = new(".*", RegexOptions.CultureInvariant);

    public static HarnessOptions Parse(string[] args)
    {
        string? oracle = null;
        string? candidate = null;
        var output = Path.Combine(Environment.CurrentDirectory, "artifacts", "harness");
        var samples = 5;
        var warmups = 3;
        var serverGc = false;
        var candidateUsesDotnet = false;
        var filter = new Regex(".*", RegexOptions.CultureInvariant);
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            switch (argument)
            {
                case "--oracle":
                    oracle = TakeValue(args, ref i, argument);
                    break;
                case "--candidate":
                    candidate = TakeValue(args, ref i, argument);
                    break;
                case "--output":
                    output = TakeValue(args, ref i, argument);
                    break;
                case "--samples":
                    samples = int.Parse(TakeValue(args, ref i, argument), CultureInfo.InvariantCulture);
                    break;
                case "--warmups":
                    warmups = int.Parse(TakeValue(args, ref i, argument), CultureInfo.InvariantCulture);
                    break;
                case "--filter":
                    filter = new Regex(TakeValue(args, ref i, argument), RegexOptions.CultureInvariant);
                    break;
                case "--server-gc":
                    serverGc = true;
                    break;
                case "--candidate-dotnet":
                    candidateUsesDotnet = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{argument}'.");
            }
        }

        if (oracle is null || candidate is null)
        {
            throw new ArgumentException("--oracle and --candidate are required.");
        }

        if (samples <= 0 || warmups < 0)
        {
            throw new ArgumentException("--samples must be positive and --warmups must be non-negative.");
        }

        return new HarnessOptions
        {
            OracleExecutable = Path.GetFullPath(oracle),
            CandidateExecutable = Path.GetFullPath(candidate),
            OutputDirectory = Path.GetFullPath(output),
            Samples = samples,
            Warmups = warmups,
            ServerGc = serverGc,
            CandidateUsesDotnet = candidateUsesDotnet,
            Filter = filter,
        };
    }

    private static string TakeValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Option '{option}' expects a value.");
        }

        return args[++index];
    }
}

internal sealed record Workload(string Name, string[] Arguments, int MediumFileCount, bool IncludeGeneric, int HugeFileLines)
{
    public static readonly Workload[] All =
    [
        new("version", ["--version"], 0, false, 0),
        new("medium", ["--project", ".", "--pretty", "false"], 64, false, 0),
        new("declarations", ["--project", ".", "--pretty", "false"], 64, true, 0),
        new("huge-file", ["--project", ".", "--pretty", "false"], 0, false, 16384),
    ];
}

internal static class FixtureBuilder
{
    public static void Prepare(Workload workload, string root)
    {
        Directory.CreateDirectory(root);
        if (workload.Name == "version")
        {
            Directory.CreateDirectory(Path.Combine(root, "oracle"));
            Directory.CreateDirectory(Path.Combine(root, "candidate"));
            return;
        }

        foreach (var backend in new[] { "oracle", "candidate" })
        {
            var directory = Path.Combine(root, backend);
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            var emitDeclarationOnly = workload.Name == "declarations";
            var config = new FixtureConfig
            {
                CompilerOptions = new FixtureCompilerOptions
                {
                    Target = "es2022",
                    Module = "esnext",
                    ModuleResolution = "bundler",
                    Lib = ["es5"],
                    Strict = true,
                    SkipLibCheck = true,
                    Declaration = true,
                    EmitDeclarationOnly = emitDeclarationOnly ? true : null,
                    RootDir = "src",
                    OutDir = "out",
                },
                Include = ["src/**/*.ts"],
            };
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(config, FixtureJsonContext.Default.FixtureConfig),
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(directory, "package.json"), "{\"private\":true,\"type\":\"module\"}", new UTF8Encoding(false));
            if (workload.MediumFileCount > 0)
            {
                for (var file = 0; file < workload.MediumFileCount; file++)
                {
                    var builder = new StringBuilder();
                    for (var item = 0; item < 24; item++)
                    {
                        builder.Append(CultureInfo.InvariantCulture, $"export interface Item{item} {{ name: string; count: number; values: readonly number[] }}\n");
                        builder.Append(CultureInfo.InvariantCulture, $"export const value{item}: Item{item} = {{ name: '日本語😀', count: {item}, values: [1, 2, 3] }};\n");
                    }

                    File.WriteAllText(Path.Combine(directory, "src", $"f{file}.ts"), builder.ToString(), new UTF8Encoding(false));
                }
            }

            if (workload.IncludeGeneric)
            {
                File.WriteAllText(
                    Path.Combine(directory, "src", "generic.ts"),
                    "export type Flatten<T> = T extends readonly (infer U)[] ? Flatten<U> : T;\n" +
                    "export type Values<T> = { [K in keyof T]: { key: K; value: Flatten<T[K]> } }[keyof T];\n" +
                    "export type Model = Values<{ a: number[]; b: string[][]; c: { x: boolean } }>;\n",
                    new UTF8Encoding(false));
            }

            if (workload.HugeFileLines > 0)
            {
                var builder = new StringBuilder(workload.HugeFileLines * 120);
                for (var index = 0; index < workload.HugeFileLines; index++)
                {
                    builder.Append(CultureInfo.InvariantCulture, $"export const value{index}: {{ count: number; text: string }} = {{ count: {index}, text: '日本語😀' }};\n");
                }

                File.WriteAllText(Path.Combine(directory, "src", "index.ts"), builder.ToString(), new UTF8Encoding(false));
            }
        }
    }
}

internal sealed class RunObservation
{
    public required string Backend { get; init; }
    public required int ExitCode { get; init; }
    public required double ElapsedMilliseconds { get; init; }
    public required double ProcessorMilliseconds { get; init; }
    public required long PeakWorkingSetBytes { get; init; }
    public required string StandardOutput { get; init; }
    public required string StandardError { get; init; }
    public required SortedDictionary<string, string> Artifacts { get; init; }
    public required string OutputFingerprint { get; init; }
}

internal sealed class HarnessReport
{
    public required DateTimeOffset TimestampUtc { get; init; }
    public required string OracleExecutable { get; init; }
    public required string CandidateExecutable { get; init; }
    public required long OracleExecutableBytes { get; init; }
    public required long CandidateExecutableBytes { get; init; }
    public required string OracleExecutableSha256 { get; init; }
    public required string CandidateExecutableSha256 { get; init; }
    public required string OraclePayloadDigest { get; init; }
    public required string CandidatePayloadDigest { get; init; }
    public required List<RobustnessPayloadEntry> OraclePayload { get; init; }
    public required List<RobustnessPayloadEntry> CandidatePayload { get; init; }
    public required bool OraclePayloadUnchangedDuringRun { get; init; }
    public required bool CandidatePayloadUnchangedDuringRun { get; init; }
    public required int Samples { get; init; }
    public required int Warmups { get; init; }
    public required bool ServerGc { get; init; }
    public required bool CandidateUsesDotnet { get; init; }
    public required MachineInfo Machine { get; init; }
    public required List<WorkloadSummary> Workloads { get; init; }
    public required NoiseControlSummary NoiseControl { get; init; }
}

internal sealed class NoiseControlSummary
{
    public required NoiseGroupSummary Version { get; init; }
    public required NoiseGroupSummary Medium { get; init; }
}

internal sealed class NoiseGroupSummary
{
    public required int Samples { get; init; }
    public required double P95RelativeDifference { get; init; }
    public required double MedianRelativeDifference { get; init; }
    public required double MedianAbsoluteDifferenceMs { get; init; }
    public required double MaxAbsoluteDifferenceMs { get; init; }
}

internal sealed class MachineInfo
{
    public required string MachineName { get; init; }
    public required string OperatingSystem { get; init; }
    public required string ProcessArchitecture { get; init; }
    public required int LogicalProcessorCount { get; init; }
    public required string DotnetVersion { get; init; }
}

internal sealed class WorkloadSummary
{
    public required string Name { get; init; }
    public required MetricSummary OracleElapsedMs { get; init; }
    public required MetricSummary CandidateElapsedMs { get; init; }
    public required MetricSummary OracleCpuMs { get; init; }
    public required MetricSummary CandidateCpuMs { get; init; }
    public required MetricSummary OraclePeakWorkingSetBytes { get; init; }
    public required MetricSummary CandidatePeakWorkingSetBytes { get; init; }
    public required double ElapsedRatio { get; init; }
    public required string OutputFingerprint { get; init; }
    public WorkMetricsSummary? WorkMetrics { get; init; }
}

internal sealed class WorkMetricsSummary
{
    public required int Modules { get; init; }
    public required int Libraries { get; init; }
    public required int TopLevelStatements { get; init; }
    public required int TypeSymbols { get; init; }
    public required int ValueSymbols { get; init; }
    public required int Diagnostics { get; init; }
    public required int EmittedFiles { get; init; }
}

internal sealed class MetricSummary
{
    public required double Median { get; init; }
    public required double Mean { get; init; }
    public required double Min { get; init; }
    public required double Max { get; init; }

    public static MetricSummary From(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            throw new ArgumentException("At least one value is required.", nameof(values));
        }

        var middle = sorted.Length / 2;
        var median = (sorted.Length & 1) == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        return new MetricSummary
        {
            Median = median,
            Mean = sorted.Average(),
            Min = sorted[0],
            Max = sorted[^1],
        };
    }
}

internal sealed class FixtureConfig
{
    public required FixtureCompilerOptions CompilerOptions { get; init; }
    public required string[] Include { get; init; }
}

internal sealed class FixtureCompilerOptions
{
    public required string Target { get; init; }
    public required string Module { get; init; }
    public required string ModuleResolution { get; init; }
    public required string[] Lib { get; init; }
    public required bool Strict { get; init; }
    public required bool SkipLibCheck { get; init; }
    public required bool Declaration { get; init; }
    public bool? EmitDeclarationOnly { get; init; }
    public required string RootDir { get; init; }
    public required string OutDir { get; init; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true)]
[JsonSerializable(typeof(HarnessReport))]
[JsonSerializable(typeof(FixtureConfig))]
internal sealed partial class HarnessJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FixtureConfig))]
internal sealed partial class FixtureJsonContext : JsonSerializerContext;

internal static class WindowsProcessMetrics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    public static long GetPeakWorkingSet(nint processHandle)
    {
        var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        if (!GetProcessMemoryInfo(processHandle, ref counters, counters.Size))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        return checked((long)counters.PeakWorkingSetSize);
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(nint process, ref ProcessMemoryCounters counters, uint size);
}
