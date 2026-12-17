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
    /// 轻量迷你悬浮圆球（26×26 紧凑尺寸，带 BitmapCache 硬件缓存，不打扰打字、不抢占焦点）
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
        private bool _hasIssues;
        private MenuItem _followCaretMenuItem;
        private Point _dragStartScreen;
        private double _startLeft;
        private double _startTop;
        private ThemeColors _theme;

        public bool IsPointerHovering { get { return _isHovering; } }
        public bool IsUserDragging { get { return _isDragging || _isMouseDown; } }

        public event Action OrbClicked;
        public event Action<double, double> OrbDragged;
        public event Action<string> MenuAction;

        public FloatingOrbWindow(ThemeColors theme)
        {
            _theme = theme;
            Width = 38;
            Height = 38;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;

            var root = new Grid { Width = 38, Height = 38, Background = Brushes.Transparent };
            _hoverScale = new ScaleTransform(1.0, 1.0, 19, 19);
            root.RenderTransform = _hoverScale;

            // 紧凑 26×26 迷你胶囊圆球，启用 BitmapCache 避免重复软件模糊渲染
            _outerBadge = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13, 13, 13, 4.5),
                Background = theme.OrbOuter,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                CacheMode = new BitmapCache(2.0),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 7,
                    ShadowDepth = 1.5,
                    Opacity = 0.22,
                    Direction = 270
                }
            };

            var badgeCanvas = new Grid { Width = 26, Height = 26 };

            _statusRing = new Ellipse
            {
                Width = 20,
                Height = 20,
                Stroke = ThemeColors.BrushOf("#5B82FA"),
                StrokeThickness = 2.2,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_statusRing);

            _spinRotate = new RotateTransform(0, 10, 10);
            _spinArc = new Ellipse
            {
                Width = 20,
                Height = 20,
                Stroke = ThemeColors.BrushOf("#4F46E5"),
                StrokeThickness = 2.2,
                StrokeDashArray = new DoubleCollection { 3, 4 },
                Fill = Brushes.Transparent,
                RenderTransform = _spinRotate,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_spinArc);

            _innerDisk = new Ellipse
            {
                Width = 15.5,
                Height = 15.5,
                Fill = theme.OrbInner,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeCanvas.Children.Add(_innerDisk);

            _centerText = new TextBlock
            {
                Text = "✦",
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 9.5,
                Foreground = theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, -0.5, 0, 0)
            };
            badgeCanvas.Children.Add(_centerText);

            // 极微左下 4 点握柄
            _gripDots = new Canvas { Width = 26, Height = 26, IsHitTestVisible = false };
            double[] gx = { 2.6, 4.4 };
            double[] gy = { 20.6, 22.4 };
            for (int r = 0; r < gy.Length; r++)
            {
                for (int c = 0; c < gx.Length; c++)
                {
                    var dot = new Ellipse { Width = 1.1, Height = 1.1, Fill = theme.OrbGrip, Opacity = 0.78 };
                    Canvas.SetLeft(dot, gx[c]);
                    Canvas.SetTop(dot, gy[r]);
                    _gripDots.Children.Add(dot);
                }
            }
            badgeCanvas.Children.Add(_gripDots);

            _outerBadge.Child = badgeCanvas;
            root.Children.Add(_outerBadge);
            Content = root;

            ToolTip = "MailPolish · 点击展开改写/检查（可拖动，右键切换位置）";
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
                AnimateScale(1.12);
                UpdateCalmOpacity();
            };
            _outerBadge.MouseLeave += (s, e) =>
            {
                _isHovering = false;
                AnimateScale(1.0);
                UpdateCalmOpacity();
            };

            _outerBadge.MouseLeftButtonDown += (s, e) =>
            {
                // 取消正在进行的位移动画，让拖拽丝滑跟手
                BeginAnimation(LeftProperty, null);
                BeginAnimation(TopProperty, null);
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

        public void ShowFadeIn()
        {
            if (!IsVisible)
            {
                _outerBadge.BeginAnimation(OpacityProperty, null);
                _outerBadge.Opacity = 0;
                Show();
                var target = (_isHovering || _hasIssues) ? 1.0 : 0.88;
                _outerBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(140)));
            }
            else
            {
                UpdateCalmOpacity();
            }
        }

        public void HideImmediately()
        {
            if (IsVisible)
            {
                _outerBadge.BeginAnimation(OpacityProperty, null);
                Hide();
            }
        }

        private void UpdateCalmOpacity()
        {
            double target = (_isHovering || _hasIssues) ? 1.0 : 0.88;
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(120));
            _outerBadge.BeginAnimation(OpacityProperty, anim);
        }

        /// <summary>
        /// 一次性缓动定位（仅在光标停顿稳定后触发一次，避免逐帧抖动与 CPU 消耗）
        /// </summary>
        public void MoveToSmooth(double targetLeft, double targetTop, bool immediate)
        {
            if (immediate || double.IsNaN(Left) || double.IsNaN(Top))
            {
                BeginAnimation(LeftProperty, null);
                BeginAnimation(TopProperty, null);
                Left = targetLeft;
                Top = targetTop;
                return;
            }
            if (Math.Abs(Left - targetLeft) < 2 && Math.Abs(Top - targetTop) < 2) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(160);
            BeginAnimation(LeftProperty, new DoubleAnimation(targetLeft, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            BeginAnimation(TopProperty, new DoubleAnimation(targetTop, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            Left = targetLeft;
            Top = targetTop;
        }

        private void AnimateScale(double to)
        {
            var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(110));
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
            _hasIssues = (state == OrbVisualState.Issues && issueCount > 0);
            if (state == OrbVisualState.Checking)
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#93B4FF");
                _spinArc.Visibility = Visibility.Visible;
                _centerText.Text = "·";
                _centerText.FontSize = 11;
                _centerText.Foreground = _theme.Primary;
                StartSpin();
                ToolTip = "MailPolish · 正在检查…";
                UpdateCalmOpacity();
                return;
            }

            _spinArc.Visibility = Visibility.Collapsed;
            if (_hasIssues)
            {
                string colorHex = AiClient.IssueCategoryColor(primaryCategoryType);
                _statusRing.Stroke = ThemeColors.BrushOf(colorHex);
                _centerText.Text = issueCount > 9 ? "9+" : issueCount.ToString();
                _centerText.FontSize = issueCount > 9 ? 8.5 : 10;
                _centerText.Foreground = _theme.Text;
                ToolTip = "MailPolish · " + issueCount + " 处建议（点击查看或改写）";
            }
            else if (state == OrbVisualState.Clean)
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#10B981");
                _centerText.Text = "✓";
                _centerText.FontSize = 10;
                _centerText.Foreground = ThemeColors.BrushOf("#10B981");
                ToolTip = "MailPolish · 表达清晰，点击可进行多方向改写";
            }
            else
            {
                _statusRing.Stroke = ThemeColors.BrushOf("#5B82FA");
                _centerText.Text = "✦";
                _centerText.FontSize = 9.5;
                _centerText.Foreground = _theme.Primary;
                ToolTip = "MailPolish · 点击展开 DeepSeek Flash 改写";
            }
            UpdateCalmOpacity();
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
