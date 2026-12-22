using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PingYi;

public partial class HotkeyWindow : Window
{
    private sealed class Row : INotifyPropertyChanged
    {
        public HotAction Action { get; init; }
        public string Name { get; init; } = "";
        public string Scope => Ui.T(Action switch
        {
            <= HotAction.Quit => "全局",
            HotAction.CancelPick => "框选时",
            <= HotAction.Background => "主面板",
            HotAction.TargetLanguage or HotAction.SwapLanguages => "主面板",
            <= HotAction.TestApi => "接口设置",
            HotAction.Orientation or HotAction.TinyText or HotAction.SmallScale or HotAction.DynamicRefresh => "译文设置",
            HotAction.PersistCache or HotAction.ClearCache or HotAction.UiLanguage => "译文设置",
            HotAction.FindNext or HotAction.FindPrevious or HotAction.FindClose => "屏上查找",
            HotAction.Defaults or HotAction.Save => "设置页",
            _ => "鼠标圈设置"
        });
        public string Original { get; init; } = "";
        public string Default { get; init; } = "";
        public string Current { get; set; } = "";
        public bool Recording { get; set; }
        public string Error { get; set; } = "";
        public bool HasError => Error.Length > 0;
        public bool Changed => Original != Current;
        public bool CanClear => Current != "" || Recording;
        public string OriginalText => Original == "" ? Ui.T("未设置") : Original;
        public string Label => Recording ? Ui.T("请按下快捷键…") : Current == "" ? Ui.T("未设置") : Current;
        public string Help => Recording ? Ui.T("按 Esc 取消录入") : HasError ? Error : Ui.F("点击录入，默认 {0}", Default);
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Update() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private readonly Hotkeys manager;
    private readonly Settings config;
    private readonly List<Row> rows = new();
    private Row? recording;
    private static string Tip => Ui.T("向下滚动可修改设置页快捷键。标有“全局”的组合键在其他窗口也能使用。");

    internal HotkeyWindow(Hotkeys manager, Settings config)
    {
        this.manager = manager;
        this.config = config;
        InitializeComponent();
        MaxHeight = Math.Min(812, SystemParameters.WorkArea.Height - 24);
        foreach (var (action, name, fallback) in Hotkeys.Actions)
        {
            string value = config.Shortcuts?.GetValueOrDefault(action, fallback)?.Trim() ?? "";
            if (HotChord.TryParse(value, out var chord)) value = chord.ToString();
            rows.Add(new Row { Action = action, Name = Ui.T(name), Default = fallback,
                Original = value, Current = value, Error = manager.Errors.GetValueOrDefault(action, "") });
        }
        Rows.ItemsSource = rows;
        Status(rows.FirstOrDefault(r => r.HasError)?.Error, Tip);
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Status(string? error, string? normal = null)
    {
        bool bad = !string.IsNullOrEmpty(error);
        Note.Foreground = bad ? Brushes.Sienna : (Brush)FindResource("Dim");
        Note.Text = bad ? error! : normal ?? Tip;
    }

    private void StopRecording(object? sender = null, EventArgs? e = null)
    {
        if (recording == null) return;
        recording.Recording = false;
        recording.Update();
        recording = null;
        Status(rows.FirstOrDefault(r => r.HasError)?.Error);
    }

    private void Record(object sender, RoutedEventArgs e)
    {
        var row = (Row)((Button)sender).DataContext;
        bool same = row == recording;
        StopRecording();
        if (same) return;
        recording = row;
        row.Recording = true;
        row.Update();
        Status(null, Ui.F("正在录入「{0}」。按 Esc 取消录入，按退格键清除。", row.Name));
    }

    private void CaptureKey(object sender, KeyEventArgs e)
    {
        if (recording == null) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift
            or Key.RightShift or Key.LWin or Key.RWin) return;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None)
        {
            if (key == Key.Escape) { StopRecording(); return; }
            if (key is Key.Back or Key.Delete) { Assign(recording, ""); return; }
        }
        var chord = new HotChord(KeyInterop.VirtualKeyFromKey(key), mods);
        if (!chord.Valid)
        {
            Status(Ui.T("请搭配 Ctrl、Alt 或 Win，或单独按 F1 至 F24。按 Esc 可取消录入。"));
            return;
        }
        Assign(recording, chord.ToString());
    }

    private void Assign(Row row, string value)
    {
        StopRecording();
        row.Current = value;
        foreach (var item in rows)
        {
            item.Error = "";
            if (item.Current != "" && rows.FirstOrDefault(r => r != item && r.Current == item.Current &&
                Hotkeys.Overlap(item.Action, r.Action)) is { } duplicate)
                item.Error = Ui.F("「{0}」与「{1}」重复使用 {2}，请修改或清除其中一项。", item.Name, duplicate.Name, item.Current);
            item.Update();
        }
        Status(rows.FirstOrDefault(r => r.HasError)?.Error);
    }

    private void Clear(object sender, RoutedEventArgs e) => Assign((Row)((Button)sender).DataContext, "");

    private void Reset(object sender, RoutedEventArgs e)
    {
        StopRecording();
        foreach (var item in rows)
        {
            item.Current = item.Default;
            item.Error = "";
            item.Update();
        }
        Status(null, Ui.T("已填入默认快捷键，点击保存后生效。"));
    }

    private void CloseEditor(object sender, RoutedEventArgs e) => Close();

    private void Save(object sender, RoutedEventArgs e)
    {
        StopRecording();
        var problem = manager.TrySave(config, rows.ToDictionary(row => row.Action, row => row.Current));
        if (problem.Length == 0)
        {
            DialogResult = true;
            return;
        }
        foreach (var item in rows)
        {
            item.Error = manager.Errors.GetValueOrDefault(item.Action, "");
            item.Update();
        }
        if (rows.FirstOrDefault(r => r.HasError) is { } first)
            (Rows.ItemContainerGenerator.ContainerFromItem(first) as FrameworkElement)?.BringIntoView();
        Status(problem);
    }
}
