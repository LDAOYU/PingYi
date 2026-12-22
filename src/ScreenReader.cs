using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace PingYi;

// All measurements are physical pixels. FontPixels estimates the source em,
// InkCenterY is an absolute virtual-desktop Y, and InkHeight is visible ink.
// A zero size or null center means the measurement was not reliable.
internal sealed record TextBoxHit(Rectangle Bounds, string Text, Color Background = default,
    double FontPixels = 0, double? InkCenterY = null, double InkHeight = 0,
    int Rotation = 0, double? InkCenterX = null)
{
    public bool Vertical => Rotation is 90 or 270;
}

// One instance per sequential capture session. Retain the OCR result and a
// lightweight fingerprint only; the source image is disposed after each pass.
internal sealed class ScreenCache
{
    private (Rectangle Region, string Language, ulong Signature, int Orientation, bool Enhanced, int Zoom) lastFrame;
    private IReadOnlyList<TextBoxHit>? lastHits;

    public Task<IReadOnlyList<TextBoxHit>> ReadAsync(
        Rectangle region, string languageTag, CancellationToken token, Action? captured = null, int orientation = 0,
        bool enhanceSmallText = true, int smallTextScale = 0) =>
        Task.Run(async () =>
        {
            using var source = ScreenReader.Capture(region);
            captured?.Invoke();
            return await ReadBitmapAsync(source, region.Location, languageTag, token, orientation,
                enhanceSmallText, smallTextScale).ConfigureAwait(false);
        }, token);

    internal async Task<IReadOnlyList<TextBoxHit>> ReadBitmapAsync(
        Bitmap source, Point origin, string languageTag, CancellationToken token, int orientation = 0,
        bool enhanceSmallText = true, int smallTextScale = 0)
    {
        token.ThrowIfCancellationRequested();
        var frame = (new Rectangle(origin, source.Size), languageTag, Fingerprint(source), orientation,
            enhanceSmallText, enhanceSmallText ? smallTextScale : 0);
        token.ThrowIfCancellationRequested();
        if (lastHits != null && lastFrame == frame) return lastHits;
        var hits = await ScreenReader.ReadBitmapAsync(source, origin, languageTag, token, orientation,
            enhanceSmallText, smallTextScale).ConfigureAwait(false);
        lastFrame = frame;
        return lastHits = hits;
    }

    private static ulong Fingerprint(Bitmap source)
    {
        // Sample every other row and alternate columns between samples. Ignore
        // the unused high byte of the GDI surface so it cannot trigger refreshes.
        var row = new int[source.Width];
        ulong hash = 14695981039346656037;
        var data = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < data.Height; y += 2)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, data.Stride * y), row, 0, row.Length);
                for (int x = (y >> 1) & 1; x < row.Length; x += 2)
                    hash = unchecked((hash ^ (uint)(row[x] & 0xFFFFFF)) * 1099511628211UL);
            }
        }
        finally { source.UnlockBits(data); }
        return hash;
    }
}

internal static class ScreenReader
{
    public static IReadOnlyList<(string Tag, string Name)> Languages() =>
        OcrEngine.AvailableRecognizerLanguages
            .Select(l => (Tag: l.LanguageTag, Name: l.DisplayName))
            .OrderByDescending(l => l.Tag.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            .ThenBy(l => l.Name).ToArray();

    // The caller uses physical virtual-desktop pixels. Do not clip the left-hand
    // monitor's negative coordinates or rescale them by the primary monitor DPI.
    public static Task<IReadOnlyList<TextBoxHit>> ReadAsync(
        Rectangle region, string languageTag, CancellationToken token, Action? captured = null) =>
        new ScreenCache().ReadAsync(region, languageTag, token, captured);

    internal static Bitmap Capture(Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0)
            throw new ArgumentException("请重新选择识别区域。", nameof(region));
        var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb);
        try
        {
            var screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) throw new InvalidOperationException("无法获取桌面画面。");
            try
            {
                using var g = Graphics.FromImage(bitmap);
                var target = g.GetHdc();
                try
                {
                    const uint SrcCopy = 0x00CC0020, CaptureBlt = 0x40000000;
                    if (!BitBlt(target, 0, 0, region.Width, region.Height, screen, region.X, region.Y,
                        SrcCopy | CaptureBlt))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "屏幕截取失败，请检查所选范围。");
                }
                finally { g.ReleaseHdc(target); }
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static async Task<IReadOnlyList<TextBoxHit>> ReadBitmapAsync(
        Bitmap source, Point origin, string languageTag, CancellationToken token, int orientation = 0,
        bool enhanceSmallText = true, int smallTextScale = 0)
    {
        var first = await OrientedOcr.ReadAsync(source, origin, languageTag, token, orientation).ConfigureAwait(false);
        if (!enhanceSmallText) return first;
        return await OrientedOcr.RefineAsync(source, origin, languageTag, token, orientation,first,smallTextScale).ConfigureAwait(false);
    }

