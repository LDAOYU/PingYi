using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PingYi;
using Area = System.Drawing.Rectangle;
using Gdi = System.Drawing;
using Forms = System.Windows.Forms;

// Offline regression tests. DrawingVisual exercises WPF typography without opening windows.
internal static class Program
{
    private static readonly Area Screen = new(-731, -509, 440, 136);
    private static readonly List<string> Errors = new();
    private static int checks;
    private static void Check(bool ok, string reason)
    {
        checks++;
        if (!ok) Errors.Add(reason);
    }

    private static Caption Label(int x, int y, int w, int h, double em, double ink, string text) =>
        new(new TextBoxHit(new Area(Screen.X + x, Screen.Y + y, w, h), "Settings",
            default, em, Screen.Y + y + h / 2d, ink), text);

    private static CaptionPainter.Layout Fit(Caption item, int percent, Caption[]? all = null) =>
        CaptionPainter.Fit(item, all ?? new[]{item}, Screen, percent, Brushes.White);

    private static Area Raster(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var target = new RenderTargetBitmap(Screen.Width, Screen.Height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        int[] pixels = new int[Screen.Width * Screen.Height];
        target.CopyPixels(pixels, Screen.Width * 4, 0);
        int l = Screen.Width, r = 0, t = Screen.Height, b = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            // White strokes, excluding the dark card and low-coverage antialiasing.
            if (((pixels[i] >> 16) & 255) < 100) continue;
            int x = i % Screen.Width, y = i / Screen.Width;
            l = Math.Min(l, x);
            r = Math.Max(r, x + 1);
            t = Math.Min(t, y);
            b = Math.Max(b, y + 1);
        }
        return Area.FromLTRB(l, t, r, b);
    }

    private static void Scale()
    {
        var drift = new List<double>();
        var ratios = new List<double>();
        foreach (int em in new[]{12, 13, 14, 16, 18, 21, 24, 32, 36, 42, 48})
        {
            int h = (int)Math.Round(em * .91);
            var item = Label(60, 68 - h / 2, 320, h, em, em * .78, "新建项目");
            int last = 0;
            foreach (int percent in new[]{70, 100, 130, 160})
            {
                var layout = Fit(item, percent);
                var ink = Raster(dc => CaptionPainter.Paint(dc, new[]{item}, Screen, 1, percent));
                var refInk = Raster(dc =>
                {
                    dc.DrawRectangle(Native.Ink("#182132"), null, new Rect(0,0,Screen.Width,Screen.Height));
                    dc.PushTransform(new TranslateTransform(layout.Start.X, layout.Start.Y));
                    dc.PushTransform(new ScaleTransform(layout.Stretch, 1));
                    dc.DrawText(layout.Glyphs, new Point());
                    dc.Pop();
                    dc.Pop();
                });
                var tag = $"{em}px at {percent}%";
                Check(ink.Height > last, $"{tag} growth {last} -> {ink.Height}");
                last = ink.Height;
                double centerError = Math.Abs(ink.Top + ink.Height / 2d + Screen.Y - item.Hit.InkCenterY!.Value);
                double ratio = ink.Height / Math.Max(9, em * percent / 100d);
                drift.Add(centerError);
                ratios.Add(ratio);
                Check(ink == refInk, $"{tag} clipped, painted {ink}, uncut {refInk}");
                Check(centerError <= 1.5, $"{tag} Y drift {centerError:F1}px");
                // The side bearings of 新 and 目 intentionally differ, so compare
                // the advance center and allow extra room for asymmetric strokes.
                Check(Math.Abs(layout.Start.X + layout.Glyphs.Width/2 - 220) <= .51 &&
                    Math.Abs(ink.Left + ink.Width / 2d - 220) <= 1 + layout.Size * .08, $"{tag} X drift {ink}");
                Check(ratio is >= .75 and <= 1.15, $"{tag} stroke height {ratio:P1}");
            }
        }
        Console.WriteLine($"{drift.Count} WPF renders, max Y drift {drift.Max():F1}px, ink/em {ratios.Min():P1} to {ratios.Max():P1}.");
    }

