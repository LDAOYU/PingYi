using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PingYi;

// Synthetic, off-screen frames only. Odd dimensions exercise partial edge tiles.
var size = new Size(1277,733);
var origin = new Point(-1567,-381);
var cache = new ScreenCache();
using var font = new Font("Segoe UI",24,FontStyle.Regular,GraphicsUnit.Pixel);
const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
var corner = new Point(3,1);
var center = new Point(565,340);
var line = new Point(77,191);
var adjacent = new Point(77,222);
var bottom = new Point(size.Width-146,size.Height-37);

Bitmap Frame(string? top="Settings",string? lower="Cancel",string row="Open File",bool dark=false)
{
    var image = new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
    using var g = Graphics.FromImage(image);
    var bg = dark ? Color.FromArgb(22,35,54) : Color.White;
    var fg = dark ? Color.White : Color.Black;
    g.Clear(bg);
    void Draw(string? text,Point p)
    {
        if (text!=null) TextRenderer.DrawText(g,text,font,p,fg,bg,flags);
    }
    Draw(top,corner);
    Draw(row,line);
    Draw("General Settings",adjacent);
    Draw("Preferences",center);
    Draw(lower,bottom);
    return image;
}

void Check(bool ok,string reason)
{
    if (!ok) throw new InvalidOperationException(reason+" Regions: "+string.Join(", ",cache.LastRegions));
}

Point Physical(Point p) => new(origin.X+p.X,origin.Y+p.Y);

TextBoxHit Find(IReadOnlyList<TextBoxHit> hits,string text,Point point)
{
    var expected = Physical(point);
    var matches = hits.Where(h=>string.Equals(h.Text,text,StringComparison.OrdinalIgnoreCase)).ToArray();
    Check(matches.Length==1,"Expected one "+text+", got "+string.Join(" | ",hits.Select(h=>h.Text)));
    var hit = matches[0];
    Check(Math.Abs(hit.Bounds.Left-expected.X)<6 && Math.Abs(hit.Bounds.Top-expected.Y)<12 && hit.Rotation==0,
        $"Incorrect placement of {text} at {hit.Bounds}, expected near {expected}.");
    return hit;
}

async Task<IReadOnlyList<TextBoxHit>> Read(Bitmap image,string name,Refresh expected,int orientation=0,
    bool enhance=true,int scale=0,bool dynamicRefresh=true)
{
    var hits = await cache.ReadBitmapAsync(image,origin,"en-US",CancellationToken.None,
        orientation,enhance,scale,dynamicRefresh);
    var regions = cache.LastRegions;
    var view = new Rectangle(origin,image.Size);
    int area = regions.Sum(r=>r.Width*r.Height);
    Check(regions.All(r=>r.Width>0 && r.Height>0 && view.Contains(r)) && hits.All(h=>view.Contains(h.Bounds)),
        name+" escaped the selected screen region.");
    Check(expected switch
    {
        Refresh.None => regions.Count==0,
        Refresh.Full => regions.Count==1 && regions[0]==view,
        _ => area>0 && area<view.Width*view.Height && !regions.Any(r=>r.Contains(Physical(center)))
    },name+" expected "+expected);
    Console.WriteLine($"{name}: {regions.Count} OCR region(s), {100d*area/(view.Width*view.Height):F1}% of frame.");
    return hits;
}

using var first = Frame();
var original = await Read(first,"First frame",Refresh.Full);
var anchor = Find(original,"Preferences",center);
var originalCorner = Find(original,"Settings",corner);
var originalBottom = Find(original,"Cancel",bottom);
Find(original,"Open File",line);
using var copy = Frame();
Check(ReferenceEquals(original,await Read(copy,"Identical new bitmap",Refresh.None)),"Static hits were recreated.");

// Only the suffix changes. A partial read must retain enough context for the full label.
using var next = Frame(row:"Open Files");
var changed = await Read(next,"Changed suffix",Refresh.Partial);
var files = Find(changed,"Open Files",line);
Check(cache.LastRegions.Any(r=>r.IntersectsWith(files.Bounds)) && !changed.Any(h=>h.Text=="Open File"),
    "The replacement left a stale label.");
Check(ReferenceEquals(anchor,Find(changed,"Preferences",center)) &&
    ReferenceEquals(originalBottom,Find(changed,"Cancel",bottom)),"Unchanged distant labels were lost.");
Check(ReferenceEquals(changed,await Read(next,"Static after edit",Refresh.None)),"Edited frame was not cached.");

using var erased = Frame(top:null,row:"Open Files");
var removed = await Read(erased,"Erase top-left label",Refresh.Partial);
Check(cache.LastRegions.Any(r=>r.IntersectsWith(originalCorner.Bounds)) &&
    !removed.Any(h=>h.Bounds.IntersectsWith(originalCorner.Bounds)),"Deleted text survived a blank crop.");
Check(ReferenceEquals(anchor,Find(removed,"Preferences",center)),"Removing a label changed unrelated results.");

