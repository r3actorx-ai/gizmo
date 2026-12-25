using Gizmo.Core.Library;

namespace Gizmo.Core.Playback;

public enum RepeatMode { Off, All, One }

/// <summary>The order in which songs play.</summary>
public sealed class PlayQueue
{
    private readonly Random _random;
    private List<LibraryItem> _items = new();
    private List<int> _order = new();
    private int _at = -1;

    public PlayQueue(Random? random = null) => _random = random ?? new Random();

    public RepeatMode Repeat { get; set; }
    public bool Shuffle { get; private set; }
    public LibraryItem? Current => _at >= 0 && _at < _order.Count ? _items[_order[_at]] : null;
    public int Count => _items.Count;

    public void Set(IReadOnlyList<LibraryItem> items, int start)
    {
        _items = items.ToList();
        Order(_items.Count == 0 ? -1 : Math.Clamp(start, 0, _items.Count - 1), start < 0);
    }

    public void SetShuffle(bool on)
    {
        if (on == Shuffle) return;
        Shuffle = on;
        Order(_at >= 0 && _at < _order.Count ? _order[_at] : -1, false);
    }

    private void Order(int start, bool anyStart)
    {
        _order = Enumerable.Range(0, _items.Count).ToList();
        if (Shuffle)
        {
            for (int i = _order.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_order[i], _order[j]) = (_order[j], _order[i]);
            }
            if (start >= 0 && !anyStart) { _order.Remove(start); _order.Insert(0, start); }
            _at = start >= 0 ? 0 : -1;
        }
        else _at = start;
    }

    /// <summary>Moves on. <paramref name="automatic"/> is true when a song ended by itself.</summary>
    public LibraryItem? Next(bool automatic)
    {
        if (_items.Count == 0) return null;
        if (automatic && Repeat == RepeatMode.One) return Current;
        if (_at + 1 < _order.Count) _at++;
        else if (Repeat == RepeatMode.Off && automatic) return null;
        else if (Repeat == RepeatMode.Off) return null;
        else { if (Shuffle) Order(-1, true); _at = 0; }
        return Current;
    }

    public LibraryItem? Previous()
    {
        if (_items.Count == 0) return null;
        if (_at > 0) _at--;
        else if (Repeat == RepeatMode.All) _at = _order.Count - 1;
        return Current;
    }
}
