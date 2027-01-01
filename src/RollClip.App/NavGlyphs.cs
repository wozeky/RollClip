using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RollClip.App;

// Cache the localized glyph alpha at 3x. No WPF capture or readback per frame.
internal sealed class NavGlyphs
{
    internal const int Slot = 88, Height = 52, Width = Slot * 3, Density = 3;
    internal const int Count = Width * Height * Density * Density;
    private (string, string, string) _labels;
    private uint[]? _mask;

    internal uint[] Get(string home, string library, string settings)
    {
        var labels = (home, library, settings);
        if (_mask != null && _labels == labels) return _mask;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var ink = Brushes.White;
            var font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            string[] names = [home, library, settings];
            for (int i = 0; i < names.Length; ++i)
            {
                double x = Slot * (i + .5);
                var title = new FormattedText(names[i], CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, font, 10.5, ink, Density);
                if (title.Width > Slot - 6) title.SetFontSize(10.5 * (Slot - 6) / title.Width);
                dc.DrawText(title, new Point(x - title.Width / 2, 32));
                dc.PushTransform(new TranslateTransform(x, 19));
                if (i == 0)
                {
                    dc.DrawGeometry(ink, null, Geometry.Parse("M-12,0 L0,-10 12,0 10.5,1.8 0,-7 -10.5,1.8 Z M-9,1 L0,-6 9,1 9,10 3,10 3,3 -3,3 -3,10 -9,10 Z"));
                }
                else if (i == 1)
                {
                    dc.DrawRoundedRectangle(ink, null, new Rect(-8,-10,16,2),1,1);
                    dc.DrawGeometry(ink, null, Geometry.Parse("F0 M-9,-6 H9 Q12,-6 12,-3 V7 Q12,10 9,10 H-9 Q-12,10 -12,7 V-3 Q-12,-6 -9,-6 Z M-2.5,-2 L4,2 -2.5,6 Z"));
                }
                else
                {
                    var gear = new GeometryGroup { FillRule = FillRule.Nonzero };
                    gear.Children.Add(new EllipseGeometry(new Point(), 8.6, 8.6));
                    for (int j = 0; j < 8; ++j)
                        gear.Children.Add(new RectangleGeometry(new Rect(-2.25,-11,4.5,5),1,1,new RotateTransform(45*j)));
                    dc.DrawGeometry(ink, null, Geometry.Combine(gear, new EllipseGeometry(new Point(),3.7,3.7),GeometryCombineMode.Exclude,null));
                }
                dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(Width * Density, Height * Density, 96 * Density, 96 * Density, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[Count];
        bitmap.CopyPixels(pixels, Width * Density * 4, 0);
        _labels = labels;
        return _mask = pixels;
    }
}
