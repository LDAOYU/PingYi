using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Area = System.Drawing.Rectangle;

namespace PingYi;

// Positions and glyph measurements are in physical pixels. DesktopWindow has
// already neutralised the per-monitor WPF scale, so no second scaling is needed.
internal static class CaptionPainter
{
    private static readonly Brush DarkText = Native.Ink("#111927");
    private static readonly Typeface Traditional = new("Microsoft JhengHei UI, Microsoft YaHei UI");
    private static readonly Typeface Japanese = new("Yu Gothic UI, Meiryo, Microsoft YaHei UI");
    private static readonly Typeface Korean = new("Malgun Gothic, Segoe UI");
    private static readonly Typeface International = new("Segoe UI, Nirmala UI, Leelawadee UI");
    internal static Typeface FontFor(string tag) => tag switch
    {
        "zh-Hans" => Native.Font, "zh-Hant" => Traditional,
        "ja" => Japanese, "ko" => Korean, _ => International
    };
    private static FormattedText Text(string text, double size, Brush color, string tag = "zh-Hans")
    {
        var culture = CultureInfo.GetCultureInfo(tag);
        var flow = culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var glyphs = new FormattedText(text, culture, flow, FontFor(tag), size, color,
            null, TextFormattingMode.Ideal, 1);
        // Anchor RTL runs in a box starting at the same left edge as LTR runs.
        if (culture.TextInfo.IsRightToLeft) glyphs.MaxTextWidth = Math.Max(1,glyphs.WidthIncludingTrailingWhitespace);
        return glyphs;
    }

    // Access to layout is shared by production, live preview and the render tests.
    internal sealed record Layout(FormattedText Glyphs, Rect Background, Point Start, double Stretch, double Size);

    // Compare nearby labels on the same baseline. A single descender or
    // antialiased edge should not resize one menu entry relative to the others.
    private static (double Em, double Ink, double Center) RowMetrics(TextBoxHit hit, IReadOnlyList<Caption> all)
    {
        var b = hit.Bounds;
        double em = hit.FontPixels > 0 ? hit.FontPixels : b.Height / .91;
        double ink = hit.InkHeight > 0 ? hit.InkHeight : b.Height * .9;
        double cy = hit.InkCenterY ?? b.Y+b.Height*.5;
        if (hit.FontPixels <= 0 || all.Count == 1) return (em,ink,cy);
        List<double>? sizes = null, centers = null, heights = null;
        foreach (var other in all)
        {
            var h = other.Hit;
            if (h == hit || h.Rotation != hit.Rotation || h.InkCenterY is not double otherCenter ||
                h.InkHeight <= 0 || Math.Abs(h.FontPixels - em) > .135 * Math.Max(em,h.FontPixels) ||
                Math.Abs(otherCenter-cy) > .23 * em ||
                Math.Max(h.Bounds.Left-b.Right,b.Left-h.Bounds.Right) > em*10) continue;
            (sizes ??= new(){em}).Add(h.FontPixels);
            (heights ??= new(){ink}).Add(h.InkHeight);
            (centers ??= new(){cy}).Add(otherCenter);
        }
        static double Median(List<double> values)
        {
            values.Sort();
            return (values[(values.Count-1)/2]+values[values.Count/2])*.5;
        }
        return sizes == null ? (em,ink,cy) : (Median(sizes),Median(heights!),Median(centers!));
    }

