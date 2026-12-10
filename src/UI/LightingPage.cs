using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using FanPilot.Ai;
using FanPilot.Lighting;

namespace FanPilot.UI
{
    /// <summary>Lighting: devices, effect gallery, live preview, AI prompt and the effect editor.</summary>
    internal sealed class LightingPage : Control
    {
        private readonly AppSettings _settings;
        private readonly Action _save;
        private readonly LightingEngine _engine;
        private readonly EffectAssistant _assistant;

        private readonly DeviceListCard _devices;
        private readonly EffectGallery _gallery = new EffectGallery();
        private readonly PreviewCard _preview = new PreviewCard();
        private readonly CardHost _ai = new CardHost { Title = L.T("Describe an effect"), Dot = Theme.Accent2 };
        private readonly TextField _prompt = new TextField { Placeholder = L.T("e.g. slow ocean waves that turn red when the GPU gets hot") };
        private readonly PillButton _create = new PillButton { Text = L.T("Create"), Primary = true };
        private readonly InfoText _aiStatus = new InfoText { Body = "" };
        private readonly FormCard _editor = new FormCard { Title = L.T("Effect"), Dot = Theme.Accent };
        private readonly System.Windows.Forms.Timer _debounce = new System.Windows.Forms.Timer { Interval = 350 };
        private CancellationTokenSource _aiCts;

        private string _target;          // null = global/synced effect, else zone key
        private bool _loading;

        // editor rows
        private Label _editorTitle;
        private InfoText _editorDesc;
        private ColorStrip _colors;
        private Slider _speed, _bright, _size, _density, _from, _to, _strength;
        private Choice _direction, _react, _reactMode;
        private ColorStrip _reactColor;
        private Toggle _own;

        private static readonly string[] ReactNames = { L.N("Nothing"), L.N("Hottest temperature"), L.N("CPU temperature"), L.N("GPU temperature"), L.N("CPU load"), L.N("GPU load"), L.N("Fan speed"), L.N("Music level"), L.N("Music bass") };
        private static readonly string[] ModeNames = { L.N("Tint toward a color"), L.N("Brightness"), L.N("Speed"), L.N("Shift hue") };
        private static readonly string[] DirNames = { L.N("Forward"), L.N("Reverse"), L.N("From the center"), L.N("Toward the center") };

        public LightingPage(AppSettings settings, Action save, LightingEngine engine, EffectAssistant assistant)
        {
            _settings = settings;
            _save = save;
            _engine = engine;
            _assistant = assistant;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.Bg;

            _devices = new DeviceListCard(engine, settings);
            _devices.ZoneSelected += key => { _target = key; LoadEditor(); };
            _devices.ZoneToggled += key =>
            {
                ZoneAssignment z = _settings.Lighting.GetOrCreateZone(key);
                z.Enabled = !z.Enabled;
                _save();
            };
            _devices.ResetSelection += () => { _target = null; LoadEditor(); };

            _gallery.EffectPicked += id =>
            {
                EffectSettings cur = Current();
                EffectInfo info = Effects.Get(id);
                cur.EffectId = id;
                if (info.UsesColors && (cur.Colors.Count == 0 || !ColorsSuit(cur, info))) cur.Colors = new List<string>(info.DefaultColors);
                if (info.DrivenBy == ReactSource.HottestTemp) { cur.ReactFrom = 40; cur.ReactTo = 85; }
                _save();
                LoadEditor();
            };

            _preview.Engine = engine;
            _preview.SettingsFor = () => Current();
            _preview.BrightnessChanged += v => { _settings.Lighting.Brightness = v; Debounced(); };
            _preview.SyncChanged += on => { _settings.Lighting.SyncAll = on; if (on) _target = null; _save(); LoadEditor(); };
            _preview.LightingToggled += on => { _settings.Lighting.Enabled = on; _save(); };
            _preview.ProfileAction += OnProfileAction;

            _ai.Controls.Add(_prompt);
            _ai.Controls.Add(_create);
            _ai.Controls.Add(_aiStatus);
            _aiStatus.BackColor = Theme.Card;
            _create.Click += delegate { CreateFromPrompt(); };
            _prompt.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CreateFromPrompt(); } };
            _ai.LayoutChildren = r =>
            {
                _create.SizeToText();
                _create.Location = new Point(r.Right - _create.Width, r.Y);
                _prompt.SetBounds(r.X, r.Y, _create.Left - r.X - Theme.S(10), _create.Height + Theme.S(4));
                _aiStatus.SetBounds(r.X, _prompt.Bottom + Theme.S(8), r.Width, Math.Max(Theme.S(18), r.Bottom - _prompt.Bottom - Theme.S(8)));
            };
            UpdateAiHint();

