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
using System.Windows.Forms;
using PingYi;

// Synthetic English UI only. No desktop capture, translation or network.
internal static class Program
{
    private static readonly int[] Sizes = {8,9,10,11,12,14,18};
    private static readonly string Build = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../build"));
    private static readonly Point Origin = new(-2170,-720);
    private static readonly Color Light = Color.FromArgb(242,246,252), Dark = Color.FromArgb(21,35,58);
    private static readonly Color Button = Color.FromArgb(21,84,134);
    private sealed record Theme(string Id,string Font,bool Dark,bool Gdi);
    private static readonly Theme[] Themes =
    {
        new("segoe-light","Segoe UI",false,true),
        new("arial-dark","Arial",true,false),
        new("yahei-dark","Microsoft YaHei UI",true,true)
    };
    private sealed record Sample(int Em,string Kind,string Text,Rectangle Ink);
    private sealed record Result(Sample Sample,bool Full,string? Text,double Shift,double SizeError,
        bool BadPosition,int Duplicates,int WrongDirection);
    private static readonly List<Result> All = new();
    private static bool verbose;

    private static void Panel(Bitmap bitmap,Point origin,int em,Theme theme,List<Sample> labels)
    {
        var paper = theme.Dark ? Dark : Light;
        using (var g = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(paper))
            g.FillRectangle(brush,new Rectangle(origin,new Size(26*em,17*em)));
        void Add(string kind,string text,double x,double y,double w,double h,bool bold=false)
        {
            var back = kind=="button" ? Button : paper;
            var color = kind=="button" || theme.Dark ? Color.White : Dark;
            var cell = new Rectangle(origin.X+(int)Math.Round(em*x),origin.Y+(int)Math.Round(em*y),
                (int)Math.Round(em*w),(int)Math.Round(em*h));
            using (var g = Graphics.FromImage(bitmap))
            using (var font = new Font(theme.Font,em,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using (var bg = new SolidBrush(back))
            using (var fg = new SolidBrush(color))
            {
                g.FillRectangle(bg,cell);
                if (theme.Gdi)
                {
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    TextRenderer.DrawText(g,text,font,cell,color,back,TextFormatFlags.NoPadding |
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
                else
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
                    format.Alignment = format.LineAlignment = StringAlignment.Center;
                    g.DrawString(text,font,fg,cell,format);
                }
            }
            int l=cell.Right,t=cell.Bottom,r=cell.Left,b=cell.Top;
            for (int py=cell.Top; py<cell.Bottom; ++py)
            for (int px=cell.Left; px<cell.Right; ++px)
            {
                var p = bitmap.GetPixel(px,py);
                if (Math.Abs(p.R-back.R)+Math.Abs(p.G-back.G)+Math.Abs(p.B-back.B)<115) continue;
                l=Math.Min(l,px); r=Math.Max(r,px+1); t=Math.Min(t,py); b=Math.Max(b,py+1);
            }
            if (l<=cell.Left || r>=cell.Right || t>=b || l>=r)
                throw new InvalidOperationException($"Invalid synthetic label {theme.Id} {text} {em}px");
            var ink = Rectangle.FromLTRB(l,t,r,b);
            ink.Offset(Origin);
            labels.Add(new Sample(em,kind,text,ink));
        }
        Add("title","Project Settings",1,.2,24,2.2,true);
        Add("menu","File",.5,2.8,5,1.8);
        Add("menu","Edit",6,2.8,5,1.8);
        Add("menu","View",12,2.8,5,1.8);
        Add("menu","Help",19,2.8,5,1.8);
        Add("body","Save changes before closing.",1,5.3,24,1.6);
        Add("body","This action cannot be undone.",1,7,24,1.6);
        Add("body","Check for updates",1,8.7,24,1.6);
        Add("body","Your project was saved successfully.",1,10.4,24,1.6);
        Add("button","Open File",1,13.4,7,2.4);
        Add("button","Cancel",9.5,13.4,7,2.4);
        Add("button","Save As",18,13.4,7,2.4);
    }

    private static double P95(double[] values) => values.Length==0 ? 0 : values.Order().ElementAt((int)Math.Ceiling(.95*values.Length)-1);
    private static void Stats(string id,IEnumerable<Result> results)
    {
        var set=results.ToArray();
        var exact=set.Where(x=>x.Text==x.Sample.Text).ToArray();
        var shifts=exact.Select(x=>x.Shift).ToArray();
        var errors=exact.Select(x=>x.SizeError).ToArray();
        int folded=set.Count(x=>string.Equals(x.Text,x.Sample.Text,StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"{id,-20} {exact.Length,3}/{set.Length,-3} {folded,4} {set.Count(x=>x.Text==null),4} "+
            $"{set.Sum(x=>x.Duplicates),4} {set.Sum(x=>x.WrongDirection),4} {exact.Count(x=>x.BadPosition),4}  "+
            $"{shifts.DefaultIfEmpty().Average(),4:F1}/{P95(shifts),4:F1}  {errors.DefaultIfEmpty().Average()*100,5:F1}/{P95(errors)*100,5:F1}");
    }

    private static async Task Read(string id,Bitmap bitmap,List<Sample> samples,bool full)
    {
        bitmap.Save(Path.Combine(Build,"tiny-"+id+".png"),ImageFormat.Png);
        var timer=Stopwatch.StartNew();
        var hits=await ScreenReader.ReadBitmapAsync(bitmap,Origin,"en-US",CancellationToken.None);
        timer.Stop();
        var local=Measure(samples,hits,full,out int stray);
        All.AddRange(local);
        Stats(id,local);
        if (verbose || full) Console.WriteLine($"  {bitmap.Width}x{bitmap.Height}, {timer.ElapsedMilliseconds}ms, {hits.Count} hits, {stray} outside all labels");
    }

    private static List<Result> Measure(List<Sample> samples,IReadOnlyList<TextBoxHit> hits,bool full,out int stray)
    {
        var local=new List<Result>();
        var used=new HashSet<TextBoxHit>();
        foreach (var sample in samples)
        {
            var ink=sample.Ink;
            var nearby=hits.Select(hit=>
            {
                var b=hit.Bounds;
                var intersection=Rectangle.Intersect(ink,b);
                double area=intersection.Width*intersection.Height;
                double ratio=area/(ink.Width*ink.Height+b.Width*b.Height-area);
                return (hit,ratio);
            }).Where(x=>x.ratio>.07).OrderByDescending(x=>x.hit.Text==sample.Text)
                .ThenByDescending(x=>x.ratio).ToArray();
            var (best,iou)=nearby.FirstOrDefault();
            var rect=best?.Bounds ?? default;
            double dx=(rect.Left+rect.Right-ink.Left-ink.Right)/2d;
            double dy=(rect.Top+rect.Bottom-ink.Top-ink.Bottom)/2d;
            double shift=Math.Sqrt(dx*dx+dy*dy);
            double error=Math.Abs((best?.FontPixels??0)/sample.Em-1);
            int extras=Math.Max(0,nearby.Length-1);
            foreach (var item in nearby) used.Add(item.hit);
            local.Add(new Result(sample,full,best?.Text,shift,error,iou<.45 || shift>3,extras,nearby.Count(x=>x.hit.Rotation!=0)));
            if (verbose && (best?.Text!=sample.Text || shift>3 || error>.2 || extras>0))
                Console.WriteLine($"  {sample.Em}px {sample.Text} {ink} => "+string.Join(" | ",
                    nearby.Select(x=>$"{x.hit.Text} {x.hit.Bounds} {x.hit.FontPixels:F1}px {x.hit.Rotation}deg")));
        }
        stray=hits.Count-used.Count;
        return local;
    }

    private static void CheckScale(string id,Bitmap image,List<Sample> samples,IReadOnlyList<TextBoxHit> hits,bool full)
    {
        var screen=new Rectangle(Origin,image.Size);
        var measured=Measure(samples,hits,full,out _);
        Stats(id,measured);
        var exact=measured.Where(r=>r.Sample.Text==r.Text).ToArray();
        // OCR can lose characters at some scales. Check the geometry of
        // recognized strings against actual ink in the unscaled source.
        if (hits.Any(h=>!screen.Contains(h.Bounds) || !double.IsFinite(h.FontPixels) ||
                h.InkCenterY is double y && (y<h.Bounds.Top-2 || y>h.Bounds.Bottom+2)) ||
            exact.Length<(full?40:9) ||
            exact.Count(r=>r.BadPosition)>1 || P95(exact.Select(r=>r.SizeError).ToArray())>.32 ||
            (full && exact.Where(r=>r.Sample.Em<=11).Select(r=>r.Sample.Em).Distinct().Count()<3))
            throw new InvalidOperationException($"{id} lost coverage, position or original font size.");
    }

    private static async Task CheckScaleCache()
    {
        using var image=new Bitmap(385,391,PixelFormat.Format32bppRgb);
        using (var g=Graphics.FromImage(image)) g.Clear(Light);
        var labels=new List<Sample>();
        Panel(image,new Point(37,12),9,Themes[0],labels);
        Panel(image,new Point(77,191),11,Themes[2],labels);
        var cache=new ScreenCache();
        IReadOnlyList<TextBoxHit>? previous=null;
        foreach (int scale in new[]{0,2,3,4,5,6,7,8,-1,8,0})
        {
            bool enabled=scale>=0;
            int factor=enabled ? scale : 8;
            Task<IReadOnlyList<TextBoxHit>> ReadFrame() => cache.ReadBitmapAsync(image,Origin,"en-US",
                CancellationToken.None,enhanceSmallText:enabled,smallTextScale:factor);
            var current=await ReadFrame();
            if (ReferenceEquals(current,previous) || !ReferenceEquals(current,await ReadFrame()))
                throw new InvalidOperationException($"Incorrect static OCR cache at factor {factor}, enabled={enabled}.");
            if (!enabled && !ReferenceEquals(current,await cache.ReadBitmapAsync(image,Origin,"en-US",
                    CancellationToken.None,enhanceSmallText:false,smallTextScale:2)))
                throw new InvalidOperationException("Disabled magnification changed a cached frame.");
            previous=current;
            CheckScale(!enabled ? "enhancement off" : scale==0 ? "scale auto" : $"scale {scale}x",
                image,labels,current,false);
        }
    }

    public static async Task<int> Main(string[] args)
    {
        bool scalesOnly=args.Contains("--scales");
        if (!scalesOnly) Directory.CreateDirectory(Build);
        verbose=args.Contains("--verbose");
        Console.WriteLine("Strict case and punctuation. Fold ignores case only. Miss = no nearby OCR hit. Extra = additional overlapping fragments.");
        Console.WriteLine("Coord and font statistics use strictly matching labels. Bad = center shift >3px or IoU <.45. Direction counts nonhorizontal hits.");
        Console.WriteLine("Group                Exact   Fold Miss Extr  Dir  Bad   xy px avg/p95   em % avg/p95");
        await CheckScaleCache();
        if (!scalesOnly)
        {
            foreach (var theme in Themes)
            foreach (int em in Sizes)
            {
                using var image=new Bitmap(482,324,PixelFormat.Format32bppRgb);
                using (var g=Graphics.FromImage(image)) g.Clear(theme.Dark ? Dark : Light);
                var labels=new List<Sample>();
                Panel(image,new Point(image.Width/2-13*em,(image.Height-17*em)/2),em,theme,labels);
                await Read(theme.Id+"-"+em,image,labels,false);
            }
        }
        using (var image=new Bitmap(2304,1296,PixelFormat.Format32bppRgb))
        {
            using (var g=Graphics.FromImage(image)) g.Clear(Color.FromArgb(202,218,223));
            var labels=new List<Sample>();
            Point[] origins={new(41,34),new(1968,68),new(91,993),new(1837,1028),new(1050,527),new(655,238),new(1344,824)};
            for (int i=0;i<Sizes.Length;++i) Panel(image,origins[i],Sizes[i],Themes[i%Themes.Length],labels);
            if (!scalesOnly) await Read("desktop",image,labels,true);
            var hits=await ScreenReader.ReadBitmapAsync(image,Origin,"en-US",CancellationToken.None,smallTextScale:8);
            CheckScale("desktop 8x",image,labels,hits,true);
        }
        if (scalesOnly) return 0;
        Console.WriteLine("Summary by source em and frame size");
        foreach (int em in Sizes)
        {
            Stats($"crop {em}px",All.Where(x=>x.Sample.Em==em && !x.Full));
            Stats($"desktop {em}px",All.Where(x=>x.Sample.Em==em && x.Full));
        }
        foreach (var group in All.GroupBy(x=>x.Sample.Kind)) Stats(group.Key,group);
        Stats("8-11px",All.Where(x=>x.Sample.Em<=11));
        Stats("12-18px",All.Where(x=>x.Sample.Em>=12));
        Stats("overall",All);
        var small=All.Where(x=>x.Sample.Em<=11 && x.Sample.Text==x.Text).ToArray();
        var ordinary=All.Where(x=>x.Sample.Em>=12 && x.Sample.Text==x.Text).ToArray();
        return small.Length>=120 && small.Count(x=>x.BadPosition)<=4 && small.Count(x=>x.Full)>=26 &&
               small.Average(x=>x.SizeError)<.15 && ordinary.Length>=120 && ordinary.Count(x=>x.BadPosition)<=5 ? 0 : 1;
    }
}
