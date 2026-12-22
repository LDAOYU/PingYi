using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Threading;

namespace PingYi;

internal static class Program
{
    private static int assertions;
    private static int cacheErrors;
    private static Point cursor;
    private const string Next = "The train has just left the station.";
    private const string Third = "The garden gate has opened.";
    private const string Fourth = "A chestnut grows by the river.";
    private const string Fifth = "A heron lands in the reeds.";
    private static readonly List<string> Errors = new(), Warnings = new();
    private static readonly Point Center = new(560, 430), Outside = new(800, 430);
    private static readonly Point LeftMonitor = new(-640, 530), FarRight = new(1680, 950);
    private static readonly Rectangle Initial = new(320, 270, 480, 320);
    private static ScreenCache Screen => ScreenCache.Last;
    private static TranslationWindow View => TranslationWindow.Last;

    private static void Reset()
    {
        Environment.TickCount64 = 50000;
        cursor = Center;
        Errors.Clear();
        Warnings.Clear();
        cacheErrors = 0;
        TranslationWindow.Reset();
        Remote.Requests.Clear();
        Remote.Complete = null;
        Remote.NextReply = null;
        Remote.DelayNext = Remote.FailNext = Remote.BlankNext = false;
    }

    private static Session Start(int dwell = 200, bool online = true, bool autoMove = true, bool beginWithKey = false,
                                 bool keep = false, int fontPercent = 100)
    {
        Reset();
        var settings = new Settings(dwell, online)
        {
            PointerAutoMove = autoMove, KeepTranslations = keep, FontPercent = fontPercent
        };
        var session = new Session(settings, () => cursor);
        session.Error += Errors.Add;
        session.Warning += Warnings.Add;
        session.Start(beginWithKey);
        Check(session.FollowsPointer && DispatcherTimer.Current.Interval == TimeSpan.FromMilliseconds(32),
            "pointer mode did not install its own timer");
        return session;
    }

    private static Session StartFixed(Rectangle area)
    {
        Reset();
        var session = new Session(area, new Settings(200) { KeepTranslations = true, FontPercent = 130 });
        session.Error += Errors.Add;
        session.Warning += Warnings.Add;
        session.Start();
        Check(!session.FollowsPointer, "a fixed selection entered pointer tracking");
        return session;
    }

    private static void Tick(int elapsed, Point? point = null)
    {
        if (point.HasValue) cursor = point.Value;
        Environment.TickCount64 += elapsed;
        DispatcherTimer.Current.Pulse();
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        assertions++;
    }

    private static void Counts(int reads, int requests)
    {
        Check(Errors.Count == 0, "unexpected session error: " + string.Join(", ", Errors));
        Check(Screen.Reads.Count == reads && Remote.Requests.Count == requests,
            $"Expected {reads} reads / {requests} requests, got {Screen.Reads.Count} / {Remote.Requests.Count}");
    }

    private static void OriginalStillVisible(TranslationWindow original)
    {
        Check(TranslationWindow.Visible.Contains(original) && original.Region == Initial &&
              original.Labels.Select(l => l.Text).SequenceEqual(new[] { "打开文件", "译文1" }),
              "original result was hidden, moved or erased prematurely");
    }

    private static void Commit(TranslationWindow old)
    {
        Check(old != View && TranslationWindow.Visible.Contains(old) &&
              TranslationWindow.Visible.Contains(View) && View.Labels.Length > 0,
              "old result did not survive until the replacement was painted");
        TranslationWindow.FinishFrame();
        Check(old.Closed && TranslationWindow.Visible.SequenceEqual(new[] { View }),
              "old window was not retired after paint");
    }

    private static void DwellAndDrift(int dwell)
    {
        using var s = Start(dwell);
        Check(View.Region == Initial, "initial pointer crop");
        Tick(dwell - 1, new Point(563, 434));
        Counts(0, 0);
        Tick(1, new Point(555, 430));
        Counts(1, 1);
        Check(Remote.Requests[0].SequenceEqual(new[] { Screen.Sentence }), "dictionary label sent to API");
        Check(View.Labels.Select(l => l.Text).SequenceEqual(new[] { "打开文件", "译文1" }), "first render");
        Check(Screen.Reads[0] == Initial, "capture did not use the original anchor");
        Screen.Sentence = Next;
        var original = View;
        int paints = original.Paints.Count;
        // Test every border, including the inclusive top/left and last interior pixel.
        foreach (int x in new[] { 320, 799 })
            foreach (int y in new[] { 270, 589 })
                Tick(10 * dwell, new Point(x, y));
        for (int i = 0; i < 3600; i++)
            Tick(32, new Point(320 + i * 7 % 480, 270 + i * 13 % 320));
        Tick(3_600_000);
        Counts(1, 1);
        OriginalStillVisible(original);
        Check(TranslationWindow.Created.Count == 1 && original.Follows == 0 && original.Paints.Count == paints,
              "movement inside a settled result moved or redrew it");
        Tick(32, Outside);
        OriginalStillVisible(original);
        Tick(dwell - 1);
        Counts(1, 1);
        Remote.DelayNext = true;
        Tick(1, new Point(803, 434));
        Counts(2, 2);
        Check(Screen.Reads[1] == new Rectangle(560, 270, 480, 320), "outside dwell anchor moved");
        Tick(40 * dwell);
        OriginalStillVisible(original);
        Counts(2, 2);
        Remote.Complete!();
        Commit(original);
        Check(s.Calls == 2 && View.Labels[1].Hit.Text == Next, "new crop not translated");
        s.Dispose();
        Tick(5000, new Point(10, 20));
        Counts(2, 2);
        Check(TranslationWindow.Created.All(w => w.Closed), "overlay not closed on dispose");
    }

    private static void LeaveAndReturn()
    {
        using var s = Start();
        Tick(200);
        var original = View;
        Screen.Sentence = Next;
        // Returning even one pixel inside cancels the pending dwell.
        Tick(32, Outside);
        Tick(199);
        Tick(1, new Point(799, 430));
        Tick(5000);
        OriginalStillVisible(original);
        Check(TranslationWindow.Visible.Count() == 1, "abandoned guide remained visible");
        Counts(1, 1);
        Tick(32, Outside);
        Tick(199);
        Counts(1, 1);
        Screen.DelayNext = true;
        Tick(1);
        Counts(2, 1);
        Tick(32, Center);
        Screen.Complete!();
        Counts(2, 1);
        OriginalStillVisible(original);
        Tick(32, new Point(560, 590));
        Remote.DelayNext = true;
        Tick(200);
        Counts(3, 2);
        Tick(32, Center);
        Check(Remote.PendingToken.IsCancellationRequested, "returning did not cancel remote work");
        Remote.Complete!();
        Tick(2000);
        Counts(3, 2);
        OriginalStillVisible(original);
        Check(TranslationWindow.Visible.Single() == original && Warnings.Count == 0,
              "stale result or cancellation reported on return");
    }

    private static void ManualAndPause()
    {
        using var s = Start(300, autoMove: false);
        Tick(120);
        s.Refresh();
        Counts(1, 1);
        var original = View;
        Tick(1000, Outside);
        Tick(6000, new Point(-400, 900));
        Tick(3600000);
        OriginalStillVisible(original);
        Check(TranslationWindow.Created.Count == 1, "manual mode followed an outside pointer");
        Counts(1, 1);
        Screen.Sentence = Next;
        s.Refresh();
        Commit(original);
        Counts(2, 2);
        var second = View;
        s.Refresh();
        Commit(second);
        Check(Screen.Reads.All(r => r == Initial), "refresh moved a manually placed translation");
        Counts(3, 2); // A forced capture can reuse the per-session translation.
        s.Toggle();
        Check(s.Paused && View.Opacity == 0, "pause did not hide overlay");
        Tick(6000);
        s.Toggle();
        Tick(2000);
        Counts(3, 2);
        Check(!s.Paused && View.Opacity == 1 && View.Labels.Length == 2, "resume lost prior labels");
    }

