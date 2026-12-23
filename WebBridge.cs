using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KeyFlow
{
    // Tiny loopback-only HTTP bridge for the optional KeyFlow browser extension.
    // Raw TcpListener is used instead of HttpListener so no URL ACL / admin rights are needed.
    static class WebBridge
    {
        // Override is only for isolated regression runs; normal installs always use 17890.
        public static readonly int Port = ParsePort(Environment.GetEnvironmentVariable("KEYFLOW_BRIDGE_PORT"));
        // Fixed self-hosted extension identity generated from browser-extension.pem.
        public const string ExtensionId = "gcdappohpeaboojcfobonlannmgcdhbl";
        static TcpListener listener;
        static Thread acceptThread;
        static volatile bool running = false;
        static int seq = 0;
        static int pendingId = 0;
        static string pendingAction = "", pendingTitle = "", pendingTab = "";
        static string pendingDeliveredTab = "", pendingDeliveredTitle = "";
        static DateTime pendingUntil = DateTime.MinValue;
        static readonly ManualResetEvent ackEvent = new ManualResetEvent(false);
        static bool ackOk = false;
        static string ackDetail = "";
        static DateTime lastPollUtc = DateTime.MinValue;
        static DateTime lastStateUtc = DateTime.MinValue;
        static string extensionTitle = "";
        static bool extensionPlaying = false;
        sealed class TabSnapshot { public string Title = ""; public string Url = ""; public bool Playing; public DateTime LastSeen = DateTime.MinValue; }
        static readonly Dictionary<string, TabSnapshot> recentTabs = new Dictionary<string, TabSnapshot>();
        static readonly object stateLock = new object();

        static int ParsePort(string raw)
        {
            int p;
            return int.TryParse(raw, out p) && p >= 1024 && p <= 65535 ? p : 17890;
        }

        public static bool ExtensionAlive
        {
            get { return (DateTime.UtcNow - lastPollUtc).TotalSeconds < 4.0; }
        }

        public static void Start()
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
                running = true;
                acceptThread = new Thread(AcceptLoop);
                acceptThread.IsBackground = true;
                acceptThread.Name = "KeyFlowWebBridge";
                acceptThread.Start();
                AppCore.Log("WEB_BRIDGE listening=127.0.0.1:" + Port);
            }
            catch (Exception ex) { AppCore.Log("WEB_BRIDGE_START_FAILED " + ex.Message); }
        }

        static void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object o) { HandleClient((TcpClient)o); }, c);
                }
                catch { if (!running) break; Thread.Sleep(30); }
            }
        }

        static string Decode(string s) { try { return Uri.UnescapeDataString(s.Replace("+", " ")); } catch { return s; } }

        static Dictionary<string, string> ParseQuery(string q)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in q.Split('&'))
            {
                int p = part.IndexOf('=');
                if (p < 0) continue;
                d[Decode(part.Substring(0, p))] = Decode(part.Substring(p + 1));
            }
            return d;
        }

        static string NormalizeTitle(string s)
        {
            if (s == null) return "";
            return Regex.Replace(s, @"[\s\-_|｜·•:：,，.。!！?？""'“”‘’《》\[\]【】()（）]+", "").ToLowerInvariant();
        }

        static bool TitleMatches(string polled, string expected)
        {
            string a = NormalizeTitle(polled), b = NormalizeTitle(expected);
            if (a.Length == 0) return false;
            if (b.Length == 0) return true;
            return a == b || a.Contains(b) || b.Contains(a);
        }

        static void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 1500; client.SendTimeout = 1500;
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[8192];
                    int n = stream.Read(buffer, 0, buffer.Length);
                    if (n <= 0) return;
                    string request = Encoding.ASCII.GetString(buffer, 0, n);
                    int end = request.IndexOf("\r\n");
                    if (end < 0) return;
                    string[] bits = request.Substring(0, end).Split(' ');
                    if (bits.Length < 2) return;
                    string target = bits[1];
                    int qi = target.IndexOf('?');
                    string path = qi >= 0 ? target.Substring(0, qi) : target;
                    Dictionary<string, string> q = ParseQuery(qi >= 0 ? target.Substring(qi + 1) : "");
                    if (path == "/poll") Reply(stream, Poll(q));
                    else if (path == "/ack") Reply(stream, Ack(q));
                    else if (path == "/ping") Reply(stream, "{\"ok\":true,\"name\":\"KeyFlow\"}");
                    else if (path == "/status") Reply(stream, Status());
                    else if (path == "/tabs") Reply(stream, TabsJson());
                    else if (path == "/extension/update.xml") ReplyBytes(stream, UpdateManifest(), "application/xml; charset=utf-8");
                    else if (path == "/extension/keyflow.crx") ReplyCrx(stream);
                    else Reply(stream, "{\"ok\":false}");
                }
            }
            catch { }
        }

        static string Poll(Dictionary<string, string> q)
        {
            string title = q.ContainsKey("title") ? q["title"] : "";
            bool playing = q.ContainsKey("playing") && q["playing"] == "1";
            bool hasMedia = q.ContainsKey("media") && q["media"] == "1";
            string tab = q.ContainsKey("tab") ? q["tab"] : "";
            string url = q.ContainsKey("url") ? q["url"] : "";
            lock (stateLock)
            {
                lastPollUtc = DateTime.UtcNow;
                if (hasMedia)
                {
                    extensionTitle = title;
                    extensionPlaying = playing;
                    lastStateUtc = lastPollUtc;
                    if (tab.Length > 0)
                    {
                        TabSnapshot snap;
                        if (!recentTabs.TryGetValue(tab, out snap)) { snap = new TabSnapshot(); recentTabs[tab] = snap; }
                        snap.Title = title; snap.Playing = playing; snap.LastSeen = lastPollUtc;
                        if (url.Length > 0) snap.Url = url;
                        if (recentTabs.Count > 40) PruneTabs();
                    }
                }
                bool targetMatch = pendingTab.Length > 0 ? (tab.Length > 0 && tab == pendingTab) : TitleMatches(title, pendingTitle);
                if (pendingAction.Length > 0 && DateTime.UtcNow <= pendingUntil && hasMedia && targetMatch)
                {
                    string action = pendingAction;
                    int id = pendingId;
                    pendingAction = "";
                    pendingDeliveredTab = tab; pendingDeliveredTitle = title;
                    return "{\"action\":\"" + action + "\",\"id\":" + id + "}";
                }
            }
            return "{\"action\":null}";
        }

        static string JsonText(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        static string Status()
        {
            lock (stateLock)
            {
                long age = lastPollUtc == DateTime.MinValue ? -1 : (long)(DateTime.UtcNow - lastPollUtc).TotalMilliseconds;
                return "{\"ok\":true,\"extensionAlive\":" + (age >= 0 && age < 4000 ? "true" : "false")
                    + ",\"lastPollAgeMs\":" + age
                    + ",\"recentTitle\":\"" + JsonText(extensionTitle) + "\""
                    + ",\"recentPlaying\":" + (extensionPlaying ? "true" : "false")
                    + ",\"extensionId\":\"" + ExtensionId + "\""
                    + ",\"extensionVersion\":\"" + JsonText(ExtensionVersion()) + "\"}";
            }
        }

        static void PruneTabs()
        {
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-45);
            List<string> stale = new List<string>();
            foreach (KeyValuePair<string, TabSnapshot> kv in recentTabs) if (kv.Value.LastSeen < cutoff) stale.Add(kv.Key);
            foreach (string k in stale) recentTabs.Remove(k);
        }

        static string TabsJson()
        {
            lock (stateLock)
            {
                PruneTabs();
                StringBuilder sb = new StringBuilder("{\"ok\":true,\"tabs\":[");
                bool first = true;
                foreach (KeyValuePair<string, TabSnapshot> kv in recentTabs)
                {
                    if (!first) sb.Append(",");
                    first = false;
                    sb.Append("{\"token\":\"" + JsonText(kv.Key) + "\",\"title\":\"" + JsonText(kv.Value.Title) + "\",\"url\":\"" + JsonText(kv.Value.Url) + "\",\"playing\":" + (kv.Value.Playing ? "true" : "false") + "}");
                }
                sb.Append("]}");
                return sb.ToString();
            }
        }

        public static string FindTabByTitle(string expectedTitle)
        {
            if (string.IsNullOrWhiteSpace(expectedTitle)) return "";
            lock (stateLock)
            {
                PruneTabs();
                DateTime fresh = DateTime.UtcNow.AddSeconds(-12);
                string any = "";
                foreach (KeyValuePair<string, TabSnapshot> kv in recentTabs)
                {
                    if (kv.Value.LastSeen < fresh) continue;
                    if (!TitleMatches(kv.Value.Title, expectedTitle)) continue;
                    if (kv.Value.Playing) return kv.Key;
                    if (any.Length == 0) any = kv.Key;
                }
                return any;
            }
        }

        public static bool TryGetTabState(string token, out string title, out bool playing)
        {
            title = ""; playing = false;
            if (string.IsNullOrEmpty(token)) return false;
            lock (stateLock)
            {
                PruneTabs();
                TabSnapshot snap;
                if (!recentTabs.TryGetValue(token, out snap) || snap.LastSeen < DateTime.UtcNow.AddSeconds(-12)) return false;
                title = snap.Title; playing = snap.Playing;
                return true;
            }
        }

        static string BaseDir
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("KEYFLOW_DATA_DIR");
                return string.IsNullOrEmpty(over) ? AppDomain.CurrentDomain.BaseDirectory : over;
            }
        }

        static string ExtensionVersion()
        {
            try
            {
                string manifest = Path.Combine(Path.Combine(BaseDir, "browser-extension"), "manifest.json");
                if (File.Exists(manifest))
                {
                    Match m = Regex.Match(File.ReadAllText(manifest), "\"version\"\\s*:\\s*\"([^\"]+)\"");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }
            return "2.3.0";
        }

        static byte[] UpdateManifest()
        {
            string xml = "<?xml version='1.0' encoding='UTF-8'?>\r\n"
                + "<gupdate xmlns='http://www.google.com/update2/response' protocol='2.0'>\r\n"
                + "  <app appid='" + ExtensionId + "'>\r\n"
                + "    <updatecheck codebase='http://127.0.0.1:" + Port + "/extension/keyflow.crx' version='" + ExtensionVersion() + "' />\r\n"
                + "  </app>\r\n"
                + "</gupdate>\r\n";
            return Encoding.UTF8.GetBytes(xml);
        }

        static void ReplyCrx(NetworkStream stream)
        {
            try
            {
                string crx = Path.Combine(BaseDir, "browser-extension.crx");
                if (File.Exists(crx)) { ReplyBytes(stream, File.ReadAllBytes(crx), "application/x-chrome-extension"); return; }
            }
            catch { }
            ReplyBytes(stream, Encoding.UTF8.GetBytes("extension package missing"), "text/plain; charset=utf-8", "404 Not Found");
        }

        static string Ack(Dictionary<string, string> q)
        {
            int id;
            if (!q.ContainsKey("id") || !int.TryParse(q["id"], out id) || id != pendingId) return "{\"ok\":false,\"reason\":\"stale-id\"}";
            ackOk = q.ContainsKey("ok") && q["ok"] == "1";
            ackDetail = q.ContainsKey("detail") ? q["detail"] : "";
            ackEvent.Set();
            return "{\"ok\":true}";
        }

        static void Reply(NetworkStream stream, string json)
        {
            ReplyBytes(stream, Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8");
        }

        static void ReplyBytes(NetworkStream stream, byte[] body, string contentType, string status = "200 OK")
        {
            string head = "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType + "\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(head);
            stream.Write(hb, 0, hb.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        public static bool WasRecentlySeen { get { return (DateTime.UtcNow - lastStateUtc).TotalSeconds < 2.0; } }
        public static bool RecentPlaying { get { return WasRecentlySeen && extensionPlaying; } }
        public static string RecentTitle { get { return WasRecentlySeen ? extensionTitle : ""; } }
        public static string LastDeliveredTab { get { lock (stateLock) return pendingDeliveredTab; } }

        public static bool DispatchTab(string action, string tabToken, int timeoutMs)
        {
            return DispatchCore(action, "", tabToken ?? "", timeoutMs);
        }

        public static bool Dispatch(string action, string expectedTitle, int timeoutMs)
        {
            return DispatchCore(action, expectedTitle ?? "", "", timeoutMs);
        }

        static bool DispatchCore(string action, string expectedTitle, string tabToken, int timeoutMs)
        {
            if (!ExtensionAlive) return false;
            int id = Interlocked.Increment(ref seq);
            lock (stateLock)
            {
                pendingId = id; pendingAction = action; pendingTitle = expectedTitle ?? ""; pendingTab = tabToken ?? ""; pendingDeliveredTab = ""; pendingDeliveredTitle = "";
                pendingUntil = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                ackOk = false; ackDetail = ""; ackEvent.Reset();
            }
            bool signaled = ackEvent.WaitOne(timeoutMs);
            bool ok = signaled && ackOk;
            AppCore.Log("WEB_EXTENSION_ACTION " + action + " ok=" + ok + " signaled=" + signaled + " detail=" + ackDetail);
            lock (stateLock) { if (pendingId == id) pendingAction = ""; }
            return ok;
        }
    }
}
