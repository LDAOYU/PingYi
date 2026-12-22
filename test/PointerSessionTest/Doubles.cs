using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

// This test does not reference WPF, WinForms, network or capture code. The
// linked production Session and PointerTracker receive deterministic samples.
namespace System.Windows.Threading
{
    internal enum DispatcherPriority { ApplicationIdle }
    internal sealed class Dispatcher
    {
        public static Dispatcher CurrentDispatcher { get; } = new();
        public static Task Yield(DispatcherPriority _) => Task.CompletedTask;
        public void BeginInvoke(Action action) => action();
    }
    internal sealed class DispatcherTimer
    {
        public static DispatcherTimer Current { get; private set; } = null!;
        public DispatcherTimer() => Current = this;
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick;
        private bool enabled;
        public void Start() => enabled = true;
        public void Stop() => enabled = false;
        public void Pulse() { if (enabled) Tick?.Invoke(this, EventArgs.Empty); }
    }
}

namespace System.Windows.Forms
{
    internal sealed record Screen(Rectangle Bounds)
    {
        public static Screen[] AllScreens { get; } =
        {
            new(new Rectangle(-1080, -100, 1080, 1920)),
            new(new Rectangle(0, 0, 2560, 1440))
        };
        public static Screen FromPoint(Point p) => AllScreens.Single(s => s.Bounds.Contains(p));
    }
}

namespace PingYi
{
    internal static class Environment { public static long TickCount64 { get; set; } }
    internal static class Native { public static void DwmFlush() { } }
    internal sealed record Settings(int PointerDwellMs, bool Online = true)
    {
        public int PointerRadius => 5;
        public int PointerWidth => 480;
        public int PointerHeight => 320;
        public bool PointerFrame => true;
        public bool PointerAutoMove { get; set; } = true;
        public bool KeepTranslations { get; set; }
        public int FontPercent { get; set; } = 100;
        public int Orientation { get; set; }
        public bool EnhanceSmallText { get; set; } = true;
        public int SmallTextScale { get; set; }
        public bool DynamicRefresh { get; set; } = true;
        public bool PersistCache { get; set; } = true;
        public string Language { get; set; } = "en-US";
        public string TargetLanguage { get; set; } = "zh-Hans";
        public bool EnglishSource => Language.StartsWith("en-", StringComparison.OrdinalIgnoreCase) || Language == "en";
        public bool EnglishToSimplified => EnglishSource && TargetLanguage == "zh-Hans";
        public int Delay => 750;
        public int Style => 0;
    }

    internal sealed record TextBoxHit(Rectangle Bounds, string Text, int Rotation = 0);
    internal sealed record Caption(TextBoxHit Hit, string Text, string TargetLanguage = "zh-Hans");

    internal sealed class TranslationWindow
    {
        private static readonly Queue<Action> AfterFrame = new();
        public static readonly List<TranslationWindow> Created = new();
        public static TranslationWindow Last => Created[^1];
        public static IEnumerable<TranslationWindow> Visible =>
            Created.Where(w => w.Opened && !w.Closed && w.Opacity > 0);
        // Simulate the clipping performed by each real overlay's client area.
        public static IEnumerable<Caption> VisibleLabels =>
            Visible.SelectMany(w => w.Labels.Where(l => w.Region.IntersectsWith(l.Hit.Bounds)));
        public static void Reset()
        {
            Created.Clear();
            AfterFrame.Clear();
        }
        public static void FinishFrame()
        {
            while (AfterFrame.TryDequeue(out var ready)) ready();
        }
        public Rectangle Region { get; private set; }
        public int FontPercent { get; private set; }
        public void SetFontPercent(int value) => FontPercent = value;
        public int Follows { get; private set; }
        public bool Aiming { get; private set; }
        public bool Opened { get; private set; }
        public bool Closed { get; private set; }
        public double Opacity { get; set; } = 1;
        public bool Protected => true;
        public List<Caption[]> Paints { get; } = new();
        public Caption[] Labels { get; private set; } = Array.Empty<Caption>();
        public TranslationWindow(Rectangle area, int style, bool pointerFrame = false, int fontPercent = 100)
        {
            Region = area;
            FontPercent = fontPercent;
            Created.Add(this);
        }
        public void Open() => Opened = true;
        public void Close() => Closed = true;
        public void SetAiming(bool value) => Aiming = value;
        // The old frame must stay visible until the replacement has been painted.
        public void AfterPaint(Action ready) => AfterFrame.Enqueue(ready);
        public void Position() { }
        public void Follow(Rectangle area)
        {
            Region = area;
            Follows++;
            Labels = Array.Empty<Caption>();
        }
        public void Update(IReadOnlyList<Caption> labels)
        {
            Labels = labels.ToArray();
            Paints.Add(Labels);
        }
    }

