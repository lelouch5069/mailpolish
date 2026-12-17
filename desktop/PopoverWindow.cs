using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        private string _activeTab = "check";

        // 实时检查视图
        private StackPanel _checkBody;
        private List<CheckCardResult> _checkCards = new List<CheckCardResult>();
        private int _checkIndex = 0;
        private string _checkOverall = "";
        private bool _checkBusy = false;

        // 专业改写视图
        private TextBlock _rwSourceInfo;
        private Button _rwSourceToggleBtn;
        private bool _rwPreferWhole = true;
        private WrapPanel _dirChipsPanel;
        private TextBlock _dirDescText;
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

        // 中文直写视图
        private TextBox _cnInputBox;
        private Button _btnCnGenerate;
        private StackPanel _cnResultsPanel;

        // 底部状态栏
        private TextBlock _statusText;
        private TextBlock _modelStatusText;
        private ScrollViewer _mainScroll;

        private CancellationTokenSource _activeCts;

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

            Width = 446;
            MaxHeight = 670;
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
            RenderCheckView();
            UpdateFooterStatus("");

            // 按 Esc 立即收起浮窗并把焦点交还 Outlook
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Hide();
                    _bridge.RefocusLastOutlook();
                }
            };
            // 点击浮窗外部自动收起（生成中保持可见，方便边看邮件边等结果）
            Deactivated += (s, e) =>
            {
                if (IsVisible && !_rwBusy && !_checkBusy && !_suppressAutoHide)
                    Hide();
            };
        }

        private bool _suppressAutoHide = false;

        /// <summary>
        /// 由「划词快捷条」一键触发：直接按选定方向对选中文字执行改写或检查，并将结果卡片展示在选区附近
        /// </summary>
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
            UpdateDirDescription();
            SwitchTab("rewrite");
            RefreshSourceHint();
            Show();
            Activate();
            RunRewriteWithCustomSource(selectedText, false, false);
        }

        private async void RunQuickCheckSelectionAsync(string selectedText)
        {
            if (_checkBusy) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                RenderCheckView();
                return;
            }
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
                _checkOverall = outRes.Results.Count == 0 ? "这段英文语法和表达很流畅，如需换个风格可点「✨ 专业改写」。" : "";
            }
            catch (Exception ex)
            {
                UpdateFooterStatus(ex.Message);
            }
            finally
            {
                _checkBusy = false;
                RenderCheckView();
            }
        }

        public void PositionNearPoint(Point screenPx)
        {
            UpdateLayout();
            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 80 ? ActualHeight : 380;
            double scale = ThemeColors.GetDpiScale(this);
            double mx = screenPx.X / scale;
            double my = screenPx.Y / scale;

            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPx.X, (int)screenPx.Y));
            double waL = screen.WorkingArea.Left / scale;
            double waT = screen.WorkingArea.Top / scale;
            double waR = screen.WorkingArea.Right / scale;
            double waB = screen.WorkingArea.Bottom / scale;

            double left = Math.Max(waL + 10, Math.Min(waR - w - 10, mx - w * 0.45));
            double top = my + 18;
            if (top + h > waB - 10) top = Math.Max(waT + 10, my - h - 18);

            Left = left;
            Top = top;
            if (_pointerArrow != null) _pointerArrow.Visibility = Visibility.Collapsed;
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
            if (_rwSourceInfo == null) return;
            var snap = _bridge.LastSnapshot;
            if (snap == null || !snap.IsCompose)
            {
                _rwSourceInfo.Text = "未检测到 Outlook 写邮件窗口（可随时切到「中文直写」）";
                _rwSourceInfo.Foreground = _theme.Muted;
                if (_rwSourceToggleBtn != null) _rwSourceToggleBtn.Visibility = Visibility.Collapsed;
                return;
            }
            bool hasSel = !string.IsNullOrWhiteSpace(snap.SelectedText);
            if (hasSel && !_rwPreferWhole)
            {
                int wc = snap.SelectedText.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
                _rwSourceInfo.Text = "改写目标：Outlook 中选中的文字（约 " + wc + " 词）";
                _rwSourceInfo.Foreground = _theme.Primary;
            }
            else if (hasSel)
            {
                _rwPreferWhole = false; // 检测到选中文本时自动优先改写选区
                int wc = snap.SelectedText.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
                _rwSourceInfo.Text = "改写目标：Outlook 中选中的文字（约 " + wc + " 词）";
                _rwSourceInfo.Foreground = _theme.Primary;
            }
            else
            {
                _rwPreferWhole = true;
                int wc = (snap.BodyNoSignature ?? "").Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
                _rwSourceInfo.Text = "改写目标：整封邮件正文（约 " + wc + " 词，自动保留签名）";
                _rwSourceInfo.Foreground = _theme.TextSoft;
            }
            if (_rwSourceToggleBtn != null)
            {
                _rwSourceToggleBtn.Visibility = hasSel ? Visibility.Visible : Visibility.Collapsed;
                _rwSourceToggleBtn.Content = _rwPreferWhole ? "改写选中部分" : "改为整封邮件";
            }
        }

        /// <summary>
        /// 贴合悬浮球左侧定位（空间不足时自动翻转到右侧或上方），呈现截图中的气泡指向效果
        /// </summary>
        public void PositionNearOrb(FloatingOrbWindow orb)
        {
            if (orb == null) return;
            UpdateLayout();
            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 80 ? ActualHeight : 420;

            double scale = ThemeColors.GetDpiScale(orb);
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
                (int)(orb.Left * scale), (int)(orb.Top * scale)));
            double waLeft = screen.WorkingArea.Left / scale;
            double waTop = screen.WorkingArea.Top / scale;
            double waRight = screen.WorkingArea.Right / scale;
            double waBottom = screen.WorkingArea.Bottom / scale;

            // 默认放在悬浮球左侧（气泡尖角指向右侧悬浮球）；若光标偏左（如行首），自动放到圆球右侧或下方，避免遮挡刚写的内容
            double left = orb.Left - w + 4;
            bool arrowRight = true;
            if (left < waLeft + 8)
            {
                left = orb.Left + orb.Width - 6;
                arrowRight = false;
                if (left + w > waRight - 8)
                {
                    left = Math.Max(waLeft + 8, Math.Min(orb.Left - 24, waRight - w - 8));
                }
            }
            if (left + w > waRight - 8) left = Math.Max(waLeft + 8, waRight - w - 8);

            // 垂直定位：如果在编辑区上半部（光标在邮件前几行），贴着当前行下方展开（不遮挡上面正在写的文字）；
            // 如果靠近屏幕底部，则向上展开并让底角指向悬浮球
            double top;
            if (orb.Top + orb.Height - 6 + h <= waBottom - 8 && !arrowRight)
            {
                top = orb.Top + orb.Height - 6;
            }
            else if (orb.Top + orb.Height - h + 12 >= waTop + 10)
            {
                top = orb.Top + orb.Height - h + 12;
            }
            else
            {
                top = Math.Min(waBottom - h - 8, Math.Max(waTop + 10, orb.Top - 8));
                arrowRight = false;
            }

            Left = left;
            Top = top;
            if (_pointerArrow != null)
                _pointerArrow.Visibility = arrowRight ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------------
        // 构建整体 UI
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

            // 右侧气泡尖角（无缝融接卡片边框，指向悬浮圆球）
            _pointerArrow = new Grid
            {
                Width = 10,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(-2, 0, 0, 32)
            };
            _pointerArrow.Children.Add(new Polygon
            {
                Points = new PointCollection { new Point(0, 0), new Point(9, 8), new Point(0, 16) },
                Fill = _theme.Bg
            });
            _pointerArrow.Children.Add(new Polyline
            {
                Points = new PointCollection { new Point(1, 0), new Point(9, 8), new Point(1, 16) },
                Stroke = _theme.Border,
                StrokeThickness = 1
            });
            Grid.SetColumn(_pointerArrow, 1);

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 顶部栏
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 滚动内容区
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 底部状态栏

            // 1. 顶部标签栏 + 设置/关闭
            var header = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(14, 14, 0, 0),
                Padding = new Thickness(10, 8, 8, 8)
            };
            header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
            };

            var headDock = new DockPanel();
            var rightIcons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightIcons, Dock.Right);

            var btnSet = MakeIconBtn("⚙", "设置（DeepSeek Flash / API Key）");
            btnSet.Click += (s, e) => { _suppressAutoHide = true; if (OpenSettingsRequested != null) OpenSettingsRequested(); _suppressAutoHide = false; };
            var btnClose = MakeIconBtn("✕", "收起浮窗");
            btnClose.Click += (s, e) => Hide();
            rightIcons.Children.Add(btnSet);
            rightIcons.Children.Add(btnClose);
            headDock.Children.Add(rightIcons);

            var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _tabCheckBtn = MakeTabBtn("实时检查", "check");
            _tabRewriteBtn = MakeTabBtn("✨ 专业改写", "rewrite");
            _tabChineseBtn = MakeTabBtn("中文直写", "chinese");
            tabStrip.Children.Add(_tabCheckBtn);
            tabStrip.Children.Add(_tabRewriteBtn);
            tabStrip.Children.Add(_tabChineseBtn);
            headDock.Children.Add(tabStrip);
            header.Child = headDock;
            Grid.SetRow(header, 0);
            mainGrid.Children.Add(header);

            // 2. 滚动主体
            _mainScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 535,
                Padding = new Thickness(13, 11, 13, 10)
            };
            var contentHost = new Grid();
            _checkView = BuildCheckView();
            _rewriteView = BuildRewriteView();
            _chineseView = BuildChineseView();
            contentHost.Children.Add(_checkView);
            contentHost.Children.Add(_rewriteView);
            contentHost.Children.Add(_chineseView);
            _mainScroll.Content = contentHost;
            Grid.SetRow(_mainScroll, 1);
            mainGrid.Children.Add(_mainScroll);

            // 3. 底部状态栏
            var foot = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 14, 14),
                Padding = new Thickness(12, 6, 12, 6)
            };
            var footDock = new DockPanel();
            _modelStatusText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.Primary,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_modelStatusText, Dock.Right);
            _statusText = new TextBlock
            {
                FontSize = 11,
                Foreground = _theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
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

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "bd"));
            tpl.Triggers.Add(hoverTrigger);

            var disTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55, "bd"));
            tpl.Triggers.Add(disTrigger);
            return tpl;
        }

        private Button MakeIconBtn(string glyph, string tip)
        {
            return new Button
            {
                Content = glyph,
                ToolTip = tip,
                Width = 26,
                Height = 26,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _theme.Muted,
                FontSize = 13,
                Cursor = Cursors.Hand,
                Margin = new Thickness(2, 0, 0, 0),
                Template = MakeRoundedTemplate(6)
            };
        }

        private Button MakeTabBtn(string text, string id)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(10, 4.5, 10, 4.5),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(7)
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
        // 视图 1：Grammarly 风格实时检查卡片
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
                _checkBody.Children.Add(new TextBlock
                {
                    Text = "DeepSeek Flash 正在检查邮件中的语法、用词与商务语气…",
                    Foreground = _theme.Primary,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(2, 14, 2, 16)
                });
                return;
            }

            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                var warn = new Border
                {
                    Background = _theme.WarnBg,
                    BorderBrush = _theme.WarnBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 10, 12, 10)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = "请先填写 DeepSeek API Key，即可在 Outlook 中使用悬浮实时检查与多方向外贸改写。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = _theme.Text,
                    FontSize = 12.5
                });
                var go = MakeActionBtn("立即填写 Key", true);
                go.Margin = new Thickness(0, 8, 0, 0);
                go.HorizontalAlignment = HorizontalAlignment.Left;
                go.Click += (s, e) => { if (OpenSettingsRequested != null) OpenSettingsRequested(); };
                sp.Children.Add(go);
                warn.Child = sp;
                _checkBody.Children.Add(warn);
                return;
            }

            if (_checkCards.Count == 0)
            {
                var snap = _bridge.LastSnapshot;
                var empty = new StackPanel { Margin = new Thickness(2, 6, 2, 4) };
                if (!string.IsNullOrWhiteSpace(_checkOverall))
                {
                    empty.Children.Add(new Border
                    {
                        Background = _theme.OkSoft,
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 0, 0, 10),
                        Child = new TextBlock
                        {
                            Text = "✓ " + _checkOverall,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = _theme.Ok,
                            FontSize = 12.5
                        }
                    });
                }
                empty.Children.Add(new TextBlock
                {
                    Text = snap != null && snap.IsCompose
                        ? "已连接桌面版 Outlook 邮件编辑器"
                        : "打开 Outlook 新建或回复邮件时自动浮现",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5,
                    Foreground = _theme.Text,
                    Margin = new Thickness(0, 0, 0, 4)
                });
                empty.Children.Add(new TextBlock
                {
                    Text = "在邮件里写英文停顿 2 秒后自动检查；也可以一键检查整封邮件，或直接切换到「✨ 专业改写」生成 3 种外贸专业风格。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = _theme.Muted,
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 0, 12)
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var btnFull = MakeActionBtn("立即全文检查", true);
                btnFull.Margin = new Thickness(0, 0, 8, 0);
                btnFull.Click += (s, e) => { if (RequestFullCheck != null) RequestFullCheck(); };
                var btnRw = MakeActionBtn("✨ 多方向专业改写", false);
                btnRw.Click += (s, e) => SwitchTab("rewrite");
                row.Children.Add(btnFull);
                row.Children.Add(btnRw);
                empty.Children.Add(row);
                _checkBody.Children.Add(empty);
                return;
            }

            // 有建议卡片：复刻 Grammarly 经典卡片（彩色类别圆点 + 红删绿增 Diff + Rephrase/Dismiss）
            if (_checkIndex >= _checkCards.Count) _checkIndex = 0;
            var card = _checkCards[_checkIndex];

            // 顶行：类别圆点 + 翻页器 + 全文检查
            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(nav, Dock.Right);
            if (_checkCards.Count > 1)
            {
                var prevB = MakeMiniBtn("‹");
                prevB.Click += (s, e) => { _checkIndex = (_checkIndex - 1 + _checkCards.Count) % _checkCards.Count; RenderCheckView(); };
                var idxTxt = new TextBlock
                {
                    Text = (_checkIndex + 1) + " / " + _checkCards.Count,
                    FontSize = 11.5,
                    Foreground = _theme.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 0, 5, 0)
                };
                var nextB = MakeMiniBtn("›");
                nextB.Click += (s, e) => { _checkIndex = (_checkIndex + 1) % _checkCards.Count; RenderCheckView(); };
                nav.Children.Add(prevB);
                nav.Children.Add(idxTxt);
                nav.Children.Add(nextB);
            }
            var recheckBtn = MakeMiniBtn("重查全文");
            recheckBtn.Margin = new Thickness(6, 0, 0, 0);
            recheckBtn.Click += (s, e) => { if (RequestFullCheck != null) RequestFullCheck(); };
            nav.Children.Add(recheckBtn);
            topRow.Children.Add(nav);

            var catRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            catRow.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = ThemeColors.BrushOf(AiClient.IssueCategoryColor(card.PrimaryType)),
                Margin = new Thickness(0, 0, 7, 0)
            });
            catRow.Children.Add(new TextBlock
            {
                Text = card.CategoryLabel,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.Muted
            });
            topRow.Children.Add(catRow);
            _checkBody.Children.Add(topRow);

            // 红删绿增逐词 Diff 正文（与用户截图高度一致）
            string targetText = card.Changed ? card.Corrected : card.Better;
            var diffBox = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            diffBox.Child = BuildDiffTextBlock(card.Original, targetText);
            _checkBody.Children.Add(diffBox);

            // 中文原因说明
            if (card.Issues.Count > 0)
            {
                var expPanel = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
                foreach (var iss in card.Issues.Take(3))
                {
                    var line = new TextBlock { FontSize = 11.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) };
                    line.Inlines.Add(new Run((string.IsNullOrEmpty(iss.Original) ? "∅" : iss.Original) + " → " + (string.IsNullOrEmpty(iss.Suggestion) ? "（删除）" : iss.Suggestion))
                    { FontWeight = FontWeights.SemiBold, Foreground = _theme.Text });
                    if (!string.IsNullOrEmpty(iss.Explain))
                        line.Inlines.Add(new Run("  " + iss.Explain) { Foreground = _theme.Muted });
                    expPanel.Children.Add(line);
                }
                _checkBody.Children.Add(expPanel);
            }
            else if (!string.IsNullOrWhiteSpace(card.BetterExplain))
            {
                _checkBody.Children.Add(new TextBlock
                {
                    Text = "优化说明：" + card.BetterExplain,
                    FontSize = 12,
                    Foreground = _theme.Muted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 0, 2, 8)
                });
            }

            foreach (var w in card.Warnings)
                _checkBody.Children.Add(MakeWarningBanner(w));

            // 主操作按钮栏（复刻截图 Rephrase + Dismiss 布局）
            var actRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            var btnReplace = MakeActionBtn(card.Changed ? "一键替换" : "用这版", true);
            btnReplace.Margin = new Thickness(0, 0, 8, 4);
            btnReplace.Click += (s, e) =>
            {
                var r = _bridge.ReplaceSentence(card.Original, targetText);
                UpdateFooterStatus(r.Message);
                if (r.Ok)
                {
                    RemoveCheckCard(card);
                    AutoCloseAfterReplace();
                }
            };
            var btnDismiss = MakeGhostBtn("忽略");
            btnDismiss.Margin = new Thickness(0, 0, 6, 4);
            btnDismiss.Click += (s, e) => RemoveCheckCard(card);

            var btnCopy = MakeGhostBtn("复制");
            btnCopy.Margin = new Thickness(0, 0, 6, 4);
            btnCopy.Click += (s, e) => { CopySafe(targetText); UpdateFooterStatus("已复制建议句"); };

            var btnMulti = MakeGhostBtn("✨ 多方向改写这句");
            btnMulti.Margin = new Thickness(0, 0, 0, 4);
            btnMulti.Click += (s, e) =>
            {
                SwitchTab("rewrite");
                RunRewriteWithCustomSource(card.Original, false);
            };

            actRow.Children.Add(btnReplace);
            actRow.Children.Add(btnDismiss);
            actRow.Children.Add(btnCopy);
            actRow.Children.Add(btnMulti);
            _checkBody.Children.Add(actRow);

            // 附带「更地道专业商务写法」（若同时有 corrected 和 better）
            if (card.Changed && !string.IsNullOrWhiteSpace(card.Better))
            {
                var betterBox = new Border
                {
                    Background = _theme.IsDark ? ThemeColors.BrushOf("#231D35") : ThemeColors.BrushOf("#F5F0FF"),
                    BorderBrush = _theme.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 8, 0, 0)
                };
                var bsp = new StackPanel();
                bsp.Children.Add(new TextBlock
                {
                    Text = "更地道商务表达" + (string.IsNullOrWhiteSpace(card.BetterExplain) ? "" : " · " + card.BetterExplain),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeColors.BrushOf(_theme.IsDark ? "#C4B5FD" : "#7C3AED"),
                    Margin = new Thickness(0, 0, 0, 4)
                });
                bsp.Children.Add(new TextBlock
                {
                    Text = card.Better,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = _theme.Text,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                var brow = new StackPanel { Orientation = Orientation.Horizontal };
                var useBetter = MakeActionBtn("用更专业版替换", false);
                useBetter.Padding = new Thickness(10, 4, 10, 4);
                useBetter.Click += (s, e) =>
                {
                    var r = _bridge.ReplaceSentence(card.Original, card.Better);
                    UpdateFooterStatus(r.Message);
                    if (r.Ok)
                    {
                        RemoveCheckCard(card);
                        AutoCloseAfterReplace();
                    }
                };
                var copyBetter = MakeGhostBtn("复制");
                copyBetter.Margin = new Thickness(6, 0, 0, 0);
                copyBetter.Click += (s, e) => { CopySafe(card.Better); UpdateFooterStatus("已复制更专业表达"); };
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
        // 视图 2：DeepSeek Flash 多方向专业改写
        // ---------------------------------------------------------------------
        private UIElement BuildRewriteView()
        {
            var root = new StackPanel();

            // 改写目标提示条
            var srcBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _rwSourceToggleBtn = MakeMiniBtn("改为整封邮件");
            DockPanel.SetDock(_rwSourceToggleBtn, Dock.Right);
            _rwSourceToggleBtn.Click += (s, e) =>
            {
                _rwPreferWhole = !_rwPreferWhole;
                RefreshSourceHint();
            };
            _rwSourceInfo = new TextBlock { FontSize = 11.8, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            srcBar.Children.Add(_rwSourceToggleBtn);
            srcBar.Children.Add(_rwSourceInfo);
            root.Children.Add(srcBar);

            // 精简紧凑控制卡片（把 70%+ 空间留给改写结果本身）
            var ctrl = new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 9)
            };
            var csp = new StackPanel();

            // 1. 专业方向紧凑胶囊
            _dirChipsPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 3) };
            BuildDirectionChips();
            csp.Children.Add(_dirChipsPanel);

            _dirDescText = new TextBlock { FontSize = 11.2, Foreground = _theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 7) };
            csp.Children.Add(_dirDescText);

            // 2. 单行双列：外贸场景 + 改写力度（大幅减少纵向占用）
            var row2 = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _scenarioCombo = new ComboBox { Padding = new Thickness(7, 4, 6, 4), FontSize = 11.8, ToolTip = "外贸 / 供应链业务场景" };
            foreach (var sc in AiClient.Scenarios)
                _scenarioCombo.Items.Add(new ComboBoxItem { Tag = sc.Id, Content = sc.Label });
            SelectComboTag(_scenarioCombo, _settings.LastScenario);
            _scenarioCombo.SelectionChanged += (s, e) =>
            {
                var item = _scenarioCombo.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag != null)
                {
                    _settings.LastScenario = item.Tag.ToString();
                    SavePrefs();
                    UpdateDirDescription();
                }
            };
            Grid.SetColumn(_scenarioCombo, 0);
            row2.Children.Add(_scenarioCombo);

            _strengthCombo = new ComboBox { Padding = new Thickness(7, 4, 6, 4), FontSize = 11.8, ToolTip = "改写力度" };
            foreach (var st in AiClient.Strengths)
                _strengthCombo.Items.Add(new ComboBoxItem { Tag = st.Id, Content = "力度：" + st.Label });
            SelectComboTag(_strengthCombo, _settings.LastStrength);
            _strengthCombo.SelectionChanged += (s, e) =>
            {
                var item = _strengthCombo.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag != null)
                {
                    _settings.LastStrength = item.Tag.ToString();
                    SavePrefs();
                }
            };
            Grid.SetColumn(_strengthCombo, 2);
            row2.Children.Add(_strengthCombo);
            csp.Children.Add(row2);

            // 3. 可折叠补充要求（默认收起，界面极度清爽）
            _extraFoldPanel = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 7) };
            var efStack = new StackPanel();
            _extraBox = new TextBox
            {
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 12,
                Background = _theme.Bg,
                Foreground = _theme.Text,
                BorderBrush = _theme.BorderStrong,
                Margin = new Thickness(0, 0, 0, 5)
            };
            efStack.Children.Add(_extraBox);

            var qWrap = new WrapPanel();
            var quickItems = new[]
            {
                new[] { "+截止时间", "明确请求对方在截止时间前确认回复" },
                new[] { "+更柔和", "整体语气更委婉体面" },
                new[] { "+精简30%", "大幅压缩冗余字句，简短精炼" },
                new[] { "+滞箱风险", "点明延误可能导致的甩柜或滞箱滞港费风险" }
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

            // 4. 底部行动行：主生成按钮 + 展开补充要求小按钮
            var ctaRow = new Grid();
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _btnGenerate = new Button
            {
                Content = "✨ 生成 3 个专业方向改写",
                Padding = new Thickness(12, 8, 12, 8),
                Background = _theme.PrimaryGrad,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.8,
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(8)
            };
            _btnGenerate.Click += (s, e) => RunRewriteFromOutlook(false);
            Grid.SetColumn(_btnGenerate, 0);
            ctaRow.Children.Add(_btnGenerate);

            _btnToggleExtra = MakeActionBtn("+ 要求", false);
            _btnToggleExtra.Padding = new Thickness(9, 7, 9, 7);
            _btnToggleExtra.ToolTip = "展开/收起补充要求与快捷提示";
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

            UpdateDirDescription();
            return root;
        }

        private void BuildDirectionChips()
        {
            _dirChipsPanel.Children.Clear();
            AddDirChip("multi", "✨ 多方向对比", "#3B6CE7");
            foreach (var d in AiClient.Directions)
                AddDirChip(d.Id, d.Label, d.ColorHex);
        }

        private void AddDirChip(string id, string label, string colorHex)
        {
            bool active = _settings.LastDirection == id;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (id != "multi")
            {
                sp.Children.Add(new Ellipse
                {
                    Width = 6.5,
                    Height = 6.5,
                    Fill = active ? Brushes.White : ThemeColors.BrushOf(colorHex),
                    Margin = new Thickness(0, 0, 5, 0)
                });
            }
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold });

            var b = new Button
            {
                Content = sp,
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = active ? (id == "multi" ? _theme.PrimaryGrad : _theme.Primary) : _theme.Bg,
                Foreground = active ? Brushes.White : _theme.TextSoft,
                BorderBrush = active ? _theme.Primary : _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(13)
            };
            b.Click += (s, e) =>
            {
                _settings.LastDirection = id;
                SavePrefs();
                BuildDirectionChips();
                UpdateDirDescription();
            };
            _dirChipsPanel.Children.Add(b);
        }

        private void UpdateDirDescription()
        {
            if (_dirDescText == null) return;
            var sc = AiClient.GetScenario(_settings.LastScenario);
            if (_settings.LastDirection == "multi")
            {
                string names = string.Join(" · ", sc.Multi.Select(id => AiClient.GetDirection(id).Label));
                _dirDescText.Text = "将生成 3 个差异鲜明的专业版本：" + names;
                if (_btnGenerate != null && !_rwBusy) _btnGenerate.Content = "✨ 生成 3 个专业方向改写";
            }
            else
            {
                var d = AiClient.GetDirection(_settings.LastDirection);
                _dirDescText.Text = d.Label + "：" + d.Desc;
                if (_btnGenerate != null && !_rwBusy) _btnGenerate.Content = "✨ 按「" + d.Label + "」深度改写";
            }
        }

        // ---------------------------------------------------------------------
        // 视图 3：中文直写英文邮件
        // ---------------------------------------------------------------------
        private UIElement BuildChineseView()
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = "输入中文意图或要点，DeepSeek Flash 直接生成 3 版外贸专业英文（不污染 Outlook 草稿）：",
                FontSize = 12,
                Foreground = _theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
            _cnInputBox = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 86,
                Padding = new Thickness(9, 7, 9, 7),
                Background = _theme.Bg,
                Foreground = _theme.Text,
                BorderBrush = _theme.BorderStrong,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 0, 0, 8)
            };
            sp.Children.Add(_cnInputBox);

            _btnCnGenerate = new Button
            {
                Content = "✨ 中文直写 3 版专业英文",
                Padding = new Thickness(12, 9, 12, 9),
                Background = _theme.PrimaryGrad,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 10),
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
            if (snap == null || !snap.IsCompose)
            {
                UpdateFooterStatus("未检测到正在编辑的 Outlook 邮件，请先打开新建或回复窗口。");
                return;
            }
            RefreshSourceHint();
            string text = (!_rwPreferWhole && !string.IsNullOrWhiteSpace(snap.SelectedText))
                ? snap.SelectedText
                : snap.BodyNoSignature;
            if (string.IsNullOrWhiteSpace(text))
            {
                UpdateFooterStatus("当前邮件正文为空，可先写几句英文或切到「中文直写」。");
                return;
            }
            RunRewriteWithCustomSource(text.Trim(), false, false);
        }

        private async void RunRewriteWithCustomSource(string sourceText, bool fromChinese, bool regenerate = false)
        {
            if (_rwBusy) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                UpdateFooterStatus("请先点击右上角 ⚙ 填写 DeepSeek API Key");
                if (OpenSettingsRequested != null) OpenSettingsRequested();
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
            targetBtn.Content = _settings.RewriteThinking ? "DeepSeek Flash 轻思考生成中…" : "DeepSeek Flash 生成中…";
            UpdateFooterStatus("正在调用 " + _settings.Model + " 生成专业方向改写…");

            try
            {
                var snap = _bridge.LastSnapshot;
                string subject = snap != null ? snap.Subject : "";
                string quoted = snap != null ? snap.Quoted : "";
                var res = await AiClient.RewriteAsync(
                    sourceText, subject, quoted, _settings,
                    _settings.LastDirection, _settings.LastScenario, _settings.LastStrength,
                    _extraBox != null ? _extraBox.Text : "", fromChinese, _avoidHistory, ct);

                _lastRewrite = res;
                _lastRewriteSource = sourceText;
                _lastRewriteFromChinese = fromChinese;
                _diffShownIdx.Clear();
                RenderRewriteResults(targetPanel, res);
                UpdateFooterStatus("已生成 " + res.Versions.Count + " 个专业方向版本");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                UpdateFooterStatus(ex.Message);
            }
            finally
            {
                _rwBusy = false;
                targetBtn.IsEnabled = true;
                if (fromChinese) targetBtn.Content = "✨ 中文直写 3 版专业英文";
                else UpdateDirDescription();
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
                UpdateFooterStatus("已微调为「" + action.Label + "」");
            }
            catch (Exception ex)
            {
                UpdateFooterStatus("微调失败：" + ex.Message);
            }
            finally
            {
                _rwBusy = false;
            }
        }

        private void RenderRewriteResults(StackPanel panel, RewriteResult res)
        {
            if (panel == null) return;
            panel.Children.Clear();
            if (res == null || res.Versions.Count == 0) return;

            if (!string.IsNullOrWhiteSpace(res.Notes))
            {
                panel.Children.Add(new Border
                {
                    Background = _theme.Surface,
                    BorderBrush = _theme.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new TextBlock
                    {
                        Text = "诊断：" + res.Notes,
                        FontSize = 12,
                        Foreground = _theme.TextSoft,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }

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
                    Margin = new Thickness(0, 0, 0, 9),
                    ClipToBounds = true
                };

                var cardGrid = new Grid();
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var stripe = new Border { Background = accentColor };
                Grid.SetColumn(stripe, 0);
                cardGrid.Children.Add(stripe);

                var inner = new StackPanel { Margin = new Thickness(10, 9, 10, 9) };

                // 顶行：方向胶囊 + 对比原文切换
                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                if (!_lastRewriteFromChinese)
                {
                    var diffBtn = MakeMiniBtn(showDiff ? "干净阅读" : "对比原文");
                    DockPanel.SetDock(diffBtn, Dock.Right);
                    diffBtn.Click += (s, e) =>
                    {
                        if (_diffShownIdx.Contains(idx)) _diffShownIdx.Remove(idx);
                        else _diffShownIdx.Add(idx);
                        RenderRewriteResults(panel, res);
                    };
                    head.Children.Add(diffBtn);
                }
                var pill = new Border
                {
                    Background = _theme.IsDark ? _theme.PrimarySoft : ThemeColors.BrushOf(dir.BgHex),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = v.Label,
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = _theme.IsDark ? ThemeColors.BrushOf("#93C5FD") : accentColor
                    }
                };
                head.Children.Add(pill);
                inner.Children.Add(head);

                if (!string.IsNullOrWhiteSpace(v.Angle))
                {
                    inner.Children.Add(new TextBlock
                    {
                        Text = v.Angle,
                        FontSize = 11.5,
                        Foreground = _theme.Muted,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 6)
                    });
                }

                // 英文正文或 Diff
                var textBox = new Border
                {
                    Background = _theme.Surface,
                    BorderBrush = _theme.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 8, 9, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                if (showDiff)
                    textBox.Child = BuildDiffTextBlock(_lastRewriteSource, v.Text);
                else
                    textBox.Child = new TextBlock
                    {
                        Text = v.Text,
                        FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                        FontSize = 13,
                        LineHeight = 20,
                        Foreground = _theme.Text,
                        TextWrapping = TextWrapping.Wrap
                    };
                inner.Children.Add(textBox);

                // 关键提升标签
                if (v.Highlights != null && v.Highlights.Count > 0)
                {
                    var hlWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
                    foreach (var h in v.Highlights)
                    {
                        hlWrap.Children.Add(new Border
                        {
                            Background = _theme.Surface,
                            BorderBrush = _theme.Border,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(6, 1.5, 6, 1.5),
                            Margin = new Thickness(0, 0, 4, 4),
                            Child = new TextBlock { Text = "✦ " + h, FontSize = 10.8, Foreground = _theme.TextSoft }
                        });
                    }
                    inner.Children.Add(hlWrap);
                }

                foreach (var w in v.Warnings)
                    inner.Children.Add(MakeWarningBanner(w));

                // 主操作栏：一键替换回 Outlook + 复制
                var act = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
                var applyBtn = MakeActionBtn(_lastRewriteFromChinese ? "插入 Outlook" : "一键替换回 Outlook", true);
                applyBtn.Padding = new Thickness(11, 4.5, 11, 4.5);
                applyBtn.Margin = new Thickness(0, 0, 6, 0);
                applyBtn.Click += (s, e) =>
                {
                    ReplaceOutcome r = _lastRewriteFromChinese
                        ? _bridge.InsertAtCursor(v.Text)
                        : _bridge.ReplaceSelectionOrDraft(v.Text, _rwPreferWhole);
                    UpdateFooterStatus(r.Message);
                    if (r.Ok) AutoCloseAfterReplace();
                };
                var copyBtn = MakeActionBtn("复制", false);
                copyBtn.Padding = new Thickness(10, 4.5, 10, 4.5);
                copyBtn.Click += (s, e) => { CopySafe(v.Text); UpdateFooterStatus("已复制「" + v.Label + "」"); };
                act.Children.Add(applyBtn);
                act.Children.Add(copyBtn);
                inner.Children.Add(act);

                // 单卡片微调栏
                var microRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
                microRow.Children.Add(new TextBlock
                {
                    Text = "微调：",
                    FontSize = 11,
                    Foreground = _theme.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 3, 2)
                });
                foreach (var m in AiClient.MicroRefines)
                {
                    var captured = m;
                    var mb = MakeMiniBtn(m.Label);
                    mb.Margin = new Thickness(0, 0, 4, 2);
                    mb.Click += (s, e) => RunMicroRefine(panel, idx, captured);
                    microRow.Children.Add(mb);
                }
                inner.Children.Add(microRow);

                Grid.SetColumn(inner, 1);
                cardGrid.Children.Add(inner);
                cardBorder.Child = cardGrid;
                panel.Children.Add(cardBorder);
            }

            var regenBtn = MakeGhostBtn("↻ 换一批全新写法");
            regenBtn.HorizontalAlignment = HorizontalAlignment.Left;
            regenBtn.Click += (s, e) => RunRewriteFromOutlook(true);
            panel.Children.Add(regenBtn);
        }

        // ---------------------------------------------------------------------
        // 辅助 UI 构建
        // ---------------------------------------------------------------------
        private TextBlock BuildDiffTextBlock(string original, string revised)
        {
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                FontSize = 13.5,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
                Foreground = _theme.Text
            };
            var ops = TextUtil.WordDiff(original, revised);
            for (int i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                if (op.Op == "eq")
                {
                    tb.Inlines.Add(new Run(op.Text));
                }
                else if (op.Op == "del")
                {
                    var run = new Run(op.Text)
                    {
                        Foreground = _theme.Err,
                        Background = _theme.DelBg,
                        FontWeight = FontWeights.SemiBold,
                        TextDecorations = TextDecorations.Strikethrough
                    };
                    tb.Inlines.Add(run);
                    if (i + 1 < ops.Count && ops[i + 1].Op == "ins" && !op.Text.EndsWith(" ") && !ops[i + 1].Text.StartsWith(" "))
                        tb.Inlines.Add(new Run(" "));
                }
                else
                {
                    var run = new Run(op.Text)
                    {
                        Foreground = _theme.InsFg,
                        Background = _theme.InsBg,
                        FontWeight = FontWeights.Bold
                    };
                    tb.Inlines.Add(run);
                }
            }
            return tb;
        }

        private Border MakeWarningBanner(string msg)
        {
            return new Border
            {
                Background = _theme.WarnBg,
                BorderBrush = _theme.WarnBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 0, 5),
                Child = new TextBlock { Text = "⚠ " + msg, FontSize = 11.3, Foreground = _theme.WarnFg, TextWrapping = TextWrapping.Wrap }
            };
        }

        private TextBlock MakeSectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextSoft,
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        private Button MakeActionBtn(string text, bool primary)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(14, 6.5, 14, 6.5),
                Background = primary ? _theme.Primary : _theme.Bg,
                Foreground = primary ? Brushes.White : _theme.Text,
                BorderBrush = primary ? _theme.Primary : _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                FontSize = 12.2,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(7)
            };
        }

        private Button MakeGhostBtn(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(9, 5.5, 9, 5.5),
                Background = Brushes.Transparent,
                Foreground = _theme.Muted,
                BorderThickness = new Thickness(0),
                FontSize = 12.2,
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(7)
            };
        }

        private Button MakeMiniBtn(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(8, 2.5, 8, 2.5),
                Background = _theme.Bg,
                Foreground = _theme.TextSoft,
                BorderBrush = _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                FontSize = 11,
                Cursor = Cursors.Hand,
                Template = MakeRoundedTemplate(13)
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

        private static void CopySafe(string text)
        {
            try { Clipboard.SetText(text ?? ""); } catch { }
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
                _modelStatusText.Text = isFlash
                    ? (_settings.RewriteThinking ? "Flash · 轻思考" : "Flash · 极速")
                    : _settings.Model;
            }
            if (_statusText != null)
            {
                if (!string.IsNullOrEmpty(msg))
                {
                    _statusText.Text = msg;
                }
                else
                {
                    var u = SettingsStore.LoadUsage();
                    _statusText.Text = string.Format("今日 {0} 次 · 约 ${1:F4} · Ctrl+Shift+M", u.Calls, u.Cost);
                }
            }
        }
    }
}
