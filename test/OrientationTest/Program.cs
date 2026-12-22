using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PingYi;

// Uses synthetic pixels exclusively. The physical screen origin deliberately
// lies to the left of and above the primary monitor.
internal static class Program
{
    private record Label(string Text, int Angle, bool Stacked = false)
    {
        public string Direction => Stacked ? "stack" : Angle.ToString("+0;-0;0");
    }
    private static readonly Label[] Menu =
    {
        new("Settings",0), new("New Project",90), new("Open File",-90), new("Options",180),
        new("Graphics",-90), new("Continue",180), new("Audio",0), new("Cancel",90),
        new("Inventory",180), new("Controls",0), new("Export",90), new("Preview",-90)
    };
    private static readonly Label[] Exploratory =
    {
        new("Settings",0), new("New Project",90), new("Open File",-90), new("Options",180),
        new("Graphics",-15), new("Continue",15), new("Audio",-30), new("Cancel",30),
        new("Inventory",45), new("Controls",-50), new("EXPORT",0,true), new("MENU",0,true)
    };
    private static readonly Point Origin = new(-1148,-941);
    private static readonly Size Cell = new(246,218);
    private static readonly string Build = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../build"));
    private static readonly Color Light = Color.FromArgb(242,246,252), Dark = Color.FromArgb(21,35,58);
    private static int checkedCount, correct, duplicates, misplaced, badSize, overlap, wrongAngle, shifted;

    private static Rectangle Draw(Bitmap image, Rectangle cell, Label label, bool dark, int em)
    {
        var background = dark ? Dark : Light;
        using (var g = Graphics.FromImage(image))
        {
            using var font = new Font("Segoe UI",em,FontStyle.Regular,GraphicsUnit.Pixel);
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.Alignment = format.LineAlignment = StringAlignment.Center;
            using var paper = new SolidBrush(background);
            using var ink = new SolidBrush(dark ? Light : Dark);
            g.FillRectangle(paper,cell);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.TranslateTransform(cell.Left+cell.Width/2f,cell.Top+cell.Height/2f);
            g.RotateTransform(label.Angle);
            if (label.Stacked)
            {
                for (int i=0; i<label.Text.Length; ++i)
                    g.DrawString(label.Text[i].ToString(),font,ink,0,(i-(label.Text.Length-1)/2f)*em*1.1f,format);
            }
            else g.DrawString(label.Text,font,ink,0,0,format);
        }
        int left = cell.Right, top = cell.Bottom, right = cell.Left, bottom = cell.Top;
        for (int y=cell.Top; y<cell.Bottom; ++y)
        for (int x=cell.Left; x<cell.Right; ++x)
        {
            if (Math.Abs(image.GetPixel(x,y).R-background.R)<45) continue;
            left = Math.Min(left,x); right = Math.Max(right,x+1);
            top = Math.Min(top,y); bottom = Math.Max(bottom,y+1);
        }
        if (left<=cell.Left || top<=cell.Top || right>=cell.Right || bottom>=cell.Bottom || left>=right || top>=bottom)
            throw new InvalidOperationException($"Clipped or empty fixture {label}");
        var rect = Rectangle.FromLTRB(left,top,right,bottom);
        rect.Offset(Origin);
        return rect;
    }

    private static string Norm(string text) => text.Trim().ToUpperInvariant();

    private static async Task<int> Run(string name, Label[] menu, int columns, bool dark, int em,
        bool verbose, bool observe = false, int mode = 0)
    {
        using var image = new Bitmap(columns*Cell.Width,(menu.Length+columns-1)/columns*Cell.Height,PixelFormat.Format32bppRgb);
        var expected = new List<(Label Label,Rectangle Ink,Rectangle Region)>();
        for (int i=0; i<menu.Length; ++i)
        {
            var cell = new Rectangle((i%columns)*Cell.Width,(i/columns)*Cell.Height,Cell.Width,Cell.Height);
            var ink = Draw(image,cell,menu[i],dark,em);
            cell.Offset(Origin);
            expected.Add((menu[i],ink,cell));
        }
        return await Check(name,image,expected,em,verbose,observe,mode);
    }

