using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PingYi;

// No desktop capture or external service. Use "--generate" to only create
// frames, "--stress" to also cover small, rotated and fixed-language text,
// or "--manual" for the fixed-language recognizers alone.
var origin = new Point(-1409,-415);
if (args.Contains("--manual"))
{
    ManualSources.Verify(origin);
    return;
}
var cache = new ScreenCache();
bool generate = args.Contains("--generate");
using var first = new Fixture();
using var changed = new Fixture(true);
first.Save("auto-mixed");
changed.Save("auto-changed");
using var kanji = new Fixture(kanji:true);
using var replaced = new Fixture(changed:true,kanji:true);
kanji.Save("kanji-context");
replaced.Save("kanji-changed");

static void Check(bool success,string what)
{
    if (!success) throw new InvalidOperationException(what);
}

async Task<IReadOnlyList<TextBoxHit>> Read(Fixture frame,string title,int scale=0)
{
    var watch=Stopwatch.StartNew();
    var hits=await cache.ReadBitmapAsync(frame.Image,origin,"auto",CancellationToken.None,smallTextScale:scale);
    var view=new Rectangle(origin,frame.Image.Size);
    Check(hits.All(h=>view.Contains(h.Bounds) && h.Bounds.Width>0 && h.Bounds.Height>0),
        title+" produced invalid coordinates.");
    Console.WriteLine($"{title}: {cache.LastRegions.Count} region(s), {hits.Count} hits, {watch.ElapsedMilliseconds} ms");
    Console.WriteLine(string.Join(" | ",hits.Select(h=>h.Text)));
    return hits;
}

// Match using both text and position. A duplicate at one position may not
// compensate for a missing occurrence of the same text on another line.
List<string> Compare(Fixture frame,IReadOnlyList<TextBoxHit> hits,int angle=0)
{
    var errors = new List<string>();
    var unused=hits.ToList();
    foreach(var (text,rect) in frame.Labels)
    {
        var expected=rect;
        expected.Offset(origin);
        bool Matches(TextBoxHit h) => h.Text==text && h.Rotation==angle &&
            Math.Abs(h.Bounds.Left+h.Bounds.Width/2-expected.Left-expected.Width/2)<=8 &&
            Math.Abs(h.Bounds.Top+h.Bounds.Height/2-expected.Top-expected.Height/2)<=8;
        int index=unused.FindIndex(Matches);
        if (index<0) errors.Add($"Missing {text} ({angle}°) near {expected}");
        else unused.RemoveAt(index);
    }
    foreach(var h in unused) errors.Add($"Unexpected {h.Text} ({h.Rotation}°) at {h.Bounds}");
    return errors;
}

var failures = new List<string>();
if (!generate)
{
    var baseline=await Read(first,"Mixed language panel");
    var view=new Rectangle(origin,first.Image.Size);
    Check(cache.LastRegions.SequenceEqual(new[] {view}),"Initial OCR must cover the whole frame.");
    failures.AddRange(Compare(first,baseline));
    using var duplicate=new Fixture();
    Check(ReferenceEquals(baseline,await Read(duplicate,"Unchanged")) && cache.LastRegions.Count==0,
        "A static copy triggered another OCR pass.");
    var after=await Read(changed,"Korean status change");
    failures.AddRange(Compare(changed,after));
    var status=new Point(origin.X+731,origin.Y+203);
    Check(cache.LastRegions.Count==1 && cache.LastRegions[0].Contains(status) &&
        cache.LastRegions[0].Width*cache.LastRegions[0].Height < view.Width*view.Height/4,
        "OCR did not isolate the changed status.");
    Check(baseline.Where(h=>h.Text!="저장 중입니다").All(h=>after.Any(other=>ReferenceEquals(h,other))),
        "A Korean status change replaced a stationary label.");
    Check(ReferenceEquals(after,await Read(changed,"Unchanged after edit")) && cache.LastRegions.Count==0,
        "A second static frame triggered another OCR pass.");

    cache=new ScreenCache();
    var initial=await Read(kanji,"Japanese and Chinese columns");
    failures.AddRange(Compare(kanji,initial));
    var updated=await Read(replaced,"Kana labels replaced by Chinese");
    failures.AddRange(Compare(replaced,updated));
    int divider=origin.X+kanji.Image.Width/2;
    Check(cache.LastRegions.Count>0 && cache.LastRegions.All(r=>r.Right<divider),
        "Changes in the Japanese column triggered OCR of the Chinese column.");
    var stable=initial.Where(h=>h.Text is "設定" or "保存" || h.Bounds.Left>divider).ToList();
    Check(stable.Count==8 && stable.All(h=>updated.Any(other=>ReferenceEquals(h,other))),
        "Changing the kana neighbours replaced a stationary OCR result.");
    cache=new ScreenCache();
    failures.AddRange(Compare(replaced,await Read(replaced,"Chinese neighbours, fresh frame")));
    failures.AddRange(Compare(kanji,await Read(kanji,"Kana neighbours restored")));
    Check(cache.LastRegions.Count>0 && cache.LastRegions.All(r=>r.Right<divider),
        "Restoring kana neighbours triggered OCR of the Chinese column.");
}

if (generate || args.Contains("--stress"))
{
    using var tiny=new Fixture(em:14);
    tiny.Save("auto-small");
    if (!generate)
        failures.AddRange(Compare(tiny,await Read(tiny,"14 px at 4x",4)));
    for(int angle=90;angle<360;angle+=90)
    {
        first.RotateClockwise();
        first.Save($"auto-mixed-{angle}");
        if (generate) continue;
        failures.AddRange(Compare(first,await Read(first,$"Mixed panel at {angle}°"),angle));
    }
    if (!generate) ManualSources.Verify(origin);
}
if (!generate)
{
    Check(failures.Count==0,string.Join(Environment.NewLine,failures.Distinct()));
    Console.WriteLine("PASS mixed OCR, duplicate label placement, static and incremental reads");
}
