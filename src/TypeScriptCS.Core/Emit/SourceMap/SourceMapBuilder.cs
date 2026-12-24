using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TypeScriptCS.Emit.SourceMap;

public sealed class SourceMapBuilder
{
    private readonly List<string> _sources = [];
    private readonly Dictionary<string, int> _sourceIndices = new(StringComparer.Ordinal);
    private readonly List<string?> _sourceContents = [];
    private readonly List<string> _names = [];
    private readonly Dictionary<string, int> _nameIndices = new(StringComparer.Ordinal);
    private readonly List<MappingSegment> _mappings = [];
    private readonly List<MappingSegment> _deferredMappings = [];

    public int AddSource(string sourcePath, string? sourceContent = null)
    {
        var normalized = sourcePath.Replace('\\', '/');
        if (_sourceIndices.TryGetValue(normalized, out var existing))
        {
            if (sourceContent is not null && _sourceContents[existing] is null)
            {
                _sourceContents[existing] = sourceContent;
            }

            return existing;
        }

        var index = _sources.Count;
        _sources.Add(normalized);
        _sourceContents.Add(sourceContent);
        _sourceIndices.Add(normalized, index);
        return index;
    }

    public void AddMapping(int generatedLine, int generatedColumn, int sourceIndex, int originalLine, int originalColumn, string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generatedLine);
        ArgumentOutOfRangeException.ThrowIfNegative(generatedColumn);
        ArgumentOutOfRangeException.ThrowIfNegative(originalLine);
        ArgumentOutOfRangeException.ThrowIfNegative(originalColumn);
        if ((uint)sourceIndex >= (uint)_sources.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        }

