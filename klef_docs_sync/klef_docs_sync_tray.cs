using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using SystemIcons = System.Drawing.SystemIcons;

internal sealed class SyncApplication : Application
{
    private const string AppName = "KLEF Docs Sync";
    private readonly Forms.NotifyIcon trayIcon;
    private Window optionsWindow;
    private bool exiting;

    [STAThread]
    private static int Main(string[] args)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // An isolated task and data folder can be supplied for local verification.
        string taskName = args.Length > 0 ? args[0] : "KLEFDocsSync";
        string dataDirectory = args.Length > 1 ? args[1] : Path.Combine(local, "KLEF-Docs-Sync");
        string summaryPath = args.Length > 2 ? args[2] : Path.Combine(local, "KLEF-Helper", "summaries.json");
        string instanceName = @"Local\KLEFDocsSyncUI-" + taskName.ToUpperInvariant();

        try
        {
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + "-Show"))
            using (var mutex = new Mutex(false, instanceName))
            {
                bool firstInstance;
                try { firstInstance = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { firstInstance = true; }
                if (!firstInstance)
                {
                    signal.Set();
                    return 0;
                }

                try
                {
                    var app = new SyncApplication(taskName, dataDirectory, summaryPath);
                    RegisteredWaitHandle activation = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                    {
                        app.Dispatcher.BeginInvoke(new Action(app.ShowDashboard));
                    }, null, Timeout.Infinite, false);
                    try { return app.Run(); }
                    finally { activation.Unregister(null); }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
        catch (Exception error)
        {
            MessageBox.Show("동기화 화면을 열지 못했습니다.\n" + error.Message, AppName,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    internal SyncApplication(string taskName, string dataDirectory, string summaryPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        MainWindow = new SyncDashboard(taskName, dataDirectory, summaryPath).Window;
        MainWindow.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (exiting)
                return;
            args.Cancel = true;
            MainWindow.Hide();
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("상태 창 열기", null, delegate { ShowDashboard(); });
        menu.Items.Add("옵션…", null, delegate { ShowOptions(); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("트레이 종료", null, delegate
        {
            exiting = true;
            Shutdown();
        });
        trayIcon = new Forms.NotifyIcon { Text = AppName, Icon = SystemIcons.Application, ContextMenuStrip = menu };
        trayIcon.DoubleClick += delegate { ShowDashboard(); };
        Startup += delegate
        {
            trayIcon.Visible = true;
            ShowDashboard();
        };
        Exit += delegate
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            menu.Dispose();
        };
    }

    private void ShowDashboard()
    {
        if (!exiting)
            ShowWindow(MainWindow);
    }

    private void ShowOptions()
    {
        if (optionsWindow == null)
        {
            optionsWindow = CreateOptionsWindow();
            optionsWindow.Closed += delegate { optionsWindow = null; };
        }
        ShowWindow(optionsWindow);
    }

    private static void ShowWindow(Window window)
    {
        if (!window.IsVisible)
            window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private static Window CreateOptionsWindow()
    {
        var options = new Window
        {
            Title = AppName + " 옵션",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Malgun Gothic"),
            FontSize = 13
        };
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock { Text = "설정할 옵션이 아직 없습니다.", Foreground = Brushes.DimGray });
        var close = new Button
        {
            Content = "닫기", MinWidth = 72, MinHeight = 34, Margin = new Thickness(0, 18, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        close.Click += delegate { options.Close(); };
        content.Children.Add(close);
        options.Content = content;
        return options;
    }
}
