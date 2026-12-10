using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FanPilot.Lighting;
using Microsoft.ML.OnnxRuntimeGenAI;

namespace FanPilot.Ai
{
    public sealed class AssistantResult
    {
        public EffectSettings Effect;
        public string Explanation;
        public bool UsedModel;
    }

    /// <summary>
    /// Turns a description ("slow blue ocean waves that turn red when the GPU is hot") into a lighting effect.
    /// With the optional local model (Microsoft Phi-4-mini, MIT license, ~3.4 GB, runs on the GPU through
    /// DirectML or on the CPU) it understands free-form text; without it a built-in phrase parser handles
    /// common requests. Everything runs on this PC; nothing is sent anywhere.
    /// </summary>
    public sealed class EffectAssistant : IDisposable
    {
        private const string Repo = "https://huggingface.co/microsoft/Phi-4-mini-instruct-onnx/resolve/main/gpu/gpu-int4-rtn-block-32/";
        private static readonly string[] Files =
        {
            "genai_config.json", "config.json", "tokenizer.json", "tokenizer_config.json", "special_tokens_map.json",
            "added_tokens.json", "vocab.json", "merges.txt", "model.onnx", "model.onnx.data"
        };
        public const long ApproxDownloadBytes = 3_440_000_000L;

        private readonly object _gate = new object();
        private Model _model;
        private Tokenizer _tokenizer;
        private string _device;      // "GPU (DirectML)" / "CPU"

        public static string ModelDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanPilot", "models", "phi-4-mini-instruct-int4"); } }
        public static bool Installed { get { return File.Exists(Path.Combine(ModelDir, ".complete")); } }
        public string RunningOn { get { return _device; } }

        // ------------------------------------------------------------ download

        /// <summary>Downloads the model files (resumable). progress: (bytesDone, bytesTotal, fileName).</summary>
        public static async Task Download(IProgress<Tuple<long, long, string>> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(ModelDir);
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromHours(3) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("FanPilot/" + Updater.CurrentVersion);
                long doneBefore = 0;
                foreach (string file in Files)
                {
                    ct.ThrowIfCancellationRequested();
                    string dst = Path.Combine(ModelDir, file), part = dst + ".part";
                    if (File.Exists(dst)) { doneBefore += new FileInfo(dst).Length; continue; }
                    long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                    var req = new HttpRequestMessage(HttpMethod.Get, Repo + file);
                    if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                    using (HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        if (have > 0 && resp.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0; // server ignored the range
                        resp.EnsureSuccessStatusCode();
                        long total = have + (resp.Content.Headers.ContentLength ?? 0);
                        using (Stream src = await resp.Content.ReadAsStreamAsync())
                        using (var fs = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                        {
                            var buf = new byte[1 << 20];
                            long got = have;
                            int n;
                            DateTime lastReport = DateTime.MinValue;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                            {
                                await fs.WriteAsync(buf, 0, n, ct);
                                got += n;
                                if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 250)
                                {
                                    lastReport = DateTime.UtcNow;
                                    progress?.Report(Tuple.Create(doneBefore + got, Math.Max(ApproxDownloadBytes, doneBefore + total), file));
                                }
                            }
                        }
                    }
                    File.Move(part, dst);
                    doneBefore += new FileInfo(dst).Length;
                }
                File.WriteAllText(Path.Combine(ModelDir, ".complete"), DateTime.UtcNow.ToString("o"));
                progress?.Report(Tuple.Create(doneBefore, doneBefore, "done"));
            }
        }

        public void DeleteModel()
        {
            Unload();
            try { if (Directory.Exists(ModelDir)) Directory.Delete(ModelDir, true); }
            catch (Exception ex) { Log.Write("Model delete failed: " + ex.Message); }
        }

        // ------------------------------------------------------------ generation

