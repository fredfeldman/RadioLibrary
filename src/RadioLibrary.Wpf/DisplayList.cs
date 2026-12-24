namespace RadioLibrary;

/// <summary>The displays of a feed, from any thread, without keeping them alive.</summary>
internal sealed class DisplayList<T> where T : class
{
    private readonly object _lock = new();
    private readonly List<WeakReference<T>> _displays = [];

    public void Attach(T display)
    {
        lock (_lock) _displays.Add(new(display));
    }

    public void Detach(T display)
    {
        lock (_lock) _displays.RemoveAll(r => !r.TryGetTarget(out var d) || d == display);
    }

    public List<T> Current()
    {
        var list = new List<T>();
        lock (_lock)
        {
            for (int i = _displays.Count - 1; i >= 0; i--)
            {
                if (_displays[i].TryGetTarget(out var d)) list.Add(d);
                else _displays.RemoveAt(i);
            }
        }
        return list;
    }
}
