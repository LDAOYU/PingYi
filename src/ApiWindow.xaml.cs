using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PingYi;

public partial class ApiWindow : Window
{
    private CancellationTokenSource? pending;
    private bool updating = true, closed;
    private readonly Settings initial;
    private readonly string instructions;
    internal Settings? Result;

    internal ApiWindow(Settings settings)
    {
        initial = settings;
        InitializeComponent();
        instructions = Info.Text;
        var target = TranslationLanguage.Match(settings.TargetLanguage)!;
        ApiHint.Text = Ui.F("测试会发送一句示例，翻译为{0}，可能产生少量费用。保存后会记住在线模式和模型。使用密钥的接口可勾选加密保存，重启后免填。",
            Ui.T(target.Name));
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Provider.SelectedIndex = settings.Custom ? 1 : 0;
        BaseUrl.Text = settings.Endpoint;
        Model.Text = settings.Model;
        Secret.Password = settings.ApiKey;
        Remember.IsChecked = !string.IsNullOrEmpty(settings.SavedKey);
        BaseUrl.IsReadOnly = !settings.Custom;
        updating = false;
        Closed += (_, _) => { closed = true; pending?.Cancel(); };
    }
    private void Drag(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private void ChangeProvider(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        updating = true;
        bool custom = Provider.SelectedIndex == 1;
        Model.ItemsSource = null;
        BaseUrl.IsReadOnly = !custom;
        BaseUrl.Text = custom == initial.Custom ? initial.Endpoint : custom ? "" : new Settings().Endpoint;
        Model.Text = custom == initial.Custom ? initial.Model : custom ? "" : new Settings().Model;
        Secret.Password = custom == initial.Custom ? initial.ApiKey : "";
        Message(instructions);
        updating = false;
    }
    private void Message(string text, bool error = false)
    {
        Info.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Dim");
        Info.Text = text;
    }
    private void InvalidateModels()
    {
        // A different URL or account can expose a completely different catalog.
        if (Model.ItemsSource != null)
        {
            string manual = Model.Text;
            Model.ItemsSource = null;
            Model.Text = manual;
        }
        Message(instructions);
    }
    private void KeyChanged(object sender, RoutedEventArgs e)
    {
        if (!updating) InvalidateModels();
    }
    private void UrlChanged(object sender, TextChangedEventArgs e)
    {
        if (updating) return;
        InvalidateModels();
        if (Secret.Password.Length > 0)
        {
            Secret.Clear();
            Message(Ui.T("地址已变更。请确认服务商并重新输入密钥。"));
        }
    }
    private Settings Read() => initial with
    {
        Endpoint = BaseUrl.Text.Trim(), Model = Model.Text.Trim(), ApiKey = Secret.Password.Trim(),
        Online = true, Custom = Provider.SelectedIndex == 1
    };
    private void SetBusy(Button? operation)
    {
        bool idle = operation == null;
        Apply.IsEnabled = Provider.IsEnabled = BaseUrl.IsEnabled = Model.IsEnabled = Secret.IsEnabled = Remember.IsEnabled = idle;
        Test.IsEnabled = idle || operation == Test;
        FetchModels.IsEnabled = idle || operation == FetchModels;
        Test.Content = operation == Test ? Ui.T("取消测试") : Ui.T("测试翻译");
        FetchModels.Content = operation == FetchModels ? Ui.T("取消获取") : Ui.T("获取模型");
    }
    private async void Connect(object sender, RoutedEventArgs e)
    {
        if (pending != null)
        {
            pending.Cancel();
            return;
        }
        using var request = new CancellationTokenSource();
        pending = request;
        bool showList = false;
        try
        {
            var s = Read();
            SetBusy((Button)sender);
            if (sender == FetchModels)
            {
                Message(Ui.T("正在获取模型列表…"));
                var names = await Remote.ListModelsAsync(s, request.Token);
                request.Token.ThrowIfCancellationRequested();
                Model.ItemsSource = names;
                Model.SelectedIndex = Array.IndexOf(names, s.Model);
                Model.Text = s.Model;
                Message(Ui.F("已获取 {0} 个模型。请选择支持对话的模型，再测试翻译。", names.Length));
                showList = true;
            }
            else
            {
                Message(Ui.T("正在翻译示例句…"));
                // Always test a real translation direction, even if the panel currently has identical languages.
                var source = TranslationLanguage.Match(s.Language);
                if (source == null || source.Tag == s.TargetLanguage)
                    source = TranslationLanguage.Match(s.TargetLanguage == "en" ? "zh-Hans" : "en")!;
                var sample = source.Tag=="en" ? "Your project has been saved." : source.OpenFile;
                var result = await Remote.TranslateAsync(s with { Language=source.Tag },
                    new[] { sample }, request.Token);
                request.Token.ThrowIfCancellationRequested();
                Message(Ui.F("连接成功，示例译文为「{0}」。", result[0]));
            }
        }
        catch (OperationCanceledException) { if (!closed) Message(sender == FetchModels ? Ui.T("已取消获取模型。") : Ui.T("已取消翻译测试。")); }
        catch (Exception ex) { if (!closed) Message(ex is InvalidOperationException ? ex.Message : Ui.T("请求失败，请检查服务商和接口参数。"), true); }
        finally
        {
            pending = null;
            if (!closed) SetBusy(null);
        }
        if (showList && IsActive && !closed)
        {
            Model.Focus();
            Model.IsDropDownOpen = true;
        }
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = Read();
            Remote.Validate(s);
            s.Save(Remember.IsChecked == true);
            Result = s;
            DialogResult = true;
        }
        catch (Exception ex) { Message(ex is InvalidOperationException ? ex.Message : Ui.T("无法保存设置，请检查用户文件夹是否可写。"), true); }
    }
}