    internal sealed class ScreenCache
    {
        public static ScreenCache Last { get; private set; } = null!;
        public ScreenCache() => Last = this;
        public List<Rectangle> Reads { get; } = new();
        public List<bool> DynamicReads { get; } = new();
        // Reuse a reference for unchanged OCR, or replace it with a fresh set
        // of occurrences (including duplicate strings at distinct locations).
        public IReadOnlyList<TextBoxHit>? Frame;
        public string? LastLanguage;
        public int LastOrientation;
        public bool LastEnhancement;
        public int LastScale;
        public string Sentence = "An orange kite flies above the hills.";
        public bool DelayNext;
        public bool FailNext;
        public bool EmptyNext;
        public bool IncludeTerm = true;
        public Action? Complete;
        public Task<IReadOnlyList<TextBoxHit>> ReadAsync(Rectangle area, string tag, CancellationToken token,
            Action? captured = null, int orientation = 0, bool enhanceSmallText = true, int smallTextScale = 0,
            bool dynamicRefresh = true)
        {
            DynamicReads.Add(dynamicRefresh);
            LastLanguage = tag;
            LastScale = smallTextScale;
            LastOrientation = orientation;
            LastEnhancement = enhanceSmallText;
            Reads.Add(area);
            captured?.Invoke();
            if (FailNext)
            {
                FailNext = false;
                return Task.FromException<IReadOnlyList<TextBoxHit>>(new InvalidOperationException("OCR failed"));
            }
            IReadOnlyList<TextBoxHit> result;
            if (EmptyNext) result = Array.Empty<TextBoxHit>();
            else if (Frame != null) result = Frame;
            else
            {
                var hits = new List<TextBoxHit>();
                if (IncludeTerm) hits.Add(new TextBoxHit(new Rectangle(area.X + 10, area.Y + 12, 110, 20), "Open File"));
                hits.Add(new TextBoxHit(new Rectangle(area.X + 10, area.Y + 46, 345, 20), Sentence));
                result = hits;
            }
            EmptyNext = false;
            if (!DelayNext) return Task.FromResult(result);
            DelayNext = false;
            var pending = new TaskCompletionSource<IReadOnlyList<TextBoxHit>>();
            Complete = () => pending.SetResult(result);
            return pending.Task;
        }
    }

    internal static class Glossary
    {
        private static readonly Dictionary<string, string> Terms = Load();
        private static Dictionary<string, string> Load()
        {
            using var reader = new StreamReader(typeof(Glossary).Assembly.GetManifestResourceStream("glossary.tsv")!);
            var terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (reader.ReadLine() is { } line)
                if (line.Split('\t') is [var key, var value]) terms[key] = value;
            return terms;
        }
        public static string Normalize(string text) => text.Trim();
        public static bool Lookup(string key, out string value) => Terms.TryGetValue(key, out value!);
        public static bool Eligible(string key, bool english) => true;
    }

    // Shared only by sessions in the same test. No filesystem or actual API
    // identifiers. The store accepts even blank results so the caller's
    // filtering is observable, and rejects writes that predate a clear.
    internal sealed class TranslationCache
    {
        internal static string Scope(Settings settings) =>
            (settings.Online ? "online/" : "offline/") + settings.Language + "/" + settings.TargetLanguage;
        internal long Generation { get; private set; }
        internal Dictionary<(string Scope, string Original), string> Entries { get; } = new();
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal bool FailLookup { get; set; }
        internal bool FailStore { get; set; }
        internal bool DelayLookup { get; set; }
        internal Action? CompleteLookup { get; private set; }

        internal void Clear()
        {
            Generation++;
            Entries.Clear();
        }

        internal Task<Dictionary<SourceLine,string>> LookupAsync(string scope, IReadOnlyList<SourceLine> originals, long generation,
            IReadOnlyDictionary<string,string> sources)
        {
            Reads++;
            if (FailLookup)
                return Task.FromException<Dictionary<SourceLine,string>>(new IOException("Simulated cache read failure"));
            var result = new Dictionary<SourceLine,string>();
            if (generation == Generation)
                foreach (var original in originals)
                    if (Entries.TryGetValue((sources.GetValueOrDefault(original.Language,scope),original.Text), out var value)) result[original] = value;
            if (!DelayLookup) return Task.FromResult(result);
            DelayLookup = false;
            var pending = new TaskCompletionSource<Dictionary<SourceLine,string>>();
            CompleteLookup = () => pending.SetResult(result);
            return pending.Task;
        }

        internal Task StoreAsync(string scope, IReadOnlyDictionary<SourceLine,string> translations, long generation,
            IReadOnlyDictionary<string,string> sources)
        {
            Writes++;
            if (FailStore) return Task.FromException(new IOException("Simulated cache write failure"));
            if (generation == Generation)
                foreach (var (key,value) in translations) Entries[(sources.GetValueOrDefault(key.Language,scope),key.Text)] = value;
            return Task.CompletedTask;
        }
    }

    internal static class Remote
    {
        public static readonly List<string[]> Requests = new();
        public static bool DelayNext;
        public static bool FailNext;
        public static bool BlankNext;
        public static string[]? NextReply;
        public static CancellationToken PendingToken;
        public static Action? Complete;
        public static Task<string[]> TranslateAsync(Settings config, IReadOnlyList<SourceLine> work, CancellationToken token)
            => TranslateAsync(config, work.Select(k=>k.Text).ToArray(), token);
        public static Task<string[]> TranslateAsync(Settings config, string[] lines, CancellationToken token)
        {
            Requests.Add(lines);
            if (FailNext)
            {
                FailNext = false;
                return Task.FromException<string[]>(new InvalidOperationException("API failed"));
            }
            // Different answers per line expose any index mix-up in a batch.
            var reply = NextReply ?? lines.Select((_, i) => BlankNext ? "  " : lines.Length == 1
                ? $"译文{Requests.Count}" : $"译文{Requests.Count}.{i+1}").ToArray();
            NextReply = null;
            BlankNext = false;
            if (!DelayNext) return Task.FromResult(reply);
            DelayNext = false;
            PendingToken = token;
            var pending = new TaskCompletionSource<string[]>();
            // A response may have arrived before cancellation but still be
            // waiting to resume on the dispatcher. Do not honor cancellation here.
            Complete = () => pending.SetResult(reply);
            return pending.Task;
        }
    }

    internal sealed class Offline : IDisposable
    {
        public Task<string[]> TranslateAsync(string[] lines, CancellationToken token) =>
            Remote.TranslateAsync(new Settings(200, false), lines, token);
        public void Dispose() { }
    }
}
