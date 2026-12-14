using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace BatteryBar
{
    internal static class Program
    {
        private const string MutexName = @"Local\BatteryBar.SingleInstance.v1";
        private const string ShowEventName = @"Local\BatteryBar.Show.v1";
        private const string ExitEventName = @"Local\BatteryBar.Exit.v1";

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool startedAtLogin = false;
            bool shutdownRequested = false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase))
                {
                    startedAtLogin = true;
                }
                else if (string.Equals(arg, "--shutdown", StringComparison.OrdinalIgnoreCase))
                {
                    shutdownRequested = true;
                }
            }

            if (shutdownRequested)
            {
                SignalExit();
                return;
            }

            PrepareLog();
            Log.Info("BatteryBar starting; autostart=" + startedAtLogin + ", exe=" + Application.ExecutablePath);

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    SignalExistingInstance();
                    return;
                }

                using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                using (EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName))
                {
                    AppConfig config = AppConfig.Load();
                    MainForm form = new MainForm(config);

                    Thread listener = new Thread(delegate()
                    {
                        while (true)
                        {
                            try
                            {
                                int signaled = WaitHandle.WaitAny(new WaitHandle[] { showEvent, exitEvent });
                                if (signaled == 0)
                                {
                                    form.ShowFromSecondInstance();
                                }
                                else if (signaled == 1)
                                {
                                    form.RequestExitFromSignal();
                                    break;
                                }
                                else
                                {
                                    break;
                                }
                            }
                            catch
                            {
                                break;
                            }
                        }
                    });
                    listener.IsBackground = true;
                    listener.Name = "BatteryBar.ShowListener";
                    listener.Start();

                    try
                    {
                        // The form handle is created lazily only when the optional
                        // expanded panel is opened. The tray icon and taskbar mini
                        // strip keep the message loop alive until ExitApplication
                        // calls Application.ExitThread().
                        // Do NOT pass the form as ApplicationContext.MainForm:
                        // WinForms shows that form automatically when the message
                        // loop starts. That made the expanded panel pop up at
                        // sign-in / startup instead of staying in compact strip
                        // mode. The tray icon and mini strip own the message loop,
                        // and form.Dispose() below cleans up the lazily created,
                        // initially hidden panel.
                        Application.Run(new ApplicationContext());
                    }
                    finally
                    {
                        try
                        {
                            form.Dispose();
                        }
                        catch
                        {
                        }
                        Log.Info("BatteryBar stopped");
                    }
                }
            }
        }

        private static void PrepareLog()
        {
            try
            {
                string path = AppConfig.LogPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                if (File.Exists(path))
                {
                    FileInfo info = new FileInfo(path);
                    if (info.Length > 768 * 1024)
                    {
                        string backup = path + ".1";
                        if (File.Exists(backup))
                        {
                            File.Delete(backup);
                        }
                        File.Move(path, backup);
                    }
                }
            }
            catch
            {
            }
            Log.Configure(AppConfig.LogPath);
        }

        private static void SignalExistingInstance()
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using (EventWaitHandle showEvent = EventWaitHandle.OpenExisting(ShowEventName))
                    {
                        showEvent.Set();
                        return;
                    }
                }
                catch
                {
                    Thread.Sleep(100);
                }
            }
        }

        private static void SignalExit()
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using (EventWaitHandle exitEvent = EventWaitHandle.OpenExisting(ExitEventName))
                    {
                        exitEvent.Set();
                        return;
                    }
                }
                catch
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}