    private static void Languages()
    {
        foreach (var (tag, text) in new[] { ("zh-Hant","開啟檔案"),("ja","ファイルを開く"),
            ("ko","파일 열기"),("en","Open File"),("ar","فتح ملف"),("he","פתיחת קובץ"),
            ("hi","फ़ाइल खोलें"),("th","เปิดไฟล์"),("ru","Открыть файл") })
        {
            var item = Label(90, 56, 260, 24, 24, 20, text) with { TargetLanguage=tag };
            var row = Raster(dc => CaptionPainter.Paint(dc, new[]{item}, Screen, 1, 100));
            Check(row.Width>24 && row.Height>8 && Math.Abs(row.Left+row.Width/2d-220)<6 &&
                Math.Abs(row.Top+row.Height/2d-68)<3,$"{tag} row missing or off center {row}");
            foreach (int angle in new[] {90,270})
            {
                var vertical = item with { Hit = item.Hit with {
                    Bounds = new Area(Screen.Left+210,Screen.Top+4,20,128), Rotation=angle,
                    InkCenterY=null, InkCenterX=Screen.Left+220, FontPixels=16, InkHeight=14 } };
                var column = Raster(dc => CaptionPainter.Paint(dc, new[]{vertical}, Screen, 1, 100));
                Check(column.Width>4 && column.Height>16 && Math.Abs(column.Left+column.Width/2d-220)<4 &&
                    Math.Abs(column.Top+column.Height/2d-68)<6,$"{tag} sidebar {angle} missing or off center {column}");
            }
        }
    }

    private static void Match()
    {
        // Same measured em, different English glyphs or extra OCR padding.
        foreach (int em in new[]{14, 20, 32, 48})
        foreach (double fraction in new[]{.54,.74,.95})
        {
            int ink = (int)Math.Round(em * fraction);
            double? baseline = null;
            foreach (int pad in new[]{0, 2, em / 3})
            {
                var item = Label(60, 40, 320, ink + pad * 2, em, ink, "新建项目");
                var fit = Fit(item, 100);
                baseline ??= fit.Size;
                Check(fit.Size >= em * .87 && fit.Size <= em * 1.06 &&
                    Math.Abs(fit.Size - baseline.Value) <= .5,
                    $"em {em}, ink {ink}+{pad}*2 => {fit.Size}");
            }
        }
    }

    private static void MonitorBoundary()
    {
        var item = Label(158, 56, 124, 24, 26, 22, "新建项目");
        foreach (bool horizontal in new[]{true, false})
        {
            Area first = new(Screen.Left, Screen.Top, horizontal ? Screen.Width/2 : Screen.Width,
                horizontal ? Screen.Height : Screen.Height/2);
            Area second = new(horizontal ? first.Right : first.Left, horizontal ? first.Top : first.Bottom,
                first.Width, first.Height);
            var a = CaptionPainter.Fit(item, new[]{item}, first, 130, Brushes.White);
            var b = CaptionPainter.Fit(item, new[]{item}, second, 130, Brushes.White);
            Check(a.Size == b.Size && a.Stretch == b.Stretch &&
                  first.Left + a.Start.X == second.Left + b.Start.X &&
                  first.Top + a.Start.Y == second.Top + b.Start.Y, "Inconsistent placement across monitors.");
        }
    }

