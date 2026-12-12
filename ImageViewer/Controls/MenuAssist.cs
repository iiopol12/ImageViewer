using System.Windows;
using System.Windows.Media;

namespace ImageViewer.Controls
{
    public static class MenuAssist
    {
        public static readonly DependencyProperty GlyphProperty =
            DependencyProperty.RegisterAttached("Glyph", typeof(Geometry), typeof(MenuAssist),
                new FrameworkPropertyMetadata(null));

        public static readonly DependencyProperty IsRadioProperty =
            DependencyProperty.RegisterAttached("IsRadio", typeof(bool), typeof(MenuAssist),
                new FrameworkPropertyMetadata(false));

        public static readonly DependencyProperty KeepsMenuOpenProperty =
            DependencyProperty.RegisterAttached("KeepsMenuOpen", typeof(bool), typeof(MenuAssist),
                new FrameworkPropertyMetadata(false));

        public static Geometry? GetGlyph(DependencyObject obj) => (Geometry?)obj.GetValue(GlyphProperty);
        public static void SetGlyph(DependencyObject obj, Geometry? value) => obj.SetValue(GlyphProperty, value);

        public static bool GetIsRadio(DependencyObject obj) => (bool)obj.GetValue(IsRadioProperty);
        public static void SetIsRadio(DependencyObject obj, bool value) => obj.SetValue(IsRadioProperty, value);

        public static bool GetKeepsMenuOpen(DependencyObject obj) => (bool)obj.GetValue(KeepsMenuOpenProperty);
        public static void SetKeepsMenuOpen(DependencyObject obj, bool value) => obj.SetValue(KeepsMenuOpenProperty, value);
    }
}
