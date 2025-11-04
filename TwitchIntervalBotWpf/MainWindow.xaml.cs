using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IOPath = System.IO.Path;


namespace TwitchIntervalBotWpf
{
    public partial class MainWindow : Window
    {
        private Config _cfg = new();
        private CancellationTokenSource? _runCts;
        private readonly string _configPath = IOPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TwitchIntervalBotWpf", "config.json");

        public MainWindow()
        {
            InitializeComponent();
            Title = "Twitch Interval Bot (WPF)";
            Directory.CreateDirectory(IOPath.GetDirectoryName(_configPath)!);

            ChkShow.Checked += (_, __) => ToggleTokenVisibility(true);
            ChkShow.Unchecked += (_, __) => ToggleTokenVisibility(false);

            BtnAdd.Click += (_, __) => AddMessage();
            BtnRemove.Click += (_, __) => RemoveSelectedMessage();

            BtnSave.Click += async (_, __) => await SaveConfigAsync();
            BtnValidate.Click += async (_, __) => await ValidateButtonAsync();

            BtnStart.Click += async (_, __) => await StartAsync();
            BtnStop.Click += (_, __) => Stop();

            BtnClear.Click += (_, __) => ClearAllFields();

            _ = LoadConfigAsync();
        }

        // Helpers for UI
        private void ToggleTokenVisibility(bool show)
        {
            PwdAccess.PasswordChar = show ? '\0' : '•';
            PwdRefresh.PasswordChar = show ? '\0' : '•';
            PwdClientSecret.PasswordChar = show ? '\0' : '•';
        }


        private void ClearAllFields()
        {
            TxtUsername.Clear();
            PwdAccess.Clear();
            PwdRefresh.Clear();
            TxtClientId.Clear();
            PwdClientSecret.Clear();
            TxtNewMessage.Clear();
            ListMessages.Items.Clear();
            TxtFixedMinutes.Text = "10";
            TxtMinMinutes.Text = "5";
            TxtMaxMinutes.Text = "15";
            RadFixed.IsChecked = true;
            CmbRotation.SelectedIndex = 0;
            TxtLog.Clear();

            Log("✅ All fields cleared.");
        }

        private void AddMessage()
        {
            var text = TxtNewMessage.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) return;
            ListMessages.Items.Add(text);
            TxtNewMessage.Clear();
        }

        private void RemoveSelectedMessage()
        {
            var sel = ListMessages.SelectedItem;
            if (sel != null) ListMessages.Items.Remove(sel);
        }

        private void Log(string line)
        {
            Dispatcher.Invoke(() =>
            {
                TxtLog.AppendText(line + Environment.NewLine);
                TxtLog.ScrollToEnd();
            });
        }