    private static void PauseDuringDwell()
    {
        using var s = Start(300);
        Tick(300);
        var original = View;
        Screen.Sentence = Next;
        Tick(32, new Point(850, 900));
        Tick(260);
        s.Toggle();
        Check(!TranslationWindow.Visible.Any(), "pause did not hide all pointer windows");
        Tick(9000);
        s.Toggle();
        OriginalStillVisible(original);
        Tick(299);
        Counts(1, 1);
        Tick(1);
        Counts(2, 2);
        Commit(original);
    }

    private static void EmptyFirstManualAim()
    {
        using var s = Start(autoMove: false, beginWithKey: true);
        Screen.EmptyNext = true;
        s.ReleaseAim(Center);
        Counts(1, 0);
        Tick(32, Outside);
        Tick(3000);
        Tick(32, new Point(-600, 640));
        Tick(6000);
        Counts(1, 0);
        Check(TranslationWindow.Visible.All(w => w.Region == Initial && w.Labels.Length == 0),
              "manual mode followed the pointer after an empty first capture");
        s.Toggle();
        s.BeginAim();
        Check(!s.Paused, "explicit reposition did not resume the paused session");
        s.ReleaseAim(cursor);
        Counts(2, 1);
        Check(View.Region == new Rectangle(-840, 480, 480, 320) && View.Labels.Length == 2,
              "empty initial manual capture prevented a later reposition");
    }

    private static void Edges()
    {
        using var s = Start();
        Tick(32, new Point(-1079, -99));
        Tick(200);
        Check(Screen.Reads.Single() == new Rectangle(-1080, -100, 480, 320), "negative top left");
        var first = View;
        Tick(32, new Point(-1, 1819));
        Tick(200);
        Commit(first);
        Check(Screen.Reads.Last() == new Rectangle(-480, 1500, 480, 320), "secondary bottom right");
        Check(Session.Around(cursor, new Rectangle(-80, -60, 80, 60), 480, 320)
            == new Rectangle(-80, -60, 80, 60), "smaller monitor");
        var second = View;
        Tick(32, new Point(1, 1439));
        Tick(200);
        Commit(second);
        Check(Screen.Reads.Last() == new Rectangle(0, 1120, 480, 320), "primary bottom left");
        Counts(3, 1);
    }

    private static void CrossingScreenSeam()
    {
        using var s = Start();
        Tick(32, new Point(-1, 400));
        Tick(200);
        var original = View;
        Check(original.Region == new Rectangle(-480, 240, 480, 320), "crop spilled across a screen seam");
        Screen.Sentence = Next;
        // Two pixels is within the dwell tolerance but outside the translated area.
        Tick(32, new Point(1, 400));
        Tick(199);
        Counts(1, 1);
        Tick(1);
        Counts(2, 2);
        Check(Screen.Reads.Last() == new Rectangle(0, 240, 480, 320), "cross-screen dwell stayed on the old monitor");
        Commit(original);
    }

    private static void TapAndRecenter(bool autoMove)
    {
        using var s = Start(autoMove: autoMove, beginWithKey: true);
        Tick(50, new Point(-300, 400));
        Counts(0, 0);
        Check(!TranslationWindow.Visible.Any(), "a tap displayed the long-press preview");
        // Key-up supplies its own point. The previous timer sample may be stale.
        s.ReleaseAim(Center);
        Counts(1, 1);
        var original = View;
        OriginalStillVisible(original);
        s.ReleaseAim(Outside);
        Tick(500, Center);
        Counts(1, 1);
        Screen.Sentence = Next;
        s.BeginAim();
        Tick(40, new Point(655, 480));
        OriginalStillVisible(original);
        Counts(1, 1);
        s.ReleaseAim(new Point(690, 510));
        Counts(2, 2);
        Check(Screen.Reads.Last() == new Rectangle(450, 350, 480, 320) && !View.Aiming,
              "tap inside the old box did not recenter at the release point");
        Commit(original);
        Tick(2000);
        Counts(2, 2);
    }

    private static void HoldAndPreview()
    {
        using var s = Start();
        Tick(200);
        var original = View;
        Tick(32, Outside);
        Tick(199);
        s.BeginAim();
        Tick(1000);
        Counts(1, 1);
        Check(TranslationWindow.Visible.Single() == original, "press did not suspend the pending dwell");
        s.PreviewAim();
        var preview = View;
        Check(preview != original && preview.Aiming && preview.Labels.Length == 0, "missing aim preview");
        s.BeginAim(); // a repeated keydown must not reset the active preview
        s.PreviewAim();
        Tick(4000, new Point(-520, 510));
        Check(View == preview && preview.Aiming && preview.Region == new Rectangle(-760, 350, 480, 320),
              "long press did not follow the pointer across monitors");
        Tick(60000);
        s.Refresh();
        Tick(4000);
        OriginalStillVisible(original);
        Counts(1, 1);
        Screen.Sentence = Next;
        Remote.DelayNext = true;
        s.ReleaseAim(new Point(1280, 690));
        Counts(2, 2);
        Check(!View.Aiming && Screen.Reads.Last() == new Rectangle(1040, 530, 480, 320),
              "release used the last preview rather than the release point");
        Tick(4000, Center);
        Tick(4000);
        OriginalStillVisible(original);
        Check(!Remote.PendingToken.IsCancellationRequested, "pointer movement cancelled explicit translation");
        Counts(2, 2);
        Remote.Complete!();
        Commit(original);
    }

    private static void SupersedeAim(bool delayedOcr)
    {
        using var s = Start(autoMove: false);
        Tick(200);
        var original = View;
        Screen.Sentence = Next;
        Screen.DelayNext = delayedOcr;
        Remote.DelayNext = !delayedOcr;
        s.BeginAim();
        s.ReleaseAim(Outside);
        Counts(2, delayedOcr ? 1 : 2);
        var obsolete = View;
        s.BeginAim();
        Check(obsolete.Closed, "old provisional region survived the next press");
        if (!delayedOcr) Check(Remote.PendingToken.IsCancellationRequested, "new aim did not cancel the pending API call");
        s.PreviewAim();
        Tick(8000);
        OriginalStillVisible(original);
        Screen.Sentence = Third;
        s.ReleaseAim(new Point(-400, 700));
        OriginalStillVisible(original);
        if (delayedOcr) Screen.Complete!();
        else Remote.Complete!();
        Counts(3, delayedOcr ? 2 : 3);
        Check(!delayedOcr || Remote.Requests.All(batch => !batch.Contains(Next)), "stale OCR reached the API");
        Check(View.Labels.Last().Hit.Text == Third && View.Region == new Rectangle(-640, 540, 480, 320),
              "latest explicit request stalled behind the cancelled operation");
        Check(TranslationWindow.Created.SelectMany(w => w.Paints).SelectMany(p => p)
              .All(c => c.Hit.Text != Next), "superseded text was painted");
        Commit(original);
    }

    private enum MissingResult { NoText, BlankTranslation, OcrFailure, ApiFailure }

    private static void PreserveOnMissingResult(MissingResult cause)
    {
        using var s = Start();
        Tick(200);
        var original = View;
        Screen.Sentence = Next;
        Screen.IncludeTerm = false;
        Screen.EmptyNext = cause == MissingResult.NoText;
        Screen.FailNext = cause == MissingResult.OcrFailure;
        Remote.FailNext = cause == MissingResult.ApiFailure;
        Remote.BlankNext = cause == MissingResult.BlankTranslation;
        bool failure = cause is MissingResult.OcrFailure or MissingResult.ApiFailure;
        int calls = cause is MissingResult.BlankTranslation or MissingResult.ApiFailure ? 2 : 1;
        Tick(32, Outside);
        Tick(200);
        TranslationWindow.FinishFrame();
        Counts(2, calls);
        Check(Warnings.Count == (failure ? 1 : 0), "unexpected warning count for " + cause);
        OriginalStillVisible(original);
        Check(TranslationWindow.Visible.Single() == original, "failed/empty result left a pending overlay");
        Tick(90000);
        if (failure)
        {
            Tick(32, new Point(1400, 800));
            Tick(90000);
        }
        Counts(2, calls);
        OriginalStillVisible(original);
        Screen.Sentence = Third;
        s.BeginAim();
        s.ReleaseAim(new Point(1600, 840));
        Counts(3, calls + 1);
        Check(View.Labels.Single().Hit.Text == Third, "manual translation did not recover after " + cause);
        Commit(original);
    }

