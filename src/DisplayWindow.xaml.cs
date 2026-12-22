using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PingYi;

public partial class DisplayWindow : Window
{
    private readonly Settings initial;
    private readonly TranslationCache cache;
    private readonly Sample sample;
    private bool synchronizing;
    private bool confirmingClear;
    private int cacheRevision;
    internal Settings? Result;
    internal event Action? CacheCleared;

    internal DisplayWindow(Settings settings, string clearKey, TranslationCache cache)
    {
        initial = settings;
        this.cache = cache;
        sample = new Sample(TranslationLanguage.Match(settings.Language) ?? TranslationLanguage.Match("en")!,
            TranslationLanguage.Match(settings.TargetLanguage)!);
        InitializeComponent();
        foreach (var language in Ui.Languages) UiLanguageList.Items.Add(language.Name);
        UiLanguageList.SelectedIndex = Math.Max(0, Array.FindIndex(Ui.Languages, l=>l.Tag==settings.UiLanguage));
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Preview.Child = sample;
        bool bound = !string.IsNullOrWhiteSpace(clearKey);
        ClearKey.Text = bound ? clearKey : Ui.T("未绑定");
        ClearKey.ToolTip = bound ? clearKey : Ui.T("可在快捷键设置中绑定「清除译文」");
        ClearHint.Text = bound
            ? Ui.T("清空译文并暂停。重新定位或刷新即可继续。")
            : Ui.T("清除译文会暂停翻译。可在快捷键设置中绑定清除键，重新定位或手动刷新后继续翻译。");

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
            ? Ui.T("侧边栏或倒置文字漏译时，可手动选择原文方向。")
            : Ui.T("只识别所选方向的文字。选回自动可同时识别四个方向。");
        FontValue.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyboardDevice.Modifiers != ModifierKeys.None || e.Key is not (Key.Up or Key.Down)) return;
            e.Handled = true;
            SetPercent((int)FontScale.Value + (e.Key == Key.Up ? 1 : -1));
            FontValue.SelectAll();
        };
        LoadValues(settings);
        Loaded += async (_, _) => await RefreshCacheCountAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (confirmingClear && e.Key == Key.Escape && e.KeyboardDevice.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                SetClearConfirmation(false);
            }
        };
    }

    private async Task RefreshCacheCountAsync()
    {
        // Ignore a count requested before a more recent clear.
        int revision = cacheRevision;
        string text;
        try { text = Ui.F("所有模型共 {0:N0} 条", await cache.CountAsync()); }
        catch { text = Ui.T("无法统计缓存条数"); }
        if (revision == cacheRevision) CacheInfo.Text = text;
    }

    private void SetCacheNotice(string text, bool success = false)
    {
        CacheNotice.Text = text;
        CacheNotice.Foreground = success ? (Brush)FindResource("Green") : Brushes.Sienna;
        CacheNotice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetClearConfirmation(bool pending)
    {
        confirmingClear = pending;
        CancelClear.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ClearCache.Content = pending ? Ui.T("确认清空") : Ui.T("清空缓存");
        SetCacheNotice(pending ? Ui.T("再次确认后立即清空所有模型的本地记录，本轮译文仍可用。") : "");
        if (pending)
        {
            CacheCard.UpdateLayout();
            CacheCard.BringIntoView();
        }
    }

    private void CancelCacheClear(object sender, RoutedEventArgs e) => SetClearConfirmation(false);

    private async void ClearCacheClick(object sender, RoutedEventArgs e)
    {
        if (!ClearCache.IsEnabled) return;
        if (!confirmingClear) { SetClearConfirmation(true); return; }

        SetClearConfirmation(false);
        ClearCache.IsEnabled = false;
        cacheRevision++;
        CacheInfo.Text = Ui.T("正在清空…");
        try { await cache.ClearAsync(); }
        catch
        {
            SetCacheNotice(Ui.T("清空缓存失败，请稍后重试。"));
            await RefreshCacheCountAsync();
            return;
        }
        finally { ClearCache.IsEnabled = true; }
        CacheInfo.Text = Ui.F("所有模型共 {0:N0} 条", 0);
        SetCacheNotice(Ui.T("已清空本地记录，本轮译文仍可用。"), true);
        CacheCleared?.Invoke();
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
        PersistCache.IsChecked = settings.PersistCache;
        SmallScaleList.SelectedIndex = settings.SmallTextScale is >= 2 and <= 8 ? settings.SmallTextScale - 1 : 0;
        SetPercent(settings.FontPercent);
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        SetClearConfirmation(false);
        LoadValues(new Settings());
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (!TryPercent(out int percent))
        {
            Note.Text = Ui.T("译文字号请填写 70 至 160 之间的整数。");
            Note.Visibility = Visibility.Visible;
            FontValue.Focus();
            FontValue.SelectAll();
            return;
        }
        var settings = initial with
        {
            UiLanguage = Ui.Languages[UiLanguageList.SelectedIndex].Tag,
            KeepTranslations = Keep.IsChecked == true,
            EnhanceSmallText = TinyText.IsChecked == true,
            DynamicRefresh = DynamicRefresh.IsChecked == true,
            PersistCache = PersistCache.IsChecked == true,
            SmallTextScale = SmallScaleList.SelectedIndex > 0 ? SmallScaleList.SelectedIndex + 1 : 0,
            FontPercent = percent,
            Orientation = Math.Max(0, OrientationList.SelectedIndex)
        };
        try { settings.Save(!string.IsNullOrEmpty(settings.SavedKey)); }
        catch
        {
            Note.Text = Ui.T("设置保存失败，请检查用户文件夹写入权限。");
            Note.Visibility = Visibility.Visible;
            return;
        }
        Result = settings;
        DialogResult = true;
    }

    private sealed class Sample(TranslationLanguage source, TranslationLanguage target) : FrameworkElement
    {
        internal int Percent = 100;

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize), 8, 8));
            CaptionPainter.DrawSample(dc, ActualWidth, ActualHeight, Percent,
                source.Tag,source.NewProject,source.OpenFile,target.Tag,target.NewProject,target.OpenFile);
            dc.Pop();
        }
    }
}
