using System;
using System.Windows;
using System.Windows.Media;

namespace MailPolishDesktop
{
    public class ThemeColors
    {
        public bool IsDark;
        public Brush Bg;
        public Brush Surface;
        public Brush Card;
        public Brush Text;
        public Brush TextSoft;
        public Brush Muted;
        public Brush Border;
        public Brush BorderStrong;
        public Brush Primary;
        public Brush PrimarySoft;
        public Brush PrimaryGrad;
        public Brush Ok;
        public Brush OkSoft;
        public Brush Err;
        public Brush DelBg;
        public Brush InsFg;
        public Brush InsBg;
        public Brush WarnFg;
        public Brush WarnBg;
        public Brush WarnBorder;
        public Brush OrbOuter;
        public Brush OrbInner;
        public Brush OrbGrip;

        public static Color ColorOf(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        public static SolidColorBrush BrushOf(string hex)
        {
            var b = new SolidColorBrush(ColorOf(hex));
            b.Freeze();
            return b;
        }

        public static LinearGradientBrush GradOf(string hex1, string hex2)
        {
            var g = new LinearGradientBrush(ColorOf(hex1), ColorOf(hex2), new Point(0, 0), new Point(1, 1));
            g.Freeze();
            return g;
        }

        public static ThemeColors Create(bool dark)
        {
            if (!dark)
            {
                return new ThemeColors
                {
                    IsDark = false,
                    Bg = BrushOf("#FFFFFF"),
                    Surface = BrushOf("#F5F7FB"),
                    Card = BrushOf("#FFFFFF"),
                    Text = BrushOf("#161B26"),
                    TextSoft = BrushOf("#384152"),
                    Muted = BrushOf("#667085"),
                    Border = BrushOf("#E3E7F0"),
                    BorderStrong = BrushOf("#CDD5E2"),
                    Primary = BrushOf("#3B6CE7"),
                    PrimarySoft = BrushOf("#EEF3FF"),
                    PrimaryGrad = GradOf("#3B6CE7", "#4F46E5"),
                    Ok = BrushOf("#15803D"),
                    OkSoft = BrushOf("#ECFDF3"),
                    Err = BrushOf("#D64545"),
                    DelBg = BrushOf("#FFE8E8"),
                    InsFg = BrushOf("#118C68"),
                    InsBg = BrushOf("#E4FAF2"),
                    WarnFg = BrushOf("#9A5B00"),
                    WarnBg = BrushOf("#FFF8E6"),
                    WarnBorder = BrushOf("#F5D58B"),
                    OrbOuter = BrushOf("#555961"),
                    OrbInner = BrushOf("#FFFFFF"),
                    OrbGrip = BrushOf("#C4C8D0")
                };
            }
            return new ThemeColors
            {
                IsDark = true,
                Bg = BrushOf("#181D27"),
                Surface = BrushOf("#202634"),
                Card = BrushOf("#1D2330"),
                Text = BrushOf("#EEF1F7"),
                TextSoft = BrushOf("#CED6E4"),
                Muted = BrushOf("#94A0B5"),
                Border = BrushOf("#2D3648"),
                BorderStrong = BrushOf("#3D4860"),
                Primary = BrushOf("#4B7BFF"),
                PrimarySoft = BrushOf("#212E4A"),
                PrimaryGrad = GradOf("#3B82F6", "#6366F1"),
                Ok = BrushOf("#4ADE80"),
                OkSoft = BrushOf("#193428"),
                Err = BrushOf("#FB7185"),
                DelBg = BrushOf("#432028"),
                InsFg = BrushOf("#34D399"),
                InsBg = BrushOf("#16372C"),
                WarnFg = BrushOf("#FBBF24"),
                WarnBg = BrushOf("#352B17"),
                WarnBorder = BrushOf("#6B511B"),
                OrbOuter = BrushOf("#383E4A"),
                OrbInner = BrushOf("#1B212C"),
                OrbGrip = BrushOf("#8D97A8")
            };
        }

        private static double _cachedSystemDpi = 0;

        /// <summary>
        /// 为 WPF ComboBox 注入现代圆角扁平样式（完整适配浅色与深色主题，告别默认 Win7 灰渐变）
        /// </summary>
        public static void ApplyModernComboStyle(System.Windows.Controls.ComboBox cb, ThemeColors theme)
        {
            if (cb == null || theme == null) return;
            string bg = theme.IsDark ? "#181D27" : "#FFFFFF";
            string bgHover = theme.IsDark ? "#232B3B" : "#F8FAFF";
            string fg = theme.IsDark ? "#EEF1F7" : "#161B26";
            string muted = theme.IsDark ? "#94A0B5" : "#667085";
            string bd = theme.IsDark ? "#3D4860" : "#CDD5E2";
            string popBg = theme.IsDark ? "#1D2330" : "#FFFFFF";
            string itemHover = theme.IsDark ? "#25314B" : "#EEF3FF";

            string tplXaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ComboBox'>" +
                "<Grid>" +
                "<ToggleButton x:Name='ToggleBtn' Focusable='False' ClickMode='Press' " +
                "IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>" +
                "<ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>" +
                "<Border x:Name='Chrome' Background='" + bg + "' BorderBrush='" + bd + "' BorderThickness='1' CornerRadius='7' SnapsToDevicePixels='True'>" +
                "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='22'/></Grid.ColumnDefinitions>" +
                "<Path Grid.Column='1' HorizontalAlignment='Center' VerticalAlignment='Center' Data='M 0 0 L 4 4 L 8 0' Stroke='" + muted + "' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>" +
                "</Grid></Border>" +
                "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='Background' Value='" + bgHover + "'/></Trigger></ControlTemplate.Triggers>" +
                "</ControlTemplate></ToggleButton.Template></ToggleButton>" +
                "<ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' " +
                "Margin='8,4,24,4' VerticalAlignment='Center' HorizontalAlignment='Left'/>" +
                "<Popup Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>" +
                "<Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='240' Margin='0,3,0,6' Background='" + popBg + "' BorderBrush='" + bd + "' BorderThickness='1' CornerRadius='8' Padding='3'>" +
                "<ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>" +
                "</Border></Popup>" +
                "</Grid></ControlTemplate>";

            string itemStyleXaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ComboBoxItem'>" +
                "<Setter Property='Foreground' Value='" + fg + "'/>" +
                "<Setter Property='Padding' Value='8,5,8,5'/>" +
                "<Setter Property='Cursor' Value='Hand'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>" +
                "<Border x:Name='Bd' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'><ContentPresenter/></Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='" + itemHover + "'/></Trigger>" +
                "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='" + itemHover + "'/><Setter Property='FontWeight' Value='SemiBold'/></Trigger>" +
                "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>";

            try
            {
                cb.Foreground = theme.Text;
                cb.FocusVisualStyle = null;
                cb.Template = (System.Windows.Controls.ControlTemplate)System.Windows.Markup.XamlReader.Parse(tplXaml);
                cb.ItemContainerStyle = (Style)System.Windows.Markup.XamlReader.Parse(itemStyleXaml);
            }
            catch { }
        }

        public static double GetDpiScale(Visual visual)
        {
            try
            {
                if (visual != null)
                {
                    var src = PresentationSource.FromVisual(visual);
                    if (src != null && src.CompositionTarget != null)
                    {
                        double s = src.CompositionTarget.TransformToDevice.M11;
                        if (s > 0.5) { _cachedSystemDpi = s; return s; }
                    }
                }
            }
            catch { }
            if (_cachedSystemDpi > 0.5) return _cachedSystemDpi;
            try
            {
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                {
                    _cachedSystemDpi = g.DpiX / 96.0;
                    return _cachedSystemDpi;
                }
            }
            catch { return 1.0; }
        }
    }
}