    private static void DelayedTranslation(bool online)
    {
        using var s = Start(200, online);
        Remote.DelayNext = true;
        Tick(200);
        Counts(1, 1);
        Check(View.Labels.Single().Text == "打开文件", "dictionary must not wait on remote translation");
        Screen.Sentence = Next;
        Tick(32, new Point(800, 900));
        Check(Remote.PendingToken.IsCancellationRequested == online, "wrong cancellation behavior");
        Tick(200);
        int paints = View.Paints.Count;
        Remote.Complete!();
        Counts(2, 2);
        Check(View.Paints.Skip(paints).SelectMany(p => p).All(c => c.Text != "译文1"), "late response repainted old text");
        Check(View.Labels.Last().Text == "译文2" && View.Labels.Last().Hit.Text == Next, "current translation stalled");
        Check(s.Calls == (online ? 2 : 0), "remote call counter");
    }

    private static void DelayedRecognition(bool pause)
    {
        using var s = Start();
        Screen.DelayNext = true;
        Tick(200);
        Counts(1, 0);
        Screen.Sentence = Next;
        Tick(32, new Point(-420, 480));
        Tick(200);
        if (pause) s.Toggle();
        Screen.Complete!();
        if (pause)
        {
            Counts(1, 0);
            s.Toggle();
            Tick(500);
        }
        Counts(2, 1);
        Check(Remote.Requests.Single().Single() == Next, "obsolete OCR sent to translator");
        Check(View.Paints.SelectMany(p => p).All(c => View.Region.Contains(c.Hit.Bounds)),
            "obsolete OCR painted at stale coordinates");
    }

    private static void PausedReply()
    {
        using var s = Start();
        Remote.DelayNext = true;
        Tick(200);
        int paints = View.Paints.Count;
        s.Toggle();
        Remote.Complete!();
        Tick(3000);
        Check(View.Paints.Count == paints && View.Opacity == 0, "paused reply drew on the screen");
        s.Toggle();
        Tick(1000);
        Check(View.Labels.Last().Text == "译文1", "paused response lost on resume");
        Counts(1, 1);
        Screen.Sentence = Next;
        Remote.DelayNext = true;
        s.Refresh();
        Counts(2, 2);
        paints = View.Paints.Count;
        s.Dispose();
        Remote.Complete!();
        Check(View.Closed && View.Paints.Count == paints, "reply updated a closed window");
    }

    // Each synthetic read has one dictionary term and one phrase. Check the
    // combined, screen-clipped result without relying on window creation order.
    private static void VisibleBatches(params (int Read, int Reply)[] batches)
    {
        TranslationWindow.FinishFrame();
        var visible = TranslationWindow.VisibleLabels.Select(c => (c.Text, c.Hit.Bounds.Location)).ToList();
        foreach (var (read, reply) in batches)
        {
            var area = Screen.Reads[read - 1];
            Check(visible.Remove(("打开文件", new Point(area.X + 10, area.Y + 12))),
                  $"dictionary label from capture {read} was missing or misplaced");
            Check(visible.Remove(($"译文{reply}", new Point(area.X + 10, area.Y + 46))),
                  $"translation {reply} from capture {read} was missing or misplaced");
        }
        Check(visible.Count == 0, "unexpected stale or duplicate labels: " + string.Join(", ", visible));
    }

    private static void Aim(Session session, Point point, string sentence)
    {
        Screen.Sentence = sentence;
        session.BeginAim();
        cursor = point;
        session.ReleaseAim(point);
    }

    private static void ToggleKeep()
    {
        Check(!new Settings(200).KeepTranslations, "keeping translations should be opt-in");
        using var s = Start();
        Tick(200);
        Aim(s, LeftMonitor, Next);
        VisibleBatches((2, 2));
        Check(s.DetachRetained() == null, "history transferred when keeping was disabled");
        s.SetKeep(true);
        Aim(s, FarRight, Third);
        VisibleBatches((2, 2), (3, 3));
        s.SetKeep(true);
        s.Toggle();
        VisibleBatches();
        s.Toggle();
        VisibleBatches((2, 2), (3, 3));
        Counts(3, 3);
        s.SetKeep(false);
        VisibleBatches((3, 3));
        s.SetKeep(true);
        VisibleBatches((3, 3));
        Aim(s, Center, Fourth);
        VisibleBatches((3, 3), (4, 4));
        s.SetKeep(false);
        VisibleBatches((4, 4));
        Counts(4, 4);
    }

    private static void RetainAcrossScreens()
    {
        using var s = Start(keep: true, fontPercent: 145);
        Tick(200);
        Screen.Sentence = Next;
        Tick(32, LeftMonitor);
        Tick(200);
        VisibleBatches((1, 1), (2, 2));
        Aim(s, FarRight, Third);
        VisibleBatches((1, 1), (2, 2), (3, 3));
        Check(TranslationWindow.Visible.All(w => w.FontPercent == 145),
              "the pointer or a retained overlay ignored the chosen font size");
        // Replace the first screen position without evicting unrelated labels on either screen.
        Aim(s, Center, Fourth);
        VisibleBatches((2, 2), (3, 3), (4, 4));
        Aim(s, new Point(Center.X + 2, Center.Y + 1), Fifth);
        VisibleBatches((2, 2), (3, 3), (5, 5));
        s.Refresh();
        VisibleBatches((2, 2), (3, 3), (6, 5));
        Counts(6, 5);
        s.Toggle();
        VisibleBatches();
        s.Toggle();
        VisibleBatches((2, 2), (3, 3), (6, 5));
        s.SetKeep(false);
        VisibleBatches((6, 5));
        s.Dispose();
        Check(TranslationWindow.Created.All(w => w.Closed), "a retained window survived session disposal");
    }

    private static void EditDisplayDuringTranslation()
    {
        using var s = Start(keep:true);
        Tick(200);
        Aim(s, LeftMonitor, Next);
        VisibleBatches((1,1), (2,2));
        Remote.DelayNext = true;
        Aim(s, FarRight, Third);
        s.EditDisplay(true);
        Remote.Complete!();
        Tick(800,Center);
        Tick(800);
        Counts(3,3);
        VisibleBatches((1,1), (2,2));
        s.SetFontPercent(117);
        s.EditDisplay(false);
        VisibleBatches((1,1), (2,2), (3,3));
        Check(TranslationWindow.Visible.All(w=>w.FontPercent==117), "changing size skipped an active or retained layer");
        s.Clear();
        s.EditDisplay(true);
        s.SetFontPercent(110);
        s.EditDisplay(false);
        Tick(800);
        Tick(800);
        Counts(3,3);
        VisibleBatches();
        Check(s.Paused,"closing display options resumed a cleared session");
    }

