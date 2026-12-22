using System.Text;
using System.Text.Json;

namespace TypeScriptCS.Emit.SourceMap;

public sealed class SourceMapBuilder
{
    private readonly List<string> _sources = [];
    private readonly Dictionary<string, int> _sourceIndices = new(StringComparer.Ordinal);
    private readonly List<string?> _sourceContents = [];
    private readonly List<string> _names = [];
    private readonly Dictionary<string, int> _nameIndices = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, List<MappingSegment>> _lines = [];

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
        if (!_lines.TryGetValue(generatedLine, out var segments))
        {
            segments = [];
            _lines.Add(generatedLine, segments);
        }

        segments.Add(new MappingSegment(generatedColumn, sourceIndex, originalLine, originalColumn, nameIndex));
    }

    public string EncodeMappings()
    {
        if (_lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        var maximumLine = _lines.Keys.Max();
        var previousSource = 0;
        var previousOriginalLine = 0;
        var previousOriginalColumn = 0;
        var previousName = 0;
        for (var lineNumber = 0; lineNumber <= maximumLine; lineNumber++)
        {
            if (lineNumber > 0)
            {
                builder.Append(';');
            }

            if (!_lines.TryGetValue(lineNumber, out var segments))
            {
                continue;
            }

            segments.Sort(static (left, right) => left.GeneratedColumn.CompareTo(right.GeneratedColumn));
            var previousGeneratedColumn = 0;
            var mayNeedComma = false;
            var previousColumn = -1;
            foreach (var segment in segments)
            {
                if (segment.GeneratedColumn == previousColumn)
                {
                    continue;
                }

                if (mayNeedComma)
                {
                    builder.Append(',');
                }

                Base64Vlq.Append(builder, segment.GeneratedColumn - previousGeneratedColumn);
                Base64Vlq.Append(builder, segment.SourceIndex - previousSource);
                Base64Vlq.Append(builder, segment.OriginalLine - previousOriginalLine);
                Base64Vlq.Append(builder, segment.OriginalColumn - previousOriginalColumn);
                if (segment.NameIndex >= 0)
                {
                    Base64Vlq.Append(builder, segment.NameIndex - previousName);
                    previousName = segment.NameIndex;
                }

                previousGeneratedColumn = segment.GeneratedColumn;
                previousColumn = segment.GeneratedColumn;
                previousSource = segment.SourceIndex;
                previousOriginalLine = segment.OriginalLine;
                previousOriginalColumn = segment.OriginalColumn;
                mayNeedComma = true;
            }
        }

        return builder.ToString();
    }

    public string ToJson(string generatedFileName, bool includeSourcesContent = false, bool indented = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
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

    private readonly record struct MappingSegment(int GeneratedColumn, int SourceIndex, int OriginalLine, int OriginalColumn, int NameIndex);
}
