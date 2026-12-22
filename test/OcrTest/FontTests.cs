using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PingYi;
using Wpf = System.Windows;
using Media = System.Windows.Media;

internal static class FontTests
{
    private static readonly int[] Fonts = { 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 36, 42, 48 };
    private static readonly string[] Labels = { "OPTIONS", "Cancel", "Graphics", "memory", "camera", "restore" };
    private static readonly Point Origin = new(-1710, -440);
    private const int W = 270, H = 85;
    private sealed record Sample(string Text, int Size, Rectangle Cell);

    private static List<Sample> Fixtures(bool mixed)
    {
        var samples = new List<Sample>();
        for (int row = 0; row < Fonts.Length; row++)
        for (int col = 0; col < Labels.Length; col++)
        {
            int size = Fonts[mixed ? (row + col * 5) % Fonts.Length : row];
            samples.Add(new Sample(Labels[col], size, new Rectangle(W * col, H * row, W, H)));
        }
        return samples;
    }

    private static Bitmap Render(string family, List<Sample> samples, bool wpf)
    {
        int w = W * Labels.Length, h = H * Fonts.Length;
        var bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        if (!wpf)
        {
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.White);
            foreach (var sample in samples)
            {
                using var font = new Font(family, sample.Size, GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, sample.Text, font, sample.Cell, Color.Black, Color.White,
                    TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
        else
        {
            // WPF drawing uses an STA but never creates a visible window.
            var thread = new Thread(() =>
            {
                var source = new Media.DrawingVisual();
                using (var dc = source.RenderOpen())
                {
                    dc.DrawRectangle(Media.Brushes.Black, null, new Wpf.Rect(0, 0, w, h));
                    foreach (var s in samples)
                    {
                        var ft = new Media.FormattedText(s.Text, CultureInfo.InvariantCulture,
                            Wpf.FlowDirection.LeftToRight, new Media.Typeface(family), s.Size, Media.Brushes.White,
                            null, Media.TextFormattingMode.Display, 1);
                        dc.DrawText(ft, new Wpf.Point(s.Cell.X + (W - ft.Width) / 2, s.Cell.Y + (H - ft.Height) / 2));
                    }
                }
                var target = new Media.Imaging.RenderTargetBitmap(w, h, 96, 96, Media.PixelFormats.Pbgra32);
                target.Render(source);
                var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try { target.CopyPixels(Wpf.Int32Rect.Empty, data.Scan0, w * h * 4, data.Stride); }
                finally { bitmap.UnlockBits(data); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        return bitmap;
    }

    private static (double Center, int Height) Reference(int[] pixels, int stride, Rectangle cell, bool light)
    {
        int top = cell.Bottom, bottom = cell.Top;
        for (int y = cell.Top; y < cell.Bottom; y++)
        for (int x = cell.Left; x < cell.Right; x++)
        {
            int pixel = pixels[y * stride + x];
            int value = (((pixel >> 16) & 255) + ((pixel >> 8) & 255) + (pixel & 255)) / 3;
            if ((light ? value : 255 - value) < 60) continue;
            top = Math.Min(y, top);
            bottom = Math.Max(y + 1, bottom);
            break;
        }
        return (Origin.Y + (bottom + top) / 2d, bottom - top);
    }

    internal static async Task Run()
    {
        InkTests.Run();
        foreach (var (family, mixed, wpf) in new[] {
                     ("Segoe UI", false, false), ("Arial", true, false), ("Segoe UI", true, true),
                     ("Microsoft YaHei UI", false, true) })
        {
            var fixtures = Fixtures(mixed);
            using var bitmap = Render(family, fixtures, wpf);
            var pixels = new int[bitmap.Width * bitmap.Height];
            var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, bitmap.PixelFormat);
            try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { bitmap.UnlockBits(data); }
            var matches = await ScreenReader.ReadBitmapAsync(bitmap, Origin, "en-US", CancellationToken.None, orientation: 1);
            var errors = new List<double>();
            var testedSizes = new HashSet<int>();
            var centers = new List<double>();
            var ink = new List<double>();
            Console.WriteLine($"Family={family}, mixed={mixed}, WPF={wpf}");
            foreach (var sample in fixtures)
            {
                var area = sample.Cell;
                area.Offset(Origin);
                var hit = matches.FirstOrDefault(m => area.Contains(m.Bounds) &&
                    string.Equals(m.Text, sample.Text, StringComparison.OrdinalIgnoreCase));
                if (hit == null) continue;
                var actual = Reference(pixels, bitmap.Width, sample.Cell, wpf);
                double error = Math.Abs(hit.FontPixels / sample.Size - 1);
                testedSizes.Add(sample.Size);
                errors.Add(error);
                centers.Add(Math.Abs(hit.InkCenterY.GetValueOrDefault() - actual.Center));
                ink.Add(Math.Abs(hit.InkHeight - actual.Height));
                if (error >= .12 || centers.Last() > 1)
                    Console.WriteLine($"  {sample.Text,-12}{sample.Size} => {hit.FontPixels:0.0} ({error:P1}) ink {hit.InkHeight}/{actual.Height}, center Δ{centers.Last()}");
            }
            if (errors.Count < fixtures.Count * .80 || testedSizes.Count != Fonts.Length)
                throw new InvalidOperationException("Too few recognized labels for the type size test.");
            double p95 = errors.Order().ElementAt((int)(errors.Count * .95));
            Console.WriteLine($"Measured {errors.Count}/{fixtures.Count}. Mean {errors.Average():P1}, p95 {p95:P1}, max {errors.Max():P1}, center max Δ{centers.Max()}, height max Δ{ink.Max()}");
            if (errors.Average() > .07 || p95 > .13 || errors.Max() > .20 ||
                centers.Max() > 1.5 || ink.Max() > 3)
                throw new InvalidOperationException("Type size or visible glyph extents outside tolerance.");
        }
        await MixedLabels();
    }

    private static async Task MixedLabels()
    {
        using var bitmap = new Bitmap(900, 240, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            void Print(int x, int y, int em, string text)
            {
                using var font = new Font("Segoe UI", em, GraphicsUnit.Pixel);
                TextRenderer.DrawText(graphics, text, font, new Point(x, y),
                    Color.Black, Color.White, TextFormatFlags.NoPadding);
            }
            Print(28, 24, 36, "Settings");
            Print(166, 47, 13, "Edit");
            Print(206, 46, 14, "View");
            Print(256, 35, 24, "Account");
            Print(366, 46, 14, "Help");
            Print(409, 47, 13, "Save");
            Print(29, 112, 18, "Copy");
            Print(94, 112, 18, "EDIT");
            Print(160, 112, 18, "Settings");
            Print(270, 112, 18, "camera");
            Print(378, 112, 18, "memory");
            Print(29, 175, 20, "Change the order of the selected items.");
        }
        var hits = await ScreenReader.ReadBitmapAsync(bitmap, Origin, "en-US", CancellationToken.None, orientation: 1);
        Console.WriteLine("Mixed toolbar: " + string.Join(" | ", hits.Select(h => $"{h.Text} ({h.FontPixels:0.0}px)")));
    }
}