        var nameIndex = name is null ? -1 : GetOrAddName(name);
        _mappings.Add(new MappingSegment(generatedLine, generatedColumn, sourceIndex, originalLine, originalColumn, nameIndex));
    }

    public void AddDeferredMapping(int generatedLine, int generatedColumn, int sourceIndex, int originalLine, int originalColumn, string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generatedLine);
        ArgumentOutOfRangeException.ThrowIfNegative(generatedColumn);
        ArgumentOutOfRangeException.ThrowIfNegative(originalLine);
        ArgumentOutOfRangeException.ThrowIfNegative(originalColumn);
        if ((uint)sourceIndex >= (uint)_sources.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        }

        var nameIndex = name is null ? -1 : GetOrAddName(name);
        _deferredMappings.Add(new MappingSegment(generatedLine, generatedColumn, sourceIndex, originalLine, originalColumn, nameIndex));
    }

    // Lets a lowering pass discard a mapping that the statement dispatcher added before it
    // rewrote the node (for example, a decorated class declaration whose oracle output starts
    // mapping at the local binding rather than at the original class position).
    public void RemoveMappingsAt(int generatedLine, int generatedColumn)
    {
        _mappings.RemoveAll(mapping =>
            mapping.GeneratedLine == generatedLine && mapping.GeneratedColumn == generatedColumn);
    }

    public string EncodeMappings()
    {
        if (_mappings.Count == 0 && _deferredMappings.Count == 0)
        {
            return string.Empty;
        }

        // Mirrors the pending-mapping coalescing in internal/sourcemap/generator.go from the
        // pinned typescript-go oracle: mappings at the same generated position replace the pending
        // source position unless the source position backtracks, and identical mappings are dropped.
        var builder = new StringBuilder();
        var hasLast = false;
        var lastGeneratedLine = 0;
        var lastGeneratedColumn = 0;
        var previousSource = 0;
        var previousOriginalLine = 0;
        var previousOriginalColumn = 0;
        var previousName = 0;
        MappingSegment? pending = null;

        void CommitPending()
        {
            if (pending is not { } segment)
            {
                return;
            }

            if (hasLast &&
                lastGeneratedLine == segment.GeneratedLine &&
                lastGeneratedColumn == segment.GeneratedColumn &&
                previousSource == segment.SourceIndex &&
                previousOriginalLine == segment.OriginalLine &&
                previousOriginalColumn == segment.OriginalColumn &&
                previousName == Math.Max(segment.NameIndex, 0))
            {
                return;
            }

            if (lastGeneratedLine < segment.GeneratedLine)
            {
                while (lastGeneratedLine < segment.GeneratedLine)
                {
                    builder.Append(';');
                    lastGeneratedLine++;
                }

                lastGeneratedColumn = 0;
            }
            else if (hasLast)
            {
                builder.Append(',');
            }

            Base64Vlq.Append(builder, segment.GeneratedColumn - lastGeneratedColumn);
            lastGeneratedColumn = segment.GeneratedColumn;
            Base64Vlq.Append(builder, segment.SourceIndex - previousSource);
            previousSource = segment.SourceIndex;
            Base64Vlq.Append(builder, segment.OriginalLine - previousOriginalLine);
            previousOriginalLine = segment.OriginalLine;
            Base64Vlq.Append(builder, segment.OriginalColumn - previousOriginalColumn);
            previousOriginalColumn = segment.OriginalColumn;
            if (segment.NameIndex >= 0)
            {
                Base64Vlq.Append(builder, segment.NameIndex - previousName);
                previousName = segment.NameIndex;
            }

            hasLast = true;
        }

        var mappings = _deferredMappings.Count == 0
            ? _mappings
            : _mappings.Concat(_deferredMappings)
                .OrderBy(static mapping => mapping.GeneratedLine)
                .ThenBy(static mapping => mapping.GeneratedColumn)
                .ToList();
        foreach (var mapping in mappings)
        {
            var startsNewPending = pending is not { } current ||
                                   current.GeneratedLine != mapping.GeneratedLine ||
                                   current.GeneratedColumn != mapping.GeneratedColumn ||
                                   current.SourceIndex == mapping.SourceIndex &&
                                   (current.OriginalLine > mapping.OriginalLine ||
                                    current.OriginalLine == mapping.OriginalLine && current.OriginalColumn > mapping.OriginalColumn);
            if (startsNewPending)
            {
                CommitPending();
            }

            pending = mapping;
        }

        CommitPending();
        return builder.ToString();
    }

    public string ToJson(string generatedFileName, bool includeSourcesContent = false, bool indented = false, string sourceRoot = "")
    {
        var normalizedSourceRoot = NormalizeSourceRoot(sourceRoot);
        if (!indented)
        {
            return ToCompactJson(generatedFileName, includeSourcesContent, normalizedSourceRoot);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = indented,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 3);
            writer.WriteString("file", generatedFileName.Replace('\\', '/'));
            writer.WriteString("sourceRoot", normalizedSourceRoot);
            writer.WriteStartArray("sources");
            foreach (var source in _sources)
            {
                writer.WriteStringValue(source);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("names");
            foreach (var name in _names)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteString("mappings", EncodeMappings());
            if (includeSourcesContent)
            {
                writer.WriteStartArray("sourcesContent");
                foreach (var content in _sourceContents)
                {
                    if (content is null)
                    {
                        writer.WriteNullValue();
                    }
                    else
                    {
                        writer.WriteStringValue(content);
                    }
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string EncodeUri(string value)
    {
        // Mirrors internal/stringutil.EncodeURI from the pinned typescript-go oracle.
        var normalized = value.Replace('\\', '/');
        var bytes = Encoding.UTF8.GetBytes(normalized);
        var builder = new StringBuilder(bytes.Length);
        foreach (var valueByte in bytes)
        {
            if (IsUnescapedUriByte(valueByte))
            {
                builder.Append((char)valueByte);
                continue;
            }

            builder.Append('%');
            builder.Append("0123456789ABCDEF"[valueByte >> 4]);
            builder.Append("0123456789ABCDEF"[valueByte & 0x0f]);
        }

        return builder.ToString();
    }

    private string ToCompactJson(string generatedFileName, bool includeSourcesContent, string sourceRoot)
    {
        // The pinned oracle's jsontext encoder uses the shortest RFC 8785 string form by
        // default, leaving non-ASCII and private-use characters literal instead of escaping
        // them as JavaScriptEncoder does.
        var builder = new StringBuilder();
        builder.Append("{\"version\":3,\"file\":");
        AppendJsonString(builder, generatedFileName.Replace('\\', '/'));
        builder.Append(",\"sourceRoot\":");
        AppendJsonString(builder, sourceRoot);
        builder.Append(",\"sources\":[");
        for (var i = 0; i < _sources.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            AppendJsonString(builder, _sources[i]);
        }

        builder.Append("],\"names\":[");
        for (var i = 0; i < _names.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            AppendJsonString(builder, _names[i]);
        }

        builder.Append("],\"mappings\":");
        AppendJsonString(builder, EncodeMappings());
        if (includeSourcesContent)
        {
            builder.Append(",\"sourcesContent\":[");
            for (var i = 0; i < _sourceContents.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                if (_sourceContents[i] is { } content)
                {
                    AppendJsonString(builder, content);
                }
                else
                {
                    builder.Append("null");
                }
            }

            builder.Append(']');
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string NormalizeSourceRoot(string sourceRoot)
    {
        if (string.IsNullOrEmpty(sourceRoot))
        {
            return string.Empty;
        }

        var normalized = sourceRoot.Replace('\\', '/');
        return normalized.EndsWith('/') ? normalized : normalized + "/";
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u00");
                        builder.Append("0123456789abcdef"[character >> 4]);
                        builder.Append("0123456789abcdef"[character & 0x0f]);
                    }
                    else if (char.IsHighSurrogate(character) &&
                             i + 1 < value.Length &&
                             char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(character);
                        builder.Append(value[++i]);
                    }
                    else if (char.IsSurrogate(character))
                    {
                        builder.Append('\ufffd');
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    private static bool IsUnescapedUriByte(byte value)
    {
        if (value is >= (byte)'A' and <= (byte)'Z' or
            >= (byte)'a' and <= (byte)'z' or
            >= (byte)'0' and <= (byte)'9')
        {
            return true;
        }

        return value switch
        {
            (byte)';' or (byte)'/' or (byte)'?' or (byte)':' or (byte)'@' or (byte)'&' or
            (byte)'=' or (byte)'+' or (byte)'$' or (byte)',' or (byte)'#' or (byte)'-' or
            (byte)'_' or (byte)'.' or (byte)'!' or (byte)'~' or (byte)'*' or (byte)'\'' or
            (byte)'(' or (byte)')' => true,
            _ => false,
        };
    }

    private int GetOrAddName(string name)
    {
        if (_nameIndices.TryGetValue(name, out var existing))
        {
            return existing;
        }

        var index = _names.Count;
        _names.Add(name);
        _nameIndices.Add(name, index);
        return index;
    }

    private readonly record struct MappingSegment(
        int GeneratedLine,
        int GeneratedColumn,
        int SourceIndex,
        int OriginalLine,
        int OriginalColumn,
        int NameIndex);
}
