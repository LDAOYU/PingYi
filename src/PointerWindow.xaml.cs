using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Area = System.Drawing.Rectangle;
using Forms = System.Windows.Forms;

namespace PingYi;

public partial class PointerWindow : Window
{
    private readonly Settings initial;
    private PointerPreview? preview;
    private bool queued, closed;
    internal Settings? Result;
    internal PointerWindow(Settings settings, string? shortcut = null)
    {
        initial = settings;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Pair(Delay, DelayValue);
        Pair(Radius, RadiusValue);
        Pair(BoxWidth, WidthValue);
        Pair(BoxHeight, HeightValue);
        ShortcutHint.Text = Ui.F("按住 {0} 预览新位置，松开后翻译。",
            string.IsNullOrWhiteSpace(shortcut) ? Ui.T("重定位快捷键") : shortcut);
        AutoMove.Checked += (_, _) => UpdateBehavior();
        AutoMove.Unchecked += (_, _) => UpdateBehavior();
        LoadValues(settings);
        BoxWidth.ValueChanged += (_, _) => QueuePreview();
        BoxHeight.ValueChanged += (_, _) => QueuePreview();
        ShowPreview.Checked += (_, _) => QueuePreview();
        ShowPreview.Unchecked += (_, _) => ClosePreview();
        Loaded += (_, _) => QueuePreview();
        LocationChanged += (_, _) => QueuePreview();
        SizeChanged += (_, _) => QueuePreview();
        DpiChanged += (_, _) => QueuePreview();
        StateChanged += (_, _) => QueuePreview();
        IsVisibleChanged += (_, _) => { if (IsVisible) QueuePreview(); else ClosePreview(); };
    }

    private void UpdateBehavior()
    {
        Behavior.Text = AutoMove.IsChecked == true
            ? Ui.T("开启鼠标圈后，鼠标首次停稳时自动翻译。翻译后可在框内自由移动，移出框并再次停稳后更新译文。")
            : Ui.T("开启鼠标圈后，鼠标首次停稳时自动翻译。翻译后可在框内自由移动，只有使用快捷键才会切换翻译区域。");
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        ClosePreview();
        base.OnClosed(e);
    }

    private void ClosePreview()
    {
        var window = preview;
        preview = null;
        if (window?.IsVisible == true) window.Close();
    }

    // Coalesce slider and DPI/layout changes, measuring the final HWND in
    // physical pixels. The preview never reads the desktop or starts a session.
    private void QueuePreview()
    {
        if (closed || queued || !IsLoaded) return;
        queued = true;
        Dispatcher.InvokeAsync(() =>
        {
            queued = false;
            if (closed || !IsVisible || WindowState == WindowState.Minimized) { ClosePreview(); return; }
            var dialog = Native.Physical(this);
            var screen = Forms.Screen.FromRectangle(dialog);
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            MaxHeight = Math.Max(200, screen.WorkingArea.Height / scale - 24);
            int width = Math.Min((int)BoxWidth.Value, screen.Bounds.Width);
            int height = Math.Min((int)BoxHeight.Value, screen.Bounds.Height);
            bool limited = width < BoxWidth.Value || height < BoxHeight.Value;
            PreviewInfo.Text = limited ? Ui.F("受当前屏幕限制，实际 {0} × {1} 像素", width, height)
                : Ui.F("{0} × {1} 像素", width, height);
            PreviewInfo.Foreground = limited ? Native.Ink("#9C5413") : (Brush)FindResource("Green");
            if (ShowPreview.IsChecked != true) return;

            // Keep clear of the taskbar where possible. As in the actual
            // pointer session the physical display bounds are the hard limit.
            var work = screen.WorkingArea;
            if (width > work.Width || height > work.Height) work = screen.Bounds;
            var region = Place(dialog, work, width, height, (int)Math.Round(18 * scale));
            if (preview == null)
            {
                preview = new PointerPreview(region, dialog) { Owner = this };
                preview.Open();
            }
            else preview.MoveTo(region, dialog);
        }, DispatcherPriority.Loaded);
    }

