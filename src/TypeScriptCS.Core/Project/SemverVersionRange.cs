namespace TypeScriptCS.Project;

/// <summary>
/// Evaluates package.json version ranges against the pinned oracle's compiler version.
/// Ported from pinned typescript-go internal/semver/version.go and version_range.go
/// (npm range grammar: disjunctions, hyphen ranges, conjunctions, primitives, tilde, caret,
/// partial versions, wildcards, prerelease identifiers, and build metadata).
/// </summary>
internal static class SemverVersionRange
{
    // Provenance: pinned typescript-go internal/core/version.go declares version = "7.1.0-dev".
    private static readonly SemverVersion CurrentCompilerVersion = new(
        7,
        1,
        0,
        ["dev"],
        []);

    internal static bool IsSatisfiedByCurrentCompiler(string range)
    {
        if (range is null || !TryParseVersionRange(range, out var alternatives))
        {
            return false;
        }

        return TestDisjunction(alternatives, CurrentCompilerVersion);
    }

    private enum ComparatorOperator
    {
        LessThan,
        LessThanOrEqual,
        Equal,
        GreaterThanOrEqual,
        GreaterThan,
    }

    private readonly record struct SemverVersion(
        uint Major,
        uint Minor,
        uint Patch,
        IReadOnlyList<string> Prerelease,
        IReadOnlyList<string> Build)
    {
        public SemverVersion IncrementMajor() => new(unchecked(Major + 1), 0, 0, [], []);

        public SemverVersion IncrementMinor() => new(Major, unchecked(Minor + 1), 0, [], []);

        public SemverVersion IncrementPatch() => new(Major, Minor, unchecked(Patch + 1), [], []);

        public SemverVersion WithPrerelease(IReadOnlyList<string> prerelease) =>
            new(Major, Minor, Patch, prerelease, Build);
    }

    private readonly record struct VersionComparator(ComparatorOperator Operator, SemverVersion Operand);

    private readonly record struct PartialVersion(
        SemverVersion Version,
        string MajorText,
        string MinorText,
        string PatchText);

    private static bool TryParseVersionRange(string text, out List<VersionComparator[]> alternatives)
    {
        alternatives = [];

        var trimmed = TrimWhitespace(text);
        var ranges = trimmed.Split(["||"], StringSplitOptions.None);
        foreach (var rawRange in ranges)
        {
            var range = TrimWhitespace(rawRange);
            if (range.Length == 0)
            {
                continue;
            }

            var comparators = new List<VersionComparator>();
            var tokens = SplitRegexWhitespace(range);
            if (tokens.Length == 3 && tokens[1] == "-")
            {
                if (!TryParseHyphen(tokens[0], tokens[2], comparators))
                {
                    return false;
                }
            }
            else
            {
                foreach (var rawToken in tokens)
                {
                    if (!TryParseSimpleComparator(rawToken, comparators))
                    {
                        return false;
                    }
                }
            }

            alternatives.Add(comparators.ToArray());
        }

        return true;
    }

    private static bool TryParseHyphen(string left, string right, List<VersionComparator> comparators)
    {
        if (!TryParsePartial(left, out var leftPartial) ||
            !TryParsePartial(right, out var rightPartial))
        {
            return false;
        }

        if (!IsWildcard(leftPartial.MajorText))
        {
            comparators.Add(new VersionComparator(ComparatorOperator.GreaterThanOrEqual, leftPartial.Version));
        }

        if (!IsWildcard(rightPartial.MajorText))
        {
            ComparatorOperator op;
            var operand = rightPartial.Version;
            if (IsWildcard(rightPartial.MinorText))
            {
                operand = operand.IncrementMajor();
                op = ComparatorOperator.LessThan;
            }
            else if (IsWildcard(rightPartial.PatchText))
            {
                operand = operand.IncrementMinor();
                op = ComparatorOperator.LessThan;
            }
            else
            {
                op = ComparatorOperator.LessThanOrEqual;
            }

            comparators.Add(new VersionComparator(op, operand));
        }

        return true;
    }

    private static bool TryParseSimpleComparator(string token, List<VersionComparator> comparators)
    {
        var simple = TrimWhitespace(token);
        if (simple.Length == 0)
        {
            return false;
        }

        string op;
        if (simple.StartsWith("<=", StringComparison.Ordinal) ||
            simple.StartsWith(">=", StringComparison.Ordinal))
        {
            op = simple[..2];
        }
        else if (simple[0] is '<' or '>' or '=' or '~' or '^')
        {
            op = simple[..1];
        }
        else
        {
            op = string.Empty;
        }

        var partialText = simple[op.Length..];
        if (!IsValidPartialToken(partialText) ||
            !TryParseComparator(op, partialText, out var parsed))
        {
            return false;
        }

        comparators.AddRange(parsed);
        return true;
    }

