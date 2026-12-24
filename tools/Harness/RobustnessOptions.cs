using System.Globalization;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Harness;

internal enum RobustnessProfile
{
    Sample,
    Full,
}

internal sealed class RobustnessOptions
{
    public const uint DefaultSeed = 20261225u;
    public const int DefaultTimeoutMs = 10_000;
    public const int DefaultMaxRuntimeMs = 60_000;

    public required string OracleExecutable { get; init; }
    public required string CandidateExecutable { get; init; }
    public required string OutputDirectory { get; init; }
    public RobustnessProfile Profile { get; init; } = RobustnessProfile.Full;
    public uint Seed { get; init; } = DefaultSeed;
    public int TimeoutMs { get; init; } = DefaultTimeoutMs;
    public int MaxRuntimeMs { get; init; } = DefaultMaxRuntimeMs;
    public bool CandidateUsesDotnet { get; init; }
    public Regex Filter { get; init; } = new(".*", RegexOptions.CultureInvariant);

    public static RobustnessOptions Parse(string[] args)
    {
        string? oracle = null;
        string? candidate = null;
        var output = Path.Combine(Environment.CurrentDirectory, "artifacts", "harness-robustness");
        var profile = RobustnessProfile.Full;
        var seed = DefaultSeed;
        var timeoutMs = DefaultTimeoutMs;
        var maxRuntimeMs = DefaultMaxRuntimeMs;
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
                case "--profile":
                    profile = TakeValue(args, ref i, argument).ToLowerInvariant() switch
                    {
                        "sample" => RobustnessProfile.Sample,
                        "full" => RobustnessProfile.Full,
                        var value => throw new ArgumentException($"Unknown robustness profile '{value}'. Use 'sample' or 'full'."),
                    };
                    break;
                case "--seed":
                    seed = ParseSeed(TakeValue(args, ref i, argument));
                    break;
                case "--timeout-ms":
                    timeoutMs = ParseInteger(TakeValue(args, ref i, argument), argument);
                    break;
                case "--max-runtime-ms":
                    maxRuntimeMs = ParseInteger(TakeValue(args, ref i, argument), argument);
                    break;
                case "--filter":
                    filter = new Regex(TakeValue(args, ref i, argument), RegexOptions.CultureInvariant);
                    break;
                case "--candidate-dotnet":
                    candidateUsesDotnet = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown robustness option '{argument}'.");
            }
        }

        if (oracle is null || candidate is null)
        {
            throw new ArgumentException("--oracle and --candidate are required.");
        }

        if (timeoutMs <= 0)
        {
            throw new ArgumentException("--timeout-ms must be positive.");
        }

        if (maxRuntimeMs < 0)
        {
            throw new ArgumentException("--max-runtime-ms must be non-negative.");
        }

        return new RobustnessOptions
        {
            OracleExecutable = Path.GetFullPath(oracle),
            CandidateExecutable = Path.GetFullPath(candidate),
            OutputDirectory = Path.GetFullPath(output),
            Profile = profile,
            Seed = seed,
            TimeoutMs = timeoutMs,
            MaxRuntimeMs = maxRuntimeMs,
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

    private static int ParseInteger(string value, string option)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new ArgumentException($"Option '{option}' expects an integer value, got '{value}'.");
        }

        return parsed;
    }

    private static uint ParseSeed(string value)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (uint.TryParse(value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexSeed))
            {
                return hexSeed;
            }
        }
        else if (uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var decimalSeed))
        {
            return decimalSeed;
        }

        throw new ArgumentException($"Option '--seed' expects an unsigned 32-bit integer, got '{value}'.");
    }
}

