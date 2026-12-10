using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>List of fans with animated icons, RPM, speed bars and a role picker per fan.</summary>
    internal sealed class FanListCard : CardControl
    {
        public event Action<string, FanRole, int, string> RoleChosen;   // id, role, fixed percent, source device id

        private List<DeviceReading> _cpus = new List<DeviceReading>();
        private List<DeviceReading> _gpus = new List<DeviceReading>();

        /// <summary>The CPUs and (discrete) GPUs a fan can be told to follow.</summary>
        public void SetDevices(List<DeviceReading> cpus, List<DeviceReading> gpus)
        {
            _cpus = cpus ?? new List<DeviceReading>();
            _gpus = (gpus ?? new List<DeviceReading>()).FindAll(g => !g.IsIntegrated);
        }
        public event Action<string, string> Renamed;             // id, new name

        private List<FanStatus> _fans = new List<FanStatus>();
        private readonly Dictionary<string, float> _angles = new Dictionary<string, float>();
        private readonly Dictionary<string, float> _shownDuty = new Dictionary<string, float>();
        private int _hoverRow = -1;
        private bool _hoverPill;
        private float _scroll;
        private TextBox _rename;
        private string _renameId;
        public string EmptyHint = L.T("No fans detected.");

        private float RowH { get { return Theme.Sf(66); } }
        private Rectangle Inner { get { return Rectangle.Inflate(ClientRectangle, -Pad, -Pad); } }
        private RectangleF ListArea { get { Rectangle i = Inner; return new RectangleF(i.X - Theme.Sf(8), i.Y + Theme.Sf(32), i.Width + Theme.Sf(16), i.Height - Theme.Sf(32)); } }

        public void SetFans(List<FanStatus> fans)
        {
            _fans = fans ?? new List<FanStatus>();
            ClampScroll();
            Invalidate();
        }

        public bool Animate(float dt)
        {
            bool any = false;
            foreach (FanStatus f in _fans)
            {
                float rpm = f.Rpm ?? 0f;
                float a;
                _angles.TryGetValue(f.Id, out a);
                if (rpm > 50f)
                {
                    // visual spin speed (real RPM would just alias into a blur)
                    a = (a + Math.Min(rpm, 3000f) / 3000f * 900f * dt) % 360f;
                    any = true;
                }
                _angles[f.Id] = a;

                float target = f.Commanded ?? f.Duty ?? 0f, shown;
                if (!_shownDuty.TryGetValue(f.Id, out shown)) shown = target;
                if (Math.Abs(target - shown) > 0.05f) { shown += (target - shown) * Math.Min(1f, dt * 6f); any = true; }
                _shownDuty[f.Id] = shown;
            }
            if (any) Invalidate();
            return any;
        }

        // ------------------------------------------------------------- layout helpers

        private RectangleF Row(int i)
        {
            RectangleF a = ListArea;
            return new RectangleF(a.X, a.Y + i * RowH - _scroll, a.Width, RowH);
        }

        private float PillW { get { return Theme.Sf(150); } }
        private float DutyW { get { return Width > Theme.S(640) ? Theme.Sf(170) : Theme.Sf(120); } }
        private float RpmW { get { return Theme.Sf(78); } }

        private RectangleF PillRect(RectangleF row)
        {
            return new RectangleF(row.Right - Theme.Sf(8) - PillW, row.Y + (row.Height - Theme.Sf(32)) / 2f, PillW, Theme.Sf(32));
        }

        private RectangleF NameRect(RectangleF row)
        {
            float x = row.X + Theme.Sf(62);
            float right = row.Right - Theme.Sf(8) - PillW - DutyW - RpmW - Theme.Sf(28);
            return new RectangleF(x, row.Y + Theme.Sf(12), Math.Max(Theme.Sf(60), right - x), Theme.Sf(22));
        }

        // ------------------------------------------------------------- painting

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Fans"), Theme.Fan, inner.X, inner.Y);
            int controllable = 0;
            foreach (FanStatus f in _fans) if (f.Controllable) controllable++;
            string count = L.F("{0} controllable", controllable) + (_fans.Count > controllable ? " · " + L.F("{0} monitor-only", _fans.Count - controllable) : "");
            Theme.Text(g, count, Theme.Font(8.5f), Theme.ForeFaint, new RectangleF(inner.X, inner.Y, inner.Width, Theme.Sf(18)), ContentAlignment.TopRight);

            RectangleF area = ListArea;
            if (_fans.Count == 0)
            {
                Theme.DrawFan(g, new RectangleF(area.X + area.Width / 2f - Theme.Sf(22), area.Y + area.Height / 2f - Theme.Sf(50), Theme.Sf(44), Theme.Sf(44)), 0, Theme.Track);
                Theme.TextWrap(g, EmptyHint, Theme.Font(9f), Theme.ForeDim,
                    new RectangleF(area.X + Theme.Sf(30), area.Y + area.Height / 2f + Theme.Sf(4), area.Width - Theme.Sf(60), Theme.Sf(60)));
                return;
            }

            GraphicsState st = g.Save();
            g.SetClip(area);
            for (int i = 0; i < _fans.Count; i++)
            {
                RectangleF row = Row(i);
                if (row.Bottom < area.Top || row.Top > area.Bottom) continue;
                PaintRow(g, _fans[i], row, i == _hoverRow);
            }
            g.Restore(st);

            // scroll hint
            float content = _fans.Count * RowH;
            if (content > area.Height)
            {
                float h = area.Height * area.Height / content;
                float y = area.Y + (area.Height - h) * (_scroll / (content - area.Height));
                Theme.FillRound(g, Theme.Alpha(Color.White, 40), new RectangleF(area.Right + Theme.Sf(2), y, Theme.Sf(4), h), Theme.Sf(2));
            }
        }

        private void PaintRow(Graphics g, FanStatus f, RectangleF row, bool hover)
        {
            RectangleF bg = RectangleF.Inflate(row, 0, -Theme.Sf(3));
            if (hover) Theme.FillRound(g, Theme.Alpha(Color.White, 10), bg, Theme.Sf(12));

            Color rc = RoleColor(f);
            bool dim = !f.Controllable;

            // icon tile
            var tile = new RectangleF(row.X + Theme.Sf(10), row.Y + (row.Height - Theme.Sf(42)) / 2f, Theme.Sf(42), Theme.Sf(42));
            Theme.FillRound(g, Theme.Alpha(rc, dim ? 18 : 34), tile, Theme.Sf(12));
            float angle;
            _angles.TryGetValue(f.Id, out angle);
            Theme.DrawFan(g, RectangleF.Inflate(tile, -Theme.Sf(8), -Theme.Sf(8)), angle, dim ? Theme.ForeFaint : rc, 5);

            // name + details
            RectangleF nr = NameRect(row);
            if (_renameId != f.Id)
                Theme.Text(g, f.Name, Theme.Semi(10.5f), dim ? Theme.ForeDim : Theme.Fore, nr, ContentAlignment.TopLeft);
            Theme.Text(g, f.HardwareName, Theme.Font(8.5f), Theme.ForeFaint, new RectangleF(nr.X, row.Y + Theme.Sf(35), nr.Width, Theme.Sf(18)), ContentAlignment.TopLeft);

            // RPM
            float rpmX = nr.Right + Theme.Sf(10);
            string rpm = f.Rpm.HasValue ? f.Rpm.Value.ToString("0") : "—";
            Theme.Text(g, rpm, Theme.Semi(13f), dim ? Theme.ForeDim : Theme.Fore, new RectangleF(rpmX, row.Y + Theme.Sf(10), RpmW, Theme.Sf(26)), ContentAlignment.TopRight);
            Theme.Text(g, "RPM", Theme.Semi(7.5f), Theme.ForeFaint, new RectangleF(rpmX, row.Y + Theme.Sf(37), RpmW, Theme.Sf(16)), ContentAlignment.TopRight);

            // duty bar
            float dx = rpmX + RpmW + Theme.Sf(18);
            var bar = new RectangleF(dx, row.Y + row.Height / 2f + Theme.Sf(4), DutyW, Theme.Sf(7));
            Theme.FillRound(g, Theme.Track, bar, bar.Height / 2f);
            float shown;
            if (!_shownDuty.TryGetValue(f.Id, out shown)) shown = f.Commanded ?? f.Duty ?? 0f;
            string dutyText;
            if (!f.Controllable) dutyText = "—";
            else if (f.Commanded.HasValue) dutyText = shown.ToString("0") + "%";
            else dutyText = "BIOS" + (f.Duty.HasValue ? " · " + f.Duty.Value.ToString("0") + "%" : "");
            if (f.Controllable && (f.Commanded.HasValue || f.Duty.HasValue) && shown > 0.5f)
            {
                var fill = new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * Math.Min(1f, shown / 100f)), bar.Height);
                if (f.Commanded.HasValue)
                {
                    using (var lg = new LinearGradientBrush(new RectangleF(bar.X - 1, bar.Y, bar.Width + 2, bar.Height), Theme.Alpha(rc, 150), rc, LinearGradientMode.Horizontal))
                        Theme.FillRound(g, lg, fill, bar.Height / 2f);
                }
                else Theme.FillRound(g, Theme.ForeFaint, fill, bar.Height / 2f);
            }
            Theme.Text(g, L.Upper(L.T("Speed")), Theme.Semi(7.5f), Theme.ForeFaint, dx, row.Y + Theme.Sf(13));
            string notes = f.Controllable ? Notes(f) : L.T("no speed control");
            FanConfig nc = f.Config;
            Color noteColor = nc != null && nc.Calibrated && nc.Unresponsive ? Theme.Warn : Theme.ForeFaint;
            Theme.Text(g, notes, Theme.Font(7.5f), noteColor, new RectangleF(dx, bar.Bottom + Theme.Sf(5), DutyW, Theme.Sf(16)), ContentAlignment.TopLeft);
            Theme.Text(g, dutyText, Theme.Semi(9f), f.Commanded.HasValue ? Theme.Fore : Theme.ForeDim,
                new RectangleF(dx, row.Y + Theme.Sf(10), DutyW, Theme.Sf(18)), ContentAlignment.TopRight);

            // role pill
            RectangleF pill = PillRect(row);
            bool pillHover = hover && _hoverPill && f.Controllable;
            Theme.FillRound(g, f.Controllable ? Theme.Alpha(rc, pillHover ? 60 : 32) : Theme.Alpha(Theme.Track, 120), pill, pill.Height / 2f);
            if (pillHover) Theme.StrokeRound(g, Theme.Alpha(rc, 160), pill, pill.Height / 2f, 1f);
            string role = RoleText(f);
            Theme.Text(g, role, Theme.Semi(8.5f), f.Controllable ? Theme.Blend(rc, Color.White, 0.55f) : Theme.ForeFaint,
                new RectangleF(pill.X + Theme.Sf(14), pill.Y, pill.Width - Theme.Sf(34), pill.Height), ContentAlignment.MiddleLeft);
            if (f.Controllable)
            {
                // chevron
                float cx = pill.Right - Theme.Sf(17), cy = pill.Y + pill.Height / 2f;
                using (var pen = new Pen(Theme.Blend(rc, Color.White, 0.4f), Theme.Sf(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx - Theme.Sf(4), cy - Theme.Sf(2), cx, cy + Theme.Sf(2));
                    g.DrawLine(pen, cx, cy + Theme.Sf(2), cx + Theme.Sf(4), cy - Theme.Sf(2));
                }
            }
        }

        private static Color RoleColor(FanStatus f)
        {
            if (!f.Controllable) return Theme.ForeFaint;
            if (f.ConfiguredRole == FanRole.Bios) return Theme.ForeDim;
            if (f.ConfiguredRole == FanRole.Fixed || f.ConfiguredRole == FanRole.Curve) return Theme.Accent2;
            switch (f.EffectiveRole)
            {
                case FanRole.Cpu: return Theme.Cpu;
                case FanRole.Gpu: return Theme.Gpu;
                default: return Theme.Fan;
            }
        }

        private static string RoleText(FanStatus f)
        {
            if (!f.Controllable) return L.T("Monitor only");
            switch (f.ConfiguredRole)
            {
                case FanRole.Auto:
                    if (f.EffectiveRole == FanRole.System) return L.T("Auto · Case");
                    return L.F("Auto · {0}", Short(f.SourceLabel, f.EffectiveRole == FanRole.Cpu ? "CPU" : "GPU"));
                case FanRole.Cpu: return L.F("Follows {0}", Short(f.SourceLabel, "CPU"));
                case FanRole.Gpu: return L.F("Follows {0}", Short(f.SourceLabel, "GPU"));
                case FanRole.System: return L.T("Case fan");
                case FanRole.Fixed: return L.F("Fixed {0}%", f.Config != null ? f.Config.FixedPercent : 50);
                case FanRole.Curve: return L.T("Custom curve");
                default: return L.T("BIOS control");
            }
        }

        /// <summary>The engine describes a fan's heat source in English ("hottest of CPU, GPU"); shown translated (10 Dec 2026).</summary>
        private static string Short(string sourceLabel, string fallback)
        {
            if (string.IsNullOrEmpty(sourceLabel)) return fallback;
            return L.Match(sourceLabel.Replace(" (no CPU sensor)", "").Replace(" (no GPU sensor)", ""), L.N("hottest of {0}"));
        }

        private static string Notes(FanStatus f)
        {
            FanConfig c = f.Config;
            if (c == null || !c.Calibrated) return L.T("not calibrated yet");
            if (c.Unresponsive) return "⚠ " + L.T("ignores speed control");
            return L.F("range {0}–{1}% · max {2} rpm", c.MinDuty.ToString("0"), c.SaturationDuty.ToString("0"), c.MaxRpm.ToString("0"));
        }

        // ------------------------------------------------------------- input

        private int RowAt(Point p)
        {
            RectangleF area = ListArea;
            if (!area.Contains(p)) return -1;
            int i = (int)((p.Y - area.Y + _scroll) / RowH);
            return i >= 0 && i < _fans.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int r = RowAt(e.Location);
            bool pill = r >= 0 && PillRect(Row(r)).Contains(e.Location);
            if (r != _hoverRow || pill != _hoverPill) { _hoverRow = r; _hoverPill = pill; Invalidate(); }
            Cursor = pill && _fans[r].Controllable ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverRow = -1; _hoverPill = false; Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll -= e.Delta / 120f * RowH * 0.8f;
            ClampScroll();
            Invalidate();
        }

        private void ClampScroll()
        {
            float max = Math.Max(0f, _fans.Count * RowH - ListArea.Height);
            _scroll = Math.Max(0f, Math.Min(max, _scroll));
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int r = RowAt(e.Location);
            if (r < 0) return;
            FanStatus f = _fans[r];
            if (!f.Controllable) return;
            RectangleF row = Row(r);
            if (PillRect(row).Contains(e.Location)) ShowRoleMenu(f, PillRect(row));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int r = RowAt(e.Location);
            if (r < 0 || !_fans[r].Controllable) return;
            RectangleF nr = NameRect(Row(r));
            if (new RectangleF(nr.X, nr.Y - 4, nr.Width, nr.Height + 8).Contains(e.Location)) BeginRename(_fans[r], nr);
        }

        private void ShowRoleMenu(FanStatus f, RectangleF pill)
        {
            var menu = new ContextMenuStrip();
            DarkMenuRenderer.Apply(menu);
            string srcNow = f.Config != null ? (f.Config.SourceId ?? "") : "";
            Action<string, FanRole, int> add = (text, role, pct) =>
            {
                var item = new ToolStripMenuItem(text);
                item.Checked = f.ConfiguredRole == role && (role != FanRole.Fixed || (f.Config != null && f.Config.FixedPercent == pct));
                item.Click += delegate { Choose(f.Id, role, pct, ""); };
                menu.Items.Add(item);
            };
            int fixedNow = f.Config != null ? f.Config.FixedPercent : 50;
            add(L.T("Auto (recommended)"), FanRole.Auto, fixedNow);
            menu.Items.Add(new ToolStripSeparator());
            AddFollow(menu, f, FanRole.Cpu, L.T("Follow CPU temperature"), _cpus, srcNow, fixedNow);
            AddFollow(menu, f, FanRole.Gpu, L.T("Follow GPU temperature"), _gpus, srcNow, fixedNow);
            add(_cpus.Count + _gpus.Count > 2 ? L.T("Case fan (hottest of all CPUs / GPUs)") : L.T("Case fan (hottest of CPU / GPU)"), FanRole.System, fixedNow);
            var fixedItem = new ToolStripMenuItem(L.T("Fixed speed")) { Checked = f.ConfiguredRole == FanRole.Fixed };
            foreach (int p in new[] { 20, 30, 40, 50, 60, 70, 80, 100 })
            {
                int pct = p;
                var sub = new ToolStripMenuItem(p + "%") { Checked = f.ConfiguredRole == FanRole.Fixed && fixedNow == p };
                sub.Click += delegate { Choose(f.Id, FanRole.Fixed, pct, ""); };
                fixedItem.DropDownItems.Add(sub);
            }
            var dd = fixedItem.DropDown as ToolStripDropDownMenu;
            if (dd != null) { dd.Renderer = menu.Renderer; dd.ShowImageMargin = false; dd.ShowCheckMargin = true; dd.BackColor = Theme.Card; }
            menu.Items.Add(fixedItem);
            add(L.T("Custom curve (draw it in the Fans tab)"), FanRole.Curve, fixedNow);
            menu.Items.Add(new ToolStripSeparator());
            add(L.T("Leave to BIOS"), FanRole.Bios, fixedNow);
            menu.Items.Add(new ToolStripSeparator());
            var rename = new ToolStripMenuItem(L.T("Rename…"));
            rename.Click += delegate
            {
                int idx = _fans.IndexOf(f);
                if (idx >= 0) BeginRename(f, NameRect(Row(idx)));
            };
            menu.Items.Add(rename);
            DarkMenuRenderer.StyleItems(menu.Items);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(this, new Point((int)pill.X, (int)pill.Bottom + Theme.S(4)));
        }

        /// <summary>
        /// "Follow CPU / GPU" entry. With one device it's a plain item; with several it becomes a submenu:
        /// hottest of all, or one specific device. A GPU's own fans additionally offer "its own card" (the default).
        /// </summary>
        private void AddFollow(ContextMenuStrip menu, FanStatus f, FanRole role, string text,
                               List<DeviceReading> devices, string srcNow, int fixedNow)
        {
            bool ownsCard = role == FanRole.Gpu && f.OwnerDeviceId != null && devices.Exists(d => d.Id == f.OwnerDeviceId);
            if (devices.Count <= 1)
            {
                var single = new ToolStripMenuItem(text) { Checked = f.ConfiguredRole == role };
                single.Click += delegate { Choose(f.Id, role, fixedNow, ""); };
                menu.Items.Add(single);
                return;
            }

            var parent = new ToolStripMenuItem(text) { Checked = f.ConfiguredRole == role };
            Action<string, string> sub = (label, sourceId) =>
            {
                var item = new ToolStripMenuItem(label) { Checked = f.ConfiguredRole == role && srcNow == sourceId };
                item.Click += delegate { Choose(f.Id, role, fixedNow, sourceId); };
                parent.DropDownItems.Add(item);
            };
            string kind = role == FanRole.Cpu ? "CPU" : "GPU";
            if (ownsCard) sub(L.T("Its own card (recommended)"), "");
            sub(L.F("Hottest {0}", kind), ownsCard ? Engine.AllDevices : "");
            parent.DropDownItems.Add(new ToolStripSeparator());
            foreach (DeviceReading d in devices)
                sub(d.Label + "  ·  " + d.Name + (d.Temp.HasValue ? "  ·  " + d.Temp.Value.ToString("0") + "°C" : ""), d.Id);

            var dd = parent.DropDown as ToolStripDropDownMenu;
            if (dd != null) { dd.Renderer = menu.Renderer; dd.ShowImageMargin = false; dd.ShowCheckMargin = true; dd.BackColor = Theme.Card; }
            menu.Items.Add(parent);
        }

        private void Choose(string id, FanRole role, int pct, string sourceId)
        {
            Action<string, FanRole, int, string> h = RoleChosen;
            if (h != null) h(id, role, pct, sourceId);
        }

        private void BeginRename(FanStatus f, RectangleF nr)
        {
            EndRename(false);
            _renameId = f.Id;
            _rename = new TextBox
            {
                Text = f.Name,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Track,
                ForeColor = Theme.Fore,
                Font = Theme.Semi(10.5f),
                Location = new Point((int)nr.X, (int)nr.Y),
                Width = (int)nr.Width
            };
            _rename.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EndRename(true); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndRename(false); }
            };
            _rename.LostFocus += delegate { EndRename(true); };
            Controls.Add(_rename);
            _rename.Focus();
            _rename.SelectAll();
            Invalidate();
        }

        private void EndRename(bool commit)
        {
            if (_rename == null) return;
            TextBox tb = _rename;
            string id = _renameId;
            _rename = null;
            _renameId = null;
            if (commit)
            {
                Action<string, string> h = Renamed;
                if (h != null) h(id, tb.Text.Trim());
            }
            Controls.Remove(tb);
            BeginInvoke(new Action(tb.Dispose));
            Invalidate();
        }
    }
}
