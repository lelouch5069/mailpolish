using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfApp = System.Windows.Application;

namespace MailPolishDesktop
{
    public class MailPolishController
    {
        private AppSettings _settings;
        private ThemeColors _theme;
        private readonly OutlookBridge _bridge = new OutlookBridge();
        private FloatingOrbWindow _dock;
        private QuickPreviewWindow _quickPreview;
        private SelectionToolbarWindow _selBar;
        private PopoverWindow _popover;
        private SettingsWindow _settingsWin;
        private NotifyIcon _tray;
        private ToolStripMenuItem _trayPrePolishItem;
        private ToolStripMenuItem _traySelHoverItem;
        private ToolStripMenuItem _traySelBarItem;
        private DispatcherTimer _timer;
        private HwndSource _hotkeySource;
        private const int HotkeyId = 0x4D50;
        private const int AcceptHotkeyId = 0x4D51;
        private const int QuickHotkeyId = 0x4D52; // Alt+` 单手快捷键（仅在 Outlook/助手前台动态注册）
        private bool _acceptHotkeyRegistered = false;
        private bool _quickHotkeyRegistered = false;
        private bool _clipboardListenerAdded = false;

        // DeepL 风格 Ctrl+C+C 检测状态
        private DateTime _lastCopyAt = DateTime.MinValue;
        private string _lastCopyText = "";

        // 鼠标悬停选区 0.6 秒自动出修改建议状态
        private string _activeSelectionText = "";
        private Rect _activeSelectionBounds = Rect.Empty;
        private DateTime _hoverOverSelStartAt = DateTime.MinValue;
        private string _hoverAutoTriggeredForSel = "";

        // 静默预润色 & 实时检查状态
        private string _lastDocKey = "";
        private string _prevBody = null;
        private string _lastPrePolishedBody = "";
        private bool _prePolishClean = false;
        private CancellationTokenSource _prePolishCts;
        private readonly Dictionary<string, CheckCardResult> _cache = new Dictionary<string, CheckCardResult>();
        private readonly HashSet<string> _checkedClean = new HashSet<string>();
        private readonly HashSet<string> _dismissedKeys = new HashSet<string>();
        private readonly List<CheckCardResult> _activeCards = new List<CheckCardResult>();
        private bool _checkingLive = false;
        private bool _hiddenForSession = false;
        private bool _manualSummoned = false;

        // 无闪烁输入停顿计时（支持 Classic + New Outlook 双端纯 Win32 检测，绝不移动或闪烁角落图标！）
        private Rect _lastCaretSample = Rect.Empty;
        private uint _lastInputTick = 0;
        private System.Windows.Point _lastMouseSample = new System.Windows.Point(-9999, -9999);
        private DateTime _lastActivityAt = DateTime.MinValue;
        private bool _dirtyForLiveCheck = false;

        // 划词检测（支持拖拽 / 双击 / 三击 + New/Classic Outlook 精确外接框定位，绝不闪退或遮挡首行）
        private bool _wasMouseLeftDown = false;
        private System.Windows.Point _mouseDownPos;
        private DateTime _lastMouseUpAt = DateTime.MinValue;
        private DateTime _pendingSelCheckAt = DateTime.MinValue;
        private int _pendingSelRetries = 0;
        private System.Windows.Point _pendingSelMousePos;
        private DateTime _selBarShownAt = DateTime.MinValue;

        public void Start(string[] args)
        {
            _settings = SettingsStore.Load();
            _theme = ThemeColors.Create(_settings.Theme == "dark");

            _dock = new FloatingOrbWindow(_theme);
            _dock.SetPrePolishChecked(_settings.AutoPrePolish);
            _dock.SetSelectionHoverChecked(_settings.SelectionHoverAutoPolish);
            _dock.SetSelectionBarChecked(_settings.SelectionBarEnabled);
            _dock.SetTopAnchorChecked(_settings.DockAnchor != "bottom_right");
            _quickPreview = new QuickPreviewWindow(_theme);
            _selBar = new SelectionToolbarWindow(_theme);
            _popover = new PopoverWindow(_settings, _theme, _bridge);

            WireEvents();
            SetupTray();
            RegisterGlobalHotkey();

            if (args != null && args.Contains("--demo"))
            {
                string shotDir = null;
                int sIdx = Array.IndexOf(args, "--screenshot");
                if (sIdx >= 0 && sIdx + 1 < args.Length) shotDir = args[sIdx + 1];
                RunDemoMode(shotDir);
                return;
            }

            PlaceDockDefault();
            if (_settings.AlwaysShowOrb || string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                _dock.Show();
                if (string.IsNullOrWhiteSpace(_settings.ApiKey))
                {
                    _popover.SwitchTab("check");
                    _popover.PositionNearOrb(_dock);
                    _popover.Show();
                }
            }

            // 80ms 轻量轮询（纯 Win32 检测，打字期间零 Outlook COM 调用、零闪烁，且不漏检高速双击/三击选词）
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _timer.Tick += OnPollTick;
            _timer.Start();

            ShowBalloon("MailPolish 桌面助手已运行", "选中文字按 Alt+` 或连按两下 Ctrl+C+C 直接弹出改写，鼠标停在选中文字 0.6 秒也会自动给建议，按 Alt+Enter 零点击替换！");
        }