using var both = Frame("Graphics","Continue","Open Files");
var edges = await Read(both,"Two distant edge edits",Refresh.Partial);
var left = Find(edges,"Graphics",corner);
var right = Find(edges,"Continue",bottom);
Check(cache.LastRegions.Count>=2 && cache.LastRegions.Any(r=>r.IntersectsWith(left.Bounds)) &&
    cache.LastRegions.Any(r=>r.IntersectsWith(right.Bounds)),"A simultaneous edit was missed.");
Check(ReferenceEquals(anchor,Find(edges,"Preferences",center)) && !edges.Any(h=>h.Text=="Cancel"),
    "Multiple edits replaced the center or kept old text.");

// A stable adjacent line overlaps the padded crop. Avoid importing a partial
// copy of that label or keeping an obsolete suffix from the longer sentence.
var stable = Find(edges,"General Settings",adjacent);
const string longText = "Please select a file to continue";
const string shortText = "Please select a file";
using var longFrame = Frame("Graphics","Continue",longText);
var extended = await Read(longFrame,"Long replacement",Refresh.Partial);
var sentence = Find(extended,longText,line);
using var shortFrame = Frame("Graphics","Continue",shortText);
var shortened = await Read(shortFrame,"Shorten sentence",Refresh.Partial);
Find(shortened,shortText,line);
Check(cache.LastRegions.Any(r=>r.Contains(sentence.Bounds)) &&
    shortened.Count(h=>h.Bounds.IntersectsWith(sentence.Bounds))==1 &&
    ReferenceEquals(stable,Find(shortened,"General Settings",adjacent)) &&
    shortened.Count(h=>h.Bounds.IntersectsWith(stable.Bounds))==1,
    "Shortened sentence was stale or its neighbour was duplicated.");
shortFrame.SetPixel(size.Width-1,size.Height-1,Color.Black);
var pixel = await Read(shortFrame,"Last physical pixel",Refresh.Partial);
Check(cache.LastRegions.Any(r=>r.Contains(origin.X+size.Width-1,origin.Y+size.Height-1)) &&
    ReferenceEquals(anchor,Find(pixel,"Preferences",center)),"Last partial tile was skipped.");

using var inverted = Frame("Graphics","Continue","Open Files",dark:true);
var full = await Read(inverted,"Entire background changed",Refresh.Full);
Check(!ReferenceEquals(anchor,Find(full,"Preferences",center)),"Old foreground was reused after inversion.");
await Read(inverted,"Change orientation",Refresh.Full,orientation:1);
await Read(inverted,"Change OCR zoom",Refresh.Full,orientation:1,scale:4);
await Read(inverted,"Disable enhancement",Refresh.Full,orientation:1,enhance:false);
origin = new Point(-235,-945);
var moved = await Read(inverted,"Move selection",Refresh.Full,orientation:1,enhance:false);
Find(moved,"Preferences",center);
using var plain = Frame("Graphics","Save","Open Files",dark:true);
await Read(inverted,"Disable dynamic refresh",Refresh.Full,orientation:1,enhance:false,dynamicRefresh:false);
var manual = await Read(plain,"Single edit without dynamic refresh",Refresh.Full,orientation:1,enhance:false,dynamicRefresh:false);
Find(manual,"Save",bottom);

// A rotated sidebar also needs to keep its original physical center when the
// OCR crop is offset. Exercise all quarter turns with enhancement enabled.
foreach (var (rotation,turn) in new[] { (90,RotateFlipType.Rotate90FlipNone),
    (180,RotateFlipType.Rotate180FlipNone),(270,RotateFlipType.Rotate270FlipNone) })
{
    using var before=Frame(row:"Open File");
    using var after=Frame(row:"Open Files");
    before.RotateFlip(turn);
    after.RotateFlip(turn);
    var start=await cache.ReadBitmapAsync(before,origin,"en-US",CancellationToken.None,smallTextScale:8);
    var fixedLabel=start.Single(h=>h.Text=="Preferences");
    var result=await cache.ReadBitmapAsync(after,origin,"en-US",CancellationToken.None,smallTextScale:8);
    var label=result.Single(h=>h.Text=="Open Files");
    var expectedX=rotation==90?size.Height-line.Y-14:rotation==180?size.Width-line.X-56:line.Y+14;
    var expectedY=rotation==90?line.X+56:rotation==180?size.Height-line.Y-14:size.Width-line.X-56;
    Check(label.Rotation==rotation && label.Bounds.Contains(origin.X+expectedX,origin.Y+expectedY) &&
        cache.LastRegions.Count==1 && !cache.LastRegions[0].IntersectsWith(fixedLabel.Bounds) &&
        result.Any(h=>ReferenceEquals(fixedLabel,h)) && !result.Any(h=>h.Text=="Open File"),
        "Rotated suffix update shifted, duplicated, or replaced a stationary label.");
    Console.WriteLine($"Dynamic rotated {rotation} degrees at 8x passed.");
}
Console.WriteLine("Dynamic OCR regression passed.");

enum Refresh { None, Partial, Full }
