using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PingYi;

// One sequential capture session. Keep only tile/label fingerprints and text
// between captures. Crops, hits and rendered captions all use physical pixels.
internal sealed class ScreenCache
{
    private const int Tile = 8;
    private readonly record struct Options(Rectangle Region, string Language, int Orientation,
        bool Enhanced, int Zoom, bool Dynamic);
    private Options previous;
    private ulong[] tiles = Array.Empty<ulong>(), buffer = Array.Empty<ulong>();
    private ulong[] labelHashes = Array.Empty<ulong>();
    private IReadOnlyList<TextBoxHit>? lastHits;
    internal IReadOnlyList<Rectangle> LastRegions { get; private set; } = Array.Empty<Rectangle>();

    public Task<IReadOnlyList<TextBoxHit>> ReadAsync(
        Rectangle region, string languageTag, CancellationToken token, Action? captured = null, int orientation = 0,
        bool enhanceSmallText = true, int smallTextScale = 0, bool dynamicRefresh = true) =>
        Task.Run(async () =>
        {
            using var source = ScreenReader.Capture(region);
            captured?.Invoke();
            return await ReadBitmapAsync(source,region.Location,languageTag,token,orientation,
                enhanceSmallText,smallTextScale,dynamicRefresh).ConfigureAwait(false);
        },token);

