using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using FanPilot.UI;

namespace FanPilot
{
    internal static class Program
    {
        public const string ExitEventName = "Global\\FanPilot.Exit";
        private const string MutexName = "Global\\FanPilot.SingleInstance";
        private static TrayApp _app;

        [STAThread]
        private static int Main(string[] args)
        {
            // ---- command-line actions used by the installer / uninstaller
            if (Has(args, "--register-startup")) return StartupManager.Enable(Application.ExecutablePath) ? 0 : 1;
            if (Has(args, "--unregister-startup")) { StartupManager.Disable(); return 0; }
            if (Has(args, "--exit")) return SignalRunningInstanceToExit() ? 0 : 1;

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
#if NET
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
#endif
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // UI language: the one chosen in Settings, otherwise the Windows display language (10 Dec 2026)
                L.Apply(AppSettings.Load().Language);
                Theme.Init();

                if (!createdNew)
                {
                    if (!Has(args, "--tray"))
                        ModernDialog.Show(L.T("FanPilot is already running"),
                            L.T("Look for the FanPilot icon in the system tray (click ^ next to the clock if it's hidden). Left-click it to open the dashboard."),
                            new[] { L.T("OK") }, 0);
                    return 0;
                }

                if (!IsAdministrator())
                {
                    // The manifest asks for elevation; this only happens if it was bypassed.
                    int r = ModernDialog.Show(L.T("Administrator rights needed"),
                        L.T("FanPilot needs administrator rights to read sensors and control fans."),
                        new[] { L.T("Cancel"), L.T("Restart as administrator") }, 1);
                    if (r == 1)
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args)) { UseShellExecute = true, Verb = "runas" });
                        }
                        catch { /* user declined UAC */ }
                    }
                    return 1;
                }

                Application.ThreadException += (s, e) => Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

                Log.Write("FanPilot starting");
                _app = new TrayApp(!Has(args, "--tray"));
                Application.Run(_app);
                Log.Write("FanPilot exited");
                return 0;
            }
        }

        private static bool Has(string[] args, string flag)
        {
            return args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Asks a running FanPilot to exit cleanly and waits up to 10 s for it.</summary>
        private static bool SignalRunningInstanceToExit()
        {
            EventWaitHandle ev;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(ExitEventName, out ev)) return true; // not running
            }
            catch { return false; }
            using (ev) ev.Set();

            var sw = Stopwatch.StartNew();
            int self = Process.GetCurrentProcess().Id;
            while (sw.ElapsedMilliseconds < 10000)
            {
                if (!Process.GetProcessesByName("FanPilot").Any(p => p.Id != self)) return true;
                Thread.Sleep(200);
            }
            return false;
        }

        private static bool IsAdministrator()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static void Crash(Exception ex)
        {
            Log.Write("Unhandled exception: " + ex);
            // Never leave fans stuck at a low software speed.
            if (_app != null) _app.EmergencyRelease();
            MessageBox.Show(L.T("FanPilot hit an unexpected error and returned all fans to BIOS control.") + "\n\n" + (ex != null ? ex.Message : "") +
                            "\n\n" + L.T("Details are in %AppData%\\FanPilot\\FanPilot.log"), "FanPilot", MessageBoxButtons.OK, MessageBoxIcon.Error,
                            MessageBoxDefaultButton.Button1, L.IsRtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0);
            Environment.Exit(1);
        }
    }
}
