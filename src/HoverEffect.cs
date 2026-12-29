using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace DynamicIsland
{
    /// <summary>Damped spring: fast start, one small overshoot (about 10% by default), soft settle.</summary>
    class SpringEase : EasingFunctionBase
    {
        const double Frequency = 10;
        readonly double damping;

        /// <param name="damping">Lower is bouncier; 1 does not overshoot.</param>
        public SpringEase(double damping = 0.6)
        {
            this.damping = damping;
            EasingMode = EasingMode.EaseIn; // EaseIn = use the curve below as it is
        }

        protected override double EaseInCore(double t)
        {
            if (t >= 1) return 1;
            double wd = Frequency * Math.Sqrt(1 - damping * damping);
            return 1 - Math.Exp(-damping * Frequency * t) * (Math.Cos(wd * t) + damping * Frequency / wd * Math.Sin(wd * t));
        }

        protected override Freezable CreateInstanceCore() { return new SpringEase(damping); }
    }

    /// <summary>
    /// Light that follows the pointer across the island's surface and rim, a slight pull towards the pointer, and a
    /// press-down squeeze. Runs per frame only while something is still moving, so it costs nothing at rest.
    /// </summary>
    class HoverEffect
    {
        const double MaxPull = 3;
        static readonly Color SolidRim = Color.FromRgb(0x2A, 0x2A, 0x2E), GlassRim = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);

        readonly Border island;
        readonly RadialGradientBrush glow, rim;
        readonly ScaleTransform press = new ScaleTransform(1, 1);
        readonly TranslateTransform pull = new TranslateTransform();
        readonly Stopwatch clock = new Stopwatch();

        Point light, lightTarget;
        double amount, amountTarget, pressTarget = 1;
        bool running, glass;

        /// <summary>The island moved or was squeezed by this effect.</summary>
        public event Action Moved;

        public bool Glass { set { glass = value; Paint(); } }

        /// <summary>Tint of the light: the album colour while music plays.</summary>
        public Color Tint = Colors.White;
        /// <summary>Off while expanded: a large panel should stay still under the pointer.</summary>
        public bool Magnetic = true;

        public HoverEffect(Border island, Rectangle surface)
        {
            this.island = island;
            glow = NewBrush(150);
            rim = NewBrush(110);
            surface.Fill = glow;
            island.BorderBrush = rim;
            island.RenderTransformOrigin = new Point(0.5, 0);
            island.RenderTransform = new TransformGroup { Children = { press, pull } };
            Paint();

            island.MouseEnter += (s, e) => { light = e.GetPosition(island); Enter(light); };
            island.MouseMove += (s, e) => { lightTarget = e.GetPosition(island); Run(); };
            island.MouseLeave += (s, e) => { amountTarget = 0; pressTarget = 1; Run(); };
            island.PreviewMouseLeftButtonDown += (s, e) => { if (Magnetic) { pressTarget = 0.95; Run(); } };
            island.PreviewMouseLeftButtonUp += (s, e) => { pressTarget = 1; Run(); };
        }

        internal void Enter(Point p)
        {
            lightTarget = p;
            amountTarget = 1;
            Run();
        }

        static RadialGradientBrush NewBrush(double radius)
        {
            var b = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = radius, RadiusY = radius * 0.7 };
            b.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
            b.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            return b;
        }

        void Run()
        {
            if (running) return;
            running = true;
            clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            double dt = Math.Min(clock.Elapsed.TotalSeconds, 0.05);
            clock.Restart();

            double half = Math.Max(1, island.ActualWidth / 2);
            double pullTarget = Magnetic && SystemParameters.ClientAreaAnimation
                ? Math.Max(-1, Math.Min(1, (lightTarget.X - half) / half)) * MaxPull * amountTarget : 0;

            double rest = 0;
            amount = Follow(amount, amountTarget, 11, dt, ref rest);
            light.X = Follow(light.X, lightTarget.X, 16, dt, ref rest);
            light.Y = Follow(light.Y, lightTarget.Y, 16, dt, ref rest);
            pull.X = Follow(pull.X, pullTarget, 10, dt, ref rest);
            press.ScaleX = press.ScaleY = Follow(press.ScaleX, pressTarget, 24, dt, ref rest);
            Paint();
            if (Moved != null) Moved();

            if (rest == 0) { running = false; CompositionTarget.Rendering -= OnFrame; }
        }

        /// <summary>Frame-rate independent smoothing; adds to rest while the value has not arrived.</summary>
        internal static double Follow(double v, double target, double speed, double dt, ref double rest)
        {
            double next = v + (target - v) * (1 - Math.Exp(-speed * dt));
            if (Math.Abs(target - next) < 0.002) return target;
            rest++;
            return next;
        }

        void Paint()
        {
            Color baseRim = glass ? GlassRim : SolidRim;
            glow.Center = glow.GradientOrigin = rim.Center = rim.GradientOrigin = light;
            glow.GradientStops[0].Color = Color.FromArgb((byte)(58 * amount), Tint.R, Tint.G, Tint.B);
            glow.GradientStops[1].Color = Color.FromArgb(0, Tint.R, Tint.G, Tint.B);
            rim.GradientStops[0].Color = Mix(baseRim, Tint, 0.85 * amount);
            rim.GradientStops[1].Color = Mix(baseRim, Tint, 0.10 * amount);
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
