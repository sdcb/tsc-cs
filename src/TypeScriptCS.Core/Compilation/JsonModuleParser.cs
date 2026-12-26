using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

internal abstract class JsonModuleNode(TextSpan span)
{
    public TextSpan Span { get; } = span;
}

internal sealed class JsonModuleObjectNode(TextSpan span) : JsonModuleNode(span)
{
    public List<JsonModulePropertyNode> Properties { get; } = [];
}

internal sealed class JsonModuleArrayNode(TextSpan span) : JsonModuleNode(span)
{
    public List<JsonModuleNode> Elements { get; } = [];
}

internal sealed class JsonModulePrimitiveNode(string rawText, TextSpan span) : JsonModuleNode(span)
{
    public string RawText { get; } = rawText;
}

internal sealed record JsonModulePropertyNode(
    string RawName,
    string Name,
    JsonModuleNode Value,
    TextSpan Span);

internal sealed class JsonModuleParser
{
    private readonly SourceText _source;
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly DiagnosticBag? _diagnostics;
    private int _position;
    private bool _lastValueEndedAtEof;

    private JsonModuleParser(SourceText source, DiagnosticBag? diagnostics)
    {
        _source = source;
        _bytes = source.Memory;
        _diagnostics = diagnostics;
    }

    internal static JsonModuleNode Parse(SourceText source, DiagnosticBag? diagnostics)
    {
        var parser = new JsonModuleParser(source, diagnostics);
        parser.SkipWhitespace();
        if (parser._position >= parser._bytes.Length)
        {
            return new JsonModulePrimitiveNode(string.Empty, new TextSpan(0, 0));
        }

        return parser.ParseValue();
    }

    internal static string Format(JsonModuleNode node) => node switch
    {
        JsonModuleObjectNode obj => obj.Properties.Count == 0
            ? "{}"
            : "{ " + string.Join(", ", obj.Properties.Select(static property =>
                property.RawName + ": " + Format(property.Value))) + " }",
        JsonModuleArrayNode array => "[" + string.Join(", ", array.Elements.Select(Format)) + "]",
        JsonModulePrimitiveNode primitive => primitive.RawText,
        _ => string.Empty,
    };

    private JsonModuleNode ParseValue()
    {
        _lastValueEndedAtEof = false;
        SkipWhitespace();
        if (_position >= _bytes.Length)
        {
            Report(1136, _position, 0);
            return new JsonModulePrimitiveNode(string.Empty, new TextSpan(_position, 0));
        }

        return _bytes.Span[_position] switch
        {
            (byte)'{' => ParseObject(),
            (byte)'[' => ParseArray(),
            (byte)'"' => ParseStringPrimitive(),
            (byte)'\'' => ParseSingleQuotedString(),
            (byte)'-' or >= (byte)'0' and <= (byte)'9' => ParseNumber(),
            _ => ParseKeywordOrRecover(),
        };
    }

