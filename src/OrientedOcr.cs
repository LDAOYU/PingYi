using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PingYi;

// OCR only sees upright pixels. Carry the original direction and the measured
// cross-axis of the glyphs back into virtual-desktop coordinates before merging.
internal static partial class OrientedOcr
{
    private static readonly int[] Directions = {0, 90, 270, 180};

    internal static async Task<IReadOnlyList<TextBoxHit>> ReadAsync(Bitmap source, Point origin,
        string language, CancellationToken token, int orientation)
    {
        if (orientation is >= 1 and <= 4)
            return await Pass(source, origin, language, token, Directions[orientation-1],false).ConfigureAwait(false);

        var candidates = new List<(TextBoxHit Hit, double Score)>();
        bool native = false;
        bool english = string.IsNullOrWhiteSpace(language) || language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        // Keep a single rotated frame in memory, including on 4K displays.
        foreach (var degrees in Directions)
        {
            var hits = await Pass(source, origin, language, token, degrees,native).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                var score = Score(hit, english);
                if (degrees == 0 || score >= 3) candidates.Add((hit, score));
            }
            if (degrees == 0)
            {
                // Small Windows controls need enlargement. At larger sizes, the
                // native raster retains more detail and avoids a 4x pixel cost.
                var sizes = candidates.Where(c => c.Hit.FontPixels > 0 && c.Score >= 5)
                    .Select(c => c.Hit.FontPixels).Order().ToArray();
                native = source.Width*source.Height > 2000000 || (sizes.Length != 0 && sizes[sizes.Length/3] >= 14);
            }
        }
        token.ThrowIfCancellationRequested();
        var keep = new List<TextBoxHit>();
        foreach (var item in candidates.OrderByDescending(c => c.Score))
        {
            if (!keep.Any(h => h.Rotation != item.Hit.Rotation && SameLabel(h.Bounds,item.Hit.Bounds)))
                keep.Add(item.Hit);
        }
        return keep.OrderBy(h => h.Bounds.Top).ThenBy(h => h.Bounds.Left).ToList();
    }

    private static async Task<IReadOnlyList<TextBoxHit>> Pass(Bitmap source, Point origin,
        string language, CancellationToken token, int degrees, bool native)
    {
        token.ThrowIfCancellationRequested();
        if (degrees == 0)
            return await ScreenReader.ReadUprightAsync(source,origin,language,token).ConfigureAwait(false);
        var size = source.Size;
        using var copy = source.Clone(new Rectangle(Point.Empty,size),PixelFormat.Format32bppRgb);
        copy.RotateFlip(degrees switch
        {
            90 => RotateFlipType.Rotate270FlipNone,
            270 => RotateFlipType.Rotate90FlipNone,
            _ => RotateFlipType.Rotate180FlipNone
        });
        var read = await ScreenReader.ReadUprightAsync(copy,Point.Empty,language,token,native,!native).ConfigureAwait(false);
        return read.Select(h => Restore(h,origin,size,degrees)).ToArray();
    }

    private static TextBoxHit Restore(TextBoxHit h, Point origin, Size size, int degrees)
    {
        var r = h.Bounds;
        if (degrees == 0)
        {
            r.Offset(origin);
            return h with { Bounds = r, InkCenterY = h.InkCenterY+origin.Y };
        }
        var b = degrees switch
        {
            90 => new Rectangle(size.Width-r.Bottom,r.Left,r.Height,r.Width),
            270 => new Rectangle(r.Top,size.Height-r.Right,r.Height,r.Width),
            _ => new Rectangle(size.Width-r.Right,size.Height-r.Bottom,r.Width,r.Height)
        };
        b.Offset(origin);
        return h with
        {
            Rotation=degrees, Bounds=b,
            InkCenterY=degrees==180 ? origin.Y+size.Height-h.InkCenterY : null,
            InkCenterX=degrees==180 ? null : origin.X+(degrees==90 ? size.Width-h.InkCenterY : h.InkCenterY)
        };
    }

    private static bool SameLabel(Rectangle a, Rectangle b)
    {
        var r = Rectangle.Intersect(a,b);
        return r.Width > 0 && r.Height > 0 &&
            r.Width*r.Height >= .38 * Math.Min(a.Width*a.Height,b.Width*b.Height);
    }

    // Windows OCR exposes no word confidence. Prefer a recognized UI term
    // over the near-random letters produced by reading it upside down.
    private static readonly Regex Words = new("[a-zA-Z]+",RegexOptions.Compiled);
    private static readonly Lazy<HashSet<string>> Vocabulary = new(LoadVocabulary);
    internal static bool IsKnownWord(string word) => Vocabulary.Value.Contains(word);
    private static HashSet<string> LoadVocabulary()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var data = typeof(OrientedOcr).Assembly.GetManifestResourceStream("PingYi.glossary.tsv");
        if (data != null)
        {
            using var reader = new StreamReader(data);
            while (reader.ReadLine() is { } line)
            {
                var pair = line.Split('\t');
                foreach (Match m in Words.Matches(pair[0]))
                    if (m.Length >= 2) result.Add(m.Value);
                if (pair.Length == 2 && pair[1].Length >= 2 && pair[1].Any(IsHan)) result.Add(pair[1]);
            }
        }
        // The optional bundled model contains a vocabulary of common whole
        // words. Only use entries marked as word starts, never partial suffixes.
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory,"offline","runtime","model","shared_vocabulary.json");
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                foreach (var entry in JsonSerializer.Deserialize<string[]>(stream) ?? Array.Empty<string>())
                    if (entry is { Length: >= 5 } && entry[0]=='\u2581' && entry.Skip(1).All(char.IsAsciiLetter))
                        result.Add(entry[1..]);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return result;
    }

    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    private static double Score(TextBoxHit h, bool english)
    {
        string s = h.Text;
        int letters = s.Count(char.IsLetter);
        double prior = h.Rotation==0 ? 1.4 : 0;
        if (!english)
        {
            // Upside-down Han can look like unrelated but valid characters.
            // The glossary is only a confidence signal, never a substitution.
            int han = s.Count(IsHan);
            if (han > 0)
            {
                prior += .5 * Math.Min(4,han);
                if (IsKnownWord(s)) prior += 4;
                letters += s.Count(char.IsDigit);
            }
            return prior + 2 + Math.Min(4,letters) + 2d*letters/s.Length;
        }
        var words = Words.Matches(s);
        int known=0, latin=0, plausible=0;
        foreach (Match match in words)
        {
            var word = match.Value;
            latin += word.Length;
            if (IsKnownWord(word)) known += word.Length;
            bool normalCase = word.All(char.IsAsciiLetterUpper) || word.Skip(1).All(char.IsAsciiLetterLower);
            if (normalCase && word.Any(c => "AEIOUYaeiouy".Contains(c))) plausible += word.Length;
        }
        if (latin < 2 || latin * 3 < s.Length) return prior-5;
        int length = h.Vertical ? h.Bounds.Height : h.Bounds.Width;
        int thickness = h.Vertical ? h.Bounds.Width : h.Bounds.Height;
        double aspect = length/(double)(thickness * latin);
        double shape = aspect is >= .25 and <= 1.45 ? 1 : -2;
        return prior + shape + Math.Min(latin,36)*.23 + 9d*known/latin + 2d*plausible/latin
            - Math.Max(0,s.Length-latin-words.Count)*.7;
    }
}
