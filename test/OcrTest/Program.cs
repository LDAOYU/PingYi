using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PingYi;

// All OCR test inputs are synthesized in memory. Never read or save the desktop.
var languages = ScreenReader.Languages();
Console.WriteLine(string.Join(" | ", languages));
if (!languages.Any(l => l.Tag == "en-US"))
    throw new InvalidOperationException("The test requires Windows en-US OCR.");

var dark = Color.FromArgb(35, 43, 62);
var accent = Color.FromArgb(31, 103, 211);
var origin = new Point(-850, 133);
var timer = new Stopwatch();
foreach (var size in new[] { new Size(803, 321), new Size(2560, 1440), new Size(3840, 2160) })
{
    using var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
    using (var graphics = Graphics.FromImage(bitmap))
    {
        graphics.Clear(Color.White);
        using var background = new SolidBrush(dark);
        using var button = new SolidBrush(accent);
        graphics.FillRectangle(background, 0, 0, size.Width, 135);
        graphics.FillRectangle(button, 24, 162, 158, 40);
        void Draw(string s, int x, int y, int px, Color color)
        {
            using var font = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
            var backgroundColor = y < 135 ? dark : x == 52 ? accent : Color.White;
            TextRenderer.DrawText(graphics, s, font, new Point(x, y), color, backgroundColor, TextFormatFlags.NoPadding);
        }
        Draw("File", 22, 12, 13, Color.White);
        Draw("Edit", 62, 12, 13, Color.White);
        Draw("View", 108, 12, 13, Color.White);
        Draw("Help", 160, 12, 13, Color.White);
        Draw("Preferences", 350, 12, 13, Color.White);
        Draw("General Settings", 22, 48, 24, Color.White);
        Draw("Account details", 22, 94, 15, Color.White);
        Draw("Privacy", 380, 94, 15, Color.White);
        Draw("Save changes", 52, 171, 16, Color.White);
        Draw("Cancel", 226, 171, 16, Color.Black);
        Draw("Please select a file to continue.", 22, 232, 15, Color.Black);
        Draw("Settings", 420, 232, 12, Color.Black);
        Draw("The quick brown fox jumps over the lazy dog.", 22, 265, 12, Color.Black);
        Draw("Downloading updates", size.Width - 205, size.Height - 45, 16, Color.Black);
    }

    var cache = new ScreenCache();
    timer.Restart();
    var hits = await cache.ReadBitmapAsync(bitmap, origin, "en-US", CancellationToken.None);
    Console.WriteLine($"{size} {timer.ElapsedMilliseconds} ms");
    foreach (var hit in hits) Console.WriteLine($"  {hit.Text,-46} {hit.Bounds}  {hit.Background.ToArgb():X8}  em {hit.FontPixels:0.0} ink {hit.InkHeight}@{hit.InkCenterY}");
    if (hits.Any(h => !new Rectangle(origin, size).Contains(h.Bounds)))
        throw new InvalidOperationException("Hit outside viewport.");
    if (!hits.Any(h => h.Text == "General Settings" && h.Background.ToArgb() == dark.ToArgb() &&
                       Math.Abs(h.Bounds.Left - origin.X - 22) < 6 && Math.Abs(h.Bounds.Top - origin.Y - 48) < 11))
        throw new InvalidOperationException("Title OCR, coordinates or sampling failed.");
    if (!hits.Any(h => h.Text == "Save changes" && h.Background.ToArgb() == accent.ToArgb()))
        throw new InvalidOperationException("Button OCR or sampling failed.");
    if (!hits.Any(h => h.Text == "Cancel" && h.Background.ToArgb() == Color.White.ToArgb()))
        throw new InvalidOperationException("Button splitting failed.");
    if (!new[] { "File", "Edit", "View", "Help" }.All(t => hits.Any(h => h.Text == t)))
        throw new InvalidOperationException("Menu splitting failed.");
    if (!hits.Any(h => h.Text == "Downloading updates" &&
                       Math.Abs(h.Bounds.Left - origin.X - size.Width + 205) < 6))
        throw new InvalidOperationException("Bottom-right position failed.");
    timer.Restart();
    var reused = await cache.ReadBitmapAsync(bitmap, origin, "en-US", CancellationToken.None);
    Console.WriteLine($"Static frame {timer.Elapsed.TotalMilliseconds:N2} ms");
    if (!ReferenceEquals(reused, hits))
        throw new InvalidOperationException("Static frame not cached.");
    if (size.Width == 803)
    {
        var plain = await cache.ReadBitmapAsync(bitmap,origin,"en-US",CancellationToken.None,enhanceSmallText:false);
        var enhanced = await cache.ReadBitmapAsync(bitmap,origin,"en-US",CancellationToken.None);
        if (ReferenceEquals(plain,reused) || ReferenceEquals(plain,enhanced))
            throw new InvalidOperationException("The small-text toggle reused another mode's OCR results.");
    }
    using (var g = Graphics.FromImage(bitmap)) g.FillRectangle(Brushes.White, 214, 164, 100, 35);
    var changed = await cache.ReadBitmapAsync(bitmap, origin, "en-US", CancellationToken.None);
    if (ReferenceEquals(changed, hits) || changed.Any(h => h.Text == "Cancel"))
        throw new InvalidOperationException("Stale result on a changed frame.");
    var shifted = await cache.ReadBitmapAsync(bitmap, Point.Empty, "en-US", CancellationToken.None);
    if (shifted.Any(h => h.Bounds.Left < 0) || ReferenceEquals(changed, shifted))
        throw new InvalidOperationException("Stale result on a new selection.");
    try
    {
        await cache.ReadBitmapAsync(bitmap, Point.Empty, "en-US", new CancellationToken(true));
        throw new InvalidOperationException("Cancellation was ignored.");
    }
    catch (OperationCanceledException) { }
}

if (languages.Any(l => l.Tag == "zh-Hans-CN"))
{
    var labels = new[] { "选择文件", "上一步", "第3章", "使用 AI 翻译" };
    using var bitmap = new Bitmap(479, 145, PixelFormat.Format32bppRgb);
    using (var graphics = Graphics.FromImage(bitmap))
    {
        graphics.Clear(Color.White);
        using var font = new Font("Microsoft YaHei UI", 22, FontStyle.Regular, GraphicsUnit.Pixel);
        for (int i = 0; i < labels.Length; i++)
            TextRenderer.DrawText(graphics, labels[i], font, new Point(20 + i % 2 * 255, 20 + i / 2 * 50),
                Color.Black, Color.White, TextFormatFlags.NoPadding);
    }
    for (int angle = 0; angle < 360; angle += 90)
    {
        if (angle > 0) bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone);
        var hits = await ScreenReader.ReadBitmapAsync(bitmap, origin, "zh-Hans-CN", CancellationToken.None);
        Console.WriteLine($"Mixed Chinese {angle}° " + string.Join(" | ", hits.Select(h => h.Text)));
        if (!labels.All(label => hits.Any(h => h.Text == label && h.Rotation == angle)))
            throw new InvalidOperationException("CJK spacing or orientation failed.");
    }
}
await FontTests.Run();
Console.WriteLine("All synthetic screen reader tests passed.");
