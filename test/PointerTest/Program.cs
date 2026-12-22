using System;
using System.Drawing;
using PingYi;
using static PingYi.PointerChange;

int checks = 0;
void Check(bool valid, string message)
{
    if (!valid) throw new InvalidOperationException(message);
    checks++;
}

var tracker = new PointerTracker(5);
void Sample(int x, int y, long now, PointerChange expected, bool ready)
{
    var actual = tracker.Sample(new Point(x, y), now);
    Check(actual == expected && tracker.IsReady == ready,
        $"({x},{y}) at {now}: expected {expected}/{ready}, got {actual}/{tracker.IsReady}.");
}

// First sample, boundary of the radius, and exact timeout across a monitor seam.
Check(!tracker.IsReady, "A new tracker cannot already be ready.");
Sample(-2, -4, 500, Moved, false);
Sample(1, 0, 750, None, false);
Sample(-7, -4, 1999, None, false);
Sample(-2, 1, 2000, Ready, true);
Sample(-2, 1, 2000, None, true);
Sample(1, 0, 5000, None, true);
Check(tracker.Anchor == new Point(-2, -4), "Jitter shifted the anchor.");

// Both coordinates remain within the bounding square but the radius is exceeded.
Sample(2, 0, 5100, Moved, false);
Check(tracker.Anchor == new Point(2, 0), "Movement failed to replace the anchor.");
Sample(2, 0, 6599, None, false);
Sample(2, 0, 6600, Ready, true);
Sample(2, 0, long.MaxValue, None, true);

// Repeated one-pixel steps must accumulate against a fixed anchor.
tracker.Reset();
Check(!tracker.IsReady && tracker.Anchor.IsEmpty, "Reset retained the previous sample.");
Sample(0, 0, 0, Moved, false);
for (int x = 1; x <= 5; ++x) Sample(x, 0, x * 200L, None, false);
Sample(6, 0, 1200, Moved, false);
Sample(6, 0, 1500, None, false);
Sample(6, 0, 2699, None, false);
Sample(7, 0, 2700, Ready, true);
tracker.Reset();
Sample(6, 0, 2700, Moved, false);
Sample(6, 0, 4500, Ready, true);

// Zero tolerance, very long gaps, and arithmetic at full coordinate range.
tracker = new PointerTracker(0);
Sample(1, 2, long.MinValue, Moved, false);
Sample(1, 2, long.MaxValue - 1, Ready, true);
Sample(1, 3, long.MaxValue, Moved, false);
tracker = new PointerTracker(int.MaxValue);
Sample(int.MinValue, int.MinValue, 0, Moved, false);
Sample(int.MaxValue, int.MaxValue, 1, Moved, false);
Sample(0, 0, 2, Moved, false);
Sample(0, int.MaxValue, 1502, Ready, true);
try
{
    _ = new PointerTracker(-1);
    throw new InvalidOperationException("Negative tolerance was accepted.");
}
catch (ArgumentOutOfRangeException) { checks++; }
foreach (int delay in new[] {100, 600, 1500, 3200, 10000})
{
    tracker = new PointerTracker(12, delay);
    Sample(5, 9, 0, Moved, false);
    Sample(10, 8, delay-1, None, false);
    Sample(17, 9, delay, Ready, true);
    Sample(5, 3, delay+10000, None, true);
    Sample(18, 9, delay+10010, Moved, false);
    tracker.MarkReady();
    Sample(18, 9, delay+30000, None, true);
}
Console.WriteLine($"PointerTracker: {checks} assertions passed.");
