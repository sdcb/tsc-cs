using System.Text;

namespace TypeScriptCS.Emit;

public sealed class CodeWriter
{
    private readonly StringBuilder _builder = new(1024);
    private bool _atStartOfLine = true;

    public int IndentLevel { get; set; }

    public void Write(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        EnsureIndent();
        _builder.Append(text);
    }

    public void Write(char value)
    {
        EnsureIndent();
        _builder.Append(value);
    }

    public void WriteLine(string text = "")
    {
        if (text.Length != 0)
        {
            Write(text);
        }

        _builder.Append('\n');
        _atStartOfLine = true;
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
        _atStartOfLine = false;
    }
}
