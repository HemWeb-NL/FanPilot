using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FanPilot.Ai;

namespace FanPilot.UI
{
    /// <summary>Local AI: the self-learning thermal model and the downloadable effect assistant.</summary>
    internal sealed class AiPage : Control
    {
        private readonly AppSettings _settings;
        private readonly Action _save;
        private readonly ThermalLearner _learner;
        private readonly EffectAssistant _assistant;
        private readonly FormCard _thermal = new FormCard { Title = L.T("Thermal model"), Dot = Theme.Good };
        private readonly FormCard _llm = new FormCard { Title = L.T("Effect assistant"), Dot = Theme.Accent2 };
        private readonly Toggle _aiOn = new Toggle { Label = L.T("Let the learned model tune the fans"), Hint = L.T("Automatic mode only. Safety limits always apply") };
        private readonly ModelStatusList _status = new ModelStatusList();
        private readonly PillButton _reset = new PillButton { Text = L.T("Forget what it learned") };
        private readonly InfoText _llmText = new InfoText();
        private readonly ProgressLine _progress = new ProgressLine();
        private readonly PillButton _download = new PillButton { Text = L.T("Download model (3.4 GB)"), Primary = true };
        private readonly PillButton _delete = new PillButton { Text = L.T("Remove model") };
        private CancellationTokenSource _dl;
        private DateTime _nextStatus;

        public AiPage(AppSettings settings, Action save, ThermalLearner learner, EffectAssistant assistant)
        {
            _settings = settings;
            _save = save;
            _learner = learner;
            _assistant = assistant;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.Bg;

            _thermal.Add(new InfoText { Body = L.T("FanPilot learns how your PC heats up: for each CPU and GPU it records which temperature the part settles at for every combination of load and fan speed. Once it knows, automatic mode goes straight to the quietest fan speed that still holds your target, instead of hunting. When a load level has only been seen at one fan speed, it briefly tries a slightly different speed to learn what the fans really do (only when the part is far from its limits). The model lives in a small file on this PC and is never uploaded.") });
            _thermal.Add(_aiOn);
            _thermal.Add(_status);
            _thermal.Add(_reset);
            _aiOn.Checked = settings.AiThermal;
            _aiOn.CheckedChanged += delegate { _settings.AiThermal = _aiOn.Checked; _save(); };
            _reset.Click += delegate
            {
                if (ModernDialog.Show(L.T("Forget the thermal model?"), L.T("FanPilot will start learning your PC's thermal behaviour from scratch."), new[] { L.T("Cancel"), L.T("Forget") }, 1) != 1) return;
                _learner.Reset(); _learner.Save(); _status.Items = _learner.Status(); _status.Invalidate();
            };

            _llm.Add(new InfoText { Body = L.T("Type what you want in the Lighting tab (\"warm candle flicker that turns blue when the GPU is idle\") and the assistant designs the effect. Without the model a built-in phrase parser handles simple requests in English; with it, you can describe anything, in your own language.") +
                "\n\n" + L.T("The model is Microsoft Phi-4-mini (MIT license). It runs entirely on this PC, on your graphics card through DirectML when possible, otherwise on the CPU. Nothing you type leaves your computer.") });
            _llm.Add(_progress);
            _llm.Add(_llmText);
            _llm.Add(_download);
            _llm.Add(_delete);
            _download.Click += delegate { if (_dl != null) _dl.Cancel(); else StartDownload(); };
            _delete.Click += delegate
            {
                if (ModernDialog.Show(L.T("Remove the local model?"), L.T("This frees about 3.4 GB. You can download it again any time."), new[] { L.T("Cancel"), L.T("Remove") }, 1) != 1) return;
                _assistant.DeleteModel();
                UpdateLlm();
            };
            Controls.AddRange(new Control[] { _thermal, _llm });
            UpdateLlm();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int g = Theme.S(14), w = (Width - g) / 2;
            _thermal.SetBounds(0, 0, w, Height);
            _llm.SetBounds(w + g, 0, Width - w - g, Height);
            foreach (PillButton b in new[] { _reset, _download, _delete }) { b.SizeToText(); }
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }

        public void Animate()
        {
            if (DateTime.UtcNow < _nextStatus) return;
            _nextStatus = DateTime.UtcNow.AddSeconds(2);
            _status.Items = _learner.Status();
            _status.Height = Math.Max(Theme.S(60), _status.Items.Count * Theme.S(78) + Theme.S(8));
            _status.Invalidate();
            _thermal.PerformLayout();
        }

