using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FanPilot.Ai;
using FanPilot.Lighting;
using FanPilot.UI;

namespace FanPilot
{
    /// <summary>Main window: sidebar navigation with Overview, Lighting, Fans, AI and Settings pages.</summary>
    internal sealed class DashboardForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action _settingsChanged;
        private readonly Action _calibrate;
        private readonly Action _cancelCalibration;

        private readonly Sidebar _sidebar = new Sidebar();
        private readonly Panel _overview = new BufferedPanel();
        private readonly GaugeCard _cpu = new GaugeCard { Title = "CPU", Accent = Theme.Cpu };
        private readonly GaugeCard _gpu = new GaugeCard { Title = "GPU", Accent = Theme.Gpu };
        private readonly PreferenceCard _pref = new PreferenceCard();
        private readonly ChartCard _chart = new ChartCard();
        private readonly FanListCard _fans = new FanListCard();
        private readonly SegmentedControl _mode = new SegmentedControl();
        private readonly PillButton _calibrateButton = new PillButton { Text = L.T("Calibrate fans"), Primary = true };
        private readonly PillButton _hideButton = new PillButton { Text = L.T("Hide to tray") };
        private readonly LightingPage _lightingPage;
        private readonly FansPage _fansPage;
        private readonly AiPage _aiPage;
        private readonly SettingsPage _settingsPage;
        private readonly Control[] _pages;
        private readonly string[] PageTitles = L.All(new[] { L.N("Overview"), L.N("Lighting"), L.N("Fans"), L.N("AI"), L.N("Settings") });

        private readonly Timer _anim = new Timer { Interval = 33 };
        private readonly Timer _saveDebounce = new Timer { Interval = 400 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private float _logoSpeed = 60f;
        private string _status = L.T("Starting…");
        private Color _statusColor = Theme.ForeDim;
        private int _page;
        private bool _calibrating;

        public DashboardForm(AppSettings settings, Action settingsChanged, Action calibrate, Action cancelCalibration, Icon icon,
                             LightingEngine lighting, EffectAssistant assistant, ThermalLearner learner)
        {
            _settings = settings;
            _settingsChanged = settingsChanged;
            _calibrate = calibrate;
            _cancelCalibration = cancelCalibration;

            Text = "FanPilot";
            Icon = icon;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fore;
            Font = Theme.Font(9.5f);
            DoubleBuffered = true;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(Theme.S(1180), Theme.S(720));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(1420), (int)(wa.Width * 0.94)), Math.Min(Theme.S(880), (int)(wa.Height * 0.94)));

            // ---- overview (the original dashboard)
            _mode.SetItems(L.T("Automatic"), L.T("Full speed"), L.T("BIOS control"));
            _mode.SelectedIndexChanged += delegate
            {
                _settings.Mode = (OperatingMode)_mode.SelectedIndex;
                _pref.Active = _settings.Mode == OperatingMode.Automatic;
                _settingsChanged();
                UpdateSubtitle();
            };
            _pref.ValueChanging += v => { _settings.Preference = v; UpdateSubtitle(); _saveDebounce.Stop(); _saveDebounce.Start(); };
            _pref.ValueCommitted += v =>
            {
                _settings.Preference = v;
                if (_settings.Mode != OperatingMode.Automatic) { _settings.Mode = OperatingMode.Automatic; _mode.SelectedIndex = 0; _pref.Active = true; }
                _saveDebounce.Stop();
                _settingsChanged();
                UpdateSubtitle();
            };
            _saveDebounce.Tick += delegate { _saveDebounce.Stop(); _settingsChanged(); };
            _fans.RoleChosen += (id, role, pct, sourceId) =>
            {
                FanConfig cfg = _settings.GetOrCreateFan(id);
                cfg.Role = role;
                cfg.SourceId = sourceId ?? "";
                if (role == FanRole.Fixed) cfg.FixedPercent = pct;
                _settingsChanged();
            };
            _fans.Renamed += (id, name) => { _settings.GetOrCreateFan(id).CustomName = name; _settingsChanged(); };
            _overview.BackColor = Theme.Bg;
            _overview.Controls.AddRange(new Control[] { _cpu, _gpu, _pref, _chart, _fans });
            _overview.Resize += delegate { LayoutOverview(); };

