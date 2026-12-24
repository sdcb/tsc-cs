namespace TypeScriptCS.Project;

internal static class PathUtilities
{
    // Path.GetFullPath performs substantial Windows path parsing and filesystem-independent
    // normalization. Most hot compiler paths are already canonical absolute paths produced by
    // ProjectLoader or ModuleResolver, so validate that common shape cheaply before falling back.
    public static string GetFullPath(string path)
    {
        if (IsSimpleCanonicalAbsolutePath(path))
        {
            return path;
        }

        return Path.GetFullPath(path);
    }

    private static bool IsSimpleCanonicalAbsolutePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.IndexOf('\0') >= 0 || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            // Handle only classic drive-rooted paths; UNC/device paths use the framework parser.
            if (path.Length < 3 ||
                !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' ||
                path[2] != '\\')
            {
                return false;
            }

            var segmentStart = 3;
            for (var index = 3; index < path.Length; index++)
            {
                var character = path[index];
                if (character == '/')
                {
                    return false;
                }

                if (character != '\\')
                {
                    continue;
                }

                if (index == segmentStart || IsDotSegment(path.AsSpan(segmentStart, index - segmentStart)))
                {
                    return false;
                }

                segmentStart = index + 1;
            }

            return segmentStart == path.Length ||
                !IsDotSegment(path.AsSpan(segmentStart, path.Length - segmentStart));
        }

        if (path[0] != '/')
        {
            return false;
        }

        var unixSegmentStart = 1;
        for (var index = 1; index < path.Length; index++)
        {
            if (path[index] != '/')
            {
                continue;
            }

            if (index == unixSegmentStart || IsDotSegment(path.AsSpan(unixSegmentStart, index - unixSegmentStart)))
            {
                return false;
            }

            unixSegmentStart = index + 1;
        }

        return unixSegmentStart == path.Length ||
            !IsDotSegment(path.AsSpan(unixSegmentStart, path.Length - unixSegmentStart));
    }

    private static bool IsDotSegment(ReadOnlySpan<char> segment) =>
        (segment.Length == 1 && segment[0] == '.') ||
        (segment.Length == 2 && segment[0] == '.' && segment[1] == '.');
}
