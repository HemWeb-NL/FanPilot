using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using FanPilot.UI;

namespace FanPilot
{
    /// <summary>The application lives here: tray icon, menu, and wiring between UI and engine.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly AppSettings _settings;
        private readonly Engine _engine;
        private readonly Ai.ThermalLearner _learner = new Ai.ThermalLearner();
        private readonly Ai.EffectAssistant _assistant = new Ai.EffectAssistant();
        private readonly Lighting.LightingEngine _lighting;
        private readonly NotifyIcon _tray;
        private ContextMenuStrip _menu;
        private readonly Control _ui; // marshals engine events onto the UI thread
        private readonly Icon _appIcon;
        private DashboardForm _dashboard;
        private SystemSnapshot _last;
        private IntPtr _trayIconHandle = IntPtr.Zero;
        private string _trayIconKey;
        private bool _exiting;
        private Timer _resumeTimer;
        private Timer _updateTimer;
        private UpdateInfo _pendingUpdate;
        private bool _updating;
        private ToolStripMenuItem _updateItem;

        private readonly List<ToolStripItem> _deviceLines = new List<ToolStripItem>();
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _silent, _balanced, _performance, _custom,
                                  _auto, _full, _bios, _calibrate, _startup, _showTemp;

        public TrayApp(bool openDashboard)
        {
            _settings = AppSettings.Load();
            _appIcon = CreateAppIcon(64);

            _ui = new Control();
            IntPtr forceHandle = _ui.Handle; // create the window handle now so BeginInvoke works

            _menu = BuildMenu();
            _tray = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "FanPilot — " + L.T("starting…"),
                ContextMenuStrip = _menu,
                Visible = true
            };
            _tray.DoubleClick += delegate { ShowDashboard(); };
            _tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowDashboard(); };
            L.Changed += OnLanguageChanged;

            _learner.Load();
            _engine = new Engine(_settings, _learner);
            _engine.SnapshotReady += snap => { if (_lighting != null) _lighting.UpdateSnapshot(snap); Post(() => OnSnapshot(snap)); };
            _engine.Notify += (title, text) => Post(() => Balloon(title, text, ToolTipIcon.Warning));
            _engine.CalibrationFinished += (results, error) => Post(() => OnCalibrationFinished(results, error));
            _engine.Start();

            _lighting = new Lighting.LightingEngine(_settings.Lighting);
            _lighting.UpdateSettings(_settings.Lighting, _settings.Preference);
            _lighting.AddBackend(new Lighting.Backends.MysticLightBackend());
            _lighting.AddBackend(new Lighting.Backends.OpenRgbBackend());
            _lighting.AddBackend(new Lighting.Backends.DynamicLightingBackend());
            _lighting.Start();

            StartExitListener();
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            if (!_settings.FirstRunDone)
            {
                _settings.FirstRunDone = true;
                _settings.Save();
                Balloon(L.T("FanPilot is running"), L.T("It lives in the system tray. Click the icon for the dashboard; right-click for quick settings."), ToolTipIcon.Info);
                openDashboard = true;
            }
            if (openDashboard) ShowDashboard();

            // automatic updates: first check two minutes after start, then every six hours
            _tray.BalloonTipClicked += delegate { if (_pendingUpdate != null && !_updating) InstallUpdate(_pendingUpdate); };
            _updateTimer = new Timer { Interval = 2 * 60 * 1000 };
            _updateTimer.Tick += delegate
            {
                _updateTimer.Interval = 6 * 60 * 60 * 1000;
                if (_settings.AutoCheckUpdates) CheckForUpdates(false);
            };
            _updateTimer.Start();
        }

        // ------------------------------------------------------------------ updates

        private async void CheckForUpdates(bool manual)
        {
            if (_updating || _exiting) return;
            UpdateInfo u;
            try
            {
                using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    u = await Updater.CheckAsync(cts.Token);
            }
            catch (Exception ex)
            {
                Log.Write("Update check failed: " + ex.Message);
                if (manual) Balloon(L.T("Couldn't check for updates"), L.T("GitHub could not be reached. Try again later."), ToolTipIcon.Warning);
                return;
            }
            if (_exiting) return;
            _pendingUpdate = u;
            RefreshUpdateItem();
            if (u == null)
            {
                if (manual) Balloon(L.T("FanPilot is up to date"), L.F("You have the latest version ({0}).", Updater.CurrentVersion), ToolTipIcon.Info);
                return;
            }
            Log.Write("Update available: " + u.Version);
            if (_settings.AutoInstallUpdates && !manual && !_engine.IsCalibrating) InstallUpdate(u);
            else if (manual) InstallUpdate(u);
            else Balloon(L.F("FanPilot {0} is available", u.Version), L.T("Click here to install it. FanPilot restarts by itself in about a minute."), ToolTipIcon.Info);
        }

        private async void InstallUpdate(UpdateInfo u)
        {
            if (_updating || _exiting) return;
            _updating = true;
            RefreshUpdateItem();
            Balloon(L.F("Updating FanPilot to {0}", u.Version), L.T("Downloading the update. Your fans go back to BIOS control for a few seconds while it installs."), ToolTipIcon.Info);
            try
            {
                using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(15)))
                    await Updater.InstallAsync(u, null, cts.Token);
                // msiexec now asks this instance to exit through the exit event; the new version starts in the tray.
            }
            catch (Exception ex)
            {
                Log.Write("Update failed: " + ex);
                _updating = false;
                RefreshUpdateItem();
                Balloon(L.T("Update failed"), ex.Message, ToolTipIcon.Error);
            }
        }

        private void RefreshUpdateItem()
        {
            if (_updateItem == null) return;
            if (_updating) { _updateItem.Text = L.T("Installing update…"); _updateItem.Enabled = false; }
            else if (_pendingUpdate != null) { _updateItem.Text = L.F("Install FanPilot {0}", _pendingUpdate.Version); _updateItem.Enabled = true; }
            else { _updateItem.Text = L.T("Check for updates"); _updateItem.Enabled = true; }
        }

        /// <summary>Lets the installer / uninstaller ask a running instance to exit cleanly (fans back to BIOS).</summary>
        private void StartExitListener()
        {
            System.Threading.EventWaitHandle ev;
            try { ev = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, Program.ExitEventName); }
            catch (Exception ex) { Log.Write("Exit listener unavailable: " + ex.Message); return; }
            var t = new System.Threading.Thread(() =>
            {
                ev.WaitOne();
                Log.Write("Exit requested by another process");
                Post(ExitApp);
            }) { IsBackground = true, Name = "FanPilot exit listener" };
            t.Start();
        }

        // ------------------------------------------------------------------ menu

        private ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            DarkMenuRenderer.Apply(m);

            _trayMenu = m;
            // one read-only line per CPU and GPU is inserted at the top when the menu opens (see RefreshMenu)
            m.Items.Add(new ToolStripSeparator());

            _silent = new ToolStripMenuItem(L.T("Silent"), null, delegate { SetPreference(10); });
            _balanced = new ToolStripMenuItem(L.T("Balanced"), null, delegate { SetPreference(50); });
            _performance = new ToolStripMenuItem(L.T("Performance"), null, delegate { SetPreference(90); });
            _custom = new ToolStripMenuItem(L.T("Custom")) { Enabled = false };
            m.Items.AddRange(new ToolStripItem[] { _silent, _balanced, _performance, _custom });
            m.Items.Add(new ToolStripSeparator());

            _auto = new ToolStripMenuItem(L.T("Automatic optimization"), null, delegate { SetMode(OperatingMode.Automatic); });
            _full = new ToolStripMenuItem(L.T("Full speed"), null, delegate { SetMode(OperatingMode.FullSpeed); });
            _bios = new ToolStripMenuItem(L.T("BIOS / default control"), null, delegate { SetMode(OperatingMode.BiosDefault); });
            m.Items.AddRange(new ToolStripItem[] { _auto, _full, _bios });
            m.Items.Add(new ToolStripSeparator());

            var open = new ToolStripMenuItem(L.T("Open dashboard"), null, delegate { ShowDashboard(); });
            open.Font = Theme.Semi(9.5f);
            _calibrate = new ToolStripMenuItem(L.T("Calibrate fans…"), null, delegate { ToggleCalibration(); });
            _startup = new ToolStripMenuItem(L.T("Start with Windows"), null, delegate { ToggleStartup(); });
            _showTemp = new ToolStripMenuItem(L.T("Show temperature in tray icon"), null, delegate
            {
                _settings.ShowTempInTray = !_settings.ShowTempInTray;
                SettingsChanged();
                _trayIconKey = null;
                if (_last != null) UpdateTray(_last);
            });
            _updateItem = new ToolStripMenuItem(L.T("Check for updates"), null, delegate
            {
                if (_pendingUpdate != null) InstallUpdate(_pendingUpdate); else CheckForUpdates(true);
            });
            m.Items.AddRange(new ToolStripItem[] { open, _calibrate, _startup, _showTemp, _updateItem });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem(L.T("Exit (fans back to BIOS control)"), null, delegate { ExitApp(); }));

            DarkMenuRenderer.StyleItems(m.Items);
            m.Opening += delegate { RefreshMenu(); };
            return m;
        }

        private void RefreshMenu()
        {
            SystemSnapshot s = _last;
            // live line for every CPU package and GPU
            foreach (ToolStripItem old in _deviceLines) { _trayMenu.Items.Remove(old); old.Dispose(); }
            _deviceLines.Clear();
            var devices = new List<DeviceReading>();
            if (s != null) { devices.AddRange(s.Cpus); devices.AddRange(s.Gpus); }
            if (devices.Count == 0)
            {
                _deviceLines.Add(new ToolStripMenuItem("CPU  " + L.T("not detected")) { Enabled = false });
                _deviceLines.Add(new ToolStripMenuItem("GPU  " + L.T("not detected")) { Enabled = false });
            }
            foreach (DeviceReading d in devices)
                _deviceLines.Add(new ToolStripMenuItem(d.Label + "  " + DeviceLine(d) + (d.Throttling ? "  · " + L.T("throttling") : "")) { Enabled = false });
            for (int i = 0; i < _deviceLines.Count; i++)
            {
                _deviceLines[i].ForeColor = Theme.Fore;
                _trayMenu.Items.Insert(i, _deviceLines[i]);
            }

            int p = _settings.Preference;
            _silent.Checked = p == 10;
            _balanced.Checked = p == 50;
            _performance.Checked = p == 90;
            _custom.Visible = !(_silent.Checked || _balanced.Checked || _performance.Checked);
            _custom.Text = L.F("Custom: {0} ({1})", AppSettings.PresetName(p), p);
            _custom.Checked = _custom.Visible;

            _auto.Checked = _settings.Mode == OperatingMode.Automatic;
            _full.Checked = _settings.Mode == OperatingMode.FullSpeed;
            _bios.Checked = _settings.Mode == OperatingMode.BiosDefault;

            _calibrate.Text = _engine.IsCalibrating ? L.T("Cancel calibration") : L.T("Calibrate fans…");
            _startup.Checked = StartupManager.IsEnabled();
            _showTemp.Checked = _settings.ShowTempInTray;
        }

        private static string DeviceLine(DeviceReading r)
        {
            if (r == null) return L.T("not detected");
            var parts = new List<string>();
            if (r.Temp.HasValue) parts.Add(r.Temp.Value.ToString("0") + " °C");
            if (r.Clock.HasValue) parts.Add(DashboardForm.FormatClock(r.Clock.Value));
            if (r.Load.HasValue) parts.Add(L.F("{0}% load", r.Load.Value.ToString("0")));
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : L.T("no sensors");
        }

        private void SetPreference(int value)
        {
            _settings.Preference = value;
            _settings.Mode = OperatingMode.Automatic;
            SettingsChanged();
            if (_dashboard != null && !_dashboard.IsDisposed) _dashboard.ReloadSettings();
        }

        private void SetMode(OperatingMode mode)
        {
            _settings.Mode = mode;
            SettingsChanged();
            if (_dashboard != null && !_dashboard.IsDisposed) _dashboard.ReloadSettings();
        }

        private void SettingsChanged()
        {
            _settings.Save();
            _engine.UpdateSettings(_settings);
            if (_lighting != null) _lighting.UpdateSettings(_settings.Lighting, _settings.Preference);
        }

        private void ToggleStartup()
        {
            bool ok = StartupManager.IsEnabled()
                ? StartupManager.Disable()
                : StartupManager.Enable(Application.ExecutablePath);
            if (!ok) Balloon(L.T("Could not change startup setting"), L.T("See FanPilot.log in %AppData%\\FanPilot for details."), ToolTipIcon.Error);
        }

        // ------------------------------------------------------------------ calibration

        private void ToggleCalibration()
        {
            if (_engine.IsCalibrating)
            {
                _engine.CancelCalibration();
                return;
            }
            int answer = ModernDialog.Show(L.T("Calibrate fans"),
                L.T("FanPilot will run each fan from full speed down to a stop and back up to learn:") + "\n\n" +
                "•  " + L.T("the lowest speed where it still spins reliably (its quietest usable setting)") + "\n" +
                "•  " + L.T("the speed above which it only gets louder, not faster") + "\n\n" +
                L.T("Takes about 1–2 minutes and will be audible. Close games and heavy apps first. Pumps are skipped, CPU fans never go below 10%, and calibration stops automatically if anything gets warm."),
                new[] { L.T("Not now"), L.T("Start calibration") }, 1, _appIcon);
            if (answer == 1)
            {
                _engine.StartCalibration();
                Balloon(L.T("Calibrating fans"), L.T("Fans will speed up and slow down for a minute or two."), ToolTipIcon.Info);
            }
        }

        private void OnCalibrationFinished(List<CalibrationResult> results, string error)
        {
            if (error != null)
            {
                Balloon(L.T("Calibration"), error, ToolTipIcon.Warning);
                return;
            }
            foreach (CalibrationResult r in results)
            {
                FanConfig cfg = _settings.GetOrCreateFan(r.FanId);
                cfg.Calibrated = true;
                cfg.MinDuty = r.MinDuty;
                cfg.SaturationDuty = r.SaturationDuty;
                cfg.MaxRpm = r.MaxRpm;
                cfg.Unresponsive = r.Unresponsive;
            }
            SettingsChanged();
            int bad = results.Count(r => r.Unresponsive);
            Balloon(L.T("Calibration complete"),
                L.F("{0} fan(s) measured.", results.Count) + (bad > 0 ? " " + L.F("{0} didn't respond to speed control and will be left to the BIOS (check the header's PWM/DC mode in BIOS).", bad) : ""),
                bad > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        // ------------------------------------------------------------------ live data

        private void OnSnapshot(SystemSnapshot s)
        {
            _last = s;
            UpdateTray(s);
            if (_dashboard != null && !_dashboard.IsDisposed && _dashboard.Visible)
                _dashboard.OnSnapshot(s);
        }

        private void UpdateTray(SystemSnapshot s)
        {
            float? cpu = s.Cpu != null ? s.Cpu.Temp : null;
            float? gpu = s.Gpu != null ? s.Gpu.Temp : null;
            // with several CPUs/GPUs the tooltip names the hottest one
            string cpuName = s.Cpu != null && s.Cpus.Count > 1 ? s.Cpu.Label : "CPU";
            string gpuName = s.Gpu != null && s.Gpus.Count > 1 ? s.Gpu.Label : "GPU";

            string mode = s.Mode == OperatingMode.Automatic ? AppSettings.PresetName(s.Preference)
                        : s.Mode == OperatingMode.FullSpeed ? L.T("Full speed") : L.T("BIOS control");
            if (s.Calibration != null) mode = L.T("Calibrating");
            string tip = "FanPilot · " + mode;
            if (cpu.HasValue) tip += "\n" + cpuName + " " + cpu.Value.ToString("0") + "°C" + (s.Cpu.Clock.HasValue ? " " + DashboardForm.FormatClock(s.Cpu.Clock.Value) : "");
            if (gpu.HasValue) tip += "\n" + gpuName + " " + gpu.Value.ToString("0") + "°C" + (s.Gpu.Clock.HasValue ? " " + DashboardForm.FormatClock(s.Gpu.Clock.Value) : "");
            if (s.AverageCommandedDuty.HasValue) tip += "\n" + L.T("Fans") + " " + s.AverageCommandedDuty.Value.ToString("0") + "%";
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

            // Icon: hottest temperature, colored by how close it is to its limit.
            float severity = 0f;
            float? show = null;
            foreach (DeviceReading d in s.Cpus.Concat(s.Gpus))
            {
                if (!d.Temp.HasValue || d.IsIntegrated) continue;
                if (!show.HasValue || d.Temp.Value > show.Value) show = d.Temp;
                severity = Math.Max(severity, Severity(d.Temp.Value, d.Kind == DeviceKind.Cpu ? _settings.CpuCriticalTemp : _settings.GpuCriticalTemp));
            }
            if (s.Emergency) severity = 1f;

            string key = _settings.ShowTempInTray && show.HasValue
                ? "t" + show.Value.ToString("0") + "|" + severity.ToString("0.0")
                : "fan|" + (s.Calibration != null);
            if (key == _trayIconKey) return;
            _trayIconKey = key;

            using (Bitmap bmp = _settings.ShowTempInTray && show.HasValue
                                ? DrawTempIcon((int)Math.Round(show.Value), severity)
                                : DrawFanBitmap(SystemInformation.SmallIconSize.Width * 2))
            {
                IntPtr h = bmp.GetHicon();
                Icon icon = Icon.FromHandle(h);
                _tray.Icon = icon;
                if (_trayIconHandle != IntPtr.Zero) DestroyIcon(_trayIconHandle);
                _trayIconHandle = h;
            }
        }

        private static float Severity(float temp, float critical)
        {
            // 0 = cool, 0.5 = warm, 1 = near critical
            if (temp >= critical - 3f) return 1f;
            if (temp >= critical - 15f) return 0.5f;
            return 0f;
        }

        private static Bitmap DrawTempIcon(int temp, float severity)
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width) * 2; // render large; Windows downsamples nicely
            var bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Color bg = severity >= 1f ? Color.FromArgb(211, 47, 47)
                         : severity >= 0.5f ? Color.FromArgb(230, 124, 0)
                         : Color.FromArgb(38, 120, 70);
                using (var b = new SolidBrush(bg))
                using (GraphicsPath path = RoundedRect(new RectangleF(0, 0, size - 1, size - 1), size / 5f))
                    g.FillPath(b, path);

                string text = temp > 99 ? "99" : temp.ToString();
                float fontSize = size * 0.62f;
                using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, font, Brushes.White, new RectangleF(0, size * 0.04f, size, size), sf);
            }
            return bmp;
        }

        internal static Bitmap DrawFanBitmap(int size)
        {
            var bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float c = size / 2f;
                using (var ring = new SolidBrush(Color.FromArgb(33, 99, 196)))
                    g.FillEllipse(ring, 0.5f, 0.5f, size - 1.5f, size - 1.5f);
                using (var blade = new SolidBrush(Color.White))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        GraphicsState st = g.Save();
                        g.TranslateTransform(c, c);
                        g.RotateTransform(i * 90f + 20f);
                        g.FillEllipse(blade, -size * 0.12f, -size * 0.43f, size * 0.26f, size * 0.38f);
                        g.Restore(st);
                    }
                }
                using (var hub = new SolidBrush(Color.FromArgb(33, 99, 196)))
                    g.FillEllipse(hub, c - size * 0.11f, c - size * 0.11f, size * 0.22f, size * 0.22f);
            }
            return bmp;
        }

        private static Icon CreateAppIcon(int size)
        {
            try
            {
                Icon fromExe = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (fromExe != null) return fromExe;
            }
            catch { }
            using (Bitmap bmp = DrawFanBitmap(size))
                return Icon.FromHandle(bmp.GetHicon());
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ------------------------------------------------------------------ windows & events

        private void ShowDashboard()
        {
            if (_dashboard == null || _dashboard.IsDisposed)
            {
                _dashboard = new DashboardForm(_settings, SettingsChanged, ToggleCalibration, () => _engine.CancelCalibration(), _appIcon,
                                               _lighting, _assistant, _learner);
                _dashboard.FormClosed += delegate { _dashboard = null; };
                _dashboard.Show();
                if (_last != null) _dashboard.OnSnapshot(_last);
            }
            else
            {
                if (_dashboard.WindowState == FormWindowState.Minimized) _dashboard.WindowState = FormWindowState.Normal;
                _dashboard.Show();
                _dashboard.Activate();
            }
        }

        /// <summary>The language was switched in Settings: rebuild the tray menu and reopen the dashboard in the new language (10 Dec 2026).</summary>
        private void OnLanguageChanged()
        {
            Post(() =>
            {
                if (_exiting) return;
                Theme.ResetFonts();
                ContextMenuStrip old = _menu;
                _deviceLines.Clear();
                _menu = BuildMenu();
                _tray.ContextMenuStrip = _menu;
                RefreshUpdateItem();
                old.Dispose();
                if (_last != null) UpdateTray(_last);
                if (_dashboard != null && !_dashboard.IsDisposed)
                {
                    bool visible = _dashboard.Visible;
                    int page = _dashboard.CurrentPage;
                    _dashboard.Close();
                    _dashboard = null;
                    if (visible) { ShowDashboard(); if (_dashboard != null) _dashboard.ShowPage(page); }
                }
            });
        }

        private void Balloon(string title, string text, ToolTipIcon icon)
        {
            if (_exiting) return;
            _tray.ShowBalloonTip(6000, title, text, icon);
        }

        private void Post(Action a)
        {
            if (_exiting || _ui.IsDisposed) return;
            try { _ui.BeginInvoke(a); }
            catch (InvalidOperationException) { /* shutting down */ }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                Log.Write("System suspending: returning fans to BIOS control");
                _engine.Pause();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                Log.Write("System resumed: re-initializing hardware in 8 s");
                Post(() =>
                {
                    if (_resumeTimer != null) _resumeTimer.Dispose();
                    _resumeTimer = new Timer { Interval = 8000 };
                    _resumeTimer.Tick += delegate { _resumeTimer.Stop(); _engine.Resume(); };
                    _resumeTimer.Start();
                });
            }
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            Log.Write("Session ending");
            if (_lighting != null) _lighting.Dispose();
            _engine.Stop();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (_lighting == null) return;
            if (e.Reason == SessionSwitchReason.SessionLock) _lighting.SetLocked(true);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _lighting.SetLocked(false);
        }

        public void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            L.Changed -= OnLanguageChanged;
            if (_updateTimer != null) _updateTimer.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            if (_lighting != null) _lighting.Dispose(); // gives RGB devices their own lighting back
            _engine.Stop(); // restores BIOS control for every fan
            _assistant.Dispose();
            _settings.Save();
            if (_dashboard != null && !_dashboard.IsDisposed) _dashboard.Close();
            _tray.Visible = false;
            _tray.Dispose();
            if (_trayIconHandle != IntPtr.Zero) DestroyIcon(_trayIconHandle);
            _ui.Dispose();
            ExitThread();
        }

        /// <summary>Emergency path for unhandled exceptions: put fans back under BIOS control.</summary>
        public void EmergencyRelease()
        {
            try { if (_lighting != null) _lighting.Dispose(); } catch { }
            try { _engine.Stop(); } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ExitApp();
            base.Dispose(disposing);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);
    }
}
