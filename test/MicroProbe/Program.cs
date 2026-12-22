using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

// Standalone Windows OCR experiment. Uses synthetic 8–12 px labels only.
// --light reverses the theme, --other shuffles labels, --fine and --stroke
// compare additional filters. --compact checks the OrientationTest fixture.
// +2x reports the union of exact matches with the 2x bilinear reference.
internal static class Program
{
    private const int CellX = 88, CellY = 23, Columns = 5, Rows = 15;
    private static readonly string[] Labels = {
        "Properties", "Layers", "History", "Actions", "Preview", "Settings", "Enhance", "Discard",
        "Save", "Cancel", "Apply", "Changes", "Clipboard", "About", "Open", "Camera", "Display",
        "Files", "Effects", "Library", "Tools", "Restore", "Audio", "Continue", "Quality"
    };
    private record Variant(int Scale, InterpolationMode Filter, string Style,double Power=1,double Aspect=1,bool Rgb=false)
    {
        public double ScaleY => Scale*Aspect;
    }
    private static readonly OcrEngine Engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"));

    private static Bitmap Sample(bool light, int offset, out string[] expected)
    {
        var bitmap = new Bitmap(CellX*Columns,CellY*Rows,PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bitmap);
        var bg = light ? Color.FromArgb(225,234,246) : Color.FromArgb(23,32,45);
        var fg = light ? Color.FromArgb(55,64,82) : Color.FromArgb(176,187,206);
        using var brush = new SolidBrush(fg);
        g.Clear(bg);
        using var format = StringFormat.GenericTypographic;
        format.Alignment = format.LineAlignment = StringAlignment.Center;
        expected = new string[Rows * Columns];
        for (int row=0; row<Rows; row++)
        {
            int size = 8 + row%5;
            using var font = new Font(row < 10 ? "Segoe UI" : "Arial", size, GraphicsUnit.Pixel);
            for (int col=0; col<Columns; col++)
            {
                int index = row*Columns+col;
                string word = expected[index] = Labels[(index*7+offset+row/5*8)%Labels.Length];
                var cell = new Rectangle(col*CellX,row*CellY,CellX,CellY);
                if (row>=5 && row<10)
                    TextRenderer.DrawText(g,word,font,cell,fg,bg,TextFormatFlags.NoPadding|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                else
                {
                    g.TextRenderingHint = row<5 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.ClearTypeGridFit;
                    g.DrawString(word,font,brush,cell,format);
                }
            }
        }
        return bitmap;
    }

    private static async Task<OcrResult> Read(Bitmap sample, Variant v)
    {
        int w=sample.Width*v.Scale, h=(int)Math.Round(sample.Height*v.ScaleY);
        using var target = new Bitmap(w,h,PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(target))
        using (var attr = new ImageAttributes())
        {
            g.InterpolationMode=v.Filter;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            attr.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(sample,new Rectangle(0,0,w,h),0,0,sample.Width,sample.Height,GraphicsUnit.Pixel,attr);
        }
        var bytes=new byte[w*h];
        var row=new int[w];
        var b=target.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,target.PixelFormat);
        try
        {
            for(int y=0; y<h; y++)
            {
                Marshal.Copy(b.Scan0+y*b.Stride,row,0,w);
                for(int x=0; x<w; x++)
                {
                    int pixel=row[x];
                    int luma=(((pixel>>16)&255)*77+((pixel>>8)&255)*150+(pixel&255)*29)>>8;
                    if(v.Rgb && v.Scale==3) luma=(row[x/3*3+1] >> (16-(x%3)*8)) & 255;
                    bytes[y*w+x]=(byte)luma;
                }
            }
        }
        finally {target.UnlockBits(b);}
        if(v.Style.Contains("stroke"))
        {
            var old=(byte[])bytes.Clone();
            bool thin=v.Style.Contains("thin");
            for(int i=w+1;i<bytes.Length-w-1;i++)
            {
                if(i%w==0 || i%w==w-1) continue;
                byte edge=thin
                    ? Math.Min(Math.Min(old[i-w],old[i+w]),Math.Min(old[i-1],old[i+1]))
                    : Math.Max(Math.Max(old[i-w],old[i+w]),Math.Max(old[i-1],old[i+1]));
                bytes[i]=(byte)((old[i]+edge)/2);
            }
        }
        if (v.Style.Contains("sharp"))
        {
            var old=(byte[])bytes.Clone();
            for(int i=w+1;i<bytes.Length-w-1;i++)
            {
                if(i%w==0 || i%w==w-1) continue;
                bytes[i]=(byte)Math.Clamp(2*old[i] - (old[i-w]+old[i+w]+old[i-1]+old[i+1])/4,0,255);
            }
        }
        if(v.Style!="-" || v.Power!=1)
        {
            var map=new byte[256];
            for(int i=0;i<256;i++)
            {
                int val=i;
                if(v.Style.Contains("contrast")) val=Math.Clamp((i-112)*2+112,0,255);
                if(v.Style.Contains("gamma")) val=(int)(255*Math.Pow(i/255.0,.7));
                if(v.Power!=1) val=(int)Math.Round(255*Math.Pow(i/255.0,v.Power));
                if(v.Style.Contains("invert")) val=255-val;
                map[i]=(byte)val;
            }
            for(int i=0;i<bytes.Length;i++) bytes[i]=map[bytes[i]];
        }
        using var gray=SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(),BitmapPixelFormat.Gray8,w,h,BitmapAlphaMode.Ignore);
        return await Engine.RecognizeAsync(gray);
    }

    static async Task Main(string[] args)
    {
        var reference = new Variant(2,InterpolationMode.Bilinear,"-");
        var variants = new List<Variant>{reference};
        foreach (int scale in new[]{2,3,4,5})
        {
            foreach(var filter in new[]{InterpolationMode.HighQualityBicubic,InterpolationMode.Bilinear,InterpolationMode.NearestNeighbor})
                variants.Add(new Variant(scale,filter,"-"));
            foreach(string style in new[]{"invert","contrast","contrast-invert","sharp","gamma-invert"})
                variants.Add(new Variant(scale,InterpolationMode.HighQualityBicubic,style));
        }
        int offset=args.Contains("--other")?9:0;
        bool compact=args.Contains("--compact");
        if(args.Contains("--fine"))
        {
            variants.Clear();
            variants.Add(reference);
            foreach(double power in new[]{1.0,.7,1.5,2.0,2.6})
            foreach(double aspect in new[]{1.0,1.25,.8})
                variants.Add(new Variant(3,InterpolationMode.HighQualityBicubic,"-",power,aspect));
            foreach(double power in new[]{1.0,.7,1.5,2.0})
                variants.Add(new Variant(3,InterpolationMode.HighQualityBicubic,"sharp",power,1));
            variants.Add(new Variant(3,InterpolationMode.HighQualityBicubic,"rgb",1,1,true));
        }
        if(args.Contains("--stroke"))
        {
            variants.Clear();
            variants.Add(reference);
            foreach(int scale in new[]{2,3,4})
            foreach(string type in new[]{"stroke","stroke-thin","stroke-sharp","stroke-thin-sharp"})
                variants.Add(new Variant(scale,InterpolationMode.HighQualityBicubic,type));
            foreach(double power in new[]{.55,.65,.75,.85,.95,1.1,1.2,1.3,1.4,1.5})
                variants.Add(new Variant(3,InterpolationMode.HighQualityBicubic,"-",power));
        }
        using var source=Sample(args.Contains("--light"),offset,out var expected);
        string[] bars={"Project Settings|Save changes before closing|This action cannot be undone|Discard|Save","Actions|Preview|Settings","Cancel|Apply","Properties|Layers|History"};
        string fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../build/orientation-compact-11.png"));
        HashSet<int>? baseline=null;
        foreach(var v in variants.Distinct())
        {
            var good=new HashSet<int>();
            string note="";
            if (!compact)
            {
                var ocr = await Read(source,v);
                foreach(var word in ocr.Lines.SelectMany(l=>l.Words))
                {
                    var r=word.BoundingRect;
                    int col=(int)((r.X+r.Width/2)/(v.Scale*CellX));
                    int row=(int)((r.Y+r.Height/2)/(v.ScaleY*CellY));
                    int pos=row*Columns+col;
                    if(pos>=0 && pos<expected.Length && string.Equals(word.Text,expected[pos],StringComparison.OrdinalIgnoreCase)) good.Add(pos);
                }
                note=" sizes 8..12 "+string.Join(" ", Enumerable.Range(0,5).Select(k=>good.Count(i=>i/Columns%5==k).ToString().PadLeft(2)));
            }
            else
            {
                int idx=0;
                for(int axis=0;axis<4;axis++)
                {
                    using var bar=new Bitmap(fixture);
                    bar.RotateFlip((RotateFlipType)((4-axis)%4));
                    var ocr=await Read(bar,v);
                    if(args.Contains("--right") && axis==1)
                        note+=" ["+string.Join(", ",ocr.Lines.Where(l=>l.Words[0].BoundingRect.Y<v.Scale*25).Select(l=>l.Text)) +"]";
                    foreach(string term in bars[axis].Split('|'))
                    {
                        if(ocr.Lines.Any(line=>line.Text.Contains(term,StringComparison.OrdinalIgnoreCase)))good.Add(idx);
                        else note+=" "+term;
                        idx++;
                    }
                }
            }
            baseline??=good;
            int count=baseline.Union(good).Count();
            Console.WriteLine($"{v.Scale} {v.Filter,-20} {v.Style,-10} {v.Power:F2} {v.Aspect:F2}  {good.Count,2} +2x={count,2} {note}");
            await Task.Delay(15);
        }
    }
}
