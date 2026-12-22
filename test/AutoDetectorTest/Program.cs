using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.ML.OnnxRuntime;
using PingYi;

// Only synthetic bitmaps are fed to the local text detector.
using var options = new SessionOptions { IntraOpNumThreads=3, InterOpNumThreads=1 };
using var session = new InferenceSession(Path.Combine(AppContext.BaseDirectory,"ocr","det.onnx"),options);

static Bitmap Panel(int width,int height)
{
    var frame = new Bitmap(width,height,PixelFormat.Format32bppRgb);
    using var g = Graphics.FromImage(frame);
    g.Clear(Color.White);
    return frame;
}

static Rectangle Label(Bitmap image,int x,int y,string text,int em)
{
    using var g = Graphics.FromImage(image);
    using var font = new Font("Segoe UI",em,GraphicsUnit.Pixel);
    const TextFormatFlags flags = TextFormatFlags.NoPadding|TextFormatFlags.SingleLine;
    var size = TextRenderer.MeasureText(g,text,font,Size.Empty,flags);
    var bounds = new Rectangle(x-size.Width/2,y-size.Height/2,size.Width,size.Height);
    TextRenderer.DrawText(g,text,font,bounds,Color.Black,Color.White,flags);
    return bounds;
}

void Check(string name,Bitmap image,int zoom,params Rectangle[] expected)
{
    var watch = Stopwatch.StartNew();
    var boxes = AutoDetector.Detect(image,session,zoom!=1,zoom,default);
    var frame = new Rectangle(Point.Empty,image.Size);
    bool Near(Rectangle a,Rectangle b) =>
        Math.Abs(a.Left+a.Right-b.Left-b.Right) < 16 &&
        Math.Abs(a.Top+a.Bottom-b.Top-b.Bottom) < 16 &&
        a.Width >= b.Width*.8 && a.Height >= b.Height*.7;
    if (boxes.Count!=expected.Length || !boxes.All(frame.Contains) ||
        !expected.All(want=>boxes.Count(got=>Near(got,want))==1))
        throw new InvalidOperationException($"{name} expected {string.Join(" ",expected)}, detected {string.Join(" ",boxes)}");
    Console.WriteLine($"PASS {name}, {boxes.Count} detections in {watch.ElapsedMilliseconds}ms");
}

using (var frame = Panel(2048,1536))
{
    Check("Lines crossing horizontal and vertical tile seams",frame,1,
        Label(frame,1024,768,"Automatic backup",28),
        Label(frame,1024,350,"Project Settings",25),
        Label(frame,460,768,"Cloud Sync",24));
}

using (var frame = Panel(3840,2160))
{
    var first = Label(frame,160,120,"Open File",26);
    var second = Label(frame,3620,1980,"Options",28);
    Check("4K canvas mapped to physical pixels",frame,0,first,second);
    using var stop = new CancellationTokenSource();
    stop.CancelAfter(20);
    try
    {
        AutoDetector.Detect(frame,session,true,8,stop.Token);
        throw new InvalidOperationException("Large frame failed to cancel");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        Console.WriteLine("PASS cancellation");
    }
}

using (var frame = Panel(256,96))
{
    Check("Empty detection after cancellation",frame,0);
    var labels = new[] { Label(frame,128,22,"Open File",12), Label(frame,80,64,"Save",12), Label(frame,170,64,"Cancel",12) };
    Check("8x small controls",frame,8,labels);
    int height=frame.Height;
    frame.RotateFlip(RotateFlipType.Rotate90FlipNone);
    Check("Sidebars",frame,0,labels.Select(b=>new Rectangle(height-b.Bottom,b.X,b.Height,b.Width)).ToArray());
}

using (var frame=Panel(520,110))
{
    var labels = new[] { Label(frame,100,30,"Open File",20), Label(frame,202,30,"本地文件",20),
        Label(frame,240,80,"저장 중입니다",20), Label(frame,394,80,"ファイルを開く",20) };
    Check("Adjacent labels and intra-label spaces",frame,1,labels);
    Check("Adjacent labels after enlargement",frame,0,labels);
}
