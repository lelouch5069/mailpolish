using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace MailPolishDesktop
{
    public enum OrbVisualState
    {
        Ready,
        Checking,
        Issues,
        Clean
    }

    /// <summary>
    /// 静稳角落停靠胶囊（参考 Grammarly / Copilot 桌面端：固定在 Outlook 编辑区右下角，
    /// 打字全程纹丝不动、零闪烁、不遮字；悬停时轻柔展开「✨ 改写」「中→英」快捷入口）
    /// </summary>
    public class FloatingOrbWindow : Window
    {
        private readonly Border _pillBorder;
        private readonly StackPanel _hoverActions;
        private readonly Ellipse _statusRing;
        private readonly Ellipse _spinArc;
        private readonly RotateTransform _spinRotate;
        private readonly Ellipse _innerDisk;
        private readonly TextBlock _centerText;
        private readonly TextBlock _issueHintText;
        private readonly Button _btnQuickRewrite;
        private readonly Button _btnQuickChinese;
        private readonly Border _divider;
        private Storyboard _spinStory;
        private MenuItem _prePolishMenuItem;
        private MenuItem _selHoverMenuItem;
        private MenuItem _selBarMenuItem;
        private MenuItem _anchorMenuItem;

        private bool _isMouseDown;
        private bool _isDragging;
        private bool _isHovering;
        private bool _hasIssues;
        private Point _dragStartScreen;
        private double _startLeft;
        private double _startTop;
        private ThemeColors _theme;

        public bool IsPointerHovering { get { return _isHovering; } }
        public bool IsUserDragging { get { return _isDragging || _isMouseDown; } }

        public event Action OrbClicked;
        public event Action QuickRewriteClicked;
        public event Action QuickChineseClicked;
        public event Action<double, double> OrbDragged;
        public event Action<string> MenuAction;

        public FloatingOrbWindow(ThemeColors theme)
        {
            _theme = theme;
            Height = 46;
            SizeToContent = SizeToContent.Width;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;

            var outerHost = new Grid { Margin = new Thickness(7, 6, 7, 8), Background = Brushes.Transparent };

            _pillBorder = new Border
            {
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = theme.Bg,
                BorderBrush = theme.BorderStrong,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand,
                Opacity = 0.90,
                CacheMode = new BitmapCache(2.0),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 10,
                    ShadowDepth = 2,
                    Opacity = theme.IsDark ? 0.42 : 0.16,
                    Direction = 270
                }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // 悬停时在最左侧轻柔露出的「中→英」入口
            _hoverActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _btnQuickChinese = MakeMicroAction("中→英", false);
            _btnQuickChinese.ToolTip = "直接用中文写要点生成英文邮件";
            _btnQuickChinese.Click += (s, e) => { e.Handled = true; if (QuickChineseClicked != null) QuickChineseClicked(); };
            _hoverActions.Children.Add(_btnQuickChinese);
            row.Children.Add(_hoverActions);

            // 常驻一键「✨ 润色」按钮（无需全选正文、无需悬停，写完回复直接点一下即刻出 3 版！）
            _btnQuickRewrite = MakeMicroAction("✨ 润色", true);
            _btnQuickRewrite.ToolTip = "无需全选，一键润色你的整段回复（自动跳过签名与历史往来邮件）";
            _btnQuickRewrite.Click += (s, e) => { e.Handled = true; if (QuickRewriteClicked != null) QuickRewriteClicked(); };
            row.Children.Add(_btnQuickRewrite);

            _divider = new Border
            {
                Width = 1,
                Height = 14,
                Background = theme.Border,
                Margin = new Thickness(4, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(_divider);

            // 问题数量文字提示（仅发现建议时显示）
            _issueHintText = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = theme.TextSoft,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 5, 0),
                Visibility = Visibility.Collapsed
            };
            row.Children.Add(_issueHintText);

            // 右侧主徽章（固定 24×24 圆形状态环）
            var badge = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            _statusRing = new Ellipse
            {
                Width = 22,
                Height = 22,
                Stroke = ThemeColors.BrushOf("#3B6CE7"),
                StrokeThickness = 2.2,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Children.Add(_statusRing);

            _spinRotate = new RotateTransform(0, 11, 11);
            _spinArc = new Ellipse
            {
                Width = 22,
                Height = 22,
                Stroke = ThemeColors.BrushOf("#4F46E5"),
                StrokeThickness = 2.2,
                StrokeDashArray = new DoubleCollection { 3, 4 },
                Fill = Brushes.Transparent,
                RenderTransform = _spinRotate,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Children.Add(_spinArc);

            _innerDisk = new Ellipse
            {
                Width = 17,
                Height = 17,
                Fill = theme.Bg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Children.Add(_innerDisk);

            _centerText = new TextBlock
            {
                Text = "✦",
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 10.5,
                Foreground = theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, -0.5, 0, 0)
            };
            badge.Children.Add(_centerText);
            row.Children.Add(badge);

            _pillBorder.Child = row;
            outerHost.Children.Add(_pillBorder);
            Content = outerHost;

            ToolTip = "MailPolish · 静稳角落助手（点击打开，右键设置，拖动调整角落位置）";
            SetupInteractions();
            SetupContextMenu();
            SourceInitialized += OnSourceInitialized;
        }

        private Button MakeMicroAction(string text, bool accent)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var hv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hv.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85, "bd"));
            tpl.Triggers.Add(hv);

            return new Button
            {
                Content = text,
                FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(2, 0, 2, 0),
                Background = accent ? _theme.PrimarySoft : Brushes.Transparent,
                Foreground = accent ? _theme.Primary : _theme.TextSoft,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = tpl
            };
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeWin32.GetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE);
            NativeWin32.SetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE, ex | NativeWin32.WS_EX_NOACTIVATE | NativeWin32.WS_EX_TOOLWINDOW);
        }

        private void SetupInteractions()
        {
            MouseEnter += (s, e) =>
            {
                _isHovering = true;
                double rightEdge = Left + ActualWidth;
                _hoverActions.Visibility = Visibility.Visible;
                _pillBorder.Opacity = 1.0;
                UpdateLayout();
                // 保持右侧边缘对齐，向左优雅舒展
                if (!double.IsNaN(rightEdge) && rightEdge > 0 && ActualWidth > 0)
                    Left = Math.Max(4, rightEdge - ActualWidth);
            };
            MouseLeave += (s, e) =>
            {
                _isHovering = false;
                double rightEdge = Left + ActualWidth;
                _hoverActions.Visibility = Visibility.Collapsed;
                _pillBorder.Opacity = _hasIssues ? 0.98 : 0.88;
                UpdateLayout();
                if (!double.IsNaN(rightEdge) && rightEdge > 0 && ActualWidth > 0)
                    Left = Math.Max(4, rightEdge - ActualWidth);
            };

            _pillBorder.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is Button) return;
                _isMouseDown = true;
                _isDragging = false;
                _dragStartScreen = PointToScreen(e.GetPosition(this));
                _startLeft = Left;
                _startTop = Top;
                _pillBorder.CaptureMouse();
                e.Handled = true;
            };
            _pillBorder.MouseMove += (s, e) =>
            {
                if (!_isMouseDown) return;
                var cur = PointToScreen(e.GetPosition(this));
                double scale = ThemeColors.GetDpiScale(this);
                double dx = (cur.X - _dragStartScreen.X) / scale;
                double dy = (cur.Y - _dragStartScreen.Y) / scale;
                if (!_isDragging && (Math.Abs(dx) > 5 || Math.Abs(dy) > 5)) _isDragging = true;
                if (_isDragging)
                {
                    Left = _startLeft + dx;
                    Top = _startTop + dy;
                }
            };
            _pillBorder.MouseLeftButtonUp += (s, e) =>
            {
                if (!_isMouseDown) return;
                _isMouseDown = false;
                _pillBorder.ReleaseMouseCapture();
                if (_isDragging)
                {
                    _isDragging = false;
                    if (OrbDragged != null) OrbDragged(Left + ActualWidth, Top);
                }
                else
                {
                    if (OrbClicked != null) OrbClicked();
                }
                e.Handled = true;
            };
        }

        private void SetupContextMenu()
        {
            var cm = new ContextMenu();
            Action<string, string> addItem = (header, cmd) =>
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (s, e) => { if (MenuAction != null) MenuAction(cmd); };
                cm.Items.Add(mi);
            };
            addItem("✨ 改写整封邮件（3 专业方向）", "rewrite");
            addItem("🔍 立即全文检查", "fullcheck");
            addItem("💬 中文直写英文邮件", "chinese");
            cm.Items.Add(new Separator());
            _prePolishMenuItem = new MenuItem { Header = "⚡ 停顿自动预润色（Alt+Enter 一键采纳）", IsCheckable = true, IsChecked = true };
            _prePolishMenuItem.Click += (s, e) => { if (MenuAction != null) MenuAction("toggle_prepolish"); };
            cm.Items.Add(_prePolishMenuItem);
            _selHoverMenuItem = new MenuItem { Header = "🖱 悬停选区 0.6s 自动出修改建议", IsCheckable = true, IsChecked = true };
            _selHoverMenuItem.Click += (s, e) => { if (MenuAction != null) MenuAction("toggle_selhover"); };
            cm.Items.Add(_selHoverMenuItem);
            _selBarMenuItem = new MenuItem { Header = "✂ 划词弹出快捷改写条", IsCheckable = true, IsChecked = true };
            _selBarMenuItem.Click += (s, e) => { if (MenuAction != null) MenuAction("toggle_selbar"); };
            cm.Items.Add(_selBarMenuItem);
            _anchorMenuItem = new MenuItem { Header = "📌 停靠在编辑区右上角（紧邻回复）", IsCheckable = true, IsChecked = true };
            _anchorMenuItem.Click += (s, e) => { if (MenuAction != null) MenuAction("toggle_anchor"); };
            cm.Items.Add(_anchorMenuItem);
            addItem("⚙ 设置（DeepSeek Flash / API Key）", "settings");
            addItem("🎨 切换浅色 / 深色模式", "theme");
            addItem("✕ 隐藏当前会话（托盘或 Ctrl+Shift+M 找回）", "hide");
            _pillBorder.ContextMenu = cm;
        }

        public void SetPrePolishChecked(bool enabled)
        {
            if (_prePolishMenuItem != null) _prePolishMenuItem.IsChecked = enabled;
        }

        public void SetSelectionHoverChecked(bool enabled)
        {
            if (_selHoverMenuItem != null) _selHoverMenuItem.IsChecked = enabled;
        }

        public void SetSelectionBarChecked(bool enabled)
        {
            if (_selBarMenuItem != null) _selBarMenuItem.IsChecked = enabled;
        }

        public void SetTopAnchorChecked(bool isTop)
        {
            if (_anchorMenuItem != null) _anchorMenuItem.IsChecked = isTop;
        }

        public void ApplyTheme(ThemeColors theme)
        {
            _theme = theme;
            _pillBorder.Background = theme.Bg;
            _pillBorder.BorderBrush = theme.BorderStrong;
            _innerDisk.Fill = theme.Bg;
            _issueHintText.Foreground = theme.TextSoft;
            _divider.Background = theme.Border;
            _btnQuickRewrite.Background = theme.PrimarySoft;
            _btnQuickRewrite.Foreground = theme.Primary;
            _btnQuickChinese.Foreground = theme.TextSoft;
        }

        public void SetState(OrbVisualState state, int issueCount, string primaryCategoryType)
        {
            StopSpin();
            double rightEdge = IsVisible ? (Left + ActualWidth) : -1;
            _hasIssues = (state == OrbVisualState.Issues && issueCount > 0);

            if (state == OrbVisualState.Checking)
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#93B4FF");
                _spinArc.Visibility = Visibility.Visible;
                _centerText.Text = "·";
                _centerText.Foreground = _theme.Primary;
                _issueHintText.Text = "预润色";
                _issueHintText.Visibility = Visibility.Visible;
                StartSpin();
                ToolTip = "MailPolish · DeepSeek Flash 正在后台极速预润色…";
            }
            else
            {
                _spinArc.Visibility = Visibility.Collapsed;
                if (_hasIssues)
                {
                    string colorHex = AiClient.IssueCategoryColor(primaryCategoryType);
                    _statusRing.Stroke = ThemeColors.BrushOf(colorHex);
                    _centerText.Text = issueCount > 9 ? "9+" : issueCount.ToString();
                    _centerText.FontSize = issueCount > 9 ? 9 : 10.5;
                    _centerText.Foreground = ThemeColors.BrushOf(colorHex);
                    _issueHintText.Text = issueCount + " 处建议";
                    _issueHintText.Foreground = _theme.Text;
                    _issueHintText.Visibility = Visibility.Visible;
                    _pillBorder.Opacity = 0.98;
                    ToolTip = "MailPolish · 发现 " + issueCount + " 处可优化表达（点击查看）";
                }
                else if (state == OrbVisualState.Clean)
                {
                    _statusRing.Stroke = ThemeColors.BrushOf("#10B981");
                    _centerText.Text = "✓";
                    _centerText.FontSize = 11;
                    _centerText.Foreground = ThemeColors.BrushOf("#10B981");
                    _issueHintText.Visibility = Visibility.Collapsed;
                    _pillBorder.Opacity = _isHovering ? 1.0 : 0.88;
                    ToolTip = "MailPolish · 语法清晰，点击或悬停可进行专业改写";
                }
                else
                {
                    _statusRing.Stroke = ThemeColors.BrushOf("#3B6CE7");
                    _centerText.Text = "✦";
                    _centerText.FontSize = 10.5;
                    _centerText.Foreground = _theme.Primary;
                    _issueHintText.Visibility = Visibility.Collapsed;
                    _pillBorder.Opacity = _isHovering ? 1.0 : 0.88;
                    ToolTip = "MailPolish · 点击或悬停使用 DeepSeek Flash 改写";
                }
            }

            if (rightEdge > 0)
            {
                UpdateLayout();
                if (ActualWidth > 0) Left = Math.Max(4, rightEdge - ActualWidth);
            }
        }

        private void StartSpin()
        {
            if (_spinStory == null)
            {
                var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(950));
                anim.RepeatBehavior = RepeatBehavior.Forever;
                Storyboard.SetTarget(anim, _spinArc);
                Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
                _spinStory = new Storyboard();
                _spinStory.Children.Add(anim);
            }
            _spinStory.Begin(this, true);
        }

        private void StopSpin()
        {
            if (_spinStory != null) _spinStory.Stop(this);
        }
    }
}
