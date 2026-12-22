using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Ocr;

namespace PingYi;

internal static partial class OrientedOcr
{
    private const PixelFormat Rgb = PixelFormat.Format32bppRgb;
    private readonly record struct Patch(Rectangle Source,int Degrees,Rectangle Slot);

    // Only magnify the small labels. The OCR raster and the actual visual
    // measurements use separate buffers so glyph sizes never inherit zoom.
    internal static async Task<IReadOnlyList<TextBoxHit>> RefineAsync(Bitmap source,Point origin,
        string language,CancellationToken token,int orientation,IReadOnlyList<TextBoxHit> initial,int smallTextScale)
    {
        token.ThrowIfCancellationRequested();
        bool english = string.IsNullOrWhiteSpace(language) || language.StartsWith("en",StringComparison.OrdinalIgnoreCase);
        var patches = FindPatches(source,origin,orientation,initial,english,token);
        if (patches.Count == 0) return initial;
        var merged = initial.ToList();
        bool auto = smallTextScale is <2 or >8;
        int subpixelScale = auto ? 4 : smallTextScale;
        int grayscaleScale = auto ? 3 : smallTextScale;
        foreach (var batch in Batches(patches,subpixelScale,(int)OcrEngine.MaxImageDimension))
        {
            token.ThrowIfCancellationRequested();
            using var sheet = Pack(source,batch);
            using (var enlarged = Enlarge(sheet,batch,token,subpixelScale))
            {
                var words = await ScreenReader.ReadUprightAsync(sheet,Point.Empty,language,token,
                    recognitionInput:enlarged).ConfigureAwait(false);
                Merge(words,batch,origin,english,merged);
            }
            token.ThrowIfCancellationRequested();
            // Grayscale antialiasing contains no useful subpixel detail. Keep
            // both inputs at the selected scale when the user chooses one.
            using (var enlarged = Resize(sheet,sheet.Width*grayscaleScale,sheet.Height*grayscaleScale))
            {
                var words = await ScreenReader.ReadUprightAsync(sheet,Point.Empty,language,token,
                    recognitionInput:enlarged).ConfigureAwait(false);
                Merge(words,batch,origin,english,merged);
            }
        }
        return merged.OrderBy(h=>h.Bounds.Top).ThenBy(h=>h.Bounds.Left).ToList();
    }

    // Split the unscaled patches into batches *before* allocating 8x images.
    // All slots still use original pixels. Cap peak working size and respect
    // the OCR engine's maximum side length without reducing the chosen zoom.
    private static IEnumerable<List<Patch>> Batches(List<Patch> patches,int scale,int maxDimension)
    {
        const int pixelBudget = 9 * 1024 * 1024;
        if (maxDimension/scale < 32) yield break;
        int width = Math.Min(640,maxDimension/scale);
        int height = Math.Min(Math.Min(400,maxDimension/scale),pixelBudget/(width*scale*scale));
        if (patches.All(p=>p.Slot.Right+5<=width && p.Slot.Bottom+5<=height))
        {
            yield return patches;
            yield break;
        }
        int x=5,y=5,row=0;
        var batch = new List<Patch>();
        foreach (var patch in patches)
        {
            bool vertical=patch.Degrees is 90 or 270;
            int maxW=(vertical?height:width)-10, maxH=(vertical?width:height)-10;
            var rect=patch.Source;
            for (int top=rect.Top;top<rect.Bottom;top+=maxH)
            for (int left=rect.Left;left<rect.Right;left+=maxW)
            {
                var part=new Rectangle(left,top,Math.Min(maxW,rect.Right-left),Math.Min(maxH,rect.Bottom-top));
                int w=vertical?part.Height:part.Width, h=vertical?part.Width:part.Height;
                if (x+w+5>width) { x=5; y+=row+8; row=0; }
                if (y+h+5>height)
                {
                    yield return batch;
                    batch=new List<Patch>();
                    x=y=5;
                    row=0;
                }
                batch.Add(new Patch(part,patch.Degrees,new Rectangle(x,y,w,h)));
                x+=w+16;
                row=Math.Max(row,h);
            }
        }
        if (batch.Count!=0) yield return batch;
    }

    private static void Merge(IReadOnlyList<TextBoxHit> words,List<Patch> patches,Point origin,
        bool english,List<TextBoxHit> merged)
    {
        foreach (var word in words)
        {
            var b = word.Bounds;
            var tile = patches.Find(t=>t.Slot.Contains(b.X+b.Width/2,b.Y+b.Height/2));
            if (tile.Slot.IsEmpty || word.InkHeight < 3 || word.InkHeight > 15) continue;
            b = Rectangle.Intersect(b,tile.Slot);
            if (b.Width < 4 || b.Height < 4) continue;
            b.Offset(-tile.Slot.X,-tile.Slot.Y);
            var local = word with { Bounds=b, InkCenterY=word.InkCenterY-tile.Slot.Y };
            var root = new Point(tile.Source.X+origin.X,tile.Source.Y+origin.Y);
            var candidate = Restore(local,root,tile.Source.Size,tile.Degrees);
            double score = Score(candidate,english);
            if (score < (english ? (candidate.Rotation==0?4:6) : 3)) continue;
            var prior = merged.Where(h => SameLabel(h.Bounds,candidate.Bounds)).ToArray();
            if (prior.Any(h => (Score(h,english) >= score && candidate.Text!=h.Text+".") ||
                (h.Vertical ? h.Bounds.Height : h.Bounds.Width) > 1.5*b.Width)) continue;
            foreach (var old in prior) merged.Remove(old);
            merged.Add(candidate);
        }
    }