    private static void ChangeOrientation()
    {
        using var s=Start(keep:true);
        Tick(200);
        Counts(1,1);
        s.EditDisplay(true);
        cursor=LeftMonitor;
        Screen.Sentence=Next;
        s.SetRecognition(2,true);
        Tick(500);
        Counts(1,1);
        VisibleBatches((1,1));
        s.EditDisplay(false);
        Counts(2,2);
        VisibleBatches((2,2));
        Check(Screen.LastOrientation==2 && Screen.Reads.Last()==Initial, "orientation changed the target instead of the reading direction");
        s.Clear();
        s.EditDisplay(true);
        s.SetRecognition(4,false);
        s.EditDisplay(false);
        Tick(400);
        Counts(2,2);
        VisibleBatches();
        Aim(s,LeftMonitor,Third);
        Counts(3,3);
        Check(Screen.LastOrientation==4,"new direction failed to apply after pause");
        Check(!Screen.LastEnhancement,"disabled enhancement was not applied");
        s.SetRecognition(4,true);
        Counts(4,3);
        Check(Screen.LastEnhancement,"changing only small-text enhancement did not refresh a static frame");
        var lastBox = Screen.Reads.Last();
        s.EditDisplay(true);
        s.SetRecognition(4,true,8);
        Counts(4,3);
        s.EditDisplay(false);
        Counts(5,3);
        Check(Screen.LastScale==8 && Screen.Reads.Last()==lastBox,"zoom changed the pointer target");
        s.SetRecognition(4,true,8);
        Counts(5,3);
        s.SetRecognition(4,true,0);
        Counts(6,3);
        Check(Screen.LastScale==0,"failed to restore automatic OCR after 8x");
    }

    private static void TransferAcrossModes()
    {
        using var pointer = Start(keep: true);
        Tick(200);
        Aim(pointer, LeftMonitor, Next);
        VisibleBatches((1, 1), (2, 2));
        var previous = TranslationWindow.VisibleLabels.ToArray();
        var history = pointer.DetachRetained();
        Check(history?.Count == 4, "mode switch omitted the current pointer translation");
        pointer.Dispose();
        var settings = new Settings(200) { KeepTranslations = true };
        var area = Session.Around(FarRight, new Rectangle(0, 0, 2560, 1440), 480, 320);
        using var fixedSession = new Session(area, settings);
        fixedSession.AttachRetained(history!);
        Screen.Sentence = Third;
        fixedSession.Start();
        TranslationWindow.FinishFrame();
        var all = TranslationWindow.VisibleLabels.ToArray();
        Check(all.Length == 6 && previous.All(all.Contains) && all.Count(c => area.Contains(c.Hit.Bounds)) == 2,
              "switching to a fixed selection lost or duplicated previous batches");
        var nextHistory = fixedSession.DetachRetained();
        Check(nextHistory?.Count == 6, "mode switch omitted the latest fixed selection");
        fixedSession.Dispose();
        using var resumed = new Session(settings, () => cursor);
        resumed.AttachRetained(nextHistory!);
        resumed.Start(beginWithKey: true);
        Aim(resumed, Center, Fourth);
        TranslationWindow.FinishFrame();
        var replaced = TranslationWindow.VisibleLabels.ToArray();
        Check(replaced.Length == 6 && replaced.Any(c => c.Hit.Text == Fourth) &&
              all.Where(c => !Initial.Contains(c.Hit.Bounds)).All(replaced.Contains),
              "a pointer replacement after a mode switch overlapped old text or erased unrelated labels");
        resumed.Clear();
        VisibleBatches();
        Check(resumed.DetachRetained() == null, "cleared history was transferred to another mode");
    }

    private enum PendingStage { Recognition, Online, Offline }

    private static void ClearWhilePending(PendingStage stage)
    {
        using var s = Start(online: stage != PendingStage.Offline, keep: true);
        Tick(200);
        Aim(s, LeftMonitor, Next);
        VisibleBatches((1, 1), (2, 2));
        Screen.DelayNext = stage == PendingStage.Recognition;
        Remote.DelayNext = stage != PendingStage.Recognition;
        Aim(s, FarRight, Third);
        int calls = stage == PendingStage.Recognition ? 2 : 3;
        Counts(3, calls);
        VisibleBatches((1, 1), (2, 2));
        s.Clear();
        Check(s.Paused, "clear did not pause pointer recognition");
        Check(s.DetachRetained() == null, "cleared history stayed attached during a pending request");
        VisibleBatches();
        if (stage == PendingStage.Online)
            Check(Remote.PendingToken.IsCancellationRequested, "clear did not cancel the active online request");
        int paints = TranslationWindow.Created.Sum(w => w.Paints.Count);
        if (stage == PendingStage.Recognition) Screen.Complete!();
        else Remote.Complete!();
        Tick(9000, Center);
        Tick(9000);
        VisibleBatches();
        Counts(3, calls);
        Check(Warnings.Count == 0 && TranslationWindow.Created.Sum(w => w.Paints.Count) == paints,
              "late completion repainted or raised a warning after clear");
        if (stage == PendingStage.Online)
        {
            Screen.Sentence = Fourth;
            s.Refresh();
        }
        else Aim(s, Center, Fourth);
        Check(!s.Paused, "refresh or positioning did not restart a cleared session");
        Counts(4, calls + 1);
        VisibleBatches((4, calls + 1));
    }

    private static void ClearDuringPreview()
    {
        using var s = Start(keep: true);
        Tick(200);
        Aim(s, LeftMonitor, Next);
        // A previous window is still waiting for its compositor callback.
        s.BeginAim();
        s.PreviewAim();
        Tick(400, FarRight);
        s.Clear();
        s.ReleaseAim(FarRight);
        Tick(9000);
        Check(s.Paused, "the key-up of a cancelled preview resumed capture");
        VisibleBatches();
        Counts(2, 2);
        Aim(s, FarRight, Third);
        VisibleBatches((3, 3));
        Counts(3, 3);
    }

    private static void RefreshBeforeClearedCaptureFinishes()
    {
        using var s = Start(keep: true);
        Tick(200);
        Screen.DelayNext = true;
        Aim(s, LeftMonitor, Next);
        s.Clear();
        Screen.Sentence = Third;
        cursor = FarRight;
        s.Refresh(); // explicit request while an obsolete OCR task is still in flight
        Screen.Complete!();
        Counts(3, 2);
        VisibleBatches((3, 2));
        Check(Screen.Reads.Last().Contains(FarRight) && Remote.Requests.Last().Single() == Third,
              "explicit refresh was replaced by the cleared OCR result");
    }

    private static void FindAcrossScreens()
    {
        using var s = Start(keep:true);
        Tick(200);
        Aim(s, LeftMonitor, Next);
        TranslationWindow.FinishFrame();
        s.EditDisplay(true);
        Tick(4000,FarRight);
        var matched = s.Search(" oPEn ");
        Check(matched.Length == 2 && matched.SequenceEqual(s.Search("打开文件")),
            "bilingual search omitted a retained or current label");
        Check(matched[0].Hit.Bounds.Top < matched[1].Hit.Bounds.Top && matched[1].Hit.Bounds.Left < 0,
            "search order or negative monitor coordinates lost");
        Check(s.Search("译文1").Single().Hit.Text.Contains("kite") && s.Search("TRAIN").Single().Text=="译文2",
            "search did not preserve both sides");
        Check(s.Search("  ").Length==0 && s.Search("missing").Length==0,"empty and unknown searches");
        Counts(2,2);
        s.EditDisplay(false);
        s.SetKeep(false);
        Check(s.Search("打开").Length==1 && s.Search("kite").Length==0, "search returned a cached invisible item");
        s.Clear();
        Check(!s.HasCaptions && s.Search("打开").Length==0,"search returned cleared labels");
    }

    private static void EmptyFixedFrame(Rectangle area)
    {
        using var s = StartFixed(area);
        Counts(1, 1);
        VisibleBatches((1, 1));
        Check(TranslationWindow.Visible.All(w => w.FontPercent == 130), "fixed overlay ignored the font size");
        Screen.EmptyNext = true;
        Tick(750);
        Counts(2, 1);
        VisibleBatches((1, 1));
        Screen.EmptyNext = true;
        s.Refresh();
        Counts(3, 1);
        VisibleBatches((1, 1));
        Screen.Sentence = Next;
        Tick(750);
        VisibleBatches((4, 2));
        s.Clear();
        Check(s.Paused, "clear did not pause fixed capture");
        Tick(10000);
        Counts(4, 2);
        VisibleBatches();
        Screen.Sentence = Third;
        s.Refresh();
        Check(!s.Paused, "refresh did not restart fixed capture");
        Counts(5, 3);
        VisibleBatches((5, 3));
        Screen.EmptyNext = true;
        Tick(750);
        VisibleBatches((5, 3));
        s.SetKeep(false);
        VisibleBatches();
    }

