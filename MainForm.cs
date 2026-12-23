using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KeyFlow
{
    sealed class MainForm : Form
    {
        const int BASE_W = 1180, BASE_H = 724;
        const int COMPACT_W = 520, COMPACT_H = 300;
        const int HOVER_NONE = 0, HOVER_PREV = 1, HOVER_NEXT = 2, HOVER_POWER = 3, HOVER_MIN = 4, HOVER_CLOSE = 5, HOVER_DROP = 6, HOVER_TOGGLE = 7;
        float _s = 1f;
        int _phase = 0;
        int _hover = HOVER_NONE;
        bool _dragging = false;
        bool _compactMode = false;
        bool _mouseWasDown = false;
        bool _dragEnterSeen = false;
        string _externalDragSource = null;
        string _externalDragTitle = "";
        Rectangle _expandedBounds = Rectangle.Empty;
        string _lastAction = "待机中";
        bool _lastActionOk = true;
        bool _busy = false;
        string _toast = "";
        bool _toastError = false;
        DateTime _toastUntil = DateTime.MinValue;
        int _justBoundKind = 0;
        string _justBoundLabel = "";
        DateTime _justBoundUntil = DateTime.MinValue;
        string _mediaState = "idle"; // idle, checking, playing, paused, missing
        string _mediaTitle = "";
        string _mediaApp = "";
        Bitmap _targetIcon = null;
        System.Windows.Forms.Timer _animTimer;
        System.Threading.Timer _pollTimer;
        int _polling = 0;
        volatile bool _closing = false;

        // Design tokens — graphite + one warm signal colour. Keep accents restrained.
        static readonly Color CText = Color.FromArgb(245, 238, 226);
        static readonly Color CMuted = Color.FromArgb(164, 155, 143);
        static readonly Color CDim = Color.FromArgb(111, 103, 94);
        static readonly Color CCoral = Color.FromArgb(242, 182, 109);
        static readonly Color CCyan = Color.FromArgb(143, 186, 171);
        static readonly Color CPurple = Color.FromArgb(186, 168, 149);
        static readonly Color CGreen = Color.FromArgb(132, 202, 165);
        static readonly Color CAmber = Color.FromArgb(242, 182, 109);
        static readonly Color CRed = Color.FromArgb(226, 116, 122);
        static readonly Color CInk = Color.FromArgb(23, 32, 43);

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        public MainForm()
        {
            Text = "KeyFlow · 切歌中枢";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(12, 16, 22);
            DoubleBuffered = true;
            AllowDrop = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
            LoadTargetIcon();
            _lastAction = AppCore.Config.Enabled ? "待机中 · 等待按键" : "已关闭 · 不接管按键";
            _lastActionOk = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (Graphics g = CreateGraphics()) _s = g.DpiX / 96f;
            if (_s < 1f) _s = 1f;
            ClientSize = new Size((int)Math.Round(BASE_W * _s), (int)Math.Round(BASE_H * _s));
            using (GraphicsPath p = RoundRect(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 26 * _s))
                Region = new Region(p);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            CenterToScreen();
            _animTimer = new System.Windows.Forms.Timer();
            _animTimer.Interval = 60;
            _animTimer.Tick += delegate
            {
                _phase++;
                AppCore.ReleaseWatchdog();
                TrackExternalWindowDrag();
                if (_toast.Length > 0 && DateTime.UtcNow > _toastUntil) _toast = "";
                if (_justBoundKind != 0 && DateTime.UtcNow > _justBoundUntil) { _justBoundKind = 0; _justBoundLabel = ""; }
                Invalidate();
            };
            _animTimer.Start();
            _pollTimer = new System.Threading.Timer(PollOnce, null, 250, 1900);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closing = true;
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            _closing = true;
            if (_animTimer != null) { _animTimer.Stop(); _animTimer.Dispose(); }
            if (_pollTimer != null) _pollTimer.Dispose();
            if (_targetIcon != null) { _targetIcon.Dispose(); _targetIcon = null; }
            base.Dispose(disposing);
        }

        float S(float v) { return v * _s; }
        RectangleF R(float x, float y, float w, float h) { return new RectangleF(S(x), S(y), S(w), S(h)); }

        void ApplyRoundedRegion()
        {
            using (GraphicsPath p = RoundRect(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 26 * _s))
                Region = new Region(p);
        }

        static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.1f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        Font F(float px, FontStyle style, string family = "Microsoft YaHei UI")
        {
            return new Font(family, px * _s, style, GraphicsUnit.Pixel);
        }

        void FillRound(Graphics g, RectangleF r, float radius, Color color)
        {
            using (GraphicsPath p = RoundRect(r, S(radius))) using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
        }

        void FillRoundGradient(Graphics g, RectangleF r, float radius, Color a, Color b, float angle)
        {
            using (GraphicsPath p = RoundRect(r, S(radius))) using (LinearGradientBrush br = new LinearGradientBrush(r, a, b, angle)) g.FillPath(br, p);
        }

        void StrokeRound(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            using (GraphicsPath p = RoundRect(r, S(radius))) using (Pen pen = new Pen(color, S(width))) g.DrawPath(pen, p);
        }

        void DrawText(Graphics g, string s, Font f, Color c, float x, float y, float w, float h, StringAlignment hAlign = StringAlignment.Near, StringAlignment vAlign = StringAlignment.Center)
        {
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = hAlign; sf.LineAlignment = vAlign;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, new RectangleF(S(x), S(y), S(w), S(h)), sf);
            }
        }

        // Draw into a rectangle that is already expressed in device pixels.
        void DrawTextPx(Graphics g, string s, Font f, Color c, float x, float y, float w, float h, StringAlignment hAlign = StringAlignment.Near, StringAlignment vAlign = StringAlignment.Center)
        {
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = hAlign; sf.LineAlignment = vAlign;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, new RectangleF(x, y, w, h), sf);
            }
        }

        string TrimToWidth(Graphics g, string s, Font f, float maxWidth)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (g.MeasureString(s, f).Width <= S(maxWidth)) return s;
            string t = s;
            while (t.Length > 1 && g.MeasureString(t + "…", f).Width > S(maxWidth)) t = t.Substring(0, t.Length - 1);
            return t + "…";
        }

        void DrawWrappedTrim(Graphics g, string s, Font f, Color color, float x, float y, float w, float h, int lines)
        {
            using (SolidBrush b = new SolidBrush(color))
            {
                List<string> rows = new List<string>();
                string cur = "";
                foreach (char ch in s)
                {
                    string test = cur + ch;
                    if (cur.Length > 0 && g.MeasureString(test, f).Width > S(w))
                    {
                        rows.Add(cur); cur = ch.ToString();
                        if (rows.Count == lines) break;
                    }
                    else cur = test;
                }
                if (rows.Count < lines && cur.Length > 0) rows.Add(cur);
                int pos = 0; foreach (string r in rows) pos += r.Length;
                if (pos < s.Length && rows.Count > 0)
                {
                    string last = rows[rows.Count - 1];
                    while (last.Length > 1 && g.MeasureString(last + "…", f).Width > S(w)) last = last.Substring(0, last.Length - 1);
                    rows[rows.Count - 1] = last + "…";
                }
                float lineH = S(25);
                for (int i = 0; i < rows.Count && i < lines; i++) g.DrawString(rows[i], f, b, S(x), S(y) + i * lineH);
            }
        }

        static string CleanMediaTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < title.Length; i++)
            {
                char c = title[i];
                if (char.IsHighSurrogate(c)) { if (i + 1 < title.Length && char.IsLowSurrogate(title[i + 1])) i++; continue; }
                if (char.IsLowSurrogate(c) || c == '\uFE0F' || c == '\u200D' || c == '\u200B') continue;
                if (c >= '\u2600' && c <= '\u27BF') continue;
                if (char.IsControl(c) && c != ' ') continue;
                sb.Append(c);
            }
            string s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            return s.Length == 0 ? title.Trim() : s;
        }

        static string AppDisplayName(string app)
        {
            string l = (app ?? "").ToLowerInvariant();
            if (l.Contains("msedge")) return "Microsoft Edge";
            if (l.Contains("chrome") || l.Contains("chromium")) return "Google Chrome";
            if (l.Contains("firefox")) return "Mozilla Firefox";
            if (l.Contains("cloudmusic") || l.Contains("netease")) return "网易云音乐";
            if (l.Contains("qqmusic")) return "QQ音乐";
            if (l.Contains("spotify")) return "Spotify";
            return app ?? "";
        }

        void LoadTargetIcon()
        {
            if (_targetIcon != null) { _targetIcon.Dispose(); _targetIcon = null; }
            AppConfig c = AppCore.Config;
            if (c == null || c.TargetKind != "app" || string.IsNullOrEmpty(c.TargetIcon) || !File.Exists(c.TargetIcon)) return;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(c.TargetIcon)) { if (ic != null) _targetIcon = ic.ToBitmap(); }
            }
            catch { }
        }

        public void OnBindingChanged() { _hover = HOVER_NONE; Invalidate(); }
        public void OnBindingSuccess(int target, string label)
        {
            _justBoundKind = target;
            _justBoundLabel = label ?? "";
            _justBoundUntil = DateTime.UtcNow.AddMilliseconds(2100);
            Invalidate();
        }
        public void OnCoreChanged()
        {
            if (!_busy) { _lastAction = AppCore.Config.Enabled ? "待机中 · 等待按键" : "已关闭 · 不接管按键"; _lastActionOk = true; }
            Invalidate();
        }
        string ActionName(int action) { return action == 1 ? "上一首" : (action == 2 ? "下一首" : "暂停 / 继续"); }
        public void OnActionStarted(int action)
        {
            _busy = true;
            _lastAction = "正在执行 · " + ActionName(action);
            _lastActionOk = true;
            Invalidate();
        }
        public void OnActionResult(int action, bool ok, string detail)
        {
            _busy = false;
            if (ok) { _lastAction = "已执行 · " + ActionName(action); _lastActionOk = true; }
            else if (string.IsNullOrEmpty(AppCore.Config.TargetKind)) { _lastAction = "还没有输出目标"; _lastActionOk = false; }
            else if (IsBrowserProvider(AppCore.Config.TargetProvider) && !string.IsNullOrEmpty(AppCore.Config.TargetPageTitle) && !WebBridge.ExtensionAlive) { _lastAction = "网页桥接未连接"; _lastActionOk = false; }
            else { _lastAction = "目标未在播放或不支持"; _lastActionOk = false; }
            if (!ok) ShowToast(_lastAction, true);
            ThreadPool.QueueUserWorkItem(delegate { PollOnce(null); });
            Invalidate();
        }
        public void ShowToast(string s, bool error)
        {
            if (InvokeRequired) { try { BeginInvoke(new Action(delegate { ShowToast(s, error); })); } catch { } return; }
            _toast = s ?? ""; _toastError = error; _toastUntil = DateTime.UtcNow.AddSeconds(3.2); Invalidate();
        }

        void ApplyTarget(TargetSpec t)
        {
            AppConfig c = AppCore.Config;
            c.TargetKind = t.Kind; c.TargetName = t.Name; c.TargetValue = t.Value; c.TargetProvider = t.Provider; c.TargetLabel = t.Label; c.TargetIcon = t.Icon; c.TargetPageTitle = t.PageTitle ?? ""; c.TargetNativeCapable = false; c.TargetTabToken = "";
            if (IsBrowserProvider(c.TargetProvider) && !string.IsNullOrEmpty(c.TargetPageTitle))
            {
                // Bind the stable tab token immediately at drop time.  If the page later navigates
                // (a recommendation, a Bilibili auto-next, a history back), its title changes but
                // the token still points at the same tab, so control never gets stuck on a stale title.
                string tok = WebBridge.FindTabByTitle(c.TargetPageTitle);
                if (!string.IsNullOrEmpty(tok)) { c.TargetTabToken = tok; AppCore.Log("TARGET_TAB_PREBOUND token=" + tok); }
            }
            c.Save();
            LoadTargetIcon();
            _mediaState = "checking"; _mediaTitle = ""; _mediaApp = "";
            AppCore.Log("TARGET_SET " + MediaBridge.DescribeTargetForLog(c));
            ShowToast("输出目标已连接：" + t.Name, false);
            ThreadPool.QueueUserWorkItem(delegate { PollOnce(null); });
            Invalidate();
        }

        void ClearTarget()
        {
            AppConfig c = AppCore.Config;
            c.TargetKind = c.TargetName = c.TargetValue = c.TargetProvider = c.TargetLabel = c.TargetIcon = c.TargetPageTitle = c.TargetTabToken = ""; c.TargetNativeCapable = false;
            c.Save();
            LoadTargetIcon();
            _mediaState = "idle"; _mediaTitle = ""; _mediaApp = "";
            AppCore.Log("TARGET_CLEARED");
            ShowToast("已移除输出目标", false);
            Invalidate();
        }

        void PollOnce(object state)
        {
            if (_closing) return;
            if (Interlocked.Exchange(ref _polling, 1) != 0) return;
            try
            {
                AppConfig c = AppCore.Config;
                string kind = c.TargetKind; string provider = c.TargetProvider;
                if (string.IsNullOrEmpty(kind)) { UpdateMedia(null, ""); return; }
                List<MediaSessionInfo> sessions = MediaBridge.ListSessions(provider);
                MediaSessionInfo hit = MediaBridge.FindTarget(sessions, provider);
                UpdateMedia(hit, provider);
            }
            catch (Exception ex) { AppCore.Log("POLL_ERROR " + ex.Message); }
            finally { Interlocked.Exchange(ref _polling, 0); }
        }

        void UpdateMedia(MediaSessionInfo hit, string provider)
        {
            if (_closing) return;
            string state, title, app;
            if (IsBrowserProvider(provider) && !string.IsNullOrEmpty(AppCore.Config.TargetPageTitle))
            {
                // This target is a specific dragged tab, not whichever audible tab Windows happens to report.
                // The persisted TargetNativeCapable flag is only a hint from an earlier
                // probe.  The MSEdge SMTC session may now belong to another tab (for
                // example a playing course video), so always compare the live title.
                if (hit != null && TitlesLikelySame(AppCore.Config.TargetPageTitle, hit.Title))
                {
                    title = hit.Title; app = hit.App; state = hit.Playing ? "playing" : "paused";
                }
                else if (!string.IsNullOrEmpty(AppCore.Config.TargetTabToken))
                {
                    string bt; bool bp;
                    if (WebBridge.TryGetTabState(AppCore.Config.TargetTabToken, out bt, out bp) && !string.IsNullOrEmpty(bt))
                    { state = bp ? "playing" : "paused"; title = bt; app = "KeyFlow Web Bridge"; }
                    else { state = "missing"; title = AppCore.Config.TargetPageTitle; app = ""; }
                }
                else if (WebBridge.WasRecentlySeen && !string.IsNullOrEmpty(WebBridge.RecentTitle) && TitlesLikelySame(AppCore.Config.TargetPageTitle, WebBridge.RecentTitle))
                { state = WebBridge.RecentPlaying ? "playing" : "paused"; title = WebBridge.RecentTitle; app = "KeyFlow Web Bridge"; }
                else
                {
                    state = WebBridge.ExtensionAlive ? "missing" : "bridge-offline";
                    title = AppCore.Config.TargetPageTitle; app = "";
                }
                MediaBridge.LastKnownTitle = title;
                try { BeginInvoke(new Action(delegate { _mediaState = state; _mediaTitle = title; _mediaApp = app; Invalidate(); })); } catch { }
                return;
            }
            if (string.IsNullOrEmpty(AppCore.Config.TargetKind)) { state = "idle"; title = ""; app = ""; }
            else if (hit == null) { state = "missing"; title = ""; app = ""; }
            else if (hit.Playing) { state = "playing"; title = hit.Title; app = hit.App; }
            else { state = "paused"; title = hit.Title; app = hit.App; }
            if (state == "playing" && !string.IsNullOrEmpty(title)) MediaBridge.LastKnownTitle = title;
            if (state != "playing" && string.IsNullOrEmpty(title) && WebBridge.WasRecentlySeen && IsBrowserProvider(AppCore.Config.TargetProvider))
            {
                state = WebBridge.RecentPlaying ? "playing" : "paused"; title = WebBridge.RecentTitle; app = "KeyFlow Web Bridge";
            }
            if (state == "playing" && !string.IsNullOrEmpty(title)) MediaBridge.LastKnownTitle = title;
            try { BeginInvoke(new Action(delegate { _mediaState = state; _mediaTitle = title; _mediaApp = app; Invalidate(); })); } catch { }
        }

        static bool TitlesLikelySame(string a, string b) { return MediaBridge.TitlesLikelySame(a, b); }

        static bool IsBrowserProvider(string provider)
        {
            if (string.IsNullOrEmpty(provider)) return false;
            string p = provider.ToLowerInvariant();
            return p.Contains("msedge") || p.Contains("chrome") || p.Contains("firefox") || p.Contains("brave") || p.Contains("opera") || p.Contains("vivaldi");
        }

        // ---------------- input / drag ----------------
        RectangleF PrevRect { get { return R(56, 224, 292, 104); } }
        RectangleF NextRect { get { return R(56, 338, 292, 104); } }
        RectangleF ToggleRect { get { return R(56, 452, 292, 104); } }
        RectangleF PowerRect { get { return R(440, 258, 184, 184); } }
        RectangleF DropRect { get { return R(720, 236, 400, 184); } }
        RectangleF CompactDropRect { get { return R(16, 16, COMPACT_W - 32, COMPACT_H - 32); } }
        RectangleF MinRect { get { return R(BASE_W - 100, 24, 34, 34); } }
        RectangleF CloseRect { get { return R(BASE_W - 56, 24, 34, 34); } }

        static bool Inside(Point p, RectangleF r) { return r.Contains(p.X, p.Y); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_compactMode)
            {
                int ch = Inside(e.Location, CompactDropRect) ? HOVER_DROP : HOVER_NONE;
                if (ch != _hover) { _hover = ch; Invalidate(); }
                Cursor = ch == HOVER_DROP ? Cursors.Hand : Cursors.Default;
                return;
            }
            int h = HOVER_NONE;
            if (Inside(e.Location, PrevRect)) h = HOVER_PREV;
            else if (Inside(e.Location, NextRect)) h = HOVER_NEXT;
            else if (Inside(e.Location, ToggleRect)) h = HOVER_TOGGLE;
            else if (Inside(e.Location, PowerRect)) h = HOVER_POWER;
            else if (Inside(e.Location, MinRect)) h = HOVER_MIN;
            else if (Inside(e.Location, CloseRect)) h = HOVER_CLOSE;
            else if (Inside(e.Location, DropRect)) h = HOVER_DROP;
            if (h != _hover) { _hover = h; Invalidate(); }
            Cursor = (h != HOVER_NONE) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != HOVER_NONE) { _hover = HOVER_NONE; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_compactMode)
            {
                if (!Inside(e.Location, CompactDropRect)) return; // clicks in the margin do nothing; the frame stays compact
                if (e.Button == MouseButtons.Right)
                {
                    if (!string.IsNullOrEmpty(AppCore.Config.TargetKind)) ClearTarget();
                }
                else if (e.Button == MouseButtons.Left)
                {
                    SetCompactMode(false);
                }
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                if (Inside(e.Location, DropRect) && !string.IsNullOrEmpty(AppCore.Config.TargetKind)) ClearTarget();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (Inside(e.Location, CloseRect)) { Close(); return; }
            if (Inside(e.Location, MinRect)) { WindowState = FormWindowState.Minimized; return; }
            if (Inside(e.Location, PowerRect)) { AppCore.SetEnabled(!AppCore.Config.Enabled); return; }
            if (Inside(e.Location, PrevRect))
            {
                if (AppCore.BindingTarget == AppCore.BIND_PREV) AppCore.CancelBinding();
                else { AppCore.SetEnabled(false); AppCore.BeginBinding(AppCore.BIND_PREV); }
                return;
            }
            if (Inside(e.Location, NextRect))
            {
                if (AppCore.BindingTarget == AppCore.BIND_NEXT) AppCore.CancelBinding();
                else { AppCore.SetEnabled(false); AppCore.BeginBinding(AppCore.BIND_NEXT); }
                return;
            }
            if (Inside(e.Location, ToggleRect))
            {
                if (AppCore.BindingTarget == AppCore.BIND_TOGGLE) AppCore.CancelBinding();
                else { AppCore.SetEnabled(false); AppCore.BeginBinding(AppCore.BIND_TOGGLE); }
                return;
            }
            if (Inside(e.Location, DropRect)) { SetCompactMode(true); return; }
            if (e.Y < S(82)) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); }
        }

        void SetCompactMode(bool compact)
        {
            if (_compactMode == compact) return;
            if (compact)
            {
                _expandedBounds = Bounds;
                _compactMode = true;
                int cw = (int)Math.Round(S(COMPACT_W)), ch = (int)Math.Round(S(COMPACT_H));
                Rectangle area = Screen.FromControl(this).WorkingArea;
                int rightMargin = (int)Math.Round(S(64));
                int x = Math.Max(area.Left + 8, area.Right - cw - rightMargin);
                int y = area.Top + Math.Max(0, (area.Height - ch) / 2);
                ClientSize = new Size(cw, ch);
                Location = new Point(x, y);
                ApplyRoundedRegion();
                // The compact drop frame must stay visible even when the user switches to a browser
                // or another app to pick up a target. Only the compact frame is top-most.
                TopMost = true;
                BringToFront();
                AppCore.Log("OUTPUT_COMPACT on=True");
            }
            else
            {
                _compactMode = false;
                TopMost = false;
                if (_expandedBounds != Rectangle.Empty) Bounds = _expandedBounds;
                ApplyRoundedRegion();
                AppCore.Log("OUTPUT_COMPACT on=False");
            }
            _hover = HOVER_NONE;
            Invalidate();
        }

        static string ProcessAtCursor(POINT pt)
        {
            try
            {
                IntPtr h = WindowFromPoint(pt);
                return ProcessOfWindow(h);
            }
            catch { return ""; }
        }

        static string ProcessOfWindow(IntPtr h)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById((int)pid))
                    return p.ProcessName.ToLowerInvariant();
            }
            catch { return ""; }
        }

        static bool IsBrowserProcess(string p)
        {
            return p == "msedge" || p == "chrome" || p == "firefox" || p == "brave" || p == "opera" || p == "vivaldi";
        }

        static string CleanBrowserTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            string t = title.Trim();
            t = System.Text.RegularExpressions.Regex.Replace(t, @" 和另外 \d+ 个.*$", "");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+-\s+个人\s+-\s+Microsoft.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+-\s+(Microsoft.*Edge|Google Chrome|Mozilla Firefox)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return t;
        }

        static string BrowserWindowTitle(IntPtr h)
        {
            try { StringBuilder sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return CleanBrowserTitle(sb.ToString()); } catch { return ""; }
        }

        // Chromium/Firefox tab tearing is an internal drag, not a normal OLE file/text drop, so
        // DragEnter never fires when the tab is dragged out of the tab strip. Track the physical
        // press/release instead: start on a browser window, release over our topmost compact frame.
        void TrackExternalWindowDrag()
        {
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0;
            if (down && !_mouseWasDown)
            {
                _mouseWasDown = true;
                _dragEnterSeen = false;
                _externalDragSource = null;
                _externalDragTitle = "";
                if (_compactMode)
                {
                    POINT start;
                    if (GetCursorPos(out start))
                    {
                        string proc = ProcessAtCursor(start);
                        if (IsBrowserProcess(proc))
                        {
                            _externalDragSource = proc;
                            _externalDragTitle = BrowserWindowTitle(GetForegroundWindow());
                            AppCore.Log("WINDOW_DRAG_START source=" + proc + " at=" + start.X + "," + start.Y);
                        }
                    }
                }
            }
            if (down && _externalDragSource != null && _compactMode && !_dragEnterSeen)
            {
                POINT pt;
                if (GetCursorPos(out pt))
                {
                    Rectangle screenFrame = RectangleToScreen(Rectangle.Round(CompactDropRect));
                    bool inside = screenFrame.Contains(pt.X, pt.Y);
                    if (inside && _externalDragSource != null)
                    {
                        // While a tab is dragged out, the browser foreground title follows that tab.
                        IntPtr fg = GetForegroundWindow();
                        if (IsBrowserProcess(ProcessOfWindow(fg))) { string live = BrowserWindowTitle(fg); if (!string.IsNullOrEmpty(live)) _externalDragTitle = live; }
                    }
                    if (inside != _dragging) { _dragging = inside; Invalidate(); if (inside) AppCore.Log("WINDOW_DRAG_HOVER inside frame at=" + pt.X + "," + pt.Y); }
                }
            }
            if (!down && _mouseWasDown)
            {
                _mouseWasDown = false;
                string source = _externalDragSource;
                _externalDragSource = null;
                POINT releasePt;
                GetCursorPos(out releasePt);
                if (source != null) AppCore.Log("WINDOW_DRAG_RELEASE source=" + source + " at=" + releasePt.X + "," + releasePt.Y + " compact=" + _compactMode + " oleEnter=" + _dragEnterSeen);
                if (source != null && _compactMode && !_dragEnterSeen)
                {
                    POINT end;
                    Rectangle screenFrame = RectangleToScreen(Rectangle.Round(CompactDropRect));
                    if (GetCursorPos(out end) && screenFrame.Contains(end.X, end.Y))
                    {
                        _dragging = false;
                        AppCore.Log("WINDOW_DRAG_DROP source=" + source);
                        AppCore.Log("WINDOW_DRAG_PAGE title=" + _externalDragTitle);
                        TargetSpec t = MediaBridge.FromBrowserProcess(source, _externalDragTitle);
                        if (t != null)
                        {
                            ApplyTarget(t);
                            if (_compactMode) SetCompactMode(false);
                        }
                        Invalidate();
                        return;
                    }
                }
                if (_dragging && !_dragEnterSeen) { _dragging = false; Invalidate(); }
                _dragEnterSeen = false;
            }
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            _dragEnterSeen = true;
            string formats = "";
            try { formats = string.Join(", ", e.Data.GetFormats(false)); } catch { }
            AppCore.Log("DRAG_ENTER formats=[" + formats + "]");
            _dragging = true; e.Effect = DragDropEffects.Copy; Invalidate();
        }
        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            _dragging = true; e.Effect = DragDropEffects.Copy; Invalidate();
        }
        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            _dragging = false; Invalidate();
        }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            _dragging = false;
            string formats = "";
            try { formats = string.Join(", ", e.Data.GetFormats(false)); } catch { }
            AppCore.Log("DRAG_DROP formats=[" + formats + "]");
            string error;
            TargetSpec t = MediaBridge.ResolveDrop(e.Data, out error);
            if (t == null) { AppCore.Log("DROP_REJECT " + error); ShowToast(error, true); Invalidate(); return; }
            ApplyTarget(t);
            if (_compactMode) SetCompactMode(false);
        }

        // ---------------- painting ----------------
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(9, 10, 13));
            RectangleF full = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
            using (LinearGradientBrush bg = new LinearGradientBrush(full, Color.FromArgb(8, 10, 14), Color.FromArgb(24, 21, 18), 32f)) g.FillRectangle(bg, full);
            using (SolidBrush glow = new SolidBrush(Color.FromArgb(13, 194, 132, 92))) g.FillEllipse(glow, R(-180, -260, 720, 560));
            using (SolidBrush glow = new SolidBrush(Color.FromArgb(17, 220, 151, 86))) g.FillEllipse(glow, R(720, -300, 640, 580));
            if (_compactMode)
            {
                DrawCompactDropFrame(g);
                return;
            }
            DrawHeader(g);
            DrawCards(g);
            DrawInput(g);
            DrawCore(g);
            DrawOutput(g);
            DrawToast(g);
            using (Font foot = F(9.4f, FontStyle.Regular)) DrawText(g, "单次触发保护   ·   按住不连发   ·   松开后才允许下一次", foot, Color.FromArgb(139, 131, 120), 34, 686, BASE_W - 68, 20, StringAlignment.Center);
        }

        void DrawHeader(Graphics g)
        {
            RectangleF logo = R(36, 23, 46, 46);
            using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(logo); using (LinearGradientBrush b = new LinearGradientBrush(logo, Color.FromArgb(236, 184, 116), Color.FromArgb(190, 128, 83), 40f)) g.FillPath(b, p); }
            using (Font glyph = F(27, FontStyle.Bold, "Segoe UI Symbol")) DrawText(g, "♫", glyph, Color.White, 36, 22, 46, 47, StringAlignment.Center);
            using (Font title = F(23, FontStyle.Bold)) DrawText(g, "KeyFlow", title, CText, 96, 19, 240, 34);
            using (Font sub = F(10.2f, FontStyle.Regular)) DrawText(g, "切歌中枢  ·  你定义输入，它自动寻找正在播放的声音", sub, CMuted, 98, 51, 600, 20);

            bool on = AppCore.Config.Enabled;
            Color ac = on ? CGreen : Color.FromArgb(126, 140, 177);
            RectangleF pill = R(BASE_W - 322, 24, 190, 38);
            FillRound(g, pill, 19, Color.FromArgb(on ? 30 : 24, ac.R, ac.G, ac.B));
            StrokeRound(g, pill, 19, Color.FromArgb(on ? 105 : 55, ac.R, ac.G, ac.B), 1);
            using (SolidBrush db = new SolidBrush(ac)) g.FillEllipse(db, R(BASE_W - 303, 38, 10, 10));
            if (on) using (Pen pulse = new Pen(Color.FromArgb(70, ac), S(2))) using (GraphicsPath pp = new GraphicsPath()) { float rr = S(7 + 3 * (float)Math.Sin(_phase * 0.18)); pp.AddEllipse(S(BASE_W - 298) - rr, S(43) - rr, rr * 2, rr * 2); g.DrawPath(pulse, pp); }
            using (Font pf = F(11.2f, FontStyle.Bold)) DrawText(g, on ? "本体已开启" : "本体已关闭", pf, ac, BASE_W - 283, 24, 140, 38);
            DrawHeaderButton(g, MinRect, false, _hover == HOVER_MIN);
            DrawHeaderButton(g, CloseRect, true, _hover == HOVER_CLOSE);
        }

        void DrawHeaderButton(Graphics g, RectangleF r, bool close, bool hover)
        {
            if (hover) FillRound(g, r, 12, close ? Color.FromArgb(180, 240, 82, 105) : Color.FromArgb(45, 255, 255, 255));
            Color c = hover && close ? Color.White : Color.FromArgb(170, 200, 210, 240);
            using (Pen p = new Pen(c, S(1.9f)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, d = S(6);
                if (close) { g.DrawLine(p, cx - d, cy - d, cx + d, cy + d); g.DrawLine(p, cx + d, cy - d, cx - d, cy + d); }
                else g.DrawLine(p, cx - d, cy + S(3), cx + d, cy + S(3));
            }
        }

        void DrawCards(Graphics g)
        {
            RectangleF[] cards = { R(34, 112, 336, 552), R(390, 112, 284, 552), R(694, 112, 452, 552) };
            foreach (RectangleF r in cards)
            {
                using (GraphicsPath p = RoundRect(r, S(26)))
                using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(250, 30, 29, 28), Color.FromArgb(250, 19, 20, 21), 92f))
                    g.FillPath(b, p);
                StrokeRound(g, r, 26, Color.FromArgb(40, 171, 190, 255), 1);
            }
            // subtle accent strips on card headers
            using (SolidBrush b = new SolidBrush(Color.FromArgb(220, CCoral))) g.FillEllipse(b, R(62, 141, 6, 6));
            using (SolidBrush b = new SolidBrush(Color.FromArgb(220, CGreen))) g.FillEllipse(b, R(422, 141, 6, 6));
            using (SolidBrush b = new SolidBrush(Color.FromArgb(220, CPurple))) g.FillEllipse(b, R(726, 141, 6, 6));
        }

        void DrawInput(Graphics g)
        {
            using (Font tag = F(9.5f, FontStyle.Bold)) DrawText(g, "按键映射", tag, CCoral, 62, 133, 180, 20);
            using (Font t = F(22, FontStyle.Bold)) DrawText(g, "输入端", t, CText, 61, 156, 250, 32);
            using (Font s = F(10.2f, FontStyle.Regular)) DrawText(g, "点一下键位，再按下你想绑定的任意键", s, CMuted, 62, 191, 286, 22);
            DrawKeySlot(g, PrevRect, 1, AppCore.Config.PrevVk, AppCore.Config.PrevMods, AppCore.BIND_PREV);
            DrawKeySlot(g, NextRect, 2, AppCore.Config.NextVk, AppCore.Config.NextMods, AppCore.BIND_NEXT);
            DrawKeySlot(g, ToggleRect, 3, AppCore.Config.ToggleVk, AppCore.Config.ToggleMods, AppCore.BIND_TOGGLE);
            using (Pen line = new Pen(Color.FromArgb(38, 170, 185, 235), S(1))) g.DrawLine(line, S(62), S(561), S(342), S(561));
            using (Font h1 = F(9.6f, FontStyle.Bold)) DrawText(g, "自由绑定  ·  字母 / 方向键 / 媒体键 / 组合键", h1, Color.FromArgb(205, 213, 238), 62, 568, 288, 20);
            using (Font h2 = F(8.8f, FontStyle.Regular)) DrawText(g, "点击任意槽位后按新键；三个功能不能共用同一个键", h2, CMuted, 62, 590, 288, 20);
        }

        void DrawKeySlot(Graphics g, RectangleF r, int kind, int vk, int mods, int bindKind)
        {
            bool prev = kind == 1;
            bool hovering = _hover == (kind == 1 ? HOVER_PREV : (kind == 2 ? HOVER_NEXT : HOVER_TOGGLE));
            bool binding = AppCore.BindingTarget == bindKind;
            bool success = _justBoundKind == bindKind && DateTime.UtcNow <= _justBoundUntil;
            Color normal = kind == 1 ? CCoral : (kind == 2 ? CCyan : CAmber);
            Color ac = success ? CGreen : normal;
            FillRound(g, new RectangleF(r.X, r.Y + S(3), r.Width, r.Height), 21, Color.FromArgb(68, 3, 6, 20));
            Color g1 = binding ? Color.FromArgb(255, 46, 40, 33) : (hovering ? Color.FromArgb(255, 40, 35, 30) : Color.FromArgb(255, 32, 31, 29));
            Color g2 = binding ? Color.FromArgb(255, 32, 30, 27) : (hovering ? Color.FromArgb(255, 31, 29, 26) : Color.FromArgb(255, 23, 23, 22));
            FillRoundGradient(g, r, 21, g1, g2, 80f);
            StrokeRound(g, r, 21, Color.FromArgb(binding ? 230 : (hovering ? 150 : 62), ac.R, ac.G, ac.B), binding ? 2 : 1);
            if (binding)
            {
                int alpha = (int)(85 + 55 * Math.Sin(_phase * 0.25));
                StrokeRound(g, new RectangleF(r.X - S(3), r.Y - S(3), r.Width + S(6), r.Height + S(6)), 23, Color.FromArgb(Math.Max(30, alpha), ac.R, ac.G, ac.B), 1.2f);
            }
            float tileSize = S(60);
            RectangleF tile = new RectangleF(r.X + S(16), r.Y + (r.Height - tileSize) / 2f, tileSize, tileSize);
            FillRound(g, tile, 19, Color.FromArgb(binding ? 75 : 44, ac.R, ac.G, ac.B));
            StrokeRound(g, tile, 19, Color.FromArgb(binding ? 180 : 105, ac.R, ac.G, ac.B), 1);
            float cx = tile.X + tile.Width / 2f, cy = tile.Y + tile.Height / 2f;
            using (SolidBrush icon = new SolidBrush(ac))
            {
                if (kind == 3)
                {
                    PointF[] playTri = { new PointF(cx - S(15), cy - S(10)), new PointF(cx - S(3), cy), new PointF(cx - S(15), cy + S(10)) };
                    g.FillPolygon(icon, playTri);
                    using (GraphicsPath b1 = RoundRect(new RectangleF(cx + S(1), cy - S(11), S(6), S(22)), S(2))) g.FillPath(icon, b1);
                    using (GraphicsPath b2 = RoundRect(new RectangleF(cx + S(11), cy - S(11), S(6), S(22)), S(2))) g.FillPath(icon, b2);
                }
                else
                {
                    PointF[] tri;
                    if (prev) tri = new PointF[] { new PointF(cx + S(10), cy - S(13)), new PointF(cx - S(11), cy), new PointF(cx + S(10), cy + S(13)) };
                    else tri = new PointF[] { new PointF(cx - S(10), cy - S(13)), new PointF(cx + S(11), cy), new PointF(cx - S(10), cy + S(13)) };
                    g.FillPolygon(icon, tri);
                    float bx = prev ? cx - S(19) : cx + S(14);
                    using (GraphicsPath bp = RoundRect(new RectangleF(bx, cy - S(13), S(5), S(26)), S(2.5f))) g.FillPath(icon, bp);
                }
            }
            string titleText = kind == 1 ? "上一首" : (kind == 2 ? "下一首" : "暂停 / 继续");
            using (Font title = F(kind == 3 ? 15.5f : 16.5f, FontStyle.Bold)) DrawTextPx(g, titleText, title, CText, r.X + S(90), r.Y + S(25), S(138), S(26));
            if (binding)
            {
                int blink = (int)(175 + 70 * Math.Sin(_phase * 0.38));
                using (Font st = F(8.8f, FontStyle.Bold)) DrawTextPx(g, "● 绑定中 · 请按一个键", st, Color.FromArgb(Math.Max(120, blink), ac.R, ac.G, ac.B), r.X + S(91), r.Y + S(51), S(126), S(16));
            }
            else if (success)
            {
                using (Font st = F(9.2f, FontStyle.Bold)) DrawTextPx(g, "✓ 绑定成功", st, CGreen, r.X + S(91), r.Y + S(51), S(110), S(16));
            }
            else
            {
                string hintText = kind == 1 ? "上一个视频或歌曲" : (kind == 2 ? "下一个视频或歌曲" : "播放或暂停当前媒体");
                using (Font en = F(8.8f, FontStyle.Regular)) DrawTextPx(g, hintText, en, Color.FromArgb(185, CMuted.R, CMuted.G, CMuted.B), r.X + S(91), r.Y + S(51), S(138), S(16));
            }
            RectangleF capShadow = new RectangleF(r.Right - S(108), r.Y + S(22), S(92), S(64));
            RectangleF cap = new RectangleF(r.Right - S(108), r.Y + S(18), S(92), S(64));
            if (binding) FillRound(g, capShadow, 15, Color.FromArgb(120, ac.R, ac.G, ac.B));
            else FillRound(g, capShadow, 15, Color.FromArgb(100, 2, 4, 15));
            if (binding)
            {
                FillRoundGradient(g, cap, 15, Color.FromArgb(255, ac.R, ac.G, ac.B), Color.FromArgb(255, Math.Max(0, ac.R - 34), Math.Max(0, ac.G - 42), Math.Max(0, ac.B - 30)), 90f);
                StrokeRound(g, cap, 15, Color.FromArgb(230, 255, 255, 255), 1.4f);
                using (Font bf = F(11.2f, FontStyle.Bold)) DrawTextPx(g, "请按一个键…", bf, Color.White, cap.X, cap.Y, cap.Width, cap.Height, StringAlignment.Center);
            }
            else if (success)
            {
                FillRoundGradient(g, cap, 15, Color.FromArgb(255, 102, 238, 180), Color.FromArgb(255, 30, 174, 135), 90f);
                StrokeRound(g, cap, 15, Color.FromArgb(235, 255, 255, 255), 1.4f);
                using (Pen hi = new Pen(Color.FromArgb(205, 255, 255, 255), S(1.3f))) g.DrawLine(hi, cap.X + S(13), cap.Y + S(1.2f), cap.Right - S(13), cap.Y + S(1.2f));
                string saved = _justBoundLabel;
                bool savedAscii = true; foreach (char ch in saved) if (ch > 127) { savedAscii = false; break; }
                string savedFam = savedAscii ? "Segoe UI" : "Microsoft YaHei UI";
                float savedSize = saved.Length == 1 ? 30f : (saved.Length <= 3 ? 21f : (saved.Length <= 6 ? 14f : 11f));
                using (Font kf = F(savedSize, FontStyle.Bold, savedFam)) DrawTextPx(g, saved, kf, Color.White, cap.X, cap.Y - S(1), cap.Width, cap.Height, StringAlignment.Center);
            }
            else
            {
                FillRoundGradient(g, cap, 15, Color.FromArgb(255, 248, 250, 255), Color.FromArgb(255, 217, 225, 244), 90f);
                StrokeRound(g, cap, 15, Color.FromArgb(210, 255, 255, 255), 1);
                using (Pen hi = new Pen(Color.FromArgb(230, 255, 255, 255), S(1.3f))) g.DrawLine(hi, cap.X + S(13), cap.Y + S(1.2f), cap.Right - S(13), cap.Y + S(1.2f));
                string label = KeyNames.Display(vk, mods);
                bool arrowGlyph = label.IndexOfAny(new char[] { '←', '↑', '→', '↓', '⏯', '⏭', '⏮' }) >= 0;
                bool ascii = true; foreach (char ch in label) if (ch > 127) { ascii = false; break; }
                string fam = arrowGlyph ? "Segoe UI Symbol" : (ascii ? "Segoe UI" : "Microsoft YaHei UI");
                float size = label.Length == 1 ? 29f : (label.Length <= 3 ? 20f : (label.Length <= 6 ? 13.5f : 11f));
                using (Font kf = F(size, FontStyle.Bold, fam)) DrawTextPx(g, label, kf, CInk, cap.X + S(3), cap.Y - S(1), cap.Width - S(6), cap.Height, StringAlignment.Center);
            }
        }

        void DrawCore(Graphics g)
        {
            using (Font tag = F(9.5f, FontStyle.Bold)) DrawText(g, "电源与保护", tag, CGreen, 438, 133, 180, 20);
            using (Font t = F(22, FontStyle.Bold)) DrawText(g, "本体", t, CText, 421, 156, 220, 32);
            using (Font s = F(10.2f, FontStyle.Regular)) DrawText(g, "单次触发保护，按住不会连发", s, CMuted, 422, 191, 250, 22);
            bool on = AppCore.Config.Enabled;
            Color ac = on ? CGreen : Color.FromArgb(126, 142, 184);
            float cx = S(532), cy = S(350);
            float breathe = (float)(Math.Sin(_phase * 0.14) * 0.5 + 0.5);
            if (on)
            {
                using (SolidBrush glow = new SolidBrush(Color.FromArgb((int)(22 + 22 * breathe), ac.R, ac.G, ac.B)))
                    g.FillEllipse(glow, cx - S(96 + 3 * breathe), cy - S(96 + 3 * breathe), S(192 + 6 * breathe), S(192 + 6 * breathe));
                using (Pen ring = new Pen(Color.FromArgb((int)(80 + 80 * breathe), ac.R, ac.G, ac.B), S(1.5f)))
                    g.DrawEllipse(ring, cx - S(88), cy - S(88), S(176), S(176));
            }
            RectangleF outer = new RectangleF(cx - S(79), cy - S(79), S(158), S(158));
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(outer);
                Color top = on ? Color.FromArgb(255, 84, 238, 177) : Color.FromArgb(255, 58, 72, 111);
                Color bottom = on ? Color.FromArgb(255, 23, 155, 133) : Color.FromArgb(255, 32, 42, 74);
                using (LinearGradientBrush b = new LinearGradientBrush(outer, top, bottom, 65f)) g.FillPath(b, p);
                using (Pen rim = new Pen(Color.FromArgb(on ? 180 : 90, 255, 255, 255), S(1.2f))) g.DrawPath(rim, p);
            }
            if (_hover == HOVER_POWER) using (Pen ring = new Pen(Color.FromArgb(170, 255, 255, 255), S(1.4f))) g.DrawEllipse(ring, cx - S(84), cy - S(84), S(168), S(168));
            Color ic = on ? Color.FromArgb(255, 255, 255) : Color.FromArgb(185, 230, 238, 255);
            using (Pen pp = new Pen(ic, S(5.2f)))
            {
                pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                g.DrawArc(pp, cx - S(25), cy - S(23), S(50), S(50), -50f, 280f);
                g.DrawLine(pp, cx, cy - S(29), cx, cy - S(2));
            }
            using (Font st = F(21, FontStyle.Bold)) DrawText(g, on ? "已开启" : "已关闭", st, on ? CGreen : Color.FromArgb(165, 181, 219), 400, 454, 264, 32, StringAlignment.Center);
            using (Font sh = F(9.8f, FontStyle.Regular)) DrawText(g, on ? "正在接管绑定键 · 点电源可关闭" : "点一下电源，开启切歌接管", sh, CMuted, 398, 489, 268, 22, StringAlignment.Center);
            RectangleF pill = R(418, 535, 228, 46);
            Color pa = !_lastActionOk ? CRed : (_busy ? CAmber : ac);
            FillRound(g, pill, 23, Color.FromArgb(on ? 30 : 22, pa.R, pa.G, pa.B));
            StrokeRound(g, pill, 23, Color.FromArgb(on ? 95 : 45, pa.R, pa.G, pa.B), 1);
            using (SolidBrush db = new SolidBrush(pa)) g.FillEllipse(db, R(436, 553, 9, 9));
            using (Font pf = F(10.5f, FontStyle.Bold)) DrawText(g, _lastAction, pf, on ? CText : Color.FromArgb(156, 170, 205), 452, 535, 184, 46);
            using (Font note = F(9, FontStyle.Regular)) DrawText(g, "KEY-UP GATED  ·  NO AUTO-REPEAT", note, Color.FromArgb(114, 130, 172), 412, 598, 240, 18, StringAlignment.Center);
        }

        void DrawOutput(Graphics g)
        {
            using (Font tag = F(9.5f, FontStyle.Bold)) DrawText(g, "拖放与识别", tag, CPurple, 738, 133, 200, 20);
            using (Font t = F(22, FontStyle.Bold)) DrawText(g, "输出端", t, CText, 721, 156, 250, 32);
            using (Font s = F(10.2f, FontStyle.Regular)) DrawText(g, "拖入网页或软件图标，自动检测正在播放的内容", s, CMuted, 722, 191, 390, 22);
            bool bound = !string.IsNullOrEmpty(AppCore.Config.TargetKind);
            RectangleF dz = DropRect;
            if (!bound)
            {
                Color border = _dragging ? CPurple : Color.FromArgb(135, CPurple);
                Color fill1 = _dragging ? Color.FromArgb(65, 70, 62, 145) : Color.FromArgb(26, 126, 105, 242);
                Color fill2 = _dragging ? Color.FromArgb(55, 52, 50, 112) : Color.FromArgb(16, 68, 68, 135);
                FillRoundGradient(g, dz, 24, fill1, fill2, 90f);
                using (GraphicsPath p = RoundRect(dz, S(24))) using (Pen pen = new Pen(border, S(1.6f))) { pen.DashStyle = _dragging ? DashStyle.Solid : DashStyle.Dash; pen.DashPattern = new float[] { 5f, 4f }; g.DrawPath(pen, p); }
                float ccx = dz.X + dz.Width / 2;
                RectangleF badge = new RectangleF(ccx - S(29), dz.Y + S(28), S(58), S(58));
                FillRound(g, badge, 19, Color.FromArgb(58, CPurple.R, CPurple.G, CPurple.B));
                StrokeRound(g, badge, 19, Color.FromArgb(120, CPurple.R, CPurple.G, CPurple.B), 1);
                using (Pen plus = new Pen(Color.FromArgb(238, 226, 216, 255), S(2.8f)))
                {
                    plus.StartCap = LineCap.Round; plus.EndCap = LineCap.Round;
                    g.DrawLine(plus, ccx - S(12), badge.Y + S(29), ccx + S(12), badge.Y + S(29));
                    g.DrawLine(plus, ccx, badge.Y + S(17), ccx, badge.Y + S(41));
                }
                using (Font mt = F(15.5f, FontStyle.Bold)) DrawTextPx(g, _dragging ? "松开鼠标，立即连接" : "把输出目标拖到这里", mt, _dragging ? Color.White : Color.FromArgb(231, 232, 252), dz.X, dz.Y + S(96), dz.Width, S(28), StringAlignment.Center);
                using (Font ms = F(9.7f, FontStyle.Regular)) DrawTextPx(g, "浏览器标签 / 网页链接 / 桌面软件快捷方式", ms, Color.FromArgb(166, 174, 210), dz.X, dz.Y + S(130), dz.Width, S(20), StringAlignment.Center);
                using (Font mh = F(9.3f, FontStyle.Bold)) DrawTextPx(g, "点一下这里 → 缩成右侧小框，露出桌面图标再拖入", mh, Color.FromArgb(205, 190, 178, 255), dz.X, dz.Y + S(151), dz.Width, S(19), StringAlignment.Center);
            }
            else
            {
                FillRoundGradient(g, dz, 24, Color.FromArgb(255, 44, 38, 86), Color.FromArgb(255, 24, 29, 63), 75f);
                StrokeRound(g, dz, 24, _dragging ? CPurple : Color.FromArgb(145, CPurple.R, CPurple.G, CPurple.B), _dragging ? 2.2f : 1.3f);
                RectangleF tile = new RectangleF(dz.X + S(20), dz.Y + S(26), S(84), S(84));
                FillRoundGradient(g, tile, 23, Color.FromArgb(255, 103, 93, 226), Color.FromArgb(255, 170, 97, 225), 55f);
                if (_targetIcon != null)
                {
                    RectangleF ir = new RectangleF(tile.X + S(12), tile.Y + S(12), tile.Width - S(24), tile.Height - S(24));
                    using (GraphicsPath ip = RoundRect(ir, S(14))) g.SetClip(ip, CombineMode.Intersect);
                    g.DrawImage(_targetIcon, ir);
                    g.ResetClip();
                }
                else DrawGlobe(g, tile.X + tile.Width / 2, tile.Y + tile.Height / 2, Math.Min(tile.Width, tile.Height) * 0.24f, Color.White);
                using (Font nt = F(17.5f, FontStyle.Bold)) DrawTextPx(g, TrimToWidth(g, AppCore.Config.TargetName, nt, 252), nt, CText, dz.X + S(122), dz.Y + S(23), S(258), S(28));
                string kindLabel = string.IsNullOrEmpty(AppCore.Config.TargetLabel) ? "输出目标" : AppCore.Config.TargetLabel;
                using (Font kf = F(9.4f, FontStyle.Bold)) { float tw = g.MeasureString(kindLabel, kf).Width / _s + 20; RectangleF pill = new RectangleF(dz.X + S(122), dz.Y + S(56), S(tw), S(23)); FillRound(g, pill, 11.5f, Color.FromArgb(48, CPurple.R, CPurple.G, CPurple.B)); DrawText(g, kindLabel, kf, Color.FromArgb(231, 220, 209, 255), pill.X / _s + 10, pill.Y / _s, tw, 23); }
                using (Font cf = F(9.3f, FontStyle.Regular)) DrawTextPx(g, "点框缩成小拖放框 · 拖动可更换 · 右键移除", cf, Color.FromArgb(160, 169, 207), dz.X + S(122), dz.Y + S(89), S(256), S(20));
                using (Pen div = new Pen(Color.FromArgb(35, 200, 195, 255), S(1))) g.DrawLine(div, dz.X + S(20), dz.Y + S(132), dz.Right - S(20), dz.Y + S(132));
                using (Font ch = F(9.2f, FontStyle.Regular)) DrawTextPx(g, "CLICK TO SHRINK  ·  DRAG TO REPLACE  ·  RIGHT-CLICK TO REMOVE", ch, Color.FromArgb(126, 129, 180), dz.X + S(20), dz.Y + S(141), dz.Width - S(40), S(20));
            }
            DrawMediaPanel(g, bound);
        }

        void DrawGlobe(Graphics g, float cx, float cy, float r, Color c)
        {
            using (Pen p = new Pen(c, S(2f)))
            {
                g.DrawEllipse(p, cx - r, cy - r, r * 2, r * 2);
                g.DrawEllipse(p, cx - r * 0.46f, cy - r, r * 0.92f, r * 2);
                g.DrawLine(p, cx - r, cy, cx + r, cy);
                g.DrawArc(p, cx - r * 0.92f, cy - r * 0.72f, r * 0.92f * 2, r * 1.44f, 12, 156);
                // second curve on the lower hemisphere (drawn separately so it stays smooth at small sizes)
                g.DrawArc(p, cx - r * 0.92f, cy - r * 0.72f, r * 0.92f * 2, r * 1.44f, 192, 156);
            }
        }

        void DrawCompactDropFrame(Graphics g)
        {
            RectangleF r = CompactDropRect;
            bool bound = !string.IsNullOrEmpty(AppCore.Config.TargetKind);
            FillRoundGradient(g, r, 26, _dragging ? Color.FromArgb(255, 71, 58, 144) : Color.FromArgb(255, 45, 39, 99), Color.FromArgb(255, 22, 28, 62), 68f);
            using (GraphicsPath p = RoundRect(r, S(26)))
            using (Pen pen = new Pen(_dragging ? CPurple : Color.FromArgb(210, CPurple.R, CPurple.G, CPurple.B), S(_dragging ? 2.5f : 1.7f)))
            {
                if (!bound && !_dragging) { pen.DashStyle = DashStyle.Dash; pen.DashPattern = new float[] { 5f, 3.5f }; }
                g.DrawPath(pen, p);
            }
            if (!bound)
            {
                float cx = r.X + r.Width / 2;
                RectangleF badge = new RectangleF(cx - S(34), r.Y + S(34), S(68), S(68));
                FillRoundGradient(g, badge, 22, Color.FromArgb(255, 112, 110, 250), Color.FromArgb(255, 183, 104, 238), 50f);
                using (Pen plus = new Pen(Color.White, S(3f)))
                {
                    plus.StartCap = LineCap.Round; plus.EndCap = LineCap.Round;
                    g.DrawLine(plus, cx - S(14), badge.Y + S(34), cx + S(14), badge.Y + S(34));
                    g.DrawLine(plus, cx, badge.Y + S(20), cx, badge.Y + S(48));
                }
                using (Font mt = F(19f, FontStyle.Bold)) DrawTextPx(g, _dragging ? "松开鼠标，立即连接" : "拖入网页或 App 图标", mt, Color.White, r.X, r.Y + S(116), r.Width, S(32), StringAlignment.Center);
                using (Font ms = F(10.5f, FontStyle.Regular)) DrawTextPx(g, "浏览器标签 / 网页链接 / 桌面软件快捷方式", ms, Color.FromArgb(195, 188, 218), r.X, r.Y + S(153), r.Width, S(22), StringAlignment.Center);
                using (Font mh = F(9.3f, FontStyle.Bold)) DrawTextPx(g, _dragging ? "放到框里即可连接目标" : "成功拖入后自动恢复完整面板  ·  再点这个框也可展开", mh, Color.FromArgb(173, 219, 208, 255), r.X, r.Y + S(219), r.Width, S(20), StringAlignment.Center);
            }
            else
            {
                RectangleF tile = new RectangleF(r.X + S(28), r.Y + S(29), S(82), S(82));
                FillRoundGradient(g, tile, 22, Color.FromArgb(255, 103, 93, 226), Color.FromArgb(255, 170, 97, 225), 55f);
                if (_targetIcon != null)
                {
                    RectangleF ir = new RectangleF(tile.X + S(12), tile.Y + S(12), tile.Width - S(24), tile.Height - S(24));
                    using (GraphicsPath ip = RoundRect(ir, S(13))) g.SetClip(ip, CombineMode.Intersect);
                    g.DrawImage(_targetIcon, ir);
                    g.ResetClip();
                }
                else DrawGlobe(g, tile.X + tile.Width / 2, tile.Y + tile.Height / 2, Math.Min(tile.Width, tile.Height) * 0.235f, Color.White);
                using (Font nt = F(18.5f, FontStyle.Bold)) DrawTextPx(g, TrimToWidth(g, AppCore.Config.TargetName, nt, 310), nt, CText, r.X + S(128), r.Y + S(31), S(310), S(30));
                string kindLabel = string.IsNullOrEmpty(AppCore.Config.TargetLabel) ? "输出目标" : AppCore.Config.TargetLabel;
                using (Font kf = F(9.4f, FontStyle.Bold))
                {
                    float tw = g.MeasureString(kindLabel, kf).Width / _s + 22;
                    RectangleF pill = R(128 + r.X / _s, 66 + r.Y / _s, tw, 24);
                    FillRound(g, pill, 12, Color.FromArgb(58, CPurple.R, CPurple.G, CPurple.B));
                    DrawTextPx(g, kindLabel, kf, Color.FromArgb(236, 226, 216, 255), pill.X + S(11), pill.Y, pill.Width - S(22), pill.Height);
                }
                using (Font cf = F(9.4f, FontStyle.Regular)) DrawTextPx(g, _dragging ? "松开鼠标即可替换当前目标" : "目标已连接 · 拖动新的链接或 App 图标可替换", cf, _dragging ? Color.White : Color.FromArgb(178, 181, 220), r.X + S(128), r.Y + S(96), S(320), S(20));
                using (Pen div = new Pen(Color.FromArgb(38, 210, 200, 255), S(1))) g.DrawLine(div, r.X + S(26), r.Y + S(130), r.Right - S(26), r.Y + S(130));
                string header; Color hc;
                if (_mediaState == "playing") { header = "正在播放"; hc = CGreen; }
                else if (_mediaState == "paused") { header = "已暂停"; hc = CAmber; }
                else if (_mediaState == "checking") { header = "正在检测媒体会话…"; hc = CPurple; }
                else if (_mediaState == "bridge-offline") { header = "网页桥接未连接"; hc = CAmber; }
                else { header = "等待媒体开始播放"; hc = Color.FromArgb(150, 164, 200); }
                using (SolidBrush db = new SolidBrush(hc)) g.FillEllipse(db, r.X + S(29), r.Y + S(149), S(9), S(9));
                using (Font hf = F(10.5f, FontStyle.Bold)) DrawTextPx(g, header, hf, hc, r.X + S(47), r.Y + S(139), S(300), S(26));
                if (_mediaState == "playing" || _mediaState == "paused")
                {
                    using (Font tf = F(16.5f, FontStyle.Bold)) DrawTextPx(g, TrimToWidth(g, CleanMediaTitle(_mediaTitle), tf, 438), tf, CText, r.X + S(28), r.Y + S(169), S(438), S(28));
                    using (Font sf = F(9.4f, FontStyle.Regular)) DrawTextPx(g, "来源 · " + AppDisplayName(_mediaApp), sf, CMuted, r.X + S(28), r.Y + S(198), S(420), S(18));
                }
                else
                {
                    string compactLine = _mediaState == "checking" ? "马上就好…" : (_mediaState == "bridge-offline" ? "请重新加载 KeyFlow 网页切歌桥接" : "在目标里播放音乐或视频后，这里会自动显示");
                    using (Font tf = F(15f, FontStyle.Bold)) DrawTextPx(g, compactLine, tf, Color.FromArgb(215, 221, 246), r.X + S(28), r.Y + S(168), S(438), S(28));
                }
                using (Font mh = F(9.2f, FontStyle.Bold)) DrawTextPx(g, _dragging ? "松开完成替换" : "点这个框展开完整面板  ·  右键移除目标", mh, Color.FromArgb(184, 202, 199, 246), r.X, r.Y + S(228), r.Width, S(20), StringAlignment.Center);
            }
            // compact-mode toast sits inside the small frame
            if (!string.IsNullOrEmpty(_toast) && DateTime.UtcNow <= _toastUntil)
            {
                Color ac = _toastError ? CRed : CGreen;
                using (Font tf = F(10.5f, FontStyle.Bold))
                {
                    float tw = Math.Min(g.MeasureString(_toast, tf).Width / _s + 46, COMPACT_W - 44);
                    RectangleF tr = R((COMPACT_W - tw) / 2, COMPACT_H - 58, tw, 36);
                    FillRound(g, tr, 18, Color.FromArgb(248, 14, 20, 44));
                    StrokeRound(g, tr, 18, Color.FromArgb(210, ac.R, ac.G, ac.B), 1.2f);
                    using (SolidBrush db = new SolidBrush(ac)) g.FillEllipse(db, tr.X + S(16), tr.Y + S(14), S(8), S(8));
                    DrawTextPx(g, _toast, tf, CText, tr.X + S(30), tr.Y, tr.Width - S(38), tr.Height);
                }
            }
        }

        void DrawMediaPanel(Graphics g, bool bound)
        {
            RectangleF panel = R(720, 438, 400, 194);
            FillRound(g, panel, 24, Color.FromArgb(255, 15, 22, 46));
            StrokeRound(g, panel, 24, Color.FromArgb(30, 166, 182, 255), 1);
            if (!bound)
            {
                using (Font h = F(10.5f, FontStyle.Bold)) DrawText(g, "自动检测", h, CPurple, 746, 456, 300, 22);
                using (Font t = F(17.5f, FontStyle.Bold)) DrawText(g, "等待输出目标", t, Color.FromArgb(224, 229, 250), 746, 493, 340, 30);
                using (Font s = F(10, FontStyle.Regular)) DrawText(g, "连接后会自动识别该页面或软件里正在播放的内容\r\n只负责切换，不录制、不上传任何数据", s, CMuted, 746, 533, 350, 46, StringAlignment.Near, StringAlignment.Near);
                return;
            }
            string header; Color hc;
            if (_mediaState == "playing") { header = "正在播放"; hc = CGreen; }
            else if (_mediaState == "paused") { header = "已暂停"; hc = CAmber; }
            else if (_mediaState == "checking") { header = "正在检测媒体会话…"; hc = CPurple; }
            else if (_mediaState == "bridge-offline") { header = "网页桥接扩展未运行"; hc = CAmber; }
            else { header = "没有检测到正在播放的媒体"; hc = Color.FromArgb(140, 153, 190); }
            using (SolidBrush db = new SolidBrush(hc)) g.FillEllipse(db, R(747, 466, 9, 9));
            using (Font h = F(10.5f, FontStyle.Bold)) DrawText(g, header, h, hc, 765, 456, 280, 24);
            if (_mediaState == "playing")
            {
                for (int i = 0; i < 5; i++)
                {
                    float hgt = 5 + 13 * (0.5f + 0.5f * (float)Math.Sin(_phase * 0.33 + i * 1.17));
                    FillRound(g, new RectangleF(S(1075 + i * 8), S(470 - hgt), S(4), S(hgt)), 2, Color.FromArgb(210, hc));
                }
            }
            if (_mediaState == "playing" || _mediaState == "paused")
            {
                using (Font title = F(16.5f, FontStyle.Bold)) DrawWrappedTrim(g, CleanMediaTitle(_mediaTitle), title, CText, 746, 486, 348, 58, 2);
                using (Font src = F(9.6f, FontStyle.Regular)) DrawText(g, "来源  ·  " + AppDisplayName(_mediaApp), src, CMuted, 746, 572, 348, 22);
                string tip = _mediaState == "playing" ? "按绑定键即可上一首 / 下一首" : "继续播放后即可切换";
                using (Font st = F(9.4f, FontStyle.Regular)) DrawText(g, tip, st, Color.FromArgb(114, 130, 172), 746, 596, 348, 20);
            }
            else if (_mediaState == "checking")
            {
                using (Font t = F(16.5f, FontStyle.Bold)) DrawText(g, "正在读取播放状态…", t, Color.FromArgb(213, 218, 243), 746, 496, 348, 30);
                using (Font s = F(10, FontStyle.Regular)) DrawText(g, "马上就好", s, CMuted, 746, 535, 340, 22);
            }
            else if (_mediaState == "bridge-offline")
            {
                using (Font t = F(15.5f, FontStyle.Bold)) DrawText(g, "请在 edge://extensions 重新加载", t, Color.FromArgb(230, 225, 240), 746, 491, 348, 30);
                using (Font s = F(9.6f, FontStyle.Regular)) DrawText(g, "KeyFlow 网页切歌桥接\r\n切歌键已触发，但后台网页桥没有连上", s, CMuted, 746, 530, 350, 48, StringAlignment.Near, StringAlignment.Near);
            }
            else
            {
                using (Font t = F(16.5f, FontStyle.Bold)) DrawText(g, "还没有听到声音", t, Color.FromArgb(217, 222, 245), 746, 493, 348, 30);
                using (Font s = F(10, FontStyle.Regular)) DrawText(g, "请先在目标页面或软件里开始播放\r\n如果它支持系统媒体控制，状态会自动出现在这里", s, CMuted, 746, 530, 350, 48, StringAlignment.Near, StringAlignment.Near);
            }
        }

        void DrawToast(Graphics g)
        {
            if (string.IsNullOrEmpty(_toast) || DateTime.UtcNow > _toastUntil) return;
            Color ac = _toastError ? CRed : CGreen;
            using (Font f = F(11.2f, FontStyle.Bold))
            {
                float tw = g.MeasureString(_toast, f).Width / _s + 56;
                tw = Math.Min(tw, 760);
                RectangleF tr = R((BASE_W - tw) / 2, 651, tw, 38);
                FillRound(g, tr, 19, Color.FromArgb(245, 18, 25, 50));
                StrokeRound(g, tr, 19, Color.FromArgb(180, ac.R, ac.G, ac.B), 1.2f);
                using (SolidBrush db = new SolidBrush(ac)) g.FillEllipse(db, tr.X + S(18), tr.Y + S(15), S(8), S(8));
                DrawText(g, _toast, f, CText, tr.X / _s + 32, 651, tw - 42, 38);
            }
        }
    }
}
