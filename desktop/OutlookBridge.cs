using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace MailPolishDesktop
{
    public class OutlookSnapshot
    {
        public bool IsCompose;
        public string HostKind;       // "classic" | "new" | "none"
        public IntPtr EditorHwnd;
        public IntPtr TopHwnd;
        public Rect EditorScreenRect; // 物理像素屏幕坐标
        public bool HasCaretRect;
        public Rect CaretScreenRect;  // 物理像素：当前光标/选区末尾屏幕坐标
        public string Subject;
        public string FullMine;
        public string BodyNoSignature;
        public string Quoted;
        public string SelectedText;
        public string ActiveSentence;
        public string DocKey;
    }

    public class ReplaceOutcome
    {
        public bool Ok;
        public string Message;
    }

    public class SelectionInfo
    {
        public string Text = "";
        public bool HasRect = false;
        public Rect BoundsScreenRect = Rect.Empty; // 物理像素：整个选区（含多行）的外接矩形
    }

    public static class NativeWin32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        public const int VK_LBUTTON = 0x01;
        public const int VK_ESCAPE = 0x1B;
        public const int VK_C_KEY = 0x43;

        public static bool IsEscapeDownOrPressed()
        {
            return (GetAsyncKeyState(VK_ESCAPE) & 0x8001) != 0;
        }

        public static bool IsCtrlDown()
        {
            return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        }

        /// <summary>
        /// 检测是否真实按下了 Ctrl+C（排除 Ctrl+V 粘贴以及网页复制/系统剪贴板历史延迟渲染事件）
        /// </summary>
        public static bool SampleCtrlCPressed(out bool cPressedSinceLast)
        {
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool vDown = (GetAsyncKeyState(VK_V) & 0x8000) != 0;
            short cState = GetAsyncKeyState(VK_C_KEY);
            cPressedSinceLast = (cState & 0x0001) != 0;
            bool cDownOrPressed = (cState & 0x8001) != 0;
            return ctrl && !vDown && cDownOrPressed;
        }

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint VK_RETURN = 0x0D;
        public const uint VK_M = 0x4D;
        public const uint VK_OEM_3 = 0xC0; // Esc 下方波浪键 ` (~)
        public const int WM_HOTKEY = 0x0312;
        public const int WM_CLIPBOARDUPDATE = 0x031D;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL, wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const ushort VK_CONTROL = 0x11;
        public const ushort VK_MENU = 0x12;
        public const ushort VK_LMENU = 0xA4;
        public const ushort VK_RMENU = 0xA5;
        public const ushort VK_V = 0x56;

        public static uint GetLastInputTick()
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref lii) ? lii.dwTime : 0;
        }

        public static bool IsAltOrCtrlDown()
        {
            return (GetAsyncKeyState(VK_MENU) & 0x8000) != 0
                || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        }

        public static bool SendCtrlV()
        {
            // 若用户刚刚通过 Alt+Enter 触发替换，短暂等待 Alt 抬起并显式释放，防止变成 Ctrl+Alt+V
            for (int i = 0; i < 8; i++)
            {
                if ((GetAsyncKeyState(VK_MENU) & 0x8000) == 0) break;
                System.Threading.Thread.Sleep(20);
            }
            var list = new System.Collections.Generic.List<INPUT>();
            if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
            {
                list.Add(MakeKey(VK_LMENU, KEYEVENTF_KEYUP));
                list.Add(MakeKey(VK_RMENU, KEYEVENTF_KEYUP));
                list.Add(MakeKey(VK_MENU, KEYEVENTF_KEYUP));
            }
            list.Add(MakeKey(VK_CONTROL, 0));
            list.Add(MakeKey(VK_V, 0));
            list.Add(MakeKey(VK_V, KEYEVENTF_KEYUP));
            list.Add(MakeKey(VK_CONTROL, KEYEVENTF_KEYUP));
            var inputs = list.ToArray();
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            return sent == inputs.Length;
        }

        private static INPUT MakeKey(ushort vk, uint flags)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION
                {
                    ki = new KEYBDINPUT { wVk = vk, wScan = 0, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero }
                }
            };
        }

        public static string GetWindowClass(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            var sb = new StringBuilder(128);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessNameByPid(uint pid)
        {
            if (pid == 0) return "";
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    return p.ProcessName ?? "";
            }
            catch { return ""; }
        }

        public static Rect ToRect(RECT r)
        {
            return new Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));
        }
    }

    public class OutlookBridge
    {
        private readonly int _ownPid = Process.GetCurrentProcess().Id;

        // 轻量缓存：避免每次轮询查询内核进程表、枚举子窗口或打扰 Outlook COM 线程
        private uint _cachedPid = 0;
        private string _cachedProcName = "";
        private IntPtr _cachedFgForEditor = IntPtr.Zero;
        private IntPtr _cachedEditorHwnd = IntPtr.Zero;
        private DateTime _lastEditorEnum = DateTime.MinValue;
        private dynamic _cachedOutlookApp = null;
        private bool _verifiedComposeForEditor = false;
        private IntPtr _verifiedEditorHwnd = IntPtr.Zero;
        private AutomationElement _cachedNewEditorEl = null;
        private OutlookSnapshot _cached;
        public DateTime LastInternalClipboardWriteUtc = DateTime.MinValue;

        public OutlookSnapshot LastSnapshot { get { return _cached; } }

        public bool IsOwnWindowForeground()
        {
            IntPtr fg = NativeWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            NativeWin32.GetWindowThreadProcessId(fg, out pid);
            return (int)pid == _ownPid;
        }

        public bool IsMouseLeftDown()
        {
            return (NativeWin32.GetAsyncKeyState(NativeWin32.VK_LBUTTON) & 0x8000) != 0;
        }

        /// <summary>
        /// 同时返回左键当前是否按下（isDown）以及自上次采样以来是否发生过按下（wasPressedSinceLast，避免高速双击漏检）
        /// </summary>
        public void SampleMouseLeftState(out bool isDown, out bool wasPressedSinceLast)
        {
            short st = NativeWin32.GetAsyncKeyState(NativeWin32.VK_LBUTTON);
            isDown = (st & 0x8000) != 0;
            wasPressedSinceLast = (st & 0x0001) != 0;
        }

        public Point GetMouseScreenPos()
        {
            NativeWin32.POINT pt;
            if (NativeWin32.GetCursorPos(out pt)) return new Point(pt.X, pt.Y);
            return new Point(0, 0);
        }

        /// <summary>
        /// 仅在用户选词松手后调用一次：严格按当前前台 Outlook 类型读取选区文本与精确屏幕外接框
        /// （修复 Classic/New Outlook 同时运行时误读另一个窗口导致不弹出的问题）
        /// </summary>
        public SelectionInfo ReadCurrentSelectionQuick()
        {
            var info = new SelectionInfo();
            bool preferNew = _cached != null && _cached.HostKind == "new";

            if (!preferNew)
            {
                try
                {
                    dynamic doc;
                    string subject, docKey;
                    if (TryGetActiveWordEditor(out doc, out subject, out docKey))
                    {
                        dynamic sel = doc.Application.Selection;
                        if (sel != null && (int)sel.End > (int)sel.Start)
                        {
                            string t = TextUtil.ToLF((string)(sel.Text ?? "")).Trim();
                            info.Text = t;
                            if (_cached != null) { _cached.SelectedText = t; _cached.Subject = subject ?? _cached.Subject; }
                            try
                            {
                                int l1 = 0, t1 = 0, w1 = 0, h1 = 0;
                                int l2 = 0, t2 = 0, w2 = 0, h2 = 0;
                                doc.ActiveWindow.GetPoint(out l1, out t1, out w1, out h1, doc.Range((int)sel.Start, (int)sel.Start));
                                doc.ActiveWindow.GetPoint(out l2, out t2, out w2, out h2, doc.Range((int)sel.End, (int)sel.End));
                                if (h1 > 0 && h1 < 200)
                                {
                                    int minT = (h2 > 0 && h2 < 200) ? Math.Min(t1, t2) : t1;
                                    int maxB = (h2 > 0 && h2 < 200) ? Math.Max(t1 + h1, t2 + h2) : (t1 + h1);
                                    int minL = (h2 > 0 && h2 < 200) ? Math.Min(l1, l2) : l1;
                                    int maxR = (h2 > 0 && h2 < 200) ? Math.Max(l1 + Math.Max(16, w1), l2 + Math.Max(16, w2)) : (l1 + Math.Max(16, w1));
                                    info.BoundsScreenRect = new Rect(minL, minT, Math.Max(16, maxR - minL), Math.Max(14, maxB - minT));
                                    info.HasRect = true;
                                }
                            }
                            catch { }
                            return info;
                        }
                        if (_cached != null) _cached.SelectedText = "";
                        return info;
                    }
                }
                catch { }
            }

            // New Outlook（olk.exe / WebView2）：优先使用已缓存的编辑区 TextPattern
            try
            {
                TextPattern tp = TryGetNewOutlookTextPattern();
                if (tp != null)
                {
                    var sels = tp.GetSelection();
                    if (sels != null && sels.Length > 0)
                    {
                        string t = TextUtil.ToLF(sels[0].GetText(4000) ?? "").Trim();
                        info.Text = t;
                        if (_cached != null) _cached.SelectedText = t;
                        if (t.Length > 0)
                        {
                            try
                            {
                                var rects = sels[0].GetBoundingRectangles();
                                if (rects != null && rects.Length > 0)
                                {
                                    double minL = double.MaxValue, minT = double.MaxValue;
                                    double maxR = double.MinValue, maxB = double.MinValue;
                                    for (int i = 0; i < rects.Length; i++)
                                    {
                                        var r = rects[i];
                                        if (r.IsEmpty || r.Height <= 0 || r.Height > 400) continue;
                                        if (r.Left < minL) minL = r.Left;
                                        if (r.Top < minT) minT = r.Top;
                                        if (r.Right > maxR) maxR = r.Right;
                                        if (r.Bottom > maxB) maxB = r.Bottom;
                                    }
                                    if (minL < double.MaxValue && maxB > minT)
                                    {
                                        info.BoundsScreenRect = new Rect(minL, minT, Math.Max(16, maxR - minL), Math.Max(14, maxB - minT));
                                        info.HasRect = true;
                                    }
                                }
                            }
                            catch { }
                        }
                        return info;
                    }
                }
                if (_cached != null) _cached.SelectedText = "";
            }
            catch { }
            return info;
        }

        public void RefocusLastOutlook()
        {
            try
            {
                if (_cached != null && _cached.TopHwnd != IntPtr.Zero && NativeWin32.IsWindow(_cached.TopHwnd))
                    NativeWin32.SetForegroundWindow(_cached.TopHwnd);
            }
            catch { }
        }

        private string GetCachedProcessName(uint pid)
        {
            if (pid == _cachedPid && !string.IsNullOrEmpty(_cachedProcName)) return _cachedProcName;
            _cachedPid = pid;
            _cachedProcName = NativeWin32.GetProcessNameByPid(pid);
            return _cachedProcName;
        }

        /// <summary>
        /// 极轻量状态轮询：
        /// - readContent = false 时只做纯 Win32 坐标与光标检测（<0.05ms，绝不调用 Outlook COM，不卡打字！）
        /// - readContent = true 时才通过 COM/UIA 读取邮件正文（仅在切换窗口、停顿检查或用户点击操作时触发）
        /// </summary>
        public OutlookSnapshot Poll(bool readContent)
        {
            IntPtr fg = NativeWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;

            uint pid;
            uint tid = NativeWin32.GetWindowThreadProcessId(fg, out pid);
            if ((int)pid == _ownPid)
            {
                if (_cached != null && _cached.EditorHwnd != IntPtr.Zero && NativeWin32.IsWindowVisible(_cached.TopHwnd) && !NativeWin32.IsIconic(_cached.TopHwnd))
                {
                    NativeWin32.RECT rc;
                    if (NativeWin32.GetWindowRect(_cached.EditorHwnd, out rc) && (rc.Right - rc.Left) > 80)
                        _cached.EditorScreenRect = NativeWin32.ToRect(rc);
                }
                return _cached;
            }

            string proc = GetCachedProcessName(pid);
            if (string.Equals(proc, "OUTLOOK", StringComparison.OrdinalIgnoreCase))
                return PollClassicOutlook(fg, tid, readContent);
            if (string.Equals(proc, "olk", StringComparison.OrdinalIgnoreCase))
                return PollNewOutlook(fg, readContent);
            return null;
        }

        // ---------------------------------------------------------------------
        // Classic Outlook（OUTLOOK.EXE）：纯 Win32 追踪 + 按需 COM 读写
        // ---------------------------------------------------------------------
        private OutlookSnapshot PollClassicOutlook(IntPtr fg, uint tid, bool readContent)
        {
            IntPtr editorHwnd = FindClassicEditorHwndCached(fg, tid);
            if (editorHwnd == IntPtr.Zero) return null;

            NativeWin32.RECT edRect;
            if (!NativeWin32.GetWindowRect(editorHwnd, out edRect) || (edRect.Right - edRect.Left) < 120 || (edRect.Bottom - edRect.Top) < 60)
                return null;

            Rect caretRect;
            bool hasCaret = TryGetWin32CaretScreenRect(tid, editorHwnd, out caretRect);

            // 新出现的编辑窗口只需做一次 COM 校验确认是写邮件而非只读预览；之后非 readContent 时完全跳过 COM！
            bool editorChanged = _verifiedEditorHwnd != editorHwnd;
            if (!readContent && !editorChanged)
            {
                if (!_verifiedComposeForEditor) return null;
                if (_cached != null && _cached.EditorHwnd == editorHwnd)
                {
                    _cached.EditorScreenRect = NativeWin32.ToRect(edRect);
                    _cached.TopHwnd = fg;
                    if (hasCaret)
                    {
                        _cached.HasCaretRect = true;
                        _cached.CaretScreenRect = caretRect;
                    }
                    return _cached;
                }
            }

            var snap = ReadClassicCom(fg, editorHwnd, NativeWin32.ToRect(edRect), hasCaret, caretRect);
            _verifiedEditorHwnd = editorHwnd;
            _verifiedComposeForEditor = (snap != null && snap.IsCompose);
            if (_verifiedComposeForEditor)
            {
                _cached = snap;
                return snap;
            }
            return null;
        }

        private IntPtr FindClassicEditorHwndCached(IntPtr fg, uint tid)
        {
            var gti = new NativeWin32.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeWin32.GUITHREADINFO)) };
            if (NativeWin32.GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero)
            {
                if (gti.hwndFocus == _cachedEditorHwnd && NativeWin32.IsWindowVisible(_cachedEditorHwnd))
                    return _cachedEditorHwnd;
                if (NativeWin32.GetWindowClass(gti.hwndFocus) == "_WwG")
                {
                    _cachedFgForEditor = fg;
                    _cachedEditorHwnd = gti.hwndFocus;
                    return _cachedEditorHwnd;
                }
            }

            if (fg == _cachedFgForEditor && _cachedEditorHwnd != IntPtr.Zero && NativeWin32.IsWindowVisible(_cachedEditorHwnd))
                return _cachedEditorHwnd;

            // 限流 EnumChildWindows：最多每 800ms 枚举一次
            if (fg == _cachedFgForEditor && (DateTime.UtcNow - _lastEditorEnum).TotalMilliseconds < 800)
                return _cachedEditorHwnd;

            _lastEditorEnum = DateTime.UtcNow;
            _cachedFgForEditor = fg;
            IntPtr best = IntPtr.Zero;
            int bestArea = 0;
            NativeWin32.EnumChildWindows(fg, (child, lp) =>
            {
                if (!NativeWin32.IsWindowVisible(child)) return true;
                if (NativeWin32.GetWindowClass(child) == "_WwG")
                {
                    NativeWin32.RECT r;
                    if (NativeWin32.GetWindowRect(child, out r))
                    {
                        int area = Math.Max(0, r.Right - r.Left) * Math.Max(0, r.Bottom - r.Top);
                        if (area > bestArea) { bestArea = area; best = child; }
                    }
                }
                return true;
            }, IntPtr.Zero);
            _cachedEditorHwnd = best;
            return best;
        }

        private static bool TryGetWin32CaretScreenRect(uint tid, IntPtr editorHwnd, out Rect screenRect)
        {
            screenRect = Rect.Empty;
            var gti = new NativeWin32.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeWin32.GUITHREADINFO)) };
            if (!NativeWin32.GetGUIThreadInfo(tid, ref gti)) return false;
            IntPtr caretHwnd = gti.hwndCaret != IntPtr.Zero ? gti.hwndCaret : gti.hwndFocus;
            if (caretHwnd == IntPtr.Zero) return false;
            if (caretHwnd != editorHwnd && NativeWin32.GetWindowClass(caretHwnd) != "_WwG") return false;

            int ch = gti.rcCaret.Bottom - gti.rcCaret.Top;
            if (ch <= 0 || ch > 200) return false;

            var p1 = new NativeWin32.POINT { X = gti.rcCaret.Left, Y = gti.rcCaret.Top };
            var p2 = new NativeWin32.POINT { X = gti.rcCaret.Right, Y = gti.rcCaret.Bottom };
            if (!NativeWin32.ClientToScreen(caretHwnd, ref p1) || !NativeWin32.ClientToScreen(caretHwnd, ref p2)) return false;

            NativeWin32.RECT ed;
            if (NativeWin32.GetWindowRect(editorHwnd, out ed))
            {
                if (p1.X < ed.Left - 8 || p2.X > ed.Right + 8 || p2.Y < ed.Top - 8 || p1.Y > ed.Bottom + 8)
                    return false;
            }
            screenRect = new Rect(p1.X, p1.Y, Math.Max(2, p2.X - p1.X), Math.Max(14, p2.Y - p1.Y));
            return true;
        }

        private static bool TryGetWordSelectionEndScreenRect(dynamic doc, Rect edRect, out Rect screenRect)
        {
            screenRect = Rect.Empty;
            try
            {
                dynamic sel = doc.Application.Selection;
                if (sel == null) return false;
                int endPos = (int)sel.End;
                dynamic endRange = doc.Range(endPos, endPos);
                int left = 0, top = 0, width = 0, height = 0;
                doc.ActiveWindow.GetPoint(out left, out top, out width, out height, endRange);
                if (height <= 0 || height > 200) return false;
                if (left < edRect.Left - 8 || left > edRect.Right + 8 || top < edRect.Top - 8 || top > edRect.Bottom + 8)
                    return false;
                screenRect = new Rect(left, top, Math.Max(2, width), Math.Max(14, height));
                return true;
            }
            catch { return false; }
        }

        private dynamic GetOutlookApp()
        {
            if (_cachedOutlookApp != null)
            {
                try
                {
                    var _ = _cachedOutlookApp.Version;
                    return _cachedOutlookApp;
                }
                catch { _cachedOutlookApp = null; }
            }
            try
            {
                _cachedOutlookApp = Marshal.GetActiveObject("Outlook.Application");
                return _cachedOutlookApp;
            }
            catch { return null; }
        }

        private bool TryGetActiveWordEditor(out dynamic doc, out string subject, out string docKey)
        {
            doc = null;
            subject = "";
            docKey = "";
            try
            {
                dynamic app = GetOutlookApp();
                if (app == null) return false;
                dynamic activeWin = app.ActiveWindow();
                if (activeWin == null) return false;

                int winClass = 0;
                try { winClass = (int)activeWin.Class; } catch { }

                if (winClass == 35) // olInspector
                {
                    dynamic item = activeWin.CurrentItem;
                    if (item == null) return false;
                    bool sent = false;
                    try { sent = (bool)item.Sent; } catch { }
                    if (sent) return false;
                    try { subject = (string)(item.Subject ?? ""); } catch { }
                    doc = activeWin.WordEditor;
                    if (doc == null) return false;
                    try { docKey = "insp:" + (activeWin.Caption ?? ""); } catch { docKey = "insp"; }
                    return true;
                }
                if (winClass == 34) // olExplorer
                {
                    dynamic inlineItem = null;
                    try { inlineItem = activeWin.ActiveInlineResponse; } catch { }
                    if (inlineItem == null) return false;
                    try { subject = (string)(inlineItem.Subject ?? ""); } catch { }
                    try { doc = activeWin.ActiveInlineResponseWordEditor; } catch { }
                    if (doc == null) return false;
                    docKey = "inline:" + subject;
                    return true;
                }
                return false;
            }
            catch
            {
                _cachedOutlookApp = null;
                return false;
            }
        }

        private OutlookSnapshot ReadClassicCom(IntPtr fg, IntPtr editorHwnd, Rect edRect, bool hasCaret, Rect caretRect)
        {
            dynamic doc;
            string subject;
            string docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey)) return null;

            try
            {
                if (!hasCaret)
                {
                    Rect comCaret;
                    if (TryGetWordSelectionEndScreenRect(doc, edRect, out comCaret))
                    {
                        hasCaret = true;
                        caretRect = comCaret;
                    }
                }
                string raw = "";
                try { raw = (string)(doc.Content.Text ?? ""); } catch { }
                var parts = TextUtil.SplitEmail(raw);
                string bodyNoSig = TextUtil.StripSignature(parts.Mine);

                string selText = "";
                try
                {
                    dynamic sel = doc.Application.Selection;
                    if (sel != null && (int)sel.End > (int)sel.Start)
                        selText = TextUtil.ToLF((string)(sel.Text ?? "")).Trim();
                }
                catch { }

                return new OutlookSnapshot
                {
                    IsCompose = true,
                    HostKind = "classic",
                    EditorHwnd = editorHwnd,
                    TopHwnd = fg,
                    EditorScreenRect = edRect,
                    HasCaretRect = hasCaret,
                    CaretScreenRect = hasCaret ? caretRect : Rect.Empty,
                    Subject = subject ?? "",
                    FullMine = parts.Mine ?? "",
                    BodyNoSignature = bodyNoSig ?? "",
                    Quoted = parts.Quoted ?? "",
                    SelectedText = selText ?? "",
                    ActiveSentence = "",
                    DocKey = docKey + "|" + editorHwnd.ToInt64()
                };
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------------
        // New Outlook（olk.exe）UIAutomation
        // ---------------------------------------------------------------------
        private static AutomationElement FindNewOutlookBodyElement(AutomationElement start)
        {
            var cur = start;
            for (int depth = 0; cur != null && depth < 5; depth++)
            {
                try
                {
                    var ct = cur.Current.ControlType;
                    if (ct == ControlType.Document || ct == ControlType.Edit)
                    {
                        var r = cur.Current.BoundingRectangle;
                        if (!r.IsEmpty && r.Width >= 160 && r.Height >= 60)
                        {
                            object tpObj;
                            if (cur.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                                return cur;
                        }
                    }
                    cur = TreeWalker.ControlViewWalker.GetParent(cur);
                }
                catch { break; }
            }
            return null;
        }

        private OutlookSnapshot PollNewOutlook(IntPtr fg, bool readContent)
        {
            try
            {
                AutomationElement fgEl = null;
                try { fgEl = AutomationElement.FocusedElement; } catch { }
                AutomationElement el = FindNewOutlookBodyElement(fgEl);
                bool focusedIsBody = el != null;
                if (!focusedIsBody)
                {
                    if (_cachedNewEditorEl != null && _cached != null && _cached.TopHwnd == fg)
                        el = _cachedNewEditorEl;
                    else
                        return _cached != null && _cached.TopHwnd == fg ? _cached : null;
                }

                object vpObj;
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                {
                    if (((ValuePattern)vpObj).Current.IsReadOnly) return null;
                }

                var br = el.Current.BoundingRectangle;
                if (br.IsEmpty || br.Width < 160 || br.Height < 60)
                {
                    if (_cached != null && _cached.TopHwnd == fg && !_cached.EditorScreenRect.IsEmpty)
                        br = _cached.EditorScreenRect;
                    else
                        return null;
                }

                string full = _cached != null ? _cached.FullMine : "";
                string sel = "";
                bool hasCaret = false;
                Rect caretRect = Rect.Empty;
                object tpObj;
                if (el.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                {
                    var tp = (TextPattern)tpObj;
                    if (focusedIsBody) _cachedNewEditorEl = el;
                    if (readContent || _cached == null)
                    {
                        try { full = tp.DocumentRange.GetText(16000) ?? ""; } catch { }
                    }
                    try
                    {
                        var sels = tp.GetSelection();
                        if (sels != null && sels.Length > 0)
                        {
                            if (readContent) sel = (sels[0].GetText(6000) ?? "").Trim();
                            var rects = sels[0].GetBoundingRectangles();
                            if (rects != null && rects.Length > 0)
                            {
                                var lastR = rects[rects.Length - 1];
                                if (!lastR.IsEmpty && lastR.Height > 0 && lastR.Height < 200)
                                {
                                    hasCaret = true;
                                    caretRect = new Rect(lastR.Right, lastR.Top, 2, Math.Max(14, lastR.Height));
                                }
                            }
                        }
                    }
                    catch { }
                }

                var parts = TextUtil.SplitEmail(full);
                var snap = new OutlookSnapshot
                {
                    IsCompose = true,
                    HostKind = "new",
                    EditorHwnd = fg,
                    TopHwnd = fg,
                    EditorScreenRect = br,
                    HasCaretRect = hasCaret,
                    CaretScreenRect = caretRect,
                    Subject = "",
                    FullMine = parts.Mine,
                    BodyNoSignature = TextUtil.StripSignature(parts.Mine),
                    Quoted = parts.Quoted,
                    SelectedText = sel,
                    ActiveSentence = "",
                    DocKey = "new:" + fg.ToInt64()
                };
                _cached = snap;
                return snap;
            }
            catch
            {
                // WebView2 UIA 偶尔出现单帧瞬时异常时保留缓存快照，避免误判“离开 Outlook”把划词条闪退
                if (_cached != null && _cached.HostKind == "new" && _cached.TopHwnd == fg && NativeWin32.IsWindowVisible(fg))
                    return _cached;
                return null;
            }
        }

        // ---------------------------------------------------------------------
        // 原地替换（支持 Classic Outlook COM 保留格式 + 原生 Ctrl+Z 撤销）
        // ---------------------------------------------------------------------
        public ReplaceOutcome ReplaceSentence(string original, string replacement)
        {
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(replacement))
                return new ReplaceOutcome { Ok = false, Message = "没有可替换的文字。" };

            // 严格按当前绑定的宿主路由，避免 Classic Outlook 与 New Outlook 同时运行时写错窗口
            if (_cached != null && _cached.HostKind == "new")
                return ReplaceInNewOutlook(original, replacement, false, false);

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
            {
                if (_cached != null && _cached.TopHwnd != IntPtr.Zero && NativeWin32.GetProcessNameByPid(GetPid(_cached.TopHwnd)).Equals("olk", StringComparison.OrdinalIgnoreCase))
                    return ReplaceInNewOutlook(original, replacement, false, false);
                return new ReplaceOutcome { Ok = false, Message = "未检测到正在编辑的 Outlook 邮件，可点击复制粘贴。" };
            }

            try
            {
                dynamic wordApp = doc.Application;
                string wordRepl = TextUtil.ToLF(replacement).Trim().Replace("\n", "\r");

                try
                {
                    dynamic sel = wordApp.Selection;
                    if (sel != null && (int)sel.End > (int)sel.Start)
                    {
                        string selTxt = TextUtil.ToLF((string)(sel.Text ?? ""));
                        if (TextUtil.Normalize(selTxt) == TextUtil.Normalize(original))
                        {
                            sel.Text = wordRepl;
                            return new ReplaceOutcome { Ok = true, Message = "已替换（Outlook 按 Ctrl+Z 可撤销）" };
                        }
                    }
                }
                catch { }

                string fullRaw = (string)(doc.Content.Text ?? "");
                var parts = TextUtil.SplitEmail(fullRaw);
                int mineLimit = Math.Min((int)doc.Content.End, parts.MineEndOffset + 40);
                dynamic searchRange = doc.Range(0, Math.Max(0, mineLimit));

                dynamic foundRange = FindRangeInWord(doc, searchRange, original);
                if (foundRange == null)
                    return new ReplaceOutcome { Ok = false, Message = "未定位到该句（可能刚修改过），请先选中再替换或直接复制。" };

                StartUndo(wordApp, "MailPolish 替换");
                try { foundRange.Text = wordRepl; }
                finally { EndUndo(wordApp); }

                return new ReplaceOutcome { Ok = true, Message = "已原地替换（Outlook 按 Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "替换失败：" + ex.Message };
            }
        }

        public ReplaceOutcome ReplaceSelectionOrDraft(string newText, bool preferWholeDraft)
        {
            if (string.IsNullOrWhiteSpace(newText))
                return new ReplaceOutcome { Ok = false, Message = "替换内容为空。" };

            if (_cached != null && _cached.HostKind == "new")
                return ReplaceInNewOutlook(preferWholeDraft ? _cached.BodyNoSignature : _cached.SelectedText, newText, preferWholeDraft, false);

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
                return new ReplaceOutcome { Ok = false, Message = "未检测到正在编辑的 Outlook 邮件，请点击「复制」粘贴。" };

            try
            {
                dynamic wordApp = doc.Application;
                string cleanWord = TextUtil.ToLF(newText).Trim().Replace("\n", "\r");

                dynamic sel = wordApp.Selection;
                bool hasSelection = false;
                try { hasSelection = sel != null && (int)sel.End > (int)sel.Start; } catch { }

                if (!preferWholeDraft && hasSelection)
                {
                    StartUndo(wordApp, "MailPolish 改写");
                    try { sel.Text = cleanWord; }
                    finally { EndUndo(wordApp); }
                    return new ReplaceOutcome { Ok = true, Message = "已替换选中内容（Ctrl+Z 可撤销）" };
                }

                string raw = (string)(doc.Content.Text ?? "");
                var parts = TextUtil.SplitEmail(raw);
                string mine = parts.Mine;
                string bodyNoSig = TextUtil.StripSignature(mine);
                int sigIdx = TextUtil.FindSignatureStart(mine);

                // 优先精确锁定「用户回复正文本身」的首尾范围 [rHead.Start, rTail.End]：
                // 绝不触碰回复之后的空行、签名上方的横线分割线（____ / <hr> / 段落边框）、签名及下方历史邮件！
                dynamic replaceRange = null;
                if (!string.IsNullOrWhiteSpace(bodyNoSig))
                {
                    int mineScopeEnd = Math.Min((int)doc.Content.End, parts.MineEndOffset + 40);
                    dynamic mineScope = doc.Range(0, Math.Max(0, mineScopeEnd));
                    replaceRange = FindSpanInWord(doc, mineScope, bodyNoSig);
                }

                if (replaceRange != null)
                {
                    StartUndo(wordApp, "MailPolish 整封改写");
                    try { replaceRange.Text = cleanWord; }
                    finally { EndUndo(wordApp); }
                    return new ReplaceOutcome { Ok = true, Message = "已替换回复正文（分割线、签名与历史邮件原样保留，Ctrl+Z 可撤销）" };
                }

                // 兜底：若正文为空或首尾定位失败，退回到签名前边界（含分割线之前）
                int targetEnd = -1;
                if (sigIdx >= 0)
                {
                    string sigLine = FirstNonEmptyLine(mine.Substring(sigIdx));
                    if (!string.IsNullOrEmpty(sigLine))
                    {
                        dynamic sigRange = FindRangeInWord(doc, doc.Range(0, doc.Content.End), sigLine);
                        if (sigRange != null) targetEnd = (int)sigRange.Start;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(parts.Quoted))
                {
                    string qLine = FirstNonEmptyLine(parts.Quoted);
                    if (!string.IsNullOrEmpty(qLine))
                    {
                        dynamic qRange = FindRangeInWord(doc, doc.Range(0, doc.Content.End), qLine);
                        if (qRange != null) targetEnd = (int)qRange.Start;
                    }
                }

                bool appendBlankLine = false;
                if (targetEnd > 0)
                {
                    replaceRange = doc.Range(0, targetEnd);
                    appendBlankLine = true;
                }
                else if (sigIdx < 0 && string.IsNullOrWhiteSpace(parts.Quoted))
                {
                    int end = Math.Max(0, (int)doc.Content.End - 1);
                    replaceRange = doc.Range(0, end);
                }
                else if (hasSelection)
                {
                    replaceRange = sel.Range;
                }
                else
                {
                    return new ReplaceOutcome { Ok = false, Message = "检测到签名/历史引用且未能安全定位边界，请先选中您写的正文再点替换，或直接点「复制」。" };
                }

                StartUndo(wordApp, "MailPolish 整封改写");
                try { replaceRange.Text = appendBlankLine ? (cleanWord + "\r\r") : cleanWord; }
                finally { EndUndo(wordApp); }

                return new ReplaceOutcome { Ok = true, Message = "已替换正文（签名与历史邮件原样保留，Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "写入 Outlook 失败：" + ex.Message };
            }
        }

        /// <summary>
        /// 仅替换当前选中的文字片段（若选区已丢失则精确回退匹配 expectedOriginal，绝不覆盖整封邮件）
        /// </summary>
        public ReplaceOutcome ReplaceSelectionOrOriginal(string expectedOriginal, string replacement)
        {
            if (string.IsNullOrWhiteSpace(replacement))
                return new ReplaceOutcome { Ok = false, Message = "替换内容为空。" };

            if (_cached != null && _cached.HostKind == "new")
                return ReplaceInNewOutlook(expectedOriginal, replacement, false, false);

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
                return new ReplaceOutcome { Ok = false, Message = "未检测到正在编辑的 Outlook 邮件，请点复制粘贴。" };

            try
            {
                dynamic wordApp = doc.Application;
                string cleanWord = TextUtil.ToLF(replacement).Trim().Replace("\n", "\r");
                dynamic sel = wordApp.Selection;
                if (sel != null && (int)sel.End > (int)sel.Start)
                {
                    StartUndo(wordApp, "MailPolish 划词改写");
                    try { sel.Text = cleanWord; }
                    finally { EndUndo(wordApp); }
                    return new ReplaceOutcome { Ok = true, Message = "已替换选中内容（Ctrl+Z 可撤销）" };
                }
            }
            catch { }

            return ReplaceSentence(expectedOriginal, replacement);
        }

        public ReplaceOutcome InsertAtCursor(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new ReplaceOutcome { Ok = false, Message = "内容为空。" };

            if (_cached != null && _cached.HostKind == "new")
                return ReplaceInNewOutlook("", text, false, true);

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
                return new ReplaceOutcome { Ok = false, Message = "请先在 Outlook 打开新建/回复邮件窗口，或直接点击「复制」。" };

            try
            {
                dynamic wordApp = doc.Application;
                string cleanWord = TextUtil.ToLF(text).Trim().Replace("\n", "\r");
                StartUndo(wordApp, "MailPolish 插入英文");
                try
                {
                    wordApp.Selection.Text = cleanWord;
                    wordApp.Selection.Collapse(0);
                }
                finally { EndUndo(wordApp); }
                return new ReplaceOutcome { Ok = true, Message = "已插入 Outlook 光标处（Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "插入失败：" + ex.Message };
            }
        }

        private static uint GetPid(IntPtr hwnd)
        {
            uint pid;
            NativeWin32.GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        // ---------------------------------------------------------------------
        // New Outlook（olk.exe / WebView2）原地替换：UIA TextPattern 定位选区 + 安全剪贴板 Ctrl+V
        // ---------------------------------------------------------------------
        private ReplaceOutcome ReplaceInNewOutlook(string original, string replacement, bool wholeDraft, bool isInsert)
        {
            if (_cached == null || _cached.TopHwnd == IntPtr.Zero || !NativeWin32.IsWindow(_cached.TopHwnd))
                return new ReplaceOutcome { Ok = false, Message = "未检测到 New Outlook 窗口，请点复制粘贴。" };

            try
            {
                // 1) 把焦点交还 New Outlook 编辑框
                NativeWin32.SetForegroundWindow(_cached.TopHwnd);
                try { if (_cachedNewEditorEl != null) _cachedNewEditorEl.SetFocus(); } catch { }
                System.Threading.Thread.Sleep(75);

                // 2) 通过 UIA TextPattern 确认或自动选中要替换的精确范围（保留签名与下方往来邮件）
                if (!isInsert)
                {
                    TextPattern tp = TryGetNewOutlookTextPattern();
                    if (tp != null)
                    {
                        bool selectionReady = false;
                        try
                        {
                            var sels = tp.GetSelection();
                            if (sels != null && sels.Length > 0)
                            {
                                string selTxt = (sels[0].GetText(6000) ?? "").Trim();
                                if (!wholeDraft && selTxt.Length > 0)
                                {
                                    // 已有选区：若原文为空（划词改写）或与原文匹配，直接替换当前选区
                                    if (string.IsNullOrWhiteSpace(original) || TextUtil.Normalize(selTxt) == TextUtil.Normalize(original))
                                        selectionReady = true;
                                }
                            }
                        }
                        catch { }

                        if (!selectionReady)
                        {
                            string target = wholeDraft ? (_cached.BodyNoSignature ?? "") : (original ?? "");
                            var found = FindRangeInUia(tp, target);
                            if (found == null && wholeDraft)
                            {
                                try
                                {
                                    string liveFull = tp.DocumentRange.GetText(16000) ?? "";
                                    string liveBody = TextUtil.StripSignature(TextUtil.SplitEmail(liveFull).Mine);
                                    if (!string.IsNullOrWhiteSpace(liveBody))
                                        found = FindRangeInUia(tp, liveBody);
                                }
                                catch { }
                            }
                            if (found != null)
                            {
                                found.Select();
                                System.Threading.Thread.Sleep(55);
                                selectionReady = true;
                            }
                            else if (!wholeDraft)
                            {
                                // 兜底：若用户仍保持着非空选区，直接替换该选区
                                try
                                {
                                    var sels2 = tp.GetSelection();
                                    if (sels2 != null && sels2.Length > 0 && !string.IsNullOrWhiteSpace(sels2[0].GetText(4000)))
                                        selectionReady = true;
                                }
                                catch { }
                            }
                        }

                        if (!selectionReady)
                            return new ReplaceOutcome { Ok = false, Message = "请先在 New Outlook 中选中要替换的文字再点「替换」，或点「复制」粘贴。" };
                    }
                }

                // 3) 安全写入剪贴板并发送 Ctrl+V（280ms 后异步恢复用户原有剪贴板）
                bool hadPrevText = false;
                string prevClip = null;
                try
                {
                    if (Clipboard.ContainsText()) { prevClip = Clipboard.GetText(); hadPrevText = true; }
                }
                catch { }

                string cleanRepl = TextUtil.ToLF(replacement).Trim().Replace("\n", "\r\n");
                LastInternalClipboardWriteUtc = DateTime.UtcNow;
                Clipboard.SetText(cleanRepl);
                System.Threading.Thread.Sleep(35);

                bool sent = NativeWin32.SendCtrlV();
                if (!sent)
                    return new ReplaceOutcome { Ok = false, Message = "发送粘贴指令失败，已复制到剪贴板，请直接按 Ctrl+V。" };

                if (hadPrevText && prevClip != null)
                {
                    string restoreText = prevClip;
                    var disp = Application.Current != null ? Application.Current.Dispatcher : null;
                    System.Threading.Tasks.Task.Delay(300).ContinueWith(_ =>
                    {
                        if (disp != null) disp.BeginInvoke((Action)(() => { try { LastInternalClipboardWriteUtc = DateTime.UtcNow; Clipboard.SetText(restoreText); } catch { } }));
                    });
                }

                return new ReplaceOutcome { Ok = true, Message = "已替换（New Outlook 中按 Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "替换失败：" + ex.Message };
            }
        }

        private TextPattern TryGetNewOutlookTextPattern()
        {
            object tpObj;
            // 优先使用当前真正拥有焦点的正文编辑框，避免切换邮件或点击主题栏后读到旧元素
            try
            {
                var fgEl = AutomationElement.FocusedElement;
                var bodyEl = FindNewOutlookBodyElement(fgEl);
                if (bodyEl != null && bodyEl.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                {
                    _cachedNewEditorEl = bodyEl;
                    return (TextPattern)tpObj;
                }
            }
            catch { }
            try
            {
                if (_cachedNewEditorEl != null && _cachedNewEditorEl.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                    return (TextPattern)tpObj;
            }
            catch { }
            return null;
        }

        private static TextPatternRange FindRangeInUia(TextPattern tp, string target)
        {
            string clean = TextUtil.ToLF(target).Trim();
            if (clean.Length == 0) return null;
            try
            {
                var doc = tp.DocumentRange;
                // 1) 完整文本直接从文档顶部顺序查找（始终先命中用户写的新回复，不会命中下方引用邮件）
                var r = doc.FindText(clean, false, true);
                if (r != null) return r;
                if (clean.IndexOf('\'') >= 0)
                {
                    r = doc.FindText(clean.Replace("'", "’"), false, true);
                    if (r != null) return r;
                }
                // 2) 多行或空白差异：从顶部找首行锚点，再从首行之后找末行锚点，拼接出精确回复范围（绝不越界到签名或引用邮件）
                var lines = clean.Split('\n');
                string first = "";
                string last = "";
                for (int i = 0; i < lines.Length; i++)
                {
                    string t = lines[i].Trim();
                    if (t.Length > 0) { if (first.Length == 0) first = t; last = t; }
                }
                if (first.Length >= 2)
                {
                    string head = first.Length > 60 ? first.Substring(0, 60) : first;
                    var rHead = doc.FindText(head, false, true);
                    if (rHead != null)
                    {
                        if (first == last && first.Length <= 60) return rHead;
                        var searchAfterHead = doc.Clone();
                        searchAfterHead.MoveEndpointByRange(TextPatternRangeEndpoint.Start, rHead, TextPatternRangeEndpoint.Start);
                        string tail = last.Length > 60 ? last.Substring(last.Length - 60) : last;
                        var rTail = searchAfterHead.FindText(tail, false, true);
                        if (rTail != null)
                        {
                            var span = rHead.Clone();
                            span.MoveEndpointByRange(TextPatternRangeEndpoint.End, rTail, TextPatternRangeEndpoint.End);
                            return span;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string FirstNonEmptyLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var lines = TextUtil.ToLF(s).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length >= 2) return t.Length > 180 ? t.Substring(0, 180) : t;
            }
            return "";
        }

        private static dynamic FindRangeInWord(dynamic doc, dynamic scopeRange, string target)
        {
            string clean = TextUtil.ToLF(target).Trim();
            if (clean.Length == 0) return null;

            if (clean.Length <= 220)
            {
                dynamic r = doc.Range(scopeRange.Start, scopeRange.End);
                dynamic f = r.Find;
                f.ClearFormatting(); f.Forward = true; f.Wrap = 0; f.MatchCase = false; f.MatchWholeWord = false; f.MatchWildcards = false;
                f.Text = clean.Replace("\n", "^p");
                if ((bool)f.Execute()) return r;
                r = doc.Range(scopeRange.Start, scopeRange.End);
                f = r.Find;
                f.ClearFormatting(); f.Forward = true; f.Wrap = 0; f.MatchCase = false; f.MatchWholeWord = false; f.MatchWildcards = false;
                f.Text = clean.Replace("'", "’").Replace("\n", "^p");
                if ((bool)f.Execute()) return r;
                return null;
            }

            string head = clean.Substring(0, 100);
            string tail = clean.Substring(clean.Length - 100);
            dynamic rHead = FindRangeInWord(doc, scopeRange, head);
            if (rHead == null) return null;
            dynamic restScope = doc.Range(rHead.Start, scopeRange.End);
            dynamic rTail = FindRangeInWord(doc, restScope, tail);
            if (rTail == null || (int)rTail.End < (int)rHead.Start) return null;
            return doc.Range(rHead.Start, rTail.End);
        }

        /// <summary>
        /// 精确锁定多行/单行回复正文本身的首尾 Range，完全保留末尾空行、分割线（____ / <hr> / 段落边框）和签名。
        /// </summary>
        private static dynamic FindSpanInWord(dynamic doc, dynamic scopeRange, string bodyText)
        {
            string clean = TextUtil.ToLF(bodyText).Trim();
            if (clean.Length == 0) return null;
            var lines = clean.Split('\n');
            string first = "";
            string last = "";
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length > 0) { if (first.Length == 0) first = t; last = t; }
            }
            if (first.Length == 0) return null;
            if (first == last) return FindRangeInWord(doc, scopeRange, first);

            string headAnchor = first.Length > 100 ? first.Substring(0, 100) : first;
            string tailAnchor = last.Length > 100 ? last.Substring(last.Length - 100) : last;
            dynamic rHead = FindRangeInWord(doc, scopeRange, headAnchor);
            if (rHead == null) return null;
            dynamic afterHead = doc.Range(rHead.Start, scopeRange.End);
            dynamic rTail = FindRangeInWord(doc, afterHead, tailAnchor);
            if (rTail == null || (int)rTail.End < (int)rHead.Start) return null;
            return doc.Range(rHead.Start, rTail.End);
        }

        private static void StartUndo(dynamic wordApp, string name)
        {
            try { wordApp.UndoRecord.StartCustomRecord(name); } catch { }
        }

        private static void EndUndo(dynamic wordApp)
        {
            try { wordApp.UndoRecord.EndCustomRecord(); } catch { }
        }
    }
}
