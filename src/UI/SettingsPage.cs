using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FanPilot.Lighting;

namespace FanPilot.UI
{
    /// <summary>Everything else: startup, safety limits, lighting automation and RGB device connections.</summary>
    internal sealed class SettingsPage : Control
    {
        private readonly AppSettings _settings;
        private readonly Action _save;
        private readonly LightingEngine _engine;
        private readonly FormCard _general = new FormCard { Title = L.T("General"), Dot = Theme.Accent };
        private readonly FormCard _lighting = new FormCard { Title = L.T("Lighting & RGB devices"), Dot = Theme.Accent2 };
        private Toggle _startup;
        private Slider _len1, _len2;

        public SettingsPage(AppSettings settings, Action save, LightingEngine engine)
        {
            _settings = settings;
            _save = save;
            _engine = engine;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.Bg;
            BuildGeneral();
            BuildLighting();
            Controls.AddRange(new Control[] { _general, _lighting });
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int g = Theme.S(14), w = (Width - g) / 2;
            _general.SetBounds(0, 0, w, Height);
            _lighting.SetBounds(w + g, 0, Width - w - g, Height);
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }

        private Toggle AddToggle(FormCard c, string label, string hint, bool value, Action<bool> set)
        {
            var t = c.Add(new Toggle { Label = label, Hint = hint, Checked = value });
            t.CheckedChanged += delegate { set(t.Checked); _save(); };
            return t;
        }

        private Slider AddSlider(FormCard c, string label, int min, int max, int value, Func<int, string> fmt, Action<int> set)
        {
            var s = c.Add(new Slider { Label = label, Minimum = min, Maximum = max, Format = fmt });
            s.Value = value;
            s.ValueCommitted += delegate { set(s.Value); _save(); };
            return s;
        }

        private void BuildGeneral()
        {
            AppSettings s = _settings;
            // UI language (10 Dec 2026): "System default" follows the Windows display language; a change applies right away
            _general.Add(new SectionLabel { Title = L.T("Language") });
            var codes = new List<string> { "" };
            var names = new List<string> { L.F("System default ({0})", L.FromCulture(CultureInfo.CurrentUICulture).NativeName) };
            foreach (L.Language lang in L.Languages) { codes.Add(lang.Code); names.Add(lang.NativeName); }
            var language = _general.Add(new Choice { Items = names.ToArray(), Height = Theme.S(40) });
            language.SelectedIndex = Math.Max(0, codes.FindIndex(c => c.Equals(s.Language ?? "", StringComparison.OrdinalIgnoreCase)));
            language.SelectedIndexChanged += delegate
            {
                s.Language = codes[language.SelectedIndex];
                _save();
                L.Apply(s.Language); // the tray app rebuilds its menu and reopens this window in the new language
            };

            _general.Add(new SectionLabel { Title = L.T("Startup & tray") });
            _startup = _general.Add(new Toggle { Label = L.T("Start with Windows"), Hint = L.T("Starts in the tray when you sign in, without a UAC prompt"), Checked = SafeStartup() });
            _startup.CheckedChanged += delegate
            {
                bool ok = _startup.Checked ? StartupManager.Enable(Application.ExecutablePath) : StartupManager.Disable();
                if (!ok) { _startup.Checked = SafeStartup(); }
            };
            AddToggle(_general, L.T("Show temperature in the tray icon"), "", s.ShowTempInTray, v => s.ShowTempInTray = v);
            AddToggle(_general, L.T("Notify about thermal throttling"), L.T("A notification when clocks drop because of heat"), s.NotifyOnThrottle, v => s.NotifyOnThrottle = v);
            AddSlider(_general, L.T("Sensor update interval"), 500, 3000, s.UpdateIntervalMs, v => (v / 1000.0).ToString("0.0") + " s", v => s.UpdateIntervalMs = v);

            _general.Add(new SectionLabel { Title = L.T("Safety limits") });
            _general.Add(new InfoText { Body = L.T("At these temperatures every controlled fan goes to 100% immediately, whatever the mode or curve.") });
            AddSlider(_general, L.T("CPU critical temperature"), 70, 100, (int)s.CpuCriticalTemp, v => v + " °C", v => s.CpuCriticalTemp = v);
            AddSlider(_general, L.T("GPU critical temperature"), 65, 95, (int)s.GpuCriticalTemp, v => v + " °C", v => s.GpuCriticalTemp = v);

            _general.Add(new SectionLabel { Title = L.T("Hardware access") });
            bool pawn = HardwareMonitor.PawnIoInstalled();
            AddToggle(_general, L.T("Use the PawnIO driver when installed"),
                pawn ? L.T("PawnIO is installed. Needed for CPU temperature and motherboard fan headers (CPU, pump, case fans)")
                     : L.T("PawnIO is not installed (pawnio.eu). Without it only GPU fans and USB fan hubs can be controlled"),
                s.UsePawnIo, v => s.UsePawnIo = v);

            _general.Add(new SectionLabel { Title = L.T("Updates") });
            AddToggle(_general, L.T("Check for updates automatically"), L.T("Looks for a new release on GitHub at startup and every 6 hours"), s.AutoCheckUpdates, v => s.AutoCheckUpdates = v);
            AddToggle(_general, L.T("Install updates automatically"), L.T("Installs silently and restarts in the tray. Off: you get a notification and install from the tray menu"), s.AutoInstallUpdates, v => s.AutoInstallUpdates = v);
            _general.Add(new InfoText { Body = "FanPilot " + Application.ProductVersion.Split('+')[0] + ". " +
                L.T("FanPilot never installs a kernel driver itself. With PawnIO installed and this switch on, it reads the CPU sensors and controls the motherboard fan headers; switching it off returns those fans to your BIOS curve right away. GPU fans (through the graphics driver), USB fan hubs and lighting work either way.") +
                "\n\n" + L.T("Settings, logs and the learned thermal model are in %AppData%\\FanPilot.") });
        }