    private static void OcrToLayout()
    {
        const int width = 250, height = 82;
        var sizes = new[]{12, 14, 16, 18, 20, 24, 28, 32, 36, 42, 48};
        var names = new[]{"camera", "OPTIONS", "Cancel", "Graphics", "Settings"};
        using var source = new Gdi.Bitmap(names.Length * width, sizes.Length * height,
            Gdi.Imaging.PixelFormat.Format32bppRgb);
        var cases = new List<(Area cell, string name, int size)>();
        using (var g = Gdi.Graphics.FromImage(source))
        {
            g.Clear(Gdi.Color.White);
            for (int row = 0; row < sizes.Length; row++)
            {
                using var font = new Gdi.Font("Segoe UI", sizes[row], Gdi.GraphicsUnit.Pixel);
                for (int col = 0; col < names.Length; col++)
                {
                    var cell = new Area(col * width, row * height, width, height);
                    Forms.TextRenderer.DrawText(g, names[col], font, cell, Gdi.Color.Black, Gdi.Color.White,
                        Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.HorizontalCenter |
                        Forms.TextFormatFlags.VerticalCenter);
                    cell.Offset(Screen.Location);
                    cases.Add((cell, names[col], sizes[row]));
                }
            }
        }
        var results = ScreenReader.ReadBitmapAsync(source, Screen.Location, "en-US", CancellationToken.None)
            .GetAwaiter().GetResult();
        var screen = new Area(Screen.Location, source.Size);
        var errors = new List<double>();
        foreach (var sample in cases)
        {
            var hit = results.FirstOrDefault(h => sample.cell.Contains(h.Bounds)
                && h.Text.Equals(sample.name,StringComparison.OrdinalIgnoreCase));
            if (hit == null) continue;
            var item = new Caption(hit, "设置");
            var fit = CaptionPainter.Fit(item, new[]{item}, screen, 100, Brushes.White);
            var error = Math.Abs(fit.Size / sample.size - 1);
            errors.Add(error);
            if (error >= .20) Console.WriteLine($"{sample.name} {sample.size}px, OCR {hit.Bounds.Height}px, measured {hit.FontPixels:F1}px, fitted {fit.Size}px");
        }
        Check(errors.Count >= cases.Count * .8, "Too few English labels recognized.");
        if (errors.Count == 0) return;
        Console.WriteLine($"{errors.Count} OCR to layout samples, mean size error {errors.Average():P1}, max {errors.Max():P1}.");
        Check(errors.Average() <= .10 && errors.Max() < .24, "High OCR to layout size error.");
    }

    private static void Neighbours()
    {
        var labels = new[]
        {
            Label(12, 14, 36, 13, 16, 12, "文件"),
            Label(53, 14, 39, 13, 16, 12, "编辑"),
            Label(98, 14, 46, 13, 16, 12, "保存并关闭所有窗口"),
            Label(14, 31, 126, 14, 16, 13, "打开文件"),
            Label(0, 0, 92, 11, 13, 10, "常规选项"),
            Label(368, 122, 72, 14, 16, 13, "首选项")
        };
        foreach (int percent in new[]{70, 100, 160})
        {
            var cards = new List<Rect>();
            foreach (var item in labels)
            {
                var fit = Fit(item, percent, labels);
                var rect = fit.Background;
                var ink = fit.Glyphs.BuildGeometry(new Point()).Bounds;
                var pos = new Rect(fit.Start.X + fit.Stretch * ink.X, fit.Start.Y + ink.Y,
                    fit.Stretch * ink.Width, ink.Height);
                var desc = $"{item.Text} at {percent}%";
                Check(new Rect(0,0,Screen.Width,Screen.Height).Contains(rect), $"{desc} outside screen {rect}");
                Check(cards.All(c => {var r = Rect.Intersect(c,rect); return r.IsEmpty || r.Width * r.Height == 0;}),
                    $"{desc} overlaps adjacent text");
                Check(Rect.Inflate(rect, .51, .51).Contains(pos), $"{desc} clipped {pos} in {rect}");
                cards.Add(rect);
            }
        }
    }

