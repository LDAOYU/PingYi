using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace PingYi;

// Entirely synthetic. Only one Korean status or four Japanese kana labels
// change between frames. The latter deliberately leaves both 保存 labels intact.
internal sealed class Fixture : IDisposable
{
    internal readonly Bitmap Image = new(888,348,PixelFormat.Format32bppRgb);
    internal readonly List<(string Text,Rectangle Bounds)> Labels = new();

    internal Fixture(bool changed = false,int em = 24,bool kanji = false)
    {
        using var g = Graphics.FromImage(Image);
        g.Clear(Color.FromArgb(241,245,247));
        var ink = Color.FromArgb(20,43,61);
        var teal = Color.FromArgb(6,108,100);
        var pale = Color.FromArgb(225,243,240);
        Font Face(string name) => new(name,em,FontStyle.Regular,GraphicsUnit.Pixel);
        using var en = Face("Segoe UI");
        using var ja = Face("Yu Gothic UI");
        using var ko = Face("Malgun Gothic");
        using var zh = Face("Microsoft YaHei UI");
        void Panel(Color color,Rectangle box)
        {
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush,box);
        }
        void Label(string text,Font face,int x,int y,Color foreground, Color background)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            var size = TextRenderer.MeasureText(g,text,face,Size.Empty,flags);
            var rect = new Rectangle(x-size.Width/2,y-size.Height/2,size.Width,size.Height);
            TextRenderer.DrawText(g,text,face,rect,foreground,background,flags);
            Labels.Add((text,rect));
        }
        if (kanji)
        {
            (string Left,string? Replacement,string Right)[] rows =
            {
                ("プロジェクト","项目文件","项目管理"),
                ("設定",null,"系统设置"),
                ("ファイルを開く","打开文件","打开文档"),
                ("保存",null,"保存"),
                ("バックアップ","备份文件","自动备份"),
                ("キャンセル","取消更改","取消操作")
            };
            for (int i=0;i<rows.Length;i++)
            {
                int y=34+i*56;
                var fg=i is 0 or 3 ? Color.White : ink;
                var bg=i switch { 0=>ink, 3=>teal, 5=>pale, _=>Color.White };
                Panel(bg,new Rectangle(18,y-28,408,56));
                Panel(bg,new Rectangle(462,y-28,408,56));
                var (left,replacement,right)=rows[i];
                if (changed && replacement!=null) Label(replacement,zh,222,y,fg,bg);
                else Label(left,ja,222,y,fg,bg);
                Label(right,zh,666,y,fg,bg);
            }
            return;
        }
        Panel(ink,new Rectangle(0,0,888,72));
        Label("Cloud Sync",en,132,36,Color.White,ink);
        Label("ファイルを開く",ja,360,36,Color.White,ink);
        Label("설정",ko,564,36,Color.White,ink);
        Label("本地文件",zh,755,36,Color.White,ink);
        Panel(Color.White,new Rectangle(24,96,840,148));
        Label("Cloud Sync",en,132,136,ink,Color.White);
        Label("ファイルを開く",ja,360,136,ink,Color.White);
        Label("파일 열기",ko,564,136,ink,Color.White);
        Label("已经是中文",zh,755,136,ink,Color.White);
        Label("Automatic backup",en,170,203,ink,Color.White);
        Label("バックアップ",ja,451,203,ink,Color.White);
        Label(changed ? "저장 완료" : "저장 중입니다",ko,731,203,ink,Color.White);
        foreach (var (x,label,face) in new[] { (132,"OK",en), (340,"キャンセル",ja),
            (548,"저장",ko), (756,"取消",zh) })
        {
            var bg = x==132 ? teal : pale;
            Panel(bg,new Rectangle(x-100,268,200,56));
            Label(label,face,x,296,x==132 ? Color.White : ink,bg);
        }
    }
    internal void RotateClockwise()
    {
        int height=Image.Height;
        Image.RotateFlip(RotateFlipType.Rotate90FlipNone);
        for (int i=0; i<Labels.Count; i++)
        {
            var (text,rect)=Labels[i];
            Labels[i]=(text,new Rectangle(height-rect.Bottom,rect.Left,rect.Height,rect.Width));
        }
    }
    internal void Save(string name)
    {
        string output=Path.GetFullPath("build");
        Directory.CreateDirectory(output);
        Image.Save(Path.Combine(output,name+".png"),ImageFormat.Png);
    }
    public void Dispose() => Image.Dispose();
}