            // ---- other pages
            _lightingPage = new LightingPage(settings, settingsChanged, lighting, assistant);
            _fansPage = new FansPage(settings, settingsChanged);
            _aiPage = new AiPage(settings, settingsChanged, learner, assistant);
            _settingsPage = new SettingsPage(settings, settingsChanged, lighting);
            _pages = new Control[] { _overview, _lightingPage, _fansPage, _aiPage, _settingsPage };

            _sidebar.Items.AddRange(PageTitles);
            _sidebar.SelectedIndexChanged += delegate { ShowPage(_sidebar.SelectedIndex); };

            _calibrateButton.Click += delegate
            {
                if (_calibrating) _cancelCalibration(); else _calibrate();
            };
            _hideButton.Click += delegate { Close(); };

            Controls.Add(_sidebar);
            foreach (Control p in _pages) { p.Visible = false; Controls.Add(p); }
            Controls.AddRange(new Control[] { _mode, _calibrateButton, _hideButton });
            ReloadSettings();
            ShowPage(0);
            LayoutAll();

            _anim.Tick += delegate { AnimateFrame(); };
            _anim.Start();
        }

        private sealed class BufferedPanel : Panel
        {
            public BufferedPanel() { DoubleBuffered = true; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        }

        /// <summary>Index of the page on screen (0 = Overview … 4 = Settings).</summary>
        public int CurrentPage { get { return _page; } }

        public void ShowPage(int i)
        {
            _page = Math.Max(0, Math.Min(_pages.Length - 1, i));
            _sidebar.SelectedIndex = _page;
            for (int k = 0; k < _pages.Length; k++) _pages[k].Visible = k == _page;
            _mode.Visible = _page == 0;
            if (_page == 1) _lightingPage.Refresh2();
            Invalidate(HeaderRect);
        }

        // ------------------------------------------------------------------ layout

        private static int P { get { return Theme.S(20); } }
        private static int G { get { return Theme.S(14); } }
        private static int SideW { get { return Theme.S(224); } }
        private static int HeaderH { get { return Theme.S(62); } }
        private static int FooterH { get { return Theme.S(42); } }
        private Rectangle HeaderRect { get { return new Rectangle(SideW, 0, ClientSize.Width - SideW, P + HeaderH); } }
        private Rectangle FooterRect { get { return new Rectangle(SideW, ClientSize.Height - P - FooterH, ClientSize.Width - SideW, FooterH + P); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutAll();
            Invalidate();
        }

        private void LayoutAll()
        {
            if (_pages == null) return;
            int w = ClientSize.Width, h = ClientSize.Height;
            _sidebar.SetBounds(0, 0, SideW, h);
            int x = SideW + P, top = P + HeaderH, bottom = h - P - FooterH - G;
            var content = new Rectangle(x, top, w - x - P, Math.Max(Theme.S(200), bottom - top));
            foreach (Control p in _pages) p.Bounds = content;

            _mode.Bounds = new Rectangle(w - P - Theme.S(360), P + (HeaderH - Theme.S(40)) / 2 - Theme.S(4), Theme.S(360), Theme.S(40));
            _hideButton.SizeToText();
            _calibrateButton.SizeToText();
            int by = h - P - _hideButton.Height + Theme.S(2);
            _hideButton.Location = new Point(w - P - _hideButton.Width, by);
            _calibrateButton.Location = new Point(_hideButton.Left - Theme.S(10) - _calibrateButton.Width, by);
        }

        private void LayoutOverview()
        {
            int w = _overview.Width, h = _overview.Height;
            int leftW = Math.Min(Theme.S(430), w * 40 / 100);
            int gaugeH = Math.Max(Theme.S(140), Math.Min(Theme.S(176), (h - 2 * G) * 30 / 100));
            _cpu.Bounds = new Rectangle(0, 0, leftW, gaugeH);
            _gpu.Bounds = new Rectangle(0, gaugeH + G, leftW, gaugeH);
            int prefTop = 2 * (gaugeH + G);
            _pref.Bounds = new Rectangle(0, prefTop, leftW, Math.Max(Theme.S(120), h - prefTop));
            int rx = leftW + G, rw = w - rx;
            int chartH = Math.Max(Theme.S(180), h * 40 / 100);
            _chart.Bounds = new Rectangle(rx, 0, rw, chartH);
            _fans.Bounds = new Rectangle(rx, chartH + G, rw, Math.Max(Theme.S(120), h - chartH - G));
        }

        // ------------------------------------------------------------------ painting (header + footer)

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Theme.Bg);

            var glowRect = new RectangleF(SideW - Theme.Sf(200), -Theme.Sf(280), Theme.Sf(820), Theme.Sf(420));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(glowRect);
                using (var pg = new PathGradientBrush(path) { CenterColor = Theme.Alpha(Theme.Accent, 34), SurroundColors = new[] { Theme.Alpha(Theme.Accent, 0) } })
                    g.FillEllipse(pg, glowRect);
            }

            float tx = SideW + P;
            Theme.Text(g, PageTitles[_page], Theme.Semi(19f), Theme.Fore, tx, P + Theme.Sf(4));
            Theme.Text(g, PageSubtitle(), Theme.Font(9f), Theme.ForeDim, tx + Theme.Sf(1), P + Theme.Sf(38));

            float fy = ClientSize.Height - P - FooterH / 2f + Theme.Sf(2);
            float d = Theme.Sf(9);
            using (var glow = new SolidBrush(Theme.Alpha(_statusColor, 60)))
                g.FillEllipse(glow, tx - Theme.Sf(3), fy - d / 2f - Theme.Sf(3), d + Theme.Sf(6), d + Theme.Sf(6));
            using (var b = new SolidBrush(_statusColor))
                g.FillEllipse(b, tx, fy - d / 2f, d, d);
            float statusW = _calibrateButton.Left - tx - Theme.Sf(40);
            Theme.Text(g, _status, Theme.Font(9.5f), Theme.ForeDim,
                new RectangleF(tx + Theme.Sf(20), fy - Theme.Sf(11), Math.Max(10, statusW), Theme.Sf(22)), ContentAlignment.MiddleLeft);
        }

        private string PageSubtitle()
        {
            switch (_page)
            {
                case 1: return L.T("Effects for every RGB device, reacting to your PC, music and screen");
                case 2: return L.T("Choose how each fan is controlled, or draw your own curve");
                case 3: return L.T("Local AI that learns your PC and designs lighting. Nothing leaves your computer");
                case 4: return L.T("Startup, safety limits, language, lighting automation and device connections");
                default: return L.T("Live temperatures, clocks and fans");
            }
        }

        private void AnimateFrame()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, now - _lastFrame);
            _lastFrame = now;
            _sidebar.LogoAngle = (_sidebar.LogoAngle + _logoSpeed * dt) % 360f;
            _sidebar.Invalidate(new Rectangle(0, 0, SideW, Theme.S(80)));
            switch (_page)
            {
                case 0:
                    _cpu.Animate(dt); _gpu.Animate(dt); _pref.Animate(dt); _mode.Animate(dt); _fans.Animate(dt);
                    break;
                case 1: _lightingPage.Animate(dt); break;
                case 3: _aiPage.Animate(); break;
            }
        }

        // ------------------------------------------------------------------ data

        public void ReloadSettings()
        {
            _mode.SelectedIndex = (int)_settings.Mode;
            _pref.Value = _settings.Preference;
            _pref.Active = _settings.Mode == OperatingMode.Automatic;
            _pref.CpuCritical = _settings.CpuCriticalTemp;
            _pref.GpuCritical = _settings.GpuCriticalTemp;
            UpdateSubtitle();
        }

        private void UpdateSubtitle()
        {
            string mode = _settings.Mode == OperatingMode.Automatic ? L.T("Automatic") + " · " + AppSettings.PresetName(_settings.Preference)
                        : _settings.Mode == OperatingMode.FullSpeed ? L.T("Full speed") : L.T("BIOS control");
            if (mode != _sidebar.Subtitle) { _sidebar.Subtitle = mode; _sidebar.Invalidate(); }
        }

        public void OnSnapshot(SystemSnapshot s)
        {
            if (IsDisposed) return;

            _cpu.SetDevices(s.Cpus, _settings.CpuCriticalTemp);
            _gpu.SetDevices(s.Gpus, _settings.GpuCriticalTemp);
            _chart.SetLabels(s.Cpus.Count > 1 ? L.T("CPU max") : "CPU", s.Gpus.Count(g => !g.IsIntegrated) > 1 ? L.T("GPU max") : "GPU");
            _chart.Add(s.Cpu != null ? s.Cpu.Temp : null, s.Gpu != null ? s.Gpu.Temp : null, s.AverageCommandedDuty);
            _fans.EmptyHint = s.DriverActive ? L.T("No controllable fans found.")
                : L.T("No controllable fans found.") + " " + L.T("Motherboard fan headers need the PawnIO driver (pawnio.eu); without it they follow your BIOS fan curve.");
            _fans.SetDevices(s.Cpus, s.Gpus);
            _fans.SetFans(s.Fans);
            _fansPage.OnSnapshot(s);
            _logoSpeed = 40f + (s.AverageCommandedDuty ?? 30f) * 6f;
            UpdateSubtitle();

            bool calibrating = s.Calibration != null;
            _calibrating = calibrating;
            string calText = calibrating ? L.T("Cancel calibration") : L.T("Calibrate fans");
            if (_calibrateButton.Text != calText) { _calibrateButton.Text = calText; LayoutAll(); }
            _mode.Enabled = !calibrating;

            string status;
            Color color;
            int optimizing = s.Fans.Count(f => f.Commanded.HasValue);
            string ai = s.AiActive ? "  ·  " + L.T("AI tuning on") : "";
            if (calibrating) { status = s.Calibration; color = Theme.Accent; }
            else if (s.Error != null) { status = s.Error; color = Theme.Danger; }
            else if (s.Emergency) { status = L.T("High temperature: fans boosted"); color = Theme.Danger; }
            else if (s.CpuThrottling || s.GpuThrottling)
            {
                string who = string.Join(", ", s.Cpus.Concat(s.Gpus).Where(d => d.Throttling).Select(d => d.Label).ToArray());
                status = L.F("Possible thermal throttling ({0}): fans boosted", who);
                color = Theme.Warn;
            }
            else if (s.Fans.All(f => !f.Controllable)) { status = L.T("Monitoring only: no controllable fans found"); color = Theme.Warn; }
            else if (s.Mode == OperatingMode.BiosDefault) { status = L.T("Fans are under BIOS / driver control"); color = Theme.ForeDim; }
            else if (s.Mode == OperatingMode.FullSpeed) { status = L.T("All fans at full speed"); color = Theme.Warn; }
            else
            {
                status = (optimizing == 1 ? L.F("Optimizing {0} fan", optimizing) : L.F("Optimizing {0} fans", optimizing)) + ai;
                if (s.Fans.Any(f => f.Controllable && !(f.Config != null && f.Config.Calibrated)))
                    status += "  ·  " + L.T("Tip: calibrate once so FanPilot learns each fan's quietest speed");
                color = Theme.Good;
            }

            if (status != _status || color != _statusColor)
            {
                _status = status;
                _statusColor = color;
                Invalidate(FooterRect);
            }
        }

        internal static string FormatClock(float mhz)
        {
            return mhz >= 1000 ? (mhz / 1000f).ToString("0.00") + " GHz" : mhz.ToString("0") + " MHz";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _anim.Stop();
            _anim.Dispose();
            if (_saveDebounce.Enabled)
            {
                _saveDebounce.Stop();
                _settingsChanged();
            }
            _saveDebounce.Dispose();
            base.OnFormClosed(e);
        }
    }
}
