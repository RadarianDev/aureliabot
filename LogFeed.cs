using System.Text;

public sealed class LogFeed : TextWriter
{
    private const int Capacity = 2000;
    private static readonly Queue<string> Lines = new();
    private static int _dropped;

    private readonly TextWriter _inner;
    private readonly StringBuilder _line = new();

    public LogFeed(TextWriter inner) => _inner = inner;

    public override Encoding Encoding => _inner.Encoding;

    public override void Write(char value)
    {
        _inner.Write(value);
        if (value == '\n')
        {
            Enqueue(_line.ToString());
            _line.Clear();
        }
        else if (value != '\r')
            _line.Append(value);
    }

    public override void Flush() => _inner.Flush();

    private static void Enqueue(string line)
    {
        lock (Lines)
        {
            Lines.Enqueue(line);
            while (Lines.Count > Capacity)
            {
                Lines.Dequeue();
                _dropped++;
            }
        }
    }

    public static int TakeDropped()
    {
        lock (Lines)
        {
            var dropped = _dropped;
            _dropped = 0;
            return dropped;
        }
    }

    public static IReadOnlyList<string> Take(Func<string, bool> fits)
    {
        var taken = new List<string>();
        lock (Lines)
            while (Lines.TryPeek(out var line) && fits(line))
                taken.Add(Lines.Dequeue());
        return taken;
    }

    public static void Clear()
    {
        lock (Lines)
        {
            Lines.Clear();
            _dropped = 0;
        }
    }
}
