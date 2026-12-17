using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace MailPolishDesktop
{
    public class PopoverWindow : Window
    {
        private AppSettings _settings;
        private ThemeColors _theme;
        private readonly OutlookBridge _bridge;

        private Border _shellBorder;
        private Grid _pointerArrow;
        private Button _tabCheckBtn, _tabRewriteBtn, _tabChineseBtn;
        private UIElement _checkView, _rewriteView, _chineseView;
        private string _activeTab = "rewrite";

        // 实时检查
        private StackPanel _checkBody;
        private List<CheckCardResult> _checkCards = new List<CheckCardResult>();
        private int _checkIndex = 0;
        private string _checkOverall = "";
        private bool _checkBusy = false;

        // 专业改写
        private Border _rwCtrlFullPanel;
        private Border _rwCtrlCompactBar;
        private TextBlock _rwCompactSummary;
        private Button _rwCompactScopeBtn;
        private Button _rwCompactToggleBtn;
        private bool _rwCtrlExpanded = true;
        private Button _rwScopePill;
        private bool _rwPreferWhole = true;
        private WrapPanel _dirChipsPanel;
        private ComboBox _scenarioCombo;
        private ComboBox _strengthCombo;
        private Border _extraFoldPanel;
        private Button _btnToggleExtra;
        private TextBox _extraBox;
        private Button _btnGenerate;
        private StackPanel _rwResultsPanel;
        private RewriteResult _lastRewrite;
        private int _activeVersionIdx = 0;
        private string _lastRewriteSource = "";
        private bool _lastRewriteFromChinese = false;
        private readonly HashSet<int> _diffShownIdx = new HashSet<int>();
        private List<string> _avoidHistory = new List<string>();
        private bool _rwBusy = false;
        private bool _anchorRightAligned = false;

        // 中文直写
        private TextBox _cnInputBox;
        private Button _btnCnGenerate;
        private StackPanel _cnResultsPanel;

        // 底部精简状态条
        private TextBlock _statusText;
        private TextBlock _modelStatusText;
        private ScrollViewer _mainScroll;

        private CancellationTokenSource _activeCts;
        private bool _suppressAutoHide = false;
        private TextBox _streamTextBox;
        private int _streamRenderedCount = 0;
        private string[] _expectedStreamDirs;
        private string[] _expectedStreamLabels;

        public event Action OpenSettingsRequested;
        public event Action RequestFullCheck;
        public event Action<CheckCardResult> CardResolvedOrDismissed;
        public event Action<AppSettings> PrefsChanged;
        public event Action ReplaceSucceeded;

        public PopoverWindow(AppSettings settings, ThemeColors theme, OutlookBridge bridge)
        {
            _settings = settings;
            _theme = theme;
            _bridge = bridge;

            Width = 408;
            MaxHeight = 640;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI");
            FontSize = 13;

            BuildLayout();
            SwitchTab(_activeTab);
            RenderCheckView();
            UpdateFooterStatus("");

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Hide();
                    _bridge.RefocusLastOutlook();
                    return;
                }

                bool hasRewrite = (_activeTab == "rewrite" || _activeTab == "chinese")
                    && _lastRewrite != null && _lastRewrite.Versions.Count > 0
                    && ((_activeTab == "chinese") == _lastRewriteFromChinese);

                if (hasRewrite)
                {
                    bool altDown = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
                    bool ctrlDown = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                    Key k = (e.Key == Key.System) ? e.SystemKey : e.Key;

                    // Alt+1/2/3 或 Ctrl+1/2/3：瞬间切换版本标签
                    if (altDown || ctrlDown)
                    {
                        int pick = -1;
                        if (k == Key.D1 || k == Key.NumPad1) pick = 0;
                        else if (k == Key.D2 || k == Key.NumPad2) pick = 1;
                        else if (k == Key.D3 || k == Key.NumPad3) pick = 2;
                        if (pick >= 0 && pick < _lastRewrite.Versions.Count)
                        {
                            e.Handled = true;
                            _activeVersionIdx = pick;
                            RenderRewriteResults(_lastRewriteFromChinese ? _cnResultsPanel : _rwResultsPanel, _lastRewrite);
                            return;
                        }
                        // Alt+Enter（或非中文输入框内的 Ctrl+Enter）：直接应用当前选中版本
                        if (k == Key.Enter && (altDown || (ctrlDown && !(Keyboard.FocusedElement is TextBox && Keyboard.FocusedElement == _cnInputBox))))
                        {
                            e.Handled = true;
                            int idx = Math.Max(0, Math.Min(_activeVersionIdx, _lastRewrite.Versions.Count - 1));
                            var chosen = _lastRewrite.Versions[idx];
                            RunReplaceSafely(() => _lastRewriteFromChinese
                                ? _bridge.InsertAtCursor(chosen.Text)
                                : _bridge.ReplaceSelectionOrDraft(chosen.Text, _rwPreferWhole));
                            return;
                        }
                    }

                    // 未聚焦文本输入框时，左右方向键也可快速切换版本
                    if (!(Keyboard.FocusedElement is TextBox) && _lastRewrite.Versions.Count > 1)
                    {
                        if (e.Key == Key.Left)
                        {
                            e.Handled = true;
                            _activeVersionIdx = (_activeVersionIdx - 1 + _lastRewrite.Versions.Count) % _lastRewrite.Versions.Count;
                            RenderRewriteResults(_lastRewriteFromChinese ? _cnResultsPanel : _rwResultsPanel, _lastRewrite);
                            return;
                        }
                        if (e.Key == Key.Right)
                        {
                            e.Handled = true;
                            _activeVersionIdx = (_activeVersionIdx + 1) % _lastRewrite.Versions.Count;
                            RenderRewriteResults(_lastRewriteFromChinese ? _cnResultsPanel : _rwResultsPanel, _lastRewrite);
                            return;
                        }
                    }
                }
            };
            Deactivated += (s, e) =>
            {
                if (IsVisible && !_rwBusy && !_checkBusy && !_suppressAutoHide)
                    Hide();
            };
        }

        public void UpdateThemeAndSettings(AppSettings settings, ThemeColors theme)
        {
            _settings = settings;
            _theme = theme;
            BuildLayout();
            SwitchTab(_activeTab);
            RenderCheckView();
            RenderRewriteResults(_rwResultsPanel, _lastRewriteFromChinese ? null : _lastRewrite);
            RenderRewriteResults(_cnResultsPanel, _lastRewriteFromChinese ? _lastRewrite : null);
            UpdateFooterStatus("");
        }

        public void ShowDemoRewrite(string source, RewriteResult demo, bool collapsedControls = true)
        {
            _lastRewriteSource = source;
            _lastRewriteFromChinese = false;
            _lastRewrite = demo;
            _activeVersionIdx = 0;
            _diffShownIdx.Clear();
            SetRewriteControlsExpanded(!collapsedControls);
            RenderRewriteResults(_rwResultsPanel, demo);
        }

        public void SetCheckCards(List<CheckCardResult> cards, string overall)
        {
            _checkCards = cards ?? new List<CheckCardResult>();
            _checkOverall = overall ?? "";
            if (_checkIndex >= _checkCards.Count) _checkIndex = 0;
            RenderCheckView();
        }

        public void SetCheckBusy(bool busy)
        {
            _checkBusy = busy;
            RenderCheckView();
        }

        public void SwitchTab(string tab)
        {
            _activeTab = tab;
            if (_checkView != null) _checkView.Visibility = tab == "check" ? Visibility.Visible : Visibility.Collapsed;
            if (_rewriteView != null) _rewriteView.Visibility = tab == "rewrite" ? Visibility.Visible : Visibility.Collapsed;
            if (_chineseView != null) _chineseView.Visibility = tab == "chinese" ? Visibility.Visible : Visibility.Collapsed;
            StyleTabButton(_tabCheckBtn, tab == "check");
            StyleTabButton(_tabRewriteBtn, tab == "rewrite");
            StyleTabButton(_tabChineseBtn, tab == "chinese");
            RefreshSourceHint();
            AdaptWindowToContent();
            if (tab == "chinese" && _cnInputBox != null) _cnInputBox.Focus();
        }

        public void RefreshSourceHint()
        {
            if (_rwScopePill == null) return;
            var snap = _bridge.LastSnapshot;
            string label;
            string tip;
            bool enabled;
            if (snap == null || !snap.IsCompose)
            {
                label = "未连接 Outlook";
                tip = "请先在 Outlook 打开新建或回复窗口";
                enabled = false;
            }
            else
            {
                bool hasSel = !string.IsNullOrWhiteSpace(snap.SelectedText);
                if (!hasSel) _rwPreferWhole = true;
                enabled = hasSel;
                if (hasSel && !_rwPreferWhole)
                {
                    int wc = WordCount(snap.SelectedText);
                    label = "选区 · " + wc + "词";
                    tip = "当前改写选中文字（点击可切换整封正文）";
                }
                else
                {
                    int wc = WordCount(snap.BodyNoSignature);
                    label = "正文 · " + wc + "词";
                    tip = hasSel ? "当前改写整封正文（点击可切回选区）" : "自动保留签名、分割线与历史邮件";
                }
            }
            _rwScopePill.Content = label;
            _rwScopePill.ToolTip = tip;
            _rwScopePill.IsEnabled = enabled;
            if (_rwCompactScopeBtn != null)
            {
                _rwCompactScopeBtn.Content = label;
                _rwCompactScopeBtn.ToolTip = tip;
                _rwCompactScopeBtn.IsEnabled = enabled;
            }
            UpdateCompactSummary();
        }

        private void UpdateCompactSummary()
        {
            if (_rwCompactSummary == null) return;
            string dirLabel = _settings.LastDirection == "multi" ? "多方向" : AiClient.GetDirection(_settings.LastDirection).Label;
            string scLabel = AiClient.GetScenario(_settings.LastScenario).Label;
            _rwCompactSummary.Text = dirLabel + " · " + scLabel;
        }

        private void SetRewriteControlsExpanded(bool expanded)
        {
            _rwCtrlExpanded = expanded;
            if (_rwCtrlFullPanel != null) _rwCtrlFullPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (_rwCtrlCompactBar != null) _rwCtrlCompactBar.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            if (_rwCompactToggleBtn != null) _rwCompactToggleBtn.Content = expanded ? "收起 ▴" : "调参 ▾";
            UpdateCompactSummary();
            AdaptWindowToContent();
        }

        private static int WordCount(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            return s.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
        }

        /// <summary>
        /// 写完回复后一键直达：无需手动全选，自动抓取你的整段回复（跳过签名和历史往来邮件）并立刻开始生成改写！
        /// </summary>
        public void TriggerInstantPolish(FloatingOrbWindow dock, bool forceMulti = false)
        {
            if (forceMulti && _settings.LastDirection != "multi")
            {
                _settings.LastDirection = "multi";
                SavePrefs();
                BuildDirectionChips();
                UpdateGenerateLabel();
            }
            var snap = _bridge.Poll(true);
            SwitchTab("rewrite");
            if (snap != null && snap.IsCompose)
            {
                bool hasSel = !string.IsNullOrWhiteSpace(snap.SelectedText);
                _rwPreferWhole = !hasSel;
                RefreshSourceHint();
                PositionNearOrb(dock);
                Show();
                Activate();

                string text = hasSel ? snap.SelectedText : snap.BodyNoSignature;
                if (!string.IsNullOrWhiteSpace(text))
                    RunRewriteWithCustomSource(text.Trim(), false, false);
                else
                    UpdateFooterStatus("请先写下你的回复内容，或切到「中→英」直接生成");
            }
            else
            {
                RefreshSourceHint();
                PositionNearOrb(dock);
                Show();
                Activate();
                UpdateFooterStatus("请先在 Outlook 打开新建或回复邮件窗口");
            }
        }

        public void TriggerSelectionAction(string actionId, string selectedText, Point anchorScreenPx)
        {
            if (string.IsNullOrWhiteSpace(selectedText)) return;
            _rwPreferWhole = false;
            if (_bridge.LastSnapshot != null) _bridge.LastSnapshot.SelectedText = selectedText.Trim();
            PositionNearPoint(anchorScreenPx);

            if (actionId == "check")
            {
                SwitchTab("check");
                Show();
                Activate();
                RunQuickCheckSelectionAsync(selectedText);
                return;
            }

            _settings.LastDirection = actionId;
            SavePrefs();
            BuildDirectionChips();
            UpdateGenerateLabel();
            SwitchTab("rewrite");
            RefreshSourceHint();
            Show();
            Activate();
            RunRewriteWithCustomSource(selectedText, false, false);
        }

        private async void RunQuickCheckSelectionAsync(string selectedText)
        {
            if (_checkBusy) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey)) { RenderCheckView(); return; }
            var sents = TextUtil.SegmentSentences(selectedText).Where(s => TextUtil.IsCheckableEnglish(s.Text)).Take(12).ToList();
            if (sents.Count == 0) sents.Add(new SentenceItem { Text = selectedText.Trim() });

            _checkBusy = true;
            RenderCheckView();
            try
            {
                var snap = _bridge.LastSnapshot;
                var outRes = await AiClient.CheckSentencesAsync(
                    sents, snap != null ? snap.Subject : "", snap != null ? snap.Quoted : "", _settings, false, CancellationToken.None);
                _checkCards = outRes.Results;
                _checkIndex = 0;
                _checkOverall = outRes.Results.Count == 0 ? "表达流畅，未发现明显问题" : "";
            }
            catch (Exception ex) { UpdateFooterStatus(ex.Message); }
            finally { _checkBusy = false; RenderCheckView(); }
        }

        public void PositionNearPoint(Point screenPx)
        {
            UpdateLayout();
            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 80 ? ActualHeight : 340;
            double scale = ThemeColors.GetDpiScale(this);
            double mx = screenPx.X / scale;
            double my = screenPx.Y / scale;

            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPx.X, (int)screenPx.Y));
            double waL = screen.WorkingArea.Left / scale;
            double waT = screen.WorkingArea.Top / scale;
            double waR = screen.WorkingArea.Right / scale;
            double waB = screen.WorkingArea.Bottom / scale;

            double left = Math.Max(waL + 10, Math.Min(waR - w - 10, mx - w * 0.45));
            double top = my + 16;
            if (top + h > waB - 10) top = Math.Max(waT + 10, my - h - 16);

            Left = left;
            Top = top;
            _anchorRightAligned = false;
            if (_pointerArrow != null) _pointerArrow.Visibility = Visibility.Collapsed;
        }

        public void PositionNearOrb(FloatingOrbWindow orb)
        {
            if (orb == null) return;
            UpdateLayout();
            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 80 ? ActualHeight : 360;

            double scale = ThemeColors.GetDpiScale(orb);
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(orb.Left * scale), (int)(orb.Top * scale)));
            double waL = screen.WorkingArea.Left / scale;
            double waT = screen.WorkingArea.Top / scale;
            double waR = screen.WorkingArea.Right / scale;
            double waB = screen.WorkingArea.Bottom / scale;

            double orbRight = orb.Left + (orb.ActualWidth > 20 ? orb.ActualWidth : 90);
            double orbBottom = orb.Top + (orb.ActualHeight > 20 ? orb.ActualHeight : orb.Height);
            bool inUpperHalf = (orb.Top - waT) < (waB - waT) * 0.45;

            double left;
            double top;
            bool arrowRight = false;

            if (inUpperHalf)
            {
                // 顶部停靠模式：紧贴胶囊正下方右对齐展开（左侧完全露出你写的回复，右侧紧邻展示改写卡片，对照极方便）
                left = orbRight - w + 10;
                top = orbBottom - 4;
                if (left < waL + 8) left = waL + 8;
                if (left + w > waR - 8) left = Math.Max(waL + 8, waR - w - 8);
                if (top + h > waB - 8) top = Math.Max(waT + 8, waB - h - 8);
            }
            else
            {
                left = orb.Left - w + 4;
                arrowRight = true;
                if (left < waL + 8) { left = orbRight - 4; arrowRight = false; }
                if (left + w > waR - 8) left = Math.Max(waL + 8, waR - w - 8);
                top = orbBottom - h + 10;
                if (top < waT + 10) top = waT + 10;
                if (top + h > waB - 10) top = Math.Max(waT + 10, waB - h - 10);
            }

            Left = left;
            Top = top;
            _anchorRightAligned = inUpperHalf;
            if (_pointerArrow != null) _pointerArrow.Visibility = arrowRight ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 按当前内容多少自适应调节窗口宽度与高度，并自动贴紧屏幕工作区避免底部裁切或多余留白
        /// </summary>
        private void AdaptWindowToContent()
        {
            double scale = ThemeColors.GetDpiScale(this);
            double refX = double.IsNaN(Left) ? 600 : (Left + (ActualWidth > 40 ? ActualWidth * 0.5 : Width * 0.5)) * scale;
            double refY = double.IsNaN(Top) ? 300 : (Top + 60) * scale;
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)refX, (int)refY));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;
            double waH = Math.Max(360, waB - waT);
            double waW = Math.Max(460, waR - waL);

            double maxWinH = Math.Min(640, Math.Max(300, waH * 0.78));
            MaxHeight = maxWinH;
            if (_mainScroll != null) _mainScroll.MaxHeight = Math.Max(180, maxWinH - 96);

            double targetW = 408;
            if (_activeTab == "rewrite")
            {
                if (_rwCtrlExpanded && (_lastRewrite == null || _lastRewriteFromChinese || _lastRewrite.Versions.Count == 0))
                {
                    targetW = 420;
                }
                else if (_lastRewrite != null && !_lastRewriteFromChinese && _lastRewrite.Versions.Count > 0)
                {
                    int idx = Math.Max(0, Math.Min(_activeVersionIdx, _lastRewrite.Versions.Count - 1));
                    string txt = _lastRewrite.Versions[idx].Text ?? "";
                    int lines = txt.Split('\n').Length;
                    int len = txt.Length;
                    if (len > 340 || lines >= 5) targetW = 512;
                    else if (len > 150 || lines >= 3) targetW = 452;
                    else targetW = _rwCtrlExpanded ? 424 : 408;
                }
                else if (_rwCtrlExpanded)
                {
                    targetW = 424;
                }
            }
            else if (_activeTab == "chinese")
            {
                if (_lastRewrite != null && _lastRewriteFromChinese && _lastRewrite.Versions.Count > 0)
                {
                    int idx = Math.Max(0, Math.Min(_activeVersionIdx, _lastRewrite.Versions.Count - 1));
                    string txt = _lastRewrite.Versions[idx].Text ?? "";
                    targetW = (txt.Length > 340 || txt.Split('\n').Length >= 5) ? 512 : (txt.Length > 150 ? 452 : 412);
                }
                else
                {
                    targetW = 408;
                }
            }
            else if (_activeTab == "check")
            {
                if (_checkCards.Count > 0 && _checkIndex < _checkCards.Count)
                {
                    int len = (_checkCards[_checkIndex].Original ?? "").Length;
                    targetW = len > 240 ? 480 : (len > 130 ? 436 : 400);
                }
                else
                {
                    targetW = 392;
                }
            }

            targetW = Math.Min(targetW, waW - 24);
            double prevW = ActualWidth > 50 ? ActualWidth : Width;
            if (Math.Abs(Width - targetW) > 1)
            {
                double prevRight = Left + prevW;
                Width = targetW;
                if (_anchorRightAligned && !double.IsNaN(prevRight) && IsVisible)
                    Left = Math.Max(waL + 8, Math.Min(waR - targetW - 8, prevRight - targetW));
            }

            // 重新确保高度按内容自适应收放（防止 DragMove 后 WPF 锁定旧高度）
            SizeToContent = SizeToContent.Height;
            InvalidateMeasure();

            if (IsVisible)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        UpdateLayout();
                        double curW = ActualWidth > 50 ? ActualWidth : Width;
                        double curH = ActualHeight > 40 ? ActualHeight : 240;
                        if (!double.IsNaN(Left))
                        {
                            if (Left + curW > waR - 8) Left = Math.Max(waL + 8, waR - curW - 8);
                            if (Left < waL + 8) Left = waL + 8;
                        }
                        if (!double.IsNaN(Top))
                        {
                            if (Top + curH > waB - 8) Top = Math.Max(waT + 8, waB - curH - 8);
                            if (Top < waT + 8) Top = waT + 8;
                        }
                    }
                    catch { }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        // ---------------------------------------------------------------------
        // 极简整体框架
        // ---------------------------------------------------------------------
        private void BuildLayout()
        {
            var outer = new Grid { Margin = new Thickness(12, 10, 14, 14) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });

            _shellBorder = new Border
            {
                Background = _theme.Bg,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                CacheMode = new BitmapCache(2.0),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 3,
                    Opacity = _theme.IsDark ? 0.42 : 0.14,
                    Direction = 270
                }
            };
            Grid.SetColumn(_shellBorder, 0);

            _pointerArrow = new Grid { Width = 10, Height = 16, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-2, 0, 0, 26) };
            _pointerArrow.Children.Add(new Polygon { Points = new PointCollection { new Point(0, 0), new Point(9, 8), new Point(0, 16) }, Fill = _theme.Bg });
            _pointerArrow.Children.Add(new Polyline { Points = new PointCollection { new Point(1, 0), new Point(9, 8), new Point(1, 16) }, Stroke = _theme.Border, StrokeThickness = 1 });
            Grid.SetColumn(_pointerArrow, 1);

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 顶栏：极简 3 标签 + 设置 + 关闭
            var header = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(14, 14, 0, 0),
                Padding = new Thickness(10, 7, 8, 7)
            };
            header.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); SizeToContent = SizeToContent.Height; } catch { } } };

            var headDock = new DockPanel();
            var rightIcons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightIcons, Dock.Right);
            var btnSet = MakeIconBtn("⚙", "设置");
            btnSet.Click += (s, e) => { _suppressAutoHide = true; if (OpenSettingsRequested != null) OpenSettingsRequested(); _suppressAutoHide = false; };
            var btnClose = MakeIconBtn("✕", "关闭 (Esc)");
            btnClose.Click += (s, e) => { Hide(); _bridge.RefocusLastOutlook(); };
            rightIcons.Children.Add(btnSet);
            rightIcons.Children.Add(btnClose);
            headDock.Children.Add(rightIcons);

            var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _tabRewriteBtn = MakeTabBtn("✨ 改写", "rewrite");
            _tabCheckBtn = MakeTabBtn("检查", "check");
            _tabChineseBtn = MakeTabBtn("中→英", "chinese");
            tabStrip.Children.Add(_tabRewriteBtn);
            tabStrip.Children.Add(_tabCheckBtn);
            tabStrip.Children.Add(_tabChineseBtn);
            headDock.Children.Add(tabStrip);
            header.Child = headDock;
            Grid.SetRow(header, 0);
            mainGrid.Children.Add(header);

            // 主滚动区
            _mainScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 545,
                Padding = new Thickness(12, 10, 12, 10)
            };
            var contentHost = new Grid();
            _rewriteView = BuildRewriteView();
            _checkView = BuildCheckView();
            _chineseView = BuildChineseView();
            contentHost.Children.Add(_rewriteView);
            contentHost.Children.Add(_checkView);
            contentHost.Children.Add(_chineseView);
            _mainScroll.Content = contentHost;
            Grid.SetRow(_mainScroll, 1);
            mainGrid.Children.Add(_mainScroll);

            // 底部单行静默状态条
            var foot = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 14, 14),
                Padding = new Thickness(12, 5, 12, 5)
            };
            var footDock = new DockPanel();
            _modelStatusText = new TextBlock
            {
                FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = _theme.Primary,
                VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                ToolTip = "点击一键切换「⚡ 极速直出」/「🧠 轻思考」（极速模式快 3-5 倍）"
            };
            _modelStatusText.MouseLeftButtonUp += (s, e) =>
            {
                if (_settings.Model == "deepseek-flash")
                {
                    _settings.RewriteThinking = !_settings.RewriteThinking;
                    _settings.PerfSchemaVersion = Math.Max(1, _settings.PerfSchemaVersion);
                    SavePrefs();
                    UpdateFooterStatus(_settings.RewriteThinking
                        ? "已切至「🧠 轻思考」（更严谨，稍慢）"
                        : "已切至「⚡ 极速直出」（提速 3-5 倍）");
                }
                else
                {
                    _suppressAutoHide = true;
                    if (OpenSettingsRequested != null) OpenSettingsRequested();
                    _suppressAutoHide = false;
                }
            };
            DockPanel.SetDock(_modelStatusText, Dock.Right);
            _statusText = new TextBlock { FontSize = 11, Foreground = _theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            footDock.Children.Add(_modelStatusText);
            footDock.Children.Add(_statusText);
            foot.Child = footDock;
            Grid.SetRow(foot, 2);
            mainGrid.Children.Add(foot);

            _shellBorder.Child = mainGrid;
            outer.Children.Add(_shellBorder);
            outer.Children.Add(_pointerArrow);
            Content = outer;
        }

        private static ControlTemplate MakeRoundedTemplate(double radius)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;

            var hv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hv.Setters.Add(new Setter(UIElement.OpacityProperty, 0.86, "bd"));
            tpl.Triggers.Add(hv);

            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "bd"));
            tpl.Triggers.Add(dis);
            return tpl;
        }

        private Button MakeIconBtn(string glyph, string tip)
        {
            return new Button
            {
                Content = glyph, ToolTip = tip, Width = 26, Height = 26,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = _theme.Muted, FontSize = 13, Cursor = Cursors.Hand,
                Margin = new Thickness(2, 0, 0, 0), FocusVisualStyle = null,
                Template = MakeRoundedTemplate(6)
            };
        }

        private Button MakeTabBtn(string text, string id)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 4, 0),
                FontSize = 12, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, FocusVisualStyle = null, Template = MakeRoundedTemplate(7)
            };
            b.Click += (s, e) => SwitchTab(id);
            return b;
        }

        private void StyleTabButton(Button b, bool active)
        {
            if (b == null) return;
            b.Background = active ? _theme.Bg : Brushes.Transparent;
            b.BorderBrush = active ? _theme.BorderStrong : Brushes.Transparent;
            b.Foreground = active ? _theme.Primary : _theme.Muted;
        }

        // ---------------------------------------------------------------------
        // 视图 1：极简「专业改写」（单卡多标签切换 + 可折叠调参栏 + 随内容自适应高宽）
        // ---------------------------------------------------------------------
        private UIElement BuildRewriteView()
        {
            var root = new StackPanel();

            // 折叠态单行精简条（有结果时默认折叠参数区，把空间 100% 让给改写正文）
            _rwCtrlCompactBar = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 4.5, 6, 4.5),
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };
            var cDock = new DockPanel();
            _rwCompactToggleBtn = MakeMiniBtn("调参 ▾");
            _rwCompactToggleBtn.ToolTip = "展开切换方向、外贸场景、改写力度或补充要求";
            _rwCompactToggleBtn.Click += (s, e) => SetRewriteControlsExpanded(true);
            DockPanel.SetDock(_rwCompactToggleBtn, Dock.Right);
            cDock.Children.Add(_rwCompactToggleBtn);

            var cLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _rwCompactScopeBtn = MakeMiniBtn("正文");
            _rwCompactScopeBtn.Margin = new Thickness(0, 0, 6, 0);
            _rwCompactScopeBtn.Click += (s, e) => { _rwPreferWhole = !_rwPreferWhole; RefreshSourceHint(); };
            _rwCompactSummary = new TextBlock
            {
                FontSize = 11.5, Foreground = _theme.Muted,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            cLeft.Children.Add(_rwCompactScopeBtn);
            cLeft.Children.Add(_rwCompactSummary);
            cDock.Children.Add(cLeft);
            _rwCtrlCompactBar.Child = cDock;
            root.Children.Add(_rwCtrlCompactBar);

            // 展开态调参面板
            _rwCtrlFullPanel = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var csp = new StackPanel();

            // 第 1 行：紧凑方向胶囊（悬停显示提示，零额外文字行）
            _dirChipsPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            BuildDirectionChips();
            csp.Children.Add(_dirChipsPanel);

            // 第 2 行：场景 + 力度 + 范围胶囊
            var row2 = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _scenarioCombo = new ComboBox { Padding = new Thickness(6, 3.5, 5, 3.5), FontSize = 11.5, ToolTip = "外贸/供应链场景" };
            ThemeColors.ApplyModernComboStyle(_scenarioCombo, _theme);
            foreach (var sc in AiClient.Scenarios)
                _scenarioCombo.Items.Add(new ComboBoxItem { Tag = sc.Id, Content = sc.Label });
            SelectComboTag(_scenarioCombo, _settings.LastScenario);
            _scenarioCombo.SelectionChanged += (s, e) =>
            {
                var item = _scenarioCombo.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag != null) { _settings.LastScenario = item.Tag.ToString(); SavePrefs(); UpdateCompactSummary(); }
            };
            Grid.SetColumn(_scenarioCombo, 0);
            row2.Children.Add(_scenarioCombo);

            _strengthCombo = new ComboBox { Padding = new Thickness(6, 3.5, 5, 3.5), FontSize = 11.5, ToolTip = "改写力度" };
            ThemeColors.ApplyModernComboStyle(_strengthCombo, _theme);
            foreach (var st in AiClient.Strengths)
                _strengthCombo.Items.Add(new ComboBoxItem { Tag = st.Id, Content = st.Label });
            SelectComboTag(_strengthCombo, _settings.LastStrength);
            _strengthCombo.SelectionChanged += (s, e) =>
            {
                var item = _strengthCombo.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag != null) { _settings.LastStrength = item.Tag.ToString(); SavePrefs(); }
            };
            Grid.SetColumn(_strengthCombo, 2);
            row2.Children.Add(_strengthCombo);

            var rwScopeWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _rwScopePill = MakeMiniBtn("正文");
            _rwScopePill.Click += (s, e) => { _rwPreferWhole = !_rwPreferWhole; RefreshSourceHint(); };
            rwScopeWrap.Children.Add(_rwScopePill);
            var collapseCtrlBtn = MakeGhostBtn("▴");
            collapseCtrlBtn.Padding = new Thickness(5, 2, 5, 2);
            collapseCtrlBtn.Margin = new Thickness(3, 0, 0, 0);
            collapseCtrlBtn.ToolTip = "收起调参区";
            collapseCtrlBtn.Click += (s, e) => SetRewriteControlsExpanded(false);
            rwScopeWrap.Children.Add(collapseCtrlBtn);
            Grid.SetColumn(rwScopeWrap, 4);
            row2.Children.Add(rwScopeWrap);
            csp.Children.Add(row2);

            // 可折叠补充要求（默认完全隐藏）
            _extraFoldPanel = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 7) };
            var efStack = new StackPanel();
            _extraBox = new TextBox
            {
                Padding = new Thickness(8, 5, 8, 5), FontSize = 12,
                Background = _theme.Bg, Foreground = _theme.Text, BorderBrush = _theme.BorderStrong,
                Margin = new Thickness(0, 0, 0, 5)
            };
            _extraBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; RunRewriteFromOutlook(false); } };
            efStack.Children.Add(_extraBox);

            var qWrap = new WrapPanel();
            var quickItems = new[]
            {
                new[] { "+截止时间", "明确截止时间前回复" },
                new[] { "+更柔和", "语气更委婉" },
                new[] { "+精简", "尽量简短精炼" },
                new[] { "+滞箱风险", "点明甩柜或滞箱滞港费风险" }
            };
            foreach (var q in quickItems)
            {
                var qText = q[1];
                var qb = MakeMiniBtn(q[0]);
                qb.Margin = new Thickness(0, 0, 4, 2);
                qb.Click += (s, e) =>
                {
                    string cur = _extraBox.Text.Trim();
                    if (!cur.Contains(qText)) _extraBox.Text = cur.Length > 0 ? cur + "；" + qText : qText;
                };
                qWrap.Children.Add(qb);
            }
            efStack.Children.Add(qWrap);
            _extraFoldPanel.Child = efStack;
            csp.Children.Add(_extraFoldPanel);

            // 生成按钮行
            var ctaRow = new Grid();
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _btnGenerate = new Button
            {
                Content = "✨ 生成改写",
                Padding = new Thickness(12, 7.5, 12, 7.5),
                Background = _theme.PrimaryGrad,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.6,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = MakeRoundedTemplate(8)
            };
            _btnGenerate.Click += (s, e) => RunRewriteFromOutlook(false);
            Grid.SetColumn(_btnGenerate, 0);
            ctaRow.Children.Add(_btnGenerate);

            _btnToggleExtra = MakeActionBtn("+ 要求", false);
            _btnToggleExtra.Padding = new Thickness(9, 6.5, 9, 6.5);
            _btnToggleExtra.Click += (s, e) =>
            {
                bool open = _extraFoldPanel.Visibility != Visibility.Visible;
                _extraFoldPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                _btnToggleExtra.Content = open ? "收起" : "+ 要求";
                AdaptWindowToContent();
                if (open && _extraBox != null) _extraBox.Focus();
            };
            Grid.SetColumn(_btnToggleExtra, 2);
            ctaRow.Children.Add(_btnToggleExtra);
            csp.Children.Add(ctaRow);

            _rwCtrlFullPanel.Child = csp;
            root.Children.Add(_rwCtrlFullPanel);

            _rwResultsPanel = new StackPanel();
            root.Children.Add(_rwResultsPanel);
            UpdateGenerateLabel();
            UpdateCompactSummary();
            return root;
        }

        private void BuildDirectionChips()
        {
            _dirChipsPanel.Children.Clear();
            var shortLabels = new Dictionary<string, string>
            {
                { "executive", "商务地道" }, { "diplomatic", "委婉" }, { "concise", "干练" },
                { "firm", "坚定" }, { "apology", "致歉" }, { "warm", "友好" }
            };
            AddDirChip("multi", "✨ 多方向", "#3B6CE7", "一次对比 3 种截然不同的外贸专业风格");
            foreach (var d in AiClient.Directions)
            {
                string lbl = shortLabels.ContainsKey(d.Id) ? shortLabels[d.Id] : d.Label;
                AddDirChip(d.Id, lbl, d.ColorHex, d.Label + "：" + d.Desc);
            }
        }

        private void AddDirChip(string id, string label, string colorHex, string tip)
        {
            bool active = _settings.LastDirection == id;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (id != "multi")
            {
                sp.Children.Add(new Ellipse
                {
                    Width = 6, Height = 6,
                    Fill = active ? Brushes.White : ThemeColors.BrushOf(colorHex),
                    Margin = new Thickness(0, 0, 4.5, 0)
                });
            }
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold });

            var b = new Button
            {
                Content = sp, ToolTip = tip,
                Padding = new Thickness(8, 3.5, 8, 3.5), Margin = new Thickness(0, 0, 4, 4),
                Background = active ? (id == "multi" ? _theme.PrimaryGrad : _theme.Primary) : _theme.Bg,
                Foreground = active ? Brushes.White : _theme.TextSoft,
                BorderBrush = active ? _theme.Primary : _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, FocusVisualStyle = null,
                Template = MakeRoundedTemplate(12)
            };
            b.Click += (s, e) =>
            {
                _settings.LastDirection = id;
                SavePrefs();
                BuildDirectionChips();
                UpdateGenerateLabel();
                UpdateCompactSummary();
            };
            _dirChipsPanel.Children.Add(b);
        }

        private void UpdateGenerateLabel()
        {
            if (_btnGenerate == null || _rwBusy) return;
            _btnGenerate.Content = _settings.LastDirection == "multi"
                ? "✨ 生成 3 个专业方向"
                : "✨ 按「" + AiClient.GetDirection(_settings.LastDirection).Label + "」改写";
        }

        // ---------------------------------------------------------------------
        // 视图 2：极简「实时检查」（Grammarly 风格红删绿增，零废话）
        // ---------------------------------------------------------------------
        private UIElement BuildCheckView()
        {
            _checkBody = new StackPanel();
            return _checkBody;
        }

        private void RenderCheckView()
        {
            if (_checkBody == null) return;
            _checkBody.Children.Clear();

            if (_checkBusy)
            {
                _checkBody.Children.Add(new TextBlock { Text = "正在检查…", Foreground = _theme.Primary, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 10, 2, 12) });
                return;
            }

            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                var sp = new StackPanel { Margin = new Thickness(2, 4, 2, 4) };
                sp.Children.Add(new TextBlock { Text = "请先填写 DeepSeek API Key", FontWeight = FontWeights.SemiBold, Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 8) });
                var go = MakeActionBtn("去设置", true);
                go.HorizontalAlignment = HorizontalAlignment.Left;
                go.Click += (s, e) => { _suppressAutoHide = true; if (OpenSettingsRequested != null) OpenSettingsRequested(); _suppressAutoHide = false; };
                sp.Children.Add(go);
                _checkBody.Children.Add(sp);
                return;
            }

            if (_checkCards.Count == 0)
            {
                var empty = new StackPanel { Margin = new Thickness(2, 4, 2, 2) };
                if (!string.IsNullOrWhiteSpace(_checkOverall))
                {
                    empty.Children.Add(new TextBlock
                    {
                        Text = "✓ " + _checkOverall, Foreground = _theme.Ok, FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
                    });
                }
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var btnFull = MakeActionBtn("检查整封邮件", true);
                btnFull.Margin = new Thickness(0, 0, 8, 0);
                btnFull.Click += (s, e) => { if (RequestFullCheck != null) RequestFullCheck(); };
                var btnRw = MakeActionBtn("✨ 专业改写", false);
                btnRw.Click += (s, e) => SwitchTab("rewrite");
                row.Children.Add(btnFull);
                row.Children.Add(btnRw);
                empty.Children.Add(row);
                _checkBody.Children.Add(empty);
                return;
            }

            if (_checkIndex >= _checkCards.Count) _checkIndex = 0;
            var card = _checkCards[_checkIndex];

            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(nav, Dock.Right);
            if (_checkCards.Count > 1)
            {
                var prevB = MakeMiniBtn("‹");
                prevB.Click += (s, e) => { _checkIndex = (_checkIndex - 1 + _checkCards.Count) % _checkCards.Count; RenderCheckView(); };
                var idxTxt = new TextBlock { Text = (_checkIndex + 1) + "/" + _checkCards.Count, FontSize = 11.5, Foreground = _theme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0) };
                var nextB = MakeMiniBtn("›");
                nextB.Click += (s, e) => { _checkIndex = (_checkIndex + 1) % _checkCards.Count; RenderCheckView(); };
                nav.Children.Add(prevB);
                nav.Children.Add(idxTxt);
                nav.Children.Add(nextB);
            }
            var recheckBtn = MakeMiniBtn("重查");
            recheckBtn.Margin = new Thickness(6, 0, 0, 0);
            recheckBtn.Click += (s, e) => { if (RequestFullCheck != null) RequestFullCheck(); };
            nav.Children.Add(recheckBtn);
            topRow.Children.Add(nav);

            var catRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            catRow.Children.Add(new Ellipse { Width = 8.5, Height = 8.5, Fill = ThemeColors.BrushOf(AiClient.IssueCategoryColor(card.PrimaryType)), Margin = new Thickness(0, 0, 6, 0) });
            catRow.Children.Add(new TextBlock { Text = card.CategoryLabel, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = _theme.Muted });
            topRow.Children.Add(catRow);
            _checkBody.Children.Add(topRow);

            string targetText = card.Changed ? card.Corrected : card.Better;
            var diffBox = new Border
            {
                Background = _theme.Surface, BorderBrush = _theme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 7)
            };
            diffBox.Child = BuildDiffTextBlock(card.Original, targetText);
            _checkBody.Children.Add(diffBox);

            // 最多展示 1 条简短要点，不堆砌解释
            if (card.Issues.Count > 0 && !string.IsNullOrWhiteSpace(card.Issues[0].Explain))
            {
                _checkBody.Children.Add(new TextBlock
                {
                    Text = card.Issues[0].Explain, FontSize = 11.5, Foreground = _theme.Muted,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 7)
                });
            }

            foreach (var w in card.Warnings) _checkBody.Children.Add(MakeWarningBanner(w));

            var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var btnReplace = MakeActionBtn("替换", true);
            btnReplace.Margin = new Thickness(0, 0, 6, 0);
            btnReplace.Click += (s, e) =>
            {
                var r = RunReplaceSafely(() => _bridge.ReplaceSentence(card.Original, targetText));
                if (r.Ok) RemoveCheckCard(card);
            };
            var btnDismiss = MakeGhostBtn("忽略");
            btnDismiss.Margin = new Thickness(0, 0, 4, 0);
            btnDismiss.Click += (s, e) => RemoveCheckCard(card);
            var btnMulti = MakeGhostBtn("✨ 多方向改写");
            btnMulti.Click += (s, e) => { SwitchTab("rewrite"); RunRewriteWithCustomSource(card.Original, false); };
            actRow.Children.Add(btnReplace);
            actRow.Children.Add(btnDismiss);
            actRow.Children.Add(btnMulti);
            _checkBody.Children.Add(actRow);

            if (card.Changed && !string.IsNullOrWhiteSpace(card.Better))
            {
                var betterBox = new Border
                {
                    Background = _theme.Surface, BorderBrush = _theme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 0)
                };
                var bsp = new StackPanel();
                bsp.Children.Add(new TextBlock
                {
                    Text = card.Better, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                    Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6)
                });
                var brow = new StackPanel { Orientation = Orientation.Horizontal };
                var useBetter = MakeActionBtn("用地道版替换", false);
                useBetter.Padding = new Thickness(10, 4, 10, 4);
                useBetter.Click += (s, e) =>
                {
                    var r = RunReplaceSafely(() => _bridge.ReplaceSentence(card.Original, card.Better));
                    if (r.Ok) RemoveCheckCard(card);
                };
                var copyBetter = MakeGhostBtn("复制");
                copyBetter.Margin = new Thickness(6, 0, 0, 0);
                copyBetter.Click += (s, e) => { CopySafe(card.Better); UpdateFooterStatus("已复制"); };
                brow.Children.Add(useBetter);
                brow.Children.Add(copyBetter);
                bsp.Children.Add(brow);
                betterBox.Child = bsp;
                _checkBody.Children.Add(betterBox);
            }
            if (_activeTab == "check") AdaptWindowToContent();
        }

        private void RemoveCheckCard(CheckCardResult card)
        {
            _checkCards.Remove(card);
            if (_checkIndex >= _checkCards.Count) _checkIndex = Math.Max(0, _checkCards.Count - 1);
            RenderCheckView();
            if (CardResolvedOrDismissed != null) CardResolvedOrDismissed(card);
        }

        // ---------------------------------------------------------------------
        // 视图 3：极简「中→英」直写
        // ---------------------------------------------------------------------
        private UIElement BuildChineseView()
        {
            var sp = new StackPanel();
            _cnInputBox = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 78,
                Padding = new Thickness(9, 7, 9, 7), Background = _theme.Surface,
                Foreground = _theme.Text, BorderBrush = _theme.BorderStrong,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 0, 0, 7),
                ToolTip = "输入中文要点，按 Ctrl+Enter 快速生成"
            };
            _cnInputBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    e.Handled = true;
                    string cn = _cnInputBox.Text.Trim();
                    if (cn.Length > 0) RunRewriteWithCustomSource(cn, true);
                }
            };
            sp.Children.Add(_cnInputBox);

            _btnCnGenerate = new Button
            {
                Content = "✨ 中文直写 3 版英文（Ctrl+Enter）",
                Padding = new Thickness(12, 7.5, 12, 7.5), Background = _theme.PrimaryGrad,
                Foreground = Brushes.White, BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold, FontSize = 12.6, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 9), FocusVisualStyle = null,
                Template = MakeRoundedTemplate(8)
            };
            _btnCnGenerate.Click += (s, e) =>
            {
                string cn = _cnInputBox.Text.Trim();
                if (string.IsNullOrEmpty(cn)) { UpdateFooterStatus("请先输入中文要点"); return; }
                RunRewriteWithCustomSource(cn, true);
            };
            sp.Children.Add(_btnCnGenerate);

            _cnResultsPanel = new StackPanel();
            sp.Children.Add(_cnResultsPanel);
            return sp;
        }

        // ---------------------------------------------------------------------
        // 执行改写与微调
        // ---------------------------------------------------------------------
        private void RunRewriteFromOutlook(bool regenerate)
        {
            if (regenerate && !string.IsNullOrWhiteSpace(_lastRewriteSource))
            {
                RunRewriteWithCustomSource(_lastRewriteSource, _lastRewriteFromChinese, true);
                return;
            }
            var snap = _bridge.Poll(true);
            if (snap == null || !snap.IsCompose) { UpdateFooterStatus("请先打开 Outlook 写邮件窗口"); return; }
            RefreshSourceHint();
            string text = (!_rwPreferWhole && !string.IsNullOrWhiteSpace(snap.SelectedText))
                ? snap.SelectedText
                : snap.BodyNoSignature;
            if (string.IsNullOrWhiteSpace(text)) { UpdateFooterStatus("正文为空"); return; }
            RunRewriteWithCustomSource(text.Trim(), false, false);
        }

        private async void RunRewriteWithCustomSource(string sourceText, bool fromChinese, bool regenerate = false)
        {
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                _suppressAutoHide = true;
                if (OpenSettingsRequested != null) OpenSettingsRequested();
                _suppressAutoHide = false;
                return;
            }

            if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            var myCts = new CancellationTokenSource();
            _activeCts = myCts;
            var ct = myCts.Token;

            _rwBusy = true;
            _streamTextBox = null;
            _streamRenderedCount = 0;
            bool isMultiReq = string.IsNullOrEmpty(_settings.LastDirection) || _settings.LastDirection == "multi";
            if (isMultiReq)
            {
                var picked = AiClient.GetScenario(_settings.LastScenario).Multi.Select(AiClient.GetDirection).ToArray();
                _expectedStreamDirs = picked.Select(d => d.Id).ToArray();
                _expectedStreamLabels = picked.Select(d => d.Label).ToArray();
            }
            else
            {
                var d = AiClient.GetDirection(_settings.LastDirection);
                _expectedStreamDirs = new[] { d.Id, d.Id };
                _expectedStreamLabels = new[] { d.Label + " · 标准", d.Label + " · 精炼" };
            }
            if (!regenerate) _avoidHistory.Clear();
            else if (_lastRewrite != null) _avoidHistory.AddRange(_lastRewrite.Versions.Select(v => v.Text));

            var targetBtn = fromChinese ? _btnCnGenerate : _btnGenerate;
            var targetPanel = fromChinese ? _cnResultsPanel : _rwResultsPanel;
            targetBtn.IsEnabled = false;
            targetBtn.Content = "生成中…";
            if (!fromChinese) SetRewriteControlsExpanded(false);

            var loadingLabel = new TextBlock
            {
                Text = _settings.RewriteThinking ? "🧠 DeepSeek Flash 轻思考中…" : "⚡ DeepSeek Flash 极速生成中…",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.Primary
            };
            targetPanel.Children.Clear();
            targetPanel.Children.Add(new Border
            {
                Background = _theme.Card,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 13, 12, 13),
                Child = loadingLabel
            });
            AdaptWindowToContent();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var snap = _bridge.LastSnapshot;
                bool isSelScope = !fromChinese && !_rwPreferWhole;
                var res = await AiClient.RewriteAsync(
                    sourceText, snap != null ? snap.Subject : "", snap != null ? snap.Quoted : "", _settings,
                    _settings.LastDirection, _settings.LastScenario, _settings.LastStrength,
                    _extraBox != null ? _extraBox.Text : "", fromChinese, _avoidHistory, ct,
                    (partial, isThinking) =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            if (isThinking && (partial == null || partial.Versions.Count == 0))
                            {
                                loadingLabel.Text = "🧠 正在轻思考规划多方向策略…";
                                return;
                            }
                            if (partial == null || partial.Versions.Count == 0) return;

                            _lastRewrite = partial;
                            _lastRewriteSource = sourceText;
                            _lastRewriteFromChinese = fromChinese;
                            if (_activeVersionIdx >= partial.Versions.Count) _activeVersionIdx = 0;

                            // 同一版本流式追加文字时只原地刷新 TextBox，零闪烁；有新版本到达时点亮对应标签
                            if (_streamTextBox != null && _streamRenderedCount == partial.Versions.Count && _activeVersionIdx < partial.Versions.Count)
                            {
                                var curV = partial.Versions[_activeVersionIdx];
                                _streamTextBox.Text = curV.IsStreaming ? (curV.Text + "▍") : curV.Text;
                                AdaptWindowToContent();
                            }
                            else
                            {
                                _streamRenderedCount = partial.Versions.Count;
                                RenderRewriteResults(targetPanel, partial);
                            }
                        }));
                    }, isSelScope);

                sw.Stop();
                _streamTextBox = null;
                _streamRenderedCount = 0;
                _expectedStreamDirs = null;
                _expectedStreamLabels = null;
                _lastRewrite = res;
                if (_activeVersionIdx >= res.Versions.Count) _activeVersionIdx = 0;
                _lastRewriteSource = sourceText;
                _lastRewriteFromChinese = fromChinese;
                _diffShownIdx.Clear();
                if (!fromChinese) SetRewriteControlsExpanded(false);
                RenderRewriteResults(targetPanel, res);
                string speedTag = sw.ElapsedMilliseconds < 120
                    ? "秒开（缓存）"
                    : string.Format("{0:F1}s 完成", sw.ElapsedMilliseconds / 1000.0);
                UpdateFooterStatus(speedTag);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _streamTextBox = null;
                targetPanel.Children.Clear();
                if (!fromChinese) SetRewriteControlsExpanded(true);
                UpdateFooterStatus(ex.Message);
            }
            finally
            {
                if (_activeCts == myCts)
                {
                    _rwBusy = false;
                    targetBtn.IsEnabled = true;
                    if (fromChinese) targetBtn.Content = "✨ 中文直写 3 版英文（Ctrl+Enter）";
                    else UpdateGenerateLabel();
                }
            }
        }

        private async void RunMicroRefine(StackPanel hostPanel, int idx, MicroRefineInfo action)
        {
            if (_rwBusy || _lastRewrite == null || idx < 0 || idx >= _lastRewrite.Versions.Count) return;
            _rwBusy = true;
            UpdateFooterStatus("正在微调为「" + action.Label + "」…");
            try
            {
                var snap = _bridge.LastSnapshot;
                var refined = await AiClient.RefineVersionAsync(
                    _lastRewriteSource, _lastRewrite.Versions[idx], action,
                    snap != null ? snap.Subject : "", _settings, CancellationToken.None);
                _lastRewrite.Versions[idx] = refined;
                RenderRewriteResults(hostPanel, _lastRewrite);
                UpdateFooterStatus("");
            }
            catch (Exception ex) { UpdateFooterStatus(ex.Message); }
            finally { _rwBusy = false; }
        }

        /// <summary>
        /// 单卡分段标签视图：3 个专业方向以顶部轻量分段标签秒切（0 滚动条、窗口按正文多少自动伸缩），
        /// 支持 Alt+1/2/3 或 ←/→ 切换、Alt+Enter 直接替换、以及原地手工微调
        /// </summary>
        private void RenderRewriteResults(StackPanel panel, RewriteResult res)
        {
            if (panel == null) return;
            panel.Children.Clear();
            if (res == null || res.Versions.Count == 0)
            {
                AdaptWindowToContent();
                return;
            }

            if (_activeVersionIdx < 0 || _activeVersionIdx >= res.Versions.Count) _activeVersionIdx = 0;
            int idx = _activeVersionIdx;
            var v = res.Versions[idx];
            var dir = AiClient.GetDirection(v.Direction);
            bool showDiff = !_lastRewriteFromChinese && _diffShownIdx.Contains(idx);
            var accentColor = ThemeColors.BrushOf(dir.ColorHex);

            // 顶部：多版本分段切换栏（流式阶段预占位全部预期标签，逐个点亮、零垂直跳动！）
            int totalTabs = res.Versions.Count;
            if (_rwBusy && _expectedStreamLabels != null && _expectedStreamLabels.Length > totalTabs)
                totalTabs = _expectedStreamLabels.Length;

            if (totalTabs > 1)
            {
                var tabRow = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
                var regenBtn = MakeGhostBtn("↻");
                regenBtn.Padding = new Thickness(6, 3, 6, 3);
                regenBtn.FontSize = 13;
                regenBtn.ToolTip = "换一批写法";
                regenBtn.IsEnabled = !_rwBusy;
                regenBtn.Click += (s, e) => RunRewriteFromOutlook(true);
                DockPanel.SetDock(regenBtn, Dock.Right);
                tabRow.Children.Add(regenBtn);

                var segWrap = new Border
                {
                    Background = _theme.Surface,
                    BorderBrush = _theme.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(2.5),
                    Margin = new Thickness(0, 0, 4, 0)
                };
                var segGrid = new Grid();
                for (int i = 0; i < totalTabs; i++)
                    segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                for (int i = 0; i < totalTabs; i++)
                {
                    int tabIdx = i;
                    bool ready = (i < res.Versions.Count);
                    string dirId = ready
                        ? res.Versions[i].Direction
                        : (_expectedStreamDirs != null && i < _expectedStreamDirs.Length ? _expectedStreamDirs[i] : "executive");
                    string tabLabel = ready
                        ? res.Versions[i].Label
                        : (_expectedStreamLabels != null && i < _expectedStreamLabels.Length ? _expectedStreamLabels[i] : "生成中…");
                    var tDir = AiClient.GetDirection(dirId);
                    bool active = ready && (i == idx);
                    var tColor = ThemeColors.BrushOf(tDir.ColorHex);

                    var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    sp.Children.Add(new Ellipse
                    {
                        Width = 6, Height = 6,
                        Fill = tColor,
                        Opacity = active ? 1.0 : (ready ? 0.65 : 0.25),
                        Margin = new Thickness(0, 0, 5, 0)
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = tabLabel,
                        FontSize = 11.5,
                        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = active ? _theme.Text : _theme.Muted,
                        Opacity = ready ? 1.0 : 0.45,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    if (i < 3)
                    {
                        sp.Children.Add(new TextBlock
                        {
                            Text = " " + (i + 1),
                            FontSize = 10,
                            Foreground = _theme.Muted,
                            Opacity = active ? 0.85 : (ready ? 0.55 : 0.30),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(2, 0.5, 0, 0)
                        });
                    }

                    var tb = new Button
                    {
                        Content = sp,
                        ToolTip = ready ? (tabLabel + "（快捷键 Alt+" + (i + 1) + " 切换）") : "后台生成中…",
                        Padding = new Thickness(6, 4, 6, 4),
                        Background = active ? _theme.Bg : Brushes.Transparent,
                        BorderBrush = active ? _theme.BorderStrong : Brushes.Transparent,
                        BorderThickness = new Thickness(1),
                        IsEnabled = ready,
                        Cursor = ready ? Cursors.Hand : Cursors.Arrow,
                        FocusVisualStyle = null,
                        Template = MakeRoundedTemplate(7)
                    };
                    tb.Click += (s, e) =>
                    {
                        if (ready && _activeVersionIdx != tabIdx)
                        {
                            _activeVersionIdx = tabIdx;
                            RenderRewriteResults(panel, res);
                        }
                    };
                    Grid.SetColumn(tb, i);
                    segGrid.Children.Add(tb);
                }

                segWrap.Child = segGrid;
                tabRow.Children.Add(segWrap);
                panel.Children.Add(tabRow);
            }

            // 单张聚焦改写卡片（高度完全随正文长短自动伸缩）
            var cardBorder = new Border
            {
                Background = _theme.Card,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true
            };

            var cardGrid = new Grid();
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = accentColor,
                Margin = new Thickness(6, 10, 0, 10)
            };
            Grid.SetColumn(stripe, 0);
            cardGrid.Children.Add(stripe);

            var inner = new StackPanel { Margin = new Thickness(8, 8, 10, 8) };

            // 仅当只有 1 个版本时才在卡片内显示方向徽章；多版本时顶部标签已清晰标明
            if (res.Versions.Count == 1)
            {
                var singleHead = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var regenSingle = MakeGhostBtn("↻ 换一版");
                regenSingle.Padding = new Thickness(6, 2, 6, 2);
                regenSingle.FontSize = 11;
                regenSingle.Click += (s, e) => RunRewriteFromOutlook(true);
                DockPanel.SetDock(regenSingle, Dock.Right);
                singleHead.Children.Add(regenSingle);
                singleHead.Children.Add(new Border
                {
                    Background = _theme.IsDark ? _theme.PrimarySoft : ThemeColors.BrushOf(dir.BgHex),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(7, 1.5, 7, 1.5),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = v.Label, FontSize = 11, FontWeight = FontWeights.Bold,
                        Foreground = _theme.IsDark ? ThemeColors.BrushOf("#93C5FD") : accentColor
                    }
                });
                inner.Children.Add(singleHead);
            }

            // 正文区：自适应高度（短句 1-2 行紧致无滚动条，长邮件平滑撑开，超长时才滚动）
            if (showDiff)
            {
                _streamTextBox = null;
                inner.Children.Add(new ScrollViewer
                {
                    MaxHeight = 320,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Margin = new Thickness(0, 0, 0, 8),
                    Content = new Border
                    {
                        Background = _theme.Surface, CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(8, 7, 8, 7),
                        Child = BuildDiffTextBlock(_lastRewriteSource, v.Text)
                    }
                });
            }
            else
            {
                var editBox = new TextBox
                {
                    Text = v.IsStreaming ? (v.Text + "▍") : v.Text,
                    FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                    FontSize = 13.4,
                    Foreground = _theme.Text,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(1, 2, 1, 2),
                    Margin = new Thickness(0, 0, 0, 8),
                    MaxHeight = 320,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    ToolTip = "可直接点进去手工微调一两个词，再按 Alt+Enter 或点「替换」"
                };
                editBox.TextChanged += (s, e) => { if (!v.IsStreaming) v.Text = editBox.Text; };
                _streamTextBox = _rwBusy ? editBox : null;
                inner.Children.Add(editBox);
            }

            foreach (var w in v.Warnings) inner.Children.Add(MakeWarningBanner(w));

            // 底部极简单行：左「替换 · 复制 · 对比」，右「简短 · 委婉 · 坚定 · 地道」
            var footRow = new DockPanel();
            var microPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(microPanel, Dock.Right);
            foreach (var m in AiClient.MicroRefines)
            {
                var captured = m;
                var mb = MakeGhostBtn(m.Label);
                mb.Padding = new Thickness(4.5, 2, 4.5, 2);
                mb.FontSize = 11;
                mb.Click += (s, e) => RunMicroRefine(panel, idx, captured);
                microPanel.Children.Add(mb);
            }
            footRow.Children.Add(microPanel);

            var actPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var applyBtn = MakeActionBtn(_lastRewriteFromChinese ? "插入" : "替换", true);
            applyBtn.Padding = new Thickness(12, 4, 12, 4);
            applyBtn.Margin = new Thickness(0, 0, 4, 0);
            applyBtn.ToolTip = (_lastRewriteFromChinese ? "插入到光标处" : "替换回 Outlook") + "（快捷键 Alt+Enter）";
            applyBtn.Click += (s, e) =>
            {
                RunReplaceSafely(() => _lastRewriteFromChinese
                    ? _bridge.InsertAtCursor(v.Text)
                    : _bridge.ReplaceSelectionOrDraft(v.Text, _rwPreferWhole));
            };
            actPanel.Children.Add(applyBtn);

            var copyBtn = MakeGhostBtn("复制");
            copyBtn.Padding = new Thickness(6, 4, 6, 4);
            copyBtn.Click += (s, e) => { CopySafe(v.Text); UpdateFooterStatus("已复制"); };
            actPanel.Children.Add(copyBtn);

            if (!_lastRewriteFromChinese)
            {
                var diffBtn = MakeGhostBtn(showDiff ? "编辑" : "对比");
                diffBtn.Padding = new Thickness(6, 4, 6, 4);
                diffBtn.Click += (s, e) =>
                {
                    if (_diffShownIdx.Contains(idx)) _diffShownIdx.Remove(idx);
                    else _diffShownIdx.Add(idx);
                    RenderRewriteResults(panel, res);
                };
                actPanel.Children.Add(diffBtn);
            }

            footRow.Children.Add(actPanel);
            inner.Children.Add(footRow);

            Grid.SetColumn(inner, 1);
            cardGrid.Children.Add(inner);
            cardBorder.Child = cardGrid;
            panel.Children.Add(cardBorder);

            AdaptWindowToContent();
        }

        // ---------------------------------------------------------------------
        // 辅助 UI
        // ---------------------------------------------------------------------
        private TextBlock BuildDiffTextBlock(string original, string revised)
        {
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                FontSize = 13.2, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Foreground = _theme.Text
            };
            var ops = TextUtil.WordDiff(original, revised);
            for (int i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                if (op.Op == "eq") tb.Inlines.Add(new Run(op.Text));
                else if (op.Op == "del")
                {
                    tb.Inlines.Add(new Run(op.Text) { Foreground = _theme.Err, Background = _theme.DelBg, FontWeight = FontWeights.SemiBold, TextDecorations = TextDecorations.Strikethrough });
                    if (i + 1 < ops.Count && ops[i + 1].Op == "ins" && !op.Text.EndsWith(" ") && !ops[i + 1].Text.StartsWith(" "))
                        tb.Inlines.Add(new Run(" "));
                }
                else
                {
                    tb.Inlines.Add(new Run(op.Text) { Foreground = _theme.InsFg, Background = _theme.InsBg, FontWeight = FontWeights.Bold });
                }
            }
            return tb;
        }

        private Border MakeWarningBanner(string msg)
        {
            return new Border
            {
                Background = _theme.WarnBg, BorderBrush = _theme.WarnBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 0, 5),
                Child = new TextBlock { Text = "⚠ " + msg, FontSize = 11, Foreground = _theme.WarnFg, TextWrapping = TextWrapping.Wrap }
            };
        }

        private Button MakeActionBtn(string text, bool primary)
        {
            return new Button
            {
                Content = text, Padding = new Thickness(12, 5.5, 12, 5.5),
                Background = primary ? _theme.Primary : _theme.Bg,
                Foreground = primary ? Brushes.White : _theme.Text,
                BorderBrush = primary ? _theme.Primary : _theme.BorderStrong,
                BorderThickness = new Thickness(1), FontSize = 12,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = Cursors.Hand, FocusVisualStyle = null,
                Template = MakeRoundedTemplate(7)
            };
        }

        private Button MakeGhostBtn(string text)
        {
            return new Button
            {
                Content = text, Padding = new Thickness(8, 4.5, 8, 4.5),
                Background = Brushes.Transparent, Foreground = _theme.Muted,
                BorderThickness = new Thickness(0), FontSize = 12,
                Cursor = Cursors.Hand, FocusVisualStyle = null,
                Template = MakeRoundedTemplate(6)
            };
        }

        private Button MakeMiniBtn(string text)
        {
            return new Button
            {
                Content = text, Padding = new Thickness(7, 2, 7, 2),
                Background = _theme.Bg, Foreground = _theme.TextSoft,
                BorderBrush = _theme.BorderStrong, BorderThickness = new Thickness(1),
                FontSize = 11, Cursor = Cursors.Hand, FocusVisualStyle = null,
                Template = MakeRoundedTemplate(10)
            };
        }

        private static void SelectComboTag(ComboBox cb, string tag)
        {
            foreach (ComboBoxItem it in cb.Items)
            {
                if (it.Tag != null && it.Tag.ToString() == tag) { cb.SelectedItem = it; return; }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        private static void CopySafe(string text) { try { Clipboard.SetText(text ?? ""); } catch { } }

        private ReplaceOutcome RunReplaceSafely(Func<ReplaceOutcome> action)
        {
            if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            bool isNew = _bridge.LastSnapshot != null && _bridge.LastSnapshot.HostKind == "new";
            _suppressAutoHide = true;
            if (isNew) Hide(); // 先隐藏浮窗，确保 New Outlook WebView2 完整拿到前台键盘焦点再执行粘贴
            ReplaceOutcome r;
            try
            {
                r = action();
            }
            finally
            {
                _suppressAutoHide = false;
            }
            UpdateFooterStatus(r.Message);
            if (r.Ok)
            {
                AutoCloseAfterReplace();
            }
            else if (isNew)
            {
                Show();
                Activate();
            }
            return r;
        }

        private void AutoCloseAfterReplace()
        {
            Hide();
            _bridge.RefocusLastOutlook();
            if (ReplaceSucceeded != null) ReplaceSucceeded();
        }

        private void SavePrefs()
        {
            SettingsStore.Save(_settings);
            if (PrefsChanged != null) PrefsChanged(_settings);
        }

        public void UpdateFooterStatus(string msg)
        {
            if (_modelStatusText != null)
            {
                bool isFlash = _settings.Model == "deepseek-flash";
                _modelStatusText.Text = isFlash ? (_settings.RewriteThinking ? "🧠 Flash · 轻思考" : "⚡ Flash · 极速") : _settings.Model;
            }
            if (_statusText != null)
            {
                if (!string.IsNullOrEmpty(msg)) _statusText.Text = msg;
                else
                {
                    var u = SettingsStore.LoadUsage();
                    _statusText.Text = string.Format("今日 {0} 次 · ${1:F4}", u.Calls, u.Cost);
                }
            }
        }
    }
}
