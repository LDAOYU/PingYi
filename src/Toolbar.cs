using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Area = System.Drawing.Rectangle;
using Forms = System.Windows.Forms;

namespace PingYi;

internal sealed class Toolbar : Window
{
    private readonly TextBlock status;
    private readonly Button pause;
    private readonly Area region;
    private readonly Area work;

    private Toolbar(Area region, Action toggle, Action refresh, Action end)
    {
        this.region = region;
        work = Forms.Screen.FromRectangle(region).WorkingArea;
        WindowStyle = WindowStyle.None;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 12;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Width = 252;
        Height = 36;
        Left = region.X;
        Top = region.Y;
        var panel = new StackPanel {Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center};
        status = new TextBlock { Text="识别中…", Foreground=Native.Ink("#8CEFD6"), Width=94, VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center };
        panel.Children.Add(status);
        panel.Children.Add(new Border{ Width=1,Height=13,Background=Native.Ink("#426071") });
        Button Add(string label, Action click)
        {
            var b = new Button { Content = label, Width=50, Padding=new Thickness(2,4,2,4), Foreground=Brushes.White };
            b.Click += (_, _) => click();
            panel.Children.Add(b);
            return b;
        }
        pause = Add("原文", toggle);
        Add("刷新", refresh);
        Add("结束", end);
        Content = new Border { Background=Native.Ink("#FA142C38"), BorderBrush=Native.Ink("#506371"), BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(9), Child = panel };
        SourceInitialized += (_,_) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongW(h,-20,Native.GetWindowLongW(h,-20)|0x08000080);
        };
        ContentRendered += (_, _) => Position();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Position, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal static Toolbar? TryOpen(Area region, Action toggle, Action refresh, Action end)
    {
        var screen = Forms.Screen.FromRectangle(region);
        if (screen.Bounds == region) return null;
        var t = new Toolbar(region,toggle,refresh,end) {Opacity = 0};
        t.Show();
        t.Position();
        return t;
    }

    private void Position()
    {
        if (!IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(Width * dpi.DpiScaleX), h = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        int left = Math.Clamp(region.Right - w, work.Left, Math.Max(work.Left,work.Right - w));
        int top = region.Top - h - 7;
        if (top < work.Top) top = region.Bottom + 7;
        if (!work.Contains(new Area(left,top,w,h))) { Hide(); return; }
        Native.SetWindowPos(new WindowInteropHelper(this).Handle,-1,left,top,w,h,0x10);
        Opacity = 1;
    }
    public void Status(string s, bool paused) { status.Text = s; pause.Content = paused ? "译文" : "原文"; }
}
