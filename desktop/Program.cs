using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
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
        private FloatingOrbWindow _orb;
        private PopoverWindow _popover;
        private SettingsWindow _settingsWin;
        private NotifyIcon _tray;
        private ToolStripMenuItem _trayFollowItem;
        private DispatcherTimer _timer;
        private HwndSource _hotkeySource;
        private const int HotkeyId = 0x4D50;
        private bool _orbManualPinUntilType = false;
        private Rect _rawCaretRect = Rect.Empty;
        private Rect _settledCaretRect = Rect.Empty;
        private DateTime _caretLastMovedAt = DateTime.MinValue;
        private bool _caretPendingMove = false;
        private bool _caretMovedSinceComCheck = false;

        // 实时检查状态
        private string _lastDocKey = "";
        private string _prevBody = null;
        private readonly Dictionary<string, CheckCardResult> _cache = new Dictionary<string, CheckCardResult>();
        private readonly HashSet<string> _checkedClean = new HashSet<string>();
        private readonly HashSet<string> _dismissedKeys = new HashSet<string>();
        private readonly List<CheckCardResult> _activeCards = new List<CheckCardResult>();
        private bool _checkingLive = false;
        private bool _hiddenForSession = false;
        private bool _manualSummoned = false;

        public void Start(string[] args)
        {
            _settings = SettingsStore.Load();
            _theme = ThemeColors.Create(_settings.Theme == "dark");

            _orb = new FloatingOrbWindow(_theme);
            _orb.SetFollowCaretChecked(_settings.FollowCaret);
            _popover = new PopoverWindow(_settings, _theme, _bridge);

            WireEvents();
            SetupTray();
            RegisterGlobalHotkey();

            // 演示/截图校验模式：渲染经典 Grammarly 风格气泡 + 悬浮圆球
            if (args != null && args.Contains("--demo"))
            {
                string shotDir = null;
                int sIdx = Array.IndexOf(args, "--screenshot");
                if (sIdx >= 0 && sIdx + 1 < args.Length) shotDir = args[sIdx + 1];
                RunDemoMode(shotDir);
                return;
            }

            // 初始放置在屏幕右下角，检测到 Outlook 后会自动吸附到邮件编辑框右下角
            PlaceOrbDefault();
            if (_settings.AlwaysShowOrb || string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                _orb.Show();
                if (string.IsNullOrWhiteSpace(_settings.ApiKey))
                {
                    _popover.SwitchTab("check");
                    _popover.PositionNearOrb(_orb);
                    _popover.Show();
                }
            }

            // 200ms 轻量轮询（纯 Win32 检测，打字期间零 Outlook COM 调用，极低 CPU）
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _timer.Tick += OnPollTick;
            _timer.Start();

            ShowBalloon("MailPolish 桌面悬浮助手已运行", "在 Outlook 写邮件停顿后迷你圆球会自动轻跟光标末尾，替换后自动收起浮窗。");
        }

        private void WireEvents()
        {
            _orb.OrbClicked += () =>
            {
                if (_popover.IsVisible)
                {
                    _popover.Hide();
                }
                else
                {
                    // 点击时按需读取最新选区与草稿，平时打字零 COM 开销
                    _bridge.Poll(true);
                    _popover.SwitchTab(_activeCards.Count > 0 ? "check" : "rewrite");
                    _popover.RefreshSourceHint();
                    _popover.PositionNearOrb(_orb);
                    _popover.Show();
                    _popover.Activate();
                }
            };

            _orb.OrbDragged += (left, top) =>
            {
                var snap = _bridge.LastSnapshot;
                if (_settings.FollowCaret)
                {
                    // 跟随光标模式下手动拖动：暂时停留在拖放处，下次继续打字移动光标时再平滑恢复跟随
                    _orbManualPinUntilType = true;
                }
                else if (snap != null && snap.IsCompose)
                {
                    double scale = ThemeColors.GetDpiScale(_orb);
                    double rightDip = (snap.EditorScreenRect.Right) / scale;
                    double bottomDip = (snap.EditorScreenRect.Bottom) / scale;
                    _settings.OrbOffsetX = left - rightDip;
                    _settings.OrbOffsetY = top - bottomDip;
                    SettingsStore.Save(_settings);
                }
                if (_popover.IsVisible) _popover.PositionNearOrb(_orb);
            };

            _orb.MenuAction += cmd =>
            {
                if (cmd == "rewrite") { OpenPopoverOn("rewrite"); }
                else if (cmd == "chinese") { OpenPopoverOn("chinese"); }
                else if (cmd == "fullcheck") { OpenPopoverOn("check"); RunFullCheckAsync(); }
                else if (cmd == "toggle_follow") { ToggleFollowCaret(); }
                else if (cmd == "settings") { OpenSettings(); }
                else if (cmd == "theme") { ToggleTheme(); }
                else if (cmd == "hide") { _hiddenForSession = true; _manualSummoned = false; _popover.Hide(); _orb.Hide(); }
            };

            _popover.OpenSettingsRequested += OpenSettings;
            _popover.RequestFullCheck += () => RunFullCheckAsync();
            _popover.CardResolvedOrDismissed += card =>
            {
                string k = TextUtil.Normalize(card.Original);
                _dismissedKeys.Add(k);
                _activeCards.RemoveAll(c => TextUtil.Normalize(c.Original) == k);
                UpdateOrbBadge();
            };
            _popover.PrefsChanged += s => { _settings = s; };
            _popover.ReplaceSucceeded += () =>
            {
                // 替换完成后重置基准草稿，避免把自己刚替换进去的新英文又送去检查一次
                var latest = _bridge.Poll(true);
                if (latest != null) _prevBody = latest.BodyNoSignature ?? "";
                _caretMovedSinceComCheck = false;
            };
        }

        private void SetupTray()
        {
            _tray = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = "MailPolish 桌面悬浮助手 (DeepSeek Flash)",
                Visible = true
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("✨ 打开悬浮改写面板 (Ctrl+Shift+M)", null, (s, e) => SummonManually("rewrite"));
            menu.Items.Add("🔍 立即检查当前 Outlook 邮件", null, (s, e) => { SummonManually("check"); RunFullCheckAsync(); });
            menu.Items.Add("💬 中文直写英文邮件", null, (s, e) => SummonManually("chinese"));
            menu.Items.Add(new ToolStripSeparator());
            _trayFollowItem = new ToolStripMenuItem("📍 悬浮图标跟随光标末尾") { Checked = _settings.FollowCaret, CheckOnClick = false };
            _trayFollowItem.Click += (s, e) => ToggleFollowCaret();
            menu.Items.Add(_trayFollowItem);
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
                if (_popover.IsVisible) _popover.Hide();
                else SummonManually(_activeCards.Count > 0 ? "check" : "rewrite");
            }
            return IntPtr.Zero;
        }

        private void SummonManually(string tab)
        {
            _hiddenForSession = false;
            _manualSummoned = true;
            var snap = _bridge.Poll(true);
            if (snap != null && snap.IsCompose) PositionOrbForSnapshot(snap, true);
            else if (!_orb.IsVisible) PlaceOrbDefault();
            if (!_orb.IsVisible) _orb.Show();
            OpenPopoverOn(tab);
        }

        private void OpenPopoverOn(string tab)
        {
            if (!_orb.IsVisible) _orb.Show();
            _popover.SwitchTab(tab);
            _popover.RefreshSourceHint();
            _popover.PositionNearOrb(_orb);
            _popover.Show();
            _popover.Activate();
        }

        private void OpenSettings()
        {
            if (_settingsWin != null && _settingsWin.IsVisible) { _settingsWin.Activate(); return; }
            string exePath = Assembly.GetExecutingAssembly().Location;
            _settingsWin = new SettingsWindow(_settings, _theme, exePath);
            _settingsWin.SettingsSaved += newSettings =>
            {
                _settings = newSettings;
                _theme = ThemeColors.Create(_settings.Theme == "dark");
                _orb.ApplyTheme(_theme);
                _orb.SetFollowCaretChecked(_settings.FollowCaret);
                if (_trayFollowItem != null) _trayFollowItem.Checked = _settings.FollowCaret;
                _orbManualPinUntilType = false;
                _popover.UpdateThemeAndSettings(_settings, _theme);
                UpdateOrbBadge();
                if (_settings.AlwaysShowOrb && !_orb.IsVisible) { PlaceOrbDefault(); _orb.Show(); }
            };
            _settingsWin.Show();
            _settingsWin.Activate();
        }

        private void ToggleFollowCaret()
        {
            _settings.FollowCaret = !_settings.FollowCaret;
            _orbManualPinUntilType = false;
            SettingsStore.Save(_settings);
            _orb.SetFollowCaretChecked(_settings.FollowCaret);
            if (_trayFollowItem != null) _trayFollowItem.Checked = _settings.FollowCaret;
            var snap = _bridge.LastSnapshot;
            if (snap != null && snap.IsCompose && _orb.IsVisible) PositionOrbForSnapshot(snap, true);
            _popover.UpdateFooterStatus(_settings.FollowCaret ? "已开启：悬浮图标跟随输入光标末尾" : "已切换：悬浮图标固定在编辑区右下角");
        }

        private void ToggleTheme()
        {
            _settings.Theme = _settings.Theme == "dark" ? "light" : "dark";
            SettingsStore.Save(_settings);
            _theme = ThemeColors.Create(_settings.Theme == "dark");
            _orb.ApplyTheme(_theme);
            _popover.UpdateThemeAndSettings(_settings, _theme);
            UpdateOrbBadge();
        }

        // ---------------------------------------------------------------------
        // 主轮询：追踪 Outlook 写邮件窗口 + 停顿实时检查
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
                    _settledCaretRect = Rect.Empty;
                    _rawCaretRect = Rect.Empty;
                    _caretPendingMove = false;
                    _caretMovedSinceComCheck = false;
                    ResetDraftWatcher(snap.BodyNoSignature);
                }

                // 仅在真正打字光标移动时记录，完全不跟随鼠标移动乱晃
                if (!ownFg && snap.HasCaretRect && !snap.CaretScreenRect.IsEmpty)
                {
                    bool caretMoved = _rawCaretRect.IsEmpty
                        || Math.Abs(snap.CaretScreenRect.Right - _rawCaretRect.Right) > 2
                        || Math.Abs(snap.CaretScreenRect.Top - _rawCaretRect.Top) > 2;
                    if (caretMoved)
                    {
                        _rawCaretRect = snap.CaretScreenRect;
                        _caretLastMovedAt = now;
                        _caretPendingMove = true;
                        _caretMovedSinceComCheck = true;
                        if (_orbManualPinUntilType) _orbManualPinUntilType = false;
                        // 正在连续打字时微微变淡，绝不打扰视线，且暂不移动图标
                        if (_settings.FollowCaret) _orb.SetTypingCalm(true);
                    }
                }

                if (!_hiddenForSession)
                {
                    bool firstShow = !_orb.IsVisible;
                    if (!ownFg && !_orb.IsPointerHovering && !_orb.IsUserDragging && !_popover.IsVisible && !_orbManualPinUntilType)
                    {
                        if (firstShow)
                        {
                            PositionOrbForSnapshot(snap, true);
                            if (snap.HasCaretRect) _settledCaretRect = snap.CaretScreenRect;
                            _caretPendingMove = false;
                            _orb.Show();
                        }
                        else if (_settings.FollowCaret && _caretPendingMove && snap.HasCaretRect)
                        {
                            // 打字停顿 420ms 后才移动一次，彻底告别乱晃；微小移动（同行 36px 内）忽略不抖动
                            double idleCaretMs = (now - _caretLastMovedAt).TotalMilliseconds;
                            if (idleCaretMs >= 420)
                            {
                                _caretPendingMove = false;
                                _orb.SetTypingCalm(false);
                                bool needMove = _settledCaretRect.IsEmpty
                                    || Math.Abs(snap.CaretScreenRect.Top - _settledCaretRect.Top) > 10
                                    || Math.Abs(snap.CaretScreenRect.Right - _settledCaretRect.Right) > 36;
                                if (needMove)
                                {
                                    _settledCaretRect = snap.CaretScreenRect;
                                    DockOrbToCaret(snap.CaretScreenRect, snap.EditorScreenRect, false);
                                }
                            }
                        }
                        else if (!_settings.FollowCaret)
                        {
                            _orb.SetTypingCalm(false);
                            DockOrbToEditor(snap.EditorScreenRect, false);
                        }
                    }
                    else if (firstShow)
                    {
                        PositionOrbForSnapshot(snap, true);
                        _orb.Show();
                    }
                }

                // 性能优化：平时打字零 COM 调用！只有停顿满 PauseMs 后才按需读取一次草稿做实时检查
                if (_settings.LiveEnabled && !string.IsNullOrWhiteSpace(_settings.ApiKey) && !_checkingLive && _caretMovedSinceComCheck)
                {
                    double idleMs = (now - _caretLastMovedAt).TotalMilliseconds;
                    if (idleMs >= _settings.PauseMs)
                    {
                        _caretMovedSinceComCheck = false;
                        var fresh = _bridge.Poll(true);
                        if (fresh != null && fresh.IsCompose)
                            CheckDraftDiffAfterPause(fresh);
                    }
                }
            }
            else if (!ownFg)
            {
                if (!_settings.AlwaysShowOrb && !_manualSummoned)
                {
                    if (_popover.IsVisible) _popover.Hide();
                    if (_orb.IsVisible) _orb.Hide();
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
                UpdateOrbBadge();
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
            UpdateOrbBadge();
        }

        private async void RunLiveCheckBatchAsync(List<SentenceItem> batch, string subject, string quoted)
        {
            _checkingLive = true;
            UpdateOrbBadge();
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
                UpdateOrbBadge();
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
            UpdateOrbBadge();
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
                UpdateOrbBadge();
            }
        }

        private void UpdateOrbBadge()
        {
            if (_checkingLive) { _orb.SetState(OrbVisualState.Checking, 0, "clarity"); return; }
            if (_activeCards.Count > 0)
            {
                _orb.SetState(OrbVisualState.Issues, _activeCards.Count, _activeCards[0].PrimaryType);
                return;
            }
            bool hasChecked = _checkedClean.Count > 0;
            _orb.SetState(hasChecked ? OrbVisualState.Clean : OrbVisualState.Ready, 0, "clarity");
        }

        private void PositionOrbForSnapshot(OutlookSnapshot snap, bool immediate)
        {
            if (_settings.FollowCaret && snap.HasCaretRect && !snap.CaretScreenRect.IsEmpty)
            {
                DockOrbToCaret(snap.CaretScreenRect, snap.EditorScreenRect, immediate);
            }
            else
            {
                DockOrbToEditor(snap.EditorScreenRect, immediate);
            }
        }

        /// <summary>
        /// 跟随光标末尾定位：停靠在当前输入光标右侧（紧邻而不遮字），靠近右边界时自动优雅避让至光标右下方，并带平滑阻尼移动。
        /// </summary>
        private void DockOrbToCaret(Rect caretScreenRect, Rect editorScreenRect, bool immediate)
        {
            double scale = ThemeColors.GetDpiScale(_orb);
            double cRight = caretScreenRect.Right / scale;
            double cTop = caretScreenRect.Top / scale;
            double cBottom = caretScreenRect.Bottom / scale;
            double cCenterY = (cTop + cBottom) * 0.5;

            double edLeft = editorScreenRect.Left / scale;
            double edTop = editorScreenRect.Top / scale;
            double edRight = editorScreenRect.Right / scale;
            double edBottom = editorScreenRect.Bottom / scale;

            // 迷你圆球窗口 38px（实体 26px + 6px 阴影留白），放在光标右侧 +12px，完全不遮挡文字
            double targetLeft = cRight + 12;
            double targetTop = cCenterY - (_orb.Height * 0.5);

            if (targetLeft + _orb.Width > edRight - 4)
            {
                targetLeft = Math.Max(edLeft + 4, Math.Min(cRight - 6, edRight - _orb.Width - 4));
                targetTop = cBottom + 4;
                if (targetTop + _orb.Height > edBottom - 4)
                    targetTop = Math.Max(edTop + 4, cTop - _orb.Height - 4);
            }

            var scr = Screen.FromPoint(new System.Drawing.Point((int)caretScreenRect.Right, (int)caretScreenRect.Bottom));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            targetLeft = Math.Max(waL + 4, Math.Min(waR - _orb.Width - 4, targetLeft));
            targetTop = Math.Max(waT + 4, Math.Min(waB - _orb.Height - 4, targetTop));
            _orb.MoveToSmooth(targetLeft, targetTop, immediate);
        }

        private void DockOrbToEditor(Rect editorScreenRect, bool immediate)
        {
            double scale = ThemeColors.GetDpiScale(_orb);
            double rightDip = editorScreenRect.Right / scale;
            double bottomDip = editorScreenRect.Bottom / scale;
            double left = rightDip + _settings.OrbOffsetX;
            double top = bottomDip + _settings.OrbOffsetY;

            var scr = Screen.FromPoint(new System.Drawing.Point((int)editorScreenRect.Right - 10, (int)editorScreenRect.Bottom - 10));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            left = Math.Max(waL + 4, Math.Min(waR - _orb.Width - 4, left));
            top = Math.Max(waT + 4, Math.Min(waB - _orb.Height - 4, top));
            _orb.MoveToSmooth(left, top, immediate);
        }

        private void PlaceOrbDefault()
        {
            var wa = SystemParameters.WorkArea;
            _orb.Left = wa.Right - _orb.Width - 22;
            _orb.Top = wa.Bottom - _orb.Height - 24;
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
                {
                    g.FillEllipse(bg, 1, 1, 30, 30);
                }
                using (var f = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("M", f, System.Drawing.Brushes.White, new RectangleF(0, 1, 32, 31), sf);
                }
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
            _orb.SetState(OrbVisualState.Issues, 1, "clarity");
            _orb.Left = 560;
            _orb.Top = 360;
            _orb.Show();

            _popover.SetCheckCards(_activeCards, "");
            _popover.SwitchTab("check");
            _popover.PositionNearOrb(_orb);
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
                        SaveVisualPng(_orb, Path.Combine(shotDir, "desktop_orb.png"));
                        SaveVisualPng(_popover, Path.Combine(shotDir, "desktop_popover_check.png"));
                        _popover.SwitchTab("rewrite");
                        _popover.UpdateLayout();
                        SaveVisualPng(_popover, Path.Combine(shotDir, "desktop_popover_rewrite.png"));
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
            {
                dc.DrawRectangle(new VisualBrush(win), null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
            }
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
                    System.Windows.MessageBox.Show("MailPolish 桌面悬浮助手已在后台运行，请按 Ctrl+Shift+M 唤出或查看右下角系统托盘图标。", "MailPolish", MessageBoxButton.OK, MessageBoxImage.Information);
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