    private static async Task<int> Compact(int em, bool verbose, int mode)
    {
        // Two side rails around a dialog. Labels have a much smaller gap
        // between them than in the isolated matrix above.
        int rail = 2*em, row = 7*em, w = 34*em, h = 3*row;
        using var image = new Bitmap(w,h,PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(image)) g.Clear(Light);
        var expected = new List<(Label Label,Rectangle Ink,Rectangle Region)>();
        void Add(string text, int angle, bool dark, int x, int y, int width, int height)
        {
            var label = new Label(text,angle);
            var cell = new Rectangle(x,y,width,height);
            var ink = Draw(image,cell,label,dark,em);
            cell.Offset(Origin);
            expected.Add((label,ink,cell));
        }
        string[] left = {"Properties","Layers","History"};
        string[] right = {"Actions","Preview","Settings"};
        for (int i=0; i<3; ++i)
        {
            Add(left[i],-90,true,0,row*i,rail,row);
            Add(right[i],90,true,w-rail,row*i,rail,row);
        }
        Add("Project Settings",0,true,rail,0,w-2*rail,3*em);
        Add("Save changes before closing",0,false,rail,5*em,w-2*rail,rail);
        Add("This action cannot be undone",0,false,rail,7*em,w-2*rail,rail);
        Add("Discard",0,true,8*em,11*em,8*em,rail);
        Add("Save",0,true,18*em,11*em,8*em,rail);
        Add("Cancel",180,false,8*em,17*em,8*em,rail);
        Add("Apply",180,false,18*em,17*em,8*em,rail);
        return await Check("compact-"+em,image,expected,em,verbose,false,mode);
    }

