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

    public string EncodeMappings()
    {
        if (_mappings.Count == 0)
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

        foreach (var mapping in _mappings)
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

    public string ToJson(string generatedFileName, bool includeSourcesContent = false, bool indented = false)
    {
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
            writer.WriteString("sourceRoot", string.Empty);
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
