using System;
using System.Text;

namespace PingYi;

// Carry the resolved source through de-duplication, in-flight requests and
// storage. Identical text in different panels may have different languages.
internal readonly record struct SourceLine(string Text, string Language)
{
    internal bool JapaneseKanji => Language=="ja-JP" && MixedText.Source(Text)=="zh-Hans-CN";
}

// First pass based on script. KanjiContext can refine the Han fallback
// locally once the other labels in the same frame are known.
internal static class MixedText
{
    internal const string Auto = "auto";

    internal static bool IsHan(int c) =>
        c is >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF;

    internal static bool IsKana(int c) =>
        c is >= 0x3041 and <= 0x3096 or >= 0x30A1 and <= 0x30FA or >= 0xFF66 and <= 0xFF9D;

    internal static string Source(string text)
    {
        bool kana=false, han=false, latin=false;
        foreach (var rune in text.EnumerateRunes())
        {
            int c=rune.Value;
            if (!Rune.IsLetter(rune)) continue;
            if (c is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F)
                return "ko-KR";
            if (IsKana(c))
                kana = true;
            else if (IsHan(c))
                han = true;
            else if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 0xFF21 and <= 0xFF5A)
                latin = true;
        }
        return kana ? "ja-JP" : han ? "zh-Hans-CN" : latin ? "en-US" : "";
    }

    internal static bool Skip(string source, string target, bool online) =>
        source.Length == 0 || (!online && source!="en-US") || source switch
        {
            "zh-Hans-CN" => target is "zh-Hans" or "zh-Hant",
            "en-US" => target=="en",
            "ja-JP" => target=="ja",
            "ko-KR" => target=="ko",
            _ => false
        };
}
