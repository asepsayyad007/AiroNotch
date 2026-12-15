// Adapted from Fuwni/dynamic-island-windows (MIT License, Copyright (c) 2026 mykolaichechelnytskyi)
using System.Windows;

namespace AiroSharePlay.DynamicIsland;

/// <summary>
/// Steps the Dynamic Island aside when the cursor flies quickly across the top edge toward
/// underlying window tabs, and restores it cleanly when the cursor slows down or rests on it.
/// </summary>
public sealed class CursorYield
{
    public const double FastPxPerSec = 1200;
    public const int DwellMs = 320;
    public const double StillPx = 6;

    readonly List<(long Ms, Point P)> _trail = [];
    bool _wasInside;
    long _stillSince;
    Point _stillAt;

    public bool Yielding { get; private set; }

    /// <summary>
    /// Evaluates cursor motion (physical screen coordinates, timestamp in ms).
    /// Returns +1 when yielding begins, -1 when yielding ends, 0 otherwise.
    /// </summary>
    public int Step(long ms, Point cursor, bool inside, bool atTopEdge, bool windowUnder, bool fullscreen)
    {
        _trail.Add((ms, cursor));
        while (_trail.Count > 2 && ms - _trail[0].Ms > 120) _trail.RemoveAt(0);
        bool entered = inside && !_wasInside;
        _wasInside = inside;

        if (!Yielding)
        {
            if (!inside || !windowUnder) return 0;
            if (!(fullscreen || (entered && Speed(ms) >= FastPxPerSec))) return 0;
            Yielding = true;
            _stillSince = ms;
            _stillAt = cursor;
            return 1;
        }

        if (!inside || !windowUnder) { Yielding = false; return -1; }
        if (fullscreen) return 0;
        if (atTopEdge) { Yielding = false; return -1; }
        if ((cursor - _stillAt).Length > StillPx) { _stillAt = cursor; _stillSince = ms; return 0; }
        if (ms - _stillSince < DwellMs) return 0;
        Yielding = false;
        return -1;
    }

    public bool Reset()
    {
        bool was = Yielding;
        Yielding = false;
        _wasInside = false;
        _trail.Clear();
        return was;
    }

    double Speed(long ms)
    {
        var last = _trail[^1];
        var first = last;
        for (int i = _trail.Count - 2; i >= 0; i--)
        {
            first = _trail[i];
            if (ms - first.Ms >= 60) break;
        }
        long dt = last.Ms - first.Ms;
        return dt > 0 ? (last.P - first.P).Length * 1000.0 / dt : 0;
    }
}
