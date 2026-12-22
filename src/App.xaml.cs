using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace PingYi;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? show;
    private RegisteredWaitHandle? registered;
    internal string InstanceSuffix { get; init; } = "1";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, @"Local\PingYi.App." + InstanceSuffix, out bool first);
        show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PingYi.Show." + InstanceSuffix);
        if (!first)
        {
            show.Set();
            Shutdown();
            return;
        }
        try
        {
            var panel = new MainWindow();
            MainWindow = panel;
            panel.Show();
            registered = ThreadPool.RegisterWaitForSingleObject(show, (_,_) =>
                Dispatcher.BeginInvoke(panel.ReturnHome), null, Timeout.Infinite, false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Ui.T("屏译启动失败。") + "\n" + ex.Message, Ui.T("屏译"));
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        registered?.Unregister(null);
        show?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
