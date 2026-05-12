using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TwitchatOverlayWebView.Translator;

namespace TwitchatOverlayWebView
{
    internal class Program
    {
        private static readonly ConcurrentQueue<MessageOverlays> MessageToSend = new();
        private static readonly List<(MessageOverlays element, bool displayed)> FullHistory = new();
        private static readonly object _historyLock = new();
        private static OverlayConfig _config = new();

        private static async Task Main(string[] args)
        {
            Translator.Load();
            LoadConfig();
            ValidateAndDisplayConfig();
            GenerateOverlayHtml();

            int port = _config.Port;
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");

            try
            {
                listener.Start();
                Console.WriteLine(T("server.started", $"http://localhost:{port}/"));
                Console.WriteLine(T("server.overlay_url", $"http://localhost:{port}/"));

                while (true)
                {
                    var context = await listener.GetContextAsync();
                    _ = Task.Run(() => ProcessRequestAsync(context));
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void LoadConfig()
        {
            const string configPath = "overlay_config.json";
            if (File.Exists(configPath))
            {
                try
                {
                    var json = File.ReadAllText(configPath, Encoding.UTF8);
                    _config = JsonSerializer.Deserialize(json, AppJsonContext.Default.OverlayConfig) ?? new OverlayConfig();
                    Console.WriteLine(T("config.loaded"));
                }
                catch (Exception ex)
                {
                    Console.WriteLine(T("config.read_error", ex.Message));
                    _config = new OverlayConfig();
                }
            }
            else
            {
                _config = new OverlayConfig();
                var defaultJson = JsonSerializer.Serialize(_config, new AppJsonContext(new JsonSerializerOptions { WriteIndented = true }).OverlayConfig);
                File.WriteAllText(configPath, defaultJson, Encoding.UTF8);
                Console.WriteLine(T("config.created_default", configPath));
            }
        }

        private static void ValidateAndDisplayConfig()
        {
            // --- Validate Port ---
            if (_config.Port < 1 || _config.Port > 65535)
            {
                Console.WriteLine(T("config.invalid.port", _config.Port));
                _config.Port = 5054;
            }

            // --- Validate AppendDirection ---
            var validDirections = new[] { "top", "bottom" };
            if (_config.AppendDirection == null
                || !validDirections.Contains(_config.AppendDirection.ToLowerInvariant()))
            {
                Console.WriteLine(T("config.invalid.append_direction", _config.AppendDirection ?? "null"));
                _config.AppendDirection = "bottom";
            }
            else
            {
                _config.AppendDirection = _config.AppendDirection.ToLowerInvariant();
            }

            // --- Validate MessageDisplayDuration ---
            if (_config.MessageDisplayDuration < -1 || _config.MessageDisplayDuration == 0)
            {
                Console.WriteLine(T("config.invalid.message_duration", _config.MessageDisplayDuration));
                _config.MessageDisplayDuration = 10;
            }

            // --- Validate BackgroundGlobal ---
            _config.BackgroundGlobal ??= new BackgroundConfig { Color = "000000", Opacity = 0.0 };
            if (!IsValidHexColor(_config.BackgroundGlobal.Color))
            {
                Console.WriteLine(T("config.invalid.bg_color", "BackgroundGlobal", _config.BackgroundGlobal.Color ?? "null", "000000"));
                _config.BackgroundGlobal.Color = "000000";
            }
            if (_config.BackgroundGlobal.Opacity < 0.0 || _config.BackgroundGlobal.Opacity > 1.0)
            {
                Console.WriteLine(T("config.invalid.bg_opacity", "BackgroundGlobal", _config.BackgroundGlobal.Opacity, "0"));
                _config.BackgroundGlobal.Opacity = 0.0;
            }

            // --- Validate BackgroundMessage ---
            _config.BackgroundMessage ??= new BackgroundConfig { Color = "000000", Opacity = 0.18 };
            if (!IsValidHexColor(_config.BackgroundMessage.Color))
            {
                Console.WriteLine(T("config.invalid.bg_color", "BackgroundMessage", _config.BackgroundMessage.Color ?? "null", "000000"));
                _config.BackgroundMessage.Color = "000000";
            }
            if (_config.BackgroundMessage.Opacity < 0.0 || _config.BackgroundMessage.Opacity > 1.0)
            {
                Console.WriteLine(T("config.invalid.bg_opacity", "BackgroundMessage", _config.BackgroundMessage.Opacity, "0.18"));
                _config.BackgroundMessage.Opacity = 0.18;
            }

            // --- Display loaded options ---
            Console.WriteLine(T("config.display.header"));
            Console.WriteLine(T("config.display.port", _config.Port));

            if (_config.MessageDisplayDuration == -1)
                Console.WriteLine(T("config.display.message_duration_never"));
            else
                Console.WriteLine(T("config.display.message_duration", _config.MessageDisplayDuration));

            Console.WriteLine(T("config.display.append_direction", _config.AppendDirection));
            Console.WriteLine(T("config.display.show_platform", _config.ShowPlatform));

            if (_config.IgnoredUsers.Count == 0)
                Console.WriteLine(T("config.display.ignored_users_none"));
            else
                Console.WriteLine(T("config.display.ignored_users", string.Join(", ", _config.IgnoredUsers)));

            Console.WriteLine(T("config.display.bg_global",
                _config.BackgroundGlobal.Color,
                _config.BackgroundGlobal.Opacity.ToString("0.##", CultureInfo.InvariantCulture)));
            Console.WriteLine(T("config.display.bg_message",
                _config.BackgroundMessage.Color,
                _config.BackgroundMessage.Opacity.ToString("0.##", CultureInfo.InvariantCulture)));

            Console.WriteLine(T("config.display.footer"));
        }

        private static void GenerateOverlayHtml()
        {
            const string resourceName = "TwitchatOverlayWebView.overlay_base.html";
            const string outputPath = "overlay_chat.html";

            string html;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    Console.WriteLine(T("html.base_missing", resourceName));
                    return;
                }
                using var reader = new StreamReader(stream, Encoding.UTF8);
                html = reader.ReadToEnd();
            }

            // MessageDisplayDuration est en secondes dans le JSON ; on convertit en ms pour le JS (-1 reste -1)
            int durationMs = _config.MessageDisplayDuration == -1
                ? -1
                : _config.MessageDisplayDuration * 1000;

            var configScript =
                $"const CONFIG = {{\n" +
                $"            messageDisplayDuration: {durationMs},\n" +
                $"            appendDirection: \"{_config.AppendDirection}\",\n" +
                $"            showPlatform: {(_config.ShowPlatform ? "true" : "false")}\n" +
                $"        }};";

            string slideFromY = _config.AppendDirection == "top" ? "-20px" : "20px";
            string alignItems = _config.AppendDirection == "top" ? "flex-start" : "flex-end";
            var configStyle =
                $"        .overlay {{ align-items: {alignItems}; }}\n" +
                $"        @keyframes slideIn {{\n" +
                $"            from {{ transform: translateY({slideFromY}); opacity: 0; }}\n" +
                $"            to {{ transform: translateY(0); opacity: 1; }}\n" +
                $"        }}\n" +
                $"        html, body {{ background: {HexToRgba(_config.BackgroundGlobal.Color, _config.BackgroundGlobal.Opacity)}; }}\n" +
                $"        :root {{ --box-bg: {HexToRgba(_config.BackgroundMessage.Color, _config.BackgroundMessage.Opacity)}; }}";

            html = html.Replace("/* {{CONFIG_SCRIPT}} */", configScript);
            html = html.Replace("/* {{CONFIG_STYLE}} */", configStyle);

            File.WriteAllText(outputPath, html, Encoding.UTF8);
            Console.WriteLine(T("html.generated"));
        }

        private static async Task ProcessRequestAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            response.AddHeader("Access-Control-Allow-Origin", "*");
            response.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            response.AddHeader("Access-Control-Allow-Headers", "Content-Type");

            if (request.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 200;
                response.Close();
                return;
            }

            string path = request.Url.AbsolutePath.ToLowerInvariant();

            // Servir l'overlay HTML directement
            if (request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase)
                && (path == "/" || path == "/overlay_chat.html"))
            {
                const string htmlFile = "overlay_chat.html";
                string htmlContent = File.Exists(htmlFile)
                    ? File.ReadAllText(htmlFile, Encoding.UTF8)
                    : T("http.overlay_missing");
                byte[] htmlBuffer = Encoding.UTF8.GetBytes(htmlContent);
                response.ContentType = "text/html; charset=utf-8";
                response.ContentLength64 = htmlBuffer.Length;
                await response.OutputStream.WriteAsync(htmlBuffer, 0, htmlBuffer.Length);
                response.Close();
                return;
            }

