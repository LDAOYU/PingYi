using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Area = System.Drawing.Rectangle;

namespace PingYi;

public partial class MainWindow : Window
{
    private Settings config = Settings.Load();
    private readonly TranslationCache translations = new(Settings.Root);
    private readonly List<string> tags = new();
    private Hotkeys keys = null!;
    private Session? held;
    internal Func<int,bool> IsPressed { get; set; } = key => (Native.GetAsyncKeyState(key) & 0x8000) != 0;
    internal Func<System.Drawing.Point> ReadPointer { get; set; } = () => Forms.Cursor.Position;
    private readonly Dictionary<HotAction,Forms.ToolStripItem> commands = new();
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Forms.ToolStripItem toggle, refresh, stop;
    private readonly System.Drawing.Icon icon;
    private nint hwnd;
    private bool closing, starting, dialog;
    private int generation;
    private Session? session;
    private RetainedCaptions? carried;
    private Selection? picker;
    private Toolbar? toolbar;
    private FindWindow? finder;

    public MainWindow()
    {
        InitializeComponent();
        MaxHeight = Math.Max(400,SystemParameters.WorkArea.Height - 20);
        foreach (var (tag,name) in ScreenReader.Languages())
        {
            if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) continue;
            tags.Add(tag);
            var display = tag.StartsWith("en",StringComparison.OrdinalIgnoreCase) ? "英语" : name;
            LanguageList.Items.Add(display + "  →  简体中文");
        }
        LanguageList.SelectedIndex = tags.Count == 0 ? -1 : Math.Max(0, tags.IndexOf(config.Language));
        LanguageList.SelectionChanged += (_,_) => UpdatePrivacy();
        IntervalList.SelectedIndex = Math.Clamp(config.Refresh,0,3);
        StyleList.SelectedIndex = Math.Clamp(config.Style,0,2);
        UpdateConfigLabels();
        EngineList.SelectedIndex = 0;
        UpdatePrivacy();

        icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        menu = new Forms.ContextMenuStrip();
        Forms.ToolStripItem Add(HotAction action,string title) =>
            commands[action] = menu.Items.Add(title, null, (_,_) => Run(action));
        Add(HotAction.Panel, "打开主面板");
        Add(HotAction.Pick, "重新框选");
        Add(HotAction.Full, "全屏翻译");
        var pointer = Add(HotAction.Pointer, "开启鼠标圈");
        toggle = Add(HotAction.Toggle, "切换原文");
        refresh = Add(HotAction.Refresh, "立即刷新");
        var find = Add(HotAction.Find, "屏上双语查找");
        var keep = (Forms.ToolStripMenuItem)Add(HotAction.Keep, "译文留驻");
        var clear = Add(HotAction.Clear, "清除译文并暂停");
        stop = Add(HotAction.Stop, "结束翻译");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add(HotAction.DisplayOptions, "译文设置");
        Add(HotAction.PointerOptions, "鼠标圈设置");
        Add(HotAction.ApiOptions, "接口设置");
        Add(HotAction.Keys, "快捷键设置");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add(HotAction.Quit, "退出屏译");
        menu.Opening += (_,_) =>
        {
            toggle.Enabled = refresh.Enabled = stop.Enabled = clear.Enabled = session != null;
            find.Enabled = session?.HasCaptions == true && held == null;
            find.Text = finder == null ? "屏上双语查找" : "关闭屏上查找";
            keep.Checked = config.KeepTranslations;
            pointer.Text = session?.FollowsPointer == true ? "关闭鼠标圈" : "开启鼠标圈";
            toggle.Text = session?.Paused == true ? "恢复译文" : "切换原文并暂停";
        };
        tray = new Forms.NotifyIcon { Icon=icon, Visible=true, Text="屏译 · 单击打开面板", ContextMenuStrip=menu };
        tray.MouseClick += (_,e) => { if (e.Button == Forms.MouseButtons.Left) ReturnHome(); };
        SourceInitialized += InitKeys;
        SystemEvents.DisplaySettingsChanged += Changed;
    }

    private void Changed(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (!closing && (session != null || picker != null)) { ReturnHome(); Tell("显示器配置有变，请重新选择翻译范围。"); }
    });

    private void InitKeys(object? sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        keys = new Hotkeys(hwnd, Run);
        keys.Register(config.Shortcuts);
        keys.Bind(this,(HotAction.Language, LanguageList), (HotAction.Engine, EngineList),
            (HotAction.Interval,IntervalList), (HotAction.Background,StyleList));
        ShowKeys();
        if (tags.Count == 0) Tell("未找到外语 OCR。请在 Windows 语言选项里安装英语的文字识别功能。");
    }

    private void ShowKeys()
    {
        string Label(HotAction action, string fallback = "") => keys.Label(action) is {Length:>0} text ? text : fallback;
        PickHint.Text = Label(HotAction.Pick);
        PointerHint.Text = Label(HotAction.Pointer);
        FullHint.Text = Label(HotAction.Full);
        QHint.Visibility = PickHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PointerHint.Visibility = PointerHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FullHint.Visibility = FullHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WHint.Text = Label(HotAction.Toggle, "托盘右键");
        XHint.Text = Label(HotAction.Stop, "托盘单击");
        ClearHint.Text = Label(HotAction.Clear, "托盘右键");
        FindHint.Text = $"{Label(HotAction.Find, "托盘右键")}    翻译后用原文或译文查找屏上位置";
        var target = Label(HotAction.Retarget);
        AimHint.Text = target.Length > 0
            ? $"点按 {target} 以鼠标为中心翻译，长按预览，松开翻译"
            : "可在快捷键设置中绑定“重新定位翻译”";
        foreach (var (action, item) in commands)
            if (item is Forms.ToolStripMenuItem entry) entry.ShortcutKeyDisplayString = Label(action);
        foreach (var (list, action) in new[] {(LanguageList,HotAction.Language),(EngineList,HotAction.Engine),
            (IntervalList,HotAction.Interval),(StyleList,HotAction.Background)})
            list.ToolTip = (Hotkeys.Actions.First(x=>x.Action==action).Name+"  "+Label(action)).TrimEnd();
        foreach (var (btn,action) in new[] {(DisplayButton, HotAction.DisplayOptions), (KeysButton, HotAction.Keys), (ApiButton,HotAction.ApiOptions), (PickButton,HotAction.Pick),
            (FullButton,HotAction.Full), (QuitButton,HotAction.Quit), (SettingsButton,HotAction.PointerOptions), (PointerButton,HotAction.Pointer)})
        {
            btn.ToolTip = Hotkeys.Actions.First(x=>x.Action==action).Name+"  "+Label(action);
        }
        Tell(keys.Warning);
    }

    private void OpenKeys(object sender, RoutedEventArgs e) => EditKeys();
    private void EditKeys()
    {
        if (dialog || closing) return;
        ReadForm();
        dialog = true;
        try { keys.Edit(this,config); ShowKeys(); }
        finally { dialog = false; }
    }

    private void Run(HotAction action)
    {
        if (dialog || closing) return;
        if (action == HotAction.Find)
        {
            if (finder != null) finder.Close();
            else OpenFinder();
            return;
        }
        finder?.Close();
        switch (action)
        {
            case HotAction.Pick: Begin(false); break;
            case HotAction.Full: Begin(true); break;
            case HotAction.Pointer: TogglePointer(); break;
            case HotAction.Retarget:
                if (held != null || starting || picker != null) break;
                if (session?.FollowsPointer == true) WatchRelease(session,Environment.TickCount64);
                else Begin(false, pointer:true, aim:true);
                break;
            case HotAction.Toggle: if (held == null) session?.Toggle(); break;
            case HotAction.Refresh: session?.Refresh(); break;
            case HotAction.Keep: ToggleKeep(); break;
            case HotAction.Clear:
                held = null;
                if (starting || picker != null) ReturnHome();
                else session?.Clear();
                break;
            case HotAction.DisplayOptions: OpenDisplay(this,new RoutedEventArgs()); break;
            case HotAction.Stop:
            case HotAction.Panel: ReturnHome(); break;
            case HotAction.PointerOptions: ReturnHome(); PointerOptions(this,new RoutedEventArgs()); break;
            case HotAction.ApiOptions: ReturnHome(); Configure(); break;
            case HotAction.Keys: ReturnHome(); EditKeys(); break;
            case HotAction.Quit: Close(); break;
        }
    }

    private void OpenFinder()
    {
        if (starting || picker != null || held != null) return;
        if (session is not { HasCaptions: true } active)
        {
            const string hint = "请先翻译一块区域，等译文出现后再查找。";
            if (session == null) Tell(hint);
            else tray.ShowBalloonTip(2400,"屏上查找",hint,Forms.ToolTipIcon.Info);
            return;
        }
        var form = new FindWindow { Owner = this };
        var layers = new Dictionary<Area,FindOverlay>();
        var results = Array.Empty<Caption>();
        int selected = 0;
        void ShowResult()
        {
            var item = results.Length > 0 ? results[selected] : null;
            var bounds = item?.Hit.Bounds ?? Area.Empty;
            form.ShowMatch(item == null ? 0 : selected+1,results.Length,item?.Hit.Text ?? "",item?.Text ?? "");
            foreach (var screen in Forms.Screen.AllScreens)
            {
                var region = screen.Bounds;
                if (!layers.TryGetValue(region,out var layer))
                {
                    if (!results.Any(c => c.Hit.Bounds.IntersectsWith(region))) continue;
                    layer = new FindOverlay(region);
                    layers.Add(region,layer);
                    layer.Open();
                }
                layer.Mark(results,bounds);
            }
            if (item != null) form.Avoid(Area.Inflate(bounds,12,12));
        }
        keys.Bind(form,(HotAction.FindNext,form.Next),(HotAction.FindPrevious,form.Previous),
            (HotAction.FindClose,form.CloseButton));
        form.QueryChanged += query => { results = active.Search(query); selected = 0; ShowResult(); };
        form.Step += delta =>
        {
            if (results.Length == 0) return;
            selected = (selected + delta + results.Length) % results.Length;
            ShowResult();
        };
        form.Closed += (_,_) =>
        {
            finder = null;
            foreach (var layer in layers.Values) layer.Close();
            if (!closing && session == active) active.EditDisplay(false);
        };
        active.EditDisplay(true);
        finder = form;
        form.Show();
        form.Activate();
    }

    private async void WatchRelease(Session active, long downAt)
    {
        var vk = keys.VirtualKey(HotAction.Retarget);
        held = active;
        try
        {
            active.BeginAim();
            while (held == active && session == active && IsPressed(vk))
            {
                if (Environment.TickCount64 - downAt >= 230) active.PreviewAim();
                await Task.Delay(16);
            }
            if (held == active && session == active) active.ReleaseAim(ReadPointer());
        }
        catch (Exception) { if (session == active) { ReturnHome(); Tell("重新定位失败，请重试。"); } }
        finally { if (held == active) held = null; }
    }

    private void Drag(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Quit(object sender, RoutedEventArgs e) => Close();
    private void Tell(string message) { Notice.Text = message; Notice.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
    private void Pick(object sender, RoutedEventArgs e) => Begin(false);
    private void Whole(object sender, RoutedEventArgs e) => Begin(true);
    private void Follow(object sender, RoutedEventArgs e) => TogglePointer();
    private void TogglePointer()
    {
        if (session?.FollowsPointer == true) ReturnHome();
        else Begin(false, pointer:true);
    }
    private void UpdateConfigLabels()
    {
        OnlineName.Text = !config.Custom && config.Model == "deepseek-flash" ? "DeepSeek Flash" : config.Model;
        OnlineChoice.ToolTip = OnlineName.ToolTip = config.Model;
        PointerSummary.Text = $"{config.PointerWidth} × {config.PointerHeight} 像素  ·  " +
            (config.PointerAutoMove ? $"停稳 {config.PointerDwellMs/1000d:0.0} 秒" : "手动移框");
        PointerSummary.ToolTip = $"防抖半径 {config.PointerRadius} 像素，翻译后可在框内自由移动";
        KeepHint.Visibility = config.KeepTranslations ? Visibility.Visible : Visibility.Collapsed;
        RefreshTitle.Text = config.DynamicRefresh ? "框选与全屏刷新 · 动态识别" : "框选与全屏刷新";
        DisplayButton.Foreground = Native.Ink(config.KeepTranslations ? "#007D70" : "#425661");
    }

    private void ToggleKeep()
    {
        if (starting || picker != null) return;
        ReadForm();
        var next = config with { KeepTranslations = !config.KeepTranslations };
        try { next.Save(next.SavedKey.Length > 0); }
        catch
        {
            const string message = "无法保存留驻设置，请检查用户文件夹写入权限。";
            if (session == null) Tell(message);
            else tray.ShowBalloonTip(3000,"屏译",message,Forms.ToolTipIcon.Warning);
            return;
        }
        config = next;
        session?.SetKeep(config.KeepTranslations);
        UpdateConfigLabels();
    }

    private void OpenDisplay(object sender, RoutedEventArgs e)
    {
        if (dialog || closing || starting || picker != null || held != null) return;
        ReadForm();
        dialog = true;
        var active = session;
        active?.EditDisplay(true);
        try
        {
            var form = new DisplayWindow(config,keys.Label(HotAction.Clear),translations) { Owner=this, Topmost=active!=null };
            if (active != null) form.CacheCleared += active.StorageCleared;
            if (active != null) form.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            keys.Bind(form,(HotAction.Orientation,form.OrientationList),(HotAction.TinyText,form.TinyText),
                (HotAction.SmallScale,form.SmallScaleList),(HotAction.DynamicRefresh,form.DynamicRefresh),
                (HotAction.PersistCache,form.PersistCache),(HotAction.ClearCache,form.ClearCache),
                (HotAction.Keep,form.Keep),
                (HotAction.Defaults,form.Defaults),(HotAction.Save,form.Apply));
            if (form.ShowDialog() == true && form.Result != null)
            {
                config = form.Result;
                active?.SetKeep(config.KeepTranslations);
                active?.SetFontPercent(config.FontPercent);
                active?.SetDynamicRefresh(config.DynamicRefresh);
                active?.SetPersistence(config.PersistCache);
                active?.SetRecognition(config.Orientation,config.EnhanceSmallText,config.SmallTextScale);
                UpdateConfigLabels();
                UpdatePrivacy();
            }
        }
        finally
        {
            dialog = false;
            active?.EditDisplay(false);
        }
    }

    private void PointerOptions(object sender, RoutedEventArgs e)
    {
        if (dialog || closing) return;
        ReadForm();
        dialog = true;
        try
        {
            var form = new PointerWindow(config,keys.Label(HotAction.Retarget)) { Owner=this };
            keys.Bind(form,(HotAction.ShowSize,form.ShowPreview),(HotAction.Automatic,form.AutoMove),
                (HotAction.Frame,form.Frame),(HotAction.Defaults,form.Defaults),(HotAction.Save,form.Apply));
            if (form.ShowDialog() == true && form.Result != null)
            {
                config = form.Result;
                UpdateConfigLabels();
            }
        }
        finally { dialog = false; }
    }
    private void EngineChanged(object sender, SelectionChangedEventArgs e) => UpdatePrivacy();
    private void UpdatePrivacy()
    {
        if (Privacy == null) return;
        bool online = EngineList.SelectedIndex == 1;
        PrivacyIcon.Text = online ? "\uE774" : "\uE72E";
        PrivacyIcon.Foreground = online ? Native.Ink("#AB6518") : Native.Ink("#007D70");
        Privacy.Text = (online
            ? "未命中词典和缓存的文字会发送至所选接口，可能产生费用。"
            : "截图和文字均在本机处理。") +
            (config.PersistCache ? "译文加密缓存在本机，可在译文设置中关闭或清空。" : "本地翻译缓存已关闭。");
    }

    private void DemoToggle(object sender, RoutedEventArgs e)
    {
        bool zh = sender == Chinese;
        New.Text = zh ? "新建项目" : "New Project";
        Open.Text = zh ? "打开文件" : "Open File";
        Save.Text = zh ? "另存为" : "Save As";
        foreach (var b in new[]{Original,Chinese})
        {
            b.Background = b == sender ? Native.Ink("#8CEFD6") : Brushes.Transparent;
            b.Foreground = Native.Ink(b == sender ? "#073B33" : "#BDCFD7");
            b.FontWeight = b == sender ? FontWeights.SemiBold : FontWeights.Normal;
        }
        DemoText.Text = zh ? "点击译文试试，鼠标会点到下方的原按钮" : "切到译文后，原来的按钮仍可点击";
    }
    private void DemoClick(object sender, RoutedEventArgs e) => DemoText.Text = $"已点中原按钮「{((Button)sender).Tag}」";
    private void OpenConfig(object sender, RoutedEventArgs e) => Configure();
    private void ReadForm()
    {
        if (LanguageList.SelectedIndex >= 0) config.Language = tags[LanguageList.SelectedIndex];
        config.Style = StyleList.SelectedIndex;
        config.Refresh = IntervalList.SelectedIndex;
        config.Online = EngineList.SelectedIndex == 1;
    }
    private bool Configure()
    {
        if (dialog || closing) return false;
        ReadForm();
        dialog = true;
        try
        {
            var form = new ApiWindow(config) { Owner=this };
            keys.Bind(form,(HotAction.GetModels,form.FetchModels),(HotAction.TestApi,form.Test),(HotAction.Save,form.Apply));
            if (form.ShowDialog() != true || form.Result == null) return false;
            config = form.Result;
            UpdateConfigLabels();
            EngineList.SelectedIndex = 1;
            UpdatePrivacy();
            Tell("");
            return true;
        }
        finally { dialog = false; }
    }

    private async void Begin(bool whole, bool pointer = false, bool aim = false)
    {
        if (starting || closing || picker != null || dialog) return;
        long downAt = Environment.TickCount64;
        if (tags.Count == 0) { ReturnHome(); Tell("请先安装 Windows 英语 OCR 语言包。"); return; }
        ReadForm();
        if (!config.Online && !config.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase))
        {
            ReturnHome();
            Tell("本地模型支持英语。其他识别语言请选用在线翻译引擎。");
            return;
        }
        if (config.Online)
        {
            try { Remote.Validate(config); }
            catch { ReturnHome(); if (!Configure()) return; }
        }
        try { config.Save(config.SavedKey.Length > 0); }
        catch { Tell("无法写入本地设置，下次启动需重新选择。"); }
        var history = session?.DetachRetained();
        EndSession();
        carried = history;
        starting = true;
        int id = ++generation;
        Hide();
        await Task.Delay(150);
        if (id != generation || closing) return;
        starting = false;
        try
        {
            if (pointer)
            {
                var active = new Session(config, ReadPointer, translations);
                Launch(active, null, aim);
                if (session == active && aim) WatchRelease(active,downAt);
            }
            else if (whole && Forms.Screen.AllScreens.Length == 1) Selected(Forms.Screen.AllScreens[0].Bounds);
            else
            {
                picker = new Selection
                {
                    CancelKey = e => keys.Matches(HotAction.CancelPick,e),
                    CancelLabel = keys.Label(HotAction.CancelPick)
                };
                picker.Begin(whole, Selected);
            }
        }
        catch { ReturnHome(); Tell("无法打开框选窗口，请检查显示器配置。"); }
    }

    private async void Selected(Area? chosen)
    {
        picker = null;
        if (closing) return;
        if (chosen is not { } area) { ReturnHome(); return; }
        int id = ++generation;
        starting = true;
        await Task.Delay(160);
        if (id != generation || closing) return;
        starting = false;
        Launch(new Session(area,config,translations), area);
    }

    private void Launch(Session active, Area? area, bool aiming = false)
    {
        try
        {
            Native.DwmFlush();
            session = active;
            if (carried != null) { active.AttachRetained(carried); carried = null; }
            if (area is { } bounds) toolbar = Toolbar.TryOpen(bounds,
                () => Run(HotAction.Toggle), () => Run(HotAction.Refresh), ReturnHome);
            active.Status += text =>
            {
                if (session != active) return;
                toolbar?.Status(text,active.Paused);
                tray.Text = (active.FollowsPointer ? "屏译 · 鼠标圈 · " : "屏译 · ") + text +
                    (active.LocalHits > 0 ? $" · 本地命中 {active.LocalHits} 条" : "") +
                    (config.Online ? $" · 请求 {active.Calls} 次" : "") + " · 单击结束";
            };
            active.Error += text =>
            {
                if (session == active) { ReturnHome(); Tell(text); }
            };
            active.Warning += text =>
            {
                if (session == active) tray.ShowBalloonTip(4200,"已保留上次译文",text +
                    (active.FollowsPointer ? " 已暂停自动移框，可按重定位键重试。" : " 可手动刷新重试。"),Forms.ToolTipIcon.Warning);
            };
            active.CacheError += () =>
            {
                if (session == active) tray.ShowBalloonTip(4500,"本地缓存暂不可用",
                    "本轮继续使用内存缓存。可在译文设置中检查或清空本地缓存。",Forms.ToolTipIcon.Warning);
            };
            active.Start(aiming);
            if (session == active && !active.FollowsPointer && (toolbar == null || !toolbar.IsVisible))
                tray.ShowBalloonTip(2600,"屏译已启动",keys.Label(HotAction.Stop).Length>0 && keys.Label(HotAction.Toggle).Length>0
                    ? $"{keys.Label(HotAction.Toggle)} 切换原文，{keys.Label(HotAction.Stop)} 结束翻译。"
                    : "右键托盘图标切换原文，单击图标结束翻译。",Forms.ToolTipIcon.Info);
        }
        catch (Exception ex) { ReturnHome(); Tell("启动翻译失败。" + ex.Message); }
    }

    private void EndSession()
    {
        held = null;
        carried?.Dispose();
        carried = null;
        var last = session;
        session = null;
        finder?.Close();
        last?.Dispose();
        toolbar?.Close();
        toolbar = null;
        if (!closing) tray.Text = "屏译 · 单击打开面板";
    }
    internal void ReturnHome()
    {
        if (closing || dialog) return;
        generation++;
        starting = false;
        if (picker != null) { picker.Finish(null); return; }
        EndSession();
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Native.SetForegroundWindow(hwnd);
    }
    protected override void OnClosed(EventArgs e)
    {
        closing = true;
        SystemEvents.DisplaySettingsChanged -= Changed;
        keys?.Dispose();
        picker?.Finish(null);
        EndSession();
        translations.Dispose();
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
        base.OnClosed(e);
    }
}