    private static TextBoxHit Row(Rectangle area, int n, string text) =>
        new(new Rectangle(area.X + 14, area.Y + 12 + 32*n, 340, 20), text);

    private static Session StartFrames(Rectangle area, TextBoxHit[] frame, bool delayReply = false)
    {
        Reset();
        var s = new Session(area, new Settings(200));
        s.Error += Errors.Add;
        s.Warning += Warnings.Add;
        Screen.Frame = frame;
        Remote.DelayNext = delayReply;
        s.Start();
        Check(Screen.DynamicReads.Single(), "dynamic OCR should default on for a selection or a full monitor");
        return s;
    }

    private static void CaptionsAt(params (TextBoxHit Hit, string Translation)[] expected)
    {
        TranslationWindow.FinishFrame();
        var actual = TranslationWindow.VisibleLabels.ToList();
        foreach (var (hit, text) in expected)
            Check(actual.Remove(new Caption(hit, text)), $"missing or misplaced {text} at {hit.Bounds}");
        Check(actual.Count == 0, "a moved or disappeared label left a stale copy");
    }

    private static void RequestedOnce(Session s, params string[] unique)
    {
        var sent = Remote.Requests.SelectMany(batch => batch).ToArray();
        Check(sent.Length == unique.Length && sent.ToHashSet().SetEquals(unique),
            "a request repeated a source, included a glossary term or missed a new source: " + string.Join(" | ", sent));
        Check(s.Calls == Remote.Requests.Count && Errors.Count == 0 && Warnings.Count == 0,
            "incorrect API counter or unexpected failure during dynamic refresh");
    }

    private static void PartialFrameChanges(Rectangle area)
    {
        var term = Row(area, 0, "Open File");
        var first = Row(area, 1, Next);
        var duplicate = Row(area, 2, " " + Next + " ");
        var stable = Row(area, 3, Third);
        var frame = new[] { term, first, duplicate, stable };
        using var s = StartFrames(area, frame);
        Counts(1, 1);
        RequestedOnce(s, Next, Third);
        CaptionsAt((term, "打开文件"), (first, "译文1.1"), (duplicate, "译文1.1"), (stable, "译文1.2"));
        Tick(750);                            // Exact same OCR list.
        Screen.Frame = frame.ToArray();       // Identical results with a new identity.
        s.Refresh();
        Counts(3, 1);

        var replacement = Row(area, 1, Fourth);
        var repeated = Row(area, 5, Fourth);
        var moved = Row(area, 6, Next);
        Screen.Frame = new[] { term, replacement, stable, repeated, moved };
        Tick(750);
        Counts(4, 2);
        Check(Remote.Requests[1].SequenceEqual(new[] { Fourth }), "unchanged or moved text was sent again");
        CaptionsAt((term, "打开文件"), (replacement, "译文2"), (stable, "译文1.2"),
                   (repeated, "译文2"), (moved, "译文1.1"));
        Screen.Frame = Array.Empty<TextBoxHit>();
        Tick(750);
        CaptionsAt();
        Check(!s.HasCaptions, "empty frame still searchable without retention");
        Screen.Frame = new[] { first, stable, repeated };
        s.Refresh();
        Counts(6, 2);
        RequestedOnce(s, Next, Third, Fourth);
        CaptionsAt((first, "译文1.1"), (stable, "译文1.2"), (repeated, "译文2"));
        Check(Screen.DynamicReads.All(enabled => enabled) && Screen.Reads.All(r => r == area),
            "refresh did not preserve dynamic mode and target");
    }

    private static void DynamicModeSwitch()
    {
        using (var pointer = Start())
        {
            Tick(200);
            pointer.Refresh();
            Counts(2, 1);
            Check(Screen.DynamicReads.All(enabled => !enabled), "pointer mode requested incremental OCR");
        }
        var row = Row(Initial, 0, Next);
        using var s = StartFrames(Initial, new[] { row });
        foreach (bool enabled in new[] { false, true })
        {
            s.EditDisplay(true);
            int before = Screen.Reads.Count;
            s.SetDynamicRefresh(enabled);
            Tick(750);
            Check(Screen.Reads.Count == before, "OCR captured the settings dialog");
            s.EditDisplay(false);
            Check(Screen.Reads.Count == before, "changing dynamic mode forced an extra capture");
            Tick(750);
            Check(Screen.Reads.Count == before + 1 && Screen.DynamicReads.Last() == enabled,
                "live refresh option did not reach the next read");
            CaptionsAt((row, "译文1"));
            RequestedOnce(s, Next);
        }
    }

    private static void FailureKeepsStaticCaptions()
    {
        var stable = Row(Initial, 0, Next);
        var changed = Row(Initial, 1, Third);
        using var s = StartFrames(Initial, new[] { stable });
        Screen.Frame = new[] { stable, changed };
        Remote.FailNext = true;
        Tick(750);
        CaptionsAt((stable, "译文1"));
        Check(Warnings.Count==1 && Errors.Count==0,"failed update discarded the static selection");
        s.EditDisplay(true);
        s.EditDisplay(false);
        Tick(5000);
        Counts(2,2);
        s.Refresh();
        Counts(3,3);
        Check(Remote.Requests[2].SequenceEqual(new[] { Third }),"manual retry repeated a successful translation");
        CaptionsAt((stable, "译文1"), (changed, "译文3"));
        Tick(750);
        Counts(4,3);
    }

    private static void NewFrameDuringRequest()
    {
        var term = Row(Initial, 0, "Open File");
        var first = Row(Initial, 1, Next);
        var gone = Row(Initial, 2, Third);
        using var s = StartFrames(Initial, new[] { term, first, gone }, delayReply: true);
        Tick(750);
        s.Refresh();
        CaptionsAt((term, "打开文件"));
        var moved = Row(Initial, 4, Next);
        var replacement = Row(Initial, 1, Fourth);
        var repeated = Row(Initial, 5, Fourth);
        Screen.Frame = new[] { term, replacement, moved, repeated };
        Tick(750);
        s.SetDynamicRefresh(false);
        s.Refresh();
        Counts(5, 1);
        Check(!Screen.DynamicReads.Last(), "manual refresh did not honor disabled dynamic OCR");
        RequestedOnce(s, Next, Third);
        Check(!Remote.PendingToken.IsCancellationRequested, "a refresh cancelled a reusable pending batch");
        int paints = View.Paints.Count;
        Remote.DelayNext = true;
        Remote.Complete!();
        Counts(5, 2);
        RequestedOnce(s, Next, Third, Fourth);
        CaptionsAt((term, "打开文件"), (moved, "译文1.1"));
        Check(View.Paints.Skip(paints).SelectMany(p=>p).All(c=>c.Hit != first && c.Hit != gone),
            "a slow reply flashed an obsolete label");

        // The first reply included a now-hidden string. It can reappear at
        // another position without a billable request or stale coordinates.
        var back = Row(Initial, 6, Third);
        var changed = Row(Initial, 4, Fifth);
        Screen.Frame = new[] { changed, repeated, back };
        Tick(750);
        s.SetDynamicRefresh(true);
        s.Refresh();
        Counts(7, 2);
        Check(Screen.DynamicReads.Last() && !Remote.PendingToken.IsCancellationRequested,
            "enabling dynamic OCR cancelled a reusable request");
        CaptionsAt((back, "译文1.2"));
        Remote.Complete!();
        Counts(7, 3);
        RequestedOnce(s, Next, Third, Fourth, Fifth);
        CaptionsAt((changed, "译文3"), (repeated, "译文2"), (back, "译文1.2"));
    }