    private static List<Patch> FindPatches(Bitmap source,Point origin,int orientation,
        IReadOnlyList<TextBoxHit> initial,bool english,CancellationToken token)
    {
        var regions = new List<(Rectangle Rect,bool Vertical)>();
        var bounds = new Rectangle(Point.Empty,source.Size);
        var text = initial.Select(hit=>
        {
            var r=hit.Bounds;
            r.Offset(-origin.X,-origin.Y);
            return (Hit:hit,Rect:r,Quality:Score(hit,english));
        }).ToList();
        // Start with uncertain small hits. Also scan the pixels to discover
        // complete omissions, including when Windows returned no words at all.
        foreach (var t in text)
            if ((t.Hit.Vertical ? t.Rect.Width : t.Rect.Height) <= 14 && t.Quality<12)
                regions.Add((t.Rect,t.Hit.Vertical));
        var luma = ArrayPool<byte>.Shared.Rent(checked(bounds.Width*bounds.Height));
        try
        {
            var data=source.LockBits(bounds,ImageLockMode.ReadOnly,Rgb);
            try
            {
                int[] row=new int[bounds.Width];
                for (int y=0;y<bounds.Height;y++)
                {
                    if ((y&127)==0) token.ThrowIfCancellationRequested();
                    Marshal.Copy(data.Scan0+y*data.Stride,row,0,row.Length);
                    int index=y*bounds.Width;
                    for (int x=0;x<row.Length;x++) luma[index+x]=ScreenReader.Gray(row[x]);
                }
            }
            finally { source.UnlockBits(data); }
            if (orientation is 0 or 1 or 4) Bands(luma,bounds.Width,bounds.Height,false,regions,token);
            if (orientation is 0 or 2 or 3) Bands(luma,bounds.Height,bounds.Width,true,regions,token);
        }
        finally { ArrayPool<byte>.Shared.Return(luma,true); }
        var wanted = new List<(Rectangle Rect,int Degrees)>();
        foreach (var (r,vertical) in regions)
        {
            if (wanted.Count >= 360) break;
            if (r.Width<4 || r.Height<4 || Math.Max(r.Width,r.Height)>560) continue;
            var matches=text.Where(t=>SameLabel(t.Rect,r)).ToArray();
            if (matches.Any(t=> t.Quality>=12 && (vertical!=t.Hit.Vertical ||
                (vertical?t.Rect.Height:t.Rect.Width) >= (vertical?r.Height:r.Width)*.82))) continue;
            if (matches.Any(t=>(t.Hit.Vertical?t.Rect.Width:t.Rect.Height)>16)) continue;
            var area=r;
            area.Inflate(vertical ? 4:6,vertical ? 6:4);
            area.Intersect(bounds);
            foreach (var angle in Directions)
            {
                if (orientation!=0 && angle!=Directions[orientation-1]) continue;
                if (vertical!=(angle is 90 or 270)) continue;
                var next=area;
                // Keep nearby rows together to give the recognizer context and
                // avoid cutting off part of a word after a fragmented first pass.
                for (int k=wanted.Count-1;k>=0;k--)
                {
                    var current=wanted[k];
                    if (current.Degrees!=angle) continue;
                    var near=Rectangle.Inflate(next,vertical ? 10:32,vertical ? 32:10);
                    if (!current.Rect.IntersectsWith(near)) continue;
                    var union=Rectangle.Union(next,current.Rect);
                    if ((vertical?union.Width:union.Height)>200 || (vertical?union.Height:union.Width)>580) continue;
                    next=union;
                    wanted.RemoveAt(k);
                }
                wanted.Add((next,angle));
            }
        }
        // Bound the work per frame, even on a full-screen photograph.
        var result=new List<Patch>();
        int x0=5,y0=5,band=0;
        foreach (var (rect,angle) in wanted.OrderBy(t=>t.Degrees==0 ? 0:1)
            .ThenByDescending(t=>Math.Min(t.Rect.Width,t.Rect.Height)))
        {
            int w=angle is 90 or 270?rect.Height:rect.Width;
            int h=angle is 90 or 270?rect.Width:rect.Height;
            if (x0+w>635) { x0=5; y0+=band+8; band=0; }
            if (y0+h>395) break;
            result.Add(new Patch(rect,angle,new Rectangle(x0,y0,w,h)));
            x0+=w+16;
            band=Math.Max(band,h);
        }
        return result;
    }

