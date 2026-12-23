using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace KeyFlow
{
    sealed class MediaSessionInfo
    {
        public string App = "", Status = "", Title = "";
        public bool NextEnabled, PrevEnabled;
        public bool Playing { get { return string.Equals(Status, "Playing", StringComparison.OrdinalIgnoreCase); } }
    }

    sealed class TargetSpec
    {
        public string Kind = "", Name = "", Value = "", Provider = "", Label = "", Icon = "";
        public string PageTitle = "";
    }

    static class MediaBridge
    {
        public static volatile string LastKnownTitle = "";
        static readonly object gate = new object();
        static readonly Regex sessionRx = new Regex(@"^app=(.*?) status=(.*?) next=(True|False) prev=(True|False) title=(.*)$", RegexOptions.Compiled);
        static readonly Regex urlRx = new Regex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly string[] browsers = { "MSEdge", "msedge", "chrome", "firefox", "brave", "opera", "vivaldi" };
        static readonly string browserProvider = string.Join("|", browsers);

        static string ScriptPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "media_bridge.ps1"); }
        }

        static string RunBridge(string arguments, int timeoutMs)
        {
            lock (gate)
            {
                if (!File.Exists(ScriptPath)) return "ERROR media_bridge.ps1 missing";
                ProcessStartInfo psi = new ProcessStartInfo();
                string winps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                psi.FileName = File.Exists(winps) ? winps : "powershell.exe";
                psi.Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + ScriptPath + "\" " + arguments;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                try
                {
                    using (Process p = Process.Start(psi))
                    {
                        StringBuilder output = new StringBuilder();
                        Thread reader = new Thread(delegate()
                        {
                            try { output.Append(p.StandardOutput.ReadToEnd()); } catch { }
                        });
                        reader.IsBackground = true;
                        reader.Start();
                        p.ErrorDataReceived += delegate { };
                        if (!p.WaitForExit(timeoutMs))
                        {
                            try { p.Kill(); } catch { }
                            return "ERROR timeout";
                        }
                        reader.Join(1000);
                        return output.ToString();
                    }
                }
                catch (Exception ex) { return "ERROR " + ex.Message; }
            }
        }

        public static List<MediaSessionInfo> ListSessions(string provider)
        {
            List<MediaSessionInfo> list = new List<MediaSessionInfo>();
            string raw = RunBridge("-Action list" + (string.IsNullOrEmpty(provider) ? "" : " -Match \"" + provider.Replace("\"", "") + "\""), 5000);
            foreach (string line0 in raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = line0.Trim();
                Match m = sessionRx.Match(line);
                if (!m.Success) continue;
                MediaSessionInfo s = new MediaSessionInfo();
                s.App = m.Groups[1].Value.Trim();
                s.Status = m.Groups[2].Value.Trim();
                s.NextEnabled = m.Groups[3].Value == "True";
                s.PrevEnabled = m.Groups[4].Value == "True";
                s.Title = m.Groups[5].Value.Trim();
                list.Add(s);
            }
            return list;
        }

        public static MediaSessionInfo FindTarget(IEnumerable<MediaSessionInfo> sessions, string provider)
        {
            if (string.IsNullOrEmpty(provider)) return null;
            Regex rx;
            try { rx = new Regex(provider, RegexOptions.IgnoreCase); } catch { return null; }
            MediaSessionInfo paused = null;
            foreach (MediaSessionInfo s in sessions)
            {
                if (!rx.IsMatch(s.App)) continue;
                if (s.Playing) return s;
                if (paused == null) paused = s;
            }
            return paused;
        }

        public static bool SendAction(bool next, string provider, out string detail)
        {
            detail = "";
            if (string.IsNullOrEmpty(provider)) { detail = "no-output-target"; return false; }
            string action = next ? "next" : "prev";
            bool targeted = IsBrowserProvider(provider) && !string.IsNullOrEmpty(AppCore.Config.TargetPageTitle);
            string bridgeFailure = "";
            if (targeted)
            {
                bool sent = WebBridge.ExtensionAlive && (!string.IsNullOrEmpty(AppCore.Config.TargetTabToken)
                    ? WebBridge.DispatchTab(action, AppCore.Config.TargetTabToken, 12000)
                    : WebBridge.Dispatch(action, AppCore.Config.TargetPageTitle, 12000));
                if (sent)
                {
                    if (string.IsNullOrEmpty(AppCore.Config.TargetTabToken) && !string.IsNullOrEmpty(WebBridge.LastDeliveredTab))
                    { AppCore.Config.TargetTabToken = WebBridge.LastDeliveredTab; AppCore.Config.Save(); AppCore.Log("TARGET_TAB_TOKEN bound=" + AppCore.Config.TargetTabToken); }
                    detail = "RESULT=True reason=web-extension-tab:" + action; return true;
                }
                bridgeFailure = WebBridge.ExtensionAlive ? "target-page-did-not-respond" : "browser-bridge-not-installed";
                // A dragged browser tab is controlled ONLY by the KeyFlow web bridge.  The Windows
                // SMTC session for a browser is shared by every tab and its next/previous handlers
                // cannot implement this app's rules (no playlist: next = first recommendation,
                // previous = browser history back).  Falling through to SMTC after a bridge failure
                // was the reason pressing prev/next sometimes moved to the wrong track or page.
                detail = "RESULT=False reason=web-bridge:" + bridgeFailure;
                return false;
            }
            // A dragged browser tab is always a specific page.  Never let an old
            // TargetNativeCapable=true flag turn the fallback into "control whichever
            // Edge tab happens to own the single MSEdge SMTC session right now".
            // Windows aggregates browser tabs under one App ID; the background course
            // video can own that session while the bound Bilibili tab is still playing.
            string expectedArg = targeted ? " -ExpectedTitle \"" + EscapePs(AppCore.Config.TargetPageTitle) + "\"" : "";
            string raw = RunBridge("-Action " + action + " -Match \"" + provider.Replace("\"", "") + "\"" + expectedArg, 8000);
            string knownTitle = LastKnownTitle;
            foreach (string line in raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int ti = line.IndexOf(" title=", StringComparison.OrdinalIgnoreCase);
                if (line.StartsWith("BEFORE ", StringComparison.OrdinalIgnoreCase) && ti >= 0) knownTitle = line.Substring(ti + 7).Trim();
            }
            if (string.IsNullOrEmpty(knownTitle) && WebBridge.WasRecentlySeen) knownTitle = WebBridge.RecentTitle;
            bool ok = raw.IndexOf("RESULT=True", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string line in raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("RESULT=", StringComparison.OrdinalIgnoreCase)) { detail = line.Trim(); break; }
                if (line.StartsWith("ERROR ", StringComparison.OrdinalIgnoreCase)) { detail = line.Trim(); break; }
            }
            if (detail.Length == 0) detail = ok ? "sent" : "no-media-session";
            if (targeted)
            {
                if (ok && TitlesLikelySame(AppCore.Config.TargetPageTitle, knownTitle))
                {
                    // Keep this only as a diagnostic hint that the last native probe matched.
                    // It is deliberately never trusted as a permanent bypass of the title guard:
                    // SMTC can switch to another tab or another video on the same tab at any time.
                    if (!AppCore.Config.TargetNativeCapable) { AppCore.Config.TargetNativeCapable = true; AppCore.Config.Save(); AppCore.Log("TARGET_NATIVE_MATCH title=" + knownTitle); }
                    detail += " reason=native-title-match:" + action; return true;
                }
                if (ok) { detail = "RESULT=False reason=unbound-media-session title=" + knownTitle; return false; }
                detail = "RESULT=False reason=web-bridge:" + bridgeFailure + ";native:" + detail.Replace("RESULT=False ", "");
                return false;
            }
            if (!ok && IsBrowserProvider(provider))
            {
                // The site exposes a media session (title/state) but did not register next/previous handlers.
                // Ask the content script in the audible tab to click the page's own media navigation controls.
                if (WebBridge.Dispatch(action, knownTitle, 12000))
                {
                    detail = "RESULT=True reason=web-extension-dom-controls";
                    return true;
                }
                if (WebBridge.ExtensionAlive) detail += " reason=web-controls-not-found-or-extension-not-connected";
            }
            return ok;
        }

        public static bool TitlesLikelySame(string pageTitle, string mediaTitle)
        {
            if (string.IsNullOrWhiteSpace(pageTitle) || string.IsNullOrWhiteSpace(mediaTitle)) return false;
            Func<string, string> norm = delegate(string s)
            {
                s = s.ToLowerInvariant().Replace("哔哩哔哩", "").Replace("bilibili", "").Replace("b站", "");
                StringBuilder sb = new StringBuilder();
                foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
                return sb.ToString();
            };
            string a = norm(pageTitle), b = norm(mediaTitle);
            if (a.Length < 4 || b.Length < 4) return false;
            return a == b || a.Contains(b) || b.Contains(a);
        }

        static string EscapePs(string s)
        {
            return (s ?? "").Replace("`", "``").Replace("\"", "`\"").Replace("$", "`$");
        }

        static bool IsBrowserProvider(string provider)
        {
            if (string.IsNullOrEmpty(provider)) return false;
            string p = provider.ToLowerInvariant();
            return p.Contains("msedge") || p.Contains("chrome") || p.Contains("firefox") || p.Contains("brave") || p.Contains("opera") || p.Contains("vivaldi");
        }

        public static bool SendToggle(string provider, out string detail)
        {
            detail = "";
            if (string.IsNullOrEmpty(provider)) { detail = "no-output-target"; return false; }
            bool targeted = IsBrowserProvider(provider) && !string.IsNullOrEmpty(AppCore.Config.TargetPageTitle);
            string bridgeFailure = "";
            if (targeted)
            {
                bool sent = WebBridge.ExtensionAlive && (!string.IsNullOrEmpty(AppCore.Config.TargetTabToken)
                    ? WebBridge.DispatchTab("toggle", AppCore.Config.TargetTabToken, 12000)
                    : WebBridge.Dispatch("toggle", AppCore.Config.TargetPageTitle, 12000));
                if (sent)
                {
                    if (string.IsNullOrEmpty(AppCore.Config.TargetTabToken) && !string.IsNullOrEmpty(WebBridge.LastDeliveredTab))
                    { AppCore.Config.TargetTabToken = WebBridge.LastDeliveredTab; AppCore.Config.Save(); AppCore.Log("TARGET_TAB_TOKEN bound=" + AppCore.Config.TargetTabToken); }
                    detail = "RESULT=True reason=web-extension-tab:toggle"; return true;
                }
                bridgeFailure = WebBridge.ExtensionAlive ? "target-page-did-not-respond" : "browser-bridge-not-installed";
                detail = "RESULT=False reason=web-bridge:" + bridgeFailure;
                return false;
            }
            string expectedArg = targeted ? " -ExpectedTitle \"" + EscapePs(AppCore.Config.TargetPageTitle) + "\"" : "";
            string raw = RunBridge("-Action toggle -Match \"" + provider.Replace("\"", "") + "\"" + expectedArg, 8000);
            string knownTitle = LastKnownTitle;
            foreach (string line in raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int ti = line.IndexOf(" title=", StringComparison.OrdinalIgnoreCase);
                if (line.StartsWith("BEFORE ", StringComparison.OrdinalIgnoreCase) && ti >= 0) knownTitle = line.Substring(ti + 7).Trim();
            }
            if (string.IsNullOrEmpty(knownTitle) && WebBridge.WasRecentlySeen) knownTitle = WebBridge.RecentTitle;
            bool ok = raw.IndexOf("RESULT=True", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string line in raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("RESULT=", StringComparison.OrdinalIgnoreCase)) { detail = line.Trim(); break; }
                if (line.StartsWith("ERROR ", StringComparison.OrdinalIgnoreCase)) { detail = line.Trim(); break; }
            }
            if (detail.Length == 0) detail = ok ? "sent" : "no-media-session";
            if (targeted)
            {
                if (ok && TitlesLikelySame(AppCore.Config.TargetPageTitle, knownTitle))
                {
                    if (!AppCore.Config.TargetNativeCapable) { AppCore.Config.TargetNativeCapable = true; AppCore.Config.Save(); AppCore.Log("TARGET_NATIVE_MATCH title=" + knownTitle); }
                    detail += " reason=native-title-match:toggle"; return true;
                }
                if (ok) { detail = "RESULT=False reason=unbound-media-session title=" + knownTitle; return false; }
                detail = "RESULT=False reason=web-bridge:" + bridgeFailure + ";native:" + detail.Replace("RESULT=False ", "");
                return false;
            }
            if (!ok && IsBrowserProvider(provider))
            {
                if (WebBridge.Dispatch("toggle", knownTitle, 12000))
                {
                    detail = "RESULT=True reason=web-extension-dom-controls";
                    return true;
                }
            }
            return ok;
        }

        static string CleanUrl(string url)
        {
            if (url == null) return "";
            return url.Trim().TrimEnd('.', ',', ';', ')', ']', '}', '>');
        }

        static string SafeFileVersionInfo(string path, string fallback)
        {
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
                if (!string.IsNullOrWhiteSpace(v.FileDescription)) return v.FileDescription.Trim();
            }
            catch { }
            return fallback;
        }

        static string KnownProvider(string stemLower, out string friendly, out string label)
        {
            friendly = null; label = null;
            if (stemLower.Contains("cloudmusic") || stemLower.Contains("netease"))
            { friendly = "网易云音乐"; label = "桌面音乐"; return "cloudmusic|netease|网易云"; }
            if (stemLower.Contains("qqmusic"))
            { friendly = "QQ音乐"; label = "桌面音乐"; return "qqmusic"; }
            if (stemLower.Contains("kugou")) { friendly = "酷狗音乐"; label = "桌面音乐"; return "kugou"; }
            if (stemLower.Contains("kwmusic") || stemLower.Contains("kuwo")) { friendly = "酷我音乐"; label = "桌面音乐"; return "kwmusic|kuwo"; }
            if (stemLower.Contains("spotify")) { friendly = "Spotify"; label = "桌面音乐"; return "spotify"; }
            if (stemLower.Contains("foobar")) { friendly = "foobar2000"; label = "桌面音乐"; return "foobar"; }
            if (stemLower == "msedge") { friendly = "Microsoft Edge"; label = "浏览器"; return "MSEdge|msedge"; }
            if (stemLower == "chrome" || stemLower.Contains("chromium")) { friendly = "Google Chrome"; label = "浏览器"; return "chrome|chromium"; }
            if (stemLower == "firefox") { friendly = "Mozilla Firefox"; label = "浏览器"; return "firefox"; }
            return null;
        }

        static string ResolveShortcut(string lnk, out string args)
        {
            args = "";
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                string target = Convert.ToString(sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null));
                args = Convert.ToString(sc.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, sc, null));
                Marshal.FinalReleaseComObject(sc);
                Marshal.FinalReleaseComObject(shell);
                return target ?? "";
            }
            catch { return ""; }
        }

        static string ProviderFromExe(string exe)
        {
            string stem = Path.GetFileNameWithoutExtension(exe ?? "").ToLowerInvariant();
            string friendly, label;
            string known = KnownProvider(stem, out friendly, out label);
            if (!string.IsNullOrEmpty(known)) return known;
            if (string.IsNullOrEmpty(stem)) return "";
            return Regex.Escape(stem) + "|" + Regex.Escape(SafeFileVersionInfo(exe, stem));
        }

        static TargetSpec FromUrl(string url, string title)
        {
            string clean = CleanUrl(url);
            Uri uri;
            if (!Uri.TryCreate(clean, UriKind.Absolute, out uri)) return null;
            if (uri.Scheme != "http" && uri.Scheme != "https") return null;
            string host = uri.Host.ToLowerInvariant();
            string name = host.StartsWith("www.") ? host.Substring(4) : host;
            if (name.Contains("bilibili.com")) name = "哔哩哔哩 · B站";
            else if (name.Contains("music.163.com")) name = "网易云音乐 · 网页";
            else if (name.Contains("y.qq.com")) name = "QQ音乐 · 网页";
            else if (name.Contains("youtube.com")) name = "YouTube";
            TargetSpec t = new TargetSpec();
            t.Kind = "web"; t.Value = clean; t.Name = name; t.Label = "网页音频"; t.Provider = browserProvider; t.Icon = "web";
            return t;
        }

        static TargetSpec FromExecutable(string exe, string shortcutName)
        {
            if (string.IsNullOrEmpty(exe)) return null;
            string stem = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
            string friendly, label;
            string provider = KnownProvider(stem, out friendly, out label);
            if (provider == null)
            {
                friendly = SafeFileVersionInfo(exe, string.IsNullOrWhiteSpace(shortcutName) ? Path.GetFileNameWithoutExtension(exe) : shortcutName);
                label = "桌面应用";
                provider = Regex.Escape(stem);
                string product = SafeFileVersionInfo(exe, "");
                if (!string.IsNullOrWhiteSpace(product) && !string.Equals(product, friendly, StringComparison.OrdinalIgnoreCase))
                    provider += "|" + Regex.Escape(product);
            }
            if (!string.IsNullOrWhiteSpace(shortcutName) && !shortcutName.AllAscii()) friendly = shortcutName;
            TargetSpec t = new TargetSpec();
            t.Kind = "app"; t.Value = exe; t.Name = friendly; t.Label = label; t.Provider = provider; t.Icon = exe;
            return t;
        }

        public static TargetSpec ResolveDrop(IDataObject data, out string error)
        {
            error = "";
            if (data == null) { error = "没有可读取的拖入内容"; return null; }
            try
            {
                string[] files = null;
                if (data.GetDataPresent(DataFormats.FileDrop))
                    files = data.GetData(DataFormats.FileDrop, false) as string[];
                if ((files == null || files.Length == 0) && data.GetDataPresent("FileNameW", false))
                {
                    string one = data.GetData("FileNameW", false) as string;
                    if (!string.IsNullOrEmpty(one)) files = new string[] { one };
                }
                if (files != null && files.Length > 0)
                {
                    if (true)
                    {
                        string path = files[0];
                        string ext = Path.GetExtension(path).ToLowerInvariant();
                        if (ext == ".lnk")
                        {
                            string ignored;
                            string target = ResolveShortcut(path, out ignored);
                            if (string.IsNullOrEmpty(target))
                            {
                                error = "这个快捷方式读不到目标程序";
                                return null;
                            }
                            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                                return FromUrl(target, Path.GetFileNameWithoutExtension(path));
                            string targetExt = Path.GetExtension(target).ToLowerInvariant();
                            if (targetExt == ".exe")
                            {
                                TargetSpec t = FromExecutable(target, Path.GetFileNameWithoutExtension(path));
                                if (t != null) return t;
                            }
                            error = "快捷方式指向的不是可识别的程序或网页";
                            return null;
                        }
                        if (ext == ".url" || ext == ".webloc")
                        {
                            foreach (string line in File.ReadAllLines(path))
                            {
                                string s = line.Trim();
                                if (s.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                                {
                                    TargetSpec t = FromUrl(s.Substring(4), Path.GetFileNameWithoutExtension(path));
                                    if (t != null) return t;
                                }
                            }
                        }
                        if (ext == ".exe" || ext == ".com" || ext == ".bat") return FromExecutable(path, Path.GetFileNameWithoutExtension(path));
                        string text = path;
                        TargetSpec urlTarget = ExtractUrl(text);
                        if (urlTarget != null) return urlTarget;
                        error = "请拖入网页链接、浏览器标签页，或软件快捷方式（.lnk / .exe）";
                        return null;
                    }
                }
                // Browsers expose links/tabs under different formats: address-bar drag is usually
                // UnicodeText; page links may be HTML or text/uri-list; Firefox uses text/x-moz-url;
                // Chromium may wrap the same text inside a stream/custom MIME payload. Any text-bearing
                // format that contains a real http(s) URL is acceptable. Binary-only formats are ignored.
                List<string> preferred = new List<string>();
                preferred.Add(DataFormats.UnicodeText); preferred.Add(DataFormats.Text); preferred.Add(DataFormats.Html);
                preferred.Add("text/uri-list"); preferred.Add("text/x-moz-url"); preferred.Add("UniformResourceLocatorW");
                preferred.Add("UniformResourceLocator");
                foreach (string f in data.GetFormats(false)) if (!preferred.Contains(f)) preferred.Add(f);
                foreach (string fmt in preferred)
                {
                    if (!data.GetDataPresent(fmt, false)) continue;
                    object raw = null;
                    try { raw = data.GetData(fmt, false); } catch { continue; }
                    string text = ObjectToText(raw);
                    if (string.IsNullOrEmpty(text)) continue;
                    TargetSpec t = ExtractUrl(text);
                    if (t != null) return t;
                }
                error = "拖入的内容不是网址，也不是软件快捷方式";
                return null;
            }
            catch (Exception ex) { error = "读取拖入内容失败：" + ex.Message; return null; }
        }

        static TargetSpec ExtractUrl(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match m = urlRx.Match(text);
            if (m.Success) return FromUrl(m.Value, "");
            return null;
        }

        public static TargetSpec FromBrowserProcess(string processName, string pageTitle = "")
        {
            if (string.IsNullOrEmpty(processName)) return null;
            string p = processName.ToLowerInvariant();
            TargetSpec t = new TargetSpec();
            t.Kind = "web";
            t.Icon = "web";
            t.Label = "浏览器页面";
            t.PageTitle = pageTitle ?? "";
            bool hasTitle = !string.IsNullOrWhiteSpace(pageTitle);
            if (p == "msedge")
            {
                t.Name = hasTitle ? pageTitle : "Microsoft Edge · 当前页面";
                t.Value = "browser://msedge";
                t.Provider = "MSEdge|msedge";
                return t;
            }
            if (p == "chrome")
            {
                t.Name = hasTitle ? pageTitle : "Google Chrome · 当前页面";
                t.Value = "browser://chrome";
                t.Provider = "chrome|chromium";
                return t;
            }
            if (p == "firefox")
            {
                t.Name = hasTitle ? pageTitle : "Mozilla Firefox · 当前页面";
                t.Value = "browser://firefox";
                t.Provider = "firefox";
                return t;
            }
            if (p == "brave" || p == "opera" || p == "vivaldi")
            {
                t.Name = hasTitle ? pageTitle : char.ToUpperInvariant(p[0]) + p.Substring(1) + " · 当前页面";
                t.Value = "browser://" + p;
                t.Provider = p;
                return t;
            }
            return null;
        }

        static string ObjectToText(object obj)
        {
            if (obj == null) return "";
            string s = obj as string;
            if (s != null) return s;
            string[] arr = obj as string[];
            if (arr != null) return string.Join("\n", arr);
            Stream stream = obj as Stream;
            if (stream != null)
            {
                try
                {
                    long pos = stream.CanSeek ? stream.Position : 0;
                    int max = 2 * 1024 * 1024;
                    byte[] buf = new byte[Math.Min(max, stream.Length - pos > 0 ? (int)(stream.Length - pos) : 0)];
                    int total = 0, read;
                    while (total < buf.Length && (read = stream.Read(buf, total, buf.Length - total)) > 0) total += read;
                    if (stream.CanSeek) stream.Position = pos;
                    if (total == 0) return "";
                    string utf8 = Encoding.UTF8.GetString(buf, 0, total);
                    int zeros = 0; for (int i = 0; i < total; i++) if (buf[i] == 0) zeros++;
                    string uni = zeros > total / 10 ? Encoding.Unicode.GetString(buf, 0, total) : "";
                    return utf8 + "\n" + uni;
                }
                catch { return ""; }
            }
            return "";
        }

        public static string DescribeTargetForLog(AppConfig c)
        {
            return c.TargetKind + "|" + c.TargetName + "|" + c.TargetProvider + "|" + c.TargetValue;
        }
    }

    static class StringExt
    {
        public static bool AllAscii(this string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            foreach (char c in s) if (c > 127) return false;
            return true;
        }
    }
}
