using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PingYi;

// One detector for all scripts. Only automatic mode compares two readings.
// A fixed source uses one recognizer, independent of surrounding text.
internal static class AutoOcr
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory,"ocr");
    private static readonly Lazy<InferenceSession> Detector = new(() => Open("det"));
    private static readonly Lazy<Recognizer> General = new(() => new("ch"));
    private static readonly Lazy<Recognizer> Korean = new(() => new("ko"));
    private static readonly SemaphoreSlim Gate = new(1);
    private static Recognizer? extra;

    // Only known model identifiers reach the file loader. No paths are
    // constructed from the user's language tag.
    internal static string? ModelFor(string tag) => tag.Split('-')[0].ToLowerInvariant() switch
    {
        "zh" or "ja" or "en"=>"ch",
        "ko"=>"ko",
        "fr" or "de" or "es" or "pt" or "it" or "id" or "ms" or "nl" or "pl" or "tr" or "sv" or "cs"=>"latin",
        "ru" or "uk"=>"eslav",
        "vi"=>"vi", "th"=>"th", "hi"=>"devanagari", "ar"=>"arabic", "he"=>"he",
        _=>null
    };

    // Called under Gate. Keep at most one additional script in memory when
    // switching between fixed sources, reusing it across dynamic crops.
    private static Recognizer Select(string name)
    {
        if (name=="ch") return General.Value;
        if (name=="ko") return Korean.Value;
        if (extra?.Name==name) return extra;
        extra?.Dispose();
        extra=null;
        return extra=new Recognizer(name);
    }

    private static InferenceSession Open(string name)
    {
        using var options = new SessionOptions {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount/3,1,3),
            InterOpNumThreads = 1, EnableMemoryPattern = false
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning","0");
        return new InferenceSession(Path.Combine(Root,name+".onnx"),options);
    }

    private readonly record struct Reading(string Text, double Confidence, int Angle);
    private sealed class Recognizer : IDisposable
    {
        internal string Name { get; }
        private readonly InferenceSession session;
        private readonly string[] characters;
        private readonly string input;

        internal Recognizer(string name)
        {
            Name=name;
            characters = File.ReadAllLines(Path.Combine(Root,name+".txt"));
            session = Open(name);
            input = session.InputMetadata.Keys.Single();
        }

        public void Dispose() => session.Dispose();

        internal Reading Run(DenseTensor<float> pixels,int angle)
        {
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(input,pixels) });
            var output = (DenseTensor<float>)results.First().AsTensor<float>();
            int classes = output.Dimensions[2];
            if (classes != characters.Length+2) throw new InvalidDataException("OCR vocabulary mismatch");
            var scores = output.Buffer.Span;
            var text = new StringBuilder();
            int previous = 0, count = 0;
            double score = 0;
            // CTC emits 0 for blank. Repeated tokens with no intervening
            // blank describe a single character, including for multi-byte text.
            for (int i=0; i<scores.Length; i+=classes)
            {
                var step = scores.Slice(i,classes);
                int best = System.Numerics.Tensors.TensorPrimitives.IndexOfMax<float>(step);
                if (best != 0 && best != previous)
                {
                    text.Append(best==classes-1 ? " " : characters[best-1]);
                    score += step[best];
                    count++;
                }
                previous = best;
            }
            var value=text.ToString().Trim();
            if (Name=="arabic") value=ArabicOrder(value);
            return new Reading(value,score/Math.Max(1,count),angle);
        }
    }

    // The Arabic CTC model emits visual order. Reverse token order while
    // preserving Latin words, decimal numbers and combining marks. The
    // Hebrew recognizer already returns logical Unicode order.
    internal static string ArabicOrder(string value)
    {
        if (!value.Any(c=>c is >= '\u0600' and <= '\u06ff' && char.IsLetter(c))) return value;
        var units=Regex.Matches(value,@"[A-Za-z]+|\p{Nd}+(?:[.,:/٫٬]\p{Nd}+)*|[\uD800-\uDBFF][\uDC00-\uDFFF]|.\p{M}*");
        return string.Concat(units.Reverse().Select(m=>m.Value));
    }

    private static DenseTensor<float> Input(Bitmap image, string? model, double stretch = 1)
    {
        const int height = 48;
        int width = Math.Clamp((int)Math.Ceiling(stretch*height*image.Width/image.Height),8,2304);
        int stride = Math.Max(48,(width+7)/8*8);
        if (model=="he") stride=Math.Max(48,(width+15)/16*16);
        if (model=="vi")
        {
            width=Math.Min(width,1280);
            stride=width<=320 ? 320 : width<=640 ? 640 : 1280;
        }
        using var scaled = new Bitmap(width,height,PixelFormat.Format32bppRgb);
        using (var g=Graphics.FromImage(scaled))
        using (var attributes=new ImageAttributes())
        {
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(image,new Rectangle(0,0,width,height),0,0,image.Width,image.Height,GraphicsUnit.Pixel,attributes);
        }
        var tensor = new DenseTensor<float>(new[]{1,3,height,stride});
        var values = tensor.Buffer.Span;
        if (model=="he") values.Fill(1f); // white padding for the Hebrew line model
        var data = scaled.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            var row = new byte[width*4];
            int plane = height*stride;
            for (int y=0; y<height; y++)
            {
                Marshal.Copy(data.Scan0+y*data.Stride,row,0,row.Length);
                for (int x=0; x<width; x++)
                {
                    int pos = y*stride+x;
                    for (int c=0;c<3;c++) values[pos+c*plane] = row[x*4+c]/127.5f-1f;
                }
            }
        }
        finally { scaled.UnlockBits(data); }
        return tensor;
    }

    private static Reading Recognize(Bitmap line, int angle, CancellationToken token, Recognizer? fixedReader)
    {
        token.ThrowIfCancellationRequested();
        var input = Input(line,fixedReader?.Name);
        if (fixedReader!=null && fixedReader.Name!="ch") return fixedReader.Run(input,angle);
        var first = General.Value.Run(input,angle);
        // Small and full-size katakana often collapse to the same shape in
        // compact UI fonts. Re-read at a wider aspect ratio and only accept
        // a substitution when the rest of the string agrees exactly.
        const string large="アイウエオヤユヨツ", small="ァィゥェォャュョッ";
        bool ambiguous = false;
        for (int i=1;i<first.Text.Length;i++)
            if (first.Text[i-1] is >= 'ァ' and <= 'ヴ' && large.Contains(first.Text[i])) ambiguous=true;
        if (ambiguous)
        {
            token.ThrowIfCancellationRequested();
            var wide = General.Value.Run(Input(line,"ch",2.1),angle);
            bool agrees = wide.Confidence>=.8 && wide.Text.Length==first.Text.Length;
            for (int i=0;agrees && i<wide.Text.Length;i++)
            {
                if (wide.Text[i]==first.Text[i]) continue;
                int index=small.IndexOf(wide.Text[i]);
                agrees=index>=0 && first.Text[i]==large[index];
            }
            if (agrees) first = first with {Text=wide.Text};
        }
        if (fixedReader!=null || (first.Confidence >= .94 && first.Text.Length >= 2 && first.Text.All(char.IsAscii))) return first;
        token.ThrowIfCancellationRequested();
        var other = Korean.Value.Run(input,angle);
        bool hangul = other.Text.Any(c => c is >= '\uac00' and <= '\ud7a3');
        return hangul && other.Confidence > Math.Max(.67,first.Confidence-.01) ? other : first;
    }

    private static TextBoxHit? ReadLine(Bitmap image, Rectangle rect, Point origin, int orientation, CancellationToken token,
        Recognizer? fixedReader)
    {
        bool vertical = rect.Height > rect.Width*1.4;
        int angle = orientation switch { 1=>0, 2=>90, 3=>270, 4=>180, _=>vertical ? 90 : 0 };
        using var crop = image.Clone(rect,PixelFormat.Format32bppRgb);
        if (angle != 0) crop.RotateFlip(angle switch {
            90=>RotateFlipType.Rotate270FlipNone, 270=>RotateFlipType.Rotate90FlipNone, _=>RotateFlipType.Rotate180FlipNone
        });
        var best = Recognize(crop,angle,token,fixedReader);
        if (orientation==0 && (vertical || best.Confidence<.84))
        {
            crop.RotateFlip(RotateFlipType.Rotate180FlipNone);
            var other = Recognize(crop,angle+180,token,fixedReader);
            if (other.Confidence > best.Confidence+.04 && other.Text.Any(char.IsLetter)) best = other;
            else crop.RotateFlip(RotateFlipType.Rotate180FlipNone);
        }
        if (orientation==0 && (best.Text.Length<2 || best.Confidence<.7) && rect.Height>=rect.Width &&
            rect.Height<rect.Width*2.5)
        {
            foreach (int trial in vertical ? new[]{0,180} : new[]{90,270})
            {
                using var rotated = image.Clone(rect,PixelFormat.Format32bppRgb);
                if (trial!=0) rotated.RotateFlip(trial switch {
                    90=>RotateFlipType.Rotate270FlipNone, 270=>RotateFlipType.Rotate90FlipNone, _=>RotateFlipType.Rotate180FlipNone
                });
                var other = Recognize(rotated,trial,token,fixedReader);
                if (other.Text.Length>=2 && other.Confidence>Math.Max(.8,best.Confidence-.035) && other.Text.Any(char.IsLetter))
                {
                    crop.RotateFlip((RotateFlipType)(((best.Angle-trial+360)%360)/90));
                    best=other;
                }
            }
        }
        if (best.Confidence<.56 || !best.Text.Any(char.IsLetter)) return null;
        var area = new Rectangle(Point.Empty,crop.Size);
        var data = crop.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            var (size,center,height) = ScreenReader.MeasureInk(data,area,best.Text,new int[area.Width],new byte[area.Height]);
            var background = ScreenReader.Background(data,Rectangle.Inflate(area,-1,-1));
            rect.Offset(origin);
            // Correct for text detector padding without rescaling the original
            // source or moving the physical click target.
            if (center.HasValue && height>0)
            {
                int top = (int)(center.Value-height*.5);
                if (best.Angle is 90 or 270)
                    rect = new Rectangle(best.Angle==90 ? rect.Right-top-(int)height : rect.Left+top,
                        rect.Y,(int)height,rect.Height);
                else
                    rect = new Rectangle(rect.X,best.Angle==180 ? rect.Bottom-top-(int)height : rect.Top+top,
                        rect.Width,(int)height);
            }
            bool side = best.Angle is 90 or 270;
            return new TextBoxHit(rect,best.Text,background,size,side ? null : rect.Top+rect.Height*.5,height,
                best.Angle,side ? rect.Left+rect.Width*.5 : null);
        }
        finally { crop.UnlockBits(data); }
    }

    internal static IReadOnlyList<TextBoxHit> Read(Bitmap image,Point origin,CancellationToken token,
        int orientation,bool enhanceSmallText,int smallTextScale,string? model=null)
    {
        Gate.Wait(token);
        try
        {
            var fixedReader=model==null ? null : Select(model);
            var boxes = AutoDetector.Detect(image,Detector.Value,enhanceSmallText,smallTextScale,token);
            var hits = new List<TextBoxHit>(boxes.Count);
            foreach (var rect in boxes)
            {
                token.ThrowIfCancellationRequested();
                if (rect.Width<4 || rect.Height<4) continue;
                if (ReadLine(image,rect,origin,orientation,token,fixedReader) is { } hit) hits.Add(hit);
            }
            return hits;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or TypeInitializationException or DllNotFoundException)
        {
            throw new InvalidOperationException(Ui.T("本机识别模型不可用。请完整解压新版便携包，保留 ocr 文件夹。"),ex);
        }
        finally { Gate.Release(); }
    }
}