    private static bool TryParseComparator(
        string op,
        string text,
        out VersionComparator[] comparators)
    {
        comparators = [];
        if (!TryParsePartial(text, out var partial))
        {
            return false;
        }

        if (IsWildcard(partial.MajorText))
        {
            if (op is "<" or ">")
            {
                comparators =
                [
                    new VersionComparator(
                        ComparatorOperator.LessThan,
                        new SemverVersion(0, 0, 0, ["0"], [])),
                ];
            }

            return true;
        }

        switch (op)
        {
            case "~":
            {
                var first = new VersionComparator(ComparatorOperator.GreaterThanOrEqual, partial.Version);
                var secondVersion = IsWildcard(partial.MinorText)
                    ? partial.Version.IncrementMajor()
                    : partial.Version.IncrementMinor();
                comparators =
                [
                    first,
                    new VersionComparator(ComparatorOperator.LessThan, secondVersion),
                ];
                return true;
            }
            case "^":
            {
                var first = new VersionComparator(ComparatorOperator.GreaterThanOrEqual, partial.Version);
                SemverVersion secondVersion;
                if (partial.Version.Major > 0 || IsWildcard(partial.MinorText))
                {
                    secondVersion = partial.Version.IncrementMajor();
                }
                else if (partial.Version.Minor > 0 || IsWildcard(partial.PatchText))
                {
                    secondVersion = partial.Version.IncrementMinor();
                }
                else
                {
                    secondVersion = partial.Version.IncrementPatch();
                }

                comparators =
                [
                    first,
                    new VersionComparator(ComparatorOperator.LessThan, secondVersion),
                ];
                return true;
            }
            case "<":
            case ">=":
            {
                var version = partial.Version;
                if (IsWildcard(partial.MinorText) || IsWildcard(partial.PatchText))
                {
                    version = version.WithPrerelease(["0"]);
                }

                comparators =
                [
                    new VersionComparator(
                        op == "<" ? ComparatorOperator.LessThan : ComparatorOperator.GreaterThanOrEqual,
                        version),
                ];
                return true;
            }
            case "<=":
            case ">":
            {
                var version = partial.Version;
                var comparatorOp = op == "<=" ? ComparatorOperator.LessThanOrEqual : ComparatorOperator.GreaterThan;
                if (IsWildcard(partial.MinorText))
                {
                    comparatorOp = op == "<=" ? ComparatorOperator.LessThan : ComparatorOperator.GreaterThanOrEqual;
                    version = version.IncrementMajor().WithPrerelease(["0"]);
                }
                else if (IsWildcard(partial.PatchText))
                {
                    comparatorOp = op == "<=" ? ComparatorOperator.LessThan : ComparatorOperator.GreaterThanOrEqual;
                    version = version.IncrementMinor().WithPrerelease(["0"]);
                }

                comparators = [new VersionComparator(comparatorOp, version)];
                return true;
            }
            case "":
            case "=":
            {
                if (IsWildcard(partial.MinorText) || IsWildcard(partial.PatchText))
                {
                    var original = partial.Version;
                    var firstVersion = original.WithPrerelease(["0"]);
                    var secondVersion = IsWildcard(partial.MinorText)
                        ? original.IncrementMajor()
                        : original.IncrementMinor();
                    secondVersion = secondVersion.WithPrerelease(["0"]);
                    comparators =
                    [
                        new VersionComparator(ComparatorOperator.GreaterThanOrEqual, firstVersion),
                        new VersionComparator(ComparatorOperator.LessThan, secondVersion),
                    ];
                }
                else
                {
                    comparators = [new VersionComparator(ComparatorOperator.Equal, partial.Version)];
                }

                return true;
            }
            default:
                return false;
        }
    }