    private static Area Place(Area dialog, Area work, int w, int h, int gap)
    {
        int cx = dialog.Left + (dialog.Width - w) / 2;
        int cy = dialog.Top + (dialog.Height - h) / 2;
        Area At(int x, int y) => new(Math.Clamp(x, work.Left, work.Right - w),
            Math.Clamp(y, work.Top, work.Bottom - h), w, h);
        var avoid = Area.Inflate(dialog, gap, gap);
        return new[]
        {
            At(avoid.Right, cy), At(avoid.Left - w, cy),
            At(cx, avoid.Bottom), At(cx, avoid.Top - h)
        }.OrderBy(r =>
        {
            var overlap = Area.Intersect(r, avoid);
            return overlap.Width * overlap.Height;
        }).First();
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private static bool Parse(Slider slider, TextBox input, out double value)
    {
        string text = input.Text.Trim().Replace(',', '.').Replace('。', '.');
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value >= slider.Minimum && value <= slider.Maximum
            && Math.Abs(value - Math.Round(value, slider.TickFrequency < 1 ? 1 : 0)) < 0.000001;
    }

    private void Pair(Slider slider, TextBox input)
    {
        bool updating = false;
        void Show() => input.Text = slider.Value.ToString(slider == Delay ? "0.0" : "0", CultureInfo.InvariantCulture);
        slider.ValueChanged += (_, _) => { if (!updating) Show(); };
        input.TextChanged += (_, _) =>
        {
            Note.Visibility = Visibility.Collapsed;
            if (!Parse(slider, input, out var value)) return;
            updating = true;
            slider.Value = value;
            updating = false;
        };
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        Show();
    }

    private void LoadValues(Settings s)
    {
        DelayValue.Text = (s.PointerDwellMs / 1000d).ToString("0.0", CultureInfo.InvariantCulture);
        WidthValue.Text = s.PointerWidth.ToString();
        HeightValue.Text = s.PointerHeight.ToString();
        RadiusValue.Text = s.PointerRadius.ToString();
        Frame.IsChecked = s.PointerFrame;
        AutoMove.IsChecked = s.PointerAutoMove;
        UpdateBehavior();
        Note.Visibility = Visibility.Collapsed;
    }

    private void Reset(object sender, RoutedEventArgs e) => LoadValues(new Settings());

    private void Save(object sender, RoutedEventArgs e)
    {
        foreach (var (slider, input) in new[] {(Delay, DelayValue),(Radius, RadiusValue),(BoxWidth, WidthValue),(BoxHeight, HeightValue)})
        {
            if (Parse(slider, input, out _)) continue;
            Note.Visibility = Visibility.Visible;
            Note.Text = slider == Delay ? Ui.F("请填写 {0}。最多保留一位小数。", input.ToolTip)
                : Ui.F("请填写 {0}。请使用整数。", input.ToolTip);
            input.Focus();
            input.SelectAll();
            return;
        }
        var value = initial with
        {
            PointerDwellMs = (int)Math.Round(Delay.Value * 1000),
            PointerWidth = (int)BoxWidth.Value,
            PointerHeight = (int)BoxHeight.Value,
            PointerRadius = (int)Radius.Value,
            PointerFrame = Frame.IsChecked == true,
            PointerAutoMove = AutoMove.IsChecked == true
        };
        try { value.Save(!string.IsNullOrEmpty(value.SavedKey)); }
        catch { Note.Text = Ui.T("设置保存失败，请检查用户文件夹写入权限。"); Note.Visibility = Visibility.Visible; return; }
        Result = value;
        DialogResult = true;
    }
}

internal sealed class PointerPreview : DesktopWindow
{
    private Area dialog;
    private static readonly Brush Mint = Native.Ink("#7BF5D8");
    private static readonly Brush Navy = Native.Ink("#ED102F3A");
    private static readonly Brush Fill = Native.Ink("#0D24D6A8");

    internal PointerPreview(Area region, Area dialog) : base(region)
    {
        this.dialog = dialog;
        IsHitTestVisible = false;
        Focusable = false;
    }

    protected override void Configure()
    {
        // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TRANSPARENT
        Native.SetWindowLongW(Hwnd, -20, Native.GetWindowLongW(Hwnd, -20) | 0x08080020);
        HwndSource.FromHwnd(Hwnd).AddHook(Hook);
    }

    private static nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x84) { handled = true; return -1; }
        if (msg == 0x21) { handled = true; return 3; }
        return 0;
    }

    internal void MoveTo(Area region, Area owner)
    {
        if (region == Region && dialog == owner) return;
        dialog = owner;
        Region = region;
        Position();
        InvalidateVisual();
    }

    protected override void Paint(DrawingContext dc, double scale)
    {
        double w = Region.Width, h = Region.Height;
        var full = new Rect(0, 0, w, h);
        var free = full;
        // Large boxes can be wider than the space on either side. Cut out the
        // dialog so the preview can never cover its controls or validation text.
        var cover = Rect.Intersect(full, new Rect(dialog.X - Region.X, dialog.Y - Region.Y, dialog.Width, dialog.Height));
        if (!cover.IsEmpty)
        {
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(full), new RectangleGeometry(cover)));
            free = new[]
            {
                new Rect(0, 0, cover.Left, h), new Rect(cover.Right, 0, w - cover.Right, h),
                new Rect(0, 0, w, cover.Top), new Rect(0, cover.Bottom, w, h - cover.Bottom)
            }.OrderByDescending(r => Math.Min(r.Width / 4, r.Height)).First();
        }
        var frame = new Rect(2, 2, w - 4, h - 4);
        dc.DrawRectangle(Fill, new Pen(Navy, 3), frame);
        dc.DrawRectangle(null, new Pen(Mint, 1.5) { DashStyle = new DashStyle(new[] { 5d, 3d }, 0) }, frame);
        var corner = new Pen(Mint, 3);
        double length = Math.Min(17 * scale, Math.Min(w, h) / 5);
        foreach (int sx in new[] { 1, -1 })
        foreach (int sy in new[] { 1, -1 })
        {
            var start = new Point(sx > 0 ? 2 : w - 2, sy > 0 ? 2 : h - 2);
            dc.DrawLine(corner, start, start + new Vector(sx * length, 0));
            dc.DrawLine(corner, start, start + new Vector(0, sy * length));
        }
        if (free.Width >= 86 && free.Height >= 36)
        {
            var label = Native.Label(Ui.F("{0} × {1} 像素", Region.Width, Region.Height), 14 * scale, Mint);
            if (label.Width + 34 * scale > free.Width || label.Height + 24 * scale > free.Height)
                label = Native.Label($"{Region.Width}×{Region.Height}", 11, Mint);
            var badge = new Rect(0, 0, label.Width + 20, label.Height + 10);
            badge.X = Math.Round(free.X + (free.Width - badge.Width) / 2);
            badge.Y = Math.Round(free.Y + (free.Height - badge.Height) / 2);
            dc.DrawRoundedRectangle(Navy, new Pen(Mint, 1), badge, 7, 7);
            dc.DrawText(label, new Point(badge.X + 10, badge.Y + 5));
        }
        if (!cover.IsEmpty) dc.Pop();
    }
}