    // A line of type has repeated short transitions, unlike the long
    // unbroken edges of panels and buttons. Track them across adjacent rows.
    private static void Bands(byte[] data,int width,int height,bool vertical,
        List<(Rectangle Rect,bool Vertical)> regions,CancellationToken token)
    {
        var active=new List<Rectangle>();
        int step=vertical?height:1;
        for (int y=0;y<=height;y++)
        {
            if ((y&127)==0) token.ThrowIfCancellationRequested();
            if (y<height)
            {
                int offset=vertical?y:y*width;
                int start=-1,last=-1,edges=0,prior=data[offset];
                for (int x=1;x<=width;x++)
                {
                    if (x<width)
                    {
                        int next=data[offset+x*step],change=Math.Abs(next-prior);
                        prior=next;
                        if (change>=24)
                        {
                            if (start<0) start=x;
                            last=x;
                            edges++;
                        }
                        if (start<0 || x-last<6) continue;
                    }
                    if (edges>=3 && last-start>=4)
                    {
                        var run=new Rectangle(start-1,y,last-start+2,1);
                        for (int j=active.Count-1;j>=0;j--)
                        {
                            var a=active[j];
                            if (a.Right<run.Left || a.Left>run.Right) continue;
                            run=Rectangle.Union(a,run);
                            active.RemoveAt(j);
                        }
                        active.Add(run);
                    }
                    start=-1;
                    edges=0;
                }
            }
            for (int j=active.Count-1;j>=0;j--)
            {
                var a=active[j];
                if (a.Bottom>y) continue;
                active.RemoveAt(j);
                if (a.Height is <3 or >13 || a.Width<Math.Max(8,a.Height*1.35) || a.Width>560) continue;
                var r=vertical ? new Rectangle(a.Y,a.X,a.Height,a.Width) : a;
                regions.Add((r,vertical));
                if (regions.Count>=1800) return;
            }
        }
    }

    private static Bitmap Pack(Bitmap source,List<Patch> patches)
    {
        var sheet=new Bitmap(patches.Max(t=>t.Slot.Right)+5,patches.Max(t=>t.Slot.Bottom)+5,Rgb);
        using var g=Graphics.FromImage(sheet);
        g.Clear(Color.White);
        g.InterpolationMode=InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        foreach (var t in patches)
        {
            var s=t.Slot;
            Point tl=s.Location,tr=new(s.Right,s.Top),bl=new(s.Left,s.Bottom),br=new(s.Right,s.Bottom);
            var points=t.Degrees switch
            {
                90=> new[]{bl,tl,br},270=> new[]{tr,br,tl},
                180=> new[]{br,bl,tr},_=>new[]{tl,tr,bl}
            };
            g.DrawImage(source,points,t.Source,GraphicsUnit.Pixel);
        }
        return sheet;
    }

    private static Bitmap Enlarge(Bitmap sheet,List<Patch> patches,CancellationToken token,int scale)
    {
        // Reconstruct three horizontal samples from RGB ClearType fringes.
        // Suppress channel differences on solid coloured backgrounds.
        using var expanded=new Bitmap(sheet.Width*3,sheet.Height,Rgb);
        using (var g=Graphics.FromImage(expanded)) g.Clear(Color.White);
        var read=sheet.LockBits(new Rectangle(Point.Empty,sheet.Size),ImageLockMode.ReadOnly,Rgb);
        var write=expanded.LockBits(new Rectangle(Point.Empty,expanded.Size),ImageLockMode.ReadWrite,Rgb);
        try
        {
            var row=new int[sheet.Width];
            var samples=new int[expanded.Width];
            foreach (var tile in patches)
            {
                token.ThrowIfCancellationRequested();
                var s=tile.Slot;
                for(int y=s.Y;y<s.Bottom;y++)
                {
                    Marshal.Copy(read.Scan0+y*read.Stride+4*s.X,row,0,s.Width);
                    for(int x=0;x<s.Width;x++)
                    {
                        int p=row[x],r=(p>>16)&255,g=(p>>8)&255,b=p&255;
                        int gray=((r+2*g+b)>>2)*4;
                        samples[3*x]=(gray+6*r)/10*0x010101;
                        samples[3*x+1]=(gray+6*g)/10*0x010101;
                        samples[3*x+2]=(gray+6*b)/10*0x010101;
                    }
                    Marshal.Copy(samples,0,write.Scan0+y*write.Stride+12*s.X,3*s.Width);
                }
            }
        }
        finally {sheet.UnlockBits(read);expanded.UnlockBits(write);}
        return Resize(expanded,sheet.Width*scale,sheet.Height*scale);
    }

    private static Bitmap Resize(Bitmap expanded,int width,int height)
    {
        var output=new Bitmap(width,height,Rgb);
        using var graphics=Graphics.FromImage(output);
        graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode=PixelOffsetMode.Half;
        using var edges=new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(expanded,new Rectangle(Point.Empty,output.Size),0,0,expanded.Width,expanded.Height,GraphicsUnit.Pixel,edges);
        return output;
    }
}