    private JsonModuleObjectNode ParseObject()
    {
        var start = _position++;
        var obj = new JsonModuleObjectNode(new TextSpan(start, 0));
        var continuedAfterMissingComma = false;
        while (true)
        {
            var entryFollowedMissingComma = continuedAfterMissingComma;
            continuedAfterMissingComma = false;
            SkipWhitespace();
            if (_position >= _bytes.Length)
            {
                Report(1136, _position, 0);
                break;
            }

            if (_bytes.Span[_position] == (byte)'}')
            {
                _position++;
                break;
            }

            if (_bytes.Span[_position] == (byte)',')
            {
                Report(1136, _position, 1);
                _position++;
                continue;
            }

            var nameStartByte = _bytes.Span[_position];
            if (nameStartByte is not ((byte)'"' or (byte)'\''))
            {
                var invalidNameStart = _position;
                while (_position < _bytes.Length &&
                       _bytes.Span[_position] is not ((byte)':' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'}' or (byte)']'))
                {
                    _position++;
                }

                Report(1327, invalidNameStart, Math.Max(1, _position - invalidNameStart));
                RecoverObjectEntry();
                continue;
            }

            var nameStart = _position;
            string rawName;
            string decodedName;
            bool nameEndedAtEof;
            if (nameStartByte == (byte)'"')
            {
                rawName = ReadStringToken(out decodedName, out nameEndedAtEof);
            }
            else
            {
                var nameToken = ReadSingleQuotedStringToken(out decodedName);
                rawName = nameToken.RawText;
                nameEndedAtEof = nameToken.EndedAtEof;
                Report(1327, nameToken.Start, nameToken.Length);
            }

            SkipWhitespace();
            if (_position >= _bytes.Length || _bytes.Span[_position] != (byte)':')
            {
                if (_position >= _bytes.Length && nameEndedAtEof)
                {
                    if (entryFollowedMissingComma)
                    {
                        Report(1005, _position, 0, ":");
                    }

                    Report(1328, _position, 0);
                    break;
                }

                Report(1005, _position, 0, ":");
                RecoverObjectEntry();
                continue;
            }

            _position++;
            var value = ParseValue();
            var valueEndedAtEof = _lastValueEndedAtEof;
            obj.Properties.Add(new JsonModulePropertyNode(
                rawName,
                decodedName,
                value,
                TextSpan.FromBounds(nameStart, Math.Max(_position, value.Span.End))));

            SkipWhitespace();
            if (_position >= _bytes.Length && valueEndedAtEof)
            {
                break;
            }

            if (_position < _bytes.Length && _bytes.Span[_position] == (byte)',')
            {
                _position++;
                continue;
            }

            if (_position < _bytes.Length && _bytes.Span[_position] == (byte)'}')
            {
                _position++;
                break;
            }

            if (_position < _bytes.Length)
            {
                Report(1005, _position, 0, ",");
                if (_bytes.Span[_position] is (byte)'"' or (byte)'\'')
                {
                    continuedAfterMissingComma = true;
                    continue;
                }

                RecoverObjectEntry();
            }
        }

        var result = new JsonModuleObjectNode(new TextSpan(start, _position - start));
        result.Properties.AddRange(obj.Properties);
        return result;
    }

    private JsonModuleArrayNode ParseArray()
    {
        var start = _position++;
        var array = new JsonModuleArrayNode(new TextSpan(start, 0));
        while (true)
        {
            SkipWhitespace();
            if (_position >= _bytes.Length)
            {
                Report(1136, _position, 0);
                break;
            }

            if (_bytes.Span[_position] == (byte)']')
            {
                _position++;
                break;
            }

            if (_bytes.Span[_position] == (byte)',')
            {
                Report(1328, _position, 1);
                _position++;
                continue;
            }

            var element = ParseValue();
            var elementEndedAtEof = _lastValueEndedAtEof;
            array.Elements.Add(element);
            SkipWhitespace();
            if (_position >= _bytes.Length && elementEndedAtEof)
            {
                break;
            }

            if (_position < _bytes.Length && _bytes.Span[_position] == (byte)',')
            {
                _position++;
                continue;
            }

            if (_position < _bytes.Length && _bytes.Span[_position] == (byte)']')
            {
                _position++;
                break;
            }

            if (_position < _bytes.Length)
            {
                Report(1005, _position, 0, ",");
                _position++;
            }
        }

        var result = new JsonModuleArrayNode(new TextSpan(start, _position - start));
        result.Elements.AddRange(array.Elements);
        return result;
    }

    private JsonModulePrimitiveNode ParseStringPrimitive()
    {
        var start = _position;
        var raw = ReadStringToken(out _, out var endedAtEof);
        _lastValueEndedAtEof = endedAtEof;
        return new JsonModulePrimitiveNode(raw, new TextSpan(start, _position - start));
    }

    private JsonModulePrimitiveNode ParseSingleQuotedString()
    {
        var token = ReadSingleQuotedStringToken(out _);
        _lastValueEndedAtEof = token.EndedAtEof;
        Report(1327, token.Start, token.Length);
        return new JsonModulePrimitiveNode(token.RawText, new TextSpan(token.Start, token.Length));
    }

