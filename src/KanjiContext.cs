using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PingYi;

// Context is confined to the current OCR result (including unchanged regions).
// Only direct script evidence can be a neighbour. Never propagate a guess to
// other labels, to the next frame, or to a different occurrence of the word.
internal static class KanjiContext
{
    private const string ChineseForms =
        "这们为从时说请让选项网页设键开关显备档录图输读发帮组统进应变换试标记语简样复览载动转连软务栏删确认闭继续过还处弹视级单码错误径" +
        "个欢戏爱购买击种权结启轮态话对块边择约导终头线编译联钮节缩库传较镜验运汉浏";

    private static readonly string[] ChinesePhrases = {
        "中文","你好","您好","中国","中國","已经","已經","文件","本地","打开","打開","取消操作",
        "设置","帮助","幫助","退出","返回","用户","用戶","正在","是否","提示","点击","點擊",
        "失败","請","檔案","儲存","選項","網路","軟體","視窗","按鈕","關閉","畫面",
        "歡迎","軟件","這是","電腦","資訊","遊戲","訊息","說明","登錄","使用者"
    };

    private static bool Candidate(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsPunctuation(rune)) continue;
            if (!MixedText.IsHan(rune.Value) || (rune.IsBmp && ChineseForms.Contains((char)rune.Value))) return false;
        }
        return !ChinesePhrases.Any(p=>text.Contains(p,StringComparison.Ordinal));
    }

    private static bool KanaEvidence(string text)
    {
        int kana=0, han=0;
        foreach (var rune in text.EnumerateRunes())
            if (MixedText.IsKana(rune.Value)) kana++;
            else if (MixedText.IsHan(rune.Value)) han++;
        return kana>=2 || (kana==1 && han>0); // 戻る, but not a stray katakana glyph
    }

    internal static void Resolve(List<(TextBoxHit Box,SourceLine Key)> lines)
    {
        var anchors = new List<(TextBoxHit Box,bool Japanese)>();
        var candidates = new List<int>();
        for (int i=0;i<lines.Count;i++)
        {
            var (box,line)=lines[i];
            if (line.Language=="zh-Hans-CN" && Candidate(line.Text)) candidates.Add(i);
            else if (line.Language=="ja-JP")
            {
                if (KanaEvidence(line.Text)) anchors.Add((box,true));
            }
            else if (line.Language.Length>0) anchors.Add((box,false));
        }
        if (!anchors.Any(a=>a.Japanese)) return;
        foreach (int i in candidates)
        {
            var (box,line)=lines[i];
            double first=double.PositiveInfinity, second=first, other=first;
            foreach (var (nearby,japanese) in anchors)
            {
                double distance=Distance(box,nearby);
                if (!japanese) other=Math.Min(other,distance);
                else if (distance<first) { second=first; first=distance; }
                else if (distance<second) second=distance;
            }

            // Shared labels such as 保存 need two close kana labels. A single
            // aligned neighbour suffices only for familiar Japanese menu terms.
            bool menu=line.Text is "設定" or "検索" or "編集" or "読込" or "読込中" or "終了" or
                "選択" or "削除" or "新規作成" or "詳細設定" or "環境設定" or "変更" or "再試行";
            if ((second<=5 && second+0.5<other) || (menu && first<=2.5 && first+1<other))
                lines[i]=(box,line with {Language="ja-JP"});
        }
    }

    // Compare edges in units of text height. Prefer aligned rows/columns
    // over diagonals. Transpose the axes for rotated sidebars.
    private static double Distance(TextBoxHit a,TextBoxHit b)
    {
        if (a.Rotation!=b.Rotation) return double.PositiveInfinity;
        var x=a.Bounds;
        var y=b.Bounds;
        bool vertical=a.Rotation is 90 or 270;
        int h1=vertical ? x.Width : x.Height, h2=vertical ? y.Width : y.Height;
        int em=Math.Min(h1,h2);
        if (em<=0 || Math.Max(h1,h2)>em*2.5) return double.PositiveInfinity;
        int dx=Math.Max(x.Left-y.Right,y.Left-x.Right);
        int dy=Math.Max(x.Top-y.Bottom,y.Top-x.Bottom);
        if (dx>0 && dy>0) return double.PositiveInfinity;
        int gap=Math.Max(dx,dy);
        if (gap<0) return double.PositiveInfinity;
        return (double)gap/em;
    }
}