    private static void MenuAndColumns()
    {
        var menu = new[]
        {
            Label(15,50,24,15,16.5,13,"文件"),
            Label(48,49,44,17,15.1,15,"编辑"),
            Label(105,51,36,15,16.1,12,"视图"),
            Label(178,44,114,26,29,24,"大标题")
        };
        var fitted=menu.Select(c=>Fit(c,100,menu)).ToArray();
        Check(fitted.Take(3).Select(f=>f.Size).Distinct().Count()==1,"Different menu sizes despite a common baseline");
        Check(fitted[3].Size>25,"Headings affected by the menu font");
        foreach (int rotation in new[]{90,270})
        foreach (int percent in new[]{70,100,160})
        {
            var item = new Caption(new TextBoxHit(new Area(Screen.Left+200, Screen.Top+11,18,114),
                "Properties",default,19,null,17,rotation,Screen.Left+209),"属性");
            var bounds = Raster(dc=>CaptionPainter.Paint(dc,new[]{item},Screen,1,percent));
            Check(Math.Abs(bounds.X+bounds.Width/2d-209)<2.1 && Math.Abs(bounds.Y+bounds.Height/2d-68)<2.1,
                $"Column {rotation}° not centred at {percent}%: {bounds}");
            Check(bounds.Height>1.65*bounds.Width && bounds.Width >= 11,"Characters are not stacked upright");
        }
    }

    private static void TinyRows()
    {
        // The entire panel is on a monitor with a negative desktop origin.
        // Leave only 4 px between rows, alternating odd/even glyph heights.
        var rows = new List<Caption>();
        int top = 9;
        foreach (int em in Enumerable.Range(8,5))
        {
            int h = (int)Math.Round(em * .8);
            rows.Add(Label(22, top, 54, h, em, h, "打开文件"));
            rows.Add(Label(81, top, 33, h, em, h, "取消"));
            rows.Add(Label(119, top, 45, h, em, h, "另存为"));
            top += em+2;
        }
        var labels = rows.ToArray();
        var cards = new List<Rect>();
        foreach (var label in labels)
        {
            var fit = Fit(label,100,labels);
            var hit = label.Hit;
            var desc = $"Dense {hit.FontPixels}px {label.Text}";
            Check(Math.Abs(fit.Size-hit.FontPixels)<=1.25, $"{desc} fitted at {fit.Size}px");
            Check(cards.Select(card=>Rect.Intersect(card,fit.Background)).All(r=>r.Width<=0 || r.Height<=0),
                $"{desc} overlaps another label");
            cards.Add(fit.Background);
            // Render all neighbours before measuring each label's visible strokes.
            var ink = Raster(dc =>
            {
                dc.PushClip(new RectangleGeometry(fit.Background));
                CaptionPainter.Paint(dc,labels,Screen,1,100);
                dc.Pop();
            });
            double x = Screen.X+ink.X+ink.Width*.5;
            double y = Screen.Y+ink.Y+ink.Height*.5;
            Check(Math.Abs(x-(hit.Bounds.X+hit.Bounds.Width*.5))<=1.5 &&
                Math.Abs(y-hit.InkCenterY!.Value)<=1.5, $"{desc} shifted: {ink}");
            Check(ink.Height>=hit.FontPixels-2 && ink.Height<=hit.FontPixels+2,
                $"{desc} rendered at {ink.Height}px instead of physical scale");
        }
    }