        private void BuildLighting()
        {
            LightingSettings l = _settings.Lighting;
            _lighting.Add(new SectionLabel { Title = L.T("Automation") });
            AddToggle(_lighting, L.T("Lights off when the PC is locked"), "", l.OffWhenLocked, v => l.OffWhenLocked = v);
            AddSlider(_lighting, L.T("Lights off after inactivity"), 0, 120, l.IdleOffMinutes, v => v == 0 ? L.T("Never") : L.F("{0} min", v), v => l.IdleOffMinutes = v);
            AddToggle(_lighting, L.T("Night mode"), L.T("Dim the lights during the hours below"), l.NightEnabled, v => l.NightEnabled = v);
            AddSlider(_lighting, L.T("Night starts"), 0, 1435, l.NightStartMinutes, Clock, v => l.NightStartMinutes = v);
            AddSlider(_lighting, L.T("Night ends"), 0, 1435, l.NightEndMinutes, Clock, v => l.NightEndMinutes = v);
            AddSlider(_lighting, L.T("Night brightness"), 0, 100, l.NightBrightness, v => v + "%", v => l.NightBrightness = v);
            AddToggle(_lighting, L.T("Match the fan preference"), L.T("Silent dims the lights, Performance makes them brighter"), l.FollowFanPreset, v => l.FollowFanPreset = v);
            AddSlider(_lighting, L.T("Animation frame rate"), 10, 60, l.Fps, v => v + " fps", v => l.Fps = v);

            _lighting.Add(new SectionLabel { Title = L.T("MSI Mystic Light (motherboard)") });
            Toggle msi = null;
            msi = AddToggle(_lighting, L.T("Control MSI motherboard RGB"), L.T("Experimental. Close MSI Center first. Your board's own lighting comes back when FanPilot exits"), l.MsiEnabled, v =>
            {
                if (v && ModernDialog.Show(L.T("Control MSI motherboard RGB?"),
                        L.T("FanPilot will talk to your motherboard's RGB controller over USB. It only does this on verified boards, never writes to the board's flash memory, and restores your previous lighting when it exits.") +
                        "\n\n" + L.T("Close MSI Center / Mystic Light first so the two programs don't fight."),
                        new[] { L.T("Cancel"), L.T("Turn on") }, 1) != 1)
                {
                    v = false;
                    msi.Checked = false;
                }
                l.MsiEnabled = v;
            });
            _lighting.Add(new InfoText { Body = L.T("Set how many LEDs are on each 5 V ARGB header (up to 40). If you're not sure, leave it at 30; extra LEDs simply stay dark.") });
            string msiKey = "msi:7E26";
            _len1 = AddSlider(_lighting, L.T("JRAINBOW1 LEDs"), 1, 40, l.LedCount(msiKey + "#2", 30), v => v.ToString(), v => l.SetLedCount(msiKey + "#2", v));
            _len2 = AddSlider(_lighting, L.T("JRAINBOW2 LEDs"), 1, 40, l.LedCount(msiKey + "#3", 30), v => v.ToString(), v => l.SetLedCount(msiKey + "#3", v));

            _lighting.Add(new SectionLabel { Title = L.T("OpenRGB (RAM, GPU, coolers, peripherals …)") });
            AddToggle(_lighting, L.T("Connect to OpenRGB"), L.T("Start OpenRGB and turn on its SDK server (SDK Server tab › Start Server)"), l.OpenRgbEnabled, v => l.OpenRgbEnabled = v);
            AddSlider(_lighting, L.T("OpenRGB port"), 1024, 65535, l.OpenRgbPort, v => v.ToString(), v => l.OpenRgbPort = v);

            _lighting.Add(new SectionLabel { Title = L.T("Windows Dynamic Lighting") });
            AddToggle(_lighting, L.T("Use Dynamic Lighting devices"), L.T("Windows only lets FanPilot light these while its window is active"), l.DynamicLightingEnabled, v => l.DynamicLightingEnabled = v);
        }

        private static string Clock(int minutes) { return (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00"); }

        private static bool SafeStartup() { try { return StartupManager.IsEnabled(); } catch { return false; } }
    }
}
