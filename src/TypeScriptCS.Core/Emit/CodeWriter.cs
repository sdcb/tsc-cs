using System.Buffers;
using System.Text;

namespace TypeScriptCS.Emit;

public sealed class CodeWriter
{
    private readonly StringBuilder _builder = new(1024);
    private bool _atStartOfLine = true;
    private int _line;
    private int _column;

    public int IndentLevel { get; set; }

    public int CurrentLine => _line;

    public int NextWriteColumn => _column + (_atStartOfLine ? IndentLevel * 4 : 0);

    public bool IsAtStartOfLine => _atStartOfLine;

    public void EnsureCapacity(int capacity) => _builder.EnsureCapacity(capacity);

    public void AppendBeforeTrailingNewLine(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (_builder.Length > 0 && _builder[^1] == '\n')
        {
            _builder.Length--;
            _builder.Append(text);
            _builder.Append('\n');
            return;
        }

        Write(text);
    }

    public void Write(string text)
    {
        Write(text.AsSpan());
    }

    public void Write(ReadOnlySpan<char> text)
    {
        if (text.Length == 0)
        {
            return;
        }

        EnsureIndent();
        _builder.Append(text);
        Advance(text);
    }

    public void WriteUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return;
        }

        var isAscii = true;
        foreach (var value in utf8)
        {
            if (value >= 0x80)
            {
                isAscii = false;
                break;
            }
        }

        var maxCharacters = isAscii ? utf8.Length : Encoding.UTF8.GetMaxCharCount(utf8.Length);
        char[]? rented = null;
        Span<char> characters = maxCharacters <= 256
            ? stackalloc char[maxCharacters]
            : (rented = ArrayPool<char>.Shared.Rent(maxCharacters));
        try
        {
            var count = 0;
            if (isAscii)
            {
                foreach (var value in utf8)
                {
                    characters[count++] = (char)value;
                }
            }
            else
            {
                count = Encoding.UTF8.GetChars(utf8, characters);
            }

            Write(characters[..count]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    public void Write(char value)
    {
        EnsureIndent();
        _builder.Append(value);
        if (value == '\n')
        {
            _line++;
            _column = 0;
        }
        else
        {
            _column++;
        }
    }

    // Mirrors textWriter.RawWrite in the pinned typescript-go printer. Multiline
    // comment continuation lines compute their own alignment from the source column
    // and must not have the current structural indent prepended again.
    public void WriteRaw(string text)
    {
        if (text.Length == 0)
        {
            // Go's RawWrite marks the writer as no longer at column zero even for an
            // empty write; comment alignment depends on that distinction.
            _atStartOfLine = false;
            return;
        }

        _builder.Append(text);
        Advance(text);
        _atStartOfLine = _column == 0;
    }

    public void WriteLine(string text = "")
    {
        if (text.Length != 0)
        {
            Write(text);
        }

        _builder.Append('\n');
        _atStartOfLine = true;
        _line++;
        _column = 0;
    }

    public void Indent() => IndentLevel++;

    public void Unindent() => IndentLevel--;

    public override string ToString() => _builder.ToString();

    private void EnsureIndent()
    {
        if (!_atStartOfLine)
        {
            return;
        }

        _builder.Append(' ', IndentLevel * 4);
        _column += IndentLevel * 4;
        _atStartOfLine = false;
    }

    private void Advance(ReadOnlySpan<char> text)
    {
        var lastLineBreak = text.LastIndexOf('\n');
        if (lastLineBreak < 0)
        {
            _column += text.Length;
            return;
        }

        foreach (var character in text)
        {
            if (character == '\n')
            {
                _line++;
            }
        }

        _column = text.Length - lastLineBreak - 1;
        _atStartOfLine = _column == 0;
    }
}
