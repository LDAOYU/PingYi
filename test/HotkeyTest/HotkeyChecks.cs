using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PingYi;

internal static class HotkeyChecks
{
    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int msg, nint wp, nint lp);

    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    private static HwndSource MessageSink() => new(new HwndSourceParameters("PingYi keyboard test")
        { ParentWindow = -3, WindowStyle = 0, Width = 1, Height = 1 });
    private static IEnumerable<T> Children<T>(DependencyObject owner)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(owner); i++)
        {
            var child = VisualTreeHelper.GetChild(owner, i);
            if (child is T value) yield return value;
            foreach (var item in Children<T>(child)) yield return item;
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new App();
        app.InitializeComponent();
        UiResources.Apply("zh-Hans");
        Settings.Root = Path.Combine(AppContext.BaseDirectory, "isolated-settings");
        var actions = Enum.GetValues<HotAction>();
        Check(Hotkeys.Actions.Select(a => a.Action).SequenceEqual(actions), "All actions listed");
        Check(Hotkeys.Overlap(HotAction.UiLanguage,HotAction.Orientation) &&
            !Hotkeys.Overlap(HotAction.UiLanguage,HotAction.Language),"UI language shortcut is local to settings");
        Check(Hotkeys.Overlap(HotAction.TargetLanguage,HotAction.Language) &&
            Hotkeys.Overlap(HotAction.SwapLanguages,HotAction.Engine) &&
            !Hotkeys.Overlap(HotAction.SwapLanguages,HotAction.TestApi),
            "Language shortcuts are restricted to the main panel");
        Check(Hotkeys.Actions.All(a => !Hotkeys.Actions.Any(b => a.Action != b.Action &&
            a.Default == b.Default && Hotkeys.Overlap(a.Action,b.Action))) &&
            Hotkeys.Actions.All(a => HotChord.TryParse(a.Default, out var c) && c.ToString() == a.Default),
            "Valid canonical defaults without overlapping shortcuts in the same window");
        Check(!Hotkeys.Overlap(HotAction.FindClose,HotAction.CancelPick) &&
            Hotkeys.Overlap(HotAction.FindClose,HotAction.FindNext) && Hotkeys.Overlap(HotAction.Find,HotAction.FindPrevious),
            "Esc works separately in selection and search, while global shortcuts are reserved");
        Check(Enumerable.Range(1, 24).All(i => HotChord.TryParse("F" + i, out var chord) &&
            chord.Vk == 0x6F+i), "F1-F24");
        Check(HotChord.TryParse("Win + Alt + Shift + Ctrl + 4", out var all) && all.ToString() == "Ctrl+Alt+Shift+Win+4"
            && (int)all.Modifiers == 15 && all.Vk == 0x34, "Modifier mask and canonical order");
        Check(new[] { "Q", "1", "Shift+A", "Shift+Space", "Alt", "Ctrl+Ctrl+E", "Ctrl++A", "F25", "Alt+0x23" }
            .All(shortcut => !HotChord.TryParse(shortcut, out _)), "Reject unmodified text and invalid settings");
        using var source = MessageSink();
        using var second = MessageSink();
        var pressed = new List<HotAction>();
        using var main = new Hotkeys(source.Handle, pressed.Add);
        using var alternative = new Hotkeys(second.Handle, _ => { });
        var config = new Settings { Shortcuts = actions.ToDictionary(a => a, _ => "") };
        var upgraded = new Dictionary<HotAction,string>(config.Shortcuts) { [HotAction.Save] = "F9" };
        upgraded.Remove(HotAction.Clear);
        main.Register(upgraded);
        Check(main.Label(HotAction.Save)=="F9" && main.Label(HotAction.Clear)=="" && main.Errors.ContainsKey(HotAction.Clear),
            "Previously customized shortcuts take precedence over new defaults");
        config.Shortcuts[HotAction.Retarget] = "Ctrl+Alt+Shift+F23";
        config.Shortcuts[HotAction.GetModels] = "F21";
        main.Register(config.Shortcuts);
        var local = new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.F21){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        Check(main.Matches(HotAction.GetModels,local) && !main.Matches(HotAction.TestApi,local), "Local model query shortcut");
        using(var probe=new Hotkeys(second.Handle,_=>{}))
        {
            probe.Register(actions.ToDictionary(a=>a,a=>a==HotAction.Retarget?"F21":""));
            Check(probe.Label(HotAction.Retarget)=="F21","Contextual keys are not registered globally");
        }
        Check(main.Warning == "" && main.VirtualKey(HotAction.Retarget) == 0x86 &&
            main.Label(HotAction.Retarget) == config.Shortcuts[HotAction.Retarget] && main.Label(HotAction.Full) == "",
            "Register test-only chord and leave empty actions disabled");
        // Target only this test's message window. Never send real keyboard input.
        SendMessageW(source.Handle, 0x312, 0x5100 + (int)HotAction.Retarget, (0x86 << 16) | 7);
        source.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Check(pressed.SequenceEqual(new[] { HotAction.Retarget }), "WM_HOTKEY routing");
        alternative.Register(config.Shortcuts);
        Check(alternative.Label(HotAction.Retarget) == "" && alternative.Warning.Contains("F23"),
            "System collision reports key and leaves first registration intact");
        string original = config.Shortcuts[HotAction.Retarget];
        var changed = new Dictionary<HotAction,string>(config.Shortcuts) { [HotAction.Refresh] = original };
        Check(main.TrySave(config, changed).Contains("重复") && main.Label(HotAction.Retarget) == "" &&
            config.Shortcuts[HotAction.Refresh] == "", "Reject duplicate and roll back partial registration");
        var window = new HotkeyWindow(main, config);
        var layout = (FrameworkElement)window.Content;
        layout.Measure(new Size(574, 680));
        layout.Arrange(new Rect(0, 0, 574, 680));
        layout.UpdateLayout();
        if (args.Contains("--preview"))
        {
            var bitmap = new RenderTargetBitmap(574, 680, 96, 96, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, 574, 680));
            bitmap.Render(drawing);
            bitmap.Render(layout);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(AppContext.BaseDirectory, "editor.png"));
            png.Save(file);
        }
        var buttons = Children<Button>(window.Rows).ToArray();
        Check(window.Rows.Items.Count == actions.Length && buttons.Length == actions.Length * 2, "Editor contains record and clear controls per action");
        var record = buttons.First(b => Equals(b.Tag, HotAction.Retarget));
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Note.Text.Contains("录入"), "Start capture");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F24)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(((TextBlock)record.Content).Text.Contains("F24"), "Record F24");
        var clear = buttons.Last(b => Equals(b.Tag, HotAction.Retarget));
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((TextBlock)record.Content).Text == "未设置", "Clear shortcut");
        window.Defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((TextBlock)record.Content).Text == "F8" && config.Shortcuts[HotAction.Retarget] == original, "Restore defaults without mutating original settings");
        window.Close();
        changed[HotAction.Refresh] = "";
        changed[HotAction.Retarget] = "Ctrl+Alt+Shift+F24";
        string path = Settings.Root;
        Settings.Root = Path.Combine(AppContext.BaseDirectory, "HotkeyTest.dll");
        Check(main.TrySave(config, changed) != "" && config.Shortcuts[HotAction.Retarget] == original &&
            main.Label(HotAction.Retarget) == "", "Recoverable storage failure");
        Settings.Root = path;
        Check(main.TrySave(config, changed) == "" && Settings.Load().Shortcuts[HotAction.Retarget] == changed[HotAction.Retarget],
            "Retry save in isolated settings directory");
        main.Dispose();
        alternative.Register(config.Shortcuts);
        Check(alternative.Warning == "", "Dispose releases the key for reuse");
    }
}
