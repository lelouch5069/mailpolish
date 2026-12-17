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
        private SelectionToolbarWindow _selBar;
        private PopoverWindow _popover;
        private SettingsWindow _settingsWin;
        private NotifyIcon _tray;
        private ToolStripMenuItem _traySelBarItem;
        private DispatcherTimer _timer;
        private HwndSource _hotkeySource;
        private const int HotkeyId = 0x4D50;

        // 静默实时检查状态
        private string _lastDocKey = "";
        private string _prevBody = null;
        private readonly Dictionary<string, CheckCardResult> _cache = new Dictionary<string, CheckCardResult>();
        private readonly HashSet<string> _checkedClean = new HashSet<string>();
        private readonly HashSet<string> _dismissedKeys = new HashSet<string>();
        private readonly List<CheckCardResult> _activeCards = new List<CheckCardResult>();
        private bool _checkingLive = false;
        private bool _hiddenForSession = false;
        private bool _manualSummoned = false;

        // 无闪烁光标停顿计时（仅用于触发静默后台检查，绝不移动或闪烁角落图标！）
        private Rect _lastCaretSample = Rect.Empty;
        private DateTime _lastActivityAt = DateTime.MinValue;
        private bool _dirtyForLiveCheck = false;

        // 划词检测（仅在鼠标左键松开时触发一次，打字期间零开销、零闪烁）
        private bool _wasMouseLeftDown = false;
        private System.Windows.Point _mouseDownPos;
        private DateTime _pendingSelCheckAt = DateTime.MinValue;
        private System.Windows.Point _pendingSelMousePos;

        public void Start(string[] args)
        {
            _settings = SettingsStore.Load();
            _theme = ThemeColors.Create(_settings.Theme == "dark");

            _dock = new FloatingOrbWindow(_theme);
            _dock.SetSelectionBarChecked(_settings.SelectionBarEnabled);
            _dock.SetTopAnchorChecked(_settings.DockAnchor != "bottom_right");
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

            // 120ms 轻量轮询（纯 Win32 检测，打字期间零 Outlook COM 调用、零闪烁）
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _timer.Tick += OnPollTick;
            _timer.Start();

            ShowBalloon("MailPolish 桌面助手已运行", "写完回复后直接点编辑区右上角「✨ 润色」（无需全选，自动跳过签名和历史邮件），或按 Ctrl+Shift+M 一键润色。");
        }

        private void WireEvents()
        {
            _dock.OrbClicked += () =>
            {
                _selBar.Hide();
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
                _popover.TriggerInstantPolish(_dock);
            };

            _dock.QuickChineseClicked += () =>
            {
                _selBar.Hide();
                _bridge.Poll(true);
                OpenPopoverOn("chinese");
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
            };

            _dock.MenuAction += cmd =>
            {
                _selBar.Hide();
                if (cmd == "rewrite") { _popover.TriggerInstantPolish(_dock); }
                else if (cmd == "chinese") { _bridge.Poll(true); OpenPopoverOn("chinese"); }
                else if (cmd == "fullcheck") { _bridge.Poll(true); OpenPopoverOn("check"); RunFullCheckAsync(); }
                else if (cmd == "toggle_selbar") { ToggleSelectionBar(); }
                else if (cmd == "toggle_anchor") { ToggleDockAnchor(); }
                else if (cmd == "settings") { OpenSettings(); }
                else if (cmd == "theme") { ToggleTheme(); }
                else if (cmd == "hide") { _hiddenForSession = true; _manualSummoned = false; _popover.Hide(); _selBar.Hide(); _dock.Hide(); }
            };

            _selBar.ActionSelected += (actionId, selectedText) =>
            {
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
                var latest = _bridge.Poll(true);
                if (latest != null) _prevBody = latest.BodyNoSignature ?? "";
                _dirtyForLiveCheck = false;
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
            menu.Items.Add("✨ 打开改写面板 (Ctrl+Shift+M)", null, (s, e) => SummonManually("rewrite"));
            menu.Items.Add("🔍 立即检查当前 Outlook 邮件", null, (s, e) => { SummonManually("check"); RunFullCheckAsync(); });
            menu.Items.Add("💬 中文直写英文邮件", null, (s, e) => SummonManually("chinese"));
            menu.Items.Add(new ToolStripSeparator());
            _traySelBarItem = new ToolStripMenuItem("⚡ 划词弹出快捷改写条") { Checked = _settings.SelectionBarEnabled };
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
            }
            catch { }
        }

        private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeWin32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                _selBar.Hide();
                if (_popover.IsVisible) { _popover.Hide(); _bridge.RefocusLastOutlook(); }
                else if (_activeCards.Count > 0) SummonManually("check");
                else
                {
                    _hiddenForSession = false;
                    _manualSummoned = true;
                    var snap = _bridge.Poll(true);
                    if (snap != null && snap.IsCompose) DockCornerToEditor(snap.EditorScreenRect);
                    else if (!_dock.IsVisible) PlaceDockDefault();
                    if (!_dock.IsVisible) _dock.Show();
                    _popover.TriggerInstantPolish(_dock);
                }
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
            if (_settingsWin != null && _settingsWin.IsVisible) { _settingsWin.Activate(); return; }
            string exePath = Assembly.GetExecutingAssembly().Location;
            _settingsWin = new SettingsWindow(_settings, _theme, exePath);
            _settingsWin.SettingsSaved += newSettings =>
            {
                _settings = newSettings;
                _theme = ThemeColors.Create(_settings.Theme == "dark");
                _dock.ApplyTheme(_theme);
                _dock.SetSelectionBarChecked(_settings.SelectionBarEnabled);
                if (_traySelBarItem != null) _traySelBarItem.Checked = _settings.SelectionBarEnabled;
                _selBar.ApplyTheme(_theme);
                _popover.UpdateThemeAndSettings(_settings, _theme);
                UpdateDockBadge();
                if (_settings.AlwaysShowOrb && !_dock.IsVisible) { PlaceDockDefault(); _dock.Show(); }
            };
            _settingsWin.Show();
            _settingsWin.Activate();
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

            if (snap != null && snap.IsCompose)
            {
                if (_hiddenForSession && snap.DocKey != _lastDocKey) _hiddenForSession = false;

                if (snap.DocKey != _lastDocKey)
                {
                    _lastDocKey = snap.DocKey;
                    _lastCaretSample = Rect.Empty;
                    _dirtyForLiveCheck = false;
                    _selBar.Hide();
                    ResetDraftWatcher(snap.BodyNoSignature);
                }

                // 1) 角落胶囊：稳稳停靠在编辑区右下角，绝不跟随光标乱跑或闪烁！
                if (!_hiddenForSession)
                {
                    if (!ownFg && !_dock.IsPointerHovering && !_dock.IsUserDragging)
                        DockCornerToEditor(snap.EditorScreenRect);
                    if (!_dock.IsVisible) _dock.Show();
                }

                // 2) 划词快捷条：仅监测鼠标左键在编辑区内的拖拽/双击松手事件
                if (!ownFg && _settings.SelectionBarEnabled && !_popover.IsVisible)
                {
                    bool mouseDown = _bridge.IsMouseLeftDown();
                    if (mouseDown && !_wasMouseLeftDown)
                    {
                        _mouseDownPos = _bridge.GetMouseScreenPos();
                        if (_selBar.IsVisible) _selBar.Hide();
                        _pendingSelCheckAt = DateTime.MinValue;
                    }
                    else if (!mouseDown && _wasMouseLeftDown)
                    {
                        var upPos = _bridge.GetMouseScreenPos();
                        // 松手位置在 Outlook 编辑区内才检查是否有选中文字
                        if (snap.EditorScreenRect.Contains(upPos))
                        {
                            double dragDist = Math.Abs(upPos.X - _mouseDownPos.X) + Math.Abs(upPos.Y - _mouseDownPos.Y);
                            // 拖拽选区 或 双击选词：稍等 70ms 读取选区
                            if (dragDist >= 6 || (now - _lastActivityAt).TotalMilliseconds < 450)
                            {
                                _pendingSelCheckAt = now.AddMilliseconds(70);
                                _pendingSelMousePos = upPos;
                            }
                            else if (_selBar.IsVisible)
                            {
                                _selBar.Hide();
                            }
                        }
                    }
                    _wasMouseLeftDown = mouseDown;

                    if (_pendingSelCheckAt != DateTime.MinValue && now >= _pendingSelCheckAt)
                    {
                        _pendingSelCheckAt = DateTime.MinValue;
                        string sel = _bridge.ReadCurrentSelectionQuick();
                        if (!string.IsNullOrWhiteSpace(sel) && sel.Length >= 4)
                            _selBar.ShowAbovePoint(_pendingSelMousePos, sel);
                        else if (_selBar.IsVisible)
                            _selBar.Hide();
                    }
                }
                else
                {
                    _wasMouseLeftDown = false;
                    _pendingSelCheckAt = DateTime.MinValue;
                }

                // 3) 仅记录光标变动以触发停顿 2 秒后的静默检查（若用户开始打字则顺手隐藏划词条）
                if (!ownFg && snap.HasCaretRect && !snap.CaretScreenRect.IsEmpty)
                {
                    bool caretMoved = _lastCaretSample.IsEmpty
                        || Math.Abs(snap.CaretScreenRect.Right - _lastCaretSample.Right) > 3
                        || Math.Abs(snap.CaretScreenRect.Top - _lastCaretSample.Top) > 3;
                    if (caretMoved)
                    {
                        _lastCaretSample = snap.CaretScreenRect;
                        _lastActivityAt = now;
                        _dirtyForLiveCheck = true;
                        if (_selBar.IsVisible && !_wasMouseLeftDown) _selBar.Hide();
                    }
                }

                // 4) 停顿满 PauseMs 后静默后台检查（打字期间零 COM 调用）
                if (_settings.LiveEnabled && !string.IsNullOrWhiteSpace(_settings.ApiKey) && !_checkingLive && _dirtyForLiveCheck)
                {
                    if ((now - _lastActivityAt).TotalMilliseconds >= _settings.PauseMs)
                    {
                        _dirtyForLiveCheck = false;
                        var fresh = _bridge.Poll(true);
                        if (fresh != null && fresh.IsCompose) CheckDraftDiffAfterPause(fresh);
                    }
                }
            }
            else if (!ownFg)
            {
                _wasMouseLeftDown = false;
                _pendingSelCheckAt = DateTime.MinValue;
                if (_selBar.IsVisible) _selBar.Hide();
                if (!_settings.AlwaysShowOrb && !_manualSummoned)
                {
                    if (_popover.IsVisible) _popover.Hide();
                    if (_dock.IsVisible) _dock.Hide();
                }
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
            _dock.SetState(_checkedClean.Count > 0 ? OrbVisualState.Clean : OrbVisualState.Ready, 0, "clarity");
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
            _dock.SetState(OrbVisualState.Issues, 2, "clarity");
            _dock.Left = 520;
            _dock.Top = 360;
            _dock.Show();

            _selBar.ShowAbovePoint(new System.Windows.Point(420, 260), "Please kindly be noted PO 4500123");

            _popover.SetCheckCards(_activeCards, "");
            _popover.ShowDemoRewrite(
                "Thanks for the update on DA payments.",
                new RewriteResult
                {
                    Versions = new List<RewriteVersion>
                    {
                        new RewriteVersion { Direction = "executive", Label = "商务地道", Text = "Thank you for the update on the DA payments. We have received and noted the details." },
                        new RewriteVersion { Direction = "diplomatic", Label = "高情商委婉", Text = "Appreciate you keeping us in the loop on the DA payments—everything is noted on our end." },
                        new RewriteVersion { Direction = "concise", Label = "干练高效", Text = "Thanks for the DA payment update—received and noted." }
                    }
                });
            _popover.SwitchTab("rewrite");
            _popover.PositionNearOrb(_dock);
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
                        SaveVisualPng(_selBar, Path.Combine(shotDir, "selection_bar.png"));
                        SaveVisualPng(_popover, Path.Combine(shotDir, "popover_rewrite.png"));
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
