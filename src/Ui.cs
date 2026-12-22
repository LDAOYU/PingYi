using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PingYi;

// UI text is embedded, never submitted to a translation engine. Use native
// names in the picker so that users can always find their way back.
internal static class Ui
{
    // The order is also the column order in Locales/*.tsv.
    internal static readonly (string Tag,string Name)[] Languages =
    {
        ("zh-Hans","简体中文"), ("en","English"), ("ja","日本語"),
        ("ko","한국어"), ("zh-Hant","繁體中文")
    };

    private static readonly Dictionary<string,string[]> Catalog = Load();
    private static volatile int column;
    internal static string Current => Languages[column].Tag;
    internal static IEnumerable<string> Keys => Catalog.Keys;

    private static Dictionary<string,string[]> Load()
    {
        var result = new Dictionary<string,string[]>(StringComparer.Ordinal);
        var assembly = typeof(Ui).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n=>n.StartsWith("PingYi.Locales.",StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var row = line.Split('\t').Select(s=>s.Replace("\\n","\n").Replace("\\t","\t")).ToArray();
                if (row.Length != Languages.Length || row.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidDataException($"Invalid locale row in {name}: {row[0]}");
                result.Add(row[0],row);
            }
        }
        return result;
    }

    private static int Index(string? tag) =>
        Math.Max(0,Array.FindIndex(Languages,l=>l.Tag.Equals(tag,StringComparison.OrdinalIgnoreCase)));
    internal static string Normalize(string? tag) => Languages[Index(tag)].Tag;
    internal static void Select(string tag) => column=Index(tag);
    internal static string T(string key) => Catalog.TryGetValue(key,out var row) ? row[column] : key;
    internal static string F(string key,params object?[] args) =>
        string.Format(CultureInfo.GetCultureInfo(Current),T(key),args);
}
