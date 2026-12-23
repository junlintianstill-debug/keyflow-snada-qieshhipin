using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KeyFlow
{
    sealed class AppConfig
    {
        public bool Enabled = false;
        public int PrevVk = 0x25;
        public int PrevMods = 0;
        public int NextVk = 0x27;
        public int NextMods = 0;
        public int ToggleVk = 0xB3;
        public int ToggleMods = 0;
        public string TargetKind = "";
        public string TargetName = "";
        public string TargetValue = "";
        public string TargetProvider = "";
        public string TargetLabel = "";
        public string TargetIcon = "";
        public string TargetPageTitle = "";
        public bool TargetNativeCapable = false;
        public string TargetTabToken = "";

        public static string FilePath
        {
            get { return Path.Combine(AppCore.DataDir, "config.ini"); }
        }

        public static AppConfig Load()
        {
            AppConfig c = new AppConfig();
            try
            {
                if (!File.Exists(FilePath)) return c;
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int p = raw.IndexOf('=');
                    if (p <= 0) continue;
                    string k = raw.Substring(0, p).Trim();
                    string v = raw.Substring(p + 1);
                    if (k == "enabled") c.Enabled = v.Trim() == "1";
                    else if (k == "prev_vk") int.TryParse(v.Trim(), out c.PrevVk);
                    else if (k == "prev_mods") int.TryParse(v.Trim(), out c.PrevMods);
                    else if (k == "next_vk") int.TryParse(v.Trim(), out c.NextVk);
                    else if (k == "next_mods") int.TryParse(v.Trim(), out c.NextMods);
                    else if (k == "toggle_vk") int.TryParse(v.Trim(), out c.ToggleVk);
                    else if (k == "toggle_mods") int.TryParse(v.Trim(), out c.ToggleMods);
                    else if (k == "target_kind") c.TargetKind = v;
                    else if (k == "target_name") c.TargetName = v;
                    else if (k == "target_value") c.TargetValue = v;
                    else if (k == "target_provider") c.TargetProvider = v;
                    else if (k == "target_label") c.TargetLabel = v;
                    else if (k == "target_icon") c.TargetIcon = v;
                    else if (k == "target_page_title") c.TargetPageTitle = v;
                    else if (k == "target_native_capable") c.TargetNativeCapable = v.Trim() == "1";
                    else if (k == "target_tab_token") c.TargetTabToken = v;
                }
            }
            catch { }
            c.PrevMods &= 15; c.NextMods &= 15; c.ToggleMods &= 15;
            if (!AppCore.IsBindableKey(c.PrevVk)) { c.PrevVk = 0x25; c.PrevMods = 0; }
            if (!AppCore.IsBindableKey(c.NextVk)) { c.NextVk = 0x27; c.NextMods = 0; }
            if (c.ToggleVk == 0 || !AppCore.IsBindableKey(c.ToggleVk)) { c.ToggleVk = 0xB3; c.ToggleMods = 0; }
            // A fresh install never guesses a target or duplicates our own machine's state.
            if (c.PrevVk == c.NextVk && c.PrevMods == c.NextMods)
            {
                c.NextVk = c.PrevVk == 0x27 ? 0x25 : 0x27;
                c.NextMods = 0;
            }
            return c;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppCore.DataDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("version=1");
                sb.AppendLine("enabled=" + (Enabled ? "1" : "0"));
                sb.AppendLine("prev_vk=" + PrevVk);
                sb.AppendLine("prev_mods=" + PrevMods);
                sb.AppendLine("next_vk=" + NextVk);
                sb.AppendLine("next_mods=" + NextMods);
                sb.AppendLine("toggle_vk=" + ToggleVk);
                sb.AppendLine("toggle_mods=" + ToggleMods);
                sb.AppendLine("target_kind=" + TargetKind);
                sb.AppendLine("target_name=" + TargetName);
                sb.AppendLine("target_value=" + TargetValue);
                sb.AppendLine("target_provider=" + TargetProvider);
                sb.AppendLine("target_label=" + TargetLabel);
                sb.AppendLine("target_icon=" + TargetIcon);
                sb.AppendLine("target_page_title=" + TargetPageTitle);
                sb.AppendLine("target_native_capable=" + (TargetNativeCapable ? "1" : "0"));
                sb.AppendLine("target_tab_token=" + TargetTabToken);
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { AppCore.Log("CONFIG_SAVE_FAILED " + ex.Message); }
        }
    }

    static class AppCore
    {
        public const int MOD_CTRL = 1;
        public const int MOD_ALT = 2;
        public const int MOD_SHIFT = 4;
        public const int MOD_WIN = 8;
        public const int BIND_NONE = 0, BIND_PREV = 1, BIND_NEXT = 2, BIND_TOGGLE = 3;

        public static readonly string DataDir = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KEYFLOW_DATA_DIR"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyFlow")
            : Path.GetFullPath(Environment.GetEnvironmentVariable("KEYFLOW_DATA_DIR"));
        public static readonly string LogPath = Path.Combine(DataDir, "keyflow.log");
        public static AppConfig Config;
        public static MainForm Form;

        static int bindingTarget = BIND_NONE;
        static readonly bool[] held = new bool[256];
        static readonly long[] lastDownUtc = new long[256];
        static readonly long[] lastFireUtc = new long[256];
        static readonly BlockingCollection<int> actions = new BlockingCollection<int>(); // 1 prev, 2 next
        static readonly object logLock = new object();
        static HookProc hookProc;
        static IntPtr hookHandle = IntPtr.Zero;
        static Thread worker;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public ulong dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
        const ulong BRIDGE_HOTKEY_TAG = 0x4B46484B; // actions synthesized by our media bridge bypass our own hook

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                lock (logLock)
                {
                    string f = LogPath;
                    if (File.Exists(f) && new FileInfo(f).Length > 1024 * 1024) File.Delete(f);
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + message + "\r\n", new UTF8Encoding(false));
                }
            }
            catch { }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            Directory.CreateDirectory(DataDir);
            Config = AppConfig.Load();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("UI_EXCEPTION " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log("APP_EXCEPTION " + e.ExceptionObject); };

            Form = new MainForm();
            hookProc = HookCallback;
            hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
            if (hookHandle == IntPtr.Zero)
                Log("HOOK_FAILED win32=" + Marshal.GetLastWin32Error());
            else
                Log("STARTED version=1.0.2 hook=ok enabled=" + Config.Enabled);

            worker = new Thread(ActionWorker);
            worker.IsBackground = true;
            worker.Name = "KeyFlowActionWorker";
            worker.Start();
            WebBridge.Start();
            Application.Run(Form);

            actions.CompleteAdding();
            if (hookHandle != IntPtr.Zero) UnhookWindowsHookEx(hookHandle);
            Log("STOPPED");
        }

        public static int ModifiersDown()
        {
            int m = 0;
            if ((GetAsyncKeyState(0x11) & 0x8000) != 0) m |= MOD_CTRL;
            if ((GetAsyncKeyState(0x12) & 0x8000) != 0) m |= MOD_ALT;
            if ((GetAsyncKeyState(0x10) & 0x8000) != 0) m |= MOD_SHIFT;
            if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0) m |= MOD_WIN;
            return m;
        }

        public static bool IsBindableKey(int vk)
        {
            if (vk <= 0 || vk >= 255) return false;
            if (IsModifierKey(vk)) return false;
            // IME / Unicode packet pseudo keys are not physical keyboard keys.
            if (vk == 0xE5 || vk == 0xE7 || vk == 0xE8 || vk == 0xE9 || vk == 0xF0 || vk == 0xFC || vk == 0xFE || vk == 0xFF) return false;
            return true;
        }

        static bool IsModifierKey(int vk)
        {
            return vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C || vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5;
        }

        public static void BeginBinding(int target)
        {
            Interlocked.Exchange(ref bindingTarget, target);
            Log("BIND_WAIT " + BindingName(target));
            if (Form != null) Form.OnBindingChanged();
        }

        public static void CancelBinding()
        {
            Interlocked.Exchange(ref bindingTarget, BIND_NONE);
            if (Form != null) Form.OnBindingChanged();
        }

        public static int BindingTarget { get { return Interlocked.CompareExchange(ref bindingTarget, 0, 0); } }

        static void CompleteBinding(int target, int vk, int mods)
        {
            string label = KeyNames.Display(vk, mods);
            if (target == BIND_PREV)
            {
                if ((Config.NextVk == vk && Config.NextMods == mods) || (Config.ToggleVk == vk && Config.ToggleMods == mods))
                {
                    if (Form != null) Form.ShowToast("这个键已经绑给别的功能了，请换一个", true);
                    Log("BIND_REJECT duplicate");
                    if (Form != null) Form.OnBindingChanged();
                    return;
                }
                Config.PrevVk = vk; Config.PrevMods = mods;
            }
            else if (target == BIND_NEXT)
            {
                if ((Config.PrevVk == vk && Config.PrevMods == mods) || (Config.ToggleVk == vk && Config.ToggleMods == mods))
                {
                    if (Form != null) Form.ShowToast("这个键已经绑给别的功能了，请换一个", true);
                    Log("BIND_REJECT duplicate");
                    if (Form != null) Form.OnBindingChanged();
                    return;
                }
                Config.NextVk = vk; Config.NextMods = mods;
            }
            else
            {
                if ((Config.PrevVk == vk && Config.PrevMods == mods) || (Config.NextVk == vk && Config.NextMods == mods))
                {
                    if (Form != null) Form.ShowToast("这个键已经绑给别的功能了，请换一个", true);
                    Log("BIND_REJECT duplicate");
                    if (Form != null) Form.OnBindingChanged();
                    return;
                }
                Config.ToggleVk = vk; Config.ToggleMods = mods;
            }
            Config.Save();
            Log("BIND_OK " + BindingName(target) + "=" + label);
            if (Form != null)
            {
                Form.OnBindingChanged();
                Form.OnBindingSuccess(target, label);
                Form.ShowToast("绑定成功：" + ActionDisplayName(target) + " = " + label, false);
            }
        }

        public static string BindingName(int target) { return target == BIND_PREV ? "prev" : (target == BIND_NEXT ? "next" : "toggle"); }
        public static string ActionDisplayName(int target) { return target == BIND_PREV ? "上一首" : (target == BIND_NEXT ? "下一首" : "暂停 / 继续"); }

        static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if (k.dwExtraInfo == BRIDGE_HOTKEY_TAG) return CallNextHookEx(hookHandle, nCode, wParam, lParam);
                int vk = (int)k.vkCode;
                int msg = wParam.ToInt32();
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                if (vk >= 0 && vk < 256)
                {
                    if (down)
                    {
                        int bt = Interlocked.CompareExchange(ref bindingTarget, 0, 0);
                        if (bt != BIND_NONE && IsBindableKey(vk))
                        {
                            int expected = Interlocked.Exchange(ref bindingTarget, BIND_NONE);
                            int mods = ModifiersDown();
                            held[vk] = true;
                            lastDownUtc[vk] = DateTime.UtcNow.Ticks;
                            if (Form != null)
                            {
                                try { Form.BeginInvoke(new Action(delegate { CompleteBinding(expected, vk, mods); })); } catch { }
                            }
                            return (IntPtr)1;
                        }
                        if (Config != null && Config.Enabled && !IsModifierKey(vk))
                        {
                            int mods = ModifiersDown();
                            int action = 0;
                            if (vk == Config.PrevVk && mods == Config.PrevMods) action = 1;
                            else if (vk == Config.NextVk && mods == Config.NextMods) action = 2;
                            else if (vk == Config.ToggleVk && mods == Config.ToggleMods) action = 3;
                            if (action != 0)
                            {
                                long nowDown = DateTime.UtcNow.Ticks;
                                // Every OS auto-repeat refreshes this timestamp, even though the event is swallowed.
                                lastDownUtc[vk] = nowDown;
                                if (!held[vk])
                                {
                                    held[vk] = true;
                                    if (nowDown - lastFireUtc[vk] >= TimeSpan.TicksPerMillisecond * 280)
                                    {
                                        lastFireUtc[vk] = nowDown;
                                        try { actions.Add(action); } catch { }
                                    }
                                }
                                // Swallow every auto-repeat while the physical key is still held.
                                return (IntPtr)1;
                            }
                        }
                    }
                    else if (up)
                    {
                        held[vk] = false;
                    }
                }
            }
            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        public static void ReleaseWatchdog()
        {
            // Swallowed key-down events do not update GetAsyncKeyState, so never use it to decide
            // that a held key was released. Instead, every observed repeat refreshes lastDownUtc;
            // only after a long silence (a truly lost key-up) is the latch released.
            long now = DateTime.UtcNow.Ticks;
            long silence = TimeSpan.TicksPerMillisecond * 1500;
            int[] keys = { Config.PrevVk, Config.NextVk, Config.ToggleVk };
            foreach (int vk in keys)
            {
                if (vk <= 0 || vk > 254 || !held[vk]) continue;
                if (now - lastDownUtc[vk] > silence) held[vk] = false;
            }
        }

        public static void SetEnabled(bool value)
        {
            Config.Enabled = value;
            if (!value) Interlocked.Exchange(ref bindingTarget, BIND_NONE);
            Config.Save();
            Log("ENABLED=" + value);
            if (Form != null)
            {
                Form.OnCoreChanged();
                Form.ShowToast(value ? "本体已开启：绑定键开始接管" : "本体已关闭：键盘已恢复原样", false);
            }
        }

        static void ActionWorker()
        {
            foreach (int action in actions.GetConsumingEnumerable())
            {
                if (Form != null) Form.OnActionStarted(action);
                string detail;
                bool ok;
                if (action == 3) ok = MediaBridge.SendToggle(Config.TargetProvider, out detail);
                else ok = MediaBridge.SendAction(action == 2, Config.TargetProvider, out detail);
                Log("ACTION " + (action == 1 ? "prev" : (action == 2 ? "next" : "toggle")) + " result=" + ok + " " + detail);
                if (Form != null)
                {
                    try { Form.BeginInvoke(new Action(delegate { Form.OnActionResult(action, ok, detail); })); } catch { }
                }
            }
        }
    }

    static class KeyNames
    {
        static readonly Dictionary<int, string> known = new Dictionary<int, string>
        {
            {0x08,"Backspace"},{0x09,"Tab"},{0x0D,"Enter"},{0x13,"Pause"},{0x14,"CapsLock"},{0x1B,"Esc"},{0x20,"Space"},
            {0x21,"PageUp"},{0x22,"PageDown"},{0x23,"End"},{0x24,"Home"},{0x25,"←"},{0x26,"↑"},{0x27,"→"},{0x28,"↓"},
            {0x2C,"PrintScreen"},{0x2D,"Insert"},{0x2E,"Delete"},
            {0x5B,"Win"},{0x5D,"Menu"},
            {0x60,"Num0"},{0x61,"Num1"},{0x62,"Num2"},{0x63,"Num3"},{0x64,"Num4"},{0x65,"Num5"},{0x66,"Num6"},{0x67,"Num7"},{0x68,"Num8"},{0x69,"Num9"},
            {0x6A,"Num*"},{0x6B,"Num+"},{0x6D,"Num-"},{0x6E,"Num."},{0x6F,"Num/"},{0x90,"NumLock"},{0x91,"ScrollLock"},
            {0xA6,"BrowserBack"},{0xA7,"BrowserForward"},{0xA8,"BrowserRefresh"},{0xA9,"BrowserStop"},{0xAA,"BrowserSearch"},{0xAB,"BrowserFavorites"},{0xAC,"BrowserHome"},
            {0xAD,"Mute"},{0xAE,"Vol-"},{0xAF,"Vol+"},{0xB0,"下一曲键"},{0xB1,"上一曲键"},{0xB2,"Stop"},{0xB3,"播放/暂停键"},
            {0xBA,";"},{0xBB,"="},{0xBC,","},{0xBD,"-"},{0xBE,"."},{0xBF,"/"},{0xC0,"`"},{0xDB,"["},{0xDC,"\\"},{0xDD,"]"},{0xDE,"'"}
        };
        public static string BaseName(int vk)
        {
            string s;
            if (known.TryGetValue(vk, out s)) return s;
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            return "按键 0x" + vk.ToString("X2");
        }
        public static string Display(int vk, int mods)
        {
            string s = BaseName(vk);
            if ((mods & AppCore.MOD_CTRL) != 0) s = "Ctrl+" + s;
            if ((mods & AppCore.MOD_ALT) != 0) s = "Alt+" + s;
            if ((mods & AppCore.MOD_SHIFT) != 0) s = "Shift+" + s;
            if ((mods & AppCore.MOD_WIN) != 0) s = "Win+" + s;
            return s;
        }
        public static bool IsArrowSymbol(int vk, int mods) { return mods == 0 && vk >= 0x25 && vk <= 0x28; }
    }
}
