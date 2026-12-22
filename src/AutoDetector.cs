using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PingYi;

// PP-OCRv5 mobile DB detector. Coordinates returned to the text recognizer
// are relative to the original frame, including when detection was tiled.
internal static class AutoDetector
{
    private const int Halo = 64;
    private const int Core = 1024;
    private const int PixelBudget = 3 * 1024 * 1024;

    internal static IReadOnlyList<Rectangle> Detect(Bitmap source, InferenceSession session,
        bool enhanceSmallText, int smallTextScale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int wanted = enhanceSmallText ? Math.Clamp(smallTextScale,2,8) : 1;
        double scale = Math.Min(wanted, Math.Sqrt((double)PixelBudget / source.Width / source.Height));
        static int Axis(double length) => Math.Max(32, (int)Math.Round(length/32) * 32);
        int width = Axis(source.Width*scale), height = Axis(source.Height*scale);
        using var image = Resize(source,width,height);
        var map = new byte[width*height];
        // Each tile is given context beyond the seam. Stitch only its core,
        // then extract whole lines once, including lines crossing a seam.
        int dx = Step(width), dy = Step(height);
        for (int y=0; y<height; y+=dy)
        for (int x=0; x<width; x+=dx)
        {
            token.ThrowIfCancellationRequested();
            var core = new Rectangle(x,y,Math.Min(dx,width-x),Math.Min(dy,height-y));
            var read = Rectangle.Intersect(Rectangle.Inflate(core,Halo,Halo),new Rectangle(Point.Empty,image.Size));
            Infer(image,session,read,core,map,token);
        }
        var boxes = Lines(map,width,height,source.Size,token);
        return Refine(source,boxes,token).OrderBy(b=>b.Top).ThenBy(b=>b.Left).ToArray();
    }

    private static int Step(int length)
    {
        if (length <= Core+2*Halo) return length;
        int pieces = (length+Core-1)/Core;
        return ((length/32+pieces-1)/pieces)*32;
    }

    private static Bitmap Resize(Bitmap source,int width,int height)
    {
        var result = new Bitmap(width,height,PixelFormat.Format32bppRgb);
        using var graphics = Graphics.FromImage(result);
        graphics.InterpolationMode = InterpolationMode.Bilinear;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(source,new Rectangle(0,0,width,height),0,0,source.Width,source.Height,GraphicsUnit.Pixel,edges);
        return result;
    }

