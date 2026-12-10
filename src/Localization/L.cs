using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FanPilot
{
    /// <summary>
    /// Translations for everything the user sees (10 Dec 2026).
    /// The English text is the key: <c>L.T("Fans")</c>, <c>L.F("Fan {0}", n)</c>. Each language is one embedded
    /// JSON file (src/Localization/lang/&lt;code&gt;.json) mapping English to the translation; a missing entry simply
    /// shows the English text. <c>L.N("...")</c> only marks a string for translation (it returns it unchanged) so
    /// tools/check_translations.py also finds texts that are stored first and translated where they are shown.
    /// Log lines, settings keys and identifiers are never translated.
    /// </summary>
    internal static class L
    {
        public sealed class Language
        {
            public string Code;        // file name and culture name, e.g. "pt-BR"
            public string NativeName;  // shown in the language picker, in its own script
            public string EnglishName; // used when asking the local AI model to answer in this language
            public bool Rtl;
        }

        /// <summary>Every language FanPilot ships, English (the source) first.</summary>
        public static readonly Language[] Languages =
        {
            new Language { Code = "en", NativeName = "English", EnglishName = "English" },
            new Language { Code = "es", NativeName = "Español", EnglishName = "Spanish" },
            new Language { Code = "fr", NativeName = "Français", EnglishName = "French" },
            new Language { Code = "de", NativeName = "Deutsch", EnglishName = "German" },
            new Language { Code = "pt-BR", NativeName = "Português (Brasil)", EnglishName = "Brazilian Portuguese" },
            new Language { Code = "it", NativeName = "Italiano", EnglishName = "Italian" },
            new Language { Code = "nl", NativeName = "Nederlands", EnglishName = "Dutch" },
            new Language { Code = "pl", NativeName = "Polski", EnglishName = "Polish" },
            new Language { Code = "tr", NativeName = "Türkçe", EnglishName = "Turkish" },
            new Language { Code = "ru", NativeName = "Русский", EnglishName = "Russian" },
            new Language { Code = "uk", NativeName = "Українська", EnglishName = "Ukrainian" },
            new Language { Code = "ar", NativeName = "العربية", EnglishName = "Arabic", Rtl = true },
            new Language { Code = "hi", NativeName = "हिन्दी", EnglishName = "Hindi" },
            new Language { Code = "id", NativeName = "Bahasa Indonesia", EnglishName = "Indonesian" },
            new Language { Code = "vi", NativeName = "Tiếng Việt", EnglishName = "Vietnamese" },
            new Language { Code = "th", NativeName = "ไทย", EnglishName = "Thai" },
            new Language { Code = "ja", NativeName = "日本語", EnglishName = "Japanese" },
            new Language { Code = "ko", NativeName = "한국어", EnglishName = "Korean" },
            new Language { Code = "zh-Hans", NativeName = "简体中文", EnglishName = "Simplified Chinese" },
            new Language { Code = "zh-Hant", NativeName = "繁體中文", EnglishName = "Traditional Chinese" },
        };

        private static volatile Dictionary<string, string> _map = new Dictionary<string, string>();
        private static volatile Language _current = Languages[0];

        /// <summary>Raised on the calling thread after <see cref="Apply"/> switched to another language.</summary>
        public static event Action Changed;

        public static Language Current { get { return _current; } }
        public static string Code { get { return _current.Code; } }
        public static bool IsRtl { get { return _current.Rtl; } }

        /// <summary>Culture of the UI language (used for upper-casing headings).</summary>
        public static CultureInfo Culture
        {
            get { try { return CultureInfo.GetCultureInfo(_current.Code); } catch { return CultureInfo.InvariantCulture; } }
        }

        /// <summary>Switches the UI language. <paramref name="setting"/> is a language code, or empty for the Windows display language.</summary>
        public static void Apply(string setting)
        {
            Language lang = Resolve(setting);
            Dictionary<string, string> map = lang.Code == "en" ? new Dictionary<string, string>() : Load(lang.Code);
            bool changed = lang != _current;
            _map = map;
            _current = lang;
            if (changed)
            {
                Action h = Changed;
                if (h != null) h();
            }
        }

        /// <summary>The language a setting stands for: a known code, otherwise the Windows display language, otherwise English.</summary>
        public static Language Resolve(string setting)
        {
            if (!string.IsNullOrEmpty(setting))
            {
                Language exact = Languages.FirstOrDefault(l => l.Code.Equals(setting, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return FromCulture(CultureInfo.CurrentUICulture);
        }

        /// <summary>Walks a culture and its parents (pt-PT → pt, zh-TW → zh-Hant) until a shipped language matches.</summary>
        public static Language FromCulture(CultureInfo c)
        {
            try
            {
                for (int guard = 0; c != null && !string.IsNullOrEmpty(c.Name) && guard < 8; guard++, c = c.Parent)
                {
                    string name = c.Name;
                    Language exact = Languages.FirstOrDefault(l => l.Code.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (exact != null) return exact;
                    // a neutral culture ("pt", "zh") takes the first language of that family
                    Language neutral = Languages.FirstOrDefault(l => l.Code.Split('-')[0].Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (neutral != null) return neutral;
                }
            }
            catch { }
            return Languages[0];
        }

        private static Dictionary<string, string> Load(string code)
        {
            try
            {
                Assembly asm = typeof(L).Assembly;
                using (Stream s = asm.GetManifestResourceStream("lang." + code + ".json"))
                {
                    if (s == null) { Log.Write("Translation file missing for " + code); return new Dictionary<string, string>(); }
                    using (var reader = new StreamReader(s, Encoding.UTF8))
                    {
                        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                        if (map == null) return new Dictionary<string, string>();
                        // drop empty entries so they fall back to English
                        return map.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Translation file for " + code + " could not be read: " + ex.Message);
                return new Dictionary<string, string>();
            }
        }

        /// <summary>Translates an English UI text. Unknown texts (device names, messages from Windows) come back unchanged.</summary>
        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english)) return english ?? "";
            string t;
            return _map.TryGetValue(english, out t) ? t : english;
        }

        /// <summary>Translates a text with {0}-style placeholders and fills them in.</summary>
        public static string F(string english, params object[] args)
        {
            try { return string.Format(T(english), args); }
            catch (FormatException)
            {
                // a broken translation must never break the UI: fall back to the English pattern
                try { return string.Format(english, args); } catch (FormatException) { return english; }
            }
        }

        /// <summary>Marks a text for translation without translating it (it is translated later with <see cref="T"/>).</summary>
        public static string N(string english) { return english; }

        /// <summary>Translates every entry of a list of marked texts.</summary>
        public static string[] All(IEnumerable<string> english) { return english.Select(T).ToArray(); }

        private static readonly Dictionary<string, Regex> Patterns = new Dictionary<string, Regex>();

        /// <summary>
        /// Translates a text that was built in English elsewhere (e.g. "Connected: 3 devices") by matching it against
        /// templates like "Connected: {0}". The filled-in parts are translated too when they are known texts.
        /// </summary>
        public static string Match(string text, params string[] templates)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string exact;
            if (_map.TryGetValue(text, out exact)) return exact;
            foreach (string tpl in templates)
            {
                Regex re;
                lock (Patterns)
                {
                    if (!Patterns.TryGetValue(tpl, out re))
                    {
                        string pattern = "^" + Regex.Replace(Regex.Escape(tpl), @"\\\{(\d)}", m => "(?<a" + m.Groups[1].Value + ">.*?)") + "$";
                        re = new Regex(pattern, RegexOptions.Singleline);
                        Patterns[tpl] = re;
                    }
                }
                System.Text.RegularExpressions.Match m2 = re.Match(text);
                if (!m2.Success) continue;
                var args = new List<object>();
                for (int i = 0; i < 4; i++)
                {
                    Group g = m2.Groups["a" + i];
                    if (!g.Success) break;
                    // the filled-in part may itself be a known text or another template ("Connected: 3 devices")
                    args.Add(g.Value.Length < text.Length ? Match(g.Value, templates) : T(g.Value));
                }
                return F(tpl, args.ToArray());
            }
            return text;
        }

        /// <summary>Upper-cases a heading with the rules of the UI language (Turkish i → İ).</summary>
        public static string Upper(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            try { return s.ToUpper(Culture); } catch { return s.ToUpperInvariant(); }
        }
    }
}
