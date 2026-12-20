namespace LogLens.Services.Input;

// A line source that can look ahead (to check what comes next) without losing lines
public class PeekableLines
{
    private readonly IEnumerator<string> _source;
    private readonly List<string> _ahead = new();
    private bool _done;

    public PeekableLines(IEnumerable<string> lines) => _source = lines.GetEnumerator();

    public IReadOnlyList<string> Peek(int count)
    {
        while (_ahead.Count < count && !_done)
        {
            if (_source.MoveNext()) _ahead.Add(_source.Current);
            else _done = true;
        }
        return _ahead.Count <= count ? _ahead.ToList() : _ahead.GetRange(0, count);
    }

    public bool HasMore => Peek(1).Count > 0;

    // Puts lines back in front, to be read again
    public void PushFront(IReadOnlyList<string> lines) => _ahead.InsertRange(0, lines);

    public bool TryNext(out string line)
    {
        if (_ahead.Count > 0)
        {
            line = _ahead[0];
            _ahead.RemoveAt(0);
            return true;
        }
        if (!_done && _source.MoveNext()) { line = _source.Current; return true; }
        _done = true;
        line = "";
        return false;
    }

    public IEnumerable<string> Rest()
    {
        while (TryNext(out var line)) yield return line;
    }
}