        private void WireEvents()
        {
            _dock.OrbClicked += () =>
            {
                _selBar.Hide();
                HideQuickPreview(true);
                if (_popover.IsVisible)
                {
                    _popover.Hide();
                }
                else
                {
                    _bridge.Poll(true);
                    OpenPopoverOn(_activeCards.Count > 0 ? "check" : "rewrite");
                }
            };

            _dock.QuickRewriteClicked += () =>
            {
                _selBar.Hide();
                HideQuickPreview(true);
                _popover.TriggerInstantPolish(_dock);
            };

            _dock.QuickChineseClicked += () =>
            {
                _selBar.Hide();
                HideQuickPreview(true);
                _bridge.Poll(true);
                OpenPopoverOn("chinese");
            };

            _quickPreview.AcceptClicked += res => AcceptQuickPreview(res);
            _quickPreview.ExpandMultiClicked += () =>
            {
                var cur = _quickPreview.CurrentResult;
                var anchor = _quickPreview.AnchorScreenPx;
                HideQuickPreview(true);
                if (cur != null && cur.IsSelectionMode && !string.IsNullOrWhiteSpace(cur.Original))
                    _popover.TriggerSelectionAction("multi", cur.Original, anchor);
                else
                    _popover.TriggerInstantPolish(_dock, true);
            };
            _quickPreview.DismissClicked += () =>
            {
                var cur = _quickPreview.CurrentResult;
                if (cur != null)
                {
                    if (cur.IsSelectionMode) _hoverAutoTriggeredForSel = TextUtil.Normalize(cur.Original);
                    else _lastPrePolishedBody = TextUtil.Normalize(cur.Original);
                }
                SetAcceptHotkeyActive(false);
            };

            _dock.OrbDragged += (rightEdgeDip, topEdgeDip) =>
            {
                var snap = _bridge.LastSnapshot;
                if (snap != null && snap.IsCompose)
                {
                    double scale = ThemeColors.GetDpiScale(_dock);
                    double edR = snap.EditorScreenRect.Right / scale;
                    double edT = snap.EditorScreenRect.Top / scale;
                    double edB = snap.EditorScreenRect.Bottom / scale;
                    _settings.DockOffsetX = rightEdgeDip - edR;
                    if (_settings.DockAnchor == "bottom_right")
                        _settings.DockOffsetY = (topEdgeDip + _dock.ActualHeight) - edB;
                    else
                        _settings.DockOffsetY = topEdgeDip - edT;
                    SettingsStore.Save(_settings);
                }
                if (_popover.IsVisible) _popover.PositionNearOrb(_dock);
                if (_quickPreview.IsVisible && _quickPreview.CurrentResult != null) _quickPreview.ShowBelowDock(_dock, _quickPreview.CurrentResult);
            };

            _dock.MenuAction += cmd =>
            {
                _selBar.Hide();
                HideQuickPreview(true);
                if (cmd == "rewrite") { _popover.TriggerInstantPolish(_dock); }
                else if (cmd == "chinese") { _bridge.Poll(true); OpenPopoverOn("chinese"); }
                else if (cmd == "fullcheck") { _bridge.Poll(true); OpenPopoverOn("check"); RunFullCheckAsync(); }
                else if (cmd == "toggle_prepolish") { ToggleAutoPrePolish(); }
                else if (cmd == "toggle_selhover") { ToggleSelectionHover(); }
                else if (cmd == "toggle_selbar") { ToggleSelectionBar(); }
                else if (cmd == "toggle_anchor") { ToggleDockAnchor(); }
                else if (cmd == "settings") { OpenSettings(); }
                else if (cmd == "theme") { ToggleTheme(); }
                else if (cmd == "hide") { _hiddenForSession = true; _manualSummoned = false; _popover.Hide(); _selBar.Hide(); HideQuickPreview(true); _dock.Hide(); }
            };

            _selBar.ActionSelected += (actionId, selectedText) =>
            {
                HideQuickPreview(true);
                _popover.TriggerSelectionAction(actionId, selectedText, _pendingSelMousePos);
            };

            _popover.OpenSettingsRequested += OpenSettings;
            _popover.RequestFullCheck += () => RunFullCheckAsync();
            _popover.CardResolvedOrDismissed += card =>
            {
                string k = TextUtil.Normalize(card.Original);
                _dismissedKeys.Add(k);
                _activeCards.RemoveAll(c => TextUtil.Normalize(c.Original) == k);
                UpdateDockBadge();
            };
            _popover.PrefsChanged += s => { _settings = s; };
            _popover.ReplaceSucceeded += () =>
            {
                _selBar.Hide();
                HideQuickPreview(true);
                var latest = _bridge.Poll(true);
                if (latest != null)
                {
                    _prevBody = latest.BodyNoSignature ?? "";
                    _lastPrePolishedBody = TextUtil.Normalize(_prevBody);
                }
                _dirtyForLiveCheck = false;
                _lastInputTick = NativeWin32.GetLastInputTick();
            };
        }

        private void SetupTray()
        {
            _tray = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = "MailPolish Outlook 助手 (DeepSeek Flash)",
                Visible = true
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("✨ 打开改写面板 (Alt+` / Ctrl+Shift+M)", null, (s, e) => SummonManually("rewrite"));
            menu.Items.Add("🔍 立即检查当前 Outlook 邮件", null, (s, e) => { SummonManually("check"); RunFullCheckAsync(); });
            menu.Items.Add("💬 中文直写英文邮件", null, (s, e) => SummonManually("chinese"));
            menu.Items.Add(new ToolStripSeparator());
            _trayPrePolishItem = new ToolStripMenuItem("⚡ 停顿自动预润色 (Alt+Enter)") { Checked = _settings.AutoPrePolish };
            _trayPrePolishItem.Click += (s, e) => ToggleAutoPrePolish();
            menu.Items.Add(_trayPrePolishItem);
            _traySelHoverItem = new ToolStripMenuItem("🖱 悬停选区 0.6s 自动出建议") { Checked = _settings.SelectionHoverAutoPolish };
            _traySelHoverItem.Click += (s, e) => ToggleSelectionHover();
            menu.Items.Add(_traySelHoverItem);
            _traySelBarItem = new ToolStripMenuItem("✂ 划词弹出快捷改写条") { Checked = _settings.SelectionBarEnabled };
            _traySelBarItem.Click += (s, e) => ToggleSelectionBar();
            menu.Items.Add(_traySelBarItem);
            menu.Items.Add("🎨 切换浅色 / 深色模式", null, (s, e) => ToggleTheme());
            menu.Items.Add("⚙ 设置（DeepSeek Flash / API Key）", null, (s, e) => OpenSettings());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出 MailPolish", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => SummonManually("rewrite");
        }

        private void RegisterGlobalHotkey()
        {
            try
            {
                var p = new HwndSourceParameters("MailPolishHotkeyHost") { Width = 0, Height = 0, WindowStyle = 0 };
                _hotkeySource = new HwndSource(p);
                _hotkeySource.AddHook(HotkeyWndProc);
                NativeWin32.RegisterHotKey(_hotkeySource.Handle, HotkeyId, NativeWin32.MOD_CONTROL | NativeWin32.MOD_SHIFT, NativeWin32.VK_M);
                _clipboardListenerAdded = NativeWin32.AddClipboardFormatListener(_hotkeySource.Handle);
            }
            catch { }
        }

        private void SetQuickHotkeyActive(bool active)
        {
            if (_hotkeySource == null) return;
            if (active && !_quickHotkeyRegistered)
            {
                try { _quickHotkeyRegistered = NativeWin32.RegisterHotKey(_hotkeySource.Handle, QuickHotkeyId, NativeWin32.MOD_ALT, NativeWin32.VK_OEM_3); }
                catch { _quickHotkeyRegistered = false; }
            }
            else if (!active && _quickHotkeyRegistered)
            {
                try { NativeWin32.UnregisterHotKey(_hotkeySource.Handle, QuickHotkeyId); } catch { }
                _quickHotkeyRegistered = false;
            }
        }

        private void SetAcceptHotkeyActive(bool active)
        {
            if (_hotkeySource == null) return;
            if (active && !_acceptHotkeyRegistered)
            {
                try { _acceptHotkeyRegistered = NativeWin32.RegisterHotKey(_hotkeySource.Handle, AcceptHotkeyId, NativeWin32.MOD_ALT, NativeWin32.VK_RETURN); }
                catch { _acceptHotkeyRegistered = false; }
            }
            else if (!active && _acceptHotkeyRegistered)
            {
                try { NativeWin32.UnregisterHotKey(_hotkeySource.Handle, AcceptHotkeyId); } catch { }
                _acceptHotkeyRegistered = false;
            }
        }

        private void HideQuickPreview(bool cancelPending = false)
        {
            if (cancelPending && _prePolishCts != null)
            {
                try { _prePolishCts.Cancel(); } catch { }
                _prePolishCts = null;
            }
            if (_quickPreview != null && _quickPreview.IsVisible) _quickPreview.Hide();
            SetAcceptHotkeyActive(false);
        }

        private void AcceptQuickPreview(QuickPolishResult res)
        {
            HideQuickPreview(true);
            if (res == null || string.IsNullOrWhiteSpace(res.Polished)) return;
            var outcome = res.IsSelectionMode
                ? _bridge.ReplaceSelectionOrOriginal(res.Original, res.Polished)
                : _bridge.ReplaceSelectionOrDraft(res.Polished, true);
            if (outcome.Ok)
            {
                ClearActiveSelectionTracking();
                if (!res.IsSelectionMode)
                {
                    _prevBody = res.Polished;
                    _lastPrePolishedBody = TextUtil.Normalize(res.Polished);
                }
                else
                {
                    var latest = _bridge.Poll(true);
                    if (latest != null)
                    {
                        _prevBody = latest.BodyNoSignature ?? "";
                        _lastPrePolishedBody = TextUtil.Normalize(_prevBody);
                    }
                }
                _dirtyForLiveCheck = false;
                _prePolishClean = true;
                _lastInputTick = NativeWin32.GetLastInputTick();
                _bridge.RefocusLastOutlook();
                UpdateDockBadge();
            }
            else
            {
                _popover.UpdateFooterStatus(outcome.Message);
                OpenPopoverOn("rewrite");
            }
        }