    // Reset once per scenario. The fake disk and request counter survive each
    // session boundary, whereas the screen cache and translation memory do not.
    private static Session CachedSession(TranslationCache storage, Settings settings,
                                         bool pointer, params TextBoxHit[] frame)
    {
        var s = pointer ? new Session(settings, () => cursor, storage)
                        : new Session(Initial, settings, storage);
        s.Error += Errors.Add;
        s.Warning += Warnings.Add;
        s.CacheError += () => cacheErrors++;
        Screen.Frame = frame;
        s.Start();
        if (pointer) Tick(settings.PointerDwellMs);
        return s;
    }

    private static void ReuseAcrossSessions(bool online)
    {
        Reset();
        var storage = new TranslationCache();
        var settings = new Settings(200, online);
        var scope = TranslationCache.Scope(settings);
        var term = Row(Initial, 0, "Open File");
        var first = Row(Initial, 1, Next);
        var again = Row(Initial, 2, " " + Next + " ");
        var moved = Row(Initial, 4, Next);
        var added = Row(Initial, 5, Third);
        using (var s = CachedSession(storage, settings, false, term, first, again))
        {
            Counts(1, 1);
            CaptionsAt((term, "打开文件"), (first, "译文1"), (again, "译文1"));
            Check(s.Calls == (online ? 1 : 0), "wrong API counter for the first session");
            Check(s.LocalHits == 0, "glossary or freshly translated text counted as a persistent hit");
            Check(storage.Entries.Count == 1 && storage.Entries[(scope,Next)] == "译文1",
                "persistence failed to filter glossary and repeated text");
        }
        using (var s = CachedSession(storage, settings, true, moved, again))
        {
            Counts(1, 1);
            CaptionsAt((moved, "译文1"), (again, "译文1"));
            Check(s.Calls == 0, "a persistent hit incurred an API call in pointer mode");
            Check(s.LocalHits == 1, "the same saved text in multiple locations counted twice");
        }
        using (var s = CachedSession(storage, settings, false, added, moved, term))
        {
            Counts(1, 2);
            Check(Remote.Requests[1].SequenceEqual(new[] { Third }), "mixed persistent hit and miss repeated a translation");
            CaptionsAt((added, "译文2"), (moved, "译文1"), (term, "打开文件"));
            Screen.Frame = new[] { added, first };
            Tick(750);
            Check(s.LocalHits == 1, "a memory hit inflated the persistent hit count");
        }
        var other = settings with { Online = !online };
        using (var s = CachedSession(storage, other, false, first))
        {
            Counts(1, 3);
            CaptionsAt((first, "译文3"));
            Check(storage.Entries[(scope,Next)] == "译文1" &&
                  storage.Entries[(TranslationCache.Scope(other),Next)] == "译文3",
                "online and offline engines shared the same persisted result");
        }
    }

    private static void LanguagePairs()
    {
        Reset();
        var storage = new TranslationCache();
        var defaults = new Settings(200) { Language = "en-GB" };
        var file = Row(Initial, 0, "File");
        var ok = Row(Initial, 1, "OK");
        using (var s = CachedSession(storage, defaults, false, file, ok))
        {
            Counts(1, 0);
            CaptionsAt((file, "文件"), (ok, "确定"));
        }

        var traditional = defaults with { TargetLanguage = "zh-Hant" };
        Remote.NextReply = new[] { "檔案", "確定" };
        using (var s = CachedSession(storage, traditional, false, file, ok))
        {
            Counts(1, 1);
            RequestedOnce(s, "File", "OK");
            Check(View.Labels.SequenceEqual(new[] { new Caption(file,"檔案","zh-Hant"), new Caption(ok,"確定","zh-Hant") }),
                "English glossary leaked into a different Chinese script or lost the caption language");
        }
        var japanese = defaults with { TargetLanguage = "ja" };
        Remote.NextReply = new[] { "ファイル" };
        using (var s = CachedSession(storage, japanese, true, file))
        {
            Counts(1, 2);
            Check(s.LocalHits == 0 && View.Labels.Single() == new Caption(file,"ファイル","ja"),
                "the same source in a new target language reused the old caption");
        }
        using (var s = CachedSession(storage, traditional, true, file))
        {
            Counts(1, 2);
            Check(s.LocalHits == 1 && View.Labels.Single() == new Caption(file,"檔案","zh-Hant"),
                "returning to a target language did not restore the right cached caption");
        }
        // French 'file' means queue, not a computer file.
        Remote.NextReply = new[] { "队列" };
        using (var s = CachedSession(storage, defaults with { Language = "fr-FR" }, false, file))
        {
            Counts(1, 3);
            CaptionsAt((file, "队列"));
            Check(Screen.LastLanguage == "fr-FR", "OCR used the wrong source language");
        }
        var chinese = defaults with { Language = "zh-Hans-CN", TargetLanguage = "en" };
        var label = Row(Initial, 0, "恢复出厂设置");
        const string expanded = "Restore factory default settings";
        Remote.NextReply = new[] { expanded };
        using (var s = CachedSession(storage, chinese, false, label))
        {
            Counts(1, 4);
            Check(Screen.LastLanguage == chinese.Language && s.Search("factory").Single() == new Caption(label,expanded,"en"),
                "a longer English translation was dropped or used the wrong language");
        }
        using var reopened = CachedSession(storage, chinese, true, label);
        Counts(1, 4);
        Check(reopened.LocalHits == 1 && View.Labels.Single() == new Caption(label,expanded,"en"),
            "a longer translation was not saved or failed to reopen");
    }

    private static void MixedLanguages()
    {
        Reset();
        var storage = new TranslationCache();
        var auto = new Settings(200) {Language="auto"};
        var en=Row(Initial,0,Next);
        var ja=Row(Initial,1,"ファイルを開く");
        var ko=Row(Initial,2,"저장 중입니다");
        var zh=Row(Initial,3,"已经是中文");
        var term=Row(Initial,4,"Open File");
        var repeated=Row(Initial,5,ja.Text);
        var mixed=Row(Initial,6,"检查 API 设置");
        var traditional=Row(Initial,7,"繁體中文");
        using (var s=CachedSession(storage,auto,false,en,ja,ko,zh,term,repeated,mixed,traditional))
        {
            RequestedOnce(s,en.Text,ja.Text,ko.Text);
            Check(s.Calls==1 && View.Labels.Count(c=>c.Hit.Text==ja.Text)==2 && s.Search("打开文件").Length==1,
                "Mixing languages did not yield one batch, two repeated captions and a local glossary hit");
            Screen.Frame = new[] { zh,term,repeated,ko,en,ja,mixed,traditional };
            Tick(750);
            RequestedOnce(s,en.Text,ja.Text,ko.Text);
            Check(s.Search(zh.Text).Length==0 && s.Search(mixed.Text).Length==0,"Chinese content was overlaid");
        }
        using (var s=CachedSession(storage,auto,true,en,ja,ko,zh))
            Check(s.Calls==0 && s.LocalHits==3,"Pointer did not reuse persisted mixed-language hits");
        using (var s=CachedSession(storage,auto with { Language="ja-JP" },false,ja))
            Check(s.Calls==0 && s.LocalHits==1,"Japanese manual setting did not reuse auto cache");
        using (var s=CachedSession(storage,auto with { Online=false },false,en,ja,ko,zh,term))
            Check(s.Calls==0 && Remote.Requests.Last().SequenceEqual(new[]{Next}) && View.Labels.Length==2,
                "Offline mixed mode should only send English to the local translator");
        using (var s=CachedSession(storage,auto with { TargetLanguage="ko" },false,en,ja,ko,zh))
            Check(Remote.Requests.Last().SequenceEqual(new[]{Next,ja.Text,zh.Text}),
                "Korean target did not skip Korean input, or skipped other source languages");
        using (var s=CachedSession(storage,auto,false,zh,mixed,traditional))
            Check(s.Calls==0 && !s.HasCaptions,"Chinese-only screen triggered a request or caption");
        foreach (bool pointer in new[]{false,true})
        {
            using var s=CachedSession(storage,auto with {KeepTranslations=true},pointer,ja);
            Check(s.HasCaptions && s.Calls==0,"Previously translated foreign label was not reused");
            Screen.Frame=new[]{ja with { Text="已经切换到中文" }};
            s.Refresh();
            Check(!s.HasCaptions && !TranslationWindow.VisibleLabels.Any() && s.Calls==0,
                "A previous caption covered the new Chinese text after a refresh");
        }
    }

