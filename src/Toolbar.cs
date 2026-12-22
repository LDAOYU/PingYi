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
    private readonly Button pause, reload, stop;
    private string language = "";
    private readonly Area region;
    private readonly Area work;

    private Toolbar(Area region, Action toggle, Action refresh, Action end)
    {
        this.region = region;
        work = Forms.Screen.FromRectangle(region).WorkingArea;
        WindowStyle = WindowStyle.None;
        FontSize = 12;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Height = 36;
        Left = region.X;
        Top = region.Y;
        var panel = new StackPanel {Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center};
        status = new TextBlock { Foreground=Native.Ink("#8CEFD6"), VerticalAlignment=VerticalAlignment.Center,
            TextAlignment=TextAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
        panel.Children.Add(status);
        panel.Children.Add(new Border{ Width=1,Height=13,Background=Native.Ink("#426071") });
        Button Add(Action click)
        {
            var b = new Button { Padding=new Thickness(2,4,2,4), Foreground=Brushes.White };
            b.Click += (_, _) => click();
            panel.Children.Add(b);
            return b;
        }
        pause = Add(toggle);
        reload = Add(refresh);
        stop = Add(end);
        Status(Ui.T("识别中…"),false);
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
    public void Status(string s, bool paused)
    {
        if (language != Ui.Current)
        {
            language = Ui.Current;
            FontFamily = CaptionPainter.FontFor(language).FontFamily;
            // Reserve room for both states so pausing never moves the buttons.
            double ButtonWidth(string label) => Math.Max(50,
                Math.Ceiling(Native.Label(label,FontSize,Brushes.White).Width) + 20);
            pause.Width = Math.Max(ButtonWidth(Ui.T("原文")),ButtonWidth(Ui.T("译文")));
            reload.Content = Ui.T("刷新");
            stop.Content = Ui.T("结束");
            reload.Width = ButtonWidth((string)reload.Content);
            stop.Width = ButtonWidth((string)stop.Content);
            status.Width = language switch { "en"=>152, "ja" or "ko"=>132, _=>108 };
            Width = status.Width + pause.Width + reload.Width + stop.Width + 8;
            Position();
        }
        status.Text = s;
        pause.Content = paused ? Ui.T("译文") : Ui.T("原文");
    }
}
