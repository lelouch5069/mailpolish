using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace MailPolishDesktop
{
    /// <summary>
    /// Superhuman / Cursor 范式静默预润色微卡片：
    /// 写完停顿约 1.8 秒后台极速预生成，无焦点抢占、不遮挡左侧正文；
    /// 按 Alt+Enter 或单击卡片本身 1 步瞬间替换（0 等待），继续打字自动消失。
    /// </summary>
    public class QuickPreviewWindow : Window
    {
        private ThemeColors _theme;
        private Border _cardBorder;
        private TextBlock _previewText;
        private Border _warnBanner;
        private TextBlock _warnText;
        private QuickPolishResult _current;
        private Point _anchorScreenPx;

        public QuickPolishResult CurrentResult { get { return _current; } }
        public Point AnchorScreenPx { get { return _anchorScreenPx; } }

        public event Action<QuickPolishResult> AcceptClicked;
        public event Action ExpandMultiClicked;
        public event Action DismissClicked;

        public QuickPreviewWindow(ThemeColors theme)
        {
            _theme = theme;
            Width = 356;
            MaxHeight = 290;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI");

            BuildUi();
            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeWin32.GetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE);
            NativeWin32.SetWindowLong(hwnd, NativeWin32.GWL_EXSTYLE, ex | NativeWin32.WS_EX_NOACTIVATE | NativeWin32.WS_EX_TOOLWINDOW);
        }

        public void ApplyTheme(ThemeColors theme)
        {
            _theme = theme;
            var prev = _current;
            BuildUi();
            if (prev != null) Populate(prev);
        }

        private void BuildUi()
        {
            var host = new Grid { Margin = new Thickness(10, 6, 10, 12) };
            _cardBorder = new Border
            {
                Background = _theme.Bg,
                BorderBrush = _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                ClipToBounds = true,
                CacheMode = new BitmapCache(2.0),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 3,
                    Opacity = _theme.IsDark ? 0.45 : 0.14,
                    Direction = 270
                }
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = _theme.PrimaryGrad,
                Margin = new Thickness(7, 10, 0, 10)
            };
            Grid.SetColumn(stripe, 0);
            grid.Children.Add(stripe);

            var inner = new StackPanel { Margin = new Thickness(9, 9, 10, 8) };

            // 英文预润色正文（整块可单击，1 次点击即刻替换！）
            var scroll = new ScrollViewer { MaxHeight = 165, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var textClickArea = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4, 3, 4, 3),
                Cursor = Cursors.Hand,
                ToolTip = "单击文字或按 Alt+Enter 立即替换你的回复"
            };
            textClickArea.MouseEnter += (s, e) => { textClickArea.Background = _theme.Surface; };
            textClickArea.MouseLeave += (s, e) => { textClickArea.Background = Brushes.Transparent; };
            textClickArea.MouseLeftButtonUp += (s, e) =>
            {
                if (_current != null && AcceptClicked != null) AcceptClicked(_current);
            };
            _previewText = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI, Calibri, Arial"),
                FontSize = 13,
                LineHeight = 19.5,
                Foreground = _theme.Text,
                TextWrapping = TextWrapping.Wrap
            };
            textClickArea.Child = _previewText;
            scroll.Content = textClickArea;
            inner.Children.Add(scroll);

            _warnBanner = new Border
            {
                Background = _theme.WarnBg,
                BorderBrush = _theme.WarnBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2.5, 6, 2.5),
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _warnText = new TextBlock { FontSize = 10.8, Foreground = _theme.WarnFg, TextWrapping = TextWrapping.Wrap };
            _warnBanner.Child = _warnText;
            inner.Children.Add(_warnBanner);

            // 极简底部一行操作：替换 (Alt+Enter) · 3方向 · 关闭
            var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var closeBtn = MakeBtn("✕", false);
            closeBtn.Padding = new Thickness(6, 3, 6, 3);
            closeBtn.ToolTip = "暂不需要（继续打字也会自动消失）";
            closeBtn.Click += (s, e) => { Hide(); if (DismissClicked != null) DismissClicked(); };
            DockPanel.SetDock(closeBtn, Dock.Right);
            bar.Children.Add(closeBtn);

            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var acceptBtn = MakeBtn("替换  Alt+Enter", true);
            acceptBtn.Margin = new Thickness(0, 0, 6, 0);
            acceptBtn.Click += (s, e) => { if (_current != null && AcceptClicked != null) AcceptClicked(_current); };
            var moreBtn = MakeBtn("✨ 3方向", false);
            moreBtn.Click += (s, e) => { Hide(); if (ExpandMultiClicked != null) ExpandMultiClicked(); };
            leftBtns.Children.Add(acceptBtn);
            leftBtns.Children.Add(moreBtn);
            bar.Children.Add(leftBtns);
            inner.Children.Add(bar);

            Grid.SetColumn(inner, 1);
            grid.Children.Add(inner);
            _cardBorder.Child = grid;
            host.Children.Add(_cardBorder);
            Content = host;
        }

        private Button MakeBtn(string label, bool primary)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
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
                Content = label,
                FontSize = 11.5,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Padding = new Thickness(primary ? 10 : 7, 4, primary ? 10 : 7, 4),
                Background = primary ? _theme.Primary : Brushes.Transparent,
                Foreground = primary ? Brushes.White : _theme.Muted,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = tpl
            };
        }

        private void Populate(QuickPolishResult res)
        {
            _current = res;
            _previewText.Text = res.Polished ?? "";
            if (res.Warnings != null && res.Warnings.Count > 0)
            {
                _warnText.Text = "⚠ " + string.Join("；", res.Warnings);
                _warnBanner.Visibility = Visibility.Visible;
            }
            else
            {
                _warnBanner.Visibility = Visibility.Collapsed;
            }
        }

        public bool ContainsScreenPoint(Point screenPx)
        {
            if (!IsVisible) return false;
            double scale = ThemeColors.GetDpiScale(this);
            double x = screenPx.X / scale;
            double y = screenPx.Y / scale;
            double w = ActualWidth > 10 ? ActualWidth : Width;
            double h = ActualHeight > 10 ? ActualHeight : 140;
            return x >= Left - 4 && x <= Left + w + 4 && y >= Top - 4 && y <= Top + h + 4;
        }

        public void ShowBelowDock(FloatingOrbWindow dock, QuickPolishResult res)
        {
            if (dock == null || res == null || !res.Changed) return;
            Populate(res);
            int len = (res.Polished ?? "").Length;
            Width = len > 260 ? 452 : (len > 130 ? 404 : 356);
            UpdateLayout();

            double scale = ThemeColors.GetDpiScale(dock);
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(dock.Left * scale), (int)(dock.Top * scale)));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 40 ? ActualHeight : 140;
            double dockRight = dock.Left + (dock.ActualWidth > 20 ? dock.ActualWidth : 104);
            double dockBottom = dock.Top + (dock.ActualHeight > 20 ? dock.ActualHeight : dock.Height);

            double left = Math.Max(waL + 8, Math.Min(waR - w - 8, dockRight - w + 4));
            double top = dockBottom - 2;
            if (top + h > waB - 8) top = Math.Max(waT + 8, dock.Top - h + 2);

            Left = left;
            Top = top;
            _anchorScreenPx = new Point((left + w * 0.5) * scale, top * scale);
            _cardBorder.BeginAnimation(OpacityProperty, null);
            _cardBorder.Opacity = 0;
            if (!IsVisible) Show();
            _cardBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        }

        /// <summary>
        /// 鼠标悬停选区 0.6s 触发时：紧贴选区首行正上方（或下方）弹出预润色微卡片，不遮挡选中文字
        /// </summary>
        public void ShowNearSelection(Rect selBoundsScreenPx, Point fallbackMousePx, QuickPolishResult res)
        {
            if (res == null || !res.Changed) return;
            Populate(res);
            int len = (res.Polished ?? "").Length;
            Width = len > 240 ? 440 : (len > 120 ? 388 : 356);
            UpdateLayout();

            double scale = ThemeColors.GetDpiScale(this);
            Point refPt = (!selBoundsScreenPx.IsEmpty && selBoundsScreenPx.Height > 0)
                ? new Point(selBoundsScreenPx.Left + selBoundsScreenPx.Width * 0.5, selBoundsScreenPx.Top)
                : fallbackMousePx;
            _anchorScreenPx = refPt;

            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)refPt.X, (int)refPt.Y));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            double w = ActualWidth > 100 ? ActualWidth : Width;
            double h = ActualHeight > 40 ? ActualHeight : 120;

            double left;
            double top;
            if (!selBoundsScreenPx.IsEmpty && selBoundsScreenPx.Height > 0)
            {
                double selL = selBoundsScreenPx.Left / scale;
                double selR = selBoundsScreenPx.Right / scale;
                double selT = selBoundsScreenPx.Top / scale;
                double selB = selBoundsScreenPx.Bottom / scale;
                double mx = fallbackMousePx.X / scale;

                double desiredLeft = (selR - selL) > w
                    ? Math.Max(selL, Math.Min(selR - w, mx - w * 0.45))
                    : ((selL + selR) * 0.5 - w * 0.5);
                left = Math.Max(waL + 8, Math.Min(waR - w - 8, desiredLeft));
                top = selT - h - 10;
                if (top < waT + 8) top = Math.Min(waB - h - 8, selB + 10);
            }
            else
            {
                left = Math.Max(waL + 8, Math.Min(waR - w - 8, fallbackMousePx.X / scale - w * 0.45));
                top = fallbackMousePx.Y / scale - h - 14;
                if (top < waT + 8) top = Math.Min(waB - h - 8, fallbackMousePx.Y / scale + 18);
            }

            Left = left;
            Top = top;
            _cardBorder.BeginAnimation(OpacityProperty, null);
            _cardBorder.Opacity = 0;
            if (!IsVisible) Show();
            _cardBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }
    }
}
