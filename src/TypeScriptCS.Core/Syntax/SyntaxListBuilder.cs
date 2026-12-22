namespace TypeScriptCS.Syntax;

// Small syntax lists dominate declaration and literal parsing. Keep the first three
// items inline so one-to-three-item lists allocate only their final array instead of
// a List<T> plus its minimum-capacity backing array.
internal struct SyntaxListBuilder<T>
    where T : class
{
    private T? _first;
    private T? _second;
    private T? _third;
    private List<T>? _overflow;
    private int _count;

    public int Count => _count;

    public T this[int index] => index switch
    {
        0 => _first!,
        1 => _second!,
        2 => _third!,
        _ => _overflow![index],
    };

    public void Add(T item)
    {
        switch (_count)
        {
            case 0:
                _first = item;
                break;
            case 1:
                _second = item;
                break;
            case 2:
                _third = item;
                break;
            default:
                if (_overflow is null)
                {
                    _overflow = new List<T>(4) { _first!, _second!, _third! };
                }

                _overflow.Add(item);
                break;
        }

        _count++;
    }

    public IReadOnlyList<T> ToList() => _count switch
    {
        0 => Array.Empty<T>(),
        1 => [_first!],
        2 => [_first!, _second!],
        3 => [_first!, _second!, _third!],
        _ => _overflow!,
    };
}
