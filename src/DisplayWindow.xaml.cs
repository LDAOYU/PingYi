using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PingYi;

public partial class DisplayWindow : Window
{
    private readonly Settings initial;
    private readonly Sample sample = new();
    private bool synchronizing;
    internal Settings? Result;

    internal DisplayWindow(Settings settings, string clearKey)
    {
        initial = settings;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Preview.Child = sample;
        bool bound = !string.IsNullOrWhiteSpace(clearKey);
        ClearKey.Text = bound ? clearKey : "未绑定";
        ClearKey.ToolTip = bound ? clearKey : "可在快捷键设置中绑定「清除译文」";
        ClearHint.Text = bound
            ? "清空译文并暂停。重新定位或刷新即可继续。"
            : "清除译文会暂停翻译。可在快捷键设置中绑定清除键，重新定位或手动刷新后继续翻译。";

        FontScale.ValueChanged += (_, _) =>
        {
            if (!synchronizing) SetPercent((int)Math.Round(FontScale.Value));
        };
        FontValue.TextChanged += (_, _) =>
        {
            if (synchronizing) return;
            Note.Visibility = Visibility.Collapsed;
            if (TryPercent(out int value)) SetPercent(value, false);
        };
        FontValue.GotKeyboardFocus += (_, _) => FontValue.SelectAll();
        OrientationList.SelectionChanged += (_, _) => OrientationHint.Text = OrientationList.SelectedIndex == 0
            ? "侧边栏或倒置文字漏译时，可手动选择原文方向。"
            : "只识别所选方向的文字。选回自动可同时识别四个方向。";
        FontValue.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyboardDevice.Modifiers != ModifierKeys.None || e.Key is not (Key.Up or Key.Down)) return;
            e.Handled = true;
            SetPercent((int)FontScale.Value + (e.Key == Key.Up ? 1 : -1));
            FontValue.SelectAll();
        };
        LoadValues(settings);
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private bool TryPercent(out int percent) =>
        int.TryParse(FontValue.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out percent)
        && percent >= FontScale.Minimum && percent <= FontScale.Maximum;

    private void SetPercent(int value, bool updateInput = true)
    {
        int percent = Math.Clamp(value, (int)FontScale.Minimum, (int)FontScale.Maximum);
        synchronizing = true;
        FontScale.Value = percent;
        if (updateInput) FontValue.Text = percent.ToString(CultureInfo.InvariantCulture);
        synchronizing = false;
        Note.Visibility = Visibility.Collapsed;
        sample.Percent = percent;
        sample.InvalidateVisual();
    }

    private void LoadValues(Settings settings)
    {
        Keep.IsChecked = settings.KeepTranslations;
        OrientationList.SelectedIndex = settings.Orientation;
        TinyText.IsChecked = settings.EnhanceSmallText;
        DynamicRefresh.IsChecked = settings.DynamicRefresh;
        SmallScaleList.SelectedIndex = settings.SmallTextScale is >= 2 and <= 8 ? settings.SmallTextScale - 1 : 0;
        SetPercent(settings.FontPercent);
    }

    private void Reset(object sender, RoutedEventArgs e) => LoadValues(new Settings());

    private void Save(object sender, RoutedEventArgs e)
    {
        if (!TryPercent(out int percent))
        {
            Note.Text = "译文字号请填写 70 至 160 之间的整数。";
            Note.Visibility = Visibility.Visible;
            FontValue.Focus();
            FontValue.SelectAll();
            return;
        }
        var settings = initial with
        {
            KeepTranslations = Keep.IsChecked == true,
            EnhanceSmallText = TinyText.IsChecked == true,
            DynamicRefresh = DynamicRefresh.IsChecked == true,
            SmallTextScale = SmallScaleList.SelectedIndex > 0 ? SmallScaleList.SelectedIndex + 1 : 0,
            FontPercent = percent,
            Orientation = Math.Max(0, OrientationList.SelectedIndex)
        };
        try { settings.Save(!string.IsNullOrEmpty(settings.SavedKey)); }
        catch
        {
            Note.Text = "设置保存失败，请检查用户文件夹写入权限。";
            Note.Visibility = Visibility.Visible;
            return;
        }
        Result = settings;
        DialogResult = true;
    }

    private sealed class Sample : FrameworkElement
    {
        internal int Percent = 100;

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize), 8, 8));
            CaptionPainter.DrawSample(dc, ActualWidth, ActualHeight, Percent);
            dc.Pop();
        }
    }
}