        private void UpdateLlm()
        {
            bool installed = EffectAssistant.Installed;
            _progress.Visible = _dl != null;
            _delete.Visible = installed && _dl == null;
            _download.Visible = !installed || _dl != null;
            _download.Text = _dl != null ? L.T("Cancel download") : L.T("Download model (3.4 GB)");
            _download.Primary = _dl == null;
            _download.SizeToText();
            _llmText.Tint = installed ? Theme.Good : Theme.ForeDim;
            _llmText.Body = installed
                ? L.T("Installed.") + " " + (_assistant.RunningOn != null ? L.F("Running on {0}.", _assistant.RunningOn) : L.T("It loads the first time you create an effect."))
                : (_dl != null ? "" : L.T("Not installed. The download resumes where it left off if interrupted."));
            _llm.PerformLayout();
            _llm.Invalidate(true);
        }

        private async void StartDownload()
        {
            _dl = new CancellationTokenSource();
            UpdateLlm();
            var progress = new Progress<Tuple<long, long, string>>(p =>
            {
                _progress.Value = p.Item2 > 0 ? (float)p.Item1 / p.Item2 : 0f;
                _progress.Text2 = (p.Item1 / 1048576.0).ToString("0") + " / " + (p.Item2 / 1048576.0).ToString("0") + " MB";
                _progress.Invalidate();
            });
            try
            {
                await EffectAssistant.Download(progress, _dl.Token);
                _llmText.Body = L.T("Downloaded.");
            }
            catch (OperationCanceledException) { _llmText.Body = L.T("Download paused. It resumes when you start it again."); }
            catch (Exception ex)
            {
                Log.Write("Model download failed: " + ex);
                _llmText.Tint = Theme.Danger;
                _llmText.Body = L.F("Download failed: {0}", ex.Message);
            }
            finally
            {
                _dl = null;
                if (!IsDisposed) UpdateLlm();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _dl != null) _dl.Cancel();
            base.Dispose(disposing);
        }
    }

    internal sealed class ModelStatusList : DarkControl
    {
        public List<ThermalLearner.DeviceStatus> Items = new List<ThermalLearner.DeviceStatus>();

        public ModelStatusList() { Height = Theme.S(60); }

        protected override void Draw(Graphics g)
        {
            if (Items.Count == 0)
            {
                Theme.TextWrap(g, L.T("No data yet. It starts learning as soon as FanPilot sees steady temperatures."), Theme.Font(8.5f), Theme.ForeFaint, new RectangleF(0, Theme.Sf(6), Width, Height));
                return;
            }
            float y = Theme.Sf(4);
            foreach (ThermalLearner.DeviceStatus s in Items)
            {
                var r = new RectangleF(0, y, Width, Theme.Sf(72));
                Theme.FillRound(g, Theme.Alpha(Theme.Track, 110), r, Theme.Sf(10));
                Theme.Text(g, s.Label, Theme.Semi(9.5f), Theme.Fore, r.X + Theme.Sf(12), r.Y + Theme.Sf(8));
                string right = L.F("{0}% learned", (s.Confidence * 100).ToString("0")) + (s.Exploring ? " · " + L.T("calibrating…") : "");
                Theme.Text(g, right, Theme.Semi(8.5f), s.Exploring ? Theme.Warn : Theme.Good, new RectangleF(r.X, r.Y + Theme.Sf(8), r.Width - Theme.Sf(12), Theme.Sf(18)), ContentAlignment.TopRight);
                var bar = new RectangleF(r.X + Theme.Sf(12), r.Y + Theme.Sf(32), r.Width - Theme.Sf(24), Theme.Sf(5));
                Theme.FillRound(g, Theme.Track, bar, bar.Height / 2);
                Theme.FillRound(g, Theme.Good, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * s.Confidence), bar.Height), bar.Height / 2);
                Theme.Text(g, s.Insight, Theme.Font(8f), Theme.ForeDim, new RectangleF(r.X + Theme.Sf(12), r.Y + Theme.Sf(44), r.Width - Theme.Sf(24), Theme.Sf(20)), ContentAlignment.TopLeft);
                y += Theme.Sf(78);
            }
        }
    }

    internal sealed class ProgressLine : DarkControl
    {
        public float Value;
        public string Text2 = "";
        public ProgressLine() { Height = Theme.S(40); }

        protected override void Draw(Graphics g)
        {
            var bar = new RectangleF(0, Theme.Sf(22), Width, Theme.Sf(8));
            Theme.Text(g, L.T("Downloading…"), Theme.Font(8.5f), Theme.ForeDim, 0, 0);
            Theme.Text(g, Text2 + "  " + (Value * 100).ToString("0") + "%", Theme.Semi(8.5f), Theme.Fore, new RectangleF(0, 0, Width, Theme.Sf(18)), ContentAlignment.TopRight);
            Theme.FillRound(g, Theme.Track, bar, bar.Height / 2);
            Theme.FillRound(g, Theme.Accent, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * Math.Max(0f, Math.Min(1f, Value))), bar.Height), bar.Height / 2);
        }
    }
}