        // Load/Save Config
        private async Task LoadConfigAsync()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var json = await File.ReadAllTextAsync(_configPath);
                    _cfg = JsonSerializer.Deserialize<Config>(json) ?? new Config();
                    TxtUsername.Text = _cfg.Username;
                    PwdAccess.Password = TrimOauth(_cfg.AccessToken);
                    PwdRefresh.Password = _cfg.RefreshToken;
                    TxtClientId.Text = _cfg.ClientId;
                    PwdClientSecret.Password = _cfg.ClientSecret;
                    TxtFixedMinutes.Text = _cfg.FixedMinutes.ToString();
                    TxtMinMinutes.Text = _cfg.RangeMinMinutes.ToString();
                    TxtMaxMinutes.Text = _cfg.RangeMaxMinutes.ToString();
                    if (_cfg.IntervalMode == IntervalMode.Random) { RadRandom.IsChecked = true; } else { RadFixed.IsChecked = true; }
                    if (_cfg.Rotation == RotationMode.Random) { CmbRotation.SelectedIndex = 1; } else { CmbRotation.SelectedIndex = 0; }
                    ListMessages.Items.Clear();
                    foreach (var m in _cfg.Messages) ListMessages.Items.Add(m);
                    Log($"Loaded config: {_configPath}");
                }
            }
            catch (Exception ex)
            {
                Log($"[warn] load failed: {ex.Message}");
            }
        }

        private async Task SaveConfigAsync()
        {
            try
            {
                _cfg.Username = TxtUsername.Text.Trim().ToLowerInvariant();
                _cfg.AccessToken = EnsureOauthPrefix(PwdAccess.Password.Trim());
                _cfg.RefreshToken = PwdRefresh.Password.Trim();
                _cfg.ClientId = TxtClientId.Text.Trim();
                _cfg.ClientSecret = PwdClientSecret.Password.Trim();

                _cfg.Messages = ListMessages.Items.Cast<string>().Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                _cfg.IntervalMode = (RadRandom.IsChecked == true) ? IntervalMode.Random : IntervalMode.Fixed;
                _cfg.FixedMinutes = ToInt(TxtFixedMinutes.Text, 10);
                _cfg.RangeMinMinutes = ToInt(TxtMinMinutes.Text, 5);
                _cfg.RangeMaxMinutes = ToInt(TxtMaxMinutes.Text, 15);
                _cfg.Rotation = (CmbRotation.SelectedIndex == 1) ? RotationMode.Random : RotationMode.Sequential;

                var dir = IOPath.GetDirectoryName(_configPath)!;
                Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(_configPath, json);
                Log("Saved config.");
            }
            catch (Exception ex)
            {
                Log($"[error] save failed: {ex.Message}");
            }
        }

        // Buttons
        private async Task ValidateButtonAsync()
        {
            await SaveConfigAsync();
            var (ok, login, scopes, raw) = await TokenHelper.ValidateAsync(_cfg.AccessToken);
            Log($"VALIDATE ok={ok}, login={login}, scopes=[{string.Join(",", scopes)}]");
            if (!ok) Log(raw);
            if (ok && !login.Equals(_cfg.Username, StringComparison.OrdinalIgnoreCase))
                Log($"⚠ token belongs to @{login}, username field is @{_cfg.Username}");
            if (ok && (!scopes.Contains("chat:read") || !scopes.Contains("chat:edit")))
                Log("❌ token missing chat:read and/or chat:edit");
        }

        private async Task StartAsync()
        {
            await SaveConfigAsync();
            if (_runCts != null) { Log("Already running."); return; }
            if (!_cfg.ValidForStart(out var why))
            { Log("❌ " + why); return; }
            if (_cfg.Messages.Count == 0)
            { Log("❌ Add at least one message."); return; }

            // Validate or Refresh Token
            var (ok, _, _, _) = await TokenHelper.ValidateAsync(_cfg.AccessToken);
            if (!ok)
            {
                Log("Access token invalid/expired — refreshing…");
                var refreshed = await TokenHelper.RefreshAsync(_cfg);
                if (!refreshed)
                {
                    Log("❌ refresh failed");
                    return;
                }
                await SaveConfigAsync();
                (ok, _, _, _) = await TokenHelper.ValidateAsync(_cfg.AccessToken);
                if (!ok) { Log("❌ token still invalid after refresh"); return; }
            }

            _runCts = new CancellationTokenSource();
            BtnStart.IsEnabled = false; BtnStop.IsEnabled = true;

            _ = Task.Run(() => BotLoopAsync(_cfg, _runCts.Token));
        }

        private void Stop()
        {
            _runCts?.Cancel();
            _runCts = null;
            BtnStart.IsEnabled = true; BtnStop.IsEnabled = false;
            Log("Stopped.");
        }

        // Bot Loop
        private async Task BotLoopAsync(Config cfg, CancellationToken ct)
        {
            string channel = cfg.Username.ToLowerInvariant();
            int attempt = 0;
            int index = 0;
            var rng = new Random();

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var (tcp, ssl, port) = await NetHelper.ConnectTlsAsync("irc.chat.twitch.tv", new[] { 6697, 443 }, ct);
                    Log($"TLS connected on {port}");

                    using var writer = new StreamWriter(ssl, new UTF8Encoding(false)) { AutoFlush = true };
                    using var reader = new StreamReader(ssl, Encoding.UTF8);

                    // AUTH + JOIN
                    await writer.WriteLineAsync($"PASS {cfg.AccessToken}");
                    await writer.WriteLineAsync($"NICK {cfg.Username}");
                    await writer.WriteLineAsync("CAP REQ :twitch.tv/tags twitch.tv/commands twitch.tv/membership");
                    await writer.WriteLineAsync($"JOIN #{channel}");
                    Log($"Joined #{channel} as @{cfg.Username}");

                    // Reader
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var readTask = Task.Run(async () =>
                    {
                        while (!readCts.Token.IsCancellationRequested)
                        {
                            var line = await reader.ReadLineAsync();
                            if (line == null) { Log("<< [DISCONNECTED]"); break; }

                            if (line.StartsWith("PING", StringComparison.OrdinalIgnoreCase))
                            { await writer.WriteLineAsync(line.Replace("PING", "PONG")); continue; }

                            if (line.Contains(" NOTICE ", StringComparison.Ordinal))
                            {
                                var id = Helpers.ParseMsgId(line);
                                Log($"[NOTICE] {id}");
                                if (id == "msg_requires_verified_phone")
                                    Log("→ Add a phone number to the bot account OR disable Phone-Verified Chat.");
                            }
                        }
                    }, readCts.Token);

                    await Task.Delay(1500, ct);

                    DateTimeOffset nextRefresh = DateTimeOffset.UtcNow.AddMinutes(50);
                    while (!ct.IsCancellationRequested)
                    {
                        // choose message
                        string message = cfg.Rotation == RotationMode.Random
                            ? cfg.Messages[rng.Next(cfg.Messages.Count)]
                            : cfg.Messages[index++ % cfg.Messages.Count];

                        await writer.WriteLineAsync($"PRIVMSG #{channel} :{message}");
                        Log($"→ Sent {DateTime.Now:T}: {message}");

                        // compute next wait
                        TimeSpan wait = cfg.IntervalMode == IntervalMode.Fixed
                            ? TimeSpan.FromMinutes(Clamp(cfg.FixedMinutes, 5, 60))
                            : TimeSpan.FromMinutes(rng.Next(Clamp(cfg.RangeMinMinutes, 1, 60),
                                                            Clamp(cfg.RangeMaxMinutes + 1, 2, 120)));

                        // token refresh window
                        if (DateTimeOffset.UtcNow >= nextRefresh)
                        {
                            Log("Refreshing access token…");
                            if (await TokenHelper.RefreshAsync(cfg))
                            {
                                await SaveConfigAsync();
                                Log("Access token refreshed.");
                            }
                            nextRefresh = DateTimeOffset.UtcNow.AddMinutes(50);
                        }

                        await Task.Delay(wait, ct);
                    }

                    readCts.Cancel();
                    try { await readTask; } catch { }
                    if (ct.IsCancellationRequested) break;
                }
                catch (Exception ex)
                {
                    Log($"[error] {ex.Message}");
                }

                attempt++;
                int backoff = Math.Min(30000, 1000 * attempt * attempt);
                Log($"Reconnecting in {backoff / 1000.0:0.0}s …");
                try { await Task.Delay(backoff, ct); } catch { }
            }
        }

        // Utilities and Models
        static int ToInt(string s, int def) => int.TryParse(s, out var n) ? n : def;
        static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));
        static string EnsureOauthPrefix(string token) =>
            token.StartsWith("oauth:", StringComparison.OrdinalIgnoreCase) ? token : "oauth:" + token;
        static string TrimOauth(string token) =>
            token.StartsWith("oauth:", StringComparison.OrdinalIgnoreCase) ? token[6..] : token;

        public enum IntervalMode { Fixed, Random }
        public enum RotationMode { Sequential, Random }

        public class Config
        {
            public string Username { get; set; } = "";
            public string AccessToken { get; set; } = "";  // store as "oauth:..."
            public string RefreshToken { get; set; } = "";
            public string ClientId { get; set; } = "";
            public string ClientSecret { get; set; } = "";
            public List<string> Messages { get; set; } = new();
            public IntervalMode IntervalMode { get; set; } = IntervalMode.Fixed;
            public int FixedMinutes { get; set; } = 10;
            public int RangeMinMinutes { get; set; } = 5;
            public int RangeMaxMinutes { get; set; } = 15;
            public RotationMode Rotation { get; set; } = RotationMode.Sequential;

            public bool ValidForStart(out string why)
            {
                if (string.IsNullOrWhiteSpace(Username)) { why = "Username required."; return false; }
                if (string.IsNullOrWhiteSpace(AccessToken) ||
                    string.IsNullOrWhiteSpace(RefreshToken) ||
                    string.IsNullOrWhiteSpace(ClientId) ||
                    string.IsNullOrWhiteSpace(ClientSecret))
                { why = "Fill Access/Refresh/ClientId/ClientSecret."; return false; }
                why = ""; return true;
            }
        }

        static class Helpers
        {
            public static string ParseMsgId(string noticeLine)
            {
                if (!noticeLine.StartsWith("@")) return "unknown";
                int sp = noticeLine.IndexOf(' ');
                if (sp <= 0) return "unknown";
                foreach (var t in noticeLine.Substring(1, sp - 1).Split(';'))
                    if (t.StartsWith("msg-id=")) return t.Substring(7);
                return "unknown";
            }
        }

        static class NetHelper
        {
            public static async Task<(TcpClient, SslStream, int)> ConnectTlsAsync(string host, int[] ports, CancellationToken ct)
            {
                Exception? last = null;
                foreach (var p in ports)
                {
                    try
                    {
                        var tcp = new TcpClient();
                        using var reg = ct.Register(() => { try { tcp.Close(); } catch { } });
                        await tcp.ConnectAsync(host, p);
                        var ssl = new SslStream(tcp.GetStream(), false);
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                        {
                            TargetHost = host,
                            EnabledSslProtocols = SslProtocols.Tls12
                        });
                        return (tcp, ssl, p);
                    }
                    catch (Exception ex) { last = ex; }
                }
                throw new Exception($"TLS connect failed: {last?.Message}");
            }
        }

        static class TokenHelper
        {
            public static async Task<(bool ok, string login, string[] scopes, string raw)> ValidateAsync(string oauthWithPrefix)
            {
                try
                {
                    var token = oauthWithPrefix.StartsWith("oauth:", StringComparison.OrdinalIgnoreCase)
                        ? oauthWithPrefix[6..] : oauthWithPrefix;

                    using var http = new HttpClient();
                    http.DefaultRequestHeaders.Add("Authorization", $"OAuth {token}");
                    var res = await http.GetAsync("https://id.twitch.tv/oauth2/validate");
                    var body = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode) return (false, "", Array.Empty<string>(), body);

                    using var doc = JsonDocument.Parse(body);
                    var login = doc.RootElement.GetProperty("login").GetString() ?? "";
                    var scopes = doc.RootElement.TryGetProperty("scopes", out var s) && s.ValueKind == JsonValueKind.Array
                        ? s.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()
                        : Array.Empty<string>();
                    return (true, login, scopes, body);
                }
                catch (Exception ex) { return (false, "", Array.Empty<string>(), ex.Message); }
            }

            public static async Task<bool> RefreshAsync(Config cfg)
            {
                try
                {
                    using var http = new HttpClient();
                    var url = "https://id.twitch.tv/oauth2/token" +
                              $"?grant_type=refresh_token" +
                              $"&refresh_token={Uri.EscapeDataString(cfg.RefreshToken)}" +
                              $"&client_id={cfg.ClientId}" +
                              $"&client_secret={cfg.ClientSecret}";
                    var res = await http.PostAsync(url, null);
                    var body = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode) return false;

                    using var doc = JsonDocument.Parse(body);
                    var access = doc.RootElement.GetProperty("access_token").GetString() ?? "";
                    var refresh = doc.RootElement.GetProperty("refresh_token").GetString() ?? cfg.RefreshToken;

                    cfg.AccessToken = access.StartsWith("oauth:", StringComparison.OrdinalIgnoreCase) ? access : "oauth:" + access;
                    cfg.RefreshToken = refresh;
                    return true;
                }
                catch { return false; }
            }
        }
    }
}
