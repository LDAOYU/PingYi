using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace PingYi;

// State transitions run on the WPF dispatcher. OCR and translation run independently.
// When a slow response arrives only the latest on-screen positions are painted.
internal sealed class Session : IDisposable
{
    private readonly Settings config;
    private Area area;
    private readonly Func<Pixel>? cursor;
    private readonly PointerTracker? tracker;
    private TranslationWindow? shown, draft;
    private Area shownArea;
    private bool aiming, preview, explicitRead, unchanged;
    private CancellationTokenSource? remoteRequest;
    private long revision;
    private readonly ScreenCache capture = new();
    private readonly List<TranslationWindow> windows = new();
    private RetainedCaptions retained = new();
    private IReadOnlyList<Caption> latest = Array.Empty<Caption>();
    private bool cleared, editingDisplay, deferredUpdate, waitingForRetry;
    private readonly Dictionary<SourceLine,string> cache = new();
    private readonly TranslationCache? storage;
    private readonly string scope;
    private readonly Dictionary<string,string> sourceScopes = new();
    private bool storageFailed, lookingUp;
    private long preferenceVersion;
    private bool UseStorage => storage != null && config.PersistCache && !storageFailed;
    internal int LocalHits { get; private set; }
    internal event Action? CacheError;
    private readonly CancellationTokenSource stop = new();
    private readonly Offline engine = new();
    private readonly DispatcherTimer timer = new();
    private IReadOnlyList<TextBoxHit>? current;
    private readonly List<(TextBoxHit Box, SourceLine Key)> items = new();
    private readonly List<Area> originals = new();
    private bool disposed, reading, translating, pending, hiddenForCapture;
    private int translatedCount;
    public int Calls { get; private set; }
    public bool FollowsPointer => tracker != null;
    public bool Paused { get; private set; }
    public event Action<string>? Status;
    public event Action<string>? Error;
    public event Action<string>? Warning;
    public Session(Area area, Settings settings, TranslationCache? storage = null)
    {
        this.area = area;
        config = settings with { };
        this.storage = storage;
        scope = storage == null ? "" : TranslationCache.Scope(config);
        if (storage != null && config.Language == MixedText.Auto)
            foreach (var language in new[]{"en-US","ja-JP","ko-KR","zh-Hans-CN"})
                sourceScopes[language] = TranslationCache.Scope(config with { Language=language });
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, config.Delay));
        timer.Tick += (_, _) =>
        {
            if (tracker != null) Track();
            else if (!reading && !waitingForRetry) Read();
        };
    }

    public Session(Settings settings, Func<Pixel> cursor, TranslationCache? storage = null) : this(Area.Empty, settings, storage)
    {
        this.cursor = cursor;
        tracker = new PointerTracker(config.PointerRadius, config.PointerDwellMs);
        timer.Interval = TimeSpan.FromMilliseconds(32);
    }

    internal static Area Around(Pixel point, Area monitor, int width, int height)
    {
        int w = Math.Min(width, monitor.Width), h = Math.Min(height, monitor.Height);
        return new Area(Math.Clamp(point.X - w/2, monitor.Left, monitor.Right - w),
            Math.Clamp(point.Y - h/2, monitor.Top, monitor.Bottom - h), w, h);
    }

    private Area Target(Pixel p) => Around(p, Forms.Screen.FromPoint(p).Bounds,
        config.PointerWidth, config.PointerHeight);

    private void Supersede()
    {
        revision++;
        pending = deferredUpdate = false;
        current = null;
        items.Clear();
        originals.Clear();
        explicitRead = unchanged = false;
        remoteRequest?.Cancel();
    }

    private void Guide(Area bounds, bool highlight)
    {
        area = bounds;
        if (draft == null)
        {
            draft = new TranslationWindow(bounds, config.Style, config.PointerFrame, config.FontPercent);
            windows.Add(draft);
            draft.Open();
        }
        else draft.Follow(bounds);
        draft.SetAiming(highlight);
        draft.Opacity = hiddenForCapture || Paused ? 0 : 1;
    }

    private void RemoveDraft()
    {
        if (draft == null) return;
        windows.Remove(draft);
        draft.Close();
        draft = null;
    }

    // A press suspends dwell recognition, including work already queued at the old cursor.
    // Only a release, never a preview tick, starts a capture.
    internal void BeginAim()
    {
        if (disposed || tracker == null || aiming) return;
        Supersede();
        cleared = false;
        RemoveDraft();
        tracker.Reset();
        aiming = true;
        preview = false;
        if (Paused)
        {
            Paused = false;
            timer.Start();
            if (shown != null && !hiddenForCapture) shown.Opacity = 1;
            if (!hiddenForCapture) retained.SetOpacity(1);
        }
        Report();
    }

    internal void PreviewAim()
    {
        if (disposed || !aiming || preview) return;
        preview = true;
        Track();
    }

    internal void ReleaseAim(Pixel point)
    {
        if (!aiming || disposed || tracker == null) return;
        aiming = preview = false;
        RequestAt(point, Target(point));
    }

    private void RequestAt(Pixel point, Area bounds)
    {
        Supersede();
        tracker!.Reset();
        tracker.Sample(point, Environment.TickCount64);
        tracker.MarkReady();
        explicitRead = true;
        Guide(bounds, false);
        Read();
    }

    private void Track()
    {
        if (disposed || Paused || tracker == null) return;
        try
        {
            var point = cursor!();
            if (aiming)
            {
                if (preview)
                {
                    var bounds = Target(point);
                    if (draft == null || bounds != area) Guide(bounds, true);
                }
                return;
            }
            if (explicitRead) return;
            if (!config.PointerAutoMove && draft != null && tracker.IsReady) return;
            if (shown != null && (!config.PointerAutoMove || shownArea.Contains(point)))
            {
                if (draft != null || unchanged)
                {
                    Supersede();
                    RemoveDraft();
                    tracker.Reset();
                    area = shownArea;
                    Report();
                }
                return;
            }
            bool hadResult = tracker.IsReady;
            var change = tracker.Sample(point, Environment.TickCount64);
            if (change == PointerChange.Moved)
            {
                Supersede();
                Guide(Target(tracker.Anchor), false);
                if (hadResult || revision == 1) Report();
            }
            if (change == PointerChange.Ready) Read();
        }
        catch (Exception e) when (!disposed) { Fail(e); }
    }

    public void Start(bool beginWithKey = false)
    {
        if (tracker != null)
        {
            timer.Start();
            if (beginWithKey) BeginAim();
            else Track();
            return;
        }
        foreach (var s in Forms.Screen.AllScreens)
        {
            var visible = Area.Intersect(area, s.Bounds);
            if (visible.Width <= 0 || visible.Height <= 0) continue;
            var window = new TranslationWindow(visible, config.Style, false, config.FontPercent);
            windows.Add(window);
            window.Open();
        }
        if (windows.Count == 0) throw new InvalidOperationException(Ui.T("所选屏幕已断开，请重新框选。"));
        if (config.Delay > 0) timer.Start();
        Refresh();
    }

    public void Toggle()
    {
        if (disposed) return;
        Paused = !Paused;
        if (!Paused) cleared = false;
        if (Paused) timer.Stop();
        if (tracker != null && !Paused)
        {
            if (!tracker.IsReady) tracker.Reset();
            timer.Start();
            Track();
            if (pending && !reading) { pending = false; Read(); }
            else if (current != null) Update();
        }
        foreach (var window in windows) window.Opacity = Paused || hiddenForCapture ? 0 : 1;
        retained.SetOpacity(Paused || hiddenForCapture ? 0 : 1);
        if (!Paused && tracker == null)
        {
            if (config.Delay > 0) timer.Start();
            if (config.Delay > 0 || current == null)
            {
                // Resume on a fresh frame even when OCR returns the cached hit list.
                current = null;
                Refresh();
            }
            else Update();
        }
        Report();
    }

    public void SetKeep(bool enabled)
    {
        if (disposed || enabled == config.KeepTranslations) return;
        config.KeepTranslations = enabled;
        if (!enabled) retained.Dispose();
        Report();
    }

    internal bool HasCaptions => !disposed && !Paused && latest.Count + retained.Count > 0;

    // A local search never needs the larger translation cache (which can include stale text).
    internal Caption[] Search(string query)
    {
        query = query.Trim();
        if (!HasCaptions || query.Length == 0) return Array.Empty<Caption>();
        return latest.Concat(retained.Entries)
            .Where(c => c.Hit.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || c.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(c => c.Hit.Bounds)
            .OrderBy(c => c.Hit.Bounds.Top).ThenBy(c => c.Hit.Bounds.Left).ToArray();
    }

    // Keep the labels visible while changing display settings or searching.
    public void EditDisplay(bool editing)
    {
        if (disposed) return;
        editingDisplay = editing;
        if (editing) { timer.Stop(); return; }
        if (Paused) return;
        if (tracker is { IsReady: false }) tracker.Reset();
        if (tracker != null || (config.Delay > 0 && !waitingForRetry)) timer.Start();
        if (deferredUpdate) { deferredUpdate = false; Update(); }
        if (pending && !reading) { Native.DwmFlush(); pending = false; Read(); }
    }

    public void SetFontPercent(int percent)
    {
        if (disposed) return;
        config.FontPercent = percent;
        foreach (var w in windows) w.SetFontPercent(percent);
        retained.SetFontPercent(percent);
    }

    // Apply at the next fixed-area capture. Do not cancel a paid request in flight.
    internal void SetDynamicRefresh(bool enabled) => config.DynamicRefresh = enabled;

    internal void SetPersistence(bool enabled)
    {
        if (config.PersistCache == enabled) return;
        config.PersistCache = enabled;
        preferenceVersion++;
        storageFailed = false;
    }

    internal void StorageCleared()
    {
        // Local deletion must not wipe the visible overlay or immediately
        // re-bill its translations. Keep the existing per-session memory cache.
        storageFailed = false;
        preferenceVersion++;
    }

    private void StorageError(long preference,long generation)
    {
        if (disposed || !UseStorage || preference != preferenceVersion || generation != storage!.Generation) return;
        storageFailed = true;
        CacheError?.Invoke();
    }

    private async Task LoadTranslationsAsync(long target)
    {
        var missing = items.Select(i=>i.Key).Where(k=>!cache.ContainsKey(k)).Distinct().ToArray();
        if (missing.Length == 0) return;
        var preference = preferenceVersion;
        var generation = storage!.Generation;
        lookingUp = true;
        try
        {
            var saved = await storage.LookupAsync(scope,missing,generation,sourceScopes);
            if (disposed || revision != target || preference != preferenceVersion || generation != storage.Generation) return;
            foreach (var (key,text) in saved)
                if (cache.TryAdd(key,text)) LocalHits++;
        }
        catch (Exception) { StorageError(preference,generation); }
        finally { lookingUp = false; }
    }

    private async Task StoreTranslationsAsync(Dictionary<SourceLine,string> accepted,long preference,long generation)
    {
        try { await storage!.StoreAsync(scope,accepted,generation,sourceScopes); }
        catch (Exception) { StorageError(preference,generation); }
    }

    public void SetRecognition(int orientation, bool enhanceSmallText, int smallTextScale = 0)
    {
        if (disposed) return;
        bool changed = config.Orientation != orientation || config.EnhanceSmallText != enhanceSmallText ||
            (enhanceSmallText && config.SmallTextScale != smallTextScale);
        config.SmallTextScale = smallTextScale;
        if (!changed) return;
        config.Orientation = orientation;
        config.EnhanceSmallText = enhanceSmallText;
        Supersede();
        if (cleared || area.IsEmpty) return;
        // Closing the dialog should retry the selected area, even when the
        // cursor is now on another monitor or the last OCR pass found nothing.
        if (tracker != null)
        {
            var target = shown != null ? shownArea : area;
            tracker.Reset();
            tracker.Sample(new Pixel(target.X+target.Width/2,target.Y+target.Height/2),Environment.TickCount64);
            tracker.MarkReady();
            explicitRead = true;
            Guide(target,false);
        }
        if (Paused || editingDisplay) pending = true;
        else Read();
    }

    // Freeze previous results when switching between manual selection, full screen
    // and cursor mode. EndSession normally disposes both the live and pinned layers.
    internal RetainedCaptions? DetachRetained()
    {
        if (!config.KeepTranslations || disposed || cleared) return null;
        retained.Merge(latest, Array.Empty<Caption>(), config);
        var result = retained;
        if (Paused || hiddenForCapture) result.SetOpacity(0);
        retained = new RetainedCaptions();
        return result;
    }

    internal void AttachRetained(RetainedCaptions history)
    {
        retained = history;
        retained.SetOpacity(1);
    }

    public void Clear()
    {
        if (disposed) return;
        // Stop scheduling before invalidating the in-flight OCR and API work.
        // Otherwise an automatic refresh would put the text straight back.
        timer.Stop();
        Paused = cleared = true;
        aiming = preview = false;
        Supersede();
        tracker?.Reset();
        retained.Dispose();
        latest = Array.Empty<Caption>();
        translatedCount = 0;
        foreach (var window in windows)
        {
            window.Opacity = 0;
            window.Update(Array.Empty<Caption>());
            if (tracker != null) window.Close();
        }
        if (tracker != null)
        {
            windows.Clear();
            shown = draft = null;
        }
        Report();
    }

    // Refresh tray and toolbar text after a UI language change, without
    // re-running recognition, changing pause state or touching the cache.
    internal void Report()
    {
        if (disposed) return;
        var msg = cleared ? Ui.T("已清空并暂停") : Paused ? Ui.T("已暂停") : waitingForRetry ? Ui.T("请刷新重试") :
            aiming ? Ui.T("松开翻译") : unchanged ? Ui.T("保留上次译文") :
            config.KeepTranslations && latest.Count+retained.Count > 0 && !translating ? Ui.F("留驻 {0} 处", latest.Count+retained.Count) :
            shown != null && draft == null ? Ui.F("已译 {0} 处", translatedCount) :
            tracker is { IsReady: false } ? Ui.T("等待停稳") :
            current == null ? Ui.T("识别中…") : translating ? Ui.T("翻译中…") :
            items.Count == 0 ? Ui.T("未识别到可译文字") : translatedCount == 0 ? Ui.T("无可用译文") : Ui.F("已译 {0} 处", translatedCount);
        Status?.Invoke(msg);
    }

    public void Refresh()
    {
        if (disposed || aiming) return;
        if (waitingForRetry)
        {
            // An unchanged OCR result still has untranslated items after an
            // API error. Reuse all successes and retry only on explicit refresh.
            waitingForRetry = false;
            current = null;
            if (!Paused && config.Delay > 0) timer.Start();
        }
        if (Paused)
        {
            bool refreshOnResume = tracker == null && (config.Delay > 0 || current == null);
            Toggle();
            if (refreshOnResume) return;
        }
        if (tracker != null)
        {
            var p = cursor!();
            RequestAt(p, shown != null ? shownArea : Target(p));
        }
        else Read();
    }

    private async void Read()
    {
        if (reading || editingDisplay) { pending = true; return; }
        pending = false;
        var target = revision;
        reading = true;
        try
        {
            Report();
            var token = stop.Token;
            if (retained.NeedsHide || windows.Any(w => !w.Protected && w.Opacity > 0))
            {
                hiddenForCapture = true;
                foreach (var w in windows) w.Opacity = 0;
                retained.SetOpacity(0);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (disposed || target != revision) return;
                if (editingDisplay) { pending = true; return; }
                Native.DwmFlush();
            }
            var dispatcher = Dispatcher.CurrentDispatcher;
            var hits = await capture.ReadAsync(area, config.Language, token,
                hiddenForCapture ? () => dispatcher.BeginInvoke(Restore) : null, config.Orientation,
                config.EnhanceSmallText, config.SmallTextScale, tracker == null && config.DynamicRefresh);
            if (disposed || target != revision) return;
            if (!ReferenceEquals(current, hits))
            {
                current = hits;
                items.Clear();
                originals.Clear();
                bool auto=config.Language==MixedText.Auto;
                var lines=new List<(TextBoxHit Box,SourceLine Key)>(hits.Count);
                foreach (var hit in hits)
                {
                    string text = Glossary.Normalize(hit.Text);
                    if (text.Length == 0 || hit.Bounds.Height < (config.EnhanceSmallText ? 4 : 6)) continue;
                    lines.Add((hit,new SourceLine(text,auto ? MixedText.Source(text) : config.Language)));
                }
                if (auto && config.Online) KanjiContext.Resolve(lines);
                foreach (var (hit,key) in lines)
                {
                    // An unchanged label can switch language as its neighbours
                    // change. Check every position before consulting either cache.
                    if (auto && MixedText.Skip(key.Language,config.TargetLanguage,config.Online))
                    {
                        if (key.Language.Length>0) originals.Add(hit.Bounds);
                        continue;
                    }
                    if (!cache.ContainsKey(key))
                    {
                        bool english = auto ? key.Language=="en-US" : config.EnglishSource;
                        if (english && config.TargetLanguage=="zh-Hans" && Glossary.Lookup(key.Text, out var value)) cache[key] = value;
                        else if (!Glossary.Eligible(key.Text, english)) continue;
                    }
                    items.Add((hit, key));
                }
                if (UseStorage) await LoadTranslationsAsync(target);
                if (disposed || target != revision) return;
                Update();
            }
            else Report();
        }
        catch (Exception ex) { if (!disposed && target == revision) Fail(ex); }
        finally
        {
            reading = false;
            Restore();
            if (pending && !Paused && !disposed && !editingDisplay) { pending = false; Read(); }
        }
    }

    private void Restore()
    {
        if (!hiddenForCapture || disposed) return;
        hiddenForCapture = false;
        if (!Paused) foreach (var w in windows) w.Opacity = 1;
        if (!Paused) retained.SetOpacity(1);
    }

    private void Update()
    {
        // A previous API response can arrive while the next frame is being
        // looked up. Let Read finish before scheduling any further requests.
        if (disposed || Paused || lookingUp) return;
        if (editingDisplay) { deferredUpdate = true; return; }
        var labels = new List<Caption>();
        foreach (var (box, key) in items)
        {
            if (!cache.TryGetValue(key, out string? text) || text.Length==0) continue;
            if (text!=key.Text) labels.Add(new Caption(box,text,config.TargetLanguage));
            // 保存 can already be correct in Chinese. Reveal it even if the
            // previous frame left a pinned translation at this position.
            else if (config.Language==MixedText.Auto && key.JapaneseKanji && !originals.Contains(box.Bounds))
                originals.Add(box.Bounds);
        }
        if (tracker != null)
        {
            if (aiming || draft == null) return;
            if (items.Any(i => !cache.ContainsKey(i.Key)))
            {
                if (shown == null && labels.Count > 0) draft.Update(labels);
                if (!translating) Translate();
                Report();
                return;
            }
            explicitRead = false;
            if (labels.Count == 0 && shown != null)
            {
                // Keep an untouched label visible if it replaced foreign text
                // underneath a previous pointer overlay.
                if (originals.Count>0)
                {
                    var remaining = latest.Where(c=>!originals.Any(r=>RetainedCaptions.Overlaps(c.Hit.Bounds,r))).ToArray();
                    Commit(remaining);
                    shown.Update(remaining);
                    translatedCount=remaining.Length;
                }
                unchanged = latest.Count>0;
                RemoveDraft();
                Report();
                return;
            }
            Commit(labels);
            draft.Update(labels);
            draft.Position();
            if (labels.Count > 0)
            {
                var previous = shown;
                shown = draft;
                shownArea = area;
                draft = null;
                // The next dwell begins at the first point outside the committed rectangle,
                // even if the cursor has only moved a few pixels across a monitor edge.
                tracker.Reset();
                if (previous != null) shown.AfterPaint(() =>
                {
                    if (!disposed && windows.Remove(previous)) previous.Close();
                });
            }
        }
        else
        {
            // An empty frame moves the old text to history too. This way
            // disabling retention also clears labels from a now-empty screen.
            Commit(labels);
            foreach (var w in windows)
            {
                w.Update(labels);
                w.Position();
            }
        }
        translatedCount = labels.Count;
        if (!translating) Translate();
        Report();
    }

    private void Commit(IReadOnlyList<Caption> next)
    {
        if (config.KeepTranslations) retained.Merge(latest, next, config, originals);
        latest = next;
    }

    private async void Translate()
    {
        if (disposed || Paused || translating || waitingForRetry) return;
        var work = new List<SourceLine>();
        int chars = 0;
        foreach (var key in items.Select(i => i.Key).Distinct())
        {
            if (cache.ContainsKey(key)) continue;
            work.Add(key);
            chars += key.Text.Length;
            if (work.Count >= (config.Online ? 28 : 48) || chars >= 2800) break;
        }
        if (work.Count == 0) return;
        translating = true;
        var target = revision;
        var preference = preferenceVersion;
        long generation = UseStorage ? storage!.Generation : -1;
        using var request = config.Online ? CancellationTokenSource.CreateLinkedTokenSource(stop.Token) : null;
        remoteRequest = request;
        try
        {
            if (config.Online) Calls++;
            string[] results = config.Online
                ? await Remote.TranslateAsync(config, work, request!.Token)
                : await engine.TranslateAsync(work.Select(k=>k.Text).ToArray(), stop.Token);
            if (disposed) return;
            request?.Token.ThrowIfCancellationRequested();
            if (cache.Count >= 16000)
            {
                var active = items.Select(i => i.Key).ToHashSet();
                foreach (var k in cache.Keys.Where(k => !active.Contains(k)).Take(5000).ToList()) cache.Remove(k);
            }
            var accepted = new Dictionary<SourceLine,string>();
            bool save = UseStorage && preference == preferenceVersion && generation == storage!.Generation;
            for (int i = 0; i < work.Count; i++)
            {
                var translated = (results[i] ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                // A compact CJK label can expand to several Latin words. Keep
                // the original limit for the bundled English → Chinese pair.
                int length=work[i].Text.Length;
                int limit = config.EnglishToSimplified ? Math.Max(24, length * 2) : Math.Max(48, length * 6);
                cache[work[i]] = translated.Length > limit ? "" : translated;
                if (save && cache[work[i]].Length > 0 && (translated != work[i].Text ||
                    (config.Language==MixedText.Auto && config.TargetLanguage is "zh-Hans" or "zh-Hant" &&
                        work[i].JapaneseKanji)))
                    accepted[work[i]] = translated;
            }
            if (accepted.Count != 0) _ = StoreTranslationsAsync(accepted,preference,generation);
        }
        catch (Exception ex)
        {
            if (!disposed && target == revision) { Fail(ex); return; }
        }
        finally
        {
            remoteRequest = null;
            translating = false;
        }
        if (!disposed && current != null) Update();
    }

    private void Fail(Exception e)
    {
        var reason = e is InvalidOperationException or System.ComponentModel.Win32Exception
            ? e.Message : Ui.T("识别或翻译未能完成。请重新框选，或检查语言包和翻译设置。");
        if (tracker == null && latest.Count+retained.Count > 0)
        {
            // A failed new line must not dismiss still-valid captions, even
            // with retention turned off. Do not repeat a paid request on tick.
            timer.Stop();
            pending = false;
            waitingForRetry = true;
            Report();
            Warning?.Invoke(reason);
            return;
        }
        if (tracker == null || (shown == null && (!config.KeepTranslations || latest.Count+retained.Count == 0)))
        {
            Error?.Invoke(reason);
            return;
        }
        // Avoid an automatic paid retry after a provider error. The last successful
        // translation is still usable and a manual request can be made at any time.
        explicitRead = false;
        unchanged = true;
        config.PointerAutoMove = false;
        RemoveDraft();
        Report();
        Warning?.Invoke(reason);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        stop.Cancel();
        foreach (var w in windows) w.Close();
        retained.Dispose();
        engine.Dispose();
        stop.Dispose();
        cache.Clear();
        items.Clear();
    }
}

// One click-through surface per monitor, independent of how many areas are pinned.
// Store labels and physical bounds only. No desktop images are retained.
internal sealed class RetainedCaptions : IDisposable
{
    private List<Caption> saved = new();
    private readonly Dictionary<Area,TranslationWindow> surfaces = new();
    public int Count => saved.Count;
    internal IReadOnlyList<Caption> Entries => saved;
    public bool NeedsHide => surfaces.Values.Any(w => !w.Protected && w.Opacity > 0);

    public void SetOpacity(double opacity)
    {
        foreach (var layer in surfaces.Values) layer.Opacity = opacity;
    }

    public void SetFontPercent(int percent)
    {
        foreach (var layer in surfaces.Values) layer.SetFontPercent(percent);
    }

    internal static bool Overlaps(Area a,Area b)
    {
        var r=Area.Intersect(a,b);
        return r.Width>0 && r.Height>0 && r.Height*3>=Math.Min(a.Height,b.Height)
            && r.Width*5>=Math.Min(a.Width,b.Width);
    }

    internal void Merge(IReadOnlyList<Caption> previous, IReadOnlyList<Caption> incoming, Settings cfg,
        IReadOnlyList<Area>? originals=null)
    {
        if (previous.Count == 0 && saved.Count == 0) return;
        if (previous.SequenceEqual(incoming) && originals is not { Count:>0 }) return;
        // Replace older text at the same physical location. Mere adjacency of
        // OCR margins does not count as an overlap.
        bool Covered(Caption item)
        {
            var a = item.Hit.Bounds;
            foreach (var next in incoming) if (Overlaps(a,next.Hit.Bounds)) return true;
            if (originals!=null) foreach(var r in originals) if (Overlaps(a,r)) return true;
            return false;
        }
        var keep = saved.Concat(previous).Where(c => !Covered(c)).ToList();
        if (saved.SequenceEqual(keep)) return;
        saved = keep;
        foreach (var monitor in Forms.Screen.AllScreens)
        {
            var area = monitor.Bounds;
            var entries = saved.Where(c => c.Hit.Bounds.IntersectsWith(area)).ToArray();
            if (entries.Length == 0)
            {
                if (surfaces.Remove(area, out var former)) former.Close();
                continue;
            }
            if (!surfaces.TryGetValue(area, out var surface))
            {
                surface = new TranslationWindow(area, cfg.Style, false, cfg.FontPercent);
                surfaces.Add(area,surface);
                surface.Open();
            }
            surface.Update(entries);
            surface.Position();
        }
    }

    public void Dispose()
    {
        foreach (var layer in surfaces.Values) layer.Close();
        surfaces.Clear();
        saved.Clear();
    }
}
