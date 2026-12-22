using System;
using System.Linq;
using System.Windows;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Text.Json;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace PingYi;

internal sealed class Sample : DesktopWindow
{
    public Sample(Area region) : base(region) { }
    protected override void Paint(DrawingContext dc, double scale)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0,0,Region.Width,Region.Height));
        dc.DrawText(Native.Label("New Project", 23, Brushes.Black), new Point(26,20));
        dc.DrawText(Native.Label("Preferences", 23, Brushes.Black), new Point(247,20));
        dc.DrawRectangle(Native.Ink("#122238"),null,new Rect(0,78,Region.Width,84));
        dc.DrawText(Native.Label("Open File", 20, Brushes.White), new Point(30,98));
        dc.DrawText(Native.Label("Cancel", 20, Brushes.White), new Point(300,98));
    }
}
internal static class Program
{
    static int failures;
    private static void Check(bool value, string what)
    {
        Console.WriteLine((value ? "PASS " : "FAIL ") + what);
        if (!value) failures++;
    }
    static async Task TestApi()
    {
        Check(Glossary.Eligible("OK",true) && Glossary.Eligible("FILE",true) &&
            Glossary.Eligible("上一步",false) && !Glossary.Eligible("api key: secret",true) &&
            !Glossary.Eligible("test@example.com",false), "Short menu labels allowed, sensitive text excluded");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new Settings{ Endpoint = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/v1", Model="test", ApiKey="test-only" };
        var action = Remote.TranslateAsync(config,new[] { "Hello", "World" },CancellationToken.None);
        using var socket = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(7));
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        Check((await reader.ReadLineAsync())?.StartsWith("POST /v1/chat/completions ") == true, "URL");
        string? s;
        int len=0;
        bool auth=false;
        while (!string.IsNullOrEmpty(s=await reader.ReadLineAsync()))
        {
            if(s.StartsWith("Content-Length: ")) len=int.Parse(s.Split(' ')[1]);
            if(s=="Authorization: Bearer test-only") auth=true;
        }
        var buf=new char[len];
        await reader.ReadBlockAsync(buf.AsMemory());
        var body=JsonDocument.Parse(new string(buf)).RootElement;
        Check(body.GetProperty("messages")[0].GetProperty("content").GetString()!.Contains("from English to concise Simplified Chinese (zh-Hans)"),
            "Default API translation direction");
        Check(auth && body.GetProperty("messages")[1].GetProperty("content").GetString()=="[\"Hello\",\"World\"]", "API request and auth");
        var resp=JsonSerializer.Serialize(new {choices = new[]{new { message = new {content="[\u0022你好\u0022,\u0022世界\u0022]"}}}});
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {resp.Length}\r\nConnection: close\r\n\r\n"+resp));
        Check((await action).SequenceEqual(new[]{"你好","世界"}),"Batch response");
    }

