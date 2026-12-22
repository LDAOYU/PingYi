using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using PingYi;

// Optional preprocessor benchmark. Run TinyTest first to create the synthetic
// inputs, then use dotnet run --project test/TinyTest -c Release -p:StartupObject=Study.
// Counts exact strings only. Program.cs measures locations and font size.
internal static class Study
{
    private static Bitmap Expand(Bitmap source,Rectangle area,int tenths)
    {
        const PixelFormat format=PixelFormat.Format32bppRgb;
        var output=new Bitmap(3*area.Width,area.Height,format);
        var read=source.LockBits(area,ImageLockMode.ReadOnly,format);
        var write=output.LockBits(new Rectangle(Point.Empty,output.Size),ImageLockMode.WriteOnly,format);
        try
        {
            var row=new int[area.Width];
            var expanded=new int[3*area.Width];
            for(int y=0;y<area.Height;++y)
            {
                Marshal.Copy(read.Scan0+y*read.Stride,row,0,row.Length);
                for(int x=0;x<area.Width;++x)
                {
                    int p=row[x],r=(p>>16)&255,g=(p>>8)&255,b=p&255;
                    int gray=((r+2*g+b)>>2)*(10-tenths);
                    expanded[3*x]  =(gray+tenths*r)/10*0x010101;
                    expanded[3*x+1]=(gray+tenths*g)/10*0x010101;
                    expanded[3*x+2]=(gray+tenths*b)/10*0x010101;
                }
                Marshal.Copy(expanded,0,write.Scan0+y*write.Stride,expanded.Length);
            }
        }
        finally {source.UnlockBits(read);output.UnlockBits(write);}
        return output;
    }
    public static async Task<int> Main(string[] args)
    {
        var build=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../build"));
        string[] expected={"Project Settings","File","Edit","View","Help","Save changes before closing.",
            "This action cannot be undone.","Check for updates","Your project was saved successfully.","Open File","Cancel","Save As"};
        var best=new HashSet<string>();
        for(int style=3; style<=9; ++style)
        {
            foreach(int factor in new[]{3,4,5})
            {
                var scores=new int[4];
                var themes=new int[3];
                var ids=new[]{"segoe-light","arial-dark","yahei-dark"};
                foreach (int em in new[]{8,9,10,11})
                for(int j=0;j<3;++j)
                {
                    using var source=new Bitmap(Path.Combine(build,$"tiny-{ids[j]}-{em}.png"));
                    int w=args.Contains("--large") ? source.Width : 27*em,h=args.Contains("--large") ? source.Height : 18*em;
                    var box=new Rectangle((source.Width-w)/2,(source.Height-h)/2,w,h);
                    using var rgb=Expand(source,box,style);
                    using var image=new Bitmap(w*factor,h*factor,PixelFormat.Format32bppRgb);
                    using(var g=Graphics.FromImage(image))
                    using(var attributes=new ImageAttributes())
                    {
                        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode=PixelOffsetMode.Half;
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(rgb,new Rectangle(Point.Empty,image.Size),0,0,rgb.Width,rgb.Height,GraphicsUnit.Pixel,attributes);
                    }
                    var hits=await ScreenReader.ReadUprightAsync(image,Point.Empty,"en-US",CancellationToken.None,native:true);
                    foreach (string sentence in expected)
                    {
                        if(!hits.Any(h=>h.Text==sentence))continue;
                        ++scores[em-8];
                        ++themes[j];
                        best.Add($"{j}-{em}-{sentence}");
                    }
                }
                Console.WriteLine($"style {style} ×{factor} total {scores.Sum(),3} em {string.Join(',',scores)} fonts {string.Join(',',themes)} combined {best.Count}");
            }
        }
        return 0;
    }
}