            BuildEditor();
            Controls.AddRange(new Control[] { _devices, _ai, _preview, _gallery, _editor });
            _debounce.Tick += delegate { _debounce.Stop(); _save(); };
            LoadEditor();
        }

        private static bool ColorsSuit(EffectSettings cur, EffectInfo info)
        {
            return info.DefaultColors.Length <= 1 || cur.Colors.Count >= 2;
        }

        // ------------------------------------------------------------ layout

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int g = Theme.S(14), w = Width, h = Height;
            int left = Math.Min(Theme.S(330), w / 4 + Theme.S(40));
            int right = Math.Min(Theme.S(340), w / 4 + Theme.S(40));
            int midX = left + g, midW = Math.Max(Theme.S(300), w - left - right - 2 * g);
            _devices.SetBounds(0, 0, left, h);
            _ai.SetBounds(midX, 0, midW, Theme.S(124));
            _preview.SetBounds(midX, _ai.Bottom + g, midW, Theme.S(176));
            _gallery.SetBounds(midX, _preview.Bottom + g, midW, Math.Max(Theme.S(160), h - _preview.Bottom - g));
            _editor.SetBounds(midX + midW + g, 0, Math.Max(Theme.S(240), w - midX - midW - g), h);
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }

        // ------------------------------------------------------------ editing target

        private EffectSettings Current()
        {
            LightingSettings l = _settings.Lighting;
            if (_target == null || l.SyncAll) return l.Global;
            ZoneAssignment z = l.GetOrCreateZone(_target);
            return z.UseGlobal ? l.Global : z.Effect;
        }

        private void Debounced() { _debounce.Stop(); _debounce.Start(); }

        private void BuildEditor()
        {
            _editorTitle = new Label { Height = Theme.S(30), ForeColor = Theme.Fore, Font = Theme.Semi(12f), BackColor = Theme.Card, AutoEllipsis = true };
            _editor.Add(_editorTitle);
            _editorDesc = _editor.Add(new InfoText { Tint = Theme.ForeFaint });
            _own = _editor.Add(new Toggle { Label = L.T("Own effect for this zone"), Hint = L.T("Off: follows the main effect") });
            _own.CheckedChanged += delegate
            {
                if (_loading || _target == null) return;
                ZoneAssignment z = _settings.Lighting.GetOrCreateZone(_target);
                z.UseGlobal = !_own.Checked;
                if (!z.UseGlobal && z.Effect == null) z.Effect = _settings.Lighting.Global.Clone();
                _save();
                LoadEditor();
            };
            _colors = _editor.Add(new ColorStrip());
            _colors.ColorsChanged += delegate { if (_loading) return; Current().Colors = _colors.Colors; _save(); };
            _speed = AddSlider(L.T("Speed"), v => v + "%", (s, v) => s.Speed = v);
            _bright = AddSlider(L.T("Brightness"), v => v + "%", (s, v) => s.Brightness = v);
            _size = AddSlider(L.T("Size"), v => v + "%", (s, v) => s.Size = v);
            _density = AddSlider(L.T("Amount"), v => v + "%", (s, v) => s.Density = v);
            _direction = _editor.Add(new Choice { Label = L.T("Direction"), Items = L.All(DirNames) });
            _direction.SelectedIndexChanged += delegate { if (_loading) return; Current().Direction = (EffectDirection)_direction.SelectedIndex; _save(); };

            _editor.Add(new SectionLabel { Title = L.T("React to your PC"), Text2 = "", Height = Theme.S(34) });
            _react = _editor.Add(new Choice { Label = L.T("React to"), Items = L.All(ReactNames) });
            _react.SelectedIndexChanged += delegate { if (_loading) return; Current().React = (ReactSource)_react.SelectedIndex; _save(); LoadEditor(); };
            _reactMode = _editor.Add(new Choice { Label = L.T("Effect"), Items = L.All(ModeNames) });
            _reactMode.SelectedIndexChanged += delegate { if (_loading) return; Current().ReactMode = (ReactMode)_reactMode.SelectedIndex; _save(); LoadEditor(); };
            _reactColor = _editor.Add(new ColorStrip { Label = L.T("Tint color") });
            _reactColor.ColorsChanged += delegate
            {
                if (_loading) return;
                List<string> c = _reactColor.Colors;
                if (c.Count > 0) Current().ReactColor = c[c.Count - 1];
                _save(); LoadEditor();
            };
            _from = AddSlider(L.T("Starts at"), v => v.ToString(), (s, v) => s.ReactFrom = v, 120);
            _to = AddSlider(L.T("Full effect at"), v => v.ToString(), (s, v) => s.ReactTo = v, 120);
            _strength = AddSlider(L.T("Strength"), v => v + "%", (s, v) => s.ReactStrength = v);
        }

        private Slider AddSlider(string label, Func<int, string> fmt, Action<EffectSettings, int> set, int max = 100)
        {
            var sl = _editor.Add(new Slider { Label = label, Format = fmt, Maximum = max });
            sl.ValueChanged += delegate { if (_loading) return; set(Current(), sl.Value); Debounced(); };
            sl.ValueCommitted += delegate { if (_loading) return; set(Current(), sl.Value); _debounce.Stop(); _save(); };
            return sl;
        }

        private void LoadEditor()
        {
            _loading = true;
            try
            {
                LightingSettings l = _settings.Lighting;
                bool zone = _target != null && !l.SyncAll;
                ZoneAssignment za = zone ? l.GetOrCreateZone(_target) : null;
                EffectSettings s = Current();
                EffectInfo info = Effects.Get(s.EffectId);

                _editorTitle.Text = L.T(info.Name) + "  ·  " + (zone ? ZoneName(_target) : (l.SyncAll ? L.T("all devices") : L.T("main effect")));
                _editorDesc.Body = L.T(info.Description);
                _own.Visible = zone;
                _own.Checked = za != null && !za.UseGlobal;
                bool editable = !zone || !za.UseGlobal;

                _colors.Visible = info.UsesColors && editable; _colors.Colors = s.Colors;
                _speed.Visible = info.UsesSpeed && editable; _speed.Value = s.Speed;
                _bright.Visible = editable; _bright.Value = s.Brightness;
                _size.Visible = info.UsesSize && editable; _size.Value = s.Size;
                _density.Visible = info.UsesDensity && editable; _density.Value = s.Density;
                _direction.Visible = info.UsesDirection && editable; _direction.SelectedIndex = (int)s.Direction;
                bool reactive = info.DrivenBy == ReactSource.HottestTemp;
                _react.Visible = editable && info.DrivenBy == ReactSource.None; _react.SelectedIndex = (int)s.React;
                bool hasReact = s.React != ReactSource.None && info.DrivenBy == ReactSource.None;
                _reactMode.Visible = editable && hasReact; _reactMode.SelectedIndex = (int)s.ReactMode;
                _reactColor.Visible = editable && hasReact && s.ReactMode == ReactMode.Tint; _reactColor.Colors = new List<string> { s.ReactColor };
                string unit = Unit(info.DrivenBy != ReactSource.None ? info.DrivenBy : s.React);
                _from.Visible = editable && (hasReact || reactive); _from.Value = s.ReactFrom; _from.Format = v => v + unit;
                _to.Visible = editable && (hasReact || reactive); _to.Value = s.ReactTo; _to.Format = v => v + unit;
                _strength.Visible = editable && hasReact; _strength.Value = s.ReactStrength;
                if (reactive) { _from.Label = L.T("Cool at"); _to.Label = L.T("Hot at"); } else { _from.Label = L.T("Starts at"); _to.Label = L.T("Full effect at"); }

                _gallery.Selected = s.EffectId;
                _preview.TargetName = zone ? ZoneName(_target) : (l.SyncAll ? L.T("All devices, synced") : L.T("Main effect"));
                _preview.LoadState(l);
                _devices.Selected = zone ? _target : null;
                _editor.PerformLayout();
                _editor.Invalidate(true);
            }
            finally { _loading = false; }
        }

        private static string Unit(ReactSource r)
        {
            switch (r)
            {
                case ReactSource.HottestTemp: case ReactSource.CpuTemp: case ReactSource.GpuTemp: return " °C";
                case ReactSource.None: return "";
                default: return "%";
            }
        }

        private string ZoneName(string key)
        {
            foreach (LightingEngine.DeviceInfo d in _engine.Devices())
                for (int z = 0; z < d.Zones.Count; z++)
                    if (d.Key + "#" + z == key) return L.T(d.Zones[z].Name);
            return L.T("Zone");
        }

        // ------------------------------------------------------------ AI prompt

        private void UpdateAiHint()
        {
            _aiStatus.Tint = Theme.ForeFaint;
            _aiStatus.Body = EffectAssistant.Installed
                ? L.T("Uses the local AI model on this PC. Press Enter or Create.")
                : L.T("Works now with the built-in phrase parser (English words only). Download the local AI model in the AI tab for free-form descriptions in any language.");
            _aiStatus.Invalidate();
        }

        private async void CreateFromPrompt()
        {
            string text = _prompt.Box.Text.Trim();
            if (text.Length == 0) return;
            if (_aiCts != null) _aiCts.Cancel();
            _aiCts = new CancellationTokenSource();
            CancellationToken ct = _aiCts.Token;
            _create.Enabled = false;
            _aiStatus.Tint = Theme.Accent;
            _aiStatus.Body = EffectAssistant.Installed ? L.T("Thinking… (the first run loads the model, which takes a few seconds)") : L.T("Working…");
            _aiStatus.Invalidate();
            try
            {
                AssistantResult r = await _assistant.Create(text, ct);
                if (ct.IsCancellationRequested || IsDisposed) return;
                EffectSettings cur = Current();
                EffectSettings n = r.Effect;
                cur.EffectId = n.EffectId; cur.Colors = n.Colors; cur.Speed = n.Speed; cur.Brightness = n.Brightness;
                cur.Size = n.Size; cur.Density = n.Density; cur.Direction = n.Direction; cur.React = n.React;
                cur.ReactMode = n.ReactMode; cur.ReactColor = n.ReactColor; cur.ReactFrom = n.ReactFrom; cur.ReactTo = n.ReactTo; cur.ReactStrength = n.ReactStrength;
                _save();
                LoadEditor();
                _aiStatus.Tint = Theme.Good;
                _aiStatus.Body = r.Explanation + (r.UsedModel && _assistant.RunningOn != null ? "  " + L.F("(local AI on {0})", _assistant.RunningOn) : "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _aiStatus.Tint = Theme.Danger;
                _aiStatus.Body = L.F("Couldn't create that effect: {0}", ex.Message);
            }
            finally
            {
                if (!IsDisposed) { _create.Enabled = true; _aiStatus.Invalidate(); _ai.PerformLayout(); }
            }
        }

        // ------------------------------------------------------------ profiles

        private void OnProfileAction(string action, string name)
        {
            LightingSettings l = _settings.Lighting;
            if (action == "save")
            {
                string n = string.IsNullOrWhiteSpace(name) ? L.F("Profile {0}", l.Profiles.Count + 1) : name.Trim();
                l.Profiles.RemoveAll(p => p.Name == n);
                l.Profiles.Add(new LightingProfile
                {
                    Name = n, SyncAll = l.SyncAll, Global = l.Global.Clone(),
                    Zones = l.Zones.Select(z => new ZoneAssignment { ZoneKey = z.ZoneKey, Enabled = z.Enabled, UseGlobal = z.UseGlobal, Effect = z.Effect.Clone() }).ToList()
                });
            }
            else if (action == "load")
            {
                LightingProfile p = l.Profiles.FirstOrDefault(x => x.Name == name);
                if (p == null) return;
                l.SyncAll = p.SyncAll; l.Global = p.Global.Clone();
                l.Zones = p.Zones.Select(z => new ZoneAssignment { ZoneKey = z.ZoneKey, Enabled = z.Enabled, UseGlobal = z.UseGlobal, Effect = z.Effect.Clone() }).ToList();
                _target = null;
            }
            else if (action == "delete") l.Profiles.RemoveAll(p => p.Name == name);
            _save();
            LoadEditor();
        }

        /// <summary>Called by the dashboard's animation timer while this page is visible.</summary>
        public void Animate(float dt)
        {
            _preview.Animate(dt);
            _gallery.Animate(dt, _engine.Frame);
            _devices.Animate();
        }

        public void Refresh2() { UpdateAiHint(); LoadEditor(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _debounce.Dispose(); if (_aiCts != null) _aiCts.Cancel(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>Card that hosts child controls laid out by a callback.</summary>
    internal sealed class CardHost : CardControl
    {
        public string Title = "";
        public Color Dot = Theme.Accent;
        public Action<Rectangle> LayoutChildren;

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Rectangle inner = Rectangle.Inflate(ClientRectangle, -Pad, -Pad);
            if (!string.IsNullOrEmpty(Title)) { inner.Y += Theme.S(30); inner.Height -= Theme.S(30); }
            if (LayoutChildren != null) LayoutChildren(inner);
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            if (!string.IsNullOrEmpty(Title)) Heading(g, Title, Dot, inner.X, inner.Y);
        }
    }

    /// <summary>Live preview of the effect being edited, master controls and profiles.</summary>
    internal sealed class PreviewCard : CardControl
    {
        public LightingEngine Engine;
        public Func<EffectSettings> SettingsFor;
        public string TargetName = "";
        public event Action<int> BrightnessChanged;
        public event Action<bool> SyncChanged, LightingToggled;
        public event Action<string, string> ProfileAction;

        private readonly Slider _bright = new Slider { Label = L.T("Master brightness"), Format = v => v + "%" };
        private readonly Toggle _sync = new Toggle { Label = L.T("Sync all devices") };
        private readonly Toggle _on = new Toggle { Label = L.T("Lighting on") };
        private readonly PillButton _profiles = new PillButton { Text = L.T("Profiles") + " ▾" };
        private readonly Rgb[] _leds = new Rgb[48];
        private EffectState _state = new EffectState(7);
        private string _stateKey = "";
        private List<string> _profileNames = new List<string>();

        public PreviewCard()
        {
            Controls.AddRange(new Control[] { _bright, _sync, _on, _profiles });
            foreach (Control c in Controls) c.BackColor = Theme.Card;
            _bright.ValueChanged += delegate { Action<int> h = BrightnessChanged; if (h != null) h(_bright.Value); };
            _bright.ValueCommitted += delegate { Action<int> h = BrightnessChanged; if (h != null) h(_bright.Value); };
            _sync.CheckedChanged += delegate { Action<bool> h = SyncChanged; if (h != null) h(_sync.Checked); };
            _on.CheckedChanged += delegate { Action<bool> h = LightingToggled; if (h != null) h(_on.Checked); };
            _profiles.Click += delegate { ShowProfiles(); };
        }

        public void LoadState(LightingSettings l)
        {
            _bright.Value = l.Brightness;
            _sync.Checked = l.SyncAll;
            _on.Checked = l.Enabled;
            _profileNames = l.Profiles.Select(p => p.Name).ToList();
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Rectangle r = Rectangle.Inflate(ClientRectangle, -Pad, -Pad);
            int y = r.Y + Theme.S(84), col = (r.Width - Theme.S(24)) / 3;
            _bright.SetBounds(r.X, y, col, Theme.S(52));
            _on.SetBounds(r.X + col + Theme.S(24), y + Theme.S(6), Math.Min(Theme.S(160), col), Theme.S(40));
            _sync.SetBounds(r.X + col * 2 + Theme.S(24), y + Theme.S(6), Math.Min(Theme.S(180), col), Theme.S(40));
            _profiles.SizeToText();
            _profiles.Location = new Point(r.Right - _profiles.Width, r.Y - Theme.S(8));
        }

        public void Animate(float dt)
        {
            if (SettingsFor == null || Engine == null) return;
            EffectSettings s = SettingsFor();
            if (s.EffectId != _stateKey) { _state = new EffectState(7); _stateKey = s.EffectId; }
            EffectFrame live = Engine.Frame;
            var f = new EffectFrame
            {
                Time = live.Time, Dt = dt, CpuTemp = live.CpuTemp, GpuTemp = live.GpuTemp, HottestTemp = live.HottestTemp,
                CpuLoad = live.CpuLoad, GpuLoad = live.GpuLoad, FanRpm = live.FanRpm, FanDuty = live.FanDuty,
                AudioLevel = live.AudioLevel, AudioBass = live.AudioBass, AudioBands = live.AudioBands, AudioBeat = live.AudioBeat, ScreenEdge = live.ScreenEdge
            };
            LightingEngine.Render(s, f, _state, _leds, 1f);
            Invalidate(new Rectangle(0, 0, Width, Theme.S(100)));
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Live preview"), Theme.Gpu, inner.X, inner.Y);
            Theme.Text(g, TargetName, Theme.Font(8.5f), Theme.ForeFaint, new RectangleF(inner.X + Theme.Sf(130), inner.Y, inner.Width - Theme.Sf(260), Theme.Sf(18)), ContentAlignment.TopLeft);
            var strip = new RectangleF(inner.X, inner.Y + Theme.Sf(32), inner.Width, Theme.Sf(38));
            LedPainter.Strip(g, strip, _leds, true);
        }

        private void ShowProfiles()
        {
            var menu = new ContextMenuStrip();
            DarkMenuRenderer.Apply(menu);
            var save = new ToolStripMenuItem(L.T("Save current lighting as profile…"));
            save.Click += delegate
            {
                string name = Prompt(L.T("Profile name"), L.F("Profile {0}", _profileNames.Count + 1));
                if (name != null) { Action<string, string> h = ProfileAction; if (h != null) h("save", name); }
            };
            menu.Items.Add(save);
            if (_profileNames.Count > 0) menu.Items.Add(new ToolStripSeparator());
            foreach (string n in _profileNames)
            {
                string name = n;
                var item = new ToolStripMenuItem(n);
                var load = new ToolStripMenuItem(L.T("Load"));
                load.Click += delegate { Action<string, string> h = ProfileAction; if (h != null) h("load", name); };
                var del = new ToolStripMenuItem(L.T("Delete"));
                del.Click += delegate { Action<string, string> h = ProfileAction; if (h != null) h("delete", name); };
                item.DropDownItems.Add(load); item.DropDownItems.Add(del);
                var dd = item.DropDown as ToolStripDropDownMenu;
                if (dd != null) { dd.Renderer = menu.Renderer; dd.ShowImageMargin = false; dd.BackColor = Theme.Card; }
                menu.Items.Add(item);
            }
            DarkMenuRenderer.StyleItems(menu.Items);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(_profiles, new Point(0, _profiles.Height + 4));
        }

        private string Prompt(string title, string initial)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Bg, ClientSize = new Size(Theme.S(380), Theme.S(120)), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false })
            {
                var tf = new TextField { BackColor = Theme.Bg };
                tf.Box.Text = initial;
                tf.SetBounds(Theme.S(20), Theme.S(18), Theme.S(340), Theme.S(42));
                var ok = new PillButton { Text = L.T("Save"), Primary = true };
                ok.SizeToText();
                ok.Location = new Point(Theme.S(360) - ok.Width, Theme.S(70));
                ok.Click += delegate { f.DialogResult = DialogResult.OK; };
                tf.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; } };
                f.Controls.Add(tf); f.Controls.Add(ok);
                f.HandleCreated += delegate { Theme.ApplyDarkTitleBar(f.Handle); };
                return f.ShowDialog(FindForm()) == DialogResult.OK ? tf.Box.Text : null;
            }
        }
    }

    /// <summary>Grid of effects with animated mini previews and category filter chips.</summary>
    internal sealed class EffectGallery : CardControl
    {
        public event Action<string> EffectPicked;
        public string Selected = "";
        private int _category = -1;  // -1 = all
        private float _scroll;
        private int _hover = -1;
        private readonly Dictionary<string, EffectState> _states = new Dictionary<string, EffectState>();
        private readonly Dictionary<string, Rgb[]> _leds = new Dictionary<string, Rgb[]>();
        private readonly List<KeyValuePair<RectangleF, int>> _chips = new List<KeyValuePair<RectangleF, int>>();
        private readonly List<KeyValuePair<RectangleF, string>> _tiles = new List<KeyValuePair<RectangleF, string>>();
        private static readonly string[] CatNames = { L.N("Basic"), L.N("Animated"), L.N("Nature"), L.N("Party"), L.N("Reactive"), L.N("Audio"), L.N("Screen") };

        private List<EffectInfo> VisibleEffects()
        {
            return Effects.All.Where(e => _category < 0 || (int)e.Category == _category).ToList();
        }

        public void Animate(float dt, EffectFrame live)
        {
            if (!Visible2) return;
            foreach (EffectInfo e in VisibleEffects())
            {
                EffectState st;
                if (!_states.TryGetValue(e.Id, out st)) { st = new EffectState(e.Id.GetHashCode()); _states[e.Id] = st; }
                Rgb[] l;
                if (!_leds.TryGetValue(e.Id, out l)) { l = new Rgb[14]; _leds[e.Id] = l; }
                var f = new EffectFrame
                {
                    Time = live.Time, Dt = dt, CpuTemp = live.CpuTemp, GpuTemp = live.GpuTemp, HottestTemp = live.HottestTemp,
                    CpuLoad = live.CpuLoad, GpuLoad = live.GpuLoad, FanRpm = live.FanRpm, FanDuty = live.FanDuty,
                    AudioLevel = live.AudioLevel, AudioBass = live.AudioBass, AudioBands = live.AudioBands, AudioBeat = live.AudioBeat, ScreenEdge = live.ScreenEdge
                };
                EffectSettings s = e.CreateDefault();
                if (e.DrivenBy == ReactSource.HottestTemp) { s.ReactFrom = 40; s.ReactTo = 85; }
                LightingEngine.Render(s, f, st, l, 1f);
            }
            Invalidate();
        }

        private bool Visible2 { get { return Visible && Width > 0 && Height > 0; } }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Effects"), Theme.Cpu, inner.X, inner.Y);
            // chips
            _chips.Clear();
            float x = inner.X + Theme.Sf(90);
            for (int i = -1; i < CatNames.Length; i++)
            {
                string t = i < 0 ? L.T("All") : L.T(CatNames[i]);
                Size ts = Theme.Measure(t, Theme.Semi(8f));
                var r = new RectangleF(x, inner.Y - Theme.Sf(4), ts.Width + Theme.Sf(20), Theme.Sf(24));
                if (r.Right > inner.Right) break;
                bool sel = i == _category;
                Theme.FillRound(g, sel ? Theme.Alpha(Theme.Accent, 80) : Theme.Alpha(Theme.Track, 150), r, r.Height / 2);
                Theme.Text(g, t, Theme.Semi(8f), sel ? Color.White : Theme.ForeDim, r, ContentAlignment.MiddleCenter);
                _chips.Add(new KeyValuePair<RectangleF, int>(r, i));
                x = r.Right + Theme.Sf(6);
            }

            // tiles
            _tiles.Clear();
            var area = new RectangleF(inner.X - Theme.Sf(4), inner.Y + Theme.Sf(32), inner.Width + Theme.Sf(8), inner.Height - Theme.Sf(32));
            List<EffectInfo> list = VisibleEffects();
            float tileW = Theme.Sf(150), tileH = Theme.Sf(66), gap = Theme.Sf(8);
            int cols = Math.Max(1, (int)((area.Width + gap) / (tileW + gap)));
            tileW = (area.Width - gap * (cols - 1)) / cols;
            int rows = (list.Count + cols - 1) / cols;
            float content = rows * (tileH + gap);
            _scroll = Math.Max(0, Math.Min(Math.Max(0, content - area.Height), _scroll));
            GraphicsState gs = g.Save();
            g.SetClip(area);
            for (int i = 0; i < list.Count; i++)
            {
                EffectInfo e = list[i];
                var r = new RectangleF(area.X + (i % cols) * (tileW + gap), area.Y + (i / cols) * (tileH + gap) - _scroll, tileW, tileH);
                if (r.Bottom < area.Top || r.Top > area.Bottom) continue;
                bool sel = e.Id == Selected;
                Theme.FillRound(g, sel ? Theme.Alpha(Theme.Accent, 45) : (i == _hover ? Theme.Alpha(Color.White, 14) : Theme.Alpha(Theme.Track, 110)), r, Theme.Sf(12));
                if (sel) Theme.StrokeRound(g, Theme.Accent, r, Theme.Sf(12), 1.5f);
                Theme.Text(g, L.T(e.Name), Theme.Semi(9f), sel ? Color.White : Theme.Fore, new RectangleF(r.X + Theme.Sf(12), r.Y + Theme.Sf(9), r.Width - Theme.Sf(20), Theme.Sf(18)), ContentAlignment.TopLeft);
                Rgb[] l;
                _leds.TryGetValue(e.Id, out l);
                LedPainter.Strip(g, new RectangleF(r.X + Theme.Sf(10), r.Bottom - Theme.Sf(26), r.Width - Theme.Sf(20), Theme.Sf(16)), l, false);
                _tiles.Add(new KeyValuePair<RectangleF, string>(r, e.Id));
            }
            g.Restore(gs);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            List<EffectInfo> list = VisibleEffects();
            for (int i = 0; i < _tiles.Count; i++) if (_tiles[i].Key.Contains(e.Location)) h = list.FindIndex(x => x.Id == _tiles[i].Value);
            bool chip = _chips.Any(c => c.Key.Contains(e.Location));
            Cursor = h >= 0 || chip ? Cursors.Hand : Cursors.Default;
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            foreach (KeyValuePair<RectangleF, int> c in _chips)
                if (c.Key.Contains(e.Location)) { _category = c.Value; _scroll = 0; Invalidate(); return; }
            foreach (KeyValuePair<RectangleF, string> t in _tiles)
                if (t.Key.Contains(e.Location)) { Selected = t.Value; Action<string> h = EffectPicked; if (h != null) h(t.Value); Invalidate(); return; }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll -= e.Delta / 120f * Theme.Sf(70);
            Invalidate();
        }
    }

    /// <summary>RGB backends and devices with live per-zone previews.</summary>
    internal sealed class DeviceListCard : CardControl
    {
        private readonly LightingEngine _engine;
        private readonly AppSettings _settings;
        public event Action<string> ZoneSelected, ZoneToggled;
        public event Action ResetSelection;
        public string Selected;
        private List<LightingEngine.DeviceInfo> _devices = new List<LightingEngine.DeviceInfo>();
        private List<KeyValuePair<string, string>> _status = new List<KeyValuePair<string, string>>();
        private readonly List<Tuple<RectangleF, string, bool>> _hits = new List<Tuple<RectangleF, string, bool>>(); // rect, zoneKey, isToggle
        private RectangleF _mainHit;
        private float _scroll;
        private DateTime _nextRefresh;

        public DeviceListCard(LightingEngine engine, AppSettings settings) { _engine = engine; _settings = settings; }

        public void Animate()
        {
            if (DateTime.UtcNow >= _nextRefresh)
            {
                _nextRefresh = DateTime.UtcNow.AddSeconds(1);
                _devices = _engine.Devices();
                _status = _engine.BackendStatus();
            }
            Invalidate();
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Devices"), Theme.Good, inner.X, inner.Y);
            _hits.Clear();
            float y = inner.Y + Theme.Sf(32) - _scroll;
            GraphicsState gs = g.Save();
            g.SetClip(new RectangleF(inner.X - 4, inner.Y + Theme.Sf(28), inner.Width + 8, inner.Height - Theme.Sf(28)));

            // main / synced target
            var main = new RectangleF(inner.X - Theme.Sf(6), y, inner.Width + Theme.Sf(12), Theme.Sf(40));
            bool mainSel = Selected == null;
            Theme.FillRound(g, mainSel ? Theme.Alpha(Theme.Accent, 45) : Theme.Alpha(Theme.Track, 110), main, Theme.Sf(10));
            Theme.Text(g, _settings.Lighting.SyncAll ? L.T("All devices (synced)") : L.T("Main effect"), Theme.Semi(9.5f), Theme.Fore, new RectangleF(main.X + Theme.Sf(12), main.Y, main.Width, main.Height), ContentAlignment.MiddleLeft);
            _mainHit = main;
            y += Theme.Sf(52);

            foreach (LightingEngine.DeviceInfo d in _devices)
            {
                Theme.Text(g, L.Match(d.Name, DeviceTemplates), Theme.Semi(10f), d.Connected ? Theme.Fore : Theme.ForeDim, new RectangleF(inner.X, y, inner.Width, Theme.Sf(20)), ContentAlignment.TopLeft);
                Theme.Text(g, L.T(d.Backend) + (string.IsNullOrEmpty(d.Note) ? "" : " · " + L.Match(d.Note, DeviceTemplates)), Theme.Font(7.5f), Theme.ForeFaint, new RectangleF(inner.X, y + Theme.Sf(20), inner.Width, Theme.Sf(16)), ContentAlignment.TopLeft);
                y += Theme.Sf(40);
                for (int z = 0; z < d.Zones.Count; z++)
                {
                    string key = d.Key + "#" + z;
                    ZoneAssignment za = _settings.Lighting.FindZone(key);
                    bool enabled = za == null || za.Enabled;
                    var row = new RectangleF(inner.X - Theme.Sf(6), y, inner.Width + Theme.Sf(12), Theme.Sf(54));
                    bool sel = key == Selected;
                    Theme.FillRound(g, sel ? Theme.Alpha(Theme.Accent, 45) : Theme.Alpha(Theme.Track, 90), row, Theme.Sf(10));
                    string own = za != null && !za.UseGlobal && !_settings.Lighting.SyncAll ? " · " + L.T("own effect") : "";
                    int leds0 = d.Zones[z].LedCount;
                    Theme.Text(g, L.T(d.Zones[z].Name) + "  ·  " + (leds0 == 1 ? L.F("{0} LED", leds0) : L.F("{0} LEDs", leds0)) + own, Theme.Font(8.5f), enabled ? Theme.ForeDim : Theme.ForeFaint,
                        new RectangleF(row.X + Theme.Sf(12), row.Y + Theme.Sf(6), row.Width - Theme.Sf(70), Theme.Sf(18)), ContentAlignment.TopLeft);
                    Rgb[] leds = enabled ? _engine.ZoneColors(key) : null;
                    LedPainter.Strip(g, new RectangleF(row.X + Theme.Sf(12), row.Y + Theme.Sf(28), row.Width - Theme.Sf(78), Theme.Sf(16)), leds, false);
                    // enable switch
                    var tg = new RectangleF(row.Right - Theme.Sf(52), row.Y + Theme.Sf(16), Theme.Sf(38), Theme.Sf(21));
                    Theme.FillRound(g, enabled ? Theme.Accent : Theme.Track, tg, tg.Height / 2);
                    float dd = tg.Height - Theme.Sf(6);
                    using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, enabled ? tg.Right - dd - Theme.Sf(3) : tg.X + Theme.Sf(3), tg.Y + Theme.Sf(3), dd, dd);
                    _hits.Add(Tuple.Create(tg, key, true));
                    _hits.Add(Tuple.Create(row, key, false));
                    y += Theme.Sf(60);
                }
                y += Theme.Sf(10);
            }

            if (_devices.Count == 0)
            {
                Theme.TextWrap(g, L.T("No RGB devices connected yet.") + "\n\n• " +
                    L.T("MSI motherboard RGB: turn on \"MSI Mystic Light\" in Settings › RGB devices.") + "\n• " +
                    L.T("RAM, GPU, coolers, fan hubs and more: install the free OpenRGB app and start its SDK server; FanPilot connects automatically.") + "\n• " +
                    L.T("Dynamic Lighting keyboards, mice and light bars are found automatically.") + "\n\n" +
                    L.T("The live preview shows your effect in the meantime."),
                    Theme.Font(8.5f), Theme.ForeDim, new RectangleF(inner.X, y, inner.Width, Theme.Sf(240)));
                y += Theme.Sf(250);
            }

            // backend status
            y += Theme.Sf(6);
            Theme.Text(g, L.Upper(L.T("Connections")), Theme.Semi(7.5f), Theme.ForeFaint, inner.X, y);
            y += Theme.Sf(20);
            foreach (KeyValuePair<string, string> st in _status)
            {
                bool ok = st.Value.StartsWith("Connected") || st.Value.Contains("device");
                bool off = st.Value == "Off" || st.Value == "Paused";
                using (var b = new SolidBrush(ok ? Theme.Good : (off ? Theme.ForeFaint : Theme.Warn)))
                    g.FillEllipse(b, inner.X, y + Theme.Sf(5), Theme.Sf(7), Theme.Sf(7));
                Theme.Text(g, L.T(st.Key), Theme.Semi(8.5f), Theme.Fore, inner.X + Theme.Sf(14), y);
                Theme.TextWrap(g, L.Match(st.Value, StatusTemplates), Theme.Font(8f), Theme.ForeDim, new RectangleF(inner.X + Theme.Sf(14), y + Theme.Sf(17), inner.Width - Theme.Sf(14), Theme.Sf(34)));
                y += Theme.Sf(52);
            }
            g.Restore(gs);
            _contentH = y + _scroll - (inner.Y + Theme.Sf(32));
            _viewH = inner.Height - Theme.Sf(32);
        }

        private float _contentH, _viewH;

        // Backends report their state in English (the colored dot above reads it); these templates translate it for display (10 Dec 2026).
        private static readonly string[] StatusTemplates =
        {
            L.N("Connected: {0}"), L.N("Scan failed: {0}"), L.N("Couldn't take control: {0}"),
            L.N("Board {0} isn't on the verified list. Use OpenRGB for it"),
            L.N("{0} device (lit while FanPilot's window is active)"), L.N("{0} devices (lit while FanPilot's window is active)"),
            L.N("{0} device"), L.N("{0} devices")
        };
        private static readonly string[] DeviceTemplates =
        {
            L.N("{0} lights"), L.N("{0} · lit while FanPilot's window is active (Windows rule for non-Store apps)")
        };

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll = Math.Max(0, Math.Min(Math.Max(0, _contentH - _viewH), _scroll - e.Delta / 120f * Theme.Sf(60)));
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = _mainHit.Contains(e.Location) || _hits.Any(h => h.Item1.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_mainHit.Contains(e.Location)) { Selected = null; Action h0 = ResetSelection; if (h0 != null) h0(); return; }
            foreach (Tuple<RectangleF, string, bool> h in _hits)
            {
                if (!h.Item1.Contains(e.Location)) continue;
                if (h.Item3) { Action<string> t = ZoneToggled; if (t != null) t(h.Item2); }
                else if (!_settings.Lighting.SyncAll) { Selected = h.Item2; Action<string> s = ZoneSelected; if (s != null) s(h.Item2); }
                Invalidate();
                return;
            }
        }
    }
}
