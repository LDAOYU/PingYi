using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls;

namespace PingYi;

internal readonly record struct HotChord(int Vk, ModifierKeys Modifiers)
{
    private static readonly Dictionary<int, string> Labels = CreateLabels();
    private static readonly Dictionary<string, int> Codes =
        Labels.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<int, string> CreateLabels()
    {
        var labels = new Dictionary<int, string>
        {
            [0x08]="Backspace", [0x09]="Tab", [0x0D]="Enter", [0x1B]="Esc", [0x20]="Space",
            [0x21]="PageUp", [0x22]="PageDown", [0x23]="End", [0x24]="Home",
            [0x25]="Left", [0x26]="Up", [0x27]="Right", [0x28]="Down", [0x2D]="Insert", [0x2E]="Delete",
            [0x6A]="Num*", [0x6B]="NumPlus", [0x6D]="Num-", [0x6E]="Num.", [0x6F]="Num/",
            [0xBA]=";", [0xBB]="=", [0xBC]=",", [0xBD]="-", [0xBE]=".", [0xBF]="/",
            [0xC0]="~", [0xDB]="[", [0xDC]="\\", [0xDD]="]", [0xDE]="'"
        };
        for (int i = 0; i < 26; ++i) labels['A'+i] = ((char)('A'+i)).ToString();
        for (int i = 0; i < 10; ++i) { labels['0'+i] = i.ToString(); labels[0x60+i] = "Num" + i; }
        for (int i = 1; i <= 24; ++i) labels[0x6F+i] = "F" + i;
        return labels;
    }

    internal bool Valid => Labels.ContainsKey(Vk) &&
        (Vk is >= 0x70 and <= 0x87 || (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0);

    public override string ToString() =>
        (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
        (Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
        (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") +
        (Modifiers.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + Labels[Vk];

    internal static bool TryParse(string text, out HotChord chord)
    {
        chord = default;
        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (!Codes.TryGetValue(parts[^1], out int vk)) return false;
        ModifierKeys mods = ModifierKeys.None;
        for (int i = 0; i < parts.Length - 1; ++i)
        {
            ModifierKeys mod = parts[i].ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control,
                "ALT" => ModifierKeys.Alt,
                "SHIFT" => ModifierKeys.Shift,
                "WIN" or "WINDOWS" => ModifierKeys.Windows,
                _ => ModifierKeys.None
            };
            if (mod == ModifierKeys.None || mods.HasFlag(mod)) return false;
            mods |= mod;
        }
        chord = new HotChord(vk, mods);
        return chord.Valid || chord is {Vk:0x1B,Modifiers:ModifierKeys.None};
    }
}

internal sealed class Hotkeys : IDisposable
{
    internal static readonly (HotAction Action, string Name, string Default)[] Actions =
    {
        (HotAction.Pick,           "框选翻译",       "Ctrl+Alt+Q"),
        (HotAction.Full,           "全屏翻译",       "Ctrl+Alt+F"),
        (HotAction.Pointer,        "开关鼠标圈",     "Ctrl+Alt+T"),
        (HotAction.Retarget,       "重新定位翻译",   "F8"),
        (HotAction.Toggle,         "切换原文与译文", "Ctrl+Alt+W"),
        (HotAction.Refresh,        "立即刷新",       "Ctrl+Alt+R"),
        (HotAction.Stop,           "结束翻译",       "Ctrl+Alt+E"),
        (HotAction.Panel,          "打开主面板",     "Ctrl+Alt+O"),
        (HotAction.PointerOptions, "鼠标圈设置",     "Ctrl+Alt+S"),
        (HotAction.ApiOptions,     "接口设置",       "Ctrl+Alt+I"),
        (HotAction.Keys,           "快捷键设置",     "Ctrl+Alt+K"),
        (HotAction.Clear,          "清除译文",       "F9"),
        (HotAction.Keep,           "开关译文留驻",    "Ctrl+Alt+G"),
        (HotAction.DisplayOptions, "译文设置",       "Ctrl+Alt+D"),
        (HotAction.Find,           "屏上双语查找",   "Ctrl+Alt+H"),
        (HotAction.Quit,           "退出屏译",       "Ctrl+Alt+Shift+E"),
        (HotAction.CancelPick,     "取消框选",       "Esc"),
        (HotAction.Language,       "切换原文语言",    "Ctrl+1"),
        (HotAction.Engine,         "切换翻译引擎",    "Ctrl+2"),
        (HotAction.Interval,       "切换刷新方式",    "Ctrl+3"),
        (HotAction.Background,     "切换译文底色",    "Ctrl+4"),
        (HotAction.GetModels,      "获取模型",       "Ctrl+G"),
        (HotAction.TestApi,        "测试翻译",       "Ctrl+Enter"),
        (HotAction.ShowSize,       "预览实际大小",    "Alt+P"),
        (HotAction.Automatic,      "移出框后自动翻译", "Alt+A"),
        (HotAction.Frame,          "显示四角标记",    "Alt+B"),
        (HotAction.Defaults,       "恢复默认设置",    "Alt+D"),
        (HotAction.Save,           "保存当前设置",    "Ctrl+S"),
        (HotAction.Orientation,    "切换原文方向",    "Ctrl+5"),
        (HotAction.TinyText,       "开关小字增强",    "Ctrl+6"),
        (HotAction.SmallScale,     "切换识别倍率",    "Ctrl+7"),
        (HotAction.DynamicRefresh, "开关动态识别",    "Ctrl+8"),
        (HotAction.PersistCache,   "开关本地翻译缓存", "Ctrl+9"),
        (HotAction.ClearCache,     "清空缓存",       "Ctrl+Shift+Delete"),
        (HotAction.FindNext,       "下一处",         "F3"),
        (HotAction.FindPrevious,   "上一处",         "Shift+F3"),
        (HotAction.FindClose,      "关闭查找",       "Esc"),
        (HotAction.TargetLanguage, "切换译文语言",   "Ctrl+0"),
        (HotAction.SwapLanguages,  "互换原文和译文语言", "Ctrl+Shift+L"),
        (HotAction.UiLanguage,     "切换界面语言",    "Ctrl+Shift+U")
    };

    private const int FirstId = 0x5100, WmHotkey = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource source;
    private readonly nint hwnd;
    private readonly Action<HotAction> onPress;
    private readonly Dictionary<HotAction, HotChord> active = new();
    private readonly Dictionary<HotAction, string> errors = new();
    private readonly Dictionary<HotAction, (Window Owner, Control Target)> globalTargets = new();
    private int generation;
    private bool editing, disposed;

    internal Hotkeys(nint hwnd, Action<HotAction> onPress)
    {
        this.hwnd = hwnd;
        this.onPress = onPress;
        source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException(Ui.T("主窗口尚未初始化。"));
        source.AddHook(Hook);
    }

    internal string Warning => errors.Count == 0 ? "" : Ui.F("{0}。请在快捷键设置中修改或清除。", string.Join(Environment.NewLine, errors.Values));
    internal IReadOnlyDictionary<HotAction, string> Errors => errors;
    internal string Label(HotAction action) => active.TryGetValue(action, out var chord) ? chord.ToString() : "";
    internal int VirtualKey(HotAction action) => active.TryGetValue(action, out var chord) ? chord.Vk : 0;

    [Flags]
    private enum Scope { Pick = 1, Panel = 2, Api = 4, Pointer = 8, Display = 16, Find = 32, All = 63 }
    private static Scope ScopeOf(HotAction action) => action switch
    {
        <= HotAction.Quit => Scope.All,
        HotAction.CancelPick => Scope.Pick,
        <= HotAction.Background => Scope.Panel,
        HotAction.TargetLanguage or HotAction.SwapLanguages => Scope.Panel,
        <= HotAction.TestApi => Scope.Api,
        HotAction.Defaults => Scope.Pointer | Scope.Display,
        HotAction.Save => Scope.Api | Scope.Pointer | Scope.Display,
        HotAction.Orientation or HotAction.TinyText or HotAction.SmallScale or HotAction.DynamicRefresh => Scope.Display,
        HotAction.PersistCache or HotAction.ClearCache or HotAction.UiLanguage => Scope.Display,
        HotAction.FindNext or HotAction.FindPrevious or HotAction.FindClose => Scope.Find,
        _ => Scope.Pointer
    };
    internal static bool Overlap(HotAction first, HotAction second) => (ScopeOf(first) & ScopeOf(second)) != 0;

    internal bool Matches(HotAction action,KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return active.TryGetValue(action, out var binding) &&
            KeyInterop.VirtualKeyFromKey(key) == binding.Vk && e.KeyboardDevice.Modifiers == binding.Modifiers;
    }

    // Local shortcuts are handled only by the foreground panel. They do not claim
    // Ctrl+S, Ctrl+Enter, etc. from a program underneath the translation.
    internal void Bind(Window owner, params (HotAction action, Control control)[] targets)
    {
        foreach (var (action,control) in targets)
        {
            var caption = Ui.T(Actions.First(x=>x.Action==action).Name);
            control.ToolTip = (caption + "  " + Label(action)).TrimEnd();
            // A registered global key is delivered to the main HWND even while
            // a modal dialog is active. Let the active dialog edit its draft.
            if (action <= HotAction.Quit)
            {
                globalTargets[action] = (owner, control);
                owner.Closed += (_, _) =>
                {
                    if (globalTargets.TryGetValue(action, out var t) && t.Owner == owner) globalTargets.Remove(action);
                };
            }
        }
        owner.PreviewKeyDown += (_,e) =>
        {
            if (e.Handled || editing || disposed) return;
            foreach (var (action,control) in targets)
            {
                if (action <= HotAction.Quit || !Matches(action,e) || !control.IsEnabled || !control.IsVisible) continue;
                e.Handled = true;
                if (!e.IsRepeat) InvokeControl(control);
                return;
            }
        };
    }

    private static void InvokeControl(Control control)
    {
        if (control is CheckBox check) check.IsChecked = check.IsChecked != true;
        else if (control is ComboBox list && list.Items.Count > 0) list.SelectedIndex=(list.SelectedIndex+1)%list.Items.Count;
        else if (control is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    }

    private nint Hook(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != WmHotkey || disposed || editing) return 0;
        var action = (HotAction)((int)w - FirstId);
        if (action > HotAction.Quit || !active.TryGetValue(action, out var chord)) return 0;
        // Ignore stale messages posted just before the bindings were changed.
        if (((int)l >> 16) != chord.Vk || ((int)l & 15) != (int)chord.Modifiers) return 0;
        handled = true;
        int current = generation;
        bool local = globalTargets.TryGetValue(action, out var target) && target.Owner.IsActive;
        source.Dispatcher.InvokeAsync(() =>
        {
            if (disposed || editing || generation != current) return;
            if (!local) onPress(action);
            else if (target.Owner.IsActive && target.Target.IsEnabled && target.Target.IsVisible) InvokeControl(target.Target);
        });
        return 0;
    }

    internal void Register(Dictionary<HotAction, string> settings)
    {
        if (disposed) return;
        Release();
        errors.Clear();
        var seen = new List<(HotAction Action, HotChord Key, string Name)>();
        // A new default shortcut must not take over a user's existing binding on upgrade.
        foreach (var (action, name, fallback) in Actions.OrderByDescending(x => settings?.ContainsKey(x.Action) == true))
        {
            string? value = settings == null ? fallback : settings.GetValueOrDefault(action, fallback);
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!HotChord.TryParse(value, out var chord) || (!chord.Valid && action is not (HotAction.CancelPick or HotAction.FindClose)))
                errors[action] = Ui.F("「{0}」的快捷键无效", Ui.T(name));
            else if (seen.FirstOrDefault(x => x.Key == chord && Overlap(action, x.Action)).Name is { } other)
                errors[action] = Ui.F("「{0}」与「{1}」重复使用 {2}", Ui.T(name), Ui.T(other), chord);
            else
            {
                seen.Add((action, chord, name));
                // WPF ModifierKeys and RegisterHotKey share the four low bits.
                if (action > HotAction.Quit || Native.RegisterHotKey(hwnd, FirstId + (int)action, NoRepeat | (uint)chord.Modifiers, (uint)chord.Vk))
                    active.Add(action, chord);
                else
                    errors[action] = Ui.F("「{0}」的 {1} 已被占用或由系统保留", Ui.T(name), chord);
            }
        }
    }

    private void Release()
    {
        generation++;
        foreach (var action in active.Keys)
            if (action <= HotAction.Quit) Native.UnregisterHotKey(hwnd, FirstId + (int)action);
        active.Clear();
    }

    internal bool Edit(Window owner, Settings config)
    {
        if (editing || disposed) return false;
        bool saved = false;
        editing = true;
        Release();
        try
        {
            var dialog = new HotkeyWindow(this, config) { Owner = owner };
            saved = dialog.ShowDialog() == true;
            return saved;
        }
        finally
        {
            editing = false;
            if (!saved && !disposed) Register(config.Shortcuts);
        }
    }

    // The dialog stays open on failure. Leave all shortcuts temporarily disabled
    // so another capture cannot trigger a partially registered action.
    internal string TrySave(Settings config, Dictionary<HotAction, string> bindings)
    {
        if (disposed) return Ui.T("屏译正在关闭。");
        Register(bindings);
        if (errors.Count > 0)
        {
            Release();
            return Ui.F("{0}，请修改或清除此项。", errors.Values.First());
        }
        var next = config with { Shortcuts = bindings };
        try { next.Save(!string.IsNullOrEmpty(next.SavedKey)); }
        catch
        {
            Release();
            return Ui.T("无法保存设置，请确认用户文件夹可写后重试。");
        }
        config.Shortcuts = next.Shortcuts;
        config.SavedKey = next.SavedKey;
        config.SavedOrigin = next.SavedOrigin;
        return "";
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Release();
        globalTargets.Clear();
        if (!source.IsDisposed) source.RemoveHook(Hook);
    }
}