    private static async Task<int> Check(string name, Bitmap image,
        List<(Label Label,Rectangle Ink,Rectangle Region)> expected, int em,
        bool verbose, bool observe, int mode)
    {
        image.Save(Path.Combine(Build,"orientation-"+name+".png"),ImageFormat.Png);
        var watch = Stopwatch.StartNew();
        var hits = mode==0
            ? await ScreenReader.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None)
            : await ScreenReader.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,mode);
        watch.Stop();
        if (verbose && mode==0 && name.StartsWith("axes"))
        {
            for (int m=1;m<=4;m++)
            {
                var raw=await ScreenReader.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,m);
                Console.WriteLine($"raw {m}: "+string.Join(" | ",raw.Select(h=>h.Text)));
            }
        }
        int count = 0, extra = 0;
        var deviations = new List<double>();
        foreach (var (label,ink,region) in expected)
        {
            var matches = hits.Where(h => Norm(h.Text)==Norm(label.Text)).ToArray();
            var nearby = hits.Where(h => region.Contains(h.Bounds.Left+h.Bounds.Width/2,h.Bounds.Top+h.Bounds.Height/2)).ToArray();
            extra += Math.Max(0,nearby.Length-1);
            var best = matches.FirstOrDefault(h =>
            {
                var b = h.Bounds;
                var overlap = Rectangle.Intersect(ink,b);
                double intersection = overlap.Width*overlap.Height;
                double union = ink.Width*ink.Height+b.Width*b.Height-intersection;
                return intersection/union>.42 && Math.Abs(b.Left+b.Right-ink.Left-ink.Right)<em
                    && Math.Abs(b.Top+b.Bottom-ink.Top-ink.Bottom)<em;
            });
            bool found = best!=null;
            bool rotated = best != null && best.Rotation != ((label.Angle+360)%360);
            if (best!=null) { ++count; deviations.Add(Math.Abs(best.FontPixels/em-1)); }
            if (!observe)
            {
                ++checkedCount;
                duplicates += Math.Max(0,matches.Length-1);
                if (best!=null)
                {
                    ++correct;
                    if (deviations.Last()>.25) ++badSize;
                    if (rotated) ++wrongAngle;
                    double center = best.Vertical ? ink.X + ink.Width/2d : ink.Y + ink.Height/2d;
                    double? measured = best.Vertical ? best.InkCenterX : best.InkCenterY;
                    if (measured==null || Math.Abs(center-measured.Value)>2.5) ++shifted;
                    // Catch a partially recognized upside-down word that would
                    // otherwise be painted a second time over the right answer.
                    overlap += nearby.Count(h=>h!=best && ink.IntersectsWith(h.Bounds));
                }
                else if (matches.Length>0) ++misplaced;
            }
            if (verbose || !found || nearby.Length>1 || (rotated && !observe))
                Console.WriteLine($"  {(found ? "ok" : "miss")} {label.Direction,5} {label.Text,-12} {ink} => "+
                    string.Join(" | ", nearby.Union(matches).Select(h=>$"{h.Text} {h.Bounds} {h.FontPixels:F1}px {h.Rotation}°")));
        }
        string font = deviations.Count==0 ? "" : $", mean font error {deviations.Average():P1}";
        Console.WriteLine($"  {name}: {count}/{expected.Count} text + position, {hits.Count} hits ({extra} extra fragments){font}, {watch.ElapsedMilliseconds} ms");
        return count;
    }

    private static async Task CheckCache()
    {
        using var image = new Bitmap(Cell.Width,Cell.Height,PixelFormat.Format32bppRgb);
        Draw(image,new Rectangle(Point.Empty,Cell),Menu[1],false,27);
        var cache = new ScreenCache();
        var initial = await cache.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,1);
        var rotated = await cache.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,2);
        var again = await cache.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,2);
        if (ReferenceEquals(initial,rotated) || !ReferenceEquals(again,rotated) ||
            !rotated.Any(hit=>hit.Rotation==90 && Norm(hit.Text)==Norm(Menu[1].Text)))
            throw new InvalidOperationException("The screen cache mixed up directions or did not reuse a static frame.");
        Console.WriteLine("  orientation-specific static frame cache passed.");
    }

    public static async Task<int> Main(string[] args)
    {
        Directory.CreateDirectory(Build);
        bool verbose = args.Contains("--verbose");
        // --baseline compares the identical bitmaps using only upright OCR.
        int direction = args.Contains("--baseline") ? 1 : 0;
        int light = await Run("axes-light",Menu,4,false,27,verbose,mode:direction);
        int dark = await Run("axes-dark",Menu,4,true,21,verbose,mode:direction);
        int small = await Compact(14,verbose,direction);
        int medium = await Compact(20,verbose,direction);
        if (args.Contains("--tiny"))
        {
            await Compact(11,verbose,direction);
            await Compact(12,verbose,direction);
        }
        if (direction==1)
        {
            Console.WriteLine($"Orientation baseline, horizontal OCR only: {correct}/{checkedCount} positions.");
            return 0;
        }
        int manual = 0;
        for (int mode=1; mode<=4; ++mode)
        {
            int angle = new[]{0,90,-90,180}[mode-1];
            var labels = Menu.Where(l=>l.Angle==angle).ToArray();
            manual += await Run("manual-"+mode,labels,3,mode%2==0,24,verbose,mode:mode);
        }
        await CheckCache();
        if (args.Contains("--observe"))
        {
            Console.WriteLine("Observational only (oblique angles and stacked letters)");
            await Run("light",Exploratory,4,false,27,verbose,true);
            await Run("dark",Exploratory,4,true,21,verbose,true);
        }
        if (args.Contains("--single"))
            foreach (var item in Exploratory)
                await Run(Norm(item.Text).Replace(" ",""),new[]{item},1,false,27,verbose,true);
        Console.WriteLine($"Orientation OCR: {correct}/{checkedCount} positions, {duplicates} exact duplicates, "+
            $"{overlap} extra overlapping words, {misplaced} misplaced, {wrongAngle} wrong directions, {badSize} badly scaled, {shifted} off-center.");
        return light>=9 && dark>=9 && small>=9 && medium>=10 && manual>=10 && duplicates==0 && misplaced<=1 &&
            overlap<=1 && badSize<=2 && shifted<=2 && wrongAngle==0 ? 0 : 1;
    }
}