    private QuotedStringToken ReadSingleQuotedStringToken(out string decoded)
    {
        var start = _position++;
        var builder = new StringBuilder();
        while (_position < _bytes.Length)
        {
            var value = _bytes.Span[_position++];
            if (value == (byte)'\'')
            {
                decoded = builder.ToString();
                return new QuotedStringToken(
                    Encoding.UTF8.GetString(_bytes.Span[start.._position]),
                    start,
                    _position - start,
                    EndedAtEof: false);
            }

            if (value == (byte)'\\')
            {
                if (_position >= _bytes.Length)
                {
                    Report(1126, _position, 0);
                    decoded = builder.ToString();
                    return new QuotedStringToken(
                        Encoding.UTF8.GetString(_bytes.Span[start.._position]),
                        start,
                        _position - start,
                        EndedAtEof: true);
                }

                var escape = _bytes.Span[_position++];
                if (escape == (byte)'\r' &&
                    _position < _bytes.Length &&
                    _bytes.Span[_position] == (byte)'\n')
                {
                    _position++;
                }

                if (escape is (byte)'\r' or (byte)'\n')
                {
                    continue;
                }

                switch (escape)
                {
                    case (byte)'\'': builder.Append('\''); break;
                    case (byte)'"': builder.Append('"'); break;
                    case (byte)'\\': builder.Append('\\'); break;
                    case (byte)'/': builder.Append('/'); break;
                    case (byte)'b': builder.Append('\b'); break;
                    case (byte)'f': builder.Append('\f'); break;
                    case (byte)'n': builder.Append('\n'); break;
                    case (byte)'r': builder.Append('\r'); break;
                    case (byte)'t': builder.Append('\t'); break;
                    case (byte)'u' when _position + 4 <= _bytes.Length:
                        if (int.TryParse(
                                Encoding.ASCII.GetString(_bytes.Span.Slice(_position, 4)),
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out var codeUnit))
                        {
                            builder.Append((char)codeUnit);
                            _position += 4;
                        }

                        break;
                    default:
                        builder.Append((char)escape);
                        break;
                }

                continue;
            }

            if (value is (byte)'\r' or (byte)'\n')
            {
                var lineBreak = _position - 1;
                _position = lineBreak;
                Report(1002, lineBreak, 0);
                decoded = builder.ToString();
                return new QuotedStringToken(
                    Encoding.UTF8.GetString(_bytes.Span[start..lineBreak]),
                    start,
                    Math.Max(1, lineBreak - start),
                    EndedAtEof: false);
            }

            if (value < 0x80)
            {
                builder.Append((char)value);
            }
            else
            {
                var byteStart = _position - 1;
                while (_position < _bytes.Length && (_bytes.Span[_position] & 0xC0) == 0x80)
                {
                    _position++;
                }

                builder.Append(Encoding.UTF8.GetString(_bytes.Span[byteStart.._position]));
            }
        }

        Report(1002, _position, 0);
        decoded = builder.ToString();
        return new QuotedStringToken(
            Encoding.UTF8.GetString(_bytes.Span[start.._position]),
            start,
            Math.Max(1, _position - start),
            EndedAtEof: true);
    }

    private string ReadStringToken(out string decoded, out bool endedAtEof)
    {
        endedAtEof = false;
        var start = _position++;
        var builder = new StringBuilder();
        while (_position < _bytes.Length)
        {
            var value = _bytes.Span[_position++];
            if (value == (byte)'"')
            {
                decoded = builder.ToString();
                return Encoding.UTF8.GetString(_bytes.Span[start.._position]);
            }

            if (value == (byte)'\\' && _position < _bytes.Length)
            {
                var escape = _bytes.Span[_position++];
                switch (escape)
                {
                    case (byte)'"': builder.Append('"'); break;
                    case (byte)'\\': builder.Append('\\'); break;
                    case (byte)'/': builder.Append('/'); break;
                    case (byte)'b': builder.Append('\b'); break;
                    case (byte)'f': builder.Append('\f'); break;
                    case (byte)'n': builder.Append('\n'); break;
                    case (byte)'r': builder.Append('\r'); break;
                    case (byte)'t': builder.Append('\t'); break;
                    case (byte)'u' when _position + 4 <= _bytes.Length:
                        if (int.TryParse(
                                Encoding.ASCII.GetString(_bytes.Span.Slice(_position, 4)),
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out var codeUnit))
                        {
                            builder.Append((char)codeUnit);
                            _position += 4;
                        }

                        break;
                    default:
                        builder.Append((char)escape);
                        break;
                }

                continue;
            }

            if (value < 0x80)
            {
                builder.Append((char)value);
            }
            else
            {
                var byteStart = _position - 1;
                while (_position < _bytes.Length && (_bytes.Span[_position] & 0xC0) == 0x80)
                {
                    _position++;
                }

                builder.Append(Encoding.UTF8.GetString(_bytes.Span[byteStart.._position]));
            }
        }

        endedAtEof = true;
        Report(1002, _position, 0);
        decoded = builder.ToString();
        return Encoding.UTF8.GetString(_bytes.Span[start.._position]);
    }