    internal static Layout Fit(Caption item, IReadOnlyList<Caption> all, Area area, int percent, Brush foreground)
    {
        var hit = item.Hit;
        var b = hit.Bounds;
        var (em,ink,cy) = RowMetrics(hit,all);
        double cx = b.X + b.Width / 2d;
        // Chinese has a larger ink-to-em ratio than Latin. Anchor mostly on the
        // estimated source font size, so ascenders and descenders don't make each
        // menu item a different size. OCR padding is not part of the glyphs,
        // and lowercase-only words can have ink just over half an em tall.
        double target = em * Math.Clamp(.76 + .25 * ink / em, .93, 1);
        target = hit.FontPixels > 0 && hit.InkHeight > 0
            ? Math.Min(target, 1.8 * b.Height)
            : Math.Clamp(target, .78 * b.Height, 1.37 * b.Height);
        double desired = Math.Clamp(target * percent / 100d, 7, 300);
        double xpad = Math.Max(2, Math.Min(5, em * .14));
        double ypad = Math.Clamp(em * .075, 1, 3);
        double minX = Math.Max(area.Left, b.Left - Math.Max(xpad, desired * .48));
        double maxX = Math.Min(area.Right, b.Right + Math.Max(xpad, desired * .48));
        double minY = Math.Max(area.Top, Math.Min(b.Top - ypad, cy - desired * .56 - 1));
        double maxY = Math.Min(area.Bottom, Math.Max(b.Bottom + ypad, cy + desired * .56 + 1));
        // Share the whitespace between nearby controls. Do not allow a large font
        // override or a long label to paint over the adjacent line.
        foreach (var other in all)
        {
            var n = other.Hit.Bounds;
            if (n == b || n.Bottom < minY - desired || n.Top > maxY + desired) continue;
            if (n.Top < b.Bottom && n.Bottom > b.Top)
            {
                if (n.Right <= b.Left) minX = Math.Max(minX, Math.Ceiling((n.Right + b.Left) / 2d));
                if (n.Left >= b.Right) maxX = Math.Min(maxX, Math.Floor((n.Left + b.Right) / 2d));
            }
            if (n.Left < b.Right && n.Right > b.Left)
            {
                if (n.Bottom <= b.Top) minY = Math.Max(minY, Math.Ceiling((n.Bottom + b.Top) / 2d));
                if (n.Top >= b.Bottom) maxY = Math.Min(maxY, Math.Floor((n.Top + b.Bottom) / 2d));
            }
        }
        // A hit straddling a monitor boundary is clipped by each HWND. Use the
        // same layout on both monitors to avoid rendering the string twice.
        if (b.Left < area.Left || b.Right > area.Right) { minX=b.Left; maxX=b.Right; }
        if (b.Top < area.Top || b.Bottom > area.Bottom) { minY=b.Top; maxY=b.Bottom; }
        double width = Math.Max(2, maxX - minX - 1);
        double height = Math.Max(3, maxY - minY - 1);
        double size = Math.Round(desired*2)/2;
        var ft = Text(item.Text, size, foreground, item.TargetLanguage);
        if (ft.Width > width || ft.Extent > height)
        {
            double vertical = height / Math.Max(1, ft.Extent);
            // For short controls, spend a little width before shrinking the
            // font. Keeping a consistent height matters more than exact advance.
            double horizontal = Math.Max(.78, width / Math.Max(1, .86*ft.Width));
            size = Math.Max(Math.Min(size,8), Math.Floor(size * Math.Min(vertical, horizontal) * 2) / 2);
            ft = Text(item.Text, size, foreground, item.TargetLanguage);
        }
        if (ft.Width > width / .72)
        {
            ft.MaxTextWidth = width / .72;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        double sx = Math.Min(1, width / Math.Max(1, ft.Width));
        double textW = ft.Width * sx;
        double left = Math.Clamp(cx - textW/2, minX, Math.Max(minX, maxX-textW));
        double inkTop = Math.Clamp(cy-ft.Extent/2, minY, Math.Max(minY, maxY-ft.Extent));
        // OverhangAfter measures the bottom of the ink relative to the line box.
        // Centre the visible strokes, not the padded typographic line.
        double top = inkTop - (ft.Height + ft.OverhangAfter - ft.Extent);
        double x1 = Math.Floor(Math.Max(minX,Math.Min(b.Left-xpad,left-1)));
        double x2 = Math.Ceiling(Math.Min(maxX,Math.Max(b.Right+xpad,left+textW+1)));
        double y1 = Math.Floor(Math.Max(minY,Math.Min(b.Top-ypad,inkTop-1)));
        double y2 = Math.Ceiling(Math.Min(maxY,Math.Max(b.Bottom+ypad,inkTop+ft.Extent+1)));
        var box = new Rect(x1-area.X, y1-area.Y, Math.Max(1,x2-x1), Math.Max(1,y2-y1));
        var start = new Point(Math.Round(left-area.X),Math.Round(top-area.Y));
        return new Layout(ft,box,start,sx,size);
    }

    internal static void Paint(DrawingContext dc, IReadOnlyList<Caption> items, Area area, int style, int percent)
    {
        Caption[]? columns = null;
        for (int i=0; i<items.Count; i++)
        {
            var caption=items[i];
            if (!area.IntersectsWith(caption.Hit.Bounds)) continue;
            var c=caption.Hit.Background;
            Color bg=style switch
            {
                1=>Color.FromRgb(24,33,50),
                2=>Color.FromRgb(249,251,255),
                _ when c.A!=0=>Color.FromRgb(c.R,c.G,c.B),
                _=>Color.FromRgb(24,33,50)
            };
            Brush fg = bg.R * .299 + bg.G * .587 + bg.B * .114 > 148 ? DarkText : Brushes.White;
            if (caption.Hit.Vertical)
            {
                columns ??= items.Select(c => c with { Hit=c.Hit with {
                    Bounds=Swap(c.Hit.Bounds), InkCenterY=c.Hit.InkCenterX } }).ToArray();
                PaintColumn(dc,columns[i],columns,Swap(area),percent,fg,new SolidColorBrush(bg));
                continue;
            }
            PaintRow(dc,Fit(caption,items,area,percent,fg),new SolidColorBrush(bg));
        }
    }

    private static void PaintRow(DrawingContext dc,Layout layout,Brush background)
    {
        dc.DrawRoundedRectangle(background, null, layout.Background, 1, 1);
        dc.PushClip(new RectangleGeometry(layout.Background));
        dc.PushTransform(new TranslateTransform(layout.Start.X,layout.Start.Y));
        dc.PushTransform(new ScaleTransform(layout.Stretch,1));
        dc.DrawText(layout.Glyphs,new Point());
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static Area Swap(Area r) => new(r.Y,r.X,r.Height,r.Width);

    // Layout the column along the original baseline, then draw upright Han
    // characters from top to bottom for both directions of a rotated sidebar.
    private static void PaintColumn(DrawingContext dc, Caption item, Caption[] columns, Area area,
        int percent, Brush foreground, Brush background)
    {
        // Rotate a complete shaped line for scripts where stacking separate
        // glyphs would break words, spaces or joining (e.g. Arabic).
        if (item.TargetLanguage is not ("zh-Hans" or "zh-Hant" or "ja"))
        {
            var row = Fit(item,columns,area,percent,foreground);
            var bounds = row.Background;
            double cx = bounds.X + bounds.Width/2, cy = bounds.Y + bounds.Height/2;
            dc.PushTransform(new TranslateTransform(cy,cx));
            dc.PushTransform(new RotateTransform(item.Hit.Rotation));
            dc.PushTransform(new TranslateTransform(-cx,-cy));
            PaintRow(dc,row,background);
            dc.Pop();
            dc.Pop();
            dc.Pop();
            return;
        }
        var parts = new List<string>();
        var elements = StringInfo.GetTextElementEnumerator(item.Text);
        while (elements.MoveNext())
        {
            var symbol = elements.GetTextElement();
            if (!string.IsNullOrWhiteSpace(symbol)) parts.Add(symbol);
        }
        if (parts.Count == 0) return;
        var proxy = item with { Text = new string('中', parts.Count) };
        var layout = Fit(proxy,columns,area,percent,foreground);
        var r = layout.Background;
        var box = new Rect(r.Y,r.X,r.Height,r.Width);
        dc.DrawRoundedRectangle(background,null,box,1,1);
        dc.PushClip(new RectangleGeometry(box));
        int count = Math.Clamp((int)Math.Round(layout.Glyphs.Width/layout.Size),1,parts.Count);
        double advance = Math.Min(layout.Size*1.12, (box.Height-1)/count);
        double x = Math.Clamp(item.Hit.InkCenterY.GetValueOrDefault(
            item.Hit.Bounds.Y+item.Hit.Bounds.Height*.5)-area.Y,box.Left,box.Right);
        double y = layout.Start.X + layout.Glyphs.Width*layout.Stretch*.5;
        double size = Math.Max(1,Math.Min(layout.Size,Math.Min(box.Width,advance*.92)));
        x = Math.Clamp(x,box.Left+size*.5,Math.Max(box.Left+size*.5,box.Right-size*.5));
        y = Math.Clamp(y,box.Top+count*advance*.5,Math.Max(box.Top+count*advance*.5,box.Bottom-count*advance*.5));
        for (int j=0; j<count; j++)
        {
            var glyph = Text(j==count-1 && count<parts.Count ? "…" : parts[j],size,foreground,item.TargetLanguage);
            double centerY = y + (j-(count-1)*.5)*advance;
            dc.DrawText(glyph,new Point(Math.Round(x-glyph.Width*.5),
                Math.Round(centerY-glyph.Height-glyph.OverhangAfter+glyph.Extent*.5)));
        }
        dc.Pop();
    }

    public static void DrawSample(DrawingContext dc,double width,double height,int percent,
        string source, string original1, string original2, string target, string translation1, string translation2)
    {
        if(width<160 || height<70) return;
        var r = new Rect(0,0,width,height);
        dc.DrawRoundedRectangle(Native.Ink("#132E39"),null,r,10,10);
        var mint=Native.Ink("#88E9D2");
        var white=Native.Ink("#F5FCFF");
        double middle=width/2;
        dc.DrawLine(new Pen(Native.Ink("#34515A"),1),new Point(middle,15),new Point(middle,height-15));
        void Label(string s, double x, double y, double size, Brush color, string tag="zh-Hans")
        {
            var text=Text(s,size,color,tag);
            if (text.Width > middle-16) text=Text(s,size*(middle-16)/text.Width,color,tag);
            dc.DrawText(text,new Point(Math.Round(x-text.Width/2),Math.Round(y-(text.Height+text.OverhangAfter-text.Extent/2))));
        }
        double first=height*.47, second=height*.79;
        Label(Ui.T("原文"),width*.25,height*.19,12,mint,Ui.Current);
        Label(Ui.T("译文"),width*.75,height*.19,12,mint,Ui.Current);
        Label(original1,width*.25,first,19,white,source);
        Label(original2,width*.25,second,14,white,source);
        Caption Sample(double center,string cn,int em,int w)
        {
            var rect = new Area((int)Math.Round(width*.75-w*.5),(int)Math.Round(center-em*.46),w,(int)Math.Round(em*.92));
            return new Caption(new TextBoxHit(rect,"",System.Drawing.Color.FromArgb(19,46,57),em,center,em*.82),cn,target);
        }
        Paint(dc,new[]{ Sample(first,translation1,19,158),Sample(second,translation2,14,128) },
            new Area(0,0,(int)width,(int)height),0,percent);
    }
}