            // Servir l'éditeur de config
            if (request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) && path == "/editor")
            {
                const string editorResource = "TwitchatOverlayWebView.config_editor.html";
                string editorContent;
                using (var editorStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(editorResource))
                {
                    if (editorStream != null)
                    {
                        using var rdr = new StreamReader(editorStream, Encoding.UTF8);
                        editorContent = rdr.ReadToEnd();
                    }
                    else
                    {
                        editorContent = "<html><body>config_editor.html introuvable.</body></html>";
                    }
                }
                byte[] editorBuffer = Encoding.UTF8.GetBytes(editorContent);
                response.ContentType = "text/html; charset=utf-8";
                response.ContentLength64 = editorBuffer.Length;
                await response.OutputStream.WriteAsync(editorBuffer, 0, editorBuffer.Length);
                response.Close();
                return;
            }

            string responseText;

            try
            {
                switch (request.HttpMethod.ToUpperInvariant())
                {
                    case "GET":
                        responseText = await HandleGetAsync(request);
                        break;

                    case "POST":
                        using (var reader = new StreamReader(request.InputStream, request.ContentEncoding))
                        {
                            string body = await reader.ReadToEndAsync();
                            responseText = await HandlePostAsync(request, body);
                        }
                        break;

                    default:
                        responseText = JsonString(T("http.unsupported_method"));
                        break;
                }
            }
            catch (Exception ex)
            {
                responseText = JsonString(T("http.internal_error", ex.Message));
            }