    private JsonModulePrimitiveNode ParseNumber()
    {
        var start = _position;
        if (_bytes.Span[_position] == (byte)'-')
        {
            _position++;
        }

        while (_position < _bytes.Length && char.IsAsciiDigit((char)_bytes.Span[_position]))
        {
            _position++;
        }

        if (_position < _bytes.Length && _bytes.Span[_position] == (byte)'.')
        {
            _position++;
            while (_position < _bytes.Length && char.IsAsciiDigit((char)_bytes.Span[_position]))
            {
                _position++;
            }
        }

        if (_position < _bytes.Length && _bytes.Span[_position] is (byte)'e' or (byte)'E')
        {
            _position++;
            if (_position < _bytes.Length && _bytes.Span[_position] is (byte)'+' or (byte)'-')
            {
                _position++;
            }

            while (_position < _bytes.Length && char.IsAsciiDigit((char)_bytes.Span[_position]))
            {
                _position++;
            }
        }

        var raw = Encoding.UTF8.GetString(_bytes.Span[start.._position]);
        return new JsonModulePrimitiveNode(raw, new TextSpan(start, _position - start));
    }

    private JsonModulePrimitiveNode ParseKeywordOrRecover()
    {
        var start = _position;
        while (_position < _bytes.Length &&
               _bytes.Span[_position] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'}' or (byte)']'))
        {
            _position++;
        }

        var raw = Encoding.UTF8.GetString(_bytes.Span[start.._position]);
        if (raw is not ("true" or "false" or "null"))
        {
            Report(raw.Length == 0 ? 1136 : 1328, start, Math.Max(1, _position - start));
        }

        return new JsonModulePrimitiveNode(raw, new TextSpan(start, _position - start));
    }

    private void RecoverObjectEntry()
    {
        while (_position < _bytes.Length)
        {
            var value = _bytes.Span[_position];
            if (value == (byte)'}')
            {
                return;
            }

            if (value == (byte)',')
            {
                _position++;
                return;
            }

            _position++;
        }
    }

    private void SkipWhitespace()
    {
        while (_position < _bytes.Length)
        {
            if (_bytes.Span[_position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                _position++;
                continue;
            }

            if (_position + 1 < _bytes.Length &&
                _bytes.Span[_position] == (byte)'/' &&
                _bytes.Span[_position + 1] == (byte)'/')
            {
                _position += 2;
                while (_position < _bytes.Length &&
                       _bytes.Span[_position] is not ((byte)'\r' or (byte)'\n'))
                {
                    _position++;
                }

                continue;
            }

            if (_position + 1 < _bytes.Length &&
                _bytes.Span[_position] == (byte)'/' &&
                _bytes.Span[_position + 1] == (byte)'*')
            {
                _position += 2;
                while (_position + 1 < _bytes.Length &&
                       !(_bytes.Span[_position] == (byte)'*' && _bytes.Span[_position + 1] == (byte)'/'))
                {
                    _position++;
                }

                _position = Math.Min(_bytes.Length, _position + 2);
                continue;
            }

            break;
        }
    }

    private void Report(int code, int start, int length, params object[] arguments)
    {
        if (_diagnostics is null)
        {
            return;
        }

        _diagnostics.ReportError(
            _source,
            new TextSpan(Math.Min(start, _source.Length), Math.Min(length, Math.Max(0, _source.Length - start))),
            code,
            DiagnosticMessages.Format(code, arguments));
    }

    private readonly record struct QuotedStringToken(
        string RawText,
        int Start,
        int Length,
        bool EndedAtEof);
}