    private static void CheckTinyFixture(string name,int em,Area screen,Caption[] labels)
    {
        // Independent reference: centres of TinyTest.Panel cells in source ems.
        // Comparing only to the OCR boxes would miss a 2x or 3x coordinate leak.
        var controls = new Dictionary<string,(double X,double Y)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Project Settings"]=(13,1.3), ["File"]=(3,3.7), ["Edit"]=(8.5,3.7),
            ["View"]=(14.5,3.7), ["Help"]=(21.5,3.7),
            ["Save changes before closing"]=(13,6.1), ["This action cannot be undone"]=(13,7.8),
            ["Check for updates"]=(13,9.5), ["Your project was saved successfully"]=(13,11.2),
            ["Open File"]=(4.5,14.6), ["Cancel"]=(13,14.6), ["Save As"]=(21.5,14.6)
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double maxOffset = 0, maxSizeError = 0;
        foreach (var label in labels)
        {
            string key = label.Hit.Text.TrimEnd('.');
            if (!controls.TryGetValue(key,out var cell)) continue;
            Check(seen.Add(key), $"{name} duplicate {key}");
            var fit = CaptionPainter.Fit(label,labels,screen,100,Brushes.White);
            double dx = fit.Start.X+fit.Glyphs.Width*fit.Stretch/2 - (screen.Width/2-13*em+cell.X*em);
            double dy = fit.Start.Y+fit.Glyphs.Height+fit.Glyphs.OverhangAfter-fit.Glyphs.Extent/2 -
                        ((screen.Height-17*em)/2+cell.Y*em);
            maxOffset = Math.Max(maxOffset,Math.Max(Math.Abs(dx),Math.Abs(dy)));
            maxSizeError = Math.Max(maxSizeError,Math.Abs(fit.Size-em));
            Check(label.Hit.Rotation==0 && Math.Abs(dx)<=3 && Math.Abs(dy)<=3,
                $"{name} {key} outside original cell, delta {dx:F1},{dy:F1}");
            Check(Math.Abs(fit.Size-em)<=2.5, $"{name} {key} {em}px fitted at {fit.Size}px");
        }
        Check(seen.Count>=5, $"{name} too few translated controls ({seen.Count})");
        Console.WriteLine($"{name}: {seen.Count} dictionary labels, max X/Y offset {maxOffset:F1}px, max size error {maxSizeError:F1}px.");
    }

    // Render the exact synthetic panels from OrientationTest and TinyTest using
    // the shipping dictionary, measured positions and WPF painter.
    private static void Fixture(int em,string? tinyTheme=null)
    {
        string dir=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../build"));
        string name=tinyTheme==null ? $"compact-{em}" : $"tiny-{tinyTheme}-{em}";
        string file=Path.Combine(dir,(tinyTheme==null ? "orientation-" : "")+name+".png");
        if (!File.Exists(file))
        {
            Console.WriteLine($"Skipping {name}; generate fixtures with {(tinyTheme==null ? "OrientationTest" : "TinyTest")}.");
            return;
        }
        using var bmp=new Gdi.Bitmap(file);
        var hits=ScreenReader.ReadBitmapAsync(bmp,Screen.Location,"en-US",CancellationToken.None).GetAwaiter().GetResult();
        var terms=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using var dictionary=new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("PingYi.glossary.tsv")!);
        while(dictionary.ReadLine() is { } line)
            if (line.Split('\t') is [var k,var v]) terms[k]=v;
        var labels = (from h in hits
                      let text = terms.GetValueOrDefault(h.Text) ?? terms.GetValueOrDefault(h.Text.TrimEnd('.'))
                      where text != null
                      select new Caption(h,text!)).ToArray();
        var screen=new Area(Screen.Location,bmp.Size);
        if (tinyTheme==null)
        {
            Check(labels.Count(l=>l.Hit.Vertical)>=4,"Too few translated sidebar captions");
            Check(labels.Count(l=>l.Hit.Rotation==180)>=1,"No translated upside-down control");
        }
        else CheckTinyFixture(name,em,screen,labels);
        var visual=new DrawingVisual();
        using (var dc=visual.RenderOpen())
        {
            dc.DrawImage(new BitmapImage(new Uri(file)),new Rect(0,0,bmp.Width,bmp.Height));
            CaptionPainter.Paint(dc,labels,screen,0,100);
        }
        var target=new RenderTargetBitmap(bmp.Width,bmp.Height,96,96,PixelFormats.Pbgra32);
        target.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using var fs=File.Create(Path.Combine(dir,$"translated-{name}.png"));
        png.Save(fs);
    }

    [STAThread]
    private static int Main()
    {
        Scale();
        Languages();
        Neighbours();
        MenuAndColumns();
        TinyRows();
        Fixture(14);
        Fixture(20);
        Fixture(10,"segoe-light");
        Fixture(11,"yahei-dark");
        Match();
        MonitorBoundary();
        OcrToLayout();
        foreach (string message in Errors.Take(20)) Console.WriteLine("FAIL " + message);
        Console.WriteLine($"CaptionTest {checks} checks, {Errors.Count} failed.");
        return Errors.Count == 0 ? 0 : 1;
    }
}
