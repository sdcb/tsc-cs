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

    public void EnsureCapacity(int capacity) => _builder.EnsureCapacity(capacity);

    public void Write(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        EnsureIndent();
        _builder.Append(text);
        Advance(text);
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

    private void Advance(string text)
    {
        var lastLineBreak = text.LastIndexOf('\n');
        if (lastLineBreak < 0)
        {
            _column += text.Length;
            return;
        }

        _line += text.Count(static character => character == '\n');
        _column = text.Length - lastLineBreak - 1;
        _atStartOfLine = _column == 0;
    }
}
