using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    /// <summary>Circular gauge, 0-100. Public because XAML can only create public types.</summary>
    public class Ring : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Ring),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

        static readonly Brush Track = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        static readonly Brush Good = Frozen(Color.FromRgb(0x30, 0xD1, 0x58)), Warm = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A)),
                              Hot = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));

        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        public double Thickness { get; set; }

        public Ring() { Thickness = 4; }

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static Brush LoadBrush(int percent) { return percent >= 88 ? Hot : percent >= 65 ? Warm : Good; }

        /// <summary>Glides to the new value. Green, orange from 65, red from 88; reversed for a battery.</summary>
        public void Show(int percent, bool lowIsBad = false, bool glide = true)
        {
            Stroke = lowIsBad ? (percent <= 20 ? Hot : percent <= 40 ? Warm : Good) : LoadBrush(percent);
            if (Math.Abs(percent - Value) < 0.5) return;
            if (!glide) { BeginAnimation(ValueProperty, null); Value = percent; return; }
            BeginAnimation(ValueProperty, new DoubleAnimation(percent, TimeSpan.FromMilliseconds(450))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        protected override void OnRender(DrawingContext dc)
        {
            double r = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
            if (r <= 0) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(Track, Thickness), c, r, r);

            double v = Math.Max(0, Math.Min(100, Value));
            if (v < 0.5) return;
            var pen = new Pen(Stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (v > 99.5) { dc.DrawEllipse(null, pen, c, r, r); return; }
            double a = v / 100 * 2 * Math.PI;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
                ctx.ArcTo(new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a)), new Size(r, r), 0, v > 50, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, g);
        }
    }
}
