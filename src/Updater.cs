using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FanPilot
{
    /// <summary>An update published as a GitHub release.</summary>
    public sealed class UpdateInfo
    {
        public Version Version;
        public string Tag;
        public string MsiUrl;
        public string MsiName;
        public long MsiSize;
        public string Sha256;      // lowercase hex, from the release asset digest or SHA256SUMS.txt
        public string NotesUrl;
    }

    /// <summary>
    /// Automatic updates from the public GitHub repository's releases:
    /// checks releases/latest, downloads the MSI into an admin-only folder, verifies its SHA-256
    /// and runs a silent msiexec upgrade, then starts the new version in the tray.
    /// </summary>
    internal static class Updater
    {
        public const string Repository = "HemWeb-NL/FanPilot";
        public static readonly string ReleasesPage = "https://github.com/" + Repository + "/releases";

        private static readonly HttpClient Http = CreateClient();
        private static int _busy;

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("FanPilot/" + CurrentVersion);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        public static Version CurrentVersion
        {
            get
            {
                string v = Application.ProductVersion.Split('+')[0];
                Version parsed;
                return Version.TryParse(v, out parsed) ? Normalize(parsed) : new Version(0, 0, 0);
            }
        }

        private static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>Returns the latest release when it is newer than this build, otherwise null.</summary>
        public static async Task<UpdateInfo> CheckAsync(CancellationToken ct)
        {
            string json = await Http.GetStringAsync("https://api.github.com/repos/" + Repository + "/releases/latest", ct).ConfigureAwait(false);
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                JsonElement r = doc.RootElement;
                if (r.TryGetProperty("draft", out JsonElement d) && d.GetBoolean()) return null;
                if (r.TryGetProperty("prerelease", out JsonElement p) && p.GetBoolean()) return null;
                string tag = r.GetProperty("tag_name").GetString() ?? "";
                Version v;
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out v)) return null;
                v = Normalize(v);
                if (v <= CurrentVersion) return null;

                var info = new UpdateInfo { Version = v, Tag = tag, NotesUrl = r.TryGetProperty("html_url", out JsonElement h) ? h.GetString() : ReleasesPage };
                string sumsUrl = null;
                foreach (JsonElement a in r.GetProperty("assets").EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    string url = a.GetProperty("browser_download_url").GetString();
                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                    {
                        info.MsiName = name;
                        info.MsiUrl = url;
                        info.MsiSize = a.TryGetProperty("size", out JsonElement s) ? s.GetInt64() : 0;
                        if (a.TryGetProperty("digest", out JsonElement dg) && dg.ValueKind == JsonValueKind.String)
                        {
                            string digest = dg.GetString() ?? "";
                            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7).ToLowerInvariant();
                        }
                    }
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
                }
                if (info.MsiUrl == null) return null;

                if (info.Sha256 == null && sumsUrl != null)
                {
                    string sums = await Http.GetStringAsync(sumsUrl, ct).ConfigureAwait(false);
                    foreach (string line in sums.Split('\n'))
                    {
                        string[] parts = line.Trim().Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 2 && parts[1].Equals(info.MsiName, StringComparison.OrdinalIgnoreCase)) info.Sha256 = parts[0].ToLowerInvariant();
                    }
                }
                if (info.Sha256 == null || info.Sha256.Length != 64) return null; // never install an unverifiable file
                return info;
            }
        }

        /// <summary>
        /// Downloads and verifies the MSI, then starts a detached elevated helper that installs it
        /// silently and relaunches FanPilot. The installer closes this instance through the usual --exit path.
        /// </summary>
        public static async Task InstallAsync(UpdateInfo u, IProgress<float> progress, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) throw new InvalidOperationException(L.T("An update is already being installed."));
            try
            {
                // %ProgramData%\FanPilot\updates is created by this elevated process and only writable by
                // administrators, so nothing unprivileged can swap the file between the check and msiexec.
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanPilot", "updates");
                Directory.CreateDirectory(dir);
                foreach (string old in Directory.GetFiles(dir, "*.msi")) { try { File.Delete(old); } catch { } }
                string msi = Path.Combine(dir, "FanPilot-" + u.Version + ".msi");
                string part = msi + ".part";

                using (HttpResponseMessage resp = await Http.GetAsync(u.MsiUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? u.MsiSize;
                    using (Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buf = new byte[1 << 16];
                        long done = 0; int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            done += n;
                            if (progress != null && total > 0) progress.Report(Math.Min(1f, done / (float)total));
                        }
                    }
                }

                string hash;
                using (var fs = File.OpenRead(part))
                using (SHA256 sha = SHA256.Create())
                    hash = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
                if (hash != u.Sha256)
                {
                    try { File.Delete(part); } catch { }
                    throw new InvalidDataException(L.T("The downloaded installer failed its SHA-256 check and was deleted."));
                }
                if (File.Exists(msi)) File.Delete(msi);
                File.Move(part, msi);

                string log = Path.Combine(dir, "install-" + u.Version + ".log");
                string exe = Application.ExecutablePath;
                // The helper outlives this process: msiexec stops FanPilot, upgrades it, then the new version starts in the tray.
                string script =
                    "$p = Start-Process -FilePath 'msiexec.exe' -ArgumentList @('/i', '\"" + Ps(msi) + "\"', '/qn', '/norestart', '/l*v', '\"" + Ps(log) + "\"') -Wait -PassThru;" +
                    "Start-Sleep -Seconds 2;" +
                    "if (Test-Path -LiteralPath '" + Ps(exe) + "') { Start-Process -FilePath '" + Ps(exe) + "' -ArgumentList '--tray' }";
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = dir
                };
                Log.Write("Installing update " + u.Version + " from " + msi);
                Process.Start(psi);
            }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        private static string Ps(string s) { return s.Replace("'", "''"); }
    }
}
