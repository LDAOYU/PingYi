using System;
using System.Drawing;

namespace PingYi;

internal enum PointerChange { None, Moved, Ready }

internal sealed class PointerTracker
{
    private readonly int dwellMs;
    private readonly int tolerance;
    private bool tracking;
    private long since;

    public PointerTracker(int tolerance, int dwellMs = 1500)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        ArgumentOutOfRangeException.ThrowIfLessThan(dwellMs, 1);
        this.dwellMs = dwellMs;
        this.tolerance = tolerance;
    }

    public Point Anchor { get; private set; }
    public bool IsReady { get; private set; }

    // A manual refresh consumes the dwell, too.
    public void MarkReady() => IsReady = tracking;

    public void Reset()
    {
        tracking = false;
        IsReady = false;
        Anchor = default;
        since = 0;
    }

    public PointerChange Sample(Point point, long nowMs)
    {
        // Keep the first sample as the center so slow drift cannot creep past
        // the tolerance. Clip the deltas before squaring even on extreme coordinates.
        long dx = (long)point.X - Anchor.X;
        long dy = (long)point.Y - Anchor.Y;
        if (!tracking || Math.Abs(dx) > tolerance || Math.Abs(dy) > tolerance ||
            dx * dx + dy * dy > (long)tolerance * tolerance)
        {
            tracking = true;
            IsReady = false;
            Anchor = point;
            since = nowMs;
            return PointerChange.Moved;
        }

        if (IsReady || nowMs < since || unchecked((ulong)(nowMs - since)) < (ulong)dwellMs)
            return PointerChange.None;

        IsReady = true;
        return PointerChange.Ready;
    }
}