    internal static async Task<IReadOnlyList<TextBoxHit>> ReadUprightAsync(
        Bitmap source, Point origin, string languageTag, CancellationToken token, bool native = false, bool crisp = false,
        Bitmap? recognitionInput = null)
    {
        token.ThrowIfCancellationRequested();
        var language = new Language(string.IsNullOrWhiteSpace(languageTag) ? "en-US" : languageTag);
        var engine = OcrEngine.TryCreateFromLanguage(language)
            ?? throw new InvalidOperationException($"请先在 Windows 的语言选项中安装“{language.DisplayName}”的文字识别功能。");

        // Windows OCR benefits from larger UI glyphs. Cap both the dimensions
        // and total pixel count to bound working memory on high-resolution screens.
        const double maxGrayPixels = 32 * 1024 * 1024; // 32 MiB permits 2× upscaling of 3840 × 2160.
        double limit = Math.Min(Math.Sqrt(maxGrayPixels / source.Width / source.Height),
            (double)OcrEngine.MaxImageDimension / Math.Max(source.Width, source.Height));
        double scale = !native && limit >= 2 ? 2 : Math.Min(1, limit);
        int width = recognitionInput?.Width ?? Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = recognitionInput?.Height ?? Math.Max(1, (int)Math.Round(source.Height * scale));
        using var image = Prepare(recognitionInput ?? source, width, height, crisp);
        token.ThrowIfCancellationRequested();
        var result = await engine.RecognizeAsync(image).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var pixels = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppRgb);
        try { return GetHits(result, pixels, new Rectangle(origin, source.Size), width, height); }
        finally { source.UnlockBits(pixels); }
    }

    private static SoftwareBitmap Prepare(Bitmap source, int width, int height, bool crisp)
    {
        // Convert ClearType color fringing to luma before scaling. Expanding
        // directly to Gray8 avoids holding a second full-size color bitmap.
        int sw = source.Width, sh = source.Height;
        var row = new int[sw];
        var length = checked(width * height);
        var bytes = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var data = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    int sy = (int)((long)y * sh / height);
                    Marshal.Copy(IntPtr.Add(data.Scan0, sy * data.Stride), row, 0, sw);
                    int start = y * width;
                    if (width == sw * 2 && height == sh * 2)
                    {
                        var current = bytes.AsSpan(start, width);
                        // Bilinear pixel centers fall 1/4 and 3/4 of the way
                        // between each pair. Leave outermost samples unchanged.
                        byte prev = current[0] = Gray(row[0]);
                        for (int x = 1; x < sw; x++)
                        {
                            byte next = Gray(row[x]);
                            current[2 * x - 1] = (byte)((3 * prev + next) >> 2);
                            current[2 * x] = (byte)((prev + 3 * next) >> 2);
                            prev = next;
                        }
                        current[^1] = prev;
                        Array.Copy(bytes, start, bytes, start + width, width);
                        if (y != 0)
                        {
                            var previous = bytes.AsSpan(start - width, width);
                            for (int x = 0; x < width; x++)
                            {
                                int a = previous[x], b = current[x];
                                previous[x] = (byte)((3 * a + b) >> 2);
                                current[x] = (byte)((a + 3 * b) >> 2);
                            }
                        }
                        y++;
                    }
                    else if (width == sw)
                        for (int x = 0; x < sw; x++) bytes[start + x] = Gray(row[x]);
                    else
                        for (int x = 0; x < width; x++) bytes[start + x] = Gray(row[(long)x * sw / width]);
                }
            }
            finally { source.UnlockBits(data); }
            if (crisp && width == sw*2 && height == sh*2)
            {
                // Preserve the thin strokes of small antialiased UI labels.
                // Keep the prior unfiltered row to avoid directional bias.
                var above = bytes.AsSpan(0,width).ToArray();
                for (int y=1; y<height-1; y++)
                {
                    int offset=y*width, left=bytes[offset];
                    for (int x=1;x<width-1;x++)
                    {
                        int v=bytes[offset+x];
                        int laplace=4*v-above[x]-left-bytes[offset+x+1]-bytes[offset+x+width];
                        above[x]=(byte)v;
                        left=v;
                        bytes[offset+x]=(byte)Math.Clamp(v+laplace/6,0,255);
                    }
                }
            }
            return SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(0, length),
                BitmapPixelFormat.Gray8, width, height, BitmapAlphaMode.Ignore);
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }

    }

    internal static byte Gray(int pixel) =>
        (byte)((77 * ((pixel >> 16) & 255) + 150 * ((pixel >> 8) & 255) + 29 * (pixel & 255)) >> 8);

    private static IReadOnlyList<TextBoxHit> GetHits(OcrResult result, BitmapData source, Rectangle region, int width, int height)
    {
        var hits = new List<TextBoxHit>();
        var row = new int[source.Width];
        var contrast = new byte[source.Height];
        double xScale = (double)region.Width / width, yScale = (double)region.Height / height;
        // Word bounds refer to Windows OCR's deskewed image. Even a tiny
        // angle can displace a sidebar by an entire line on a large screen.
        double angle = (result.TextAngle ?? 0) * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        foreach (var line in result.Lines)
        {
            // OCR often returns adjacent menu labels in one line. Keep ordinary
            // inter-word spacing together but anchor separated labels individually.
            var words = line.Words;
            var heights = words.Select(w => w.BoundingRect.Height).Order().ToArray();
            if (heights.Length == 0) continue;
            var splitGap = Math.Max(7 / xScale, heights[heights.Length / 2] * 0.82);
            var raw = line.Text;
            var text = new StringBuilder();
            int cursor = 0;
            Rectangle bounds = Rectangle.Empty;
            Windows.Foundation.Rect? previous = null;

            void Finish()
            {
                var value = text.ToString().Trim();
                if (value.Length >= 5 && value[1]==' ' && char.IsAsciiLetter(value[0]) &&
                    value[2..].All(char.IsAsciiLetter) && OrientedOcr.IsKnownWord(value.Remove(1,1)))
                    value = value.Remove(1,1);
                if (!bounds.IsEmpty && value.Any(char.IsLetter))
                {
                    double dx = bounds.X - region.X + (bounds.Width - region.Width)*.5;
                    double dy = bounds.Y - region.Y + (bounds.Height - region.Height)*.5;
                    bounds.Offset((int)Math.Round(dx*(cos-1)-dy*sin),(int)Math.Round(dx*sin+dy*(cos-1)));
                    bounds = Rectangle.Intersect(bounds, region);
                    if (bounds.Width > 0 && bounds.Height > 0)
                    {
                        var local = bounds;
                        local.Offset(-region.X, -region.Y);
                        var (size, center, height) = MeasureInk(source, local, value, row, contrast);
                        hits.Add(new TextBoxHit(bounds, value, Background(source, local),
                            size, center + region.Top, height));
                    }
                }
                text.Clear();
                bounds = Rectangle.Empty;
            }

            foreach (var word in words)
            {
                var r = word.BoundingRect;
                if (previous is { } p && Math.Max(r.Left - p.Right, p.Left - r.Right) >= splitGap)
                    Finish();
                previous = r;
                var part = Rectangle.FromLTRB(
                    region.Left + (int)Math.Floor(r.Left * xScale),
                    region.Top + (int)Math.Floor(r.Top * yScale),
                    region.Left + (int)Math.Ceiling(r.Right * xScale),
                    region.Top + (int)Math.Ceiling(r.Bottom * yScale));
                if (part.Width <= 0 || part.Height <= 0) continue;
                bounds = bounds.IsEmpty ? part : Rectangle.Union(bounds, part);

                // Windows may insert a space after every Han character or kana.
                var value = word.Text;
                int offset = raw.IndexOf(value, cursor, StringComparison.Ordinal);
                if (text.Length != 0 && value.Length != 0 && offset != cursor &&
                    !(IsCjk(text[^1]) && IsCjk(value[0]))) text.Append(' ');
                text.Append(value);
                if (offset >= 0) cursor = offset + value.Length;
            }
            Finish();
        }
        return hits;

        static bool IsCjk(char c) => c is >= '\u3000' and <= '\u30ff' or >= '\u3400' and <= '\u9fff'
            or >= '\uf900' and <= '\ufaff' or >= '\uff00' and <= '\uff9f';
    }

    internal static (double Size, double? CenterY, double Height) MeasureInk(
        BitmapData pixels, Rectangle area, string text, int[] row, byte[] contrast)
    {
        // Local horizontal contrast finds strokes on a shaded background.
        // Accept either polarity: a tightly cropped ascender (e.g. the L in
        // Layers) may expose only one edge within the OCR rectangle.
        int first = Math.Max(0, area.Y - 1);
        int end = Math.Min(pixels.Height, area.Bottom + 1);
        if (end - first < 4 || area.Width < 2) return default;
        int span = Math.Min(Math.Clamp(area.Height / 5, 2, 8), Math.Max(1, area.Width / 4));

        void ReadRow(int y)
        {
            Marshal.Copy(IntPtr.Add(pixels.Scan0, y * pixels.Stride + area.X * 4), row, 0, area.Width);
            for (int x = 0; x < area.Width; x++) row[x] = Gray(row[x]);
        }

        // A control edge extending from the top margin through the bottom
        // margin is background. Compare gradients so a soft tint doesn't
        // prevent the same edge being detected at opposite ends.
        Span<short> background = area.Width <= 1024 ? stackalloc short[area.Width] : new short[area.Width];
        ReadRow(first);
        for (int x = span; x < area.Width; x++)
            background[x] = (short)(row[x] - row[x - span]);
        ReadRow(end - 1);
        for (int x = span; x < area.Width; x++)
            if (Math.Abs(row[x] - row[x - span] - background[x]) > 12) background[x] = 0;

        int peak = 0;
        for (int y = first; y < end; y++)
        {
            ReadRow(y);
            int score = 0;
            for (int x = span; x < area.Width; x++)
            {
                int delta = row[x] - row[x - span];
                int strength = Math.Min(Math.Abs(delta), Math.Abs(delta - background[x]));
                score = Math.Max(score, strength);
            }
            contrast[y] = (byte)score;
            peak = Math.Max(peak, score);
        }
        if (peak < 20) return default;
        // Reject soft shadows and antialiasing fringes relative to this
        // label's own contrast, including pale text on dark toolbars.
        int threshold = Math.Max(12, (int)Math.Round(peak * .45));
        while (first < end && contrast[first] < threshold) first++;
        while (end > first && contrast[end - 1] < threshold) end--;
        int height = end - first;
        if (height < 4) return default;
        return (height / InkFraction(text), first + height / 2d, height);
    }

    // Typical Latin UI fonts have an x-height around half an em. Vary the
    // expected ink span with the glyphs present, not with the OCR line height.
    private static double InkFraction(string text)
    {
        double top = 0, bottom = 0;
        foreach (var c in text)
        {
            if (char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) top = Math.Max(top, .735);
            else if (char.IsAsciiLetterLower(c))
            {
                if ("gjpqy".Contains(c)) bottom = .23;
                double ascent = "bdfhijkl".Contains(c) ? .755 : c == 't' ? .685 : .535;
                top = Math.Max(top, ascent);
            }
            else if (char.IsLetter(c)) return .9;
        }
        return top > 0 ? top + bottom : .85;
    }

    private static Color Background(BitmapData source, Rectangle area)
    {
        // Sample physical pixels just outside the original glyph bounds, before
        // enlargement. Per-channel medians reject stray glyphs and thin separators.
        Span<byte> reds = stackalloc byte[32], greens = stackalloc byte[32], blues = stackalloc byte[32];
        int count = 0;
        for (int depth = 1; depth <= 2; depth++)
        for (int side = 0; side < 4; side++)
        for (int pos = 1; pos <= 4; pos++)
        {
            int x = side == 0 ? area.Left - depth : side == 1 ? area.Right - 1 + depth :
                area.Left + (area.Width - 1) * pos / 5;
            int y = side == 2 ? area.Top - depth : side == 3 ? area.Bottom - 1 + depth :
                area.Top + (area.Height - 1) * pos / 5;
            if ((uint)x >= source.Width || (uint)y >= source.Height) continue;
            var sample = Color.FromArgb(Marshal.ReadInt32(source.Scan0, y * source.Stride + x * 4));
            reds[count] = sample.R;
            greens[count] = sample.G;
            blues[count++] = sample.B;
        }
        if (count == 0) return default;
        reds[..count].Sort();
        greens[..count].Sort();
        blues[..count].Sort();
        return Color.FromArgb(reds[count / 2], greens[count / 2], blues[count / 2]);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr source, int sx, int sy, uint op);
}
