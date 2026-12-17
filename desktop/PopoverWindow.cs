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
        private string _lastRewriteSource = "";
        private bool _lastRewriteFromChinese = false;
        private readonly HashSet<int> _diffShownIdx = new HashSet<int>();
        private List<string> _avoidHistory = new List<string>();
        private bool _rwBusy = false;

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

            Width = 436;
            MaxHeight = 660;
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
                if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt
                    && (_activeTab == "rewrite" || _activeTab == "chinese")
                    && _lastRewrite != null && _lastRewrite.Versions.Count > 0)
                {
                    Key k = (e.Key == Key.System) ? e.SystemKey : e.Key;
                    int pick = -1;
                    if (k == Key.D1 || k == Key.NumPad1) pick = 0;
                    else if (k == Key.D2 || k == Key.NumPad2) pick = 1;
                    else if (k == Key.D3 || k == Key.NumPad3) pick = 2;
                    if (pick >= 0 && pick < _lastRewrite.Versions.Count)
                    {
                        e.Handled = true;
                        var chosen = _lastRewrite.Versions[pick];
                        RunReplaceSafely(() => _lastRewriteFromChinese
                            ? _bridge.InsertAtCursor(chosen.Text)
                            : _bridge.ReplaceSelectionOrDraft(chosen.Text, _rwPreferWhole));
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

        public void ShowDemoRewrite(string source, RewriteResult demo)
        {
            _lastRewriteSource = source;
            _lastRewriteFromChinese = false;
            _lastRewrite = demo;
            _diffShownIdx.Clear();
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
            if (tab == "chinese" && _cnInputBox != null) _cnInputBox.Focus();
        }

        public void RefreshSourceHint()
        {
            if (_rwScopePill == null) return;
            var snap = _bridge.LastSnapshot;
            if (snap == null || !snap.IsCompose)
            {
                _rwScopePill.Content = "未连接 Outlook";
                _rwScopePill.IsEnabled = false;
                return;
            }
            bool hasSel = !string.IsNullOrWhiteSpace(snap.SelectedText);
            if (!hasSel) _rwPreferWhole = true;
            _rwScopePill.IsEnabled = hasSel;
            if (hasSel && !_rwPreferWhole)
            {
                int wc = WordCount(snap.SelectedText);
                _rwScopePill.Content = "选区 · " + wc + "词";
                _rwScopePill.ToolTip = "当前改写选中文字（点击可切换整封正文）";
            }
            else
            {
                int wc = WordCount(snap.BodyNoSignature);
                _rwScopePill.Content = "正文 · " + wc + "词";
                _rwScopePill.ToolTip = hasSel ? "当前改写整封正文（点击可切回选区）" : "自动保留签名与历史邮件";
            }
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
            if (_pointerArrow != null) _pointerArrow.Visibility = arrowRight ? Visibility.Visible : Visibility.Collapsed;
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
            header.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };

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
            _modelStatusText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = _theme.Primary, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            _modelStatusText.MouseLeftButtonUp += (s, e) => { _suppressAutoHide = true; if (OpenSettingsRequested != null) OpenSettingsRequested(); _suppressAutoHide = false; };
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
        // 视图 1：极简「专业改写」（零废话，直接展示可编辑的高质量英文卡片）
        // ---------------------------------------------------------------------
        private UIElement BuildRewriteView()
        {
            var root = new StackPanel();

            var ctrl = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 0, 0, 9)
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
            foreach (var sc in AiClient.Scenarios)
                _scenarioCombo.Items.Add(new ComboBoxItem { Tag = sc.Id, Content = sc.Label });
            SelectComboTag(_scenarioCombo, _settings.LastScenario);
            _scenarioCombo.SelectionChanged += (s, e) =>
            {
                var item = _scenarioCombo.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag != null) { _settings.LastScenario = item.Tag.ToString(); SavePrefs(); }
            };
            Grid.SetColumn(_scenarioCombo, 0);
            row2.Children.Add(_scenarioCombo);

            _strengthCombo = new ComboBox { Padding = new Thickness(6, 3.5, 5, 3.5), FontSize = 11.5, ToolTip = "改写力度" };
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

            _rwScopePill = MakeMiniBtn("正文");
            _rwScopePill.Click += (s, e) => { _rwPreferWhole = !_rwPreferWhole; RefreshSourceHint(); };
            Grid.SetColumn(_rwScopePill, 4);
            row2.Children.Add(_rwScopePill);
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
                if (open && _extraBox != null) _extraBox.Focus();
            };
            Grid.SetColumn(_btnToggleExtra, 2);
            ctaRow.Children.Add(_btnToggleExtra);
            csp.Children.Add(ctaRow);

            ctrl.Child = csp;
            root.Children.Add(ctrl);

            _rwResultsPanel = new StackPanel();
            root.Children.Add(_rwResultsPanel);
            UpdateGenerateLabel();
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
            if (_rwBusy) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                _suppressAutoHide = true;
                if (OpenSettingsRequested != null) OpenSettingsRequested();
                _suppressAutoHide = false;
                return;
            }

            if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            _activeCts = new CancellationTokenSource();
            var ct = _activeCts.Token;

            _rwBusy = true;
            if (!regenerate) _avoidHistory.Clear();
            else if (_lastRewrite != null) _avoidHistory.AddRange(_lastRewrite.Versions.Select(v => v.Text));

            var targetBtn = fromChinese ? _btnCnGenerate : _btnGenerate;
            var targetPanel = fromChinese ? _cnResultsPanel : _rwResultsPanel;
            targetBtn.IsEnabled = false;
            targetBtn.Content = "生成中…";

            try
            {
                var snap = _bridge.LastSnapshot;
                var res = await AiClient.RewriteAsync(
                    sourceText, snap != null ? snap.Subject : "", snap != null ? snap.Quoted : "", _settings,
                    _settings.LastDirection, _settings.LastScenario, _settings.LastStrength,
                    _extraBox != null ? _extraBox.Text : "", fromChinese, _avoidHistory, ct);

                _lastRewrite = res;
                _lastRewriteSource = sourceText;
                _lastRewriteFromChinese = fromChinese;
                _diffShownIdx.Clear();
                RenderRewriteResults(targetPanel, res);
                UpdateFooterStatus("");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { UpdateFooterStatus(ex.Message); }
            finally
            {
                _rwBusy = false;
                targetBtn.IsEnabled = true;
                if (fromChinese) targetBtn.Content = "✨ 中文直写 3 版英文（Ctrl+Enter）";
                else UpdateGenerateLabel();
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
        /// 极简人机协同卡片：零 AI 废话，直接展示可原地手改的英文文本，操作与微调合并为单行
        /// </summary>
        private void RenderRewriteResults(StackPanel panel, RewriteResult res)
        {
            if (panel == null) return;
            panel.Children.Clear();
            if (res == null || res.Versions.Count == 0) return;

            for (int i = 0; i < res.Versions.Count; i++)
            {
                int idx = i;
                var v = res.Versions[i];
                var dir = AiClient.GetDirection(v.Direction);
                bool showDiff = !_lastRewriteFromChinese && _diffShownIdx.Contains(idx);
                var accentColor = ThemeColors.BrushOf(dir.ColorHex);

                var cardBorder = new Border
                {
                    Background = _theme.Card,
                    BorderBrush = _theme.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(0, 0, 0, 8),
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
                    Margin = new Thickness(6, 9, 0, 9)
                };
                Grid.SetColumn(stripe, 0);
                cardGrid.Children.Add(stripe);

                var inner = new StackPanel { Margin = new Thickness(8, 8, 10, 8) };

                // 顶行：轻量方向标签 + 快捷键提示 + 对比开关
                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var headRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(headRight, Dock.Right);
                if (idx < 3)
                {
                    headRight.Children.Add(new TextBlock
                    {
                        Text = "Alt+" + (idx + 1),
                        FontSize = 10.5,
                        Foreground = _theme.Muted,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 6, 0),
                        ToolTip = "直接按键盘 Alt+" + (idx + 1) + " 零点击应用此版本"
                    });
                }
                if (!_lastRewriteFromChinese)
                {
                    var diffBtn = MakeMiniBtn(showDiff ? "编辑" : "对比");
                    diffBtn.Click += (s, e) =>
                    {
                        if (_diffShownIdx.Contains(idx)) _diffShownIdx.Remove(idx);
                        else _diffShownIdx.Add(idx);
                        RenderRewriteResults(panel, res);
                    };
                    headRight.Children.Add(diffBtn);
                }
                head.Children.Add(headRight);
                var pill = new Border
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
                };
                head.Children.Add(pill);
                inner.Children.Add(head);

                // 正文：人机协同可直接点击编辑微调，也可切换 Diff 对比
                if (showDiff)
                {
                    inner.Children.Add(new Border
                    {
                        Background = _theme.Surface, CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 0, 0, 7),
                        Child = BuildDiffTextBlock(_lastRewriteSource, v.Text)
                    });
                }
                else
                {
                    var editBox = new TextBox
                    {
                        Text = v.Text,
                        FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                        FontSize = 13.2,
                        Foreground = _theme.Text,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(1, 2, 1, 2),
                        Margin = new Thickness(0, 0, 0, 7),
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.Wrap,
                        ToolTip = "可直接点进去手工微调一两个词，再点下方「替换」"
                    };
                    editBox.TextChanged += (s, e) => { v.Text = editBox.Text; };
                    inner.Children.Add(editBox);
                }

                foreach (var w in v.Warnings) inner.Children.Add(MakeWarningBanner(w));

                // 底部单行融合：左侧「替换 / 复制」，右侧轻量微调「简短 · 委婉 · 坚定 · 地道」
                var footRow = new DockPanel();
                var microPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(microPanel, Dock.Right);
                foreach (var m in AiClient.MicroRefines)
                {
                    var captured = m;
                    var mb = MakeGhostBtn(m.Label);
                    mb.Padding = new Thickness(5, 2, 5, 2);
                    mb.FontSize = 11;
                    mb.Click += (s, e) => RunMicroRefine(panel, idx, captured);
                    microPanel.Children.Add(mb);
                }
                footRow.Children.Add(microPanel);

                var actPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var applyBtn = MakeActionBtn(_lastRewriteFromChinese ? "插入" : "替换", true);
                applyBtn.Padding = new Thickness(12, 4, 12, 4);
                applyBtn.Margin = new Thickness(0, 0, 5, 0);
                if (idx < 3) applyBtn.ToolTip = (_lastRewriteFromChinese ? "插入到光标处" : "替换回 Outlook") + " (快捷键 Alt+" + (idx + 1) + ")";
                applyBtn.Click += (s, e) =>
                {
                    RunReplaceSafely(() => _lastRewriteFromChinese
                        ? _bridge.InsertAtCursor(v.Text)
                        : _bridge.ReplaceSelectionOrDraft(v.Text, _rwPreferWhole));
                };
                var copyBtn = MakeGhostBtn("复制");
                copyBtn.Padding = new Thickness(7, 4, 7, 4);
                copyBtn.Click += (s, e) => { CopySafe(v.Text); UpdateFooterStatus("已复制"); };
                actPanel.Children.Add(applyBtn);
                actPanel.Children.Add(copyBtn);
                footRow.Children.Add(actPanel);

                inner.Children.Add(footRow);

                Grid.SetColumn(inner, 1);
                cardGrid.Children.Add(inner);
                cardBorder.Child = cardGrid;
                panel.Children.Add(cardBorder);
            }

            var regenBtn = MakeGhostBtn("↻ 换一批");
            regenBtn.FontSize = 11.5;
            regenBtn.HorizontalAlignment = HorizontalAlignment.Left;
            regenBtn.Click += (s, e) => RunRewriteFromOutlook(true);
            panel.Children.Add(regenBtn);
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
                _modelStatusText.Text = isFlash ? (_settings.RewriteThinking ? "Flash · 轻思考" : "Flash") : _settings.Model;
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