        private void ClearActiveSelectionTracking()
        {
            _activeSelectionText = "";
            _activeSelectionBounds = Rect.Empty;
            _hoverOverSelStartAt = DateTime.MinValue;
        }

        private void TriggerQuickSelectionOrDraft(string forcedSelectedText = null)
        {
            _selBar.Hide();
            HideQuickPreview(true);
            if (_popover.IsVisible && string.IsNullOrEmpty(forcedSelectedText))
            {
                _popover.Hide();
                _bridge.RefocusLastOutlook();
                return;
            }

            _hiddenForSession = false;
            _manualSummoned = true;

            // 若已有明确划词内容（Ctrl+C+C 或 Alt+` 划词），直接秒发请求，跳过耗时的全量 16KB 文档读取！
            string selText = (forcedSelectedText ?? "").Trim();
            Rect selRect = Rect.Empty;
            var quickSnap = _bridge.Poll(false);
            if (selText.Length < 2 && quickSnap != null && quickSnap.IsCompose)
            {
                var selInfo = _bridge.ReadCurrentSelectionQuick();
                if (selInfo != null && !string.IsNullOrWhiteSpace(selInfo.Text))
                {
                    selText = selInfo.Text.Trim();
                    if (selInfo.HasRect) selRect = selInfo.BoundsScreenRect;
                }
            }
            else if (!string.IsNullOrEmpty(forcedSelectedText) && quickSnap != null && quickSnap.IsCompose)
            {
                var selInfo = _bridge.ReadCurrentSelectionQuick();
                if (selInfo != null && selInfo.HasRect) selRect = selInfo.BoundsScreenRect;
            }

            if (selText.Length >= 2)
            {
                if (quickSnap != null && quickSnap.IsCompose) DockCornerToEditor(quickSnap.EditorScreenRect);
                else if (!_dock.IsVisible) PlaceDockDefault();
                if (!_dock.IsVisible) _dock.Show();
                var anchor = (!selRect.IsEmpty && selRect.Height > 0)
                    ? new System.Windows.Point(selRect.Left + selRect.Width * 0.5, selRect.Bottom)
                    : _bridge.GetMouseScreenPos();
                _popover.TriggerSelectionAction("multi", selText, anchor);
                return;
            }

            var snap = _bridge.Poll(true);
            if (snap != null && snap.IsCompose) DockCornerToEditor(snap.EditorScreenRect);
            else if (!_dock.IsVisible) PlaceDockDefault();
            if (!_dock.IsVisible) _dock.Show();
            _popover.TriggerInstantPolish(_dock);
        }

        private void HandleClipboardUpdate()
        {
            if (!_settings.DoubleCopyTrigger) return;
            var now = DateTime.UtcNow;
            if ((now - _bridge.LastInternalClipboardWriteUtc).TotalMilliseconds < 650) return;

            // 1) 必须处于 Outlook 写信前台（网页复制时绝不记录），且确实按下了 Ctrl+C（排除 Ctrl+V 粘贴与系统格式渲染事件）
            bool cEdge;
            bool isCtrlC = NativeWin32.SampleCtrlCPressed(out cEdge);
            var snap = _bridge.Poll(false);
            if (snap == null || !snap.IsCompose || _bridge.IsOwnWindowForeground())
            {
                _lastCopyAt = DateTime.MinValue;
                _lastCopyText = "";
                return;
            }
            if (!isCtrlC) return;

            string clipText = "";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                        clipText = TextUtil.ToLF(System.Windows.Clipboard.GetText() ?? "").Trim();
                    break;
                }
                catch { System.Threading.Thread.Sleep(15); }
            }

            if (clipText.Length < 3 || clipText.Length > 2000) return;

            double elapsedMs = (now - _lastCopyAt).TotalMilliseconds;
            // 2) 必须间隔 75ms–550ms（屏蔽单次 Ctrl+C 触发多条剪贴板格式更新的误判，同时兼容第三方热键工具）
            bool isDoubleCopy = !string.IsNullOrEmpty(_lastCopyText)
                && clipText == _lastCopyText
                && elapsedMs >= 75
                && elapsedMs <= 550;

