using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace FanPilot.Ai
{
    /// <summary>
    /// A small self-learning thermal model, trained locally on this PC only.
    ///
    /// For every CPU/GPU it learns the steady temperature the part settles at for each combination of
    /// load (0–100 %) and fan speed (0–100 %): an 11×11 table filled in whenever the readings have been
    /// stable for a while. From that it predicts the lowest fan speed that still holds the target temperature
    /// at the current load, so the optimizer can go straight there instead of hunting. When a load level has
    /// only been seen at one fan speed, it gently tries a slightly different speed (well away from any limit)
    /// to learn how much difference the fans make. That is the calibration.
    /// </summary>
    public sealed class ThermalLearner
    {
        private const int N = 11;                  // buckets of 10 %
        private const double StableSeconds = 25;
        private readonly object _gate = new object();
        private readonly Dictionary<string, DeviceModel> _models = new Dictionary<string, DeviceModel>();

        public sealed class DeviceStatus
        {
            public string Id, Label;
            public int LearnedPoints;
            public float Confidence;              // 0..1
            public bool Exploring;
            public string Insight;                // one human sentence
        }

        public sealed class Cell { public float Temp; public int Count; }

        public sealed class DeviceModel
        {
            public string Id, Label;
            public Cell[] Cells = new Cell[N * N];
            public readonly List<float[]> Recent = new List<float[]>();   // t, temp, load, duty
            public double Clock;
            public double ExploreUntil, NextExploreAllowed;
            public float ExploreOffset;
            public int ExploreTries;

            public Cell At(int load, int duty) { return Cells[load * N + duty] ?? (Cells[load * N + duty] = new Cell()); }
        }

        // ------------------------------------------------------------ learning

        /// <summary>Feed one reading per control tick.</summary>
        public void Observe(string id, string label, float temp, float load, float duty, float dt)
        {
            if (temp <= 0 || temp > 120 || float.IsNaN(load) || float.IsNaN(duty)) return;
            lock (_gate)
            {
                DeviceModel m = Model(id, label);
                m.Clock += dt;
                m.Recent.Add(new[] { (float)m.Clock, temp, load, duty });
                while (m.Recent.Count > 0 && m.Clock - m.Recent[0][0] > 45) m.Recent.RemoveAt(0);
                if (m.Recent.Count < 5 || m.Clock - m.Recent[0][0] < StableSeconds) return;

                // stable = temperature flat, load and fan speed steady over the window
                float tSlope = Slope(m.Recent);
                float loadRange = m.Recent.Max(r => r[2]) - m.Recent.Min(r => r[2]);
                float dutyRange = m.Recent.Max(r => r[3]) - m.Recent.Min(r => r[3]);
                if (Math.Abs(tSlope) > 0.03f || loadRange > 15f || dutyRange > 6f) return;

                float avgT = m.Recent.Average(r => r[1]), avgL = m.Recent.Average(r => r[2]), avgD = m.Recent.Average(r => r[3]);
                Cell c = m.At(Bucket(avgL), Bucket(avgD));
                c.Temp = c.Count == 0 ? avgT : c.Temp * 0.75f + avgT * 0.25f;
                c.Count = Math.Min(c.Count + 1, 1000);
                m.Recent.RemoveRange(0, m.Recent.Count / 2); // don't count the same steady stretch over and over
            }
        }

        private static float Slope(List<float[]> s)
        {
            double mx = s.Average(r => r[0]), my = s.Average(r => r[1]), num = 0, den = 0;
            foreach (float[] r in s) { num += (r[0] - mx) * (r[1] - my); den += (r[0] - mx) * (r[0] - mx); }
            return den <= 1e-9 ? 0f : (float)(num / den);
        }

        private static int Bucket(float pct) { return Math.Max(0, Math.Min(N - 1, (int)Math.Round(pct / 10f, MidpointRounding.AwayFromZero))); }

        private DeviceModel Model(string id, string label)
        {
            DeviceModel m;
            if (!_models.TryGetValue(id, out m)) { m = new DeviceModel { Id = id }; _models[id] = m; }
            if (!string.IsNullOrEmpty(label)) m.Label = label;
            return m;
        }

        // ------------------------------------------------------------ prediction

        /// <summary>Predicted steady temperature at this load and fan speed, or null if not learned yet.</summary>
        public float? Predict(string id, float load, float duty)
        {
            lock (_gate)
            {
                DeviceModel m;
                if (!_models.TryGetValue(id, out m)) return null;
                return PredictLocked(m, load, duty);
            }
        }

        private static float? PredictLocked(DeviceModel m, float load, float duty)
        {
            float lb = Math.Max(0f, Math.Min(N - 1, load / 10f));
            int lo = (int)Math.Floor(lb), hi = Math.Min(N - 1, lo + 1);
            float? a = RowPredict(m, lo, duty), b = RowPredict(m, hi, duty);
            if (a.HasValue && b.HasValue) return a.Value + (b.Value - a.Value) * (lb - lo);
            if (a.HasValue && lb - lo < 0.5f) return a;
            if (b.HasValue && lb - lo >= 0.5f) return b;
            return null;
        }

        /// <summary>Temperature vs fan speed within one load bucket: needs two learned speeds ≥ 20 % apart.</summary>
        private static float? RowPredict(DeviceModel m, int row, float duty)
        {
            var pts = new List<KeyValuePair<float, float>>();
            for (int d = 0; d < N; d++)
            {
                Cell c = m.Cells[row * N + d];
                if (c != null && c.Count > 0) pts.Add(new KeyValuePair<float, float>(d * 10f, c.Temp));
            }
            if (pts.Count < 2 || pts[pts.Count - 1].Key - pts[0].Key < 20f) return null;

            // more airflow never makes it hotter: enforce a non-increasing curve
            for (int i = 1; i < pts.Count; i++)
                if (pts[i].Value > pts[i - 1].Value) pts[i] = new KeyValuePair<float, float>(pts[i].Key, pts[i - 1].Value);

            int j = 1;
            while (j < pts.Count - 1 && duty > pts[j].Key) j++;
            KeyValuePair<float, float> p0 = pts[j - 1], p1 = pts[j];
            float t = (duty - p0.Key) / Math.Max(1f, p1.Key - p0.Key);
            float v = p0.Value + (p1.Value - p0.Value) * t;
            // extrapolating beyond what was seen: be conservative (assume fans help less than the trend says)
            if (duty < pts[0].Key) v = pts[0].Value + (pts[0].Value - pts[1].Value) * Math.Min(1f, (pts[0].Key - duty) / Math.Max(1f, pts[1].Key - pts[0].Key)) * 1.2f;
            if (duty > pts[pts.Count - 1].Key) v = Math.Max(v, pts[pts.Count - 1].Value - 2f);
            return v;
        }

        /// <summary>Lowest fan speed predicted to hold the target at this load (null = not enough data yet).</summary>
        public float? Recommend(string id, float load, float target)
        {
            lock (_gate)
            {
                DeviceModel m;
                if (!_models.TryGetValue(id, out m)) return null;
                if (!PredictLocked(m, load, 50f).HasValue) return null;
                for (int d = 0; d <= 100; d += 2)
                {
                    float? t = PredictLocked(m, load, d);
                    if (t.HasValue && t.Value <= target - 1f) return d;
                }
                return 100f;
            }
        }

        /// <summary>
        /// Calibration: when this load level has only been seen at one fan speed and the part is far below its
        /// limits, briefly try a different speed (±12 %) so the model learns what the fans actually do.
        /// Returns the offset to add to the fan speed right now (0 most of the time).
        /// </summary>
        public float ExplorationOffset(string id, float load, float temp, float critical)
        {
            lock (_gate)
            {
                DeviceModel m;
                if (!_models.TryGetValue(id, out m)) return 0f;
                if (m.Clock < m.ExploreUntil)
                {
                    if (temp > critical - 12f) { m.ExploreUntil = 0; return 0f; } // abort if it gets warm
                    return m.ExploreOffset;
                }
                if (m.Clock < m.NextExploreAllowed || temp > critical - 18f) return 0f;
                int row = Bucket(load);
                var learned = Enumerable.Range(0, N).Where(d => m.Cells[row * N + d] != null && m.Cells[row * N + d].Count > 0).ToList();
                // the model compares fan speeds at least 20 % apart (RowPredict): explore until this load level has two
                // such speeds. Up to 1.4.0 it tried ±12 % once, which often landed one step away and then never again.
                if (learned.Count == 0 || learned.Max() - learned.Min() >= 2) return 0f;
                // 25 % away: toward the side with room, the other side every second try (a fan held at its minimum or
                // its top speed cannot go further that way)
                float dir = learned.Min() >= 4 ? -1f : 1f;
                if (m.ExploreTries % 2 == 1) dir = -dir;
                m.ExploreTries++;
                m.ExploreOffset = 25f * dir;
                m.ExploreUntil = m.Clock + 120;       // the ramp, then 25 s steady to record it
                m.NextExploreAllowed = m.Clock + 480;
                return m.ExploreOffset;
            }
        }

        public List<DeviceStatus> Status()
        {
            lock (_gate)
            {
                var list = new List<DeviceStatus>();
                foreach (DeviceModel m in _models.Values)
                {
                    int points = m.Cells.Count(c => c != null && c.Count > 0);
                    int rows = Enumerable.Range(0, N).Count(r => RowPredict(m, r, 50f).HasValue);
                    var st = new DeviceStatus
                    {
                        Id = m.Id, Label = m.Label ?? m.Id, LearnedPoints = points,
                        Confidence = Math.Min(1f, rows / 5f), Exploring = m.Clock < m.ExploreUntil
                    };
                    st.Insight = Insight(m, rows);
                    list.Add(st);
                }
                return list.OrderBy(s => s.Label).ToList();
            }
        }

        private static string Insight(DeviceModel m, int rows)
        {
            if (rows == 0) return L.T("Learning… it needs a few minutes of steady use at different loads.");
            // compare learned temperature at 30 % vs 80 % fan speed for the busiest learned load
            for (int r = N - 1; r >= 0; r--)
            {
                float? low = RowPredict(m, r, 30f), high = RowPredict(m, r, 80f);
                if (low.HasValue && high.HasValue)
                {
                    float gain = low.Value - high.Value;
                    return gain < 3
                        ? L.F("At {0}% load, going from 30% to 80% fan speed lowers it by about {1} °C, so extra fan speed barely helps here and FanPilot keeps the fans quiet.", r * 10, gain.ToString("0"))
                        : L.F("At {0}% load, going from 30% to 80% fan speed lowers it by about {1} °C.", r * 10, gain.ToString("0"));
                }
            }
            return rows == 1 ? L.F("Learned {0} load level.", rows) : L.F("Learned {0} load levels.", rows);
        }

        public void Reset()
        {
            lock (_gate) _models.Clear();
        }

        // ------------------------------------------------------------ persistence

        public class SavedCell { public string Device; public string Label; public int Load; public int Duty; public float Temp; public int Count; public int Version; }

        // version 2 (1.4.1): fan speeds of the fans FanPilot drives only; tables of earlier versions start over once
        private const int ModelVersion = 2;

        private static string FilePath { get { return Path.Combine(AppSettings.Folder, "thermal-model.xml"); } }

        public void Save()
        {
            try
            {
                var cells = new List<SavedCell>();
                lock (_gate)
                    foreach (DeviceModel m in _models.Values)
                        for (int l = 0; l < N; l++)
                            for (int d = 0; d < N; d++)
                            {
                                Cell c = m.Cells[l * N + d];
                                if (c != null && c.Count > 0) cells.Add(new SavedCell { Device = m.Id, Label = m.Label, Load = l, Duty = d, Temp = c.Temp, Count = c.Count, Version = ModelVersion });
                            }
                var x = new XmlSerializer(typeof(List<SavedCell>));
                string tmp = FilePath + ".tmp";
                using (FileStream fs = File.Create(tmp)) x.Serialize(fs, cells);
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception ex)
            {
                Log.Write("Thermal model could not be saved: " + ex.Message);
            }
        }

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var x = new XmlSerializer(typeof(List<SavedCell>));
                List<SavedCell> cells;
                using (FileStream fs = File.OpenRead(FilePath)) cells = (List<SavedCell>)x.Deserialize(fs);
                lock (_gate)
                    foreach (SavedCell c in cells)
                    {
                        if (c.Version < ModelVersion || c.Load < 0 || c.Load >= N || c.Duty < 0 || c.Duty >= N || string.IsNullOrEmpty(c.Device)) continue;
                        Cell cell = Model(c.Device, c.Label).At(c.Load, c.Duty);
                        cell.Temp = c.Temp; cell.Count = c.Count;
                    }
            }
            catch (Exception ex)
            {
                Log.Write("Thermal model could not be loaded: " + ex.Message);
            }
        }
    }
}
