using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;

namespace PingYi;
internal sealed class DemoSurface : DesktopWindow
{
    public DemoSurface(Area area) : base(area) {}
    public bool Changed;
    public string? Heading;
    public bool HeadingOnly;
    public BitmapSource? Fixture;
    protected override void Paint(DrawingContext dc,double dpi)
    {
        if (Fixture != null)
        {
            dc.DrawImage(Fixture,new Rect(0,0,Region.Width,Region.Height));
            return;
        }
        dc.DrawRectangle(Native.Ink("#F1F6FC"),null,new Rect(0,0,Region.Width,Region.Height));
        dc.DrawText(Native.Label(Heading ?? (Changed ? "Game Settings" : "Preferences"), 26, Native.Ink("#13243D")), new Point(30,23));
        if (HeadingOnly) return;
        dc.DrawText(Native.Label("Your project has been saved successfully.", 18,Native.Ink("#13243D")), new Point(30,75));
        dc.DrawRoundedRectangle(Native.Ink("#0B626F"),null,new Rect(30,135,208,50),9,9);
        dc.DrawText(Native.Label("Open File", 20, Brushes.White), new Point(82,146));
        dc.DrawRoundedRectangle(Native.Ink("#142A41"),null,new Rect(250,135,190,50),9,9);
        dc.DrawText(Native.Label("Cancel", 20, Brushes.White), new Point(310,146));
    }
}
internal static class Checks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int msg, nint wp, nint lp);
    static int failures;
    static void Assert(bool ok,string msg) { Console.WriteLine((ok?"PASS ":"FAIL ")+msg); if (!ok) failures++; }
    static T Get<T>(object owner,string name) => (T)owner.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(owner)!;
    static void Snap(string name, params Window[] views)
    {
        var w=views[0];
        var dpi=VisualTreeHelper.GetDpi(w);
        var target = new RenderTargetBitmap((int)Math.Round(w.ActualWidth*dpi.DpiScaleX),(int)Math.Round(w.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        foreach(var v in views) target.Render(v);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using var fs=File.Create(Path.Combine("build",name+".png"));
        png.Save(fs);
    }
    // Render only our test windows, including the crop of the monitor-wide search layer.
    static void SnapMatch(Area area,params Window[] views)
    {
        var frame=new DrawingVisual();
        using(var dc=frame.RenderOpen())
        {
            foreach (var window in views)
            {
                var screen=Native.Physical(window);
                var dpi=VisualTreeHelper.GetDpi(window);
                var brush=new VisualBrush(window) {
                    ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect((area.X-screen.X)/dpi.DpiScaleX,(area.Y-screen.Y)/dpi.DpiScaleY,
                        area.Width/dpi.DpiScaleX,area.Height/dpi.DpiScaleY)
                };
                dc.DrawRectangle(brush,null,new Rect(0,0,area.Width,area.Height));
            }
        }
        var bitmap=new RenderTargetBitmap(area.Width,area.Height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(frame);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs=File.Create(Path.Combine("build","search-hit.png"));
        encoder.Save(fs);
    }
    static Task<string> RespondLocal(TcpListener listener,string payload) => RespondLocal(listener,_=>payload);
    static async Task<string> RespondLocal(TcpListener listener,Func<string,string> respond)
    {
        using var tcp=await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        using var stream=tcp.GetStream();
        using var reader=new StreamReader(stream,Encoding.UTF8);
        var line=await reader.ReadLineAsync();
        int len=0;
        while(await reader.ReadLineAsync() is {Length:>0} h)
            if(h.StartsWith("Content-Length: "))len=int.Parse(h.Split(' ')[1]);
        var body=new char[len];
        if(len>0)await reader.ReadBlockAsync(body.AsMemory());
        string payload=respond(new string(body));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n"+payload));
        return line+"\n"+new string(body);
    }
    static async Task TestModels(ApiWindow api)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        Task<string> Respond(string payload) => RespondLocal(listener,payload);
        api.Provider.SelectedIndex=1;
        api.BaseUrl.Text="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1/chat/completions";
        api.Secret.Password="test-key-only";
        var get=Respond(JsonSerializer.Serialize(new{data=new[]{new{id="alpha"},new{id="tiny-chat"},new{id="tiny-chat"}}}));
        api.FetchModels.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert((await get).StartsWith("GET /v1/models "), "Fetch button sends GET to model endpoint");
        for(int i=0;i<60 && !api.Model.IsEnabled;i++)await Task.Delay(50);
        Assert(api.Model.Items.Count==2,"Deduplicated upstream dropdown");
        api.Model.SelectedIndex=1;
        api.Model.IsDropDownOpen=false;
        await Task.Delay(100);
        Assert(api.Model.Text=="tiny-chat","Selected dropdown model");
        Snap("api-selected",api);
        var post=Respond(JsonSerializer.Serialize(new{choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{"保存成功"})}}}}));
        api.Test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var sent=await post;
        Assert(sent.StartsWith("POST /v1/chat/completions ")&&JsonDocument.Parse(sent.Split('\n')[1]).RootElement.GetProperty("model").GetString()=="tiny-chat","Selected model reaches chat request");
        for(int i=0;i<60 && !api.Model.IsEnabled;i++)await Task.Delay(50);
        Assert(api.Info.Text.Contains("保存成功"),"Request response");
        api.Model.Text="typed-model";
        Assert(api.Model.Text=="typed-model","Manual entry");
        api.BaseUrl.Text="http://127.0.0.1:1";
        Assert(api.Model.Items.Count==0 && api.Secret.Password.Length==0,"Invalidate list and key on URL change");
    }

    static async Task TestChineseScreen(Settings settings,TcpListener listener)
    {
        var screen=Forms.Screen.PrimaryScreen!.Bounds;
        var area=new Area(screen.Left+screen.Width/2-135,screen.Top+screen.Height/2-40,270,80);
        var demo=new DemoSurface(area) {Heading="选择文件",HeadingOnly=true};
        demo.Open();
        try
        {
            await Task.Delay(180);
            Native.DwmFlush();
            using var disk=new TranslationCache(Settings.Root);
            var config=settings with { Refresh=0 };
            for (int run=0;run<2;run++)
            {
                using var session=new Session(area,config,disk);
                string? error=null;
                session.Error+=message=>error=message;
                var reply=run==0 ? RespondLocal(listener,JsonSerializer.Serialize(new {
                    choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{"Select File"})}}}
                })) : null;
                session.Start();
                for (int i=0;i<150 && !session.HasCaptions && error==null;i++) await Task.Delay(35);
                Assert(error==null && session.HasCaptions,"Chinese screen translated");
                if (reply!=null)
                {
                    using var document=JsonDocument.Parse((await reply).Split('\n')[1]);
                    var messages=document.RootElement.GetProperty("messages");
                    Assert(messages[0].GetProperty("content").GetString()!.Contains("from Simplified Chinese to concise English (en)") &&
                        JsonSerializer.Deserialize<string[]>(messages[1].GetProperty("content").GetString()!)!.SequenceEqual(new[]{"选择文件"}),
                        "Real Chinese OCR reaches English translation request");
                }
                await Task.Delay(120);
                var caption=session.Search("Select File").Single();
                var hit=caption.Hit.Bounds;
                Assert(caption.TargetLanguage=="en" && session.Calls==1-run && session.LocalHits==run &&
                    !listener.Pending() && Native.WindowFromPoint(new System.Drawing.Point(hit.X+hit.Width/2,hit.Y+hit.Height/2))==
                    new WindowInteropHelper(demo).Handle,"English overlay keeps Chinese button clickable, second run reuses cache");
            }
        }
        finally { demo.Close(); }
    }

    static BitmapImage LoadFixture(string name) => new(new Uri(Path.GetFullPath(Path.Combine("build",name+".png"))));

    static Area CenterFixture(BitmapSource image)
    {
        var bounds=Forms.Screen.PrimaryScreen!.Bounds;
        return new Area(bounds.Left+(bounds.Width-image.PixelWidth)/2,bounds.Top+(bounds.Height-image.PixelHeight)/2,
            image.PixelWidth,image.PixelHeight);
    }

    static async Task SettleMixed(Session session)
    {
        for (int i=0;i<220 && (Get<bool>(session,"reading") || Get<bool>(session,"translating"));i++) await Task.Delay(40);
        await Task.Delay(120);
        Assert(!Get<bool>(session,"reading") && !Get<bool>(session,"translating"),"Mixed OCR completed");
    }

    static async Task TestMixedScreen(Settings settings,TcpListener listener)
    {
        var expected=new Dictionary<string,string> {
            ["설정"]="设置", ["ファイルを開く"]="打开文件", ["파일 열기"]="打开文件", ["バックアップ"]="备份",
            ["저장 중입니다"]="正在保存", ["Automatic backup"]="自动备份", ["저장"]="保存", ["キャンセル"]="取消"
        };
        string[] input=Array.Empty<string>();
        string Answer(string request)
        {
            using var doc=JsonDocument.Parse(request);
            var messages=doc.RootElement.GetProperty("messages");
            Assert(messages[0].GetProperty("content").GetString()!.Contains("each string independently"),
                "Mixed languages share one prompt without a detection request");
            input=JsonSerializer.Deserialize<string[]>(messages[1].GetProperty("content").GetString()!)!;
            var content=JsonSerializer.Serialize(input.Select(s=>expected.GetValueOrDefault(s,"未匹配")));
            return JsonSerializer.Serialize(new { choices=new[]{new{message=new{content}}} });
        }
        var image=LoadFixture("auto-mixed");
        var area=CenterFixture(image);
        var demo=new DemoSurface(area) {Fixture=image};
        demo.Open();
        var root=Path.Combine(Settings.Root,"mixed-cache");
        var config=settings with { Refresh=0 };
        try
        {
            await Task.Delay(180);
            Native.DwmFlush();
            using (var disk=new TranslationCache(root))
            using (var session=new Session(area,config,disk))
            {
                session.Error+=message=>Assert(false,message);
                var reply=RespondLocal(listener,Answer);
                session.Start();
                await reply;
                await SettleMixed(session);
                Console.WriteLine("Mixed OCR request "+string.Join(" | ",input));
                Assert(session.Calls==1 && input.Length==expected.Count && input.ToHashSet().SetEquals(expected.Keys),
                    "Only eight distinct English, Japanese and Korean misses, no Chinese or glossary text");
                var overlay=Application.Current.Windows.OfType<TranslationWindow>().Single();
                var labels=Get<IReadOnlyList<Caption>>(overlay,"labels");
                Assert(labels.Count==12 && labels.Count(c=>c.Text=="云同步")==2 &&
                    labels.Count(c=>c.Hit.Text=="ファイルを開く" && c.Text=="打开文件")==2 &&
                    labels.All(c=>c.Hit.Text is not ("本地文件" or "已经是中文" or "取消")),
                    "Duplicate labels at different places, Chinese originals remain uncovered");
                Snap("auto-overlay",demo,overlay);
                session.Refresh();
                await SettleMixed(session);
                Assert(session.Calls==1 && !listener.Pending(),"Unchanged mixed frame makes no HTTP requests");
                expected["저장 완료"]="保存完成";
                demo.Fixture=LoadFixture("auto-changed");
                demo.InvalidateVisual();
                await Task.Delay(180);
                Native.DwmFlush();
                reply=RespondLocal(listener,Answer);
                session.Refresh();
                await reply;
                await SettleMixed(session);
                Assert(session.Calls==2 && input.SequenceEqual(new[]{"저장 완료"}) && session.Search("保存完成").Length==1,
                    "Only the changed Korean label reaches the second request");
            }
            await Task.Delay(150);
            using var reopened=new TranslationCache(root);
            using var next=new Session(area,config,reopened);
            next.Start();
            await SettleMixed(next);
            Assert(next.Calls==0 && next.LocalHits==8 && !listener.Pending() && next.Search("保存完成").Length==1,
                "Mixed screen reopened with eight unique persistent hits and zero requests");
            foreach (string text in new[]{"ファイルを開く","저장 완료","Automatic backup"})
            {
                var manual=TranslationCache.Scope(config with {Language=MixedText.Source(text)});
                var hits=await reopened.LookupAsync(manual,new[]{text},reopened.Generation);
                Assert(hits.GetValueOrDefault(text)==expected[text],"Mixed cache shared with "+MixedText.Source(text));
            }
        }
        finally { demo.Close(); }
    }

    static async Task TestKanjiContext(Settings settings,TcpListener listener)
    {
        var expected=new Dictionary<string,string> {
            ["プロジェクト"]="项目", ["設定"]="设置", ["ファイルを開く"]="打开文件",
            ["保存"]="存档", ["バックアップ"]="备份", ["キャンセル"]="取消"
        };
        string Answer(string request)
        {
            using var doc=JsonDocument.Parse(request);
            var messages=doc.RootElement.GetProperty("messages");
            var prompt=messages[0].GetProperty("content").GetString()!;
            var input=JsonSerializer.Deserialize<string[]>(messages[1].GetProperty("content").GetString()!)!;
            var kanji=Enumerable.Range(0,input.Length).Where(i=>input[i] is "設定" or "保存").Select(i=>i+1).ToArray();
            Assert(messages.GetArrayLength()==2 && !prompt.Contains("系统设置") && !prompt.Contains("自动备份") &&
                input.Length==expected.Count && input.ToHashSet().SetEquals(expected.Keys) &&
                kanji.Length==2 && prompt.Contains("Japanese kanji at 1-based positions "+string.Join(", ",kanji)),
                "Only six Japanese labels sent, with positional hints for both kanji labels");
            var content=JsonSerializer.Serialize(input.Select(s=>expected.GetValueOrDefault(s,"未匹配")));
            return JsonSerializer.Serialize(new { choices=new[]{new{message=new{content}}} });
        }
        var image=LoadFixture("kanji-context");
        var area=CenterFixture(image);
        var demo=new DemoSurface(area) {Fixture=image};
        var root=Path.Combine(Settings.Root,"kanji-cache");
        var config=settings with { Refresh=0, DynamicRefresh=true, KeepTranslations=true, PersistCache=true };
        async Task Refresh(Session session,BitmapSource frame)
        {
            demo.Fixture=frame;
            demo.InvalidateVisual();
            await Task.Delay(180);
            Native.DwmFlush();
            session.Refresh();
            await SettleMixed(session);
        }
        bool OnlyJapaneseSide(Session session) =>
            session.Search("存档") is [{ Hit.Text:"保存" } save] && save.Hit.Bounds.Right<area.Left+area.Width/2 &&
            session.Search("设置") is [{ Hit.Text:"設定" }];

        demo.Open();
        try
        {
            await Task.Delay(180);
            Native.DwmFlush();
            using (var disk=new TranslationCache(root))
            using (var session=new Session(area,config,disk))
            {
                session.Error+=message=>Assert(false,message);
                var reply=RespondLocal(listener,Answer);
                session.Start();
                await reply;
                await SettleMixed(session);
                var overlay=Application.Current.Windows.OfType<TranslationWindow>().Single();
                var labels=Get<IReadOnlyList<Caption>>(overlay,"labels");
                Assert(session.Calls==1 && !listener.Pending() && labels.Count==expected.Count && OnlyJapaneseSide(session) &&
                    labels.All(c=>c.Hit.Bounds.Right<area.Left+area.Width/2 && expected.GetValueOrDefault(c.Hit.Text)==c.Text),
                    "Same 保存 in two columns, only the Japanese column receives overlays in one request");
                Snap("kanji-overlay",demo,overlay);

                await Refresh(session,LoadFixture("kanji-changed"));
                var current=Get<IReadOnlyList<TextBoxHit>>(session,"current");
                Assert(current.Count(h=>h.Text=="保存")==2 && current.Any(h=>h.Text=="設定") &&
                    !session.HasCaptions && session.Calls==1 && !listener.Pending(),
                    "Chinese neighbors clear retained translations for unchanged kanji without HTTP");
                await Refresh(session,image);
                Assert(OnlyJapaneseSide(session) && session.Calls==1 && !listener.Pending() && session.LocalHits==0,
                    "Returning Japanese neighbors restore the original translations from memory");
                Assert(await disk.CountAsync()==expected.Count,"Six Japanese translations persisted");
            }
            await Task.Delay(150);
            using var reopened=new TranslationCache(root);
            var words=new[]{"設定","保存"};
            var ja=await reopened.LookupAsync(TranslationCache.Scope(config with {Language="ja-JP"}),words,reopened.Generation);
            var zh=await reopened.LookupAsync(TranslationCache.Scope(config with {Language="zh-Hans-CN"}),words,reopened.Generation);
            Assert(words.All(s=>ja.GetValueOrDefault(s)==expected[s]) && zh.Count==0,
                "Contextual kanji cached only in the Japanese source partition");
            using var next=new Session(area,config,reopened);
            next.Start();
            await SettleMixed(next);
            Assert(next.Calls==0 && !listener.Pending() && next.LocalHits==expected.Count && OnlyJapaneseSide(next),
                "Reopened session applies six disk hits only in the Japanese column");
        }
        finally { demo.Close(); }
    }

    static int SourceIndex(MainWindow panel,string code)
    {
        var name=TranslationLanguage.Match(code)!.Name;
        return Array.FindIndex(panel.LanguageList.Items.Cast<string>().ToArray(),
            item=>item==name || item.StartsWith(name+" · ",StringComparison.Ordinal));
    }

    static async Task TestJapaneseMenu(Settings settings,TcpListener listener)
    {
        // Same two labels as the mixed fixture, this time without any kana.
        var menu=new DrawingVisual();
        using (var dc=menu.RenderOpen())
        {
            void Row(string text,int top,Brush ink,Brush background)
            {
                var label=new FormattedText(text,System.Globalization.CultureInfo.GetCultureInfo("ja"),
                    FlowDirection.LeftToRight,CaptionPainter.FontFor("ja"),30,ink,1);
                dc.DrawRectangle(background,null,new Rect(0,top,288,72));
                dc.DrawText(label,new Point(144-label.Width/2,top+36-label.Height/2));
            }
            Row("設定",0,Native.Ink("#142B3D"),Brushes.White);
            Row("保存",72,Brushes.White,Native.Ink("#066C64"));
        }
        var image=new RenderTargetBitmap(288,144,96,96,PixelFormats.Pbgra32);
        image.Render(menu);
        var area=CenterFixture(image);
        var demo=new DemoSurface(area) {Fixture=image};
        demo.Open();
        try
        {
            await Task.Delay(180);
            Native.DwmFlush();
            using (var automatic=new Session(area,settings with {Language="auto",Refresh=0}))
            {
                automatic.Start();
                await SettleMixed(automatic);
                Assert(Get<IReadOnlyList<TextBoxHit>>(automatic,"current").Select(h=>h.Text)
                    .SequenceEqual(new[]{"設定","保存"}) && !automatic.HasCaptions && automatic.Calls==0 && !listener.Pending(),
                    "Without kana clues both kanji labels are recognized and left untouched in automatic mode");
            }
            using var manual=new Session(area,settings with {Refresh=0});
            manual.Error+=message=>Assert(false,message);
            var reply=RespondLocal(listener,request=>
            {
                using var doc=JsonDocument.Parse(request);
                var messages=doc.RootElement.GetProperty("messages");
                var input=JsonSerializer.Deserialize<string[]>(messages[1].GetProperty("content").GetString()!)!;
                Assert(messages[0].GetProperty("content").GetString()!.Contains("from Japanese to concise Simplified Chinese") &&
                    input.SequenceEqual(new[]{"設定","保存"}),"Fixed Japanese sends both isolated kanji in a single batch");
                var content=JsonSerializer.Serialize(new[]{"设置","存档"});
                return JsonSerializer.Serialize(new {choices=new[]{new{message=new{content}}}});
            });
            manual.Start();
            await reply;
            await SettleMixed(manual);
            Assert(manual.Calls==1 && !listener.Pending() && manual.Search("设置") is [{Hit.Text:"設定"}] &&
                manual.Search("存档") is [{Hit.Text:"保存"}],"Fixed Japanese overrides the automatic skip on a pure kanji menu");
        }
        finally { demo.Close(); }
    }

    static async Task TestManualSources(MainWindow panel,TcpListener listener)
    {
        Assert(panel.LanguageList.Items.Count>=TranslationLanguage.Choices.Length+1 &&
            panel.LanguageList.Items[0].ToString()!.Contains("自动识别"),
            "Automatic recognition and all fixed languages share the source picker");
        panel.Original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var source in TranslationLanguage.Choices)
        {
            int index=SourceIndex(panel,source.Tag);
            Assert(index>0,"Manual source listed "+source.Tag);
            if (index<=0) continue;
            var target=TranslationLanguage.Match(source.Tag=="zh-Hans" ? "en" : "zh-Hans")!;
            panel.TargetList.SelectedIndex=Array.IndexOf(TranslationLanguage.Choices,target);
            panel.LanguageList.SelectedIndex=index;
            var saved=Settings.Load();
            Assert(TranslationLanguage.Match(saved.Language)==source && saved.TargetLanguage==target.Tag &&
                saved.Online && panel.SwapButton.IsEnabled && panel.New.Text==source.NewProject &&
                panel.Open.Text==source.OpenFile && panel.Save.Text==source.SaveAs && !listener.Pending(),
                "Manual source saved and previewed without HTTP "+source.Tag);

            var reply=RespondLocal(listener,JsonSerializer.Serialize(new {
                choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{target.NewProject})}}}
            }));
            var result=await Remote.TranslateAsync(saved,new[]{source.NewProject},default);
            using var request=JsonDocument.Parse((await reply).Split('\n')[1]);
            var messages=request.RootElement.GetProperty("messages");
            var prompt=messages[0].GetProperty("content").GetString()!;
            var input=JsonSerializer.Deserialize<string[]>(messages[1].GetProperty("content").GetString()!);
            Assert(prompt.Contains($"from {source.EnglishName} to concise {target.EnglishName} ({target.Tag})") &&
                input is [var text] && text==source.NewProject && result.Single()==target.NewProject,
                "Fixed source and original Unicode text sent to the selected model "+source.Tag);
        }
    }

    static async Task TestLanguages(MainWindow main)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        string root=Settings.Root;
        Settings.Root=Path.Combine(root,"language-test");
        var model=new Settings {
            Custom=true, Model="tiny-polyglot", ApiKey="remember-this-test-only",
            Endpoint="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1"
        };
        model.Save(true);
        MainWindow? panel=null;
        try
        {
            Get<Hotkeys>(main,"keys").Register(Enum.GetValues<HotAction>().ToDictionary(a=>a,_=>""));
            int Target(string code) => Array.FindIndex(TranslationLanguage.Choices,t=>t.Tag==code);
            void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel=new MainWindow();
            panel.Show();
            Assert(panel.EngineList.SelectedIndex==0 && panel.TargetList.SelectedIndex==Target("zh-Hans"),
                "Offline and Simplified Chinese are initial defaults");
            panel.TargetList.SelectedIndex=Target("ja");
            Press(panel.PickButton);
            Assert(panel.IsVisible && panel.Notice.Text.Contains("离线") && !listener.Pending() && !Settings.Load().Online,
                "Unsupported offline pair stays offline and sends no request");
            panel.EngineList.SelectedIndex=1;
            Assert(Settings.Load() is { Online:true,TargetLanguage:"ja",Model:"tiny-polyglot" },
                "Panel selections persist before the first translation");
            panel.Close();
            panel=new MainWindow();
            panel.Show();
            await Task.Delay(180);
            var restored=Get<Settings>(panel,"config");
            Assert(panel.EngineList.SelectedIndex==1 && panel.OnlineName.Text==model.Model &&
                panel.TargetList.SelectedIndex==Target("ja") && panel.Open.Text=="ファイルを開く" &&
                restored.ApiKey==model.ApiKey && !listener.Pending(),"Panel reopens with online model and local Japanese preview, zero startup HTTP");
            Snap("languages",panel);
            var answer=RespondLocal(listener,JsonSerializer.Serialize(new {
                choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{"開く","キャンセル"})}}}
            }));
            var result=await Remote.TranslateAsync(restored,new[]{"Open","Cancel"},default);
            using var doc=JsonDocument.Parse((await answer).Split('\n')[1]);
            var post=doc.RootElement;
            Assert(post.GetProperty("model").GetString()==model.Model &&
                post.GetProperty("messages")[0].GetProperty("content").GetString()!.Contains("from English to concise Japanese (ja)") &&
                result.SequenceEqual(new[]{"開く","キャンセル"}),"Restored model and target are sent on the first request");
            foreach (var language in TranslationLanguage.Choices)
            {
                var response=RespondLocal(listener,JsonSerializer.Serialize(new {
                    choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{language.OpenFile})}}}
                }));
                var local=restored with { Language=language.Tag=="en" ? "zh-Hans-CN" : "en-US",TargetLanguage=language.Tag };
                var example=await Remote.TranslateAsync(local,new[]{language.Tag=="en" ? "打开文件" : "Open File"},default);
                using var request=JsonDocument.Parse((await response).Split('\n')[1]);
                var prompt=request.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
                Assert(prompt.Contains($"to concise {language.EnglishName} ({language.Tag})") &&
                    example.Single()==language.OpenFile,$"Request target and Unicode response {language.Tag}");
            }
            panel.TargetList.SelectedIndex=Target("en");
            Press(panel.PickButton);
            Assert(panel.IsVisible && panel.Notice.Text.Contains("相同") && !listener.Pending(),"Same-language request blocked");
            if (panel.LanguageList.Items.Contains("简体中文"))
            {
                panel.TargetList.SelectedIndex=Target("zh-Hans");
                Press(panel.SwapButton);
                var swapped=Settings.Load();
                Assert(swapped.Language.StartsWith("zh-") && swapped.TargetLanguage=="en" &&
                    panel.Open.Text=="Open File" && swapped.Online,"Swap English and Chinese using installed OCR");
                var reply=RespondLocal(listener,JsonSerializer.Serialize(new {
                    choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{"Open File"})}}}
                }));
                var translated=await Remote.TranslateAsync(swapped,new[]{"打开文件"},default);
                var sent=await reply;
                Assert(sent.Contains("from Simplified Chinese to concise English (en)") && translated.Single()=="Open File",
                    "Chinese to English request follows selection");
                await TestChineseScreen(swapped,listener);
                Press(panel.SwapButton);
            }
            await TestManualSources(panel,listener);
            panel.LanguageList.SelectedIndex=SourceIndex(panel,"fr");
            panel.TargetList.SelectedIndex=Target("ja");
            Press(panel.SwapButton);
            var pair=Settings.Load();
            Assert(TranslationLanguage.Match(pair.Language)?.Tag=="ja" && pair.TargetLanguage=="fr" &&
                panel.New.Text=="新規作成" && panel.Open.Text=="ファイルを開く" && !listener.Pending(),
                "Swap fixed French and Japanese, preserve pure kanji in the original preview");
            panel.TargetList.SelectedIndex=Target("zh-Hans");
            panel.Close();
            panel=new MainWindow();
            panel.Show();
            Press(panel.Original);
            await Task.Delay(150);
            Assert(panel.LanguageList.SelectedIndex==SourceIndex(panel,"ja") &&
                panel.TargetList.SelectedIndex==Target("zh-Hans") && panel.New.Text=="新規作成" &&
                Get<Settings>(panel,"config").Language==pair.Language &&
                panel.OnlineName.Text==model.Model && panel.EngineList.SelectedIndex==1 && !listener.Pending(),
                "Reopening restores fixed Japanese, Chinese target and model without HTTP");
            Snap("source-panel",panel);
            await TestJapaneseMenu(Settings.Load(),listener);
            panel.LanguageList.SelectedIndex=0;
            Press(panel.Original);
            await Task.Delay(150);
            Assert(Settings.Load().Language=="auto" && !panel.SwapButton.IsEnabled &&
                panel.Open.Text=="ファイルを開く" && panel.Privacy.Text.Contains("跳过中文") && !listener.Pending(),
                "Panel saves auto mode, previews mixed text locally, and disables swap");
            Snap("auto-panel",panel);
            await TestMixedScreen(Settings.Load(),listener);
            await TestKanjiContext(Settings.Load(),listener);
            panel.EngineList.SelectedIndex=0;
            panel.Close();
            panel=new MainWindow();
            panel.Show();
            Assert(panel.EngineList.SelectedIndex==0 && panel.OnlineName.Text==model.Model &&
                panel.LanguageList.SelectedIndex==0 && panel.Privacy.Text.Contains("离线只翻译英语") &&
                !listener.Pending(),"Switching back to offline survives restart and keeps the saved model");
        }
        finally
        {
            panel?.Close();
            Settings.Root=root;
            Get<Hotkeys>(main,"keys").Register(Get<Settings>(main,"config").Shortcuts);
        }
    }

    static void TestCatalog()
    {
        var keys=Ui.Keys.ToHashSet(StringComparer.Ordinal);
        var required=Hotkeys.Actions.Select(a=>a.Name).Concat(TranslationLanguage.Choices.Select(l=>l.Name)).ToHashSet();
        string src=Path.GetFullPath("../../../../../src",AppContext.BaseDirectory);
        foreach(var file in Directory.EnumerateFiles(src))
        {
            string? pattern=Path.GetExtension(file) switch {
                ".xaml" => @"\{DynamicResource '?ui\.([^'}]+)'?\}",
                ".cs" => @"Ui\.[TF]\(""([^""]+)""",
                _=>null
            };
            if(pattern==null) continue;
            foreach(Match m in Regex.Matches(File.ReadAllText(file),pattern))
                required.Add(Regex.Unescape(m.Groups[1].Value));
        }
        var missing=required.Except(keys).ToArray();
        Assert(missing.Length==0,"All UI resources exist"+string.Join(", ",missing));
        Assert(Ui.Normalize(null)=="zh-Hans" && Ui.Normalize("invalid")=="zh-Hans",
            "Older and unknown interface preferences use Simplified Chinese");
        string original=Ui.Current;
        try
        {
            foreach(var (tag,_) in Ui.Languages)
            {
                Ui.Select(tag);
                Assert(keys.All(k=>CompositeFormat.Parse(Ui.T(k)).MinimumArgumentCount==
                    CompositeFormat.Parse(k).MinimumArgumentCount),$"Valid format arguments in {tag}");
            }
        }
        finally { Ui.Select(original); }
    }

    static async Task TestUiLanguages(MainWindow previous)
    {
        TestCatalog();
        // Drive the real modal dialogs. ShowDialog runs the queued action after layout.
        static async Task WithDialog<T>(Button opener,Action<T> check) where T : Window
        {
            var ready=opener.Dispatcher.InvokeAsync(() =>
            {
                var form=Application.Current.Windows.OfType<T>().Single();
                try { check(form); }
                finally { if(form.IsVisible) form.Close(); }
            },DispatcherPriority.ApplicationIdle);
            opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ready;
        }

        string root=Settings.Root;
        var original=Get<Settings>(previous,"config");
        var keys=Get<Hotkeys>(previous,"keys");
        MainWindow? main=null;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        try
        {
            keys.Register(Enum.GetValues<HotAction>().ToDictionary(a=>a,_=>""));
            Settings.Root=Path.Combine(root,"ui-languages");
            var initial=new Settings {
                Language="ja-JP",TargetLanguage="en",Online=true,Custom=true,Model="tiny-polyglot",
                Endpoint="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1"
            };
            initial.Save(false);
            main=new MainWindow();
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            int source=main.LanguageList.SelectedIndex,target=main.TargetList.SelectedIndex;
            void Verify(string tag,string action)
            {
                var saved=Settings.Load();
                var commands=Get<Dictionary<HotAction,Forms.ToolStripItem>>(main,"commands");
                Assert(saved.UiLanguage==tag && Ui.Current==tag && main.Title==Ui.T("屏译 · 屏幕汉化")
                    && (tag=="zh-Hans" || main.Title!="屏译 · 屏幕汉化")
                    && Equals(main.Original.Content,Ui.T("原文")) && Equals(main.Translated.Content,Ui.T("译文"))
                    && Get<Forms.NotifyIcon>(main,"tray").Text==Ui.T("屏译 · 单击打开面板")
                    && commands[HotAction.DisplayOptions].Text==Ui.T("译文设置")
                    && commands[HotAction.Pointer].Text==Ui.T("开启鼠标圈"),
                    $"Panel, buttons and tray use {tag} after {action}");
                Assert(TranslationLanguage.Match(saved.Language)?.Tag=="ja" && saved.TargetLanguage=="en"
                    && main.LanguageList.SelectedIndex==source && main.TargetList.SelectedIndex==target
                    && main.LanguageList.SelectedItem is string name && name.StartsWith(Ui.T("日语"),StringComparison.Ordinal)
                    && Equals(main.TargetList.SelectedItem,Ui.T("英语")) && main.Open.Text=="Open File"
                    && saved.Online && saved.Model==initial.Model && main.EngineList.SelectedIndex==1
                    && main.OnlineName.Text==initial.Model && !listener.Pending(),
                    $"Localized language names preserve Japanese to English, model and local preview after {action} ({tag})");
            }

            foreach(string tag in new[]{"en","ja","ko","zh-Hant","zh-Hans"})
            {
                await WithDialog<DisplayWindow>(main.DisplayButton,display=>
                {
                    string before=Ui.Current;
                    Assert(display.Title==Ui.T("译文设置") &&
                        Equals(display.UiLanguageList.SelectedItem,Ui.Languages.Single(l=>l.Tag==before).Name),
                        "Display settings reopen in "+before);
                    Snap("ui-"+before+"-settings",display);
                    display.UiLanguageList.SelectedItem=Ui.Languages.Single(l=>l.Tag==tag).Name;
                    display.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Verify(tag,"save");
                Snap("ui-"+tag,main);
                if(tag=="ja")
                {
                    await WithDialog<DisplayWindow>(main.DisplayButton,display=>display.UiLanguageList.SelectedItem="English");
                    Verify(tag,"cancel");
                    main.Close();
                    UiResources.Apply("zh-Hans");
                    main=new MainWindow();
                    main.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Verify(tag,"restart");
                }
                if(tag!="zh-Hans")
                {
                    await WithDialog<PointerWindow>(main.SettingsButton,w=>Snap("ui-"+tag+"-pointer",w));
                    await WithDialog<ApiWindow>(main.ApiButton,w=>Snap("ui-"+tag+"-api",w));
                    await WithDialog<HotkeyWindow>(main.KeysButton,w=>Snap("ui-"+tag+"-shortcuts",w));
                }
            }
        }
        finally
        {
            main?.Close();
            Settings.Root=root;
            UiResources.Apply(original.UiLanguage);
            keys.Register(original.Shortcuts);
        }
    }

    static async Task TestDynamicApi(Area area,DemoSurface demo)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        string root=Path.Combine(Settings.Root,"local-http-test");
        var settings=new Settings {
            Refresh=0, Online=true, Custom=true, Model="test", Language="en-US",
            Endpoint="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1"
        };
        using var writer=new TranslationCache(root);
        using var session=new Session(area,settings,writer);
        session.Error+=_=>Assert(false,"Dynamic session error");
        var capture=Get<ScreenCache>(session,"capture");
        async Task<string[]> Answer(string translated)
        {
            var raw=await RespondLocal(listener,JsonSerializer.Serialize(new {
                choices=new[]{new{message=new{content=JsonSerializer.Serialize(new[]{translated})}}}
            }));
            using var doc=JsonDocument.Parse(raw.Split('\n')[1]);
            var data=doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString();
            return JsonSerializer.Deserialize<string[]>(data!)!;
        }
        async Task Settle(Session? active=null)
        {
            active ??= session;
            for (int i=0;i<160 && (Get<bool>(active,"reading") || Get<bool>(active,"translating"));i++)
                await Task.Delay(30);
            Assert(!Get<bool>(active,"reading") && !Get<bool>(active,"translating"),"Dynamic session idle");
        }
        async Task RefreshHeading(string title)
        {
            demo.Heading=title;
            demo.InvalidateVisual();
            await Task.Delay(130);
            Native.DwmFlush();
            session.Refresh();
        }
        var first=Answer("项目保存成功");
        session.Start();
        var initial=await first;
        await Settle();
        Assert(initial.Length==1 && initial[0].Contains("project") && session.Calls==1,"Dynamic initial API request excludes glossary");
        var original=session.Search("项目保存成功").Single().Hit;
        session.Refresh();
        await Settle();
        Assert(capture.LastRegions.Count==0 && session.Calls==1,"Dynamic static frame skips OCR and API");
        const string title="The garden gate is open";
        var reply=Answer("花园大门开着");
        await RefreshHeading(title);
        var second=await reply;
        await Settle();
        Assert(second.SequenceEqual(new[]{title}) && session.Calls==2 && session.Search("花园大门").Length==1,
            "Dynamic API receives only the changed heading");
        Assert(capture.LastRegions.Count==1 && capture.LastRegions[0]!=area &&
            ReferenceEquals(original,session.Search("项目保存成功").Single().Hit),"Dynamic crop retains the other translated line");
        await RefreshHeading("Preferences");
        await Settle();
        Assert(session.Search("花园大门").Length==0,"Dynamic replacement retires the old translation");
        await RefreshHeading(title);
        await Settle();
        Assert(session.Calls==2 && !listener.Pending() && session.Search("花园大门").Length==1,
            "Dynamic repeated heading reuses the local translation without another HTTP request");
        session.Dispose();
        writer.Dispose();
        await Task.Delay(100);
        using var disk=new TranslationCache(root);
        Assert(await disk.CountAsync()==2,"Persistent cache contains only accepted API translations");
        using (var secondRun=new Session(area,settings,disk))
        {
            secondRun.Start();
            await Settle(secondRun);
            Assert(secondRun.Calls==0 && !listener.Pending() && secondRun.LocalHits==2 &&
                secondRun.Search("花园大门").Length==1 && secondRun.Search("项目保存成功").Length==1,
                "Persistent cache reopens on the same OCR screen with zero HTTP requests");
            await disk.ClearAsync();
            secondRun.StorageCleared();
            secondRun.Refresh();
            await Settle(secondRun);
            Assert(secondRun.HasCaptions && secondRun.Calls==0 && await disk.CountAsync()==0,
                "Persistent clear keeps the current frame and makes no paid request");
        }
        demo.Heading=null;
        demo.InvalidateVisual();
        await Task.Delay(150);
        using var thirdRun=new Session(area,settings,disk);
        var afterClear=Answer("项目保存成功");
        thirdRun.Start();
        var sentAgain=await afterClear;
        await Settle(thirdRun);
        Assert(thirdRun.Calls==1 && thirdRun.LocalHits==0 && sentAgain.SequenceEqual(initial) &&
            await disk.CountAsync()==1,"Persistent clear allows a fresh request in a new session");
    }

    static async Task TestSmallText(App app)
    {
        var file=Path.GetFullPath(Path.Combine("build","tiny-yahei-dark-11.png"));
        if (!File.Exists(file)) return;
        var image=new BitmapImage(new Uri(file));
        var screen=Forms.Screen.PrimaryScreen!.Bounds;
        var area=new Area(screen.Left+(screen.Width-image.PixelWidth)/2,screen.Top+(screen.Height-image.PixelHeight)/2,
            image.PixelWidth,image.PixelHeight);
        var sample=new DemoSurface(area){Fixture=image};
        sample.Open();
        try
        {
            await Task.Delay(210);
            var cursor = new System.Drawing.Point(area.Left+area.Width/2,area.Top+area.Height/2);
            using var session=new Session(new Settings{PointerWidth=area.Width,PointerHeight=area.Height,
                PointerDwellMs=160,PointerFrame=false},()=>cursor);
            session.Start();
            var overlay=app.Windows.OfType<TranslationWindow>().Single();
            IReadOnlyList<Caption> Labels()=>Get<IReadOnlyList<Caption>>(overlay,"labels");
            for(int i=0;i<80 && Labels().Count<12;i++) await Task.Delay(60);
            await Task.Delay(120);
            var labels=Labels();
            Console.WriteLine("Tiny overlay "+string.Join(" | ",labels.Select(c=>c.Text)));
            Assert(labels.Count>=10 && labels.Any(l=>l.Text=="文件") && labels.Any(l=>l.Text=="打开文件"),
                "Small screen controls translated through the actual pointer session");
            Assert(labels.All(c=>area.Contains(c.Hit.Bounds)) && labels.All(c=>
                CaptionPainter.Fit(c,labels,area,100,Brushes.White).Size is >=7 and <=14),
                "Magnification does not scale up 11px captions or move them out of the selection");
            var fileLabel=labels.FirstOrDefault(c=>c.Text=="文件")?.Hit.Bounds;
            Assert(fileLabel is Area rect && Math.Abs(rect.Left+rect.Width*.5-(cursor.X-110))<3 &&
                Math.Abs(rect.Top+rect.Height*.5-(cursor.Y-52.8))<3 && Native.WindowFromPoint(
                new System.Drawing.Point(cursor.X-110,cursor.Y-53))==new WindowInteropHelper(sample).Handle,
                "Small translated File menu remains centred on the original click target");
            Snap("tiny-overlay",sample,overlay);
            session.EditDisplay(true);
            session.SetRecognition(0,true,8);
            session.EditDisplay(false);
            for(int i=0;i<90 && overlay.IsVisible;i++) await Task.Delay(65);
            await Task.Delay(100);
            var fresh=app.Windows.OfType<TranslationWindow>().Single();
            var zoomed=Get<IReadOnlyList<Caption>>(fresh,"labels");
            Assert(fresh!=overlay && Native.Physical(fresh)==area && zoomed.Count>=9,
                "Changing to 8x in a live pointer session keeps the same physical target");
            Assert(zoomed.All(c=>area.Contains(c.Hit.Bounds) &&
                CaptionPainter.Fit(c,zoomed,area,100,Brushes.White).Size is >=7 and <=14),
                "8x OCR uses the original 11px font scale");
            Assert(zoomed.Any(c=>c.Text=="文件" && c.Hit.Bounds.Contains(cursor.X-110,cursor.Y-53)) &&
                Native.WindowFromPoint(new System.Drawing.Point(cursor.X-110,cursor.Y-53))==
                new WindowInteropHelper(sample).Handle,"8x OCR keeps the original menu click location");
            Snap("tiny-overlay-8x",sample,fresh);
        }
        finally { sample.Close(); }
    }

    static async Task TestSidebars(App app)
    {
        var file=Path.GetFullPath(Path.Combine("build","orientation-compact-20.png"));
        if (!File.Exists(file)) return;
        var image=new BitmapImage(new Uri(file));
        var screen=Forms.Screen.PrimaryScreen!.Bounds;
        var area=new Area(screen.Left+(screen.Width-image.PixelWidth)/2,screen.Top+(screen.Height-image.PixelHeight)/2,
            image.PixelWidth,image.PixelHeight);
        var sample=new DemoSurface(area){Fixture=image};
        sample.Open();
        try
        {
            await Task.Delay(230);
            using var session=new Session(area,new Settings{Refresh=0});
            session.Start();
            var overlay=app.Windows.OfType<TranslationWindow>().Single();
            IReadOnlyList<Caption> Labels()=>Get<IReadOnlyList<Caption>>(overlay,"labels");
            for(int i=0;i<60 && Labels().Count<13;i++) await Task.Delay(60);
            await Task.Delay(130);
            Console.WriteLine("Rotated demo "+string.Join(" | ",Labels().Select(c=>$"{c.Hit.Rotation}° {c.Text}")));
            Assert(Labels().Any(c=>c.Hit.Rotation==90 && c.Text=="设置") &&
                Labels().Any(c=>c.Hit.Rotation==270 && c.Text=="图层") &&
                Labels().Any(c=>c.Hit.Rotation==180 && c.Text=="取消"),"Physical screen capture to multi-direction Chinese captions");
            Assert(Labels().Count>=11 && Labels().All(c=>Native.WindowFromPoint(new System.Drawing.Point(
                c.Hit.Bounds.Left+c.Hit.Bounds.Width/2,c.Hit.Bounds.Top+c.Hit.Bounds.Height/2))==
                new WindowInteropHelper(sample).Handle),"Mouse hits the original control under every rotated caption");
            Snap("direction-overlay",sample,overlay);
            session.EditDisplay(true);
            session.SetRecognition(2,true);
            session.EditDisplay(false);
            for(int i=0;i<50 && Labels().Any(c=>c.Hit.Rotation!=90);i++) await Task.Delay(70);
            Assert(Labels().Count(c=>c.Hit.Rotation==90)>=2 && Labels().All(c=>c.Hit.Rotation==90),
                "Live change of direction triggers a fresh recognition on a static screen");
        }
        finally { sample.Close(); }
    }

    static async Task Test(App app)
    {
        await Task.Delay(450);
        var main=(MainWindow)app.MainWindow;
        Console.WriteLine(main.Title+" "+main.ActualWidth+" "+main.ActualHeight);
        Snap("home",main);
        main.Original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(main.Open.Text=="Open File","Original preview");
        main.Translated.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(main.Open.Text=="打开文件","Chinese preview");
        await TestLanguages(main);
        await TestUiLanguages(main);
        var api=new ApiWindow(new Settings()){Owner=main};
        api.Show();
        await Task.Delay(240);
        Snap("api",api);
        await TestModels(api);
        api.Close();
        var hotkeys=Get<Hotkeys>(main,"keys");
        var disk=Get<TranslationCache>(main,"translations");
        await disk.StoreAsync("test",new Dictionary<string,string>{{"sample","示例"}},disk.Generation);
        var display = new DisplayWindow(new Settings(),"F9",disk){Owner=main};
        display.ContentRendered += async (_,_) =>
        {
            await Task.Delay(130);
            Assert(display.Keep.IsChecked==false && display.FontScale.Value==100,"Default automatic font size and retention off");
            Assert(display.DynamicRefresh.IsChecked==true,"Dynamic recognition on by default");
            Assert(display.PersistCache.IsChecked==true && display.CacheInfo.Text.Contains("1 条"),
                "Persistent cache defaults on and counts stored records");
            display.PersistCache.IsChecked=false;
            display.DynamicRefresh.IsChecked=false;
            display.FontValue.Text="161";
            display.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(display.Result==null && display.Note.IsVisible,"Invalid font scale blocked");
            display.FontScale.Value=130;
            display.OrientationList.SelectedIndex=2;
            Assert(display.SmallScaleList.Items.Count==8 && display.SmallScaleList.SelectedIndex==0,
                "Default OCR scale is automatic with seven manual choices");
            display.SmallScaleList.SelectedIndex=7;
            display.TinyText.IsChecked=false;
            Assert(!display.SmallScaleList.IsEnabled && display.SmallScaleList.SelectedIndex==7,
                "Turning off small-text enhancement preserves the selected 8x scale");
            Assert(display.FontValue.Text=="130","Preview slider updates percentage");
            display.Defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(display.FontValue.Text=="100","Font defaults restored");
            Assert(display.OrientationList.SelectedIndex==0,"Restoring defaults selects automatic four-way recognition");
            Assert(display.TinyText.IsChecked==true,"Restoring defaults enables small-text recognition");
            Assert(display.DynamicRefresh.IsChecked==true,"Restoring defaults enables dynamic recognition");
            Assert(display.PersistCache.IsChecked==true,"Persistent cache preference restored");
            Assert(display.SmallScaleList.SelectedIndex==0 && display.SmallScaleList.IsEnabled,
                "Restoring defaults selects automatic OCR scale");
            display.OrientationList.SelectedIndex=3;
            Assert(display.OrientationHint.Text.Length>0,"Show direction help");
            display.OrientationList.SelectedIndex=0;
            display.Keep.IsChecked=true;
            display.FontValue.Text="100";
            display.SmallScaleList.SelectedIndex=7;
            await Task.Delay(90);
            Snap("display",display);
            void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            display.PersistCache.IsChecked=false;
            Press(display.ClearCache);
            Assert(display.CancelClear.IsVisible && await disk.CountAsync()==1,"Persistent clear requires confirmation");
            Press(display.CancelClear);
            Assert(!display.CancelClear.IsVisible && await disk.CountAsync()==1,"Persistent clear can be cancelled");
            Press(display.ClearCache);
            Press(display.ClearCache);
            for(int i=0;i<60 && !display.ClearCache.IsEnabled;i++) await Task.Delay(30);
            Assert(await disk.CountAsync()==0 && display.CacheInfo.Text.Contains("0 条") && display.CacheNotice.IsVisible,
                "Persistent clear works immediately even with the switch off");
            display.DynamicRefresh.IsChecked=false;
            display.FontValue.Text="120";
            display.OrientationList.SelectedIndex=4;
            display.TinyText.IsChecked=false;
            display.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        display.ShowDialog();
        Assert(!Settings.Load().PersistCache,"Persistent cache disabled preference survives reload");
        Assert(Settings.Load() is {FontPercent:120,KeepTranslations:true,Orientation:4,EnhanceSmallText:false,SmallTextScale:8,DynamicRefresh:false},
            "Saved 8x recognition independently from the caption size");
        var editor=new HotkeyWindow(hotkeys,new Settings()){Owner=main};
        editor.Show();
        await Task.Delay(220);
        Snap("shortcuts",editor);
        editor.Close();
        var options=new PointerWindow(new Settings(),"F8"){Owner=main};
        options.ContentRendered+=async (_,_)=>{
            await Task.Delay(160);
            Snap("pointer-options",options);
            var preview=app.Windows.OfType<PointerPreview>().Single();
            Assert(Native.Physical(preview).Size==new System.Drawing.Size(480,320),"Default actual-size preview");
            Snap("size-preview",preview);
            options.DelayValue.Text = "0";
            options.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(options.Result == null, "Invalid delay blocked");
            options.DelayValue.Text = "0.4";
            options.WidthValue.Text = "566";
            options.HeightValue.Text = "212";
            options.RadiusValue.Text = "17";
            options.AutoMove.IsChecked=false;
            await Task.Delay(180);
            Assert(Native.Physical(preview).Size==new System.Drawing.Size(566,212),"Resize preview in real time");
            options.ShowPreview.IsChecked=false;
            Assert(!preview.IsVisible,"Disable sizing preview");
            options.ShowPreview.IsChecked=true;
            await Task.Delay(150);
            options.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        options.ShowDialog();
        Assert(!app.Windows.OfType<PointerPreview>().Any(),"Cleanup sizing preview");
        Assert(Settings.Load() is {PointerWidth:566,PointerHeight:212,PointerRadius:17,PointerDwellMs:400,PointerAutoMove:false},
            "Pointer dimensions, radius and delay saved");
        main.PointerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(350);
        Assert(Get<Session>(main,"session")?.FollowsPointer==true,"Pointer mode starts");
        main.ReturnHome();
        await Task.Delay(100);
        main.PickButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(400);
        Selection pick=Get<Selection>(main,"picker");
        Assert(pick!=null && !main.IsVisible, "Pick mode");
        foreach(var pane in app.Windows.OfType<SelectorPane>())
        {
            var rect=Native.Physical(pane);
            Assert(Forms.Screen.AllScreens.Any(s=>s.Bounds==rect),"Selector covers "+rect);
        }
        var monitor=Forms.Screen.PrimaryScreen!.Bounds;
        var b=new Area(monitor.Width/2-235,monitor.Height/2-105,470,210);
        var demo = new DemoSurface(b);
        demo.Open();
        pick!.Finish(b);
        await Task.Delay(320);
        var session=Get<Session>(main,"session");
        var overlay=app.Windows.OfType<TranslationWindow>().Single();
        Assert(session != null && !main.IsVisible,"Translation active");
        session!.Toggle();
        await Task.Delay(1100);
        Assert(session.Paused && overlay.Opacity==0, "Paused");
        session.Toggle();
        for (int i=0;i<110;i++) {
            await Task.Delay(120);
            if (Get<IReadOnlyList<Caption>>(overlay,"labels").Count>=4) break;
            if (!overlay.IsVisible) break;
        }
        await Task.Delay(200);
        Console.WriteLine("Errors: "+main.Notice.Text);
        var list=Get<IReadOnlyList<Caption>>(overlay,"labels");
        Console.WriteLine(string.Join(" | ",list.Select(c=>c.Hit.Text+" => "+c.Text)));
        Assert(list.Any(c=>c.Text.Contains("保存")) && list.Any(c=>c.Text=="取消"),"Model and glossary");
        var bar=app.Windows.OfType<Toolbar>().Single();
        Assert(bar.IsVisible && !Native.Physical(bar).IntersectsWith(b),"Toolbar avoids selection");
        Snap("before",demo);
        Snap("after",demo,overlay);
        Snap("bar",bar);
        demo.Changed=true; demo.InvalidateVisual();
        await Task.Delay(1840);
        Assert(Get<IReadOnlyList<Caption>>(overlay,"labels").Any(c=>c.Hit.Text.Contains("Game")),"Auto refresh");
        Assert(ReferenceEquals(list.Single(c=>c.Text=="取消").Hit,session.Search("取消").Single().Hit),
            "Dynamic automatic refresh preserves the original button and translation");
        main.ReturnHome();
        await Task.Delay(150);
        await TestDynamicApi(b,demo);
        await Task.Delay(150);
        var cursor = new System.Drawing.Point(b.X+b.Width/2,b.Y+b.Height/2);
        using(var hover=new Session(new Settings{PointerWidth=470,PointerHeight=210,PointerDwellMs=300},()=>cursor))
        {
            hover.Start();
            var layer=app.Windows.OfType<TranslationWindow>().Single();
            for(int i=0;i<60 && Get<IReadOnlyList<Caption>>(layer,"labels").Count<4;i++)await Task.Delay(100);
            var initial=Get<IReadOnlyList<Caption>>(layer,"labels");
            Snap("pointer-translation",demo,layer);
            Assert(initial.Count>=4,"Real hover OCR, model, and translation");
            cursor.Offset(6,4);
            await Task.Delay(490);
            Assert(ReferenceEquals(initial,Get<IReadOnlyList<Caption>>(layer,"labels")) && Native.Physical(layer)==b, "Overlay unchanged under jitter");
            cursor.Offset(115,49);
            await Task.Delay(440);
            Assert(ReferenceEquals(initial,Get<IReadOnlyList<Caption>>(layer,"labels")) && Native.Physical(layer)==b, "User can move throughout the result");
            var other=Forms.Screen.AllScreens.FirstOrDefault(x=>!x.Primary);
            if(other!=null)
            {
                cursor=other.Bounds.Location;
                await Task.Delay(155);
                var next=app.Windows.OfType<TranslationWindow>().Single(w=>w!=layer);
                Assert(Native.Physical(next)==new Area(cursor,b.Size) && layer.IsVisible, "Preview relocated across displays, old labels remain");
                cursor=new System.Drawing.Point(b.X+250,b.Y+98);
                await Task.Delay(140);
                Assert(!next.IsVisible && layer.IsVisible,"Return to old box cancels dwell");
            }
        }
        cursor=new System.Drawing.Point(b.X+b.Width/2,b.Y+b.Height/2);
        bool keyHeld=true;
        main.ReadPointer=()=>cursor;
        main.IsPressed=vk=>keyHeld && vk==0x86;
        var settings=Get<Settings>(main,"config");
        settings.PointerWidth=470;
        settings.PointerHeight=210;
        var binding=Enum.GetValues<HotAction>().ToDictionary(k=>k,k=>"");
        binding[HotAction.Retarget]="Ctrl+Alt+Shift+F23";
        binding[HotAction.Clear]="Ctrl+Alt+Shift+F22";
        binding[HotAction.Keep]="Ctrl+Alt+Shift+F21";
        binding[HotAction.DisplayOptions]="Ctrl+Alt+Shift+F20";
        binding[HotAction.UiLanguage]="F17";
        binding[HotAction.Save]="F16";
        binding[HotAction.Find]="Ctrl+Alt+Shift+F19";
        binding[HotAction.FindNext]="F18";
        binding[HotAction.FindClose]="Esc";
        hotkeys.Register(binding);
        void PressKey(HotAction action=HotAction.Retarget) => SendMessageW(new WindowInteropHelper(main).Handle,0x312,
            0x5100+(int)action,(hotkeys.VirtualKey(action)<<16)|7);
        PressKey();
        await Task.Delay(440);
        var guide=app.Windows.OfType<TranslationWindow>().Single();
        Assert(Get<bool>(guide,"aiming") && Get<IReadOnlyList<Caption>>(guide,"labels").Count==0,"Holding customized shortcut previews without OCR");
        Snap("key-preview",demo,guide);
        keyHeld=false;
        for(int i=0;i<70 && Get<IReadOnlyList<Caption>>(guide,"labels").Count<4;i++)await Task.Delay(100);
        Assert(Get<IReadOnlyList<Caption>>(guide,"labels").Count>=4 && !Get<bool>(guide,"aiming"),"Key release translates");
        cursor.Offset(12,0);
        PressKey();
        await Task.Delay(610);
        var replaced=app.Windows.OfType<TranslationWindow>().Single();
        Assert(!guide.IsVisible && Native.Physical(replaced).Left==b.Left+12,"Short press inside a frame recenters and replaces");
        var pointerSession=Get<Session>(main,"session");
        var activeLabels=Get<IReadOnlyList<Caption>>(replaced,"labels");
        var tray=Get<Forms.NotifyIcon>(main,"tray");
        bool LabelsPreserved() => replaced.IsVisible && Get<Session>(main,"session")==pointerSession
            && activeLabels.Count>0 && ReferenceEquals(activeLabels,Get<IReadOnlyList<Caption>>(replaced,"labels"));
        PressKey(HotAction.DisplayOptions);
        await Task.Delay(280);
        var live = app.Windows.OfType<DisplayWindow>().Single();
        Assert(live.ClearKey.Text==binding[HotAction.Clear] && replaced.IsVisible,"Open live display settings with custom clear binding");
        live.UiLanguageList.SelectedItem="English";
        live.FontValue.Text="118";
        live.Keep.IsChecked=true;
        live.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(150);
        Assert(LabelsPreserved() && Get<int>(replaced,"fontPercent")==118
            && Settings.Load() is {KeepTranslations:true,FontPercent:118,UiLanguage:"en"}
            && Ui.Current=="en" && tray.Text.StartsWith("PingYi",StringComparison.Ordinal),
            "Changing UI language, font and retention updates the tray and preserves the active captions");
        PressKey(HotAction.DisplayOptions);
        await Task.Delay(280);
        var restore = app.Windows.OfType<DisplayWindow>().Single();
        Assert(restore.Title==Ui.T("译文设置") && restore.Title!="译文设置" && Equals(restore.UiLanguageList.SelectedItem,"English"),
            "Reopened display settings use English");
        void DisplayKey(System.Windows.Input.Key key) => restore.RaiseEvent(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(restore),0,key)
            {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
        for(int i=1;i<Ui.Languages.Length;i++) DisplayKey(System.Windows.Input.Key.F17);
        DisplayKey(System.Windows.Input.Key.F16);
        await Task.Delay(150);
        Assert(!restore.IsVisible && Ui.Current=="zh-Hans" && Settings.Load().UiLanguage=="zh-Hans"
            && tray.Text.StartsWith("屏译",StringComparison.Ordinal) && LabelsPreserved(),
            "Custom shortcuts restore the Chinese interface while keeping the active captions");
        var secondArea = new Area(b.X,b.Bottom+15,b.Width,b.Height);
        var secondDemo = new DemoSurface(secondArea);
        secondDemo.Open();
        cursor=new System.Drawing.Point(secondArea.X+235,secondArea.Y+105);
        await Task.Delay(100);
        PressKey();
        for(int i=0;i<65;i++)
        {
            await Task.Delay(100);
            if (!replaced.IsVisible) break;
        }
        await Task.Delay(140);
        var liveLayers=app.Windows.OfType<TranslationWindow>().Where(w=>w.IsVisible && w.Opacity>0).ToArray();
        var captions=liveLayers.SelectMany(w=>Get<IReadOnlyList<Caption>>(w,"labels")).ToArray();
        Assert(liveLayers.Length==2 && liveLayers.All(w=>Get<int>(w,"fontPercent")==118)
            && captions.Any(c=>b.Contains(c.Hit.Bounds)) && captions.Any(c=>secondArea.Contains(c.Hit.Bounds)),
            "Two translated positions remain visible with the requested scale");
        PressKey(HotAction.Find);
        await Task.Delay(240);
        var search=app.Windows.OfType<FindWindow>().Single();
        search.Query.Text=" cANcel ";
        await Task.Delay(180);
        var mark=app.Windows.OfType<FindOverlay>().Single();
        Assert(search.Count.Text=="1 / 2" && search.Translation.Text=="取消" && b.Contains(mark.Current),
            "Search finds the retained label first and previews the translation");
        search.Query.Text="取消";
        await Task.Delay(130);
        Snap("find",search);
        SnapMatch(b,demo,liveLayers.Single(w=>Get<IReadOnlyList<Caption>>(w,"labels")
            .Any(c=>c.Hit.Bounds==mark.Current)),mark);
        void LocalKey(System.Windows.Input.Key key) => search.RaiseEvent(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(search),0,key)
            {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
        LocalKey(System.Windows.Input.Key.F18);
        await Task.Delay(140);
        var selected=mark.Current;
        Assert(search.Count.Text=="2 / 2" && secondArea.Contains(selected) && !Native.Physical(search).IntersectsWith(selected),
            "Search in Chinese and customized Next jump to the current overlay");
        Assert(Native.WindowFromPoint(new System.Drawing.Point(selected.X+selected.Width/2,selected.Y+selected.Height/2))==
            new WindowInteropHelper(secondDemo).Handle,"Search highlight is click-through");
        search.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(b.Contains(mark.Current),"Find next wraps");
        search.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(mark.Current==selected,"Find previous wraps");
        search.Query.Text="missing";
        Assert(mark.Current.IsEmpty && !search.Next.IsEnabled && search.Count.Text=="未找到","Miss clears highlights");
        search.Query.Text="";
        Assert(search.Count.Text=="" && !search.Previous.IsEnabled,"Empty search resets the preview");
        LocalKey(System.Windows.Input.Key.Escape);
        await Task.Delay(100);
        Assert(!search.IsVisible && !mark.IsVisible && pointerSession.HasCaptions,"Esc closes search and preserves captions");
        PressKey(HotAction.Find);
        await Task.Delay(180);
        app.Windows.OfType<FindWindow>().Single().Query.Text="取消";
        PressKey(HotAction.Clear);
        await Task.Delay(400);
        Assert(pointerSession.Paused && !app.Windows.OfType<TranslationWindow>().Any() && Settings.Load().KeepTranslations &&
            !app.Windows.OfType<FindWindow>().Any() && !app.Windows.OfType<FindOverlay>().Any(),
            "Clear removes active and retained translations, pauses and keeps the preference");
        PressKey();
        for(int i=0;i<65 && !app.Windows.OfType<TranslationWindow>().Any(w=>Get<IReadOnlyList<Caption>>(w,"labels").Count>0);i++)
            await Task.Delay(100);
        Assert(!pointerSession.Paused && app.Windows.OfType<TranslationWindow>().Count()==1,"Retarget after clearing resumes without old layers");
        PressKey(HotAction.Keep);
        await Task.Delay(150);
        Assert(!Settings.Load().KeepTranslations && main.KeepHint.Visibility==Visibility.Collapsed,"Global retention toggle persists");
        main.ReturnHome();
        secondDemo.Close();
        demo.Close();
        await Task.Delay(200);
        await TestSidebars(app);
        await TestSmallText(app);
        Assert(main.IsVisible && app.Windows.Count==1,"Return home");
    }
    [STAThread] public static int Main()
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Settings.Root=Path.Combine(AppContext.BaseDirectory, "test-profile", Guid.NewGuid().ToString("N"));
        var app=new App { InstanceSuffix="Test."+Environment.ProcessId };
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async ()=>
        {
            try { await Test(app); }
            catch (Exception e) { failures++;Console.WriteLine(e); }
            finally { app.Shutdown(); }
        },DispatcherPriority.ApplicationIdle);
        app.Run();
        return failures;
    }
}
