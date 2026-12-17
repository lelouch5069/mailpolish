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
    /// 划词轻量快捷条（参考 Notion AI / Apple Writing Tools / DeepL Write）：
    /// 打字时绝不出现；仅在用户用鼠标划选邮件文字松手后，在选区正上方浮现，不抢焦点、不清除 Outlook 蓝色选区。
    /// </summary>
    public class SelectionToolbarWindow : Window
    {
        private ThemeColors _theme;
        private Border _barBorder;
        private string _selectedText = "";

        public event Action<string, string> ActionSelected; // (actionId, selectedText)

        public SelectionToolbarWindow(ThemeColors theme)
        {
            _theme = theme;
            Height = 48;
            SizeToContent = SizeToContent.Width;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;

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
            BuildUi();
        }

        private void BuildUi()
        {
            var host = new Grid { Margin = new Thickness(8, 6, 8, 8) };
            _barBorder = new Border
            {
                Height = 34,
                CornerRadius = new CornerRadius(10),
                Background = _theme.Bg,
                BorderBrush = _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 3, 4, 3),
                CacheMode = new BitmapCache(2.0),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 3,
                    Opacity = _theme.IsDark ? 0.48 : 0.16,
                    Direction = 270
                }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(MakePillBtn("✨ 3方向改写", "multi", true));
            row.Children.Add(MakeDivider());
            row.Children.Add(MakePillBtn("商务地道", "executive", false));
            row.Children.Add(MakePillBtn("委婉", "diplomatic", false));
            row.Children.Add(MakePillBtn("精简", "concise", false));
            row.Children.Add(MakeDivider());
            row.Children.Add(MakePillBtn("纠错", "check", false));

            _barBorder.Child = row;
            host.Children.Add(_barBorder);
            Content = host;
        }

        private Border MakeDivider()
        {
            return new Border
            {
                Width = 1,
                Height = 14,
                Background = _theme.Border,
                Margin = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private Button MakePillBtn(string label, string actionId, bool primary)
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
            hv.Setters.Add(new Setter(Border.BackgroundProperty, primary ? _theme.Primary : _theme.Surface, "bd"));
            tpl.Triggers.Add(hv);

            var b = new Button
            {
                Content = label,
                FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI"),
                FontSize = 11.8,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Medium,
                Padding = new Thickness(primary ? 9 : 7.5, 4, primary ? 9 : 7.5, 4),
                Margin = new Thickness(1, 0, 1, 0),
                Background = primary ? _theme.PrimaryGrad : Brushes.Transparent,
                Foreground = primary ? Brushes.White : _theme.Text,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = tpl
            };
            b.Click += (s, e) =>
            {
                string txt = _selectedText;
                Hide();
                if (ActionSelected != null) ActionSelected(actionId, txt);
            };
            return b;
        }

        /// <summary>
        /// 显示在鼠标松开位置的正上方，留足空隙绝不遮挡刚选中的文字
        /// </summary>
        public void ShowAbovePoint(Point mouseScreenPx, string selectedText)
        {
            _selectedText = selectedText ?? "";
            double scale = ThemeColors.GetDpiScale(this);
            double mx = mouseScreenPx.X / scale;
            double my = mouseScreenPx.Y / scale;

            // 先估算宽度再精准居中
            UpdateLayout();
            double w = ActualWidth > 80 ? ActualWidth : 315;
            double h = ActualHeight > 20 ? ActualHeight : Height;

            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)mouseScreenPx.X, (int)mouseScreenPx.Y));
            double waL = scr.WorkingArea.Left / scale;
            double waT = scr.WorkingArea.Top / scale;
            double waR = scr.WorkingArea.Right / scale;
            double waB = scr.WorkingArea.Bottom / scale;

            double left = Math.Max(waL + 8, Math.Min(waR - w - 8, mx - w * 0.45));
            double top = my - h - 14;
            if (top < waT + 8) top = Math.Min(waB - h - 8, my + 22);

            Left = left;
            Top = top;
            _barBorder.BeginAnimation(OpacityProperty, null);
            _barBorder.Opacity = 0;
            if (!IsVisible) Show();
            _barBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        }
    }
}
