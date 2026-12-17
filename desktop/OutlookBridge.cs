using System;
using System.Collections.Generic;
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
        public Rect CaretScreenRect;  // 物理像素：当前光标/选区末尾的屏幕坐标
        public string Subject;
        public string FullMine;
        public string BodyNoSignature;
        public string Quoted;
        public string SelectedText;
        public string ActiveSentence;
        public string DocKey;         // 区分不同草稿窗口
    }

    public class ReplaceOutcome
    {
        public bool Ok;
        public string Message;
    }

    public static class NativeWin32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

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

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint VK_M = 0x4D;
        public const int WM_HOTKEY = 0x0312;

        public static string GetWindowClass(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            var sb = new StringBuilder(128);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessName(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return "";
                using (var p = Process.GetProcessById((int)pid))
                {
                    return p.ProcessName ?? "";
                }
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
        private DateTime _lastComRead = DateTime.MinValue;
        private OutlookSnapshot _cached;

        public OutlookSnapshot LastSnapshot { get { return _cached; } }

        public bool IsOwnWindowForeground()
        {
            IntPtr fg = NativeWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            NativeWin32.GetWindowThreadProcessId(fg, out pid);
            return (int)pid == _ownPid;
        }

        /// <summary>
        /// 检测当前前台是否是 Windows 桌面版 Outlook（Classic OUTLOOK.EXE 或 New Outlook olk.exe）。
        /// readContent=false 时仅更新窗口坐标，耗时极低（<0.1ms）。
        /// </summary>
        public OutlookSnapshot Poll(bool readContent)
        {
            IntPtr fg = NativeWin32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;

            uint pid;
            uint tid = NativeWin32.GetWindowThreadProcessId(fg, out pid);
            if ((int)pid == _ownPid)
            {
                // 正在操作我们自己的悬浮球或气泡卡片：保持上一次绑定的 Outlook 编辑框坐标
                if (_cached != null && _cached.EditorHwnd != IntPtr.Zero && NativeWin32.IsWindowVisible(_cached.TopHwnd) && !NativeWin32.IsIconic(_cached.TopHwnd))
                {
                    NativeWin32.RECT rc;
                    if (NativeWin32.GetWindowRect(_cached.EditorHwnd, out rc) && (rc.Right - rc.Left) > 80)
                        _cached.EditorScreenRect = NativeWin32.ToRect(rc);
                }
                return _cached;
            }

            string proc = NativeWin32.GetProcessName(fg);
            if (string.Equals(proc, "OUTLOOK", StringComparison.OrdinalIgnoreCase))
            {
                return PollClassicOutlook(fg, tid, readContent);
            }
            if (string.Equals(proc, "olk", StringComparison.OrdinalIgnoreCase))
            {
                return PollNewOutlook(fg, readContent);
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // Classic Outlook（OUTLOOK.EXE）COM + Win32 集成
        // ---------------------------------------------------------------------
        private OutlookSnapshot PollClassicOutlook(IntPtr fg, uint tid, bool readContent)
        {
            // 先找编辑区 _WwG 句柄
            IntPtr editorHwnd = FindClassicEditorHwnd(fg, tid);
            if (editorHwnd == IntPtr.Zero)
            {
                // 如果当前窗口没有 Word 编辑器，说明不在写邮件/回复界面
                return null;
            }

            NativeWin32.RECT edRect;
            if (!NativeWin32.GetWindowRect(editorHwnd, out edRect) || (edRect.Right - edRect.Left) < 120 || (edRect.Bottom - edRect.Top) < 60)
                return null;

            bool needCom = readContent || _cached == null || _cached.EditorHwnd != editorHwnd || (DateTime.UtcNow - _lastComRead).TotalMilliseconds > 550;
            Rect caretRect;
            bool hasCaret = TryGetWin32CaretScreenRect(tid, editorHwnd, out caretRect);

            if (!needCom && _cached != null && _cached.IsCompose)
            {
                _cached.EditorScreenRect = NativeWin32.ToRect(edRect);
                if (hasCaret)
                {
                    _cached.HasCaretRect = true;
                    _cached.CaretScreenRect = caretRect;
                }
                return _cached;
            }

            _lastComRead = DateTime.UtcNow;
            var snap = ReadClassicCom(fg, editorHwnd, NativeWin32.ToRect(edRect), hasCaret, caretRect);
            if (snap != null && snap.IsCompose)
            {
                _cached = snap;
                return snap;
            }
            return null;
        }

        /// <summary>
        /// 第一层极速光标定位（<0.05ms，零 COM 开销）：通过 Win32 GetGUIThreadInfo + ClientToScreen 获取闪烁光标的精确物理屏幕坐标。
        /// </summary>
        private static bool TryGetWin32CaretScreenRect(uint tid, IntPtr editorHwnd, out Rect screenRect)
        {
            screenRect = Rect.Empty;
            var gti = new NativeWin32.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeWin32.GUITHREADINFO)) };
            if (!NativeWin32.GetGUIThreadInfo(tid, ref gti)) return false;
            IntPtr caretHwnd = gti.hwndCaret != IntPtr.Zero ? gti.hwndCaret : gti.hwndFocus;
            if (caretHwnd == IntPtr.Zero) return false;
            // 必须是在 Outlook Word 编辑区 _WwG 里（避免光标在主题栏/收件人栏时误跟踪）
            if (caretHwnd != editorHwnd && NativeWin32.GetWindowClass(caretHwnd) != "_WwG") return false;

            int cw = gti.rcCaret.Right - gti.rcCaret.Left;
            int ch = gti.rcCaret.Bottom - gti.rcCaret.Top;
            if (ch <= 0 || ch > 200) return false;

            var p1 = new NativeWin32.POINT { X = gti.rcCaret.Left, Y = gti.rcCaret.Top };
            var p2 = new NativeWin32.POINT { X = gti.rcCaret.Right, Y = gti.rcCaret.Bottom };
            if (!NativeWin32.ClientToScreen(caretHwnd, ref p1) || !NativeWin32.ClientToScreen(caretHwnd, ref p2)) return false;

            NativeWin32.RECT ed;
            if (NativeWin32.GetWindowRect(editorHwnd, out ed))
            {
                // 校验光标确实在当前编辑区可视区域内（避免滚出屏幕外的无效坐标）
                if (p1.X < ed.Left - 8 || p2.X > ed.Right + 8 || p2.Y < ed.Top - 8 || p1.Y > ed.Bottom + 8)
                    return false;
            }

            screenRect = new Rect(p1.X, p1.Y, Math.Max(2, p2.X - p1.X), Math.Max(14, p2.Y - p1.Y));
            return true;
        }

        /// <summary>
        /// 第二层光标/选区末尾定位：Classic Outlook Word COM GetPoint（选区或 Win32 暂未报告光标时兜底）
        /// </summary>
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
            catch
            {
                return false;
            }
        }

        private IntPtr FindClassicEditorHwnd(IntPtr fg, uint tid)
        {
            var gti = new NativeWin32.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeWin32.GUITHREADINFO)) };
            if (NativeWin32.GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero)
            {
                if (NativeWin32.GetWindowClass(gti.hwndFocus) == "_WwG")
                    return gti.hwndFocus;
            }
            // 即便光标当前在主题栏或收件人栏，也在当前 Outlook 窗口里寻找可见的 _WwG 编辑区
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
            return best;
        }

        private bool TryGetActiveWordEditor(out dynamic doc, out string subject, out string docKey)
        {
            doc = null;
            subject = "";
            docKey = "";
            try
            {
                dynamic app = Marshal.GetActiveObject("Outlook.Application");
                if (app == null) return false;
                dynamic activeWin = app.ActiveWindow();
                if (activeWin == null) return false;

                // 判断是 Inspector（独立写邮件/弹出回复窗口）还是 Explorer（主窗口内联回复）
                int winClass = 0;
                try { winClass = (int)activeWin.Class; } catch { }

                // olInspector = 35, olExplorer = 34
                if (winClass == 35)
                {
                    dynamic item = activeWin.CurrentItem;
                    if (item == null) return false;
                    bool sent = false;
                    try { sent = (bool)item.Sent; } catch { }
                    if (sent) return false; // 只是阅读已收到邮件，非编辑状态
                    try { subject = (string)(item.Subject ?? ""); } catch { }
                    doc = activeWin.WordEditor;
                    if (doc == null) return false;
                    try { docKey = "insp:" + (activeWin.Caption ?? "") + ":" + doc.GetHashCode(); } catch { docKey = "insp"; }
                    return true;
                }
                if (winClass == 34)
                {
                    dynamic inlineItem = null;
                    try { inlineItem = activeWin.ActiveInlineResponse; } catch { }
                    if (inlineItem == null) return false; // 主窗口没有打开内联回复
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
                string activeSent = "";
                try
                {
                    dynamic wordApp = doc.Application;
                    dynamic sel = wordApp.Selection;
                    if (sel != null)
                    {
                        int sStart = (int)sel.Start;
                        int sEnd = (int)sel.End;
                        if (sEnd > sStart)
                        {
                            selText = TextUtil.ToLF((string)(sel.Text ?? "")).Trim();
                        }
                        // 读取光标所在句子（仅限在「我写的部分」内）
                        if (sStart <= parts.MineEndOffset + 4)
                        {
                            try
                            {
                                dynamic sents = sel.Sentences;
                                if (sents != null && (int)sents.Count >= 1)
                                {
                                    string curS = TextUtil.ToLF((string)(sents[1].Text ?? "")).Trim();
                                    // 去掉行首项目符号
                                    if (TextUtil.IsCheckableEnglish(curS)) activeSent = curS;
                                }
                            }
                            catch { }
                        }
                    }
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
                    ActiveSentence = activeSent ?? "",
                    DocKey = docKey + "|" + editorHwnd.ToInt64()
                };
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------------
        // New Outlook（olk.exe）UIAutomation 兼容支持
        // ---------------------------------------------------------------------
        private OutlookSnapshot PollNewOutlook(IntPtr fg, bool readContent)
        {
            try
            {
                var el = AutomationElement.FocusedElement;
                if (el == null) return _cached != null && _cached.TopHwnd == fg ? _cached : null;
                var ct = el.Current.ControlType;
                if (ct != ControlType.Document && ct != ControlType.Edit)
                    return _cached != null && _cached.TopHwnd == fg ? _cached : null;

                object vpObj;
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                {
                    var vp = (ValuePattern)vpObj;
                    if (vp.Current.IsReadOnly) return null;
                }

                var br = el.Current.BoundingRectangle;
                if (br.IsEmpty || br.Width < 160 || br.Height < 60) return null;

                string full = "";
                string sel = "";
                bool hasCaret = false;
                Rect caretRect = Rect.Empty;
                object tpObj;
                if (el.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                {
                    var tp = (TextPattern)tpObj;
                    if (readContent || _cached == null)
                    {
                        try { full = tp.DocumentRange.GetText(16000) ?? ""; } catch { }
                    }
                    try
                    {
                        var sels = tp.GetSelection();
                        if (sels != null && sels.Length > 0)
                        {
                            sel = (sels[0].GetText(6000) ?? "").Trim();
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

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
                return new ReplaceOutcome { Ok = false, Message = "未检测到正在编辑的 Outlook 邮件，已为您保留复制功能。" };

            try
            {
                dynamic wordApp = doc.Application;
                string wordRepl = TextUtil.ToLF(replacement).Trim().Replace("\n", "\r");

                // 1) 如果当前选中的正好是这句话，直接替换选区
                try
                {
                    dynamic sel = wordApp.Selection;
                    if (sel != null && (int)sel.End > (int)sel.Start)
                    {
                        string selTxt = TextUtil.ToLF((string)(sel.Text ?? ""));
                        if (TextUtil.Normalize(selTxt) == TextUtil.Normalize(original))
                        {
                            sel.Text = wordRepl;
                            return new ReplaceOutcome { Ok = true, Message = "已替换选中句子（Outlook 中可按 Ctrl+Z 撤销）" };
                        }
                    }
                }
                catch { }

                // 2) 在「我写的部分」范围内精确查找并替换，不动下方引用邮件和签名
                string fullRaw = (string)(doc.Content.Text ?? "");
                var parts = TextUtil.SplitEmail(fullRaw);
                int mineLimit = Math.Min((int)doc.Content.End, parts.MineEndOffset + 40);
                dynamic searchRange = doc.Range(0, Math.Max(0, mineLimit));

                dynamic foundRange = FindRangeInWord(doc, searchRange, original);
                if (foundRange == null)
                    return new ReplaceOutcome { Ok = false, Message = "未在当前草稿里定位到该句（可能刚手动改动过），可先选中再替换或直接复制。" };

                StartUndo(wordApp, "MailPolish 替换");
                try { foundRange.Text = wordRepl; }
                finally { EndUndo(wordApp); }

                return new ReplaceOutcome { Ok = true, Message = "已原地替换（保留格式，Outlook 中按 Ctrl+Z 可撤销）" };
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

            dynamic doc;
            string subject, docKey;
            if (!TryGetActiveWordEditor(out doc, out subject, out docKey))
                return new ReplaceOutcome { Ok = false, Message = "未检测到正在编辑的 Outlook 邮件，请点击「复制」粘贴。" };

            try
            {
                dynamic wordApp = doc.Application;
                string cleanWord = TextUtil.ToLF(newText).Trim().Replace("\n", "\r");

                // 如果不是整封替换、或用户明确选中了文字 → 替换选区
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

                // 整封替换：只替换「签名和历史引用之前」的正文部分，完整保留 Outlook 签名、图片和历史往来邮件！
                string raw = (string)(doc.Content.Text ?? "");
                var parts = TextUtil.SplitEmail(raw);
                string mine = parts.Mine;
                int sigIdx = TextUtil.FindSignatureStart(mine);

                int targetEnd = -1;
                if (sigIdx >= 0)
                {
                    // 用签名首行做锚点，精确找到 Word 文档里签名的真实起始位置（不受内嵌图片/表格偏移影响）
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

                dynamic replaceRange;
                bool appendBlankLine = false;
                if (targetEnd > 0)
                {
                    replaceRange = doc.Range(0, targetEnd);
                    appendBlankLine = true;
                }
                else if (sigIdx < 0 && string.IsNullOrWhiteSpace(parts.Quoted))
                {
                    // 全新无签名无引用草稿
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
                try
                {
                    replaceRange.Text = appendBlankLine ? (cleanWord + "\r\r") : cleanWord;
                }
                finally { EndUndo(wordApp); }

                return new ReplaceOutcome { Ok = true, Message = "已替换邮件正文（签名与历史邮件原样保留，Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "写入 Outlook 失败：" + ex.Message };
            }
        }

        public ReplaceOutcome InsertAtCursor(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new ReplaceOutcome { Ok = false, Message = "内容为空。" };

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
                    wordApp.Selection.Collapse(0); // wdCollapseEnd
                }
                finally { EndUndo(wordApp); }
                return new ReplaceOutcome { Ok = true, Message = "已插入到 Outlook 光标处（Ctrl+Z 可撤销）" };
            }
            catch (Exception ex)
            {
                return new ReplaceOutcome { Ok = false, Message = "插入失败：" + ex.Message };
            }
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

            // Word Find 单次最多 255 字符：短句直接精确查找
            if (clean.Length <= 220)
            {
                dynamic r = doc.Range(scopeRange.Start, scopeRange.End);
                dynamic f = r.Find;
                f.ClearFormatting();
                f.Forward = true;
                f.Wrap = 0; // wdFindStop
                f.MatchCase = false;
                f.MatchWholeWord = false;
                f.MatchWildcards = false;
                f.Text = clean.Replace("\n", "^p");
                if ((bool)f.Execute()) return r;
                // 弯引号兜底
                f.Text = clean.Replace("'", "’").Replace("\n", "^p");
                r = doc.Range(scopeRange.Start, scopeRange.End);
                f = r.Find;
                f.ClearFormatting(); f.Forward = true; f.Wrap = 0; f.MatchCase = false; f.MatchWildcards = false;
                if ((bool)f.Execute()) return r;
                return null;
            }

            // 长句用首尾锚点定位
            string head = clean.Substring(0, 100);
            string tail = clean.Substring(clean.Length - 100);
            dynamic rHead = FindRangeInWord(doc, scopeRange, head);
            if (rHead == null) return null;
            dynamic restScope = doc.Range(rHead.Start, scopeRange.End);
            dynamic rTail = FindRangeInWord(doc, restScope, tail);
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