            byte[] buffer = Encoding.UTF8.GetBytes(responseText);
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = buffer.Length;

            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            response.Close();
        }

        private static Task<string> HandleGetAsync(HttpListenerRequest request)
        {
            string path = request.Url.AbsolutePath.ToLowerInvariant();

            return path switch
            {
                "/ping" => Task.FromResult(JsonString("Pong")),

                "/getnewmessages" => Task.FromResult(GetNewMessagesJson()),

                _ => Task.FromResult(JsonString(T("http.get_unknown_route")))
            };
        }

        private static string GetNewMessagesJson()
        {
            var list = new List<MessageOverlays>();

            while (MessageToSend.TryDequeue(out var msg))
            {
                list.Add(msg);

                lock (_historyLock)
                {
                    FullHistory.Add((msg, false));
                }
            }

            return JsonSerializer.Serialize(list, AppJsonContext.Default.ListMessageOverlays);
        }

        private static Task<string> HandlePostAsync(HttpListenerRequest request, string body)
        {
            string path = request.Url.AbsolutePath.ToLowerInvariant();

            return path switch
            {
                "/pong" => Task.FromResult(JsonString("Ping")),

                "/sendmessage" => Task.FromResult(HandleSendMessage(body)),

                "/reloadconfig" => Task.FromResult(HandleReloadConfig()),

                _ => Task.FromResult(JsonString(T("http.post_unknown_route")))
            };
        }

        private static string HandleSendMessage(string body)
        {
            try
            {
                var message = JsonSerializer.Deserialize(body, AppJsonContext.Default.MessageTwitchat);
                if (message != null)
                {
                    if (_config.IgnoredUsers.Any(u => string.Equals(u, message.Username, StringComparison.OrdinalIgnoreCase)))
                        return JsonString("IGNORED");

                    MessageToSend.Enqueue(message.ConvertToOverlay());
                    return JsonString("YES+ " + message.Username + " - " + message.MessageContent);
                }
                return JsonString("NO");
            }
            catch
            {
                return JsonString("NO");
            }
        }

        private static string HandleReloadConfig()
        {
            try
            {
                LoadConfig();
                ValidateAndDisplayConfig();
                GenerateOverlayHtml();
                return JsonString(T("config.reload_success"));
            }
            catch (Exception ex)
            {
                return JsonString(T("config.reload_error", ex.Message));
            }
        }

        private static string JsonString(string value) =>
            "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static string HexToRgba(string hex, double opacity)
        {
            hex = (hex ?? "000000").PadRight(6, '0')[..6];
            int r = Convert.ToInt32(hex[0..2], 16);
            int g = Convert.ToInt32(hex[2..4], 16);
            int b = Convert.ToInt32(hex[4..6], 16);
            string a = opacity.ToString("0.##", CultureInfo.InvariantCulture);
            return $"rgba({r}, {g}, {b}, {a})";
        }

        private static bool IsValidHexColor(string? hex) =>
            hex != null && hex.Length == 6 && hex.All(char.IsAsciiHexDigit);
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(OverlayConfig))]
    [JsonSerializable(typeof(BackgroundConfig))]
    [JsonSerializable(typeof(List<MessageOverlays>))]
    [JsonSerializable(typeof(MessageTwitchat))]
    internal partial class AppJsonContext : JsonSerializerContext { }

    public class OverlayConfig
    {
        public int Port { get; set; } = 5054;
        public int MessageDisplayDuration { get; set; } = 10;
        public string AppendDirection { get; set; } = "bottom";
        public bool ShowPlatform { get; set; } = true;
        public List<string> IgnoredUsers { get; set; } = new();
        public BackgroundConfig BackgroundGlobal { get; set; } = new() { Color = "000000", Opacity = 0.0 };
        public BackgroundConfig BackgroundMessage { get; set; } = new() { Color = "000000", Opacity = 0.18 };
    }

    public class BackgroundConfig
    {
        public string Color { get; set; } = "000000";
        public double Opacity { get; set; } = 0.0;
    }

    public class MessageOverlays
    {
        public string Username { get; set; } = "";
        public string MessageContent { get; set; } = "";
        public List<string> Badges { get; set; } = new();
        public string PlatformIcon { get; set; } = "";
        public DateTime DateTimeCode { get; set; } = DateTime.Now;
    }

    public class MessageTwitchat
    {
        public string Username { get; set; } = "";
        public string MessageContent { get; set; } = "";
        public DateTime DateTimeCode { get; set; } = DateTime.Now;
        public bool isVip { get; set; }
        public bool isSub { get; set; }
        public bool isMod { get; set; }
        public string Platform { get; set; } = "";

        internal MessageOverlays ConvertToOverlay()
        {
            var element = new MessageOverlays
            {
                Username = Username,
                MessageContent = MessageContent,
                DateTimeCode = DateTimeCode,
                Badges = new List<string>()
            };

            if (isMod)
                element.Badges.Add("https://www.alphr.com/wp-content/uploads/2021/03/How-to-Make-Someone-a-Mod-in-Twitch-scaled.jpg");
            if (isVip)
                element.Badges.Add("https://ih1.redbubble.net/image.1845435107.2254/raf,360x360,075,t,fafafa:ca443f4786.jpg");
            if (isSub)
                element.Badges.Add("https://panels.twitch.tv/panel-101881694-image-738270c8-0a40-4a2f-9912-c86f7ac433d5");

            switch (Platform.ToLower())
            {
                case "youtube":
                    element.PlatformIcon = "https://cdn-icons-png.flaticon.com/512/1384/1384060.png";
                    break;

                case "twitch":
                    element.PlatformIcon = "https://cdn-icons-png.flaticon.com/512/5968/5968819.png";
                    break;

                case "tiktok":
                    element.PlatformIcon = "https://cdn-icons-png.flaticon.com/512/3046/3046121.png";
                    break;
            }

            return element;
        }
    }
}