    static async Task TestModelList()
    {
        var deepSeek = new Settings { ApiKey = "key-for-tests", Model = "" };
        Check(Remote.ModelsUri(deepSeek).AbsoluteUri == "https://api.deepseek.com/models", "DeepSeek root, empty model");
        Check(Remote.ModelsUri(deepSeek with { Endpoint = "https://api.openai.com/" }).AbsoluteUri ==
              "https://api.openai.com/v1/models", "OpenAI root");
        Check(Remote.ModelsUri(deepSeek with { Endpoint = "https://example.org/proxy/v1/chat/completions/" }).AbsolutePath ==
              "/proxy/v1/models", "Preserve custom base path");
        foreach (string address in new[] { "http://example.org/v1", "https://key@example.org", "https://example.org/v1?key=secret", "https://example.org#x" })
        {
            try { Remote.ModelsUri(deepSeek with { Endpoint = address }); Check(false, "Reject unsafe address"); }
            catch (InvalidOperationException) { Check(true, "Reject unsafe address"); }
        }
        try { Remote.ModelsUri(deepSeek with { ApiKey = "" }); Check(false, "Remote key required"); }
        catch (InvalidOperationException) { Check(true, "Remote key required"); }
        try { Remote.Validate(deepSeek); Check(false, "Translate requires model"); }
        catch (InvalidOperationException) { Check(true, "Translate requires model"); }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string origin = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        async Task<string[]> Fetch(string json, int status = 200, string path = "/v1/", bool key = true, bool cancel = false)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var settings = deepSeek with { Endpoint = origin + path, ApiKey = key ? deepSeek.ApiKey : "" };
            var action = Remote.ListModelsAsync(settings, stop.Token);
            using var tcp = await listener.AcceptTcpClientAsync(stop.Token);
            using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line = await reader.ReadLineAsync(stop.Token);
            bool correct = line == (path == "/" ? "GET /models HTTP/1.1" : "GET /v1/models HTTP/1.1");
            bool auth = false;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token)))
            {
                if (line.StartsWith("Authorization:")) auth = true;
                if (line.StartsWith("Authorization:") && line != "Authorization: Bearer key-for-tests") correct = false;
                if (line.StartsWith("Content-Length:") && line != "Content-Length: 0") correct = false;
            }
            Check(correct && auth == key, $"GET models with expected path and auth ({status})");
            if (cancel) stop.Cancel();
            else
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                string extra = status == 302 ? $"Location: {origin}/redirected\r\n" : "";
                var header = $"HTTP/1.1 {status} Test\r\n{extra}Content-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), stop.Token);
                await stream.WriteAsync(bytes, stop.Token);
            }
            return await action;
        }

        var ids = await Fetch("""
            {"object":"list","data":[{"id":"b/model","name":"display name"},{"id":"  a-model "},{"id":"b/model"},
            {"id":"不定模型"},{"id":"key-for-tests"},{"id":"bad\nline"},{"id":" "},null,{},{"id":22}]}
            """, path: "/v1/chat/completions");
        Check(ids.SequenceEqual(new[] { "b/model", "a-model", "不定模型" }), "Model IDs keep order, remove duplicates and invalid values");
        ids = await Fetch("""{"models":["direct-name",{"name":"local-model"}]}""", path: "/", key: false);
        Check(ids.SequenceEqual(new[] { "direct-name", "local-model" }), "Loopback without credentials");
        foreach (var (code, body, phrase) in new[] {
            (401, "key-for-tests", "密钥"), (404, "private", "/v1"), (429, "private", "频繁"),
            (302, "private", "302"), (200, "not-json", "手填"), (200, """{"data":[]}""", "手填") })
        {
            try { await Fetch(body, code); Check(false, $"Catalog failure {code}"); }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(phrase) && !ex.Message.Contains("key-for-tests"), $"Safe catalog error {code}");
            }
        }
        try { await Fetch("", cancel: true); Check(false, "Cancel model request"); }
        catch (OperationCanceledException) { Check(true, "Cancel model request"); }
    }

    static async Task TestScreen(Area monitor)
    {
        var bounds=new Area(monitor.X + monitor.Width/2 - 235,monitor.Y + monitor.Height/2 - 80,470,162);
        var sample=new Sample(bounds);
        var overlay=new TranslationWindow(bounds,1);
        try
        {
            sample.Open();
            await Task.Delay(220);
            Native.DwmFlush();
            Console.WriteLine($"Actual {Native.Physical(sample)}, WPF {sample.ActualWidth}x{sample.ActualHeight} dpi:{VisualTreeHelper.GetDpi(sample).DpiScaleX}"); Check(Native.Physical(sample)==bounds, "Screen physical " + bounds);
            var hits=await ScreenReader.ReadAsync(bounds,"en-US",CancellationToken.None);
            Console.WriteLine(string.Join("  ",hits.Select(h=>h.Text+" "+h.Bounds)));
            Check(hits.Count(h=>Glossary.Lookup(h.Text,out _))>=3, "OCR + glossary");
            var captions = hits.Select(h=>new Caption(h,"测试")).ToArray();
            overlay.Open();
            overlay.Update(captions);
            await Task.Delay(220);
            Native.DwmFlush();
            Console.WriteLine($"Actual {Native.Physical(overlay)}"); Check(Native.Physical(overlay)==bounds,"Overlay physical");
            var target = new WindowInteropHelper(sample).Handle;
            Check(hits.Count>0 && hits.All(h=>Native.WindowFromPoint(new Pixel(h.Bounds.X+h.Bounds.Width/2,h.Bounds.Y+h.Bounds.Height/2))==target),
                "Clicks hit original HWND over actual labels");
            var after=await ScreenReader.ReadAsync(bounds,"en-US",CancellationToken.None);
            Check(overlay.Protected && after.SequenceEqual(hits), "No feedback loop (capture exclusion: " + overlay.Protected + ")");
            var visual = new System.Windows.Media.Imaging.RenderTargetBitmap(bounds.Width,bounds.Height,96,96,PixelFormats.Pbgra32);
            visual.Render(overlay);
            var pixels = new byte[bounds.Width*bounds.Height*4];
            visual.CopyPixels(pixels, bounds.Width*4,0);
            Check(pixels.Count(x=>x!=0)>800,"Label pixels rendered");
        }
        finally { overlay.Close(); sample.Close(); }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.SequenceEqual(new[] { "--api-only" }))
        {
            TestApi().GetAwaiter().GetResult();
            TestModelList().GetAwaiter().GetResult();
            return failures;
        }
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try
            {
                if (args.Length == 5 && args[0] == "--overlay")
                {
                    var box = new Area(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]));
                    var win = new TranslationWindow(box,1);
                    win.Open();
                    win.Update(new[] { new Caption(new TextBoxHit(box,"Open File"),"打开文件") });
                    await Task.Delay(300);
                    Console.WriteLine("READY");
                    await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(6));
                    win.Close();
                    return;
                }
                Check(Glossary.Lookup("Save As...",out var tr)&&tr.StartsWith("另存为"),"Glossary ellipsis");
                Check(!Glossary.Eligible("Credentials: sk-notARealCredential",true),"Key filter");
                Check(Glossary.Eligible("設定",false),"Japanese labels");
                await TestApi();
                await TestModelList();
                if (File.Exists(Offline.PathToProgram))
                {
                    using var model=new Offline();
                    var results=await model.TranslateAsync(new[]{"Your file has been saved successfully.", "The weather is fine today."},CancellationToken.None);
                    Console.WriteLine(string.Join(" | ",results));
                    Check(results.All(t=>t.Any(c=>c>0x4E00)),"Offline first batch");
                    Check((await model.TranslateAsync(new[]{"How are you?"},CancellationToken.None))[0].Any(c=>c>0x4E00),"Offline second batch");
                }
                foreach (var s in Forms.Screen.AllScreens) await TestScreen(s.Bounds);
            }
            catch(Exception e){ Console.WriteLine(e);failures++; }
            finally { app.Shutdown(); }
        };
        app.Run();
        return failures;
    }
}
