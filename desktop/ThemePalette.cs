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