    private static void KanjiNeighbours()
    {
        var auto=new Settings(200) { Language="auto", KeepTranslations=true };
        var first=Row(Initial,0,"ファイルを開く");
        var word=Row(Initial,1,"保存");
        var last=Row(Initial,2,"キャンセル");
        var zh=first with { Text="打开文档" };
        var cn=last with { Text="系统设置" };
        var settings=word with { Text="設定" };
        foreach (bool pointer in new[]{false,true})
        {
            Reset();
            var storage=new TranslationCache();
            using (var s=CachedSession(storage,auto,pointer,first,word,last))
            {
                RequestedOnce(s,first.Text,word.Text,last.Text);
                Check(s.Calls==1 && s.Search("保存").Length==1,"Japanese kanji missed in the initial frame");
                Screen.Frame=new[]{zh,word,cn};
                s.Refresh();
                TranslationWindow.FinishFrame();
                Check(!s.HasCaptions && !TranslationWindow.VisibleLabels.Any(),"Retained kanji covered a Chinese label");
                Screen.Frame=new[]{last,word,first};
                s.Refresh();
                Check(s.Calls==1 && s.Search("保存").Length==1,"Reordered Japanese labels requested again");
            }
            using (var s=CachedSession(storage,auto,pointer,zh,word,cn))
                Check(s.Calls==0 && s.LocalHits==0 && !s.HasCaptions,"Japanese disk hit leaked onto Chinese text");
            using (var s=CachedSession(storage,auto,pointer,first,word,last))
                Check(s.Calls==0 && s.LocalHits==3,"Japanese cache missed after reopening");
        }

        Reset();
        var disk=new TranslationCache();
        using (var s=CachedSession(disk,auto,false,first,word))
            RequestedOnce(s,first.Text); // one clue is insufficient for shared spellings
        using (var s=CachedSession(disk,auto,false,first,settings))
            Check(s.Calls==1 && Remote.Requests.Last().SequenceEqual(new[]{"設定"}),"Close menu neighbour ignored");
        using (var s=CachedSession(disk,auto,false,first,settings,cn))
            Check(s.LocalHits==1 && s.Search("設定").Length==0,"Tied evidence should leave the original visible");
        using (var s=CachedSession(disk,auto,false,settings,word))
            Check(s.Calls==0 && s.LocalHits==0,"Guesses cannot become language anchors");
        foreach (var chinese in new[]{"系统设置","打開檔案","已有中文","保存文件","中文測試","检查 API 设置","保存 2"})
            using (var s=CachedSession(disk,auto,false,first,word with {Text=chinese},last))
                Check(s.Search(chinese).Length==0 && Remote.Requests.All(batch=>!batch.Contains(chinese)),
                    "Clear Chinese or mixed text sent as Japanese: "+chinese);
        using (var s=CachedSession(disk,auto,false,first,Row(Initial,8,"設定"),last))
            Check(s.Search("設定").Length==0,"Remote text affected an isolated label");
        using (var s=CachedSession(disk,auto,false,first,word with {Rotation=180},last))
            Check(s.Search("保存").Length==0,"Different reading directions influenced each other");
        foreach (int rotation in new[]{90,270})
        {
            TextBoxHit Turn(TextBoxHit hit) => hit with {
                Rotation=rotation, Bounds=new Rectangle(hit.Bounds.Y+90,Initial.Y,20,160)
            };
            using var s=CachedSession(disk,auto,false,Turn(first),Turn(word),Turn(last));
            Check(s.Search("保存").Single().Hit==Turn(word),"Rotated labels missed");
        }
        using (var s=CachedSession(disk,auto with {TargetLanguage="ja"},false,first,word,last))
            Check(s.Calls==0,"Japanese kanji should be skipped when Japanese is the target");
        using (var s=CachedSession(disk,auto with {Online=false},false,first,word,last))
            Check(!s.HasCaptions && s.Calls==0,"Kanji detection enabled online translation in offline mode");

        Reset();
        var same=new TranslationCache();
        using (var s=CachedSession(same,auto,false,first,settings,last))
        {
            Remote.NextReply=new[]{word.Text};
            Screen.Frame=new[]{first,word,last};
            Tick(750);
            Check(s.Calls==2 && Remote.Requests.Last().SequenceEqual(new[]{word.Text}) &&
                s.Search("設定").Length==0 && s.Search("保存").Length==0,
                "An unchanged translation left the previous caption in place");
        }
        using (var s=CachedSession(same,auto,false,first,word,last))
            Check(s.LocalHits==3 && s.Calls==0 && s.Search("保存").Length==0,"Shared spelling requested again");

        // One source spelling can need two translations for a third language.
        Reset();
        TextBoxHit Right(TextBoxHit hit) => hit with {Bounds=new Rectangle(695,hit.Bounds.Y,80,20)};
        TextBoxHit Left(TextBoxHit hit) => hit with {Bounds=new Rectangle(350,hit.Bounds.Y,80,20)};
        var columns=new[]{Left(first),Left(word),Left(last),Right(zh),Right(word),Right(cn)};
        var english=auto with {TargetLanguage="en"};
        using (var s=CachedSession(disk,english,false,columns))
            Check(s.Calls==1 && Remote.Requests.Single().Count(t=>t=="保存")==2 &&
                s.Search("保存").Select(c=>c.Text).Distinct().Count()==2,"Different sources collapsed across columns");
        using (var s=CachedSession(disk,english,false,columns.Reverse().ToArray()))
            Check(s.Calls==0 && s.LocalHits==6 && s.Search("保存").Select(c=>c.Text).Distinct().Count()==2,
                "Cache confused two different languages for the same text");

        Reset();
        Remote.DelayNext=true;
        using (var s=CachedSession(new TranslationCache(),auto,false,first,word,last))
        {
            Screen.Frame=new[]{zh,word,cn};
            Tick(750);
            Remote.Complete!();
            Check(s.Calls==1 && !s.HasCaptions,"A delayed Japanese response was painted over Chinese text");
            Screen.Frame=new[]{first,word,last};
            Tick(750);
            Check(s.Calls==1 && s.Search("保存").Length==1,"Late result was requested again");
        }
    }

    private static void PersistenceDisabled()
    {
        Reset();
        var storage = new TranslationCache();
        var settings = new Settings(200) { PersistCache = false };
        var scope = TranslationCache.Scope(settings);
        storage.Entries[(scope,Next)] = "旧译文";
        var first = Row(Initial, 0, Next);
        var moved = Row(Initial, 1, Next);
        var added = Row(Initial, 2, Third);
        using var s = CachedSession(storage, settings, false, first);
        Counts(1, 1);
        CaptionsAt((first, "译文1"));
        Screen.Frame = new[] { moved };
        Tick(750);
        Counts(2, 1);
        CaptionsAt((moved, "译文1"));
        Check(storage.Reads == 0 && storage.Writes == 0, "disabled persistence still touched the store");
        s.SetPersistence(true);
        Screen.Frame = new[] { moved, added };
        Tick(750);
        Counts(3, 2);
        CaptionsAt((moved, "译文1"), (added, "译文2"));
        Check(storage.Entries[(scope,Next)] == "旧译文" && storage.Entries[(scope,Third)] == "译文2",
            "enabling persistence backfilled private text or omitted new translations");
        int reads = storage.Reads, writes = storage.Writes;
        s.SetPersistence(false);
        Screen.Frame = new[] { Row(Initial, 3, Fourth) };
        Tick(750);
        Counts(4, 3);
        Check(storage.Reads == reads && storage.Writes == writes, "disabling persistence did not stop storage access");
    }

