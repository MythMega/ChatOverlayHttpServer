using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace TwitchatOverlayWebView
{
    internal static class Translator
    {
        private static Dictionary<string, string> _strings = new();

        public static void Load()
        {
            var assembly = Assembly.GetExecutingAssembly();
            string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();

            Console.WriteLine($"[Translator] Detected UI culture  : {CultureInfo.CurrentUICulture.Name}");
            Console.WriteLine($"[Translator] Two-letter lang code : {lang}");
            Console.WriteLine($"[Translator] Assembly             : {assembly.FullName}");

            // List all embedded resources so we can spot any naming mismatch
            string[] allResources = assembly.GetManifestResourceNames();
            Console.WriteLine($"[Translator] Embedded resources ({allResources.Length}) :");
            foreach (string r in allResources)
                Console.WriteLine($"[Translator]   • {r}");

            foreach (string candidate in new[] { lang, "en" })
            {
                string resourceName = $"TwitchatOverlayWebView.Translations.{candidate}.json";
                Console.WriteLine($"[Translator] Trying resource : {resourceName}");

                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream == null)
                {
                    Console.WriteLine($"[Translator]   → Not found (stream is null)");
                    continue;
                }

                Console.WriteLine($"[Translator]   → Stream opened ({stream.Length} bytes)");

                try
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    string json = reader.ReadToEnd();
                    Console.WriteLine($"[Translator]   → JSON read ({json.Length} chars)");

                    using var doc = JsonDocument.Parse(json);
                    var dict = new Dictionary<string, string>();
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        dict[prop.Name] = prop.Value.GetString() ?? string.Empty;

                    _strings = dict;
                    Console.WriteLine($"[Translator]   → Loaded {dict.Count} keys from '{candidate}.json'");
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Translator]   → ERROR parsing '{candidate}.json' : {ex.GetType().Name} : {ex.Message}");
                    // Try next candidate
                }
            }

            Console.WriteLine("[Translator] WARNING : no translation file could be loaded — keys will be displayed raw.");
            _strings = new Dictionary<string, string>();
        }

        /// <summary>Returns the translated string for the given key, with optional string.Format arguments.</summary>
        public static string T(string key, params object[] args)
        {
            if (_strings.TryGetValue(key, out string? template))
                return args.Length > 0 ? string.Format(template, args) : template;

            return key;
        }
    }
}
