using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Conformance;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "run" => await RunCommandAsync(args[1..]),
                "inventory" => RunInventoryCommand(args[1..]),
                "baseline" => RunBaselineCommand(args[1..]),
                "selfcheck" => RunSelfCheckCommand(args[1..]),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'. Use 'run', 'inventory', 'baseline', or 'selfcheck'."),
            };
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 2;
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 2;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"fatal: {exception}");
            return 3;
        }
    }

    private static async Task<int> RunCommandAsync(string[] args)
    {
        var options = ParseRunOptions(args);
        if (!File.Exists(options.OraclePath))
        {
            throw new ArgumentException($"Oracle executable not found: {options.OraclePath}. Run eng/bootstrap-oracle.ps1 first.");
        }

        if (!File.Exists(options.CandidatePath))
        {
            throw new ArgumentException($"Candidate executable not found: {options.CandidatePath}. Build or publish the CLI first.");
        }

        var provenance = ProvenanceReader.Read(options.UpstreamRoot, options.LockPath);
        var manifest = ManifestLoader.Load(options.ManifestPath, options.TypeScriptSubmoduleRoot);
        var runner = new ConformanceRunner(
            new ConformanceRunOptions
            {
                ManifestPath = options.ManifestPath,
                UpstreamRoot = options.UpstreamRoot,
                TypeScriptSubmoduleRoot = options.TypeScriptSubmoduleRoot,
                LockPath = options.LockPath,
                OraclePath = options.OraclePath,
                CandidatePath = options.CandidatePath,
                OutputRoot = options.OutputRoot,
                BaselinePath = options.BaselinePath,
                GateBaselinePath = options.GateBaselinePath,
                Gate = options.Gate,
                Filter = options.Filter,
                FilterPattern = options.FilterPattern,
                TimeoutMs = options.TimeoutMs,
            },
            manifest,
            provenance);
        var outcome = await runner.RunAsync();
        PrintRunOutcome(outcome);
        return ResolveRunExitCode(options.Gate, outcome.Gate, options.FailOnFailure, outcome.Summary.Scope.FailedCount);
    }

    internal static int ResolveRunExitCode(
        bool gateEnabled,
        RegressionGateReport? gate,
        bool failOnFailure,
        int failedCount)
    {
        if (gateEnabled && gate is { Passed: false })
        {
            return 1;
        }

        if (failOnFailure && failedCount > 0)
        {
            return 1;
        }

        return 0;
    }

    private static int RunSelfCheckCommand(string[] args)
    {
        if (args.Length == 0)
        {
            return SelfCheckRunner.Run();
        }

        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        throw new ArgumentException("selfcheck does not accept options.");
    }

    private static int RunInventoryCommand(string[] args)
    {
        var options = ParseInventoryOptions(args);
        var provenance = ProvenanceReader.Read(options.UpstreamRoot, options.LockPath);
        var manifest = ManifestLoader.Load(options.ManifestPath, options.TypeScriptSubmoduleRoot);
        var report = InventoryBuilder.Build(provenance, manifest);
        var outputRoot = Path.GetFullPath(options.OutputRoot);
        Directory.CreateDirectory(outputRoot);
        var path = Path.Combine(outputRoot, "inventory.json");
        JsonIo.WriteJson(path, report);
        PrintInventory(report, path);
        return 0;
    }

    private static int RunBaselineCommand(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        var options = ParseBaselineOptions(args);
        if (!File.Exists(options.ResultsPath))
        {
            throw new ArgumentException($"Results report not found: {options.ResultsPath}");
        }

        if (!File.Exists(options.ManifestPath))
        {
            throw new ArgumentException($"Manifest not found: {options.ManifestPath}");
        }

        ResultsReport? results;
        try
        {
            results = JsonSerializer.Deserialize<ResultsReport>(
                File.ReadAllText(options.ResultsPath),
                JsonIo.CaseInsensitiveRead);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Failed to parse results report {options.ResultsPath}: {exception.Message}", exception);
        }

        if (results is null)
        {
            throw new InvalidOperationException($"Results report is empty: {options.ResultsPath}");
        }

        ConformanceManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ConformanceManifest>(
                File.ReadAllText(options.ManifestPath),
                JsonIo.Manifest);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Failed to parse manifest {options.ManifestPath}: {exception.Message}", exception);
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Name))
        {
            throw new InvalidOperationException($"Manifest has no name: {options.ManifestPath}");
        }

        var manifestSha256 = PathUtil.FileSha256(options.ManifestPath);
        if (!string.IsNullOrWhiteSpace(results.ManifestSha256) &&
            !string.Equals(results.ManifestSha256, manifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Results report manifestSha256 {results.ManifestSha256} does not match manifest file {manifestSha256}.");
        }

        var baseline = BaselineBuilder.BuildFromResults(
            results,
            manifest.Name,
            options.Name,
            manifestSha256,
            options.SourceReport);
        var outcomes = BaselineLoader.ValidateAndNormalize(baseline, "<generated>");
        JsonIo.WriteJson(options.OutputPath, baseline);

        var passed = outcomes.Values.Count(static item => item.Status == "pass");
        var failed = outcomes.Values.Count(static item => item.Status == "fail");
        var skipped = outcomes.Values.Count(static item => item.Status == "skip");
        var candidatePassed = outcomes.Values.Count(static item => item.CandidateStatus == "pass");
        var candidateFailed = outcomes.Values.Count(static item => item.CandidateStatus == "fail");
        var oracleDiscrepancies = outcomes.Values.Count(static item => item.OracleDiscrepancyChecks.Count > 0);
        Console.WriteLine("TypeScriptCS conformance baseline");
        Console.WriteLine($"Name: {baseline.Name} (manifest: {baseline.ManifestName}, sha256 {manifestSha256[..12]})");
        Console.WriteLine(
            $"Cases: {outcomes.Count} — {passed} passed, {failed} failed, {skipped} skipped; " +
            $"candidate {candidatePassed} passed, {candidateFailed} failed; oracle discrepancies {oracleDiscrepancies}");
        Console.WriteLine($"Baseline: {PathUtil.ToSlash(options.OutputPath)}");
        return 0;
    }

    private static RunOptions ParseRunOptions(string[] args)
    {
        var defaults = DefaultPaths();
        var manifest = defaults.Manifest;
        var upstream = defaults.Upstream;
        var lockPath = defaults.LockPath;
        var oracle = defaults.Oracle;
        var candidate = defaults.Candidate;
        var output = defaults.Output;
        var baseline = DefaultBaseline();
        var baselineExplicit = false;
        var gate = false;
        string? gateBaseline = null;
        var gateBaselineExplicit = false;
        var timeoutMs = 15000;
        string? filterPattern = null;
        var failOnFailure = false;
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--manifest":
                    manifest = TakeValue(args, ref index, argument);
                    break;
                case "--upstream":
                    upstream = TakeValue(args, ref index, argument);
                    break;
                case "--lock":
                    lockPath = TakeValue(args, ref index, argument);
                    break;
                case "--oracle":
                    oracle = TakeValue(args, ref index, argument);
                    break;
                case "--candidate":
                    candidate = TakeValue(args, ref index, argument);
                    break;
                case "--output":
                    output = TakeValue(args, ref index, argument);
                    break;
                case "--baseline":
                    baseline = TakeValue(args, ref index, argument);
                    baselineExplicit = true;
                    if (baseline.Length == 0)
                    {
                        baseline = null;
                    }

                    break;
                case "--no-baseline":
                    baseline = null;
                    break;
                case "--gate":
                case "--fail-on-regression":
                    gate = true;
                    break;
                case "--gate-baseline":
                    gateBaseline = TakeValue(args, ref index, argument);
                    gateBaselineExplicit = true;
                    if (gateBaseline.Length == 0)
                    {
                        throw new ArgumentException("--gate-baseline expects a non-empty path.");
                    }

                    break;
                case "--timeout-ms":
                    if (!int.TryParse(TakeValue(args, ref index, argument), NumberStyles.None, CultureInfo.InvariantCulture, out timeoutMs) ||
                        timeoutMs < 100)
                    {
                        throw new ArgumentException("--timeout-ms must be an integer of at least 100.");
                    }

                    break;
                case "--filter":
                    filterPattern = TakeValue(args, ref index, argument);
                    break;
                case "--fail-on-failure":
                    failOnFailure = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown run option '{argument}'.");
            }
        }

        Regex? filter = null;
        if (filterPattern is not null)
        {
            try
            {
                filter = new Regex(filterPattern, RegexOptions.CultureInvariant);
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"Invalid --filter regex: {exception.Message}");
            }
        }

        if (gateBaselineExplicit && !gate)
        {
            throw new ArgumentException("--gate-baseline requires --gate.");
        }

        if (gate)
        {
            if (!gateBaselineExplicit)
            {
                gateBaseline = baselineExplicit && baseline is not null
                    ? baseline
                    : DefaultGateBaseline();
            }

            if (gateBaseline is null)
            {
                throw new ArgumentException(
                    "--gate requires a conformance baseline. Provide --baseline or --gate-baseline, " +
                    "or run from the repository root so benchmarks/conformance/wave5-baseline.json is available.");
            }
        }

        var fullUpstream = Path.GetFullPath(upstream);
        var submoduleRelative = ReadSubmodulePath(lockPath);
        return new RunOptions
        {
            ManifestPath = Path.GetFullPath(manifest),
            UpstreamRoot = fullUpstream,
            TypeScriptSubmoduleRoot = Path.GetFullPath(Path.Combine(fullUpstream, submoduleRelative)),
            LockPath = Path.GetFullPath(lockPath),
            OraclePath = Path.GetFullPath(oracle),
            CandidatePath = Path.GetFullPath(candidate),
            OutputRoot = Path.GetFullPath(output),
            BaselinePath = baseline is null ? null : Path.GetFullPath(baseline),
            GateBaselinePath = gateBaseline is null ? null : Path.GetFullPath(gateBaseline),
            Gate = gate,
            TimeoutMs = timeoutMs,
            FilterPattern = filterPattern,
            Filter = filter,
            FailOnFailure = failOnFailure,
        };
    }

    private static InventoryOptions ParseInventoryOptions(string[] args)
    {
        var defaults = DefaultPaths();
        var manifest = defaults.Manifest;
        var upstream = defaults.Upstream;
        var lockPath = defaults.LockPath;
        var output = defaults.Output;
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--manifest":
                    manifest = TakeValue(args, ref index, argument);
                    break;
                case "--upstream":
                    upstream = TakeValue(args, ref index, argument);
                    break;
                case "--lock":
                    lockPath = TakeValue(args, ref index, argument);
                    break;
                case "--output":
                    output = TakeValue(args, ref index, argument);
                    break;
                default:
                    throw new ArgumentException($"Unknown inventory option '{argument}'.");
            }
        }

        var fullUpstream = Path.GetFullPath(upstream);
        var submoduleRelative = ReadSubmodulePath(lockPath);
        return new InventoryOptions
        {
            ManifestPath = Path.GetFullPath(manifest),
            UpstreamRoot = fullUpstream,
            TypeScriptSubmoduleRoot = Path.GetFullPath(Path.Combine(fullUpstream, submoduleRelative)),
            LockPath = Path.GetFullPath(lockPath),
            OutputRoot = Path.GetFullPath(output),
        };
    }

    private static BaselineOptions ParseBaselineOptions(string[] args)
    {
        string? results = null;
        string? manifest = null;
        string? output = null;
        string? name = null;
        string? sourceReport = null;
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--results":
                    results = TakeValue(args, ref index, argument);
                    break;
                case "--manifest":
                    manifest = TakeValue(args, ref index, argument);
                    break;
                case "--output":
                    output = TakeValue(args, ref index, argument);
                    break;
                case "--name":
                    name = TakeValue(args, ref index, argument);
                    break;
                case "--source-report":
                    sourceReport = TakeValue(args, ref index, argument);
                    break;
                case "--help":
                case "-h":
                    throw new ArgumentException("Use 'tscs-conformance baseline --help' for baseline usage.");
                default:
                    throw new ArgumentException($"Unknown baseline option '{argument}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(results))
        {
            throw new ArgumentException("baseline requires --results <path>.");
        }

        if (string.IsNullOrWhiteSpace(manifest))
        {
            throw new ArgumentException("baseline requires --manifest <path>.");
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            throw new ArgumentException("baseline requires --output <path>.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("baseline requires --name <name>.");
        }

        return new BaselineOptions
        {
            ResultsPath = Path.GetFullPath(results),
            ManifestPath = Path.GetFullPath(manifest),
            OutputPath = Path.GetFullPath(output),
            Name = name.Trim(),
            SourceReport = string.IsNullOrWhiteSpace(sourceReport) ? null : sourceReport.Trim(),
        };
    }

    private static string ReadSubmodulePath(string lockPath)
    {
        var fullLockPath = Path.GetFullPath(lockPath);
        if (!File.Exists(fullLockPath))
        {
            throw new ArgumentException($"Upstream lock file not found: {fullLockPath}");
        }

        var lockFile = System.Text.Json.JsonSerializer.Deserialize<UpstreamLockFile>(File.ReadAllText(fullLockPath));
        return lockFile?.Upstream?.Submodule?.Path ?? "_submodules/TypeScript";
    }

    private static (string Manifest, string Upstream, string LockPath, string Oracle, string Candidate, string Output) DefaultPaths()
    {
        var root = Environment.CurrentDirectory;
        return (
            Path.Combine(root, "benchmarks", "conformance", "manifest.json"),
            Path.Combine(root, ".reference", "typescript-go"),
            Path.Combine(root, "upstream.lock.json"),
            Path.Combine(root, "artifacts", "tools", "tsgo.exe"),
            Path.Combine(root, "src", "TypeScriptCS.Cli", "bin", "Release", "net11.0", "tscs.exe"),
            Path.Combine(root, "artifacts", "conformance", "latest"));
    }

    private static string? DefaultBaseline()
    {
        var path = Path.Combine(Environment.CurrentDirectory, "benchmarks", "conformance", "wave1-baseline.json");
        return File.Exists(path) ? path : null;
    }

    private static string? DefaultGateBaseline()
    {
        foreach (var fileName in new[] { "wave6-baseline.json", "wave5-baseline.json", "wave4-baseline.json" })
        {
            var path = Path.Combine(Environment.CurrentDirectory, "benchmarks", "conformance", fileName);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return DefaultBaseline();
    }

    private static string TakeValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Option '{option}' expects a value.");
        }

        return args[++index];
    }

    private static void PrintRunOutcome(ConformanceRunOutcome outcome)
    {
        var summary = outcome.Summary;
        var scope = summary.Scope;
        Console.WriteLine("TypeScriptCS differential conformance");
        Console.WriteLine($"Upstream: {summary.Upstream.UpstreamCommit ?? "<unknown>"} (TypeScript {summary.Upstream.TypeScriptSubmoduleCommit ?? "<unknown>"})");
        Console.WriteLine(
            $"Official inventory: {outcome.Inventory.Official.TotalCases} cases " +
            $"(compiler {outcome.Inventory.Official.BySuite.GetValueOrDefault("compiler")}, " +
            $"conformance {outcome.Inventory.Official.BySuite.GetValueOrDefault("conformance")})");
        Console.WriteLine(
            $"Manifest: {summary.ManifestName} ({scope.SelectedManifestCaseCount}/{scope.ManifestCaseCount} source cases, " +
            $"{scope.ExpandedConfigurationCount} configurations)");
        Console.WriteLine();
        foreach (var result in outcome.Results.Cases)
        {
            var label = result.Status.ToUpperInvariant();
            if (result.Status == "skip")
            {
                Console.WriteLine($"[{label}] {result.Id}: {result.Skip?.Code} — {PathUtil.Truncate(result.Skip?.Detail ?? string.Empty, 180)}");
            }
            else if (result.Status == "pass")
            {
                var timing = result.Oracle is null || result.Candidate is null
                    ? string.Empty
                    : string.Create(CultureInfo.InvariantCulture, $" (oracle {result.Oracle.DurationMs:F1} ms, candidate {result.Candidate.DurationMs:F1} ms)");
                Console.WriteLine($"[{label}] {result.Id}{timing}");
            }
            else
            {
                Console.WriteLine($"[{label}] {result.Id}: {string.Join(", ", result.Reasons)}");
            }
        }

        Console.WriteLine();
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Summary: {scope.ExpandedConfigurationCount} configurations — {scope.PassedCount} passed, " +
                $"{scope.FailedCount} failed, {scope.SkippedCount} skipped; executed pass rate " +
                $"{(scope.PassRateOfExecuted is null ? "n/a" : scope.PassRateOfExecuted.Value.ToString("P1", CultureInfo.InvariantCulture))}"));
        if (summary.SkipReasons.Count > 0)
        {
            Console.WriteLine("Skips: " + string.Join(", ", summary.SkipReasons.Select(pair => $"{pair.Key}={pair.Value}")));
        }

        if (summary.FailedChecks.Count > 0)
        {
            Console.WriteLine("Failed checks: " + string.Join(", ", summary.FailedChecks.Select(pair => $"{pair.Key}={pair.Value}")));
        }

        if (summary.TriageGroups.Count > 0)
        {
            Console.WriteLine("Triage groups:");
            foreach (var group in summary.TriageGroups.Take(12))
            {
                var code = group.PrimaryCode is null
                    ? string.Empty
                    : group.PrimaryCodeDirection is null
                        ? $" [{group.PrimaryCode}]"
                        : $" [{group.PrimaryCodeDirection} {group.PrimaryCode}]";
                var sample = string.Join(", ", group.CaseIds.Take(4));
                var more = group.CaseIds.Count > 4 ? $", +{group.CaseIds.Count - 4} more" : string.Empty;
                Console.WriteLine($"  {group.Count,3}  {group.Cluster}{code}: {sample}{more}");
            }
        }

        if (summary.OracleDiscrepancies.Count > 0)
        {
            Console.WriteLine("Oracle-vs-official discrepancies: " + string.Join(
                ", ",
                summary.OracleDiscrepancies.Select(item => $"{item.Id} ({string.Join("+", item.FailedChecks)})")));
        }

        if (summary.Comparison is not null)
        {
            var comparison = summary.Comparison;
            static string Rate(double? rate) => rate is null ? "n/a" : rate.Value.ToString("P1", CultureInfo.InvariantCulture);
            static string Delta(double? delta) => delta is null
                ? "n/a"
                : delta.Value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " pp";
            Console.WriteLine($"Baseline comparison ({comparison.BaselineName}{(comparison.Filtered ? "; filtered selection" : string.Empty)}):");
            Console.WriteLine(
                $"  baseline: {comparison.Baseline.Passed} passed, {comparison.Baseline.Failed} failed, {comparison.Baseline.Skipped} skipped " +
                $"({comparison.Baseline.Executed}/{comparison.Baseline.Configurations} executed; {Rate(comparison.BaselineExecutedPassRate)} of executed)");
            Console.WriteLine(
                $"  current:  {comparison.Current.Passed} passed, {comparison.Current.Failed} failed, {comparison.Current.Skipped} skipped " +
                $"({comparison.Current.Executed}/{comparison.Current.Configurations} executed; {Rate(comparison.CurrentExecutedPassRate)} of executed)");
            Console.WriteLine(
                $"  wave-1 cohort in current: {comparison.BaselineCohortInCurrent.Passed} passed, {comparison.BaselineCohortInCurrent.Failed} failed, {comparison.BaselineCohortInCurrent.Skipped} skipped " +
                $"({comparison.BaselineCohortInCurrent.Executed}/{comparison.BaselineCohortInCurrent.Configurations} executed; {Rate(comparison.BaselineCohortExecutedPassRate)} of executed) vs " +
                $"matched baseline {comparison.MatchedBaseline.Passed}/{comparison.MatchedBaseline.Executed} executed passed ({Rate(comparison.MatchedBaselineExecutedPassRate)}); delta {Delta(comparison.CohortExecutedPassRateDeltaPoints)}");
            Console.WriteLine(
                $"  new cohort in current: {comparison.NewCohortInCurrent.Passed} passed, {comparison.NewCohortInCurrent.Failed} failed, {comparison.NewCohortInCurrent.Skipped} skipped " +
                $"({comparison.NewCohortInCurrent.Executed}/{comparison.NewCohortInCurrent.Configurations} executed; {Rate(comparison.NewCohortExecutedPassRate)} of executed); " +
                $"added {comparison.AddedConfigurationCount}, removed {(comparison.RemovedConfigurationCount?.ToString(CultureInfo.InvariantCulture) ?? "n/a")}");
            Console.WriteLine(
                $"  changes: newly fixed {comparison.NewlyFixedCount}, newly passing after skip {comparison.NewlyPassingAfterSkipCount}, " +
                $"newly executed {comparison.NewlyExecutedCount}, regressions {comparison.RegressionCount}, newly skipped {comparison.NewlySkippedCount}");
            if (comparison.NewlyPassedClusters.Count > 0)
            {
                Console.WriteLine("  newly passed clusters: " + string.Join(", ", comparison.NewlyPassedClusters.Select(cluster => $"{cluster.Cluster}={cluster.Count}")));
            }

            if (comparison.RegressionClusters.Count > 0)
            {
                Console.WriteLine("  regression clusters: " + string.Join(", ", comparison.RegressionClusters.Select(cluster => $"{cluster.Cluster}={cluster.Count}")));
            }
        }

        if (outcome.Gate is not null)
        {
            PrintGateOutcome(outcome.Gate);
        }

        Console.WriteLine($"Reports: {summary.Reports.Summary}");
        if (summary.Reports.Comparison is not null)
        {
            Console.WriteLine($"Comparison: {summary.Reports.Comparison}");
        }

        if (summary.Reports.Gate is not null)
        {
            Console.WriteLine($"Gate: {summary.Reports.Gate}");
        }
    }

    private static void PrintGateOutcome(RegressionGateReport gate)
    {
        static string ShortHash(string hash) => hash.Length <= 12 ? hash : hash[..12];
        Console.WriteLine(
            $"Regression gate ({gate.Verdict.ToUpperInvariant()}) vs {gate.BaselineName} " +
            $"[schema {gate.BaselineSchemaVersion}, sha256 {ShortHash(gate.BaselineSha256)}]:");
        Console.WriteLine(
            $"  scope: {gate.BaselineCasesInScope} baseline cases in scope, {gate.BaselineCasesOutOfScope} filtered out, " +
            $"{gate.AddedCaseCount} added{(gate.Filtered ? $"; filter '{gate.Filter}'" : string.Empty)}");
        Console.WriteLine(
            $"  violations: candidate regressions {gate.CandidateRegressionCount}, new skips {gate.NewSkipCount}, " +
            $"missing expected cases {gate.MissingExpectedCaseCount}, runner integrity failures {gate.RunnerIntegrityFailureCount}");
        Console.WriteLine(
            $"  allowed: fixed {gate.FixedCaseCount}, partial improvements {gate.PartialImprovementCount}, " +
            $"newly executed {gate.NewlyExecutedCount}");
        Console.WriteLine(
            $"  oracle-vs-official discrepancies retained separately: current {gate.OracleDiscrepancies.CurrentCount}, " +
            $"baseline {gate.OracleDiscrepancies.BaselineCount}, newly observed {gate.OracleDiscrepancies.NewlyObserved.Count}, " +
            $"resolved {gate.OracleDiscrepancies.Resolved.Count}, changed {gate.OracleDiscrepancies.Changed.Count}");
        if (gate.Warnings.Count > 0)
        {
            Console.WriteLine("  warnings: " + string.Join(", ", gate.Warnings));
        }

        if (gate.CandidateRegressions.Count > 0)
        {
            Console.WriteLine("  candidate regressions:");
            foreach (var violation in gate.CandidateRegressions.Take(30))
            {
                var newChecks = violation.NewFailedChecks.Count == 0
                    ? string.Empty
                    : $"; new failed checks: {string.Join(", ", violation.NewFailedChecks)}";
                var fixedChecks = violation.FixedFailedChecks.Count == 0
                    ? string.Empty
                    : $"; fixed checks: {string.Join(", ", violation.FixedFailedChecks)}";
                Console.WriteLine(
                    $"    {violation.Id}: candidate {violation.BaselineCandidateStatus} -> {violation.CurrentCandidateStatus}{newChecks}{fixedChecks}");
            }

            if (gate.CandidateRegressions.Count > 30)
            {
                Console.WriteLine($"    ... +{gate.CandidateRegressions.Count - 30} more in gate.json");
            }
        }

        if (gate.NewSkips.Count > 0)
        {
            Console.WriteLine("  new skips:");
            foreach (var violation in gate.NewSkips.Take(30))
            {
                Console.WriteLine(
                    $"    {violation.Id}: baseline {violation.BaselineStatus} -> skip ({violation.CurrentSkipCode ?? "no-code"})");
            }

            if (gate.NewSkips.Count > 30)
            {
                Console.WriteLine($"    ... +{gate.NewSkips.Count - 30} more in gate.json");
            }
        }

        if (gate.MissingExpectedCases.Count > 0)
        {
            Console.WriteLine("  missing expected cases:");
            foreach (var violation in gate.MissingExpectedCases.Take(30))
            {
                Console.WriteLine(
                    $"    {violation.Id}: baseline {violation.BaselineStatus} (manifest {violation.ManifestId ?? "unknown"}) missing from current results");
            }

            if (gate.MissingExpectedCases.Count > 30)
            {
                Console.WriteLine($"    ... +{gate.MissingExpectedCases.Count - 30} more in gate.json");
            }
        }

        if (gate.RunnerIntegrityFailures.Count > 0)
        {
            Console.WriteLine("  runner integrity failures:");
            foreach (var violation in gate.RunnerIntegrityFailures.Take(30))
            {
                Console.WriteLine($"    {violation.Id}: {string.Join(", ", violation.NewFailedChecks)}");
            }

            if (gate.RunnerIntegrityFailures.Count > 30)
            {
                Console.WriteLine($"    ... +{gate.RunnerIntegrityFailures.Count - 30} more in gate.json");
            }
        }

        if (gate.OracleDiscrepancies.NewlyObserved.Count > 0)
        {
            Console.WriteLine(
                "  oracle discrepancies newly observed (retained separately): " +
                string.Join(", ", gate.OracleDiscrepancies.NewlyObserved.Take(12).Select(static item => item.Id)) +
                (gate.OracleDiscrepancies.NewlyObserved.Count > 12 ? $", +{gate.OracleDiscrepancies.NewlyObserved.Count - 12} more" : string.Empty));
        }
    }

    private static void PrintInventory(InventoryReport report, string path)
    {
        Console.WriteLine("TypeScriptCS official conformance inventory");
        Console.WriteLine($"Upstream: {report.Upstream.UpstreamCommit ?? "<unknown>"} (TypeScript {report.Upstream.TypeScriptSubmoduleCommit ?? "<unknown>"})");
        Console.WriteLine($"Official cases: {report.Official.TotalCases}");
        Console.WriteLine("By suite: " + string.Join(", ", report.Official.BySuite.Select(pair => $"{pair.Key}={pair.Value}")));
        Console.WriteLine("By extension: " + string.Join(", ", report.Official.ByExtension.Select(pair => $"{pair.Key}={pair.Value}")));
        Console.WriteLine("Static classification: " + string.Join(", ", report.Official.StaticClassification.Select(pair => $"{pair.Key}={pair.Value}")));
        Console.WriteLine($"Manifest: {report.Manifest.CaseCount} cases, {report.Manifest.FoundInOfficialInventory} found in inventory");
        Console.WriteLine($"Report: {path}");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("TypeScriptCS manifest-driven differential conformance runner");
        Console.WriteLine();
        Console.WriteLine("tscs-conformance run [options]");
        Console.WriteLine("  --manifest <path>       Curated manifest (default benchmarks/conformance/manifest.json).");
        Console.WriteLine("  --upstream <path>       Pinned typescript-go checkout (default .reference/typescript-go).");
        Console.WriteLine("  --lock <path>           upstream.lock.json used for provenance checks.");
        Console.WriteLine("  --oracle <exe>          Pinned tsgo executable.");
        Console.WriteLine("  --candidate <exe>       Candidate tscs executable.");
        Console.WriteLine("  --output <dir>          Report and evidence directory.");
        Console.WriteLine("  --baseline <path>       Previous result baseline for comparison.json (default benchmarks/conformance/wave1-baseline.json).");
        Console.WriteLine("  --no-baseline           Disable baseline comparison output.");
        Console.WriteLine("  --gate                  Enable regression gate; compare normalized outcomes to the pinned gate baseline.");
        Console.WriteLine("  --gate-baseline <path>  Pinned gate baseline (default: explicit --baseline, else benchmarks/conformance/wave5-baseline.json, falling back to wave4/wave1).");
        Console.WriteLine("  --filter <regex>        Select manifest ids or source paths.");
        Console.WriteLine("  --timeout-ms <n>        Per-process timeout (default 15000).");
        Console.WriteLine("  --fail-on-failure       Return exit code 1 when any executed case fails.");
        Console.WriteLine();
        Console.WriteLine("tscs-conformance inventory [--manifest <path>] [--upstream <path>] [--lock <path>] [--output <dir>]");
        Console.WriteLine("tscs-conformance baseline --results <results.json> --manifest <manifest.json> --name <name> --output <baseline.json> [--source-report <text>]");
        Console.WriteLine("tscs-conformance selfcheck");
        Console.WriteLine();
        Console.WriteLine("Exit codes: 0 success / gate passed; 1 gate violation or --fail-on-failure; 2 usage, configuration, or baseline validation error; 3 fatal runner error.");
        Console.WriteLine("Regression gate violations: candidate regressions, new skips, missing expected cases, and runner integrity failures.");
        Console.WriteLine("Oracle-vs-official discrepancies are retained separately and do not fail the gate by themselves.");
    }

    private sealed class RunOptions
    {
        public required string ManifestPath { get; init; }
        public required string UpstreamRoot { get; init; }
        public required string TypeScriptSubmoduleRoot { get; init; }
        public required string LockPath { get; init; }
        public required string OraclePath { get; init; }
        public required string CandidatePath { get; init; }
        public required string OutputRoot { get; init; }
        public string? BaselinePath { get; init; }
        public string? GateBaselinePath { get; init; }
        public required bool Gate { get; init; }
        public required int TimeoutMs { get; init; }
        public string? FilterPattern { get; init; }
        public Regex? Filter { get; init; }
        public required bool FailOnFailure { get; init; }
    }

    private sealed class BaselineOptions
    {
        public required string ResultsPath { get; init; }
        public required string ManifestPath { get; init; }
        public required string OutputPath { get; init; }
        public required string Name { get; init; }
        public string? SourceReport { get; init; }
    }

    private sealed class InventoryOptions
    {
        public required string ManifestPath { get; init; }
        public required string UpstreamRoot { get; init; }
        public required string TypeScriptSubmoduleRoot { get; init; }
        public required string LockPath { get; init; }
        public required string OutputRoot { get; init; }
    }
}