    private static bool TestDisjunction(
        IReadOnlyList<VersionComparator[]> alternatives,
        SemverVersion version)
    {
        if (alternatives.Count == 0)
        {
            return true;
        }

        foreach (var alternative in alternatives)
        {
            var matches = true;
            foreach (var comparator in alternative)
            {
                if (!TestComparator(comparator, version))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TestComparator(VersionComparator comparator, SemverVersion version)
    {
        var comparison = CompareVersions(version, comparator.Operand);
        return comparator.Operator switch
        {
            ComparatorOperator.LessThan => comparison < 0,
            ComparatorOperator.LessThanOrEqual => comparison <= 0,
            ComparatorOperator.Equal => comparison == 0,
            ComparatorOperator.GreaterThanOrEqual => comparison >= 0,
            ComparatorOperator.GreaterThan => comparison > 0,
            _ => false,
        };
    }

    private static int CompareVersions(SemverVersion left, SemverVersion right)
    {
        var comparison = left.Major.CompareTo(right.Major);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Minor.CompareTo(right.Minor);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Patch.CompareTo(right.Patch);
        if (comparison != 0)
        {
            return comparison;
        }

        return ComparePrereleaseIdentifiers(left.Prerelease, right.Prerelease);
    }

    private static int ComparePrereleaseIdentifiers(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right)
    {
        if (left.Count == 0)
        {
            return right.Count == 0 ? 0 : 1;
        }

        if (right.Count == 0)
        {
            return -1;
        }

        var common = Math.Min(left.Count, right.Count);
        for (var index = 0; index < common; index++)
        {
            var comparison = ComparePrereleaseIdentifier(left[index], right[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return left.Count.CompareTo(right.Count);
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        var comparison = string.CompareOrdinal(left, right);
        if (comparison == 0)
        {
            return 0;
        }

        var leftNumeric = IsNumericIdentifier(left);
        var rightNumeric = IsNumericIdentifier(right);
        if (leftNumeric || rightNumeric)
        {
            if (!rightNumeric)
            {
                return -1;
            }

            if (!leftNumeric)
            {
                return 1;
            }

            if (TryParseUInt32(left, out var leftNumber) && TryParseUInt32(right, out var rightNumber))
            {
                return leftNumber.CompareTo(rightNumber);
            }

            var lengthComparison = left.Length.CompareTo(right.Length);
            return lengthComparison != 0 ? lengthComparison : comparison;
        }

        return comparison;
    }

    private static bool TryParsePartial(string text, out PartialVersion result)
    {
        result = default;
        if (!IsValidPartialToken(text))
        {
            return false;
        }

        var main = text;
        var prereleaseText = string.Empty;
        var buildText = string.Empty;

        var plus = main.IndexOf('+');
        if (plus >= 0)
        {
            if (main.IndexOf('+', plus + 1) >= 0)
            {
                return false;
            }

            buildText = main[(plus + 1)..];
            main = main[..plus];
            if (!IsValidRangeQualifier(buildText))
            {
                return false;
            }
        }

        var dash = main.IndexOf('-');
        if (dash >= 0)
        {
            prereleaseText = main[(dash + 1)..];
            main = main[..dash];
            if (!IsValidRangeQualifier(prereleaseText))
            {
                return false;
            }
        }

        var parts = main.Split('.');
        if (parts.Length is < 1 or > 3 || parts.Any(static part => !IsValidPartialComponent(part)))
        {
            return false;
        }

        if ((prereleaseText.Length > 0 || buildText.Length > 0) && parts.Length != 3)
        {
            return false;
        }

        var majorText = parts[0];
        var minorText = parts.Length >= 2 ? parts[1] : "*";
        var patchText = parts.Length >= 3 ? parts[2] : "*";

        uint major;
        uint minor;
        uint patch;
        if (IsWildcard(majorText))
        {
            major = 0;
            minor = 0;
            patch = 0;
        }
        else if (!TryParseUInt32(majorText, out major))
        {
            return false;
        }
        else if (IsWildcard(minorText))
        {
            minor = 0;
            patch = 0;
        }
        else if (!TryParseUInt32(minorText, out minor))
        {
            return false;
        }
        else if (IsWildcard(patchText))
        {
            patch = 0;
        }
        else if (!TryParseUInt32(patchText, out patch))
        {
            return false;
        }

        var prerelease = prereleaseText.Length == 0
            ? Array.Empty<string>()
            : prereleaseText.Split('.');
        var build = buildText.Length == 0
            ? Array.Empty<string>()
            : buildText.Split('.');

        result = new PartialVersion(
            new SemverVersion(major, minor, patch, prerelease, build),
            majorText,
            minorText,
            patchText);
        return true;
    }

    private static bool IsValidPartialToken(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!IsAsciiLetter(character) &&
                !char.IsAsciiDigit(character) &&
                character is not ('-' or '+' or '.' or '*'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidPartialComponent(string text)
    {
        if (IsWildcard(text))
        {
            return true;
        }

        return IsCanonicalNumericComponent(text);
    }

    private static bool IsCanonicalNumericComponent(string text)
    {
        if (text.Length == 0 || text[0] == '0' && text.Length > 1)
        {
            return false;
        }

        return text.All(static character => char.IsAsciiDigit(character));
    }

    private static bool IsValidRangeQualifier(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!IsAsciiLetter(character) &&
                !char.IsAsciiDigit(character) &&
                character is not ('-' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNumericIdentifier(string text) =>
        IsCanonicalNumericComponent(text);

    private static bool TryParseUInt32(string text, out uint value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!char.IsAsciiDigit(character))
            {
                value = 0;
                return false;
            }

            var digit = (uint)(character - '0');
            if (value > (uint.MaxValue - digit) / 10)
            {
                value = 0;
                return false;
            }

            value = value * 10 + digit;
        }

        return true;
    }

    private static bool IsWildcard(string text) => text is "*" or "x" or "X";

    private static bool IsAsciiLetter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static string TrimWhitespace(string text)
    {
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        var end = text.Length;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    private static string[] SplitRegexWhitespace(string text)
    {
        var tokens = new List<string>();
        var start = 0;
        for (var index = 0; index <= text.Length; index++)
        {
            if (index == text.Length || IsRegexWhitespace(text[index]))
            {
                if (index > start)
                {
                    tokens.Add(text[start..index]);
                }

                start = index + 1;
            }
        }

        return tokens.ToArray();
    }

    private static bool IsRegexWhitespace(char character) =>
        character is ' ' or '\t' or '\n' or '\f' or '\r';
}
