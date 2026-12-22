using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using PingYi;

// Exercise the estimator with known bounding boxes so recognition confidence
// cannot selectively remove the smallest or hardest rows from these tests.
internal static class InkTests
{
    private const int Width = 380, Height = 74;
    private enum Style { Plain, Border, Shadow, Gradient, Blur }

    internal static void Run()
    {
        using var image = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        using var format = StringFormat.GenericTypographic;
        var data = new int[Width * Height];
        var buf = new int[data.Length];
        var scratch = new int[Width];
        var contrast = new byte[Height];
        var stats = new Dictionary<Style, List<(double Error, double Center, double Ink)>>();
        foreach (var kind in Enum.GetValues<Style>()) stats.Add(kind, new());
        foreach (var family in new[] { "Segoe UI", "Arial", "Tahoma", "Calibri", "Verdana", "Microsoft YaHei UI" })
        foreach (var size in new[] { 11, 13, 16, 19, 23, 30, 40 })
        foreach (var weight in new[] { FontStyle.Regular, FontStyle.Bold })
        {
            using var font = new Font(family, size, weight, GraphicsUnit.Pixel);
            foreach (var word in new[] { "File", "OPTIONS", "Lighting", "Quality", "resume", "gyro", "Save changes", "motion", "Display", "Layers" })
            {
                using (var g = Graphics.FromImage(image))
                {
                    g.Clear(Color.Black);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(word, font, Brushes.White, 12, 6, format);
                }
                var raw = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadWrite, image.PixelFormat);
                try
                {
                    Marshal.Copy(raw.Scan0, data, 0, data.Length);
                    int left = Width, right = 0, top = Height, bottom = 0;
                    for (int i = 0; i < data.Length; i++)
                    {
                        data[i] &= 255;
                        if (data[i] < 64) continue;
                        left = Math.Min(left, i % Width);
                        right = Math.Max(right, i % Width + 1);
                        top = Math.Min(top, i / Width);
                        bottom = Math.Max(bottom, i / Width + 1);
                    }
                    int margin = 2 + size % 5;
                    var bounds = Rectangle.FromLTRB(left - margin, top - 3, right + 3, bottom + 3);
                    foreach (var (style, values) in stats)
                    {
                        for (int y = bounds.Top - 1; y <= bounds.Bottom; y++)
                        for (int x = bounds.Left; x < bounds.Right; x++)
                        {
                            int i = y * Width + x;
                            int v = data[i];
                            v = style switch
                            {
                                Style.Border when x == left - 1 => 210,
                                Style.Shadow => Math.Max(v, data[i - Width * 2 - 1] * 2 / 5),
                                Style.Gradient => 24 + (x - left) * 100 / bounds.Width + v / 2,
                                Style.Blur => (v * 4 + data[i - Width] + data[i + Width] + data[i - 1] + data[i + 1]) / 8,
                                _ => v
                            };
                            buf[i] = (weight == FontStyle.Regular ? v : 255 - v) * 0x010101;
                        }
                        Marshal.Copy(buf, 0, raw.Scan0, buf.Length);
                        var box = style == Style.Plain ? Rectangle.FromLTRB(left, top, right, bottom) : bounds;
                        var result = ScreenReader.MeasureInk(raw, box, word, scratch, contrast);
                        values.Add((Math.Abs(result.Size / size - 1),
                                    Math.Abs(result.CenterY.GetValueOrDefault() - (top + bottom) / 2d),
                                    Math.Abs(result.Height - (bottom - top))));
                        if (style == Style.Plain && word == "Layers" && result.Height < (bottom - top) * .85)
                            throw new InvalidOperationException($"Missed the ascender in {family} {size}px {word}.");
                    }
                }
                finally { image.UnlockBits(raw); }
            }
        }
        foreach (var (style, values) in stats)
        {
            double avg = values.Average(v => v.Error);
            double p95 = values.Select(v => v.Error).Order().ElementAt((int)(values.Count * .95));
            double center = values.Average(v => v.Center);
            double ink = values.Average(v => v.Ink);
            Console.WriteLine($"Ink {style,-8} {values.Count} labels. Mean {avg:P1}, p95 {p95:P1}, center {center:F2}px, height {ink:F2}px");
            if (avg > .075 || p95 > .20 || center > .5 || ink > .9)
                throw new InvalidOperationException($"Unstable glyph measurements on {style} backgrounds.");
        }
    }
}
