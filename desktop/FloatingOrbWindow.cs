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
    /// Grammarly 风格的桌面悬浮圆球（带状态圆环、问题数字角标、左下角拖拽握点、不抢占 Outlook 输入焦点）
    /// </summary>
    public class FloatingOrbWindow : Window
    {
        private readonly Border _outerBadge;
        private readonly Ellipse _statusRing;
        private readonly Ellipse _spinArc;
        private readonly RotateTransform _spinRotate;
        private readonly Ellipse _innerDisk;
        private readonly TextBlock _centerText;
        private readonly Canvas _gripDots;
        private readonly ScaleTransform _hoverScale;
        private Storyboard _spinStory;

        private bool _isMouseDown;
        private bool _isDragging;
        private bool _isHovering;
        private MenuItem _followCaretMenuItem;
        private Point _dragStartScreen;
        private double _startLeft;
        private double _startTop;
        private ThemeColors _theme;

        public bool IsPointerHovering { get { return _isHovering; } }
        public bool IsUserDragging { get { return _isDragging || _isMouseDown; } }

        public event Action OrbClicked;
        public event Action OrbHovered;
        public event Action<double, double> OrbDragged;
        public event Action<string> MenuAction;

        public FloatingOrbWindow(ThemeColors theme)
        {
            _theme = theme;
            Width = 64;
            Height = 64;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;

            var root = new Grid { Width = 64, Height = 64, Background = Brushes.Transparent };
            _hoverScale = new ScaleTransform(1.0, 1.0, 32, 32);
            root.RenderTransform = _hoverScale;

            // 外层胶囊圆角形（复刻 Grammarly 左下微方带拖拽点 + 圆形主体的经典造型）
            _outerBadge = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new CornerRadius(23, 23, 23, 7),
                Background = theme.OrbOuter,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 12,
                    ShadowDepth = 2.5,
                    Opacity = 0.28,
                    Direction = 270
                }
            };

            var badgeCanvas = new Grid { Width = 46, Height = 46 };

            // 彩色状态外环
            _statusRing = new Ellipse
            {
                Width = 36,
                Height = 36,
                Stroke = ThemeColors.BrushOf("#6B8BFF"),
                StrokeThickness = 3.2,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_statusRing);

            // 检查中的旋转虚线弧
            _spinRotate = new RotateTransform(0, 18, 18);
            _spinArc = new Ellipse
            {
                Width = 36,
                Height = 36,
                Stroke = ThemeColors.BrushOf("#4F46E5"),
                StrokeThickness = 3.2,
                StrokeDashArray = new DoubleCollection { 4, 5 },
                Fill = Brushes.Transparent,
                RenderTransform = _spinRotate,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_spinArc);

            // 内圆盘
            _innerDisk = new Ellipse
            {
                Width = 28,
                Height = 28,
                Fill = theme.OrbInner,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_innerDisk);

            // 居中数字或图标
            _centerText = new TextBlock
            {
                Text = "✦",
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 15,
                Foreground = theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            badgeCanvas.Children.Add(_centerText);

            // 左下角 6 个微小拖拽圆点（Grammarly 经典视觉标识）
            _gripDots = new Canvas { Width = 46, Height = 46, IsHitTestVisible = false };
            double[] gx = { 4.5, 7.2, 9.9 };
            double[] gy = { 37.5, 40.2 };
            for (int r = 0; r < gy.Length; r++)
            {
                for (int c = 0; c < gx.Length; c++)
                {
                    var dot = new Ellipse { Width = 1.6, Height = 1.6, Fill = theme.OrbGrip, Opacity = 0.85 };
                    Canvas.SetLeft(dot, gx[c]);
                    Canvas.SetTop(dot, gy[r]);
                    _gripDots.Children.Add(dot);
                }
            }
            badgeCanvas.Children.Add(_gripDots);

            _outerBadge.Child = badgeCanvas;
            root.Children.Add(_outerBadge);
            Content = root;

            ToolTip = "MailPolish · 点击展开润色与多方向改写（可拖动）";
            SetupInteractions();
            SetupContextMenu();
            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeWin32.GetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE);
            NativeWin32.SetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE, ex | NativeWin32.WS_EX_NOACTIVATE | NativeWin32.WS_EX_TOOLWINDOW);
        }

        private void SetupInteractions()
        {
            _outerBadge.MouseEnter += (s, e) =>
            {
                _isHovering = true;
                AnimateScale(1.07);
                if (OrbHovered != null) OrbHovered();
            };
            _outerBadge.MouseLeave += (s, e) =>
            {
                _isHovering = false;
                AnimateScale(1.0);
            };

            _outerBadge.MouseLeftButtonDown += (s, e) =>
            {
                _isMouseDown = true;
                _isDragging = false;
                _dragStartScreen = PointToScreen(e.GetPosition(this));
                _startLeft = Left;
                _startTop = Top;
                _outerBadge.CaptureMouse();
                e.Handled = true;
            };
            _outerBadge.MouseMove += (s, e) =>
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
            _outerBadge.MouseLeftButtonUp += (s, e) =>
            {
                if (!_isMouseDown) return;
                _isMouseDown = false;
                _outerBadge.ReleaseMouseCapture();
                if (_isDragging)
                {
                    _isDragging = false;
                    if (OrbDragged != null) OrbDragged(Left, Top);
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
            addItem("✨ 打开多方向专业改写", "rewrite");
            addItem("🔍 立即全文检查", "fullcheck");
            addItem("💬 中文直写英文邮件", "chinese");
            cm.Items.Add(new Separator());
            _followCaretMenuItem = new MenuItem { Header = "📍 跟随输入光标末尾", IsCheckable = true, IsChecked = true };
            _followCaretMenuItem.Click += (s, e) => { if (MenuAction != null) MenuAction("toggle_follow"); };
            cm.Items.Add(_followCaretMenuItem);
            addItem("⚙ 设置（DeepSeek Flash / API Key）", "settings");
            addItem("🎨 切换浅色 / 深色模式", "theme");
            addItem("✕ 隐藏悬浮球（托盘可随时找回）", "hide");
            _outerBadge.ContextMenu = cm;
        }

        public void SetFollowCaretChecked(bool follow)
        {
            if (_followCaretMenuItem != null) _followCaretMenuItem.IsChecked = follow;
        }

        private void AnimateScale(double to)
        {
            var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(120));
            _hoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            _hoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }

        public void ApplyTheme(ThemeColors theme)
        {
            _theme = theme;
            _outerBadge.Background = theme.OrbOuter;
            _innerDisk.Fill = theme.OrbInner;
            foreach (UIElement el in _gripDots.Children)
            {
                var ell = el as Ellipse;
                if (ell != null) ell.Fill = theme.OrbGrip;
            }
        }

        public void SetState(OrbVisualState state, int issueCount, string primaryCategoryType)
        {
            StopSpin();
            if (state == OrbVisualState.Checking)
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#93B4FF");
                _spinArc.Visibility = Visibility.Visible;
                _centerText.Text = "…";
                _centerText.FontSize = 14;
                _centerText.Foreground = _theme.Primary;
                StartSpin();
                ToolTip = "MailPolish · DeepSeek Flash 正在分析…";
                return;
            }

            _spinArc.Visibility = Visibility.Collapsed;
            if (state == OrbVisualState.Issues && issueCount > 0)
            {
                string colorHex = AiClient.IssueCategoryColor(primaryCategoryType);
                _statusRing.Stroke = ThemeColors.BrushOf(colorHex);
                _centerText.Text = issueCount > 9 ? "9+" : issueCount.ToString();
                _centerText.FontSize = issueCount > 9 ? 12.5 : 15;
                _centerText.Foreground = _theme.Text;
                ToolTip = "MailPolish · 发现 " + issueCount + " 处可优化表达（点击查看或改写）";
            }
            else if (state == OrbVisualState.Clean)
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#10B981");
                _centerText.Text = "✓";
                _centerText.FontSize = 15;
                _centerText.Foreground = ThemeColors.BrushOf("#10B981");
                ToolTip = "MailPolish · 语法清晰，点击可进行多方向专业改写";
            }
            else
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#5B82FA");
                _centerText.Text = "✦";
                _centerText.FontSize = 15;
                _centerText.Foreground = _theme.Primary;
                ToolTip = "MailPolish · 点击展开 DeepSeek Flash 润色与专业改写";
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