            if (isDoubleCopy)
            {
                // 3) 二次核对：剪贴板文字必须与 Outlook 当前选中文字一致（从网页复制后粘贴进邮件绝不误触发！）
                var selInfo = _bridge.ReadCurrentSelectionQuick();
                if (selInfo == null || string.IsNullOrWhiteSpace(selInfo.Text)
                    || TextUtil.Normalize(selInfo.Text) != TextUtil.Normalize(clipText))
                {
                    _lastCopyAt = DateTime.MinValue;
                    _lastCopyText = "";
                    return;
                }

                _lastCopyAt = DateTime.MinValue;
                _lastCopyText = "";
                TriggerQuickSelectionOrDraft(clipText);
            }
            else if (elapsedMs >= 75 || string.IsNullOrEmpty(_lastCopyText) || clipText != _lastCopyText)
            {
                _lastCopyAt = now;
                _lastCopyText = clipText;
            }
        }

        private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeWin32.WM_CLIPBOARDUPDATE)
            {
                HandleClipboardUpdate();
                return IntPtr.Zero;
            }
            if (msg == NativeWin32.WM_HOTKEY && wParam.ToInt32() == AcceptHotkeyId)
            {
                handled = true;
                if (_quickPreview != null && _quickPreview.IsVisible && _quickPreview.CurrentResult != null)
                    AcceptQuickPreview(_quickPreview.CurrentResult);
                else
                    SetAcceptHotkeyActive(false);
                return IntPtr.Zero;
            }
            if (msg == NativeWin32.WM_HOTKEY && wParam.ToInt32() == QuickHotkeyId)
            {
                handled = true;
                TriggerQuickSelectionOrDraft();
                return IntPtr.Zero;
            }
            if (msg == NativeWin32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                if (_popover.IsVisible) { _popover.Hide(); _bridge.RefocusLastOutlook(); }
                else if (_activeCards.Count > 0) SummonManually("check");
                else TriggerQuickSelectionOrDraft();
            }
            return IntPtr.Zero;
        }

        private void SummonManually(string tab)
        {
            _hiddenForSession = false;
            _manualSummoned = true;
            _selBar.Hide();
            var snap = _bridge.Poll(true);
            if (snap != null && snap.IsCompose) DockCornerToEditor(snap.EditorScreenRect);
            else if (!_dock.IsVisible) PlaceDockDefault();
            if (!_dock.IsVisible) _dock.Show();
            OpenPopoverOn(tab);
        }

        private void OpenPopoverOn(string tab)
        {
            if (!_dock.IsVisible) _dock.Show();
            _popover.SwitchTab(tab);
            _popover.RefreshSourceHint();
            _popover.PositionNearOrb(_dock);
            _popover.Show();
            _popover.Activate();
        }

        private void OpenSettings()
        {
            _selBar.Hide();
            HideQuickPreview(true);
            if (_settingsWin != null && _settingsWin.IsVisible) { _settingsWin.Activate(); return; }
            string exePath = Assembly.GetExecutingAssembly().Location;
            _settingsWin = new SettingsWindow(_settings, _theme, exePath);
            _settingsWin.SettingsSaved += newSettings =>
            {
                _settings = newSettings;
                _theme = ThemeColors.Create(_settings.Theme == "dark");
                _dock.ApplyTheme(_theme);
                _dock.SetPrePolishChecked(_settings.AutoPrePolish);
                _dock.SetSelectionHoverChecked(_settings.SelectionHoverAutoPolish);
                _dock.SetSelectionBarChecked(_settings.SelectionBarEnabled);
                if (_trayPrePolishItem != null) _trayPrePolishItem.Checked = _settings.AutoPrePolish;
                if (_traySelHoverItem != null) _traySelHoverItem.Checked = _settings.SelectionHoverAutoPolish;
                if (_traySelBarItem != null) _traySelBarItem.Checked = _settings.SelectionBarEnabled;
                _quickPreview.ApplyTheme(_theme);
                _selBar.ApplyTheme(_theme);
                _popover.UpdateThemeAndSettings(_settings, _theme);
                UpdateDockBadge();
                if (_settings.AlwaysShowOrb && !_dock.IsVisible) { PlaceDockDefault(); _dock.Show(); }
            };
            _settingsWin.Show();
            _settingsWin.Activate();
        }

        private void ToggleAutoPrePolish()
        {
            _settings.AutoPrePolish = !_settings.AutoPrePolish;
            SettingsStore.Save(_settings);
            _dock.SetPrePolishChecked(_settings.AutoPrePolish);
            if (_trayPrePolishItem != null) _trayPrePolishItem.Checked = _settings.AutoPrePolish;
            if (!_settings.AutoPrePolish) HideQuickPreview(true);
        }

        private void ToggleSelectionHover()
        {
            _settings.SelectionHoverAutoPolish = !_settings.SelectionHoverAutoPolish;
            SettingsStore.Save(_settings);
            _dock.SetSelectionHoverChecked(_settings.SelectionHoverAutoPolish);
            if (_traySelHoverItem != null) _traySelHoverItem.Checked = _settings.SelectionHoverAutoPolish;
            if (!_settings.SelectionHoverAutoPolish) _hoverOverSelStartAt = DateTime.MinValue;
        }

        private void ToggleSelectionBar()
        {
            _settings.SelectionBarEnabled = !_settings.SelectionBarEnabled;
            SettingsStore.Save(_settings);
            _dock.SetSelectionBarChecked(_settings.SelectionBarEnabled);
            if (_traySelBarItem != null) _traySelBarItem.Checked = _settings.SelectionBarEnabled;
            if (!_settings.SelectionBarEnabled) _selBar.Hide();
        }

        private void ToggleDockAnchor()
        {
            bool toBottom = _settings.DockAnchor != "bottom_right";
            _settings.DockAnchor = toBottom ? "bottom_right" : "top_right";
            _settings.DockOffsetX = -18;
            _settings.DockOffsetY = toBottom ? -14 : 10;
            SettingsStore.Save(_settings);
            _dock.SetTopAnchorChecked(!toBottom);
            var snap = _bridge.LastSnapshot;
            if (snap != null && snap.IsCompose && _dock.IsVisible) DockCornerToEditor(snap.EditorScreenRect);
        }

        private void ToggleTheme()
        {
            _settings.Theme = _settings.Theme == "dark" ? "light" : "dark";
            SettingsStore.Save(_settings);
            _theme = ThemeColors.Create(_settings.Theme == "dark");
            _dock.ApplyTheme(_theme);
            _quickPreview.ApplyTheme(_theme);
            _selBar.ApplyTheme(_theme);
            _popover.UpdateThemeAndSettings(_settings, _theme);
            UpdateDockBadge();
        }

        // ---------------------------------------------------------------------
        // 主循环：静稳角落停靠 + 划词松手快捷条 + 停顿静默检查（打字全程零闪烁、零 COM）
        // ---------------------------------------------------------------------
        private void OnPollTick(object sender, EventArgs e)
        {
            var snap = _bridge.Poll(false);
            bool ownFg = _bridge.IsOwnWindowForeground();
            var now = DateTime.UtcNow;

            // 单手热键 Alt+` 仅在 Outlook 写信或 MailPolish 前台时动态启用，绝不干扰其他软件
            SetQuickHotkeyActive((snap != null && snap.IsCompose) || ownFg);

            if (snap != null && snap.IsCompose)
            {
                // 静默预热到 DeepSeek 的 TCP/TLS 连接（0 Token，每 55 秒最多一次），彻底消除首包冷握手延迟
                AiClient.WarmupConnection(_settings);
                if (_hiddenForSession && snap.DocKey != _lastDocKey) _hiddenForSession = false;

                if (snap.DocKey != _lastDocKey)
                {
                    _lastDocKey = snap.DocKey;
                    _lastCaretSample = Rect.Empty;
                    _dirtyForLiveCheck = false;
                    _lastPrePolishedBody = "";
                    _prePolishClean = false;
                    _hoverAutoTriggeredForSel = "";
                    ClearActiveSelectionTracking();
                    _lastInputTick = NativeWin32.GetLastInputTick();
                    _lastMouseSample = _bridge.GetMouseScreenPos();
                    _selBar.Hide();
                    HideQuickPreview(true);
                    ResetDraftWatcher(snap.BodyNoSignature);
                }

                // 动态 Alt+Enter 仅在 Outlook 处于前台且预润色微卡片可见时激活，离开瞬间即刻释放！
                SetAcceptHotkeyActive(!ownFg && _quickPreview.IsVisible && !_popover.IsVisible);

                // 1) 角落胶囊：稳稳停靠在编辑区右上角，绝不跟随光标乱跑或闪烁！
                if (!_hiddenForSession)
                {
                    if (!ownFg && !_dock.IsPointerHovering && !_dock.IsUserDragging)
                        DockCornerToEditor(snap.EditorScreenRect);
                    if (!_dock.IsVisible) _dock.Show();
                }

                // 2) 鼠标检测（划词快捷条 + 点击回编辑器自动收起浮卡；严格避开 _selBar / _quickPreview / _dock 自身区域！）
                var curMouse = _bridge.GetMouseScreenPos();
                bool mouseDown = false;
                bool mouseWasPressed = false;
                if (!ownFg && !_popover.IsVisible)
                    _bridge.SampleMouseLeftState(out mouseDown, out mouseWasPressed);
                bool onOwnOverlay = _selBar.ContainsScreenPoint(curMouse) || _selBar.IsPointerHovering
                    || _quickPreview.ContainsScreenPoint(curMouse) || _dock.IsPointerHovering;
                bool mouseJustReleased = false;

                bool needSelTrack = _settings.SelectionBarEnabled || _settings.SelectionHoverAutoPolish;

                if (!ownFg && !_popover.IsVisible)
                {
                    bool fastClickCompleted = !mouseDown && !_wasMouseLeftDown && mouseWasPressed;
                    mouseJustReleased = (!mouseDown && _wasMouseLeftDown) || fastClickCompleted;

                    if (mouseDown && !_wasMouseLeftDown)
                    {
                        _mouseDownPos = curMouse;
                        if (!onOwnOverlay)
                        {
                            if (_selBar.IsVisible) _selBar.Hide();
                            if (_quickPreview.IsVisible) HideQuickPreview(false);
                            ClearActiveSelectionTracking();
                        }
                        _pendingSelCheckAt = DateTime.MinValue;
                        _pendingSelRetries = 0;
                    }
                    else if (mouseJustReleased)
                    {
                        if (!onOwnOverlay && needSelTrack)
                        {
                            var ed = snap.EditorScreenRect;
                            var inflatedEd = new Rect(ed.Left - 48, ed.Top - 24, ed.Width + 96, ed.Height + 48);
                            bool inEd = inflatedEd.Contains(curMouse) || (!fastClickCompleted && inflatedEd.Contains(_mouseDownPos));
                            if (inEd)
                            {
                                double dragDist = fastClickCompleted ? 0 : (Math.Abs(curMouse.X - _mouseDownPos.X) + Math.Abs(curMouse.Y - _mouseDownPos.Y));
                                bool isMultiClick = (now - _lastMouseUpAt).TotalMilliseconds < 550;
                                if (dragDist >= 4 || isMultiClick || fastClickCompleted)
                                {
                                    _pendingSelCheckAt = now.AddMilliseconds(55);
                                    _pendingSelRetries = (dragDist >= 6 || isMultiClick) ? 1 : 0;
                                    _pendingSelMousePos = curMouse;
                                }
                                else
                                {
                                    ClearActiveSelectionTracking();
                                    if (_selBar.IsVisible) _selBar.Hide();
                                }
                            }
                            else
                            {
                                ClearActiveSelectionTracking();
                                if (_selBar.IsVisible) _selBar.Hide();
                            }
                        }
                        _lastMouseUpAt = now;
                    }
                    _wasMouseLeftDown = mouseDown;

                    if (needSelTrack && _pendingSelCheckAt != DateTime.MinValue && now >= _pendingSelCheckAt)
                    {
                        _pendingSelCheckAt = DateTime.MinValue;
                        var selInfo = _bridge.ReadCurrentSelectionQuick();
                        if (selInfo != null && !string.IsNullOrWhiteSpace(selInfo.Text) && selInfo.Text.Length >= 3)
                        {
                            _pendingSelRetries = 0;
                            if (_quickPreview.IsVisible) HideQuickPreview(false);
                            var fallbackPt = new System.Windows.Point(
                                _pendingSelMousePos.X,
                                (_mouseDownPos.Y > 0 && Math.Abs(_pendingSelMousePos.Y - _mouseDownPos.Y) < 400)
                                    ? Math.Min(_mouseDownPos.Y, _pendingSelMousePos.Y)
                                    : _pendingSelMousePos.Y);

                            _activeSelectionText = selInfo.Text;
                            if (selInfo.HasRect)
                            {
                                _activeSelectionBounds = selInfo.BoundsScreenRect;
                            }
                            else
                            {
                                double x1 = Math.Min(_mouseDownPos.X > 0 ? _mouseDownPos.X : _pendingSelMousePos.X, _pendingSelMousePos.X);
                                double x2 = Math.Max(_mouseDownPos.X > 0 ? _mouseDownPos.X : _pendingSelMousePos.X, _pendingSelMousePos.X);
                                double y1 = Math.Min(_mouseDownPos.Y > 0 ? _mouseDownPos.Y : _pendingSelMousePos.Y, _pendingSelMousePos.Y);
                                double y2 = Math.Max(_mouseDownPos.Y > 0 ? _mouseDownPos.Y : _pendingSelMousePos.Y, _pendingSelMousePos.Y);
                                _activeSelectionBounds = new Rect(x1 - 12, y1 - 12, Math.Max(60, x2 - x1 + 24), Math.Max(28, y2 - y1 + 24));
                            }
                            _hoverOverSelStartAt = DateTime.MinValue;

                            if (_settings.SelectionBarEnabled)
                            {
                                _selBar.ShowAboveSelection(selInfo.HasRect ? selInfo.BoundsScreenRect : Rect.Empty, fallbackPt, selInfo.Text);
                                _selBarShownAt = now;
                            }
                            _lastInputTick = NativeWin32.GetLastInputTick();
                            NativeWin32.IsEscapeDownOrPressed(); // 清空历史 Esc 边沿位
                        }
                        else if (_pendingSelRetries > 0)
                        {
                            _pendingSelRetries--;
                            _pendingSelCheckAt = now.AddMilliseconds(110);
                        }
                        else
                        {
                            ClearActiveSelectionTracking();
                            if (_selBar.IsVisible) _selBar.Hide();
                        }
                    }

                    // 2b) 纯鼠标模式：鼠标停留在选中文字区域满 0.6 秒 → 自动静默预润色并弹出微卡片（支持 Alt+Enter / 单击替换）
                    if (_settings.SelectionHoverAutoPolish
                        && !string.IsNullOrEmpty(_activeSelectionText)
                        && !_activeSelectionBounds.IsEmpty
                        && !mouseDown
                        && !onOwnOverlay
                        && !_quickPreview.IsVisible
                        && !_checkingLive
                        && !string.IsNullOrWhiteSpace(_settings.ApiKey))
                    {
                        var hoverZone = new Rect(
                            _activeSelectionBounds.Left - 12,
                            _activeSelectionBounds.Top - 8,
                            _activeSelectionBounds.Width + 24,
                            _activeSelectionBounds.Height + 16);
                        bool steadyOnSel = hoverZone.Contains(curMouse)
                            && Math.Abs(curMouse.X - _lastMouseSample.X) <= 8
                            && Math.Abs(curMouse.Y - _lastMouseSample.Y) <= 8;

                        if (steadyOnSel)
                        {
                            if (_hoverOverSelStartAt == DateTime.MinValue)
                            {
                                _hoverOverSelStartAt = now;
                            }
                            else if ((now - _hoverOverSelStartAt).TotalMilliseconds >= 600)
                            {
                                _hoverOverSelStartAt = DateTime.MinValue;
                                string normSel = TextUtil.Normalize(_activeSelectionText);
                                if (normSel != _hoverAutoTriggeredForSel)
                                {
                                    var liveSel = _bridge.ReadCurrentSelectionQuick();
                                    if (liveSel != null && !string.IsNullOrWhiteSpace(liveSel.Text) && liveSel.Text.Length >= 3)
                                    {
                                        _hoverAutoTriggeredForSel = TextUtil.Normalize(liveSel.Text);
                                        RunSelectionHoverPolishAsync(snap, liveSel, curMouse);
                                    }
                                    else
                                    {
                                        ClearActiveSelectionTracking();
                                        if (_selBar.IsVisible) _selBar.Hide();
                                    }
                                }
                            }
                        }
                        else
                        {
                            _hoverOverSelStartAt = DateTime.MinValue;
                        }
                    }
                }
                else
                {
                    _wasMouseLeftDown = false;
                    _pendingSelCheckAt = DateTime.MinValue;
                    _pendingSelRetries = 0;
                }

                // 3) 纯 Win32 键盘与光标活动检测：
                //    - 任意 1px 鼠标微移均视作鼠标活动，彻底杜绝鼠标轻微抖动被误判成“打字”而关闭划词条/预润色卡！
                //    - 划词条可见时，仅当按 Esc 或实测 Outlook 选区确实已消失（被键入覆盖/取消）才收起，绝不无故消失！
                if (!ownFg && !_popover.IsVisible)
                {
                    if (NativeWin32.IsEscapeDownOrPressed())
                    {
                        ClearActiveSelectionTracking();
                        if (_selBar.IsVisible) _selBar.Hide();
                        if (_quickPreview.IsVisible) HideQuickPreview(true);
                    }

                    uint inputTick = NativeWin32.GetLastInputTick();
                    bool mouseMoved = (curMouse.X != _lastMouseSample.X) || (curMouse.Y != _lastMouseSample.Y);
                    bool altOrCtrl = NativeWin32.IsAltOrCtrlDown();
                    bool recentMouseActivity = mouseDown || mouseJustReleased || mouseMoved || (now - _lastMouseUpAt).TotalMilliseconds < 280;
                    bool keyboardActive = _lastInputTick != 0 && inputTick != _lastInputTick && !recentMouseActivity && !altOrCtrl;
                    _lastInputTick = inputTick;
                    _lastMouseSample = curMouse;

                    bool caretMoved = false;
                    if (snap.HasCaretRect && !snap.CaretScreenRect.IsEmpty)
                    {
                        caretMoved = _lastCaretSample.IsEmpty
                            || Math.Abs(snap.CaretScreenRect.Right - _lastCaretSample.Right) > 3
                            || Math.Abs(snap.CaretScreenRect.Top - _lastCaretSample.Top) > 3;
                        if (caretMoved) _lastCaretSample = snap.CaretScreenRect;
                    }

                    if (keyboardActive)
                    {
                        if (_selBar.IsVisible)
                        {
                            // 二次确认 Outlook 中的选区是否真的已被打字覆盖/取消；若文字依然处于选中状态（例如滚轮或微抖），绝不误关！
                            if ((now - _selBarShownAt).TotalMilliseconds > 250)
                            {
                                var checkSel = _bridge.ReadCurrentSelectionQuick();
                                if (checkSel == null || string.IsNullOrWhiteSpace(checkSel.Text) || checkSel.Text.Length < 3)
                                {
                                    ClearActiveSelectionTracking();
                                    _selBar.Hide();
                                    _lastActivityAt = now;
                                    _dirtyForLiveCheck = true;
                                    _prePolishClean = false;
                                }
                            }
                        }
                        else
                        {
                            _lastActivityAt = now;
                            _dirtyForLiveCheck = true;
                            _prePolishClean = false;
                            if (_quickPreview.IsVisible && !onOwnOverlay) HideQuickPreview(true);
                            else if (_prePolishCts != null) { try { _prePolishCts.Cancel(); } catch { } _prePolishCts = null; }
                        }
                    }
                    else if (caretMoved && !recentMouseActivity && !altOrCtrl && !_selBar.IsVisible)
                    {
                        _lastActivityAt = now;
                        _dirtyForLiveCheck = true;
                        _prePolishClean = false;
                        if (_quickPreview.IsVisible && !onOwnOverlay) HideQuickPreview(true);
                        else if (_prePolishCts != null) { try { _prePolishCts.Cancel(); } catch { } _prePolishCts = null; }
                    }
                }

                // 4) 停顿满 PauseMs 后触发：优先「静默后台预润色 (Alt+Enter 零点击替换)」，关闭时回退「静默语法检查」
                if (!ownFg && !_popover.IsVisible && !_quickPreview.IsVisible && !_selBar.IsVisible && !string.IsNullOrWhiteSpace(_settings.ApiKey) && !_checkingLive && _dirtyForLiveCheck)
                {
                    if ((now - _lastActivityAt).TotalMilliseconds >= _settings.PauseMs)
                    {
                        _dirtyForLiveCheck = false;
                        var fresh = _bridge.Poll(true);
                        if (fresh != null && fresh.IsCompose)
                        {
                            if (_settings.AutoPrePolish)
                                RunAutoPrePolishAsync(fresh);
                            else if (_settings.LiveEnabled)
                                CheckDraftDiffAfterPause(fresh);
                        }
                    }
                }
            }
            else if (!ownFg)
            {
                _wasMouseLeftDown = false;
                _pendingSelCheckAt = DateTime.MinValue;
                ClearActiveSelectionTracking();
                if (_selBar.IsVisible) _selBar.Hide();
                HideQuickPreview(true);
                if (!_settings.AlwaysShowOrb && !_manualSummoned)
                {
                    if (_popover.IsVisible) _popover.Hide();
                    if (_dock.IsVisible) _dock.Hide();
                }
            }
        }

        /// <summary>
        /// 鼠标停留在选中文字上满 0.6 秒触发：仅润色选中的片段，并在选区旁弹出微建议卡（Alt+Enter 或单击零等待替换选区）
        /// </summary>
        private async void RunSelectionHoverPolishAsync(OutlookSnapshot snap, SelectionInfo selInfo, System.Windows.Point fallbackMouse)
        {
            string selText = (selInfo.Text ?? "").Trim();
            if (selText.Length < 3 || selText.Length > 1400) return;

            if (_prePolishCts != null) { try { _prePolishCts.Cancel(); } catch { } }
            var cts = new CancellationTokenSource();
            _prePolishCts = cts;

            _checkingLive = true;
            if (_selBar.IsVisible) _selBar.SetHoverBusy(true);
            UpdateDockBadge();
            try
            {
                var res = await AiClient.QuickPolishAsync(selText, snap.Subject, snap.Quoted, _settings, cts.Token, true);
                if (cts.IsCancellationRequested || snap.DocKey != _lastDocKey || _popover.IsVisible || _bridge.IsOwnWindowForeground())
                    return;

                var liveNow = _bridge.Poll(false);
                if (liveNow == null || !liveNow.IsCompose || liveNow.DocKey != snap.DocKey)
                    return;

                // 再次确认用户没有取消选中
                var verifySel = _bridge.ReadCurrentSelectionQuick();
                if (verifySel == null || string.IsNullOrWhiteSpace(verifySel.Text) || verifySel.Text.Length < 3)
                    return;

                res.IsSelectionMode = true;
                if (res.Changed)
                {
                    _prePolishClean = false;
                    if (_selBar.IsVisible) _selBar.Hide();
                    var bounds = verifySel.HasRect ? verifySel.BoundsScreenRect : (selInfo.HasRect ? selInfo.BoundsScreenRect : _activeSelectionBounds);
                    _quickPreview.ShowNearSelection(bounds, fallbackMouse, res);
                    SetAcceptHotkeyActive(true);
                }
                else
                {
                    _prePolishClean = true;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                if (_prePolishCts == cts) _prePolishCts = null;
                _selBar.SetHoverBusy(false);
                _checkingLive = false;
                UpdateDockBadge();
            }
        }

        private async void RunAutoPrePolishAsync(OutlookSnapshot snap)
        {
            string body = (snap.BodyNoSignature ?? "").Trim();
            if (body.Length < 8 || body.Length > 1400) return;
            if (_prevBody != null && body == _prevBody) return;

            string norm = TextUtil.Normalize(body);
            if (norm == _lastPrePolishedBody) return;

            // 至少包含 2 个英文词 或 3 个中文汉字，避免对纯问候/单号误触发
            int cjkCount = System.Text.RegularExpressions.Regex.Matches(body, @"[\u3400-\u9FFF]").Count;
            int latinWords = System.Text.RegularExpressions.Regex.Matches(body, @"[A-Za-z]{2,}").Count;
            if (cjkCount < 3 && latinWords < 2) return;

            _prevBody = body;
            if (_prePolishCts != null) { try { _prePolishCts.Cancel(); } catch { } }
            var cts = new CancellationTokenSource();
            _prePolishCts = cts;

            _checkingLive = true;
            UpdateDockBadge();
            try
            {
                var res = await AiClient.QuickPolishAsync(body, snap.Subject, snap.Quoted, _settings, cts.Token);
                if (cts.IsCancellationRequested || snap.DocKey != _lastDocKey || _dirtyForLiveCheck || _popover.IsVisible || _bridge.IsOwnWindowForeground())
                    return;

                var liveNow = _bridge.Poll(false);
                if (liveNow == null || !liveNow.IsCompose || liveNow.DocKey != snap.DocKey)
                    return;

                _lastPrePolishedBody = norm;
                if (res.Changed)
                {
                    _prePolishClean = false;
                    if (!_dock.IsVisible) _dock.Show();
                    _quickPreview.ShowBelowDock(_dock, res);
                    SetAcceptHotkeyActive(true);
                }
                else
                {
                    _prePolishClean = true;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                if (_prePolishCts == cts) _prePolishCts = null;
                _checkingLive = false;
                UpdateDockBadge();
            }
        }

        private void CheckDraftDiffAfterPause(OutlookSnapshot snap)
        {
            string curBody = snap.BodyNoSignature ?? "";
            if (_prevBody == null) { _prevBody = curBody; return; }
            if (curBody == _prevBody) return;

            var oldSet = new HashSet<string>(TextUtil.SegmentSentences(_prevBody).Select(s => TextUtil.Normalize(s.Text)));
            var curSents = TextUtil.SegmentSentences(curBody);
            var newOnes = curSents.Where(s => TextUtil.IsCheckableEnglish(s.Text) && !oldSet.Contains(TextUtil.Normalize(s.Text))).ToList();
            _prevBody = curBody;

            var present = new HashSet<string>(curSents.Select(s => TextUtil.Normalize(s.Text)));
            int removed = _activeCards.RemoveAll(c => !present.Contains(TextUtil.Normalize(c.Original)));
            if (removed > 0)
            {
                _popover.SetCheckCards(_activeCards, "");
                UpdateDockBadge();
            }

            if (newOnes.Count == 0 || newOnes.Count > 6) return;
            var batch = new List<SentenceItem>();
            foreach (var s in newOnes)
            {
                string k = TextUtil.Normalize(s.Text);
                if (_checkedClean.Contains(k) || _cache.ContainsKey(k) || _dismissedKeys.Contains(k)) continue;
                batch.Add(new SentenceItem { Text = s.Text });
                if (batch.Count >= 4) break;
            }
            if (batch.Count > 0) RunLiveCheckBatchAsync(batch, snap.Subject, snap.Quoted);
        }

        private void ResetDraftWatcher(string initialBody)
        {
            _prevBody = initialBody ?? "";
            _activeCards.Clear();
            _dismissedKeys.Clear();
            _popover.SetCheckCards(_activeCards, "");
            UpdateDockBadge();
        }

        private async void RunLiveCheckBatchAsync(List<SentenceItem> batch, string subject, string quoted)
        {
            _checkingLive = true;
            UpdateDockBadge();
            try
            {
                var outRes = await AiClient.CheckSentencesAsync(batch, subject, quoted, _settings, false, CancellationToken.None);
                var byId = outRes.Results.ToDictionary(r => r.Id, r => r);
                for (int i = 0; i < batch.Count; i++)
                {
                    string k = TextUtil.Normalize(batch[i].Text);
                    CheckCardResult found;
                    if (byId.TryGetValue(i + 1, out found))
                    {
                        _cache[k] = found;
                        if (!_dismissedKeys.Contains(k))
                        {
                            _activeCards.RemoveAll(c => TextUtil.Normalize(c.Original) == k);
                            _activeCards.Insert(0, found);
                        }
                    }
                    else
                    {
                        _checkedClean.Add(k);
                    }
                }
                _popover.SetCheckCards(_activeCards, "");
                _popover.UpdateFooterStatus("");
            }
            catch (Exception ex)
            {
                _popover.UpdateFooterStatus("实时检查：" + ex.Message);
            }
            finally
            {
                _checkingLive = false;
                UpdateDockBadge();
            }
        }

        private async void RunFullCheckAsync()
        {
            if (_checkingLive) return;
            var snap = _bridge.Poll(true);
            if (snap == null || !snap.IsCompose)
            {
                _popover.UpdateFooterStatus("请先在 Outlook 打开新建或回复邮件窗口");
                return;
            }
            var sents = TextUtil.SegmentSentences(snap.BodyNoSignature)
                .Where(s => TextUtil.IsCheckableEnglish(s.Text))
                .GroupBy(s => TextUtil.Normalize(s.Text))
                .Select(g => g.First())
                .Take(50)
                .ToList();
            if (sents.Count == 0)
            {
                _popover.SetCheckCards(new List<CheckCardResult>(), "当前邮件里没有需要检查的英文句子。");
                return;
            }
            _checkingLive = true;
            _popover.SetCheckBusy(true);
            UpdateDockBadge();
            try
            {
                var outRes = await AiClient.CheckSentencesAsync(sents, snap.Subject, snap.Quoted, _settings, true, CancellationToken.None);
                _activeCards.Clear();
                _activeCards.AddRange(outRes.Results);
                _popover.SetCheckCards(_activeCards, outRes.Overall);
                _popover.UpdateFooterStatus(outRes.Results.Count > 0 ? "发现 " + outRes.Results.Count + " 处可优化表达" : "未发现语法或表达问题");
            }
            catch (Exception ex)
            {
                _popover.UpdateFooterStatus(ex.Message);
            }
            finally
            {
                _checkingLive = false;
                _popover.SetCheckBusy(false);
                UpdateDockBadge();
            }
        }

        private void UpdateDockBadge()
        {
            if (_checkingLive) { _dock.SetState(OrbVisualState.Checking, 0, "clarity"); return; }
            if (_activeCards.Count > 0)
            {
                _dock.SetState(OrbVisualState.Issues, _activeCards.Count, _activeCards[0].PrimaryType);
                return;
            }
            _dock.SetState((_checkedClean.Count > 0 || _prePolishClean) ? OrbVisualState.Clean : OrbVisualState.Ready, 0, "clarity");
        }

        /// <summary>
        /// 默认稳稳锚定在 Outlook 编辑区右上角（紧邻你正在写的回复行，距离极短且不遮挡文字；右键可切右下角）
        /// </summary>
        private void DockCornerToEditor(Rect editorScreenRect)
        {
            double scale = ThemeColors.GetDpiScale(_dock);
            double edRight = editorScreenRect.Right / scale;
            double edTop = editorScreenRect.Top / scale;
            double edBottom = editorScreenRect.Bottom / scale;
            double w = _dock.ActualWidth > 20 ? _dock.ActualWidth : 104;
            double h = _dock.ActualHeight > 20 ? _dock.ActualHeight : _dock.Height;

            double targetLeft = edRight + _settings.DockOffsetX - w;
            double targetTop = _settings.DockAnchor == "bottom_right"
                ? (edBottom + _settings.DockOffsetY - h)
                : (edTop + _settings.DockOffsetY);

            var scr = Screen.FromPoint(new System.Drawing.Point((int)editorScreenRect.Right - 10, (int)editorScreenRect.Top + 10));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            targetLeft = Math.Max(waL + 6, Math.Min(waR - w - 6, targetLeft));
            targetTop = Math.Max(waT + 6, Math.Min(waB - h - 6, targetTop));

            if (double.IsNaN(_dock.Left) || Math.Abs(_dock.Left - targetLeft) > 2) _dock.Left = targetLeft;
            if (double.IsNaN(_dock.Top) || Math.Abs(_dock.Top - targetTop) > 2) _dock.Top = targetTop;
        }

        private void PlaceDockDefault()
        {
            var wa = SystemParameters.WorkArea;
            _dock.Left = wa.Right - 120;
            _dock.Top = wa.Top + 80;
        }

        private void ShowBalloon(string title, string text)
        {
            try { _tray.ShowBalloonTip(3500, title, text, ToolTipIcon.Info); } catch { }
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 32, 32), System.Drawing.Color.FromArgb(59, 108, 231), System.Drawing.Color.FromArgb(79, 70, 229), 45f))
                    g.FillEllipse(bg, 1, 1, 30, 30);
                using (var f = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("M", f, System.Drawing.Brushes.White, new RectangleF(0, 1, 32, 31), sf);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private void RunDemoMode(string shotDir)
        {
            _settings.ApiKey = "sk-demo";
            _activeCards.Add(new CheckCardResult
            {
                Id = 1,
                Original = "Please kindly be noted that we still did not receive the updated ETD and draft B/L for PO 4500123.",
                Corrected = "Please note that we have not yet received the updated ETD and draft B/L for PO 4500123.",
                Changed = true,
                PrimaryType = "clarity",
                CategoryLabel = "Clarity · 商务表达优化",
                Better = "Following up on PO 4500123—could you confirm the updated ETD and share the draft B/L today?",
                BetterExplain = "结论前置且去中式客套，更符合欧美采购经理语气",
                Issues = new List<IssueDetail>
                {
                    new IssueDetail { Type = "clarity", Original = "Please kindly be noted", Suggestion = "Please note", Explain = "去掉中式叠加敬语，简洁自然" },
                    new IssueDetail { Type = "grammar", Original = "still did not receive", Suggestion = "have not yet received", Explain = "用现在完成时更贴合未收到现状" }
                }
            });
            _dock.SetState(OrbVisualState.Ready, 0, "clarity");
            _dock.Left = 520;
            _dock.Top = 120;
            _dock.Show();

            _quickPreview.ShowBelowDock(_dock, new QuickPolishResult
            {
                Changed = true,
                Original = "Hello Everyone, have your been ever here before",
                Polished = "Hi everyone, has anyone been here before?"
            });

            _selBar.ShowAbovePoint(new System.Windows.Point(420, 260), "Please kindly be noted PO 4500123");

            _popover.SetCheckCards(_activeCards, "");
            _popover.ShowDemoRewrite(
                "Once the new SKU is created in NetSuite, please send it to me and I will update the PO accordingly.",
                new RewriteResult
                {
                    Versions = new List<RewriteVersion>
                    {
                        new RewriteVersion { Direction = "executive", Label = "商务地道", Text = "Once the new SKU is created in NetSuite, please send it to me and I will update the PO accordingly." },
                        new RewriteVersion { Direction = "diplomatic", Label = "高情商委婉", Text = "Thanks for clarifying. Once the new SKU has been set up in NetSuite, could you please share it with me? I will then update the PO right away." },
                        new RewriteVersion { Direction = "concise", Label = "干练高效", Text = "Please share the new NetSuite SKU once created; I will update the PO." }
                    }
                }, true);
            _popover.SwitchTab("rewrite");
            _popover.Left = 60;
            _popover.Top = 80;
            _popover.Show();

            if (!string.IsNullOrEmpty(shotDir))
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                t.Tick += (s, e) =>
                {
                    t.Stop();
                    try
                    {
                        Directory.CreateDirectory(shotDir);
                        SaveVisualPng(_dock, Path.Combine(shotDir, "dock_pill.png"));
                        SaveVisualPng(_quickPreview, Path.Combine(shotDir, "quick_preview.png"));
                        SaveVisualPng(_selBar, Path.Combine(shotDir, "selection_bar.png"));
                        SaveVisualPng(_popover, Path.Combine(shotDir, "popover_short.png"));

                        // 再测试长邮件自适应宽高度
                        _popover.ShowDemoRewrite(
                            "Long trade email",
                            new RewriteResult
                            {
                                Versions = new List<RewriteVersion>
                                {
                                    new RewriteVersion
                                    {
                                        Direction = "executive",
                                        Label = "商务地道",
                                        Text = "Hi Justin,\n\nThank you for the container update on PO 4500123. Please note that our team does not assign new SKU numbers directly; once the NetSuite team sets up the new SKU for the Ecuador-origin shrimp, please share the code with us so we can update the PO and confirm the revised ETD.\n\nTo avoid any detention or demurrage charges at destination, we would appreciate receiving the draft B/L and packing list by 5:00 PM Friday.\n\nPlease let me know if any additional documentation is needed on our end."
                                    },
                                    new RewriteVersion { Direction = "diplomatic", Label = "高情商委婉", Text = "Hi Justin, appreciate the container update..." },
                                    new RewriteVersion { Direction = "concise", Label = "干练高效", Text = "Hi Justin, please send the new NetSuite SKU and draft B/L by 5 PM Friday." }
                                }
                            }, true);
                        _popover.UpdateLayout();
                        SaveVisualPng(_popover, Path.Combine(shotDir, "popover_long.png"));

                        // 再测试深色模式 + 展开态新圆角 ComboBox
                        var darkSettings = new AppSettings { ApiKey = "sk-demo", Theme = "dark", RewriteThinking = false };
                        var darkTheme = ThemeColors.Create(true);
                        _popover.UpdateThemeAndSettings(darkSettings, darkTheme);
                        _popover.ShowDemoRewrite(
                            "Once the new SKU is created in NetSuite, please send it to me and I will update the PO accordingly.",
                            new RewriteResult
                            {
                                Versions = new List<RewriteVersion>
                                {
                                    new RewriteVersion { Direction = "executive", Label = "商务地道", Text = "Once the new SKU is created in NetSuite, please send it to me and I will update the PO accordingly." },
                                    new RewriteVersion { Direction = "diplomatic", Label = "高情商委婉", Text = "Thanks for clarifying. Once set up in NetSuite, could you please share the new SKU?" },
                                    new RewriteVersion { Direction = "concise", Label = "干练高效", Text = "Please share the new NetSuite SKU once created; I will update the PO." }
                                }
                            }, false);
                        _popover.UpdateLayout();
                        SaveVisualPng(_popover, Path.Combine(shotDir, "popover_dark_expanded.png"));
                    }
                    finally { ExitApp(); }
                };
                t.Start();
            }
        }

        private static void SaveVisualPng(Window win, string file)
        {
            win.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(win.ActualWidth * 2));
            int h = Math.Max(1, (int)Math.Ceiling(win.ActualHeight * 2));
            var rtb = new RenderTargetBitmap(w, h, 192, 192, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                dc.DrawRectangle(new VisualBrush(win), null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(file)) enc.Save(fs);
        }

        private void ExitApp()
        {
            try { if (_timer != null) _timer.Stop(); } catch { }
            try { HideQuickPreview(true); } catch { }
            try { SetQuickHotkeyActive(false); } catch { }
            try { if (_hotkeySource != null && _clipboardListenerAdded) NativeWin32.RemoveClipboardFormatListener(_hotkeySource.Handle); } catch { }
            try { if (_hotkeySource != null) NativeWin32.UnregisterHotKey(_hotkeySource.Handle, HotkeyId); } catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            WpfApp.Current.Shutdown();
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool demo = args != null && args.Contains("--demo");
            bool createdNew;
            using (var mutex = new Mutex(true, demo ? "MailPolishDesktop_Demo_" + Guid.NewGuid() : "MailPolishDesktop_SingleInstance_v2", out createdNew))
            {
                if (!createdNew)
                {
                    System.Windows.MessageBox.Show("MailPolish 桌面助手已在后台运行，请按 Ctrl+Shift+M 唤出或查看右下角系统托盘图标。", "MailPolish", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var app = new WpfApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Startup += (s, e) =>
                {
                    var ctrl = new MailPolishController();
                    ctrl.Start(args);
                };
                app.Run();
            }
        }
    }
}
