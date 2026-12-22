using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace PingYi;

internal static class Native
{
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Pixel pt);
    [DllImport("user32.dll")] internal static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] internal static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32.dll")] internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint hwnd, nint after, int left, int top, int width, int height, int flags);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint hwnd, out AreaEdges rect);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)] internal struct AreaEdges { internal int Left, Top, Right, Bottom; }
    internal static Area Physical(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
        return Area.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
    }

    internal static SolidColorBrush Ink(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
    internal static readonly Typeface Font = new("Microsoft YaHei UI");
    internal static FormattedText Label(string text, double size, Brush ink, double dpi = 1) =>
        new(text, CultureInfo.GetCultureInfo(Ui.Current), FlowDirection.LeftToRight, CaptionPainter.FontFor(Ui.Current), size, ink,
            null, TextFormattingMode.Display, dpi);
}

// A separate HWND per display keeps each visual in a single Windows DPI context.
// All geometry passed to Paint is in physical device pixels relative to Area.
internal abstract class DesktopWindow : Window
{
    protected Area Region { get; set; }
    protected nint Hwnd;
    protected DesktopWindow(Area region)
    {
        Region = region;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Height = 1;
        ContentRendered += (_, _) => Align();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Align, System.Windows.Threading.DispatcherPriority.Loaded);
        Left = region.X;
        Top = region.Y;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
    }

    public void Open()
    {
        Hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowLongW(Hwnd, -20, Native.GetWindowLongW(Hwnd, -20) | 0x80); // WS_EX_TOOLWINDOW
        Configure();
        Show();
        Position();
    }

    private void Align()
    {
        // WPF may apply its own DPI-scaled suggested size after the first SetWindowPos.
        if (IsVisible && Native.Physical(this) != Region) Position();
    }

    public void Position() => Native.SetWindowPos(Hwnd, -1, Region.X, Region.Y, Region.Width, Region.Height, 0x0010);
    protected virtual void Configure() { }
    protected sealed override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var dpi = VisualTreeHelper.GetDpi(this);
        dc.PushTransform(new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY));
        Paint(dc, dpi.DpiScaleX);
        dc.Pop();
    }
    protected abstract void Paint(DrawingContext dc, double scale);
}

internal abstract class ClickThroughWindow : DesktopWindow
{
    public bool Protected { get; private set; }
    protected ClickThroughWindow(Area region) : base(region)
    {
        IsHitTestVisible = false;
        Focusable = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    protected override void Configure()
    {
        // Layered + WS_EX_TRANSPARENT passes mouse events through even to another process.
        Native.SetWindowLongW(Hwnd, -20, Native.GetWindowLongW(Hwnd, -20) | 0x08080020);
        HwndSource.FromHwnd(Hwnd).AddHook(Hook);
        Protected = Environment.OSVersion.Version.Build >= 19041 && Native.SetWindowDisplayAffinity(Hwnd, 0x11);
    }

    private static nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x84) { handled = true; return -1; } // HTTRANSPARENT
        if (msg == 0x21) { handled = true; return 3; } // MA_NOACTIVATE
        return 0;
    }
}

internal sealed class FindOverlay : ClickThroughWindow
{
    private static readonly Brush Active = Native.Ink("#5CFFE0"), Other = Native.Ink("#FFCA53");
    private static readonly Brush Shadow = Native.Ink("#CF112D38");
    private IReadOnlyList<Caption> matches = Array.Empty<Caption>();
    internal Area Current { get; private set; }

    internal FindOverlay(Area screen) : base(screen) {}
    internal void Mark(IReadOnlyList<Caption> results, Area current)
    {
        matches = results;
        Current = current;
        InvalidateVisual();
    }

    protected override void Paint(DrawingContext dc, double scale)
    {
        void Outline(Area bounds, bool current)
        {
            if (!bounds.IntersectsWith(Region)) return;
            double pad = (current ? 5 : 3) * scale, width = (current ? 3 : 1.5) * scale;
            var r = new Rect(bounds.Left - Region.Left - pad, bounds.Top - Region.Top - pad,
                bounds.Width + 2 * pad, bounds.Height + 2 * pad);
            dc.DrawRoundedRectangle(null, new Pen(Shadow, width + 2 * scale), r, pad, pad);
            dc.DrawRoundedRectangle(null, new Pen(current ? Active : Other, width), r, pad, pad);
        }
        foreach (var m in matches)
            if (m.Hit.Bounds != Current) Outline(m.Hit.Bounds, false);
        Outline(Current, true);
    }
}

