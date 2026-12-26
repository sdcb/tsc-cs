using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;

namespace TypeScriptCS.Emit;

public sealed class CodeWriter
{
    private const int MinimumBufferCapacity = 256;
    private char[]? _buffer;
    private int _length;
    private bool _atStartOfLine = true;
    private int _line;
    private int _column;

    public int IndentLevel { get; set; }

    public string NewLine { get; set; } = "\n";

    public int CurrentLine => _line;

    public int NextWriteColumn => _column + (_atStartOfLine ? IndentLevel * 4 : 0);

    public bool IsAtStartOfLine => _atStartOfLine;

    public void EnsureCapacity(int capacity)
    {
        if (capacity > 0)
        {
            EnsureCapacityCore(capacity);
        }
    }

    public void AppendBeforeTrailingNewLine(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        var newLine = NewLine;
        if (_length >= newLine.Length &&
            _buffer.AsSpan(_length - newLine.Length, newLine.Length).SequenceEqual(newLine.AsSpan()))
        {
            EnsureCapacityCore(_length + text.Length);
            var insertionIndex = _length - newLine.Length;
            _buffer.AsSpan(insertionIndex, newLine.Length)
                .CopyTo(_buffer.AsSpan(insertionIndex + text.Length, newLine.Length));
            text.AsSpan().CopyTo(_buffer.AsSpan(insertionIndex));
            _length += text.Length;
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
        AppendCore(text);
        Advance(text);
    }

    public void WriteUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return;
        }

        EnsureIndent();
        if (utf8.Length <= 64)
        {
            EnsureCapacityCore(_length + utf8.Length);
            var start = _length;
            var buffer = _buffer!;
            var hasLineBreak = false;
            var ascii = true;
            for (var index = 0; index < utf8.Length; index++)
            {
                var value = utf8[index];
                if (value >= 0x80)
                {
                    ascii = false;
                    break;
                }

                hasLineBreak |= value == (byte)'\n';
                buffer[start + index] = (char)value;
            }

            if (ascii)
            {
                _length = start + utf8.Length;
                if (hasLineBreak)
                {
                    Advance(buffer.AsSpan(start, utf8.Length));
                }
                else
                {
                    _column += utf8.Length;
                }

                return;
            }
        }

        var maxCharacters = Encoding.UTF8.GetMaxCharCount(utf8.Length);
        var decodeStart = _length;
        EnsureCapacityCore(decodeStart + maxCharacters);
        var characters = _buffer.AsSpan(decodeStart, maxCharacters);
        int count;
        if (Utf8.ToUtf16(utf8, characters, out _, out count) != OperationStatus.Done)
        {
            count = Encoding.UTF8.GetChars(utf8, characters);
        }

        _length = decodeStart + count;
        Advance(_buffer.AsSpan(decodeStart, count));
    }

    public void Write(char value)
    {
        EnsureIndent();
        EnsureCapacityCore(_length + 1);
        _buffer![_length++] = value;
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

        AppendCore(text.AsSpan());
        Advance(text);
        _atStartOfLine = _column == 0;
    }

    public void WriteLine(string text = "")
    {
        if (text.Length != 0)
        {
            Write(text);
        }

        var newLine = NewLine;
        EnsureCapacityCore(_length + newLine.Length);
        foreach (var character in newLine)
        {
            _buffer![_length++] = character;
        }

        _atStartOfLine = true;
        _line++;
        _column = 0;
    }

    public void Indent() => IndentLevel++;

    public void Unindent() => IndentLevel--;

    public override string ToString() => _length == 0
        ? string.Empty
        : new string(_buffer!, 0, _length);

    internal string DrainToString()
    {
        var result = ToString();
        if (_buffer is { } buffer)
        {
            _buffer = null;
            ArrayPool<char>.Shared.Return(buffer);
        }

        _length = 0;
        _atStartOfLine = true;
        _line = 0;
        _column = 0;
        IndentLevel = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCapacityCore(int required)
    {
        var buffer = _buffer;
        if (buffer is not null && (uint)required <= (uint)buffer.Length)
        {
            return;
        }

        GrowBuffer(buffer, required);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowBuffer(char[]? buffer, int required)
    {
        var capacity = buffer is null
            ? Math.Max(required, MinimumBufferCapacity)
            : Math.Max(required, buffer.Length <= int.MaxValue / 2 ? buffer.Length * 2 : int.MaxValue);
        var next = ArrayPool<char>.Shared.Rent(capacity);
        if (buffer is not null)
        {
            buffer.AsSpan(0, _length).CopyTo(next);
            ArrayPool<char>.Shared.Return(buffer);
        }

        _buffer = next;
    }

    private void AppendCore(ReadOnlySpan<char> text)
    {
        EnsureCapacityCore(_length + text.Length);
        text.CopyTo(_buffer.AsSpan(_length));
        _length += text.Length;
    }

    private void EnsureIndent()
    {
        if (!_atStartOfLine)
        {
            return;
        }

        var spaces = IndentLevel * 4;
        if (spaces > 0)
        {
            EnsureCapacityCore(_length + spaces);
            _buffer!.AsSpan(_length, spaces).Fill(' ');
            _length += spaces;
            _column += spaces;
        }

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