    internal async Task<IReadOnlyList<TextBoxHit>> ReadBitmapAsync(
        Bitmap source, Point origin, string languageTag, CancellationToken token, int orientation = 0,
        bool enhanceSmallText = true, int smallTextScale = 0, bool dynamicRefresh = true)
    {
        token.ThrowIfCancellationRequested();
        var view = new Rectangle(origin,source.Size);
        var options = new Options(view,languageTag,orientation,enhanceSmallText,
            enhanceSmallText ? smallTextScale : 0,dynamicRefresh);
        bool comparable = lastHits != null && previous == options;
        int columns = (view.Width+Tile-1)/Tile, rows = (view.Height+Tile-1)/Tile;
        if (buffer.Length != columns*rows) buffer = new ulong[columns*rows];
        Fingerprint(source,buffer,columns,token);
        if (comparable && buffer.AsSpan().SequenceEqual(tiles))
        {
            LastRegions = Array.Empty<Rectangle>();
            return lastHits!;
        }

        var regions = new List<Rectangle> { view };
        var retained = new List<TextBoxHit>();
        var replaced = new List<Rectangle>();
        bool incremental = comparable && dynamicRefresh;
        if (incremental)
        {
            // A dirty tile can include the edge of an unchanged neighbouring
            // word. Verify the actual label pixels before retiring that word.
            var current = LabelHashes(source,origin,lastHits!,token);
            for (int i=0;i<current.Length;i++)
            {
                if (current[i] == labelHashes[i]) retained.Add(lastHits![i]);
                else replaced.Add(lastHits![i].Bounds);
            }
            regions = Plan(view,columns,rows);
        }

        var updated = new List<TextBoxHit>();
        foreach (var region in regions)
        {
            token.ThrowIfCancellationRequested();
            var crop = region;
            crop.Offset(-origin.X,-origin.Y);
            using var part = region == view ? null : source.Clone(crop,PixelFormat.Format32bppRgb);
            var hits = await ScreenReader.ReadBitmapAsync(part ?? source,region.Location,languageTag,token,
                orientation,enhanceSmallText,smallTextScale).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                if (incremental)
                {
                    // Context around a crop may contain partial words from a
                    // stationary line. Only import results from changed pixels
                    // or the old bounds of a shortened/split label.
                    if (!Changed(hit.Bounds,view,columns) && !replaced.Any(hit.Bounds.IntersectsWith)) continue;
                    if (!Accept(hit,retained)) continue;
                }
                updated.Add(hit);
            }
        }
        updated.AddRange(retained);
        var result = updated.OrderBy(h=>h.Bounds.Top).ThenBy(h=>h.Bounds.Left).ToList();
        var hashes = dynamicRefresh ? LabelHashes(source,origin,result,token) : Array.Empty<ulong>();
        token.ThrowIfCancellationRequested();
        // Commit only after every crop succeeded. A retry must compare against
        // the last complete frame if recognition failed or was cancelled.
        previous = options;
        (tiles,buffer) = (buffer,tiles);
        labelHashes = hashes;
        LastRegions = regions;
        if (incremental && result.SequenceEqual(lastHits!)) return lastHits!;
        return lastHits = result;
    }

    private static bool Accept(TextBoxHit hit,List<TextBoxHit> retained)
    {
        // Appending a suffix may leave every pixel inside the old word intact.
        // Accept a longer OCR line only if it contains the preserved text.
        var extended = new List<TextBoxHit>();
        foreach (var old in retained)
        {
            var overlap = Rectangle.Intersect(old.Bounds,hit.Bounds);
            if (overlap.Width <= 0 || overlap.Height <= 0 ||
                overlap.Width*overlap.Height < .35*Math.Min(Area(old.Bounds),Area(hit.Bounds))) continue;
            if (old.Rotation != hit.Rotation || hit.Text.Length <= old.Text.Length ||
                !hit.Text.Contains(old.Text,StringComparison.OrdinalIgnoreCase)) return false;
            extended.Add(old);
        }
        foreach (var old in extended) retained.Remove(old);
        return true;
    }

    private static long Area(Rectangle r) => (long)r.Width*r.Height;

    private bool Changed(Rectangle rect, Rectangle view, int columns)
    {
        var local = Rectangle.Intersect(rect,view);
        if (local.Width <= 0 || local.Height <= 0) return false;
        local.Offset(-view.X,-view.Y);
        for (int row=local.Top/Tile;row*Tile<local.Bottom;row++)
        for (int col=local.Left/Tile;col*Tile<local.Right;col++)
        {
            int index = row*columns+col;
            if (tiles[index] != buffer[index]) return true;
        }
        return false;
    }

    private List<Rectangle> Plan(Rectangle view,int columns,int rows)
    {
        // Group horizontal runs first. Merge padded crops before OCR so that
        // adjacent glyphs share one pass and no text is read twice at seams.
        var regions = new List<Rectangle>();
        var full = new List<Rectangle> { view };
        void Include(Rectangle bounds)
        {
            bounds.Inflate(32,20);
            bounds.Intersect(view);
            for (int i=regions.Count-1;i>=0;i--)
            {
                if (!regions[i].IntersectsWith(bounds)) continue;
                bounds = Rectangle.Union(bounds,regions[i]);
                regions.RemoveAt(i);
                i = regions.Count; // The union can reach an earlier neighbour.
            }
            regions.Add(bounds);
        }
        for (int y=0;y<rows;y++)
        {
            int start = y*columns;
            for (int x=0;x<columns;)
            {
                if (tiles[start+x] == buffer[start+x]) { x++; continue; }
                int left = x++;
                while (x<columns && tiles[start+x]!=buffer[start+x]) x++;
                Include(new Rectangle(view.X+left*Tile,view.Y+y*Tile,(x-left)*Tile,Tile));
                if (regions.Count > 32) return full;
            }
        }
        // A small edit to a long sentence needs the entire original label,
        // including vertical text. Allow for a new word just beyond either end.
        foreach (var old in lastHits!)
        {
            var near = old.Bounds;
            int gap = Math.Clamp(old.Vertical ? near.Width : near.Height,12,40);
            near.Inflate(old.Vertical ? 2 : gap,old.Vertical ? gap : 2);
            if (Changed(near,view,columns)) Include(old.Bounds);
        }
        // Too many calls or a near-full crop is slower than one complete pass.
        // Stable labels are protected during the merge even on this path.
        return regions.Count > 10 || regions.Sum(Area) >= Area(view)*.65 ? full : regions;
    }

    private const ulong Seed = 14695981039346656037;
    private static ulong Mix(ulong hash,int rgb) => unchecked((hash ^ (uint)(rgb & 0xFFFFFF))*1099511628211UL);

    private static void Fingerprint(Bitmap source, ulong[] output, int columns, CancellationToken token)
    {
        var row = new int[source.Width];
        var data = source.LockBits(new Rectangle(Point.Empty,source.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            // Read every RGB pixel, including trailing partial tiles. GDI's
            // unused fourth byte can vary without a visible change.
            for (int y=0;y<data.Height;y++)
            {
                if ((y & 63)==0) token.ThrowIfCancellationRequested();
                Marshal.Copy(data.Scan0+y*data.Stride,row,0,row.Length);
                int index = y/Tile*columns;
                for (int x=0;x<row.Length;index++)
                {
                    ulong h = y%Tile == 0 ? Seed : output[index];
                    int end = Math.Min(x+Tile,row.Length);
                    while (x<end) h = Mix(h,row[x++]);
                    output[index] = h;
                }
            }
        }
        finally { source.UnlockBits(data); }
    }

    private static ulong[] LabelHashes(Bitmap source, Point origin, IReadOnlyList<TextBoxHit> labels, CancellationToken token)
    {
        if (labels.Count==0) return Array.Empty<ulong>();
        var result = new ulong[labels.Count];
        var row = new int[source.Width];
        var data = source.LockBits(new Rectangle(Point.Empty,source.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            for (int i=0;i<labels.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var r = labels[i].Bounds;
                r.Offset(-origin.X,-origin.Y);
                r.Intersect(new Rectangle(Point.Empty,source.Size));
                ulong h = Seed;
                for (int y=r.Top;y<r.Bottom;y++)
                {
                    Marshal.Copy(data.Scan0+y*data.Stride+4*r.Left,row,0,r.Width);
                    for (int x=0;x<r.Width;x++) h = Mix(h,row[x]);
                }
                result[i] = h;
            }
        }
        finally { source.UnlockBits(data); }
        return result;
    }
}