    private static void Infer(Bitmap image,InferenceSession session,Rectangle read,Rectangle core,
        byte[] map,CancellationToken token)
    {
        int pixels = read.Width*read.Height;
        var buffer = ArrayPool<float>.Shared.Rent(3*pixels);
        try
        {
            var row = new int[read.Width];
            var data = image.LockBits(read,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try
            {
                for (int y=0; y<read.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y*data.Stride,row,0,row.Length);
                    int i = y*read.Width;
                    foreach (int bgr in row)
                    {
                        buffer[i] = ((bgr & 255)*(1f/255)-.485f)/.229f;
                        buffer[i+pixels] = ((bgr>>8 & 255)*(1f/255)-.456f)/.224f;
                        buffer[i+pixels*2] = ((bgr>>16 & 255)*(1f/255)-.406f)/.225f;
                        i++;
                    }
                }
            }
            finally { image.UnlockBits(data); }
            var input = new DenseTensor<float>(buffer.AsMemory(0,3*pixels),new[] {1,3,read.Height,read.Width});
            var feed = NamedOnnxValue.CreateFromTensor(session.InputNames[0],input);
            using var options = new RunOptions();
            using var cancel = token.Register(() => options.Terminate = true);
            using var result = session.Run(new[] {feed},session.OutputNames,options);
            token.ThrowIfCancellationRequested();
            var scores = ((DenseTensor<float>)result.First().AsTensor<float>()).Buffer.Span;
            for (int y=core.Top; y<core.Bottom; y++)
            {
                int i = (y-read.Top)*read.Width+core.Left-read.Left;
                int j = y*image.Width+core.Left;
                for (int x=0; x<core.Width; x++)
                {
                    float p = scores[i++];
                    if (p >= .3f) map[j+x] = (byte)(255*p);
                }
            }
        }
        catch (OnnxRuntimeException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        finally { ArrayPool<float>.Shared.Return(buffer,clearArray:true); }
    }

    private static List<Rectangle> Lines(byte[] map,int width,int height,Size original,CancellationToken token)
    {
        var boxes = new List<Rectangle>();
        var queue = new List<int>();
        double sx = (double)original.Width/width, sy = (double)original.Height/height;
        for (int start = 0; start < map.Length; start++)
        {
            if ((start & 16383) == 0) token.ThrowIfCancellationRequested();
            if (map[start] == 0) continue;
            int left = start%width, right = left, top = start/width, bottom = top;
            queue.Clear();
            queue.Add(start);
            int sum = map[start];
            map[start] = 0;
            for (int k=0; k<queue.Count; k++)
            {
                int x = queue[k]%width, y = queue[k]/width;
                left = Math.Min(left,x);
                right = Math.Max(right,x);
                bottom = Math.Max(bottom,y);
                for (int yy=Math.Max(y-1,0); yy<=Math.Min(y+1,height-1); yy++)
                for (int xx=Math.Max(x-1,0); xx<=Math.Min(x+1,width-1); xx++)
                {
                    int pos = yy*width+xx;
                    if (map[pos] == 0) continue;
                    sum += map[pos];
                    map[pos] = 0;
                    queue.Add(pos);
                }
            }
            int w = right-left+1, h = bottom-top+1;
            if (Math.Min(w,h)<3 || sum<.55*255*queue.Count || queue.Count<w*h*.28) continue;
            // DB predicts a shrunken text kernel. Expand its axis-aligned
            // bounds proportionally to area / perimeter before mapping back.
            double pad = .75*w*h/(w+h);
            var box = Rectangle.FromLTRB(
                Math.Max(0,(int)Math.Floor((left-pad)*sx)), Math.Max(0,(int)Math.Floor((top-pad)*sy)),
                Math.Min(original.Width,(int)Math.Ceiling((right+1+pad)*sx)),
                Math.Min(original.Height,(int)Math.Ceiling((bottom+1+pad)*sy)));
            if (Math.Min(box.Width,box.Height)>=4) boxes.Add(box);
        }
        // At larger magnifications the network can return separate words.
        // Rejoin only nearby words on the same baseline, never parallel rows.
        JoinWords(boxes,false);
        JoinWords(boxes,true);
        return boxes;
    }

    // A narrow final glyph (e.g. く on a rotated sidebar) may be cut in
    // half. Follow strokes already touching a line end to the first clear
    // gap. Never bridge blank space or enter the next detected label.
    private static List<Rectangle> Refine(Bitmap image,List<Rectangle> boxes,CancellationToken token)
    {
        if (boxes.Count == 0) return boxes;
        var labels = new List<Rectangle>(boxes.Count);
        var data = image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            for (int i=0;i<boxes.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var rect = boxes[i];
                bool side = rect.Height > rect.Width;
                int cross = side ? rect.Width : rect.Height;
                int start = side ? rect.Left : rect.Top;
                bool Stroke(int axis)
                {
                    int low = 255, high = 0;
                    for (int t=cross/8;t<cross-cross/8;t+=Math.Max(1,cross/32))
                    {
                        int x = side ? start+t : axis, y = side ? axis : start+t;
                        int color = Marshal.ReadInt32(data.Scan0+y*data.Stride+x*4);
                        int luma = (color>>8 & 255)*2 + (color & 255) + (color>>16 & 255);
                        low = Math.Min(low,luma/4);
                        high = Math.Max(high,luma/4);
                        if (high-low>40) return true;
                    }
                    return false;
                }
                int Extra(int edge,int step,int room)
                {
                    int limit = Math.Min(room,Math.Min(48,(cross*2)/3));
                    if (limit==0 || !Stroke(edge)) return 0;
                    int n=0;
                    while (n<limit && Stroke(edge+step*(n+1))) n++;
                    if (n==0 || n==limit && n<room) return 0;
                    return Math.Min(room,n+Math.Max(1,cross/9));
                }
                int before = side ? Extra(rect.Top,-1,rect.Top) : Extra(rect.Left,-1,rect.Left);
                int after = side ? Extra(rect.Bottom-1,1,image.Height-rect.Bottom) : Extra(rect.Right-1,1,image.Width-rect.Right);
                Rectangle Segment(int a,int b) => side ? Rectangle.FromLTRB(rect.Left,a,rect.Right,b)
                    : Rectangle.FromLTRB(a,rect.Top,b,rect.Bottom);
                int lo = side ? rect.Top : rect.Left, hi = side ? rect.Bottom : rect.Right;
                if (before+after!=0)
                {
                    var extended = Segment(lo-before,hi+after);
                    if (!boxes.Any(other=>other!=rect && extended.IntersectsWith(other)))
                    {
                        boxes[i]=extended;
                        lo-=before;
                        hi+=after;
                    }
                }
                // Large whitespace inside one kernel can separate independent
                // controls in different scripts. Leave ordinary spaces in a
                // sentence intact and retain a small reading margin on each side.
                if (hi-lo>=2*cross)
                {
                    int pad = Math.Max(1,cross/9), gap = Math.Max(6,(cross+1)/2);
                    int empty = 0;
                    for (int p=lo; p<hi; p++)
                    {
                        if (!Stroke(p)) { empty++; continue; }
                        if (empty>=gap && p-empty-lo>=gap && hi-p>=gap)
                        {
                            labels.Add(Segment(lo,p-empty+pad));
                            lo=p-pad;
                        }
                        empty=0;
                    }
                }
                labels.Add(Segment(lo,hi));
            }
        }
        finally { image.UnlockBits(data); }
        return labels;
    }

    private static void JoinWords(List<Rectangle> boxes,bool vertical)
    {
        static Rectangle Swap(Rectangle r) => new(r.Top,r.Left,r.Height,r.Width);
        if (vertical) for (int i=0;i<boxes.Count;i++) boxes[i] = Swap(boxes[i]);
        boxes.Sort((a,b)=>a.Left.CompareTo(b.Left));
        for (int i=0;i<boxes.Count;i++)
        {
            var a = boxes[i];
            for (int j=i+1;j<boxes.Count;j++)
            {
                var b = boxes[j];
                if (b.Left-a.Right > .3*a.Height) break;
                if (b.Top>=a.Bottom || b.Bottom<=a.Top) continue;
                var overlap = Rectangle.Intersect(a,b);
                if (overlap.Width*overlap.Height < .65*Math.Min(a.Width*a.Height,b.Width*b.Height))
                {
                    int small = Math.Min(a.Height,b.Height), large = Math.Max(a.Height,b.Height);
                    if (small < .5*large || b.Left-a.Right > .3*small ||
                        Math.Abs(a.Top+a.Bottom-b.Top-b.Bottom) > .5*large ||
                        a.Width < .55*a.Height || b.Width < .55*b.Height ||
                        Math.Max(a.Width,b.Width) < .83*large) continue;
                }
                boxes[i] = a = Rectangle.Union(a,b);
                boxes.RemoveAt(j--);
            }
        }
        if (vertical) for (int i=0;i<boxes.Count;i++) boxes[i] = Swap(boxes[i]);
    }
}
