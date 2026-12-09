using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FanPilot.UI;

namespace FanPilot
{
    /// <summary>Main window: dark, custom-drawn dashboard opened from the tray icon.</summary>
    internal sealed class DashboardForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action _settingsChanged;
        private readonly Action _calibrate;
        private readonly Action _cancelCalibration;

        private readonly GaugeCard _cpu = new GaugeCard { Title = "CPU", Accent = Theme.Cpu };
        private readonly GaugeCard _gpu = new GaugeCard { Title = "GPU", Accent = Theme.Gpu };
        private readonly PreferenceCard _pref = new PreferenceCard();
        private readonly ChartCard _chart = new ChartCard();
        private readonly FanListCard _fans = new FanListCard();
        private readonly SegmentedControl _mode = new SegmentedControl();
        private readonly PillButton _calibrateButton = new PillButton { Text = "Calibrate fans", Primary = true };
        private readonly PillButton _hideButton = new PillButton { Text = "Hide to tray" };

        private readonly Timer _anim = new Timer { Interval = 33 };
        private readonly Timer _saveDebounce = new Timer { Interval = 400 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private float _logoAngle, _logoSpeed = 60f;
        private string _status = "Starting…";
        private Color _statusColor = Theme.ForeDim;
        private string _subtitle = "";

        public DashboardForm(AppSettings settings, Action settingsChanged, Action calibrate, Action cancelCalibration, Icon icon)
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
            MinimumSize = new Size(Theme.S(980), Theme.S(660));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(1160), (int)(wa.Width * 0.94)), Math.Min(Theme.S(800), (int)(wa.Height * 0.94)));

            _mode.SetItems("Automatic", "Full speed", "BIOS control");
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
            _fans.Renamed += (id, name) =>
            {
                _settings.GetOrCreateFan(id).CustomName = name;
                _settingsChanged();
            };

            _calibrateButton.Click += delegate
            {
                if (_calibrateButton.Text.StartsWith("Cancel")) _cancelCalibration(); else _calibrate();
            };
            _hideButton.Click += delegate { Close(); };

            Controls.AddRange(new Control[] { _cpu, _gpu, _pref, _chart, _fans, _mode, _calibrateButton, _hideButton });
            ReloadSettings();
            LayoutCards();

            _anim.Tick += delegate { AnimateFrame(); };
            _anim.Start();
        }

        // ------------------------------------------------------------------ layout

        private static int P { get { return Theme.S(20); } }
        private static int G { get { return Theme.S(14); } }
        private static int HeaderH { get { return Theme.S(58); } }
        private static int FooterH { get { return Theme.S(42); } }
        private Rectangle HeaderRect { get { return new Rectangle(0, 0, ClientSize.Width, P + HeaderH); } }
        private Rectangle FooterRect { get { return new Rectangle(0, ClientSize.Height - P - FooterH, ClientSize.Width, FooterH + P); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
            Invalidate();
        }

        private void LayoutCards()
        {
            if (_cpu == null) return;
            int w = ClientSize.Width, h = ClientSize.Height;
            int top = P + HeaderH;
            int bottom = h - P - FooterH - G;
            int leftW = Theme.S(410);
            int colH = bottom - top;

            int gaugeH = Math.Max(Theme.S(140), Math.Min(Theme.S(176), (colH - 2 * G) * 30 / 100));
            _cpu.Bounds = new Rectangle(P, top, leftW, gaugeH);
            _gpu.Bounds = new Rectangle(P, top + gaugeH + G, leftW, gaugeH);
            int prefTop = top + 2 * (gaugeH + G);
            _pref.Bounds = new Rectangle(P, prefTop, leftW, Math.Max(Theme.S(120), bottom - prefTop));

            int rx = P + leftW + G, rw = w - rx - P;
            int chartH = Math.Max(Theme.S(180), colH * 40 / 100);
            _chart.Bounds = new Rectangle(rx, top, rw, chartH);
            _fans.Bounds = new Rectangle(rx, top + chartH + G, rw, Math.Max(Theme.S(120), bottom - top - chartH - G));

            _mode.Bounds = new Rectangle(w - P - Theme.S(360), P + (HeaderH - Theme.S(40)) / 2 - Theme.S(4), Theme.S(360), Theme.S(40));

            _hideButton.SizeToText();
            _calibrateButton.SizeToText();
            int by = h - P - _hideButton.Height + Theme.S(2);
            _hideButton.Location = new Point(w - P - _hideButton.Width, by);
            _calibrateButton.Location = new Point(_hideButton.Left - Theme.S(10) - _calibrateButton.Width, by);
        }

        // ------------------------------------------------------------------ painting (header + footer)

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Theme.Bg);

            // soft accent glow behind the header
            var glowRect = new RectangleF(-Theme.Sf(220), -Theme.Sf(280), Theme.Sf(820), Theme.Sf(420));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(glowRect);
                using (var pg = new PathGradientBrush(path) { CenterColor = Theme.Alpha(Theme.Accent, 40), SurroundColors = new[] { Theme.Alpha(Theme.Accent, 0) } })
                    g.FillEllipse(pg, glowRect);
            }

            // logo
            var logo = new RectangleF(P, P + (HeaderH - Theme.Sf(44)) / 2f - Theme.Sf(4), Theme.Sf(44), Theme.Sf(44));
            using (var lg = new LinearGradientBrush(logo, Theme.Accent, Theme.Accent2, LinearGradientMode.ForwardDiagonal))
                Theme.FillRound(g, lg, logo, Theme.Sf(13));
            Theme.DrawFan(g, RectangleF.Inflate(logo, -Theme.Sf(9), -Theme.Sf(9)), _logoAngle, Color.White, 4);

            float tx = logo.Right + Theme.Sf(14);
            Theme.Text(g, "FanPilot", Theme.Semi(17f), Theme.Fore, tx, logo.Y - Theme.Sf(3));
            Theme.Text(g, _subtitle, Theme.Font(9f), Theme.ForeDim, tx + Theme.Sf(1), logo.Y + Theme.Sf(27));

            // footer status
            float fy = ClientSize.Height - P - FooterH / 2f + Theme.Sf(2);
            float d = Theme.Sf(9);
            using (var glow = new SolidBrush(Theme.Alpha(_statusColor, 60)))
                g.FillEllipse(glow, P - Theme.Sf(3), fy - d / 2f - Theme.Sf(3), d + Theme.Sf(6), d + Theme.Sf(6));
            using (var b = new SolidBrush(_statusColor))
                g.FillEllipse(b, P, fy - d / 2f, d, d);
            float statusW = _calibrateButton.Left - P - Theme.Sf(40);
            Theme.Text(g, _status, Theme.Font(9.5f), Theme.ForeDim,
                new RectangleF(P + Theme.Sf(20), fy - Theme.Sf(11), Math.Max(10, statusW), Theme.Sf(22)), ContentAlignment.MiddleLeft);
        }

        private void AnimateFrame()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, now - _lastFrame);
            _lastFrame = now;
            _cpu.Animate(dt);
            _gpu.Animate(dt);
            _pref.Animate(dt);
            _mode.Animate(dt);
            _fans.Animate(dt);
            _logoAngle = (_logoAngle + _logoSpeed * dt) % 360f;
            Invalidate(new Rectangle(P, P, Theme.S(50), HeaderH));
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
            string mode = _settings.Mode == OperatingMode.Automatic ? "Automatic · " + AppSettings.PresetName(_settings.Preference)
                        : _settings.Mode == OperatingMode.FullSpeed ? "Full speed" : "BIOS control";
            if (mode != _subtitle) { _subtitle = mode; Invalidate(HeaderRect); }
        }

        public void OnSnapshot(SystemSnapshot s)
        {
            if (IsDisposed) return;

            _cpu.SetDevices(s.Cpus, _settings.CpuCriticalTemp);
            _gpu.SetDevices(s.Gpus, _settings.GpuCriticalTemp);
            // chart shows the hottest CPU / GPU when there are several
            _chart.SetLabels(s.Cpus.Count > 1 ? "CPU max" : "CPU", s.Gpus.Count(g => !g.IsIntegrated) > 1 ? "GPU max" : "GPU");
            _chart.Add(s.Cpu != null ? s.Cpu.Temp : null, s.Gpu != null ? s.Gpu.Temp : null, s.AverageCommandedDuty);
            _fans.EmptyHint = s.PawnIoInstalled == false
                ? "No controllable fans yet. Install the free PawnIO driver (pawnio.eu) for motherboard fan control, then restart FanPilot."
                : "No fans were detected on this system. FanPilot keeps monitoring temperatures.";
            _fans.SetDevices(s.Cpus, s.Gpus);
            _fans.SetFans(s.Fans);
            _logoSpeed = 40f + (s.AverageCommandedDuty ?? 30f) * 6f;
            UpdateSubtitle();

            bool calibrating = s.Calibration != null;
            string calText = calibrating ? "Cancel calibration" : "Calibrate fans";
            if (_calibrateButton.Text != calText) { _calibrateButton.Text = calText; LayoutCards(); }
            _mode.Enabled = !calibrating;

            string status;
            Color color;
            int optimizing = s.Fans.Count(f => f.Commanded.HasValue);
            if (calibrating) { status = s.Calibration; color = Theme.Accent; }
            else if (s.Error != null) { status = s.Error; color = Theme.Danger; }
            else if (s.Emergency) { status = "High temperature: fans boosted"; color = Theme.Danger; }
            else if (s.CpuThrottling || s.GpuThrottling)
            {
                string who = string.Join(", ", s.Cpus.Concat(s.Gpus).Where(d => d.Throttling).Select(d => d.Label).ToArray());
                status = "Possible thermal throttling (" + who + "): fans boosted";
                color = Theme.Warn;
            }
            else if (s.Fans.All(f => !f.Controllable) && s.PawnIoInstalled == false) { status = "Install the PawnIO driver (pawnio.eu) to control motherboard fans"; color = Theme.Warn; }
            else if (s.Fans.All(f => !f.Controllable)) { status = "Monitoring only: no controllable fans found"; color = Theme.Warn; }
            else if (s.Mode == OperatingMode.BiosDefault) { status = "Fans are under BIOS / driver control"; color = Theme.ForeDim; }
            else if (s.Mode == OperatingMode.FullSpeed) { status = "All fans at full speed"; color = Theme.Warn; }
            else if (s.Fans.Any(f => f.Controllable && !(f.Config != null && f.Config.Calibrated)))
            { status = "Optimizing " + optimizing + " fans  ·  Tip: calibrate once so FanPilot learns each fan's quietest speed"; color = Theme.Good; }
            else { status = "Optimizing " + optimizing + " fans"; color = Theme.Good; }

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