    private static void ClearPersistentDuringRequest()
    {
        Reset();
        var storage = new TranslationCache();
        var settings = new Settings(200);
        var first = Row(Initial, 0, Next);
        var delayed = Row(Initial, 1, Third);
        var fresh = Row(Initial, 2, Fourth);
        using (var s = CachedSession(storage, settings, false, first))
        {
            Check(storage.Entries.Count == 1, "nothing persisted before clearing");
            Remote.DelayNext = true;
            Screen.Frame = new[] { first, delayed };
            Tick(750);
            Counts(2, 2);
            storage.Clear(); // The UI clears disk only. No session reset.
            Remote.Complete!();
            CaptionsAt((first, "译文1"), (delayed, "译文2"));
            Check(storage.Entries.Count == 0, "late translation repopulated cleared storage");
            Screen.Frame = new[] { delayed, first, fresh };
            Tick(750);
            Counts(3, 3);
            CaptionsAt((first, "译文1"), (delayed, "译文2"), (fresh, "译文3"));
            Check(Remote.Requests[2].SequenceEqual(new[] { Fourth }) &&
                  storage.Entries.Keys.Single().Original == Fourth, "clear damaged memory or blocked future saves");
        }
        using var reopened = CachedSession(storage, settings, true, first, fresh);
        Counts(1, 4);
        CaptionsAt((first, "译文4"), (fresh, "译文3"));
    }

    private static void ChangePersistenceDuringRequest(bool initiallyEnabled, bool finallyEnabled)
    {
        Reset();
        var storage = new TranslationCache();
        var settings = new Settings(200) { PersistCache = initiallyEnabled };
        var first = Row(Initial, 1, Next);
        Remote.DelayNext = true;
        using var s = CachedSession(storage, settings, false, first);
        Counts(1, 1);
        if (initiallyEnabled) s.SetPersistence(false);
        if (finallyEnabled) s.SetPersistence(true);
        Remote.Complete!();
        CaptionsAt((first, "译文1"));
        Check(storage.Writes == 0, "a request straddling disabled persistence wrote a translation");
        Screen.Frame = new[] { first, Row(Initial, 2, Third) };
        Tick(750);
        Counts(2, 2);
        Check(finallyEnabled ? storage.Entries.Keys.Single().Original == Third : storage.Writes == 0,
            "new work ignored the latest persistence preference");
    }

    private static void CacheFailure(bool read)
    {
        Reset();
        var storage = new TranslationCache { FailLookup = read, FailStore = !read };
        var first = Row(Initial, 1, Next);
        using var s = CachedSession(storage, new Settings(200), false, first);
        Check((read ? storage.Reads : storage.Writes) > 0, "the simulated storage failure was not exercised");
        Counts(1, 1);
        CaptionsAt((first, "译文1"));
        Screen.Frame = new[] { first, Row(Initial, 2, Third) };
        Tick(750);
        Counts(2, 2);
        CaptionsAt((first, "译文1"), (Screen.Frame[1], "译文2"));
        Check(cacheErrors == 1, "cache fault was silent or repeatedly notified");
        storage.FailLookup = storage.FailStore = false;
        storage.Clear();
        s.StorageCleared();
        Screen.Frame = new[] { first, Row(Initial, 3, Fourth) };
        Tick(750);
        Counts(3, 3);
        CaptionsAt((first, "译文1"), (Screen.Frame[1], "译文3"));
        Check(cacheErrors == 1 && storage.Entries.Keys.Single().Original == Fourth,
            "storage failed to recover after explicit clearing");
    }

    private static void ApiCompletesDuringLookup()
    {
        Reset();
        var settings = new Settings(200);
        var storage = new TranslationCache();
        storage.Entries[(TranslationCache.Scope(settings),Third)] = "已存译文";
        Remote.DelayNext = true;
        using var s = CachedSession(storage, settings, false, Row(Initial, 0, Next));
        Counts(1, 1);
        var moved = Row(Initial, 4, Next);
        var saved = Row(Initial, 1, Third);
        var fresh = Row(Initial, 2, Fourth);
        storage.DelayLookup = true;
        Screen.Frame = new[] { moved, saved, fresh };
        Tick(750);
        Remote.Complete!();
        Counts(2, 1);
        storage.CompleteLookup!();
        Counts(2, 2);
        Check(s.LocalHits == 1 && Remote.Requests[1].SequenceEqual(new[] { Fourth }),
            "an API response outran the next lookup and billed an already saved line");
        CaptionsAt((moved, "译文1"), (saved, "已存译文"), (fresh, "译文2"));
    }

    private static void DisableDuringLookup()
    {
        Reset();
        var settings = new Settings(200);
        var storage = new TranslationCache { DelayLookup = true };
        storage.Entries[(TranslationCache.Scope(settings),Next)] = "旧译文";
        var row = Row(Initial, 0, Next);
        using var s = CachedSession(storage, settings, false, row);
        Counts(1, 0);
        s.SetPersistence(false);
        storage.CompleteLookup!();
        Counts(1, 1);
        Check(s.LocalHits == 0 && storage.Writes == 0, "late cache read ignored disabled persistence");
        CaptionsAt((row, "译文1"));
    }

    private static void BlankTranslationNotStored()
    {
        Reset();
        var storage = new TranslationCache();
        var settings = new Settings(200);
        var first = Row(Initial, 1, Next);
        Remote.BlankNext = true;
        using (var s = CachedSession(storage, settings, false, first))
        {
            Counts(1, 1);
            CaptionsAt();
            Check(storage.Entries.Count == 0, "blank output was persisted");
        }
        using var retry = CachedSession(storage, settings, false, first);
        Counts(1, 2);
        CaptionsAt((first, "译文2"));
    }

    public static int Main()
    {
        DwellAndDrift(200);
        DwellAndDrift(300);
        LeaveAndReturn();
        ManualAndPause();
        EmptyFirstManualAim();
        PauseDuringDwell();
        Edges();
        CrossingScreenSeam();
        TapAndRecenter(true);
        TapAndRecenter(false);
        HoldAndPreview();
        SupersedeAim(true);
        SupersedeAim(false);
        foreach (var cause in Enum.GetValues<MissingResult>()) PreserveOnMissingResult(cause);
        DelayedTranslation(true);
        DelayedTranslation(false);
        PausedReply();
        DelayedRecognition(false);
        DelayedRecognition(true);
        ToggleKeep();
        RetainAcrossScreens();
        FindAcrossScreens();
        EditDisplayDuringTranslation();
        ChangeOrientation();
        TransferAcrossModes();
        foreach (var stage in Enum.GetValues<PendingStage>()) ClearWhilePending(stage);
        ClearDuringPreview();
        RefreshBeforeClearedCaptureFinishes();
        EmptyFixedFrame(Initial);
        EmptyFixedFrame(new Rectangle(0, 0, 2560, 1440));
        PartialFrameChanges(Initial);
        PartialFrameChanges(new Rectangle(-1080, -100, 1080, 1920));
        DynamicModeSwitch();
        FailureKeepsStaticCaptions();
        NewFrameDuringRequest();
        ReuseAcrossSessions(true);
        ReuseAcrossSessions(false);
        LanguagePairs();
        MixedLanguages();
        KanjiNeighbours();
        PersistenceDisabled();
        ClearPersistentDuringRequest();
        ChangePersistenceDuringRequest(true, false);
        ChangePersistenceDuringRequest(true, true);
        ChangePersistenceDuringRequest(false, true);
        CacheFailure(true);
        CacheFailure(false);
        ApiCompletesDuringLookup();
        DisableDuringLookup();
        BlankTranslationNotStored();
        Console.WriteLine($"Pointer session: {assertions} assertions passed (virtual time, no desktop or network).");
        return 0;
    }
}