internal sealed class TranslationWindow : ClickThroughWindow
{
    private IReadOnlyList<Caption> labels = Array.Empty<Caption>();
    private readonly int style;
    private readonly bool pointerFrame;
    private int fontPercent;
    private bool aiming;
    internal TranslationWindow(Area region, int style, bool pointerFrame = false, int fontPercent = 100) : base(region)
    {
        this.style = style;
        this.fontPercent = fontPercent;
        this.pointerFrame = pointerFrame;
    }

    internal void Update(IReadOnlyList<Caption> items)
    {
        if (labels.SequenceEqual(items)) return;
        labels = items;
        InvalidateVisual();
    }

    internal void SetFontPercent(int value)
    {
        if (fontPercent == value) return;
        fontPercent = value;
        InvalidateVisual();
    }

    internal void SetAiming(bool value)
    {
        if (aiming == value) return;
        aiming = value;
        InvalidateVisual();
    }

    // Keep the old HWND until WPF has submitted the new labels for composition.
    internal void AfterPaint(Action ready) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, ready);

    // Reuse a single transparent window during tracking. Only its physical
    // bounds change, even when the cursor moves onto a display with another DPI.
    internal void Follow(Area region)
    {
        Update(Array.Empty<Caption>());
        if (region == Region) return;
        bool resized = region.Size != Region.Size;
        Region = region;
        Position();
        if (resized) InvalidateVisual();
    }

    private static readonly Pen CornerShadow = new(Native.Ink("#BB0C3540"), 3);
    private static readonly Pen CornerMark = new(Native.Ink("#71F6DA"), 1.5);
    private void PaintFrame(DrawingContext dc, double scale)
    {
        double length = Math.Clamp(Math.Min(Region.Width, Region.Height) * .13, 8, 17 * scale);
        foreach (int sx in new[] {1, -1})
        foreach (int sy in new[] {1, -1})
        {
            var start = new Point(sx == 1 ? 2 : Region.Width - 2, sy == 1 ? 2 : Region.Height - 2);
            var x = start + new Vector(sx * length, 0);
            var y = start + new Vector(0, sy * length);
            dc.DrawLine(CornerShadow, start, x);
            dc.DrawLine(CornerShadow, start, y);
            dc.DrawLine(CornerMark, start, x);
            dc.DrawLine(CornerMark, start, y);
        }
    }

    protected override void Paint(DrawingContext dc, double scale)
    {
        if (aiming)
        {
            var rect = new Rect(1.5, 1.5, Region.Width - 3, Region.Height - 3);
            dc.DrawRectangle(Native.Ink("#0F28FAC4"), new Pen(CornerShadow.Brush,3), rect);
            dc.DrawRectangle(null, new Pen(CornerMark.Brush,1.5){DashStyle = DashStyles.Dash}, rect);
        }
        if (pointerFrame || aiming) PaintFrame(dc, scale);
        CaptionPainter.Paint(dc, labels, Region, style, fontPercent);
    }
}

internal sealed class Selection
{
    internal Func<KeyEventArgs,bool>? CancelKey { get; init; }
    internal string CancelLabel { get; init; } = "Esc";
    private readonly List<SelectorPane> panes = new();
    private Action<Area?>? finished;
    internal Pixel? Anchor;
    internal Pixel CursorPoint;
    internal bool Whole;

    internal void Begin(bool whole, Action<Area?> finish)
    {
        Whole = whole;
        finished = finish;
        CursorPoint = Forms.Cursor.Position;
        foreach (var s in Forms.Screen.AllScreens)
        {
            var pane = new SelectorPane(this, s.Bounds);
            panes.Add(pane);
            pane.Open();
        }
        var active = panes.FirstOrDefault(p => p.Contains(CursorPoint)) ?? panes[0];
        active.Activate();
        active.Focus();
    }

