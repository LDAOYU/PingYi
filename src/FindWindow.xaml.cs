using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;

namespace PingYi;

public partial class FindWindow : Window
{
    internal event Action<string>? QueryChanged;
    internal event Action<int>? Step;
    private nint hwnd;
    private Area initialWork, target;
    private bool initial = true;

    public FindWindow()
    {
        InitializeComponent();
        Opacity = 0;
        Query.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            QueryChanged?.Invoke(Query.Text);
        };
        ShowMatch(0,0,"","");
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            initialWork = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
            Native.SetWindowLongW(hwnd,-20,Native.GetWindowLongW(hwnd,-20) | 0x80);
            if (Environment.OSVersion.Version.Build >= 19041) Native.SetWindowDisplayAffinity(hwnd,0x11);
        };
        Loaded += (_, _) => { Position(); Query.Focus(); };
        ContentRendered += (_, _) => { Position(); initial = false; Opacity = 1; };
        Activated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (IsActive) Keyboard.Focus(Query);
        },DispatcherPriority.Input);
        SizeChanged += (_, _) => Dispatcher.InvokeAsync(Position, DispatcherPriority.Loaded);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Position, DispatcherPriority.Loaded);
    }

    internal void ShowMatch(int current, int total, string original, string translation)
    {
        bool found = total > 0 && current > 0;
        Count.Text = found ? $"{current} / {total}" : string.IsNullOrWhiteSpace(Query.Text) ? "" : Ui.T("未找到");
        Previous.IsEnabled = Next.IsEnabled = found;
        Preview.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        if (!found) target = Area.Empty;
        if (Original.Text != original || Translation.Text != translation) Details.ScrollToTop();
        Original.Text = original;
        Translation.Text = translation;
    }

    private void MoveMatch(int delta)
    {
        if (Next.IsEnabled) Step?.Invoke(delta);
        Query.Focus();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => MoveMatch(-1);
    private void NextClick(object sender, RoutedEventArgs e) => MoveMatch(1);
    private void CloseFind(object sender, RoutedEventArgs e) => Close();

    private void HandleKey(object sender, KeyEventArgs e)
    {
        var mods = e.KeyboardDevice.Modifiers;
        if (e.Key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            MoveMatch(mods == ModifierKeys.Shift ? -1 : 1);
        }
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    internal void Avoid(Area physicalTarget)
    {
        target = physicalTarget;
        Position();
    }

    // Both the OCR rectangles and the HWND are in physical desktop coordinates.
    // Recheck after the details expand or a DPI transition changes the HWND size.
    private void Position()
    {
        if (!IsVisible || hwnd == 0) return;
        var rect = Native.Physical(this);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var work = initial ? initialWork : Forms.Screen.FromRectangle(rect).WorkingArea;
        int margin = Math.Max(6,rect.Width / 36);
        int left = work.Left + margin, right = Math.Max(left,work.Right - rect.Width - margin);
        int top = work.Top + margin, bottom = Math.Max(top,work.Bottom - rect.Height - margin);
        int middle = (left + right) / 2;
        int x = initial ? middle : Math.Clamp(rect.Left, work.Left, Math.Max(work.Left,work.Right-rect.Width));
        int y = initial ? top : Math.Clamp(rect.Top, work.Top, Math.Max(work.Top,work.Bottom-rect.Height));
        long Overlap(int px,int py)
        {
            var intersection = Area.Intersect(new Area(px,py,rect.Width,rect.Height),target);
            return (long)intersection.Width * intersection.Height;
        }
        long best = Overlap(x,y);
        if (best != 0)
        {
            foreach (var (px,py) in new[]{(middle,bottom),(middle,top),(left,top),(right,top),(left,bottom),(right,bottom)})
            {
                long overlap = Overlap(px,py);
                if (overlap >= best) continue;
                (x,y,best) = (px,py,overlap);
                if (best == 0) break;
            }
        }
        if (x != rect.Left || y != rect.Top)
            Native.SetWindowPos(hwnd,0,x,y,0,0,0x0015); // Keep size, z-order and focus.
    }
}