        public Task<AssistantResult> Create(string description, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                if (Installed)
                {
                    try
                    {
                        AssistantResult r = GenerateWithModel(description, ct);
                        if (r != null) return r;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Log.Write("Local model failed, using the phrase parser: " + ex.Message); }
                }
                return PhraseParser.Parse(description);
            }, ct);
        }

        private void EnsureLoaded()
        {
            lock (_gate)
            {
                if (_model != null) return;
                // try the GPU first (DirectML), then the CPU
                foreach (bool gpu in new[] { true, false })
                {
                    try
                    {
                        using (var config = new Config(ModelDir))
                        {
                            config.ClearProviders();
                            if (gpu) config.AppendProvider("dml");
                            _model = new Model(config);
                        }
                        _tokenizer = new Tokenizer(_model);
                        _device = gpu ? "GPU (DirectML)" : "CPU";
                        Log.Write("Effect assistant model loaded on " + _device);
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Model load on " + (gpu ? "GPU" : "CPU") + " failed: " + ex.Message);
                        Unload();
                    }
                }
                throw new InvalidOperationException(L.T("the local model could not be loaded"));
            }
        }

        private AssistantResult GenerateWithModel(string description, CancellationToken ct)
        {
            EnsureLoaded();
            lock (_gate)
            {
                string messages = JsonSerializer.Serialize(new object[]
                {
                    new { role = "system", content = SystemPrompt() },
                    new { role = "user", content = "Make a lighting effect for: \"Calm purple breathing\"" },
                    new { role = "assistant", content = "{\"effect\":\"breathing\",\"colors\":[\"#8B5CF6\",\"#4B0082\"],\"speed\":20,\"brightness\":80,\"size\":50,\"density\":50,\"direction\":\"forward\",\"react\":{\"source\":\"none\",\"mode\":\"tint\",\"color\":\"#FF2A2A\",\"from\":45,\"to\":85,\"strength\":0},\"explanation\":\"Slow purple breathing for a relaxed mood.\"}" },
                    new { role = "user", content = "Make a lighting effect for: \"" + description.Replace("\"", "'") + "\"" }
                });
                string prompt = _tokenizer.ApplyChatTemplate("", messages, "", true);
                using (Sequences seq = _tokenizer.Encode(prompt))
                using (var gp = new GeneratorParams(_model))
                {
                    gp.SetSearchOption("max_length", 1600);
                    gp.SetSearchOption("do_sample", false);
                    try { gp.SetGuidance("json_schema", Schema()); }
                    catch (Exception ex) { Log.Write("JSON guidance unavailable, relying on the prompt: " + ex.Message); }
                    using (var gen = new Generator(_model, gp))
                    using (TokenizerStream stream = _tokenizer.CreateStream())
                    {
                        gen.AppendTokenSequences(seq);
                        var sb = new StringBuilder();
                        int depth = 0; bool started = false, inString = false, escape = false;
                        while (!gen.IsDone() && sb.Length < 2000)
                        {
                            ct.ThrowIfCancellationRequested();
                            gen.GenerateNextToken();
                            string piece = stream.Decode(gen.GetNextTokens()[0]);
                            sb.Append(piece);
                            // stop as soon as the JSON object is complete
                            foreach (char ch in piece)
                            {
                                if (escape) { escape = false; continue; }
                                if (ch == '\\') { escape = true; continue; }
                                if (ch == '"') inString = !inString;
                                if (inString) continue;
                                if (ch == '{') { depth++; started = true; }
                                else if (ch == '}') depth--;
                            }
                            if (started && depth <= 0) break;
                        }
                        AssistantResult r = FromJson(sb.ToString());
                        if (r != null) r.UsedModel = true;
                        return r;
                    }
                }
            }
        }

        private static string SystemPrompt()
        {
            var sb = new StringBuilder();
            sb.AppendLine("You design RGB lighting effects for a PC lighting app. Reply with ONE JSON object only, no other text.");
            sb.AppendLine("Fields: effect (one id from the list), colors (1-6 hex colors like \"#FF8800\"), speed 0-100, brightness 0-100,");
            sb.AppendLine("size 0-100 (width of waves/tails), density 0-100 (how many sparks/drops), direction (forward, reverse, center_out, inward),");
            sb.AppendLine("react {source: none|hottest_temp|cpu_temp|gpu_temp|cpu_load|gpu_load|fan_speed|audio_level|audio_bass,");
            sb.AppendLine("mode: tint|brightness|speed|hue_shift, color: hex, from: number, to: number, strength 0-100}, explanation (one short sentence, written in " + L.Current.EnglishName + ").");
            sb.AppendLine("Temperatures are in °C (typical from 45 to 85); loads and audio in percent. Use react when the user mentions temperature, load, fans or music.");
            sb.AppendLine("Effects:");
            foreach (EffectInfo e in Effects.All) sb.AppendLine("- " + e.Id + ": " + e.Name + ". " + e.Description);
            return sb.ToString();
        }

        private static string Schema()
        {
            string ids = string.Join(",", Effects.All.Select(e => "\"" + e.Id + "\""));
            return "{\"type\":\"object\",\"properties\":{" +
                   "\"effect\":{\"type\":\"string\",\"enum\":[" + ids + "]}," +
                   "\"colors\":{\"type\":\"array\",\"items\":{\"type\":\"string\",\"pattern\":\"^#[0-9A-Fa-f]{6}$\"},\"maxItems\":6}," +
                   "\"speed\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}," +
                   "\"brightness\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}," +
                   "\"size\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}," +
                   "\"density\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}," +
                   "\"direction\":{\"type\":\"string\",\"enum\":[\"forward\",\"reverse\",\"center_out\",\"inward\"]}," +
                   "\"react\":{\"type\":\"object\",\"properties\":{" +
                   "\"source\":{\"type\":\"string\",\"enum\":[\"none\",\"hottest_temp\",\"cpu_temp\",\"gpu_temp\",\"cpu_load\",\"gpu_load\",\"fan_speed\",\"audio_level\",\"audio_bass\"]}," +
                   "\"mode\":{\"type\":\"string\",\"enum\":[\"tint\",\"brightness\",\"speed\",\"hue_shift\"]}," +
                   "\"color\":{\"type\":\"string\",\"pattern\":\"^#[0-9A-Fa-f]{6}$\"}," +
                   "\"from\":{\"type\":\"integer\"},\"to\":{\"type\":\"integer\"},\"strength\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}}," +
                   "\"required\":[\"source\",\"mode\",\"color\",\"from\",\"to\",\"strength\"]}," +
                   "\"explanation\":{\"type\":\"string\",\"maxLength\":160}}," +
                   "\"required\":[\"effect\",\"colors\",\"speed\",\"brightness\",\"size\",\"density\",\"direction\",\"react\",\"explanation\"]}";
        }

        /// <summary>Validates model output into effect settings (never trusts it blindly).</summary>
        internal static AssistantResult FromJson(string text)
        {
            int a = text.IndexOf('{'), b = text.LastIndexOf('}');
            if (a < 0 || b <= a) return null;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(text.Substring(a, b - a + 1)))
                {
                    JsonElement r = doc.RootElement;
                    string id = Str(r, "effect", "rainbow");
                    if (!Effects.All.Any(e => e.Id == id)) return null;
                    var s = Effects.Get(id).CreateDefault();
                    JsonElement cols;
                    if (r.TryGetProperty("colors", out cols) && cols.ValueKind == JsonValueKind.Array)
                    {
                        var list = new List<string>();
                        foreach (JsonElement c in cols.EnumerateArray()) { Rgb rgb; if (c.ValueKind == JsonValueKind.String && Rgb.TryParse(c.GetString(), out rgb)) list.Add(rgb.ToHex()); }
                        if (list.Count > 0) s.Colors = list.Take(6).ToList();
                    }
                    s.Speed = Int(r, "speed", s.Speed);
                    s.Brightness = Int(r, "brightness", 100);
                    s.Size = Int(r, "size", 50);
                    s.Density = Int(r, "density", 50);
                    switch (Str(r, "direction", "forward"))
                    {
                        case "reverse": s.Direction = EffectDirection.Reverse; break;
                        case "center_out": s.Direction = EffectDirection.CenterOut; break;
                        case "inward": s.Direction = EffectDirection.Inward; break;
                    }
                    JsonElement react;
                    if (r.TryGetProperty("react", out react) && react.ValueKind == JsonValueKind.Object)
                    {
                        s.React = ParseSource(Str(react, "source", "none"));
                        s.ReactMode = ParseMode(Str(react, "mode", "tint"));
                        Rgb rc; if (Rgb.TryParse(Str(react, "color", ""), out rc)) s.ReactColor = rc.ToHex();
                        s.ReactFrom = Int(react, "from", 45);
                        s.ReactTo = Int(react, "to", 85);
                        s.ReactStrength = Int(react, "strength", 80);
                        if (s.ReactTo <= s.ReactFrom) s.ReactTo = s.ReactFrom + 10;
                    }
                    LightingSettings.SanitizeEffect(s);
                    return new AssistantResult { Effect = s, Explanation = Str(r, "explanation", L.T("Here's your effect.")) };
                }
            }
            catch
            {
                return null;
            }
        }

        private static string Str(JsonElement e, string name, string fallback)
        {
            JsonElement v;
            return e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : fallback;
        }

        private static int Int(JsonElement e, string name, int fallback)
        {
            JsonElement v; double d;
            if (e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out d)) return (int)Math.Round(d);
            return fallback;
        }

        internal static ReactSource ParseSource(string s)
        {
            switch (s)
            {
                case "hottest_temp": return ReactSource.HottestTemp;
                case "cpu_temp": return ReactSource.CpuTemp;
                case "gpu_temp": return ReactSource.GpuTemp;
                case "cpu_load": return ReactSource.CpuLoad;
                case "gpu_load": return ReactSource.GpuLoad;
                case "fan_speed": return ReactSource.FanSpeed;
                case "audio_level": return ReactSource.AudioLevel;
                case "audio_bass": return ReactSource.AudioBass;
                default: return ReactSource.None;
            }
        }

        private static ReactMode ParseMode(string s)
        {
            switch (s)
            {
                case "brightness": return ReactMode.Brightness;
                case "speed": return ReactMode.Speed;
                case "hue_shift": return ReactMode.HueShift;
                default: return ReactMode.Tint;
            }
        }

        private void Unload()
        {
            if (_tokenizer != null) { try { _tokenizer.Dispose(); } catch { } _tokenizer = null; }
            if (_model != null) { try { _model.Dispose(); } catch { } _model = null; }
            _device = null;
        }

        public void Dispose() { lock (_gate) Unload(); }
    }

    /// <summary>Understands common lighting requests without the model (keywords for effects, colors, speed and reactions).</summary>
    internal static class PhraseParser
    {
        private static readonly Dictionary<string, string> ColorWords = new Dictionary<string, string>
        {
            { "red", "#FF1A1A" }, { "crimson", "#DC143C" }, { "orange", "#FF7A00" }, { "amber", "#FFB300" }, { "gold", "#FFD700" },
            { "yellow", "#FFE600" }, { "lime", "#9DFF00" }, { "green", "#00E25B" }, { "mint", "#3DFFB0" }, { "teal", "#00B3A4" },
            { "cyan", "#00E5FF" }, { "turquoise", "#40E0D0" }, { "sky", "#5CC8FF" }, { "blue", "#1E5BFF" }, { "navy", "#0A1F66" },
            { "indigo", "#4B0082" }, { "purple", "#8B5CF6" }, { "violet", "#9B30FF" }, { "magenta", "#FF00C8" }, { "pink", "#FF5CA8" },
            { "rose", "#FF3D7F" }, { "white", "#FFFFFF" }, { "warm white", "#FFC58F" }, { "ice", "#BDEBFF" }, { "silver", "#C0C8D0" }
        };

        private static readonly Dictionary<string, string> EffectWords = new Dictionary<string, string>
        {
            { "ocean", "ocean" }, { "sea", "ocean" }, { "wave", "wave" }, { "rainbow", "rainbow" }, { "fire", "fire" }, { "flame", "fire" },
            { "candle", "candle" }, { "lava", "lava" }, { "aurora", "aurora" }, { "northern light", "aurora" }, { "rain", "rain" },
            { "storm", "storm" }, { "lightning", "storm" }, { "star", "twinkle" }, { "twinkl", "twinkle" }, { "sparkl", "sparkle" },
            { "confetti", "confetti" }, { "police", "police" }, { "matrix", "matrix" }, { "code rain", "matrix" }, { "galaxy", "galaxy" },
            { "space", "galaxy" }, { "comet", "comet" }, { "meteor", "meteors" }, { "shooting star", "meteors" }, { "scanner", "scanner" },
            { "knight rider", "scanner" }, { "chase", "chase" }, { "marquee", "chase" }, { "breath", "breathing" }, { "pulse", "pulse" },
            { "heartbeat", "heartbeat" }, { "strobe", "strobe" }, { "flash", "strobe" }, { "gradient", "gradientshift" }, { "plasma", "plasma" },
            { "sunset", "sunset" }, { "spectrum", "audiospectrum" }, { "equalizer", "audiospectrum" }, { "music", "audiopulse" },
            { "beat", "audiopulse" }, { "vu", "audiovu" }, { "screen", "ambient" }, { "ambilight", "ambient" }, { "movie", "ambient" },
            { "temperature", "temperature" }, { "cpu load", "cpumeter" }, { "gpu load", "gpumeter" }, { "fan", "fanspin" },
            { "static", "static" }, { "solid", "static" }, { "off", "off" }, { "cycle", "colorcycle" }, { "wipe", "wipe" }
        };

        public static AssistantResult Parse(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            string effect = null;
            int bestPos = int.MaxValue;
            foreach (KeyValuePair<string, string> kv in EffectWords)
            {
                int p = t.IndexOf(kv.Key, StringComparison.Ordinal);
                if (p >= 0 && p < bestPos) { bestPos = p; effect = kv.Value; }
            }
            if (effect == null) effect = "gradientshift";
            EffectSettings s = Effects.Get(effect).CreateDefault();

            // colors in the order they're mentioned; a color after "turn"/"go"/"red when" is the reaction color
            string reactPart = null;
            Match when = Regex.Match(t, @"(turn|turns|go|goes|become|becomes|fade to|fades to)\s+([a-z ]+?)\s+(when|if|as)\b");
            if (when.Success) reactPart = when.Groups[2].Value.Trim();
            string colorPart = when.Success ? t.Remove(when.Index, when.Length) : t;
            var found = new List<KeyValuePair<int, string>>();
            foreach (KeyValuePair<string, string> kv in ColorWords.OrderByDescending(k => k.Key.Length))
            {
                int p = colorPart.IndexOf(kv.Key, StringComparison.Ordinal);
                if (p >= 0 && !found.Any(f => Math.Abs(f.Key - p) < 2)) found.Add(new KeyValuePair<int, string>(p, kv.Value));
            }
            if (found.Count > 0) s.Colors = found.OrderBy(f => f.Key).Select(f => f.Value).Take(6).ToList();
            if (found.Count == 1 && Effects.Get(effect).DefaultColors.Length >= 2 && effect != "static" && effect != "breathing")
                s.Colors.Add(Rgb.Lerp(Rgb.Parse(s.Colors[0], Rgb.White), Rgb.Black, 0.85f).ToHex());

            if (Regex.IsMatch(t, @"\b(slow|slowly|calm|gentle|relax|chill|lazy)")) s.Speed = 18;
            else if (Regex.IsMatch(t, @"\b(fast|quick|rapid|energetic|crazy|hyper)")) s.Speed = 82;
            if (Regex.IsMatch(t, @"\b(dim|subtle|soft|night)")) s.Brightness = 45;
            if (Regex.IsMatch(t, @"\b(reverse|backward|right to left)")) s.Direction = EffectDirection.Reverse;
            if (Regex.IsMatch(t, @"\b(center|centre|middle)")) s.Direction = EffectDirection.CenterOut;

            // reactions: "... when the gpu gets hot", "... brighter with cpu load", "... with the music"
            bool gpu = t.Contains("gpu") || t.Contains("graphics"), cpu = t.Contains("cpu") || t.Contains("processor");
            if (Regex.IsMatch(t, @"\b(hot|heat|temp|warm)"))
            {
                s.React = gpu && !cpu ? ReactSource.GpuTemp : (cpu && !gpu ? ReactSource.CpuTemp : ReactSource.HottestTemp);
                s.ReactMode = ReactMode.Tint;
                s.ReactColor = reactPart != null && ColorWords.ContainsKey(reactPart) ? ColorWords[reactPart] : "#FF2A2A";
                s.ReactFrom = 50; s.ReactTo = 82; s.ReactStrength = 85;
            }
            else if (Regex.IsMatch(t, @"\b(load|busy|work)") && effect != "cpumeter" && effect != "gpumeter")
            {
                s.React = gpu ? ReactSource.GpuLoad : ReactSource.CpuLoad;
                s.ReactMode = Regex.IsMatch(t, @"\b(fast|speed)") ? ReactMode.Speed : ReactMode.Brightness;
                s.ReactFrom = 5; s.ReactTo = 95; s.ReactStrength = 70;
            }
            else if (Regex.IsMatch(t, @"\b(music|audio|sound|beat|bass)") && !Effects.Get(effect).NeedsAudio)
            {
                s.React = ReactSource.AudioBass; s.ReactMode = ReactMode.Brightness; s.ReactFrom = 5; s.ReactTo = 80; s.ReactStrength = 75;
            }
            LightingSettings.SanitizeEffect(s);
            string name = L.T(Effects.Get(effect).Name);
            string expl = (s.React != ReactSource.None ? L.F("{0}, reacting to {1}.", name, L.T(Describe(s.React))) : name + ".") + " " +
                          L.T("(Built-in parser; download the local AI model in the AI tab for free-form descriptions.)");
            return new AssistantResult { Effect = s, Explanation = expl, UsedModel = false };
        }

        private static string Describe(ReactSource r)
        {
            switch (r)
            {
                case ReactSource.GpuTemp: return L.N("GPU temperature");
                case ReactSource.CpuTemp: return L.N("CPU temperature");
                case ReactSource.HottestTemp: return L.N("temperature");
                case ReactSource.CpuLoad: return L.N("CPU load");
                case ReactSource.GpuLoad: return L.N("GPU load");
                case ReactSource.AudioBass: return L.N("the music");
                case ReactSource.AudioLevel: return L.N("the music");
                case ReactSource.FanSpeed: return L.N("fan speed");
                default: return r.ToString();
            }
        }
    }
}