    internal Area Box => Anchor is { } a
        ? Area.FromLTRB(Math.Min(a.X, CursorPoint.X), Math.Min(a.Y, CursorPoint.Y),
            Math.Max(a.X, CursorPoint.X), Math.Max(a.Y, CursorPoint.Y))
        : Forms.Screen.FromPoint(CursorPoint).Bounds;
    internal void Move()
    {
        CursorPoint = Forms.Cursor.Position;
        foreach (var pane in panes) pane.InvalidateVisual();
    }
    internal void Finish(Area? bounds)
    {
        var done = finished;
        if (done == null) return;
        finished = null;
        Mouse.Capture(null);
        foreach (var pane in panes) pane.Close();
        panes.Clear();
        done(bounds);
    }
}
internal sealed class SelectorPane : DesktopWindow
{
    private readonly Selection pick;
    public bool Contains(Pixel p) => Region.Contains(p);
    private static readonly Brush Shade = Native.Ink("#77102135");
    private static readonly Brush Accent = Native.Ink("#55F0CE");
    public SelectorPane(Selection pick, Area screen) : base(screen)
    {
        this.pick = pick;
        Cursor = Cursors.Cross;
        MouseMove += (_, _) => pick.Move();
        MouseLeftButtonDown += (_, _) =>
        {
            pick.Move();
            if (pick.Whole) { pick.Finish(Region); return; }
            pick.Anchor = pick.CursorPoint;
            CaptureMouse();
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (pick.Anchor == null) return;
            pick.Move();
            var area = pick.Box;
            if (area.Width >= 30 && area.Height >= 14) pick.Finish(area);
            else { pick.Anchor = null; ReleaseMouseCapture(); pick.Move(); }
        };
        MouseRightButtonDown += (_, _) => pick.Finish(null);
        PreviewKeyDown += (_, e) =>
        {
            if (!(pick.CancelKey?.Invoke(e) ?? e.Key == Key.Escape) && e.SystemKey != Key.F4) return;
            e.Handled = true;
            pick.Finish(null);
        };
    }

    protected override void Paint(DrawingContext dc, double scale)
    {
        var full = new Rect(0, 0, Region.Width, Region.Height);
        dc.DrawRectangle(Native.Ink("#01000000"), null, full);
        if (pick.Anchor != null || pick.Whole)
        {
            var b = pick.Box;
            var r = new Rect(b.Left - Region.Left, b.Top - Region.Top, b.Width, b.Height);
            var mask = new GeometryGroup { FillRule = FillRule.EvenOdd };
            mask.Children.Add(new RectangleGeometry(full));
            mask.Children.Add(new RectangleGeometry(r));
            dc.DrawGeometry(Shade, null, mask);
            dc.DrawRectangle(null, new Pen(Accent, 3 * scale), r);
        }
        else dc.DrawRectangle(Shade, null, full);

        if (!Contains(pick.CursorPoint)) return;
        var x = pick.CursorPoint.X - Region.X;
        var y = pick.CursorPoint.Y - Region.Y;
        string cancel = pick.CancelLabel.Length == 0 ? Ui.T("右键") : pick.CancelLabel;
        var message = pick.Whole ? Ui.F("单击选择这块屏幕    ·    {0} 取消", cancel)
            : pick.Anchor == null ? Ui.F("拖动框选翻译区域    ·    {0} 取消", cancel)
            : Ui.F("{0} × {1}    ·    松开鼠标开始翻译", pick.Box.Width, pick.Box.Height);
        var ft = Native.Label(message, 14 * scale, Brushes.White);
        // Fit the full hint on narrow portrait monitors at high DPI.
        ft.MaxTextWidth = Math.Max(1, Region.Width - 32 * scale - 8);
        double w = ft.Width + 32 * scale, h = ft.Height + 18 * scale;
        var panel = new Rect(Math.Clamp(x + 18 * scale, 4, Math.Max(4, Region.Width - w - 4)),
            y + h + 24 * scale < Region.Height ? y + 21 * scale : y - h - 16 * scale, w, h);
        dc.DrawRoundedRectangle(Native.Ink("#122339"), new Pen(Accent, 1), panel, 8 * scale, 8 * scale);
        dc.DrawText(ft, new Point(panel.X + 16 * scale, panel.Y + 9 * scale));
    }
}
internal sealed record Caption(TextBoxHit Hit, string Text, string TargetLanguage = "zh-Hans");
