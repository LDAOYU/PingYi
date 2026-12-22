using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PingYi;

// Exercise the portable recognizers even on machines with Windows OCR packs.
// Render each menu label independently to prevent neighbouring script hints.
internal static class ManualSources
{
    private sealed record Sample(string Tag,string Model,string Text,string Face="Segoe UI");

    private static readonly Sample[] Labels =
    {
        new("zh-Hans-CN","ch","打开文件","Microsoft YaHei UI"),
        new("zh-Hant-TW","ch","開啟檔案","Microsoft JhengHei UI"),
        new("en-US","ch","Open File"),
        new("ja-JP","ch","設定","Yu Gothic UI"),
        new("ko-KR","ko","파일 열기","Malgun Gothic"),
        new("fr","latin","Paramètres"),
        new("de","latin","Öffnen"),
        new("es","latin","Configuración"),
        new("pt","latin","Opções"),
        new("it","latin","Impostazioni"),
        new("vi","vi","Cài đặt"),
        new("id","latin","Buka berkas"),
        new("ms","latin","Buka fail"),
        new("nl","latin","Instellingen"),
        new("pl","latin","Ustawienia"),
        new("tr","latin","Dosya aç","Arial"),
        new("sv","latin","Öppna fil"),
        new("cs","latin","Nastavení"),
        new("ru","eslav","Открыть файл"),
        new("uk","eslav","Налаштування"),
        new("th","th","การตั้งค่า","Leelawadee UI"),
        new("hi","devanagari","फ़ाइल खोलें","Nirmala UI"),
        new("ar","arabic","فتح الملف","Tahoma"),
        new("he","he","פתיחת קובץ","Arial")
    };

    internal static void Verify(Point origin)
    {
        if (AutoOcr.ArabicOrder("Report 42 فلم")!="ملف 42 Report")
            throw new InvalidOperationException("Arabic text ordering corrupted the number or Latin word.");
        var failures=new List<string>();
        foreach (var label in Labels)
        {
            using var image=new Bitmap(384,96,PixelFormat.Format32bppRgb);
            using (var g=Graphics.FromImage(image))
            using (var font=new Font(label.Face,32,FontStyle.Regular,GraphicsUnit.Pixel))
            {
                g.Clear(Color.White);
                var flags=TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
                if (label.Tag is "ar" or "he") flags|=TextFormatFlags.RightToLeft;
                TextRenderer.DrawText(g,label.Text,font,new Rectangle(Point.Empty,image.Size),
                    Color.FromArgb(20,43,61),Color.White,flags);
            }
            var model=AutoOcr.ModelFor(label.Tag);
            if (model!=label.Model)
                throw new InvalidOperationException($"{label.Tag} expected {label.Model} recognizer, got {model}.");
            IReadOnlyList<TextBoxHit> hits;
            try { hits=AutoOcr.Read(image,origin,CancellationToken.None,0,true,0,model); }
            catch (InvalidOperationException e)
            {
                failures.Add($"{label.Tag} OCR failed: {e.GetBaseException().Message}");
                continue;
            }
            var view=new Rectangle(origin,image.Size);
            var result=string.Join(" | ",hits.Select(h=>$"{h.Text} at {h.Bounds}"));
            Console.WriteLine($"Manual {label.Tag} ({label.Model}) {result}");
            // Logical Unicode order matters for RTL labels. Accept equivalent
            // representations of combining marks, but keep accents and spaces.
            if (hits.Count!=1 || hits[0].Text.Normalize()!=label.Text.Normalize() ||
                hits[0].Rotation!=0 || !view.Contains(hits[0].Bounds) ||
                Math.Abs(hits[0].Bounds.Left+hits[0].Bounds.Width/2-origin.X-image.Width/2)>8 ||
                Math.Abs(hits[0].Bounds.Top+hits[0].Bounds.Height/2-origin.Y-image.Height/2)>8)
                failures.Add($"{label.Tag} expected {label.Text} centred in {view}, got {result}");
        }
        if (failures.Count!=0) throw new InvalidOperationException(string.Join(Environment.NewLine,failures));
        Console.WriteLine($"PASS {Labels.Length} fixed source language samples with portable OCR");
    }
}
