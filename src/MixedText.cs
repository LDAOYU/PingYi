using System;
using System.Text;

namespace PingYi;

// Only the built-in mixed recognizer uses these rules. Never try to tell
// Japanese kanji from Chinese by asking a translation service: a Han-only
// label is kept untouched when translating to Chinese.
internal static class MixedText
{
    internal const string Auto = "auto";

    internal static string Source(string text)
    {
        bool kana=false, han=false, latin=false;
        foreach (var rune in text.EnumerateRunes())
        {
            int c=rune.Value;
            if (!Rune.IsLetter(rune)) continue;
            if (c is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F)
                return "ko-KR";
            if (c is >= 0x3041 and <= 0x3096 or >= 0x30A1 and <= 0x30FA or >= 0xFF66 and <= 0xFF9D)
                kana = true;
            else if (c is >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF)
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
