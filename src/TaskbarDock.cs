using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DynamicIsland
{
    /// <summary>
    /// Makes the Windows 11 taskbar look like floating docks: widgets, apps, tray. Only public window functions are used
    /// from the outside (a clip region and an opacity on the taskbar window), nothing is injected into Explorer, and
    /// Restore() puts everything back. All coordinates are device pixels.
    /// </summary>
    class TaskbarDock
    {
        const int Inset = 3, Corner = 12, AppPadding = 18, SidePadding = 8, ChatWidth = 46;
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
        [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr h, IntPtr rgn);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowBand(IntPtr h, out uint band);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern bool EqualRgn(IntPtr a, IntPtr b);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        const int WS_EX_LAYERED = 0x80000;

        RimWindow rim;
        GroundWindow ground;
        ChatButton button;
        WindowMirror mirror;
        readonly GlassBackdrop[] glass = new GlassBackdrop[3]; // below the docks
        IntPtr bar;
        Int32Rect barRect, placedOn;
        Layout layout, pending;
        readonly DispatcherTimer confirmTimer;
        bool wasFullscreen;
        int lastRead;
        Rect chatRect = Rect.Empty, placedChat = Rect.Empty;
        List<Int32Rect> shown = new List<Int32Rect>();
        readonly DispatcherTimer pointerTimer;
        readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        double revealLeft, revealRight, appsLeft, appsRight, strip;
        int lastOnLeft, lastOnRight;
        bool moving, filled, readAgain, joined;
        bool active, reading, visible, useGlass;

        /// <summary>The chat button was clicked: its centre and the taskbar's top edge, in pixels.</summary>
        public event Action<double, double> ChatRequested;

        public TaskbarDock()
        {
            pointerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            pointerTimer.Tick += (s, e) => WatchPointer();
            confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            confirmTimer.Tick += (s, e) => { confirmTimer.Stop(); Update(wasFullscreen); };
        }

        /// <summary>The dock's upper edge in pixels, null while there is no dock.</summary>
        public double? Top { get { return active && visible ? barRect.Y : (double?)null; } }

        /// <summary>After a change of the opacity setting.</summary>
        public void Repaint() { if (active && layout != null && rim != null) Apply(true); }

        static IntPtr Find() { return FindWindow("Shell_TrayWnd", null); }

        public void Start()
        {
            if (active || !GlassBackdrop.IsWindows11) return; // needs Windows 11
            active = true;
            lastOnLeft = lastOnRight = Environment.TickCount - 10000;
            pointerTimer.Start();
            Update(false);
        }

        public void Stop()
        {
            if (!active) return;
            active = false;
            pointerTimer.Stop();
            confirmTimer.Stop();
            pending = null;
            StopMoving();
            revealLeft = revealRight = 0;
            Show(false);
            shown.Clear();
            placedOn = new Int32Rect();
            Restore();
        }

        /// <summary>Back to the stock taskbar. Also safe when nothing was changed.</summary>
        public static void Restore()
        {
            IntPtr h = Find();
            RECT r;
            if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return;
            if (r.Bottom <= System.Windows.Forms.Screen.PrimaryScreen.Bounds.Bottom + 2) WorkArea.Set(r.Top, false);
            SetWindowRgn(h, CreateRectRgn(0, 0, r.Right - r.Left, r.Bottom - r.Top), true); // Explorer's own default region
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & WS_EX_LAYERED) == 0) return;
            SetLayeredWindowAttributes(h, 0, 255, 2);
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex & ~WS_EX_LAYERED);
        }

        /// <summary>For bursts of changes: at once, but asks Explorer at most five times a second.</summary>
        public void UpdateSoon(bool fullscreen)
        {
            wasFullscreen = fullscreen;
            if (unchecked(Environment.TickCount - lastRead) >= 200) Update(fullscreen);
            else if (!confirmTimer.IsEnabled) confirmTimer.Start();
        }

        /// <summary>Call regularly: follows icons coming and going, Explorer restarts, auto-hide and full-screen apps.</summary>
        public async void Update(bool fullscreen)
        {
            if (!active) return;
            if (reading) { readAgain = true; return; }
            reading = true;
            lastRead = Environment.TickCount;
            try
            {
                IntPtr h = Find();
                RECT r;
                if (h == IntPtr.Zero || !GetWindowRect(h, out r)) { Show(false); return; }
                var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                bool onScreen = !fullscreen && IsWindowVisible(h) && r.Bottom <= screen.Bottom + 2 && r.Bottom - r.Top < 200;

                // UI Automation asks Explorer, which may be busy: never on the UI thread.
                var found = await Task.Run(() => ReadLayout(h, r));
                if (!active) return;
                if (found == null) { Show(false); return; }

                bool glassNow = GlassBackdrop.SystemAllows;
                bool moved = h != bar || glassNow != useGlass;
                useGlass = glassNow;
                // While Explorer slides its icons together some are missing or a little off: grow at once, but follow anything else only once it has settled.
                bool unsettled = layout != null && !moved && found.Apps != layout.Apps
                    && !(found.Apps.Left < layout.Apps.Left - 12 || found.Apps.Right > layout.Apps.Right + 12);
                if (unsettled && (pending == null || pending.Apps != found.Apps))
                {
                    pending = found;
                    found = layout;
                    wasFullscreen = fullscreen;
                    confirmTimer.Stop();
                    confirmTimer.Start();
                }
                else pending = null;
                layout = found;
                bar = h;
                barRect = new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                if (moved || !visible) Snap();
                Apply(moved);
                if (onScreen && WorkArea.Set(r.Top, Settings.ExtendWindows))
                {
                    wasFullscreen = fullscreen;
                    confirmTimer.Start(); // look again once the windows have moved
                }
                else Refill();
                Show(onScreen);
                if (onScreen) { StackLayers(); MatchColours(); StartMoving(); }
            }
            catch (ElementNotAvailableException) { } // the taskbar was rebuilding itself; next time
            catch (Exception ex) { Log.Write("taskbar", ex); }
            finally { reading = false; }
            if (!readAgain) return;
            readAgain = false;
            Update(fullscreen);
        }

        /// <summary>For windows that do end at the taskbar (see WorkArea): there one would see a bare strip of wallpaper around the docks. Quick.</summary>
        public void Refill()
        {
            if (!active || mirror == null) return;
            int above = barRect.Y - 8, right = barRect.X + barRect.Width;
            var windows = new[] { barRect.X + 40, (barRect.X + right) / 2, right - 40 }.Select(x => Native.AppWindowAt(x, above)).ToList();
            filled = !windows.Contains(IntPtr.Zero) && windows.All(w => Native.BottomOf(w) <= barRect.Y + 20) && mirror.Set(barRect, windows);
            if (visible && strip != (filled ? 1 : 0)) StartMoving();
        }

        /// <summary>To the final positions without animation.</summary>
        void Snap()
        {
            appsLeft = layout.Apps.Left;
            appsRight = layout.Apps.Right;
            strip = filled ? 1 : 0;
        }

        /// <summary>Null while the taskbar has no buttons to show.</summary>
        static Layout ReadLayout(IntPtr h, RECT bar)
        {
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            request.Add(AutomationElement.BoundingRectangleProperty);
            request.Add(AutomationElement.AutomationIdProperty);
            request.Add(AutomationElement.ClassNameProperty);
            Rect widgets = Rect.Empty, apps = Rect.Empty;

            // Searching from the taskbar window itself does not always reach into its XAML content, so start inside it.
            const string content = "Windows.UI.Input.InputSite.WindowClass";
            IntPtr bridge = FindWindowEx(h, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            IntPtr inner = bridge == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(bridge, IntPtr.Zero, content, null);
            if (inner == IntPtr.Zero) inner = FindWindowEx(h, IntPtr.Zero, content, null);
            var frame = AutomationElement.FromHandle(inner == IntPtr.Zero ? h : inner);

            RECT t;
            IntPtr tray = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
            double trayLeft = tray != IntPtr.Zero && GetWindowRect(tray, out t) && t.Right > t.Left ? t.Left : bar.Right;

            using (request.Activate())
                foreach (AutomationElement e in frame.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
                {
                    Rect b = e.Cached.BoundingRectangle;
                    if (b.IsEmpty || b.Width < 4) continue;
                    if (e.Cached.AutomationId == "WidgetsButton") widgets.Union(b);
                    else
                    {
                        // Start, search and task view are toggle buttons; the rest are app buttons or groups of them.
                        string cls = e.Cached.ClassName;
                        if ((cls == "ToggleButton" || cls.StartsWith("Taskbar.TaskList")) && b.Right <= trayLeft + 1) apps.Union(b);
                    }
                }
            if (apps.IsEmpty) return null;

            return new Layout { Widgets = widgets, Apps = apps, TrayLeft = trayLeft };
        }

        /// <summary>What is where on the taskbar, in screen pixels.</summary>
        class Layout
        {
            public Rect Widgets, Apps;
            public double TrayLeft;
        }

        /// <summary>The visible docks, relative to the taskbar window. Also decides where the chat button goes.</summary>
        List<Int32Rect> Compose()
        {
            var result = new List<Int32Rect>();
            int height = barRect.Height;
            Action<double, double> add = (l, r) =>
            {
                int left = Math.Max(Inset, (int)l - barRect.X), right = Math.Min(barRect.Width - Inset, (int)r - barRect.X);
                if (right - left > 2 * Corner) result.Add(new Int32Rect(left, Inset, right - left, height - 2 * Inset));
            };
            double left0 = appsLeft - AppPadding, right0 = appsRight + AppPadding, trayStart = layout.TrayLeft - SidePadding;
            bool full = right0 + 6 > trayStart; // no room left: one dock, tray included, no chat button
            bool chat = !full && right0 + ChatWidth + 6 <= trayStart;
            if (chat) right0 += ChatWidth;
            chatRect = chat ? new Rect(Math.Round(appsRight) + 6, barRect.Y + Inset, AppPadding + ChatWidth - 6, height - 2 * Inset) : Rect.Empty;

            // The middle first: the layers are reused by position, and this one is always there.
            bool hasWidgets = !layout.Widgets.IsEmpty;
            joined = hasWidgets && layout.Widgets.Right + SidePadding + 6 > left0;
            if (joined) left0 = Math.Min(left0, layout.Widgets.Left - SidePadding);
            add(left0, full ? barRect.X + barRect.Width : right0);
            if (hasWidgets && !joined)
            {
                double l = layout.Widgets.Left - SidePadding, width = layout.Widgets.Width + 2 * SidePadding;
                add(l, l + width * (Settings.DockSides ? 1 : revealLeft));
            }
            if (!full)
            {
                double end = barRect.X + barRect.Width - Inset;
                add(end - (end - trayStart) * (Settings.DockSides ? 1 : revealRight), end);
            }
            return result;
        }

        /// <summary>Cheap check whether the pointer has done anything that needs animating.</summary>
        void WatchPointer()
        {
            if (layout == null || !visible || rim == null) return;
            if (!Native.IsJustBelow(ground.Handle, bar)) StackLayers(); // Explorer moves the taskbar at times, and our black surface must never end up over the icons
            if (moving) return;
            var p = System.Windows.Forms.Cursor.Position;
            // Attentive only near the taskbar.
            var pace = TimeSpan.FromMilliseconds(p.Y > barRect.Y - 200 ? 40 : 150);
            if (pointerTimer.Interval != pace) pointerTimer.Interval = pace;
            bool left, right;
            SideWanted(p, out left, out right);
            bool settled = Settings.DockSides || (revealLeft == (left ? 1 : 0) && revealRight == (right ? 1 : 0));
            if (settled && button.Settled) return;
            StartMoving();
        }

        /// <summary>Whether the side docks should be out: while the pointer is at their place, and a little longer.</summary>
        void SideWanted(System.Drawing.Point p, out bool left, out bool right)
        {
            int now = Environment.TickCount;
            bool onBar = OnBar(p);
            // Windows now have content of their own down there: only the very edge of the screen calls a side dock.
            if (Settings.ExtendWindows && revealLeft == 0 && revealRight == 0) onBar &= p.Y >= barRect.Y + barRect.Height - 4;
            if (onBar && p.X < layout.Apps.Left - AppPadding) lastOnLeft = now;
            if (onBar && p.X > Math.Max(layout.Apps.Right + AppPadding + ChatWidth, layout.TrayLeft - 60)) lastOnRight = now;
            left = now - lastOnLeft < 350;
            right = now - lastOnRight < 350;
        }

        bool OnBar(System.Drawing.Point p)
        {
            return p.X >= barRect.X && p.X < barRect.X + barRect.Width && p.Y >= barRect.Y && p.Y < barRect.Y + barRect.Height;
        }

        void StartMoving()
        {
            if (moving || !visible || rim == null) return;
            moving = true;
            clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        void StopMoving()
        {
            if (!moving) return;
            moving = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        /// <summary>
        /// The dock growing and shrinking with its icons, the chat button, and the hidden side docks, which slide out while the pointer is at
        /// their place on the taskbar. Runs only while something moves.
        /// </summary>
        void OnFrame(object sender, EventArgs e)
        {
            if (!visible) { StopMoving(); return; }
            double dt = SystemParameters.ClientAreaAnimation ? Math.Min(clock.Elapsed.TotalSeconds, 0.05) : 10;
            clock.Restart();
            var p = System.Windows.Forms.Cursor.Position;

            bool left, right;
            SideWanted(p, out left, out right);

            double rest = 0;
            var before = Tuple.Create(revealLeft, revealRight, appsLeft, appsRight);
            appsLeft = HoverEffect.Follow(appsLeft, layout.Apps.Left, 16, dt, ref rest);
            appsRight = HoverEffect.Follow(appsRight, layout.Apps.Right, 16, dt, ref rest);
            double oldStrip = strip;
            strip = HoverEffect.Follow(strip, filled ? 1 : 0, 16, dt, ref rest);
            if (strip != oldStrip) ShowStrip();
            rim.Advance(dt, ref rest);
            button.Advance(dt, ref rest);
            if (!Settings.DockSides)
            {
                revealLeft = HoverEffect.Follow(revealLeft, left ? 1 : 0, 13, dt, ref rest);
                revealRight = HoverEffect.Follow(revealRight, right ? 1 : 0, 13, dt, ref rest);
            }
            if (!before.Equals(Tuple.Create(revealLeft, revealRight, appsLeft, appsRight))) Apply(false);
            if (rest > 0) return;
            StopMoving();
            if (MatchColours()) StartMoving();
        }

        /// <summary>
        /// The parts of the taskbar that stay: straight cuts only, because Windows does not smooth the edge of a clip region.
        /// The rounded ends are drawn by RimWindow and ChatButton.
        /// </summary>
        List<Int32Rect> Bodies(List<Int32Rect> pieces)
        {
            return pieces.Select((p, i) =>
            {
                int left = p.X + (i == 0 && !joined ? AppPadding - 6 : SidePadding);
                int right = i == 0 && !chatRect.IsEmpty ? (int)chatRect.X - barRect.X : p.X + p.Width - SidePadding;
                return new Int32Rect(left, p.Y + 1, Math.Max(0, right - left), p.Height - 2);
            }).ToList();
        }

        static void ApplyToTaskbar(IntPtr h, List<Int32Rect> bodies, byte opacity, bool force)
        {
            IntPtr want = CreateRectRgn(0, 0, 0, 0), have = CreateRectRgn(0, 0, 0, 0);
            foreach (var p in bodies)
            {
                IntPtr one = CreateRectRgn(p.X, p.Y, p.X + p.Width, p.Y + p.Height);
                CombineRgn(want, want, one, 2); // RGN_OR
                DeleteObject(one);
            }
            bool same = GetWindowRgn(h, have) != 0 && EqualRgn(want, have);
            DeleteObject(have);
            if (same) DeleteObject(want);
            else SetWindowRgn(h, want, true); // the system owns the region from here on

            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & WS_EX_LAYERED) != 0 && !force) return;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex | WS_EX_LAYERED);
            SetLayeredWindowAttributes(h, 0, opacity, 2);
        }

        void Apply(bool force)
        {
            var old = placedOn;
            var pieces = Compose();
            byte opacity = (byte)Math.Max(Settings.DockOpacity, useGlass ? 0 : 215); // sharp shapes behind the icons need more cover
            var bodies = Bodies(pieces);
            ApplyToTaskbar(bar, bodies, opacity, force);
            if (!force && old == barRect && pieces.SequenceEqual(shown) && chatRect == placedChat) return;
            bool restack = pieces.Count != shown.Count || rim == null;
            shown = pieces;
            placedOn = barRect;
            placedChat = chatRect;

            if (rim == null) { rim = new RimWindow(); ground = new GroundWindow(); button = new ChatButton(); mirror = new WindowMirror(); button.Clicked += OnChat; }
            rim.Set(barRect, shown, bodies, chatRect.IsEmpty);
            ground.Set(barRect, shown, !useGlass);
            if (useGlass)
            {
                for (int i = 0; i < shown.Count && i < glass.Length; i++)
                {
                    if (glass[i] == null) glass[i] = new GlassBackdrop(0xD0, 0, 0, 0); // black, with a hint of what is behind; the taskbar's own acrylic picks it up too
                    var p = shown[i];
                    glass[i].Place(new Rect(barRect.X + p.X, barRect.Y + p.Y, p.Width, p.Height));
                    glass[i].SetShape(new Rect(0.5, 0.5, p.Width - 1, p.Height - 1), Corner);
                }
            }
            if (!chatRect.IsEmpty) button.Set(chatRect);
            if (!force && !restack) return;
            bool on = visible;
            visible = !on; // so that Show() applies to newly used layers
            Show(on);
            if (on) StackLayers();
        }

        /// <summary>
        /// The rounded ends and the chat button continue the taskbar's surface, whose colour depends on what is behind it:
        /// take it from the screen, right beside each of them. True when something changed.
        /// </summary>
        bool MatchColours()
        {
            if (!visible || appsLeft != layout.Apps.Left || appsRight != layout.Apps.Right) return false;
            bool changed = false;
            foreach (var cap in rim.Caps) changed |= Match(cap.Surface, cap.SampleX);
            if (!chatRect.IsEmpty) changed |= Match(button.Surface, (int)chatRect.X - barRect.X - 4);
            return changed;
        }

        bool Match(Surface surface, int x)
        {
            using (var bmp = new System.Drawing.Bitmap(3, barRect.Height - 2 * Inset - 8))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen(barRect.X + x, barRect.Y + Inset + 4, 0, 0, bmp.Size);
                int red = 0, green = 0, blue = 0, n = bmp.Width * bmp.Height;
                for (int i = 0; i < bmp.Width; i++)
                    for (int j = 0; j < bmp.Height; j++)
                    {
                        var c = bmp.GetPixel(i, j);
                        red += c.R; green += c.G; blue += c.B;
                    }
                return surface.Match(red / n, green / n, blue / n);
            }
        }

        /// <summary>A colour gliding towards the one it should have.</summary>
        class Surface
        {
            readonly double[] now = { 0x2C, 0x2C, 0x2C }, target = { 0x2C, 0x2C, 0x2C };

            public Brush Brush { get { return new SolidColorBrush(Color.FromRgb((byte)now[0], (byte)now[1], (byte)now[2])); } }

            public bool Match(params int[] rgb)
            {
                bool changed = false;
                for (int i = 0; i < 3; i++)
                {
                    if (Math.Abs(rgb[i] - target[i]) < 1.5) continue; // grain
                    target[i] = rgb[i];
                    changed = true;
                }
                return changed;
            }

            public bool Advance(double dt, ref double rest)
            {
                bool changed = false;
                for (int i = 0; i < 3; i++)
                {
                    double next = HoverEffect.Follow(now[i], target[i], 20, dt, ref rest);
                    changed |= next != now[i];
                    now[i] = next;
                }
                return changed;
            }
        }

        void OnChat()
        {
            if (ChatRequested != null) ChatRequested(chatRect.X + chatRect.Width / 2, barRect.Y);
        }

        /// <summary>Front to back: button and rim, the taskbar itself, glass, shadow, the strip behind it all.</summary>
        void StackLayers()
        {
            uint band;
            bool raised = GetWindowBand(bar, out band) && band > 1; // then it is above all of these anyway
            var order = new List<IntPtr> { button.Handle, rim.Handle };
            if (!raised) order.Add(bar);
            order.AddRange(glass.Where(g => g != null).Select(g => g.Handle));
            order.Add(ground.Handle);
            order.Add(mirror.Handle);
            if (Native.AreStacked(order)) return; // moving them needlessly can flicker
            Native.BringToTop(rim.Handle);
            Native.BringToTop(button.Handle);
            for (int i = raised ? 2 : 3; i < order.Count; i++) Native.PutBelow(order[i], order[i - 1]);
        }

        void Show(bool on)
        {
            if (on == visible) return;
            visible = on;
            if (rim == null) return;
            ShowStrip();
            rim.Visibility = ground.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            button.Visibility = on && !chatRect.IsEmpty ? Visibility.Visible : Visibility.Hidden;
        }

        void ShowStrip()
        {
            mirror.Opacity = strip;
            mirror.Visible = visible && strip > 0;
            for (int i = 0; i < glass.Length; i++) if (glass[i] != null) glass[i].Visible = visible && useGlass && i < shown.Count;
        }

        /// <summary>Transparent window that never takes focus. Drawn in device pixels.</summary>
        class LayerWindow : Window
        {
            protected readonly double Scale;
            public IntPtr Handle { get; private set; }

            protected LayerWindow(string title, bool clickThrough)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                Title = title;
                Handle = new WindowInteropHelper(this).EnsureHandle();
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, Native.GetWindowLong(Handle, Native.GWL_EXSTYLE)
                    | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | (clickThrough ? 0x20 /* TRANSPARENT */ : 0));
                Scale = HwndSource.FromHwnd(Handle).CompositionTarget.TransformToDevice.M11;
            }

            protected void PlacePixels(double x, double y, double w, double h)
            {
                Left = x / Scale; Top = y / Scale; Width = w / Scale; Height = h / Scale;
                InvalidateVisual();
            }
        }

        /// <summary>The rounded ends of the docks, and the same light rim as the island.</summary>
        class RimWindow : LayerWindow
        {
            public class Cap
            {
                public readonly Surface Surface = new Surface();
                public Rect Area;
                public Int32Rect Piece;
                public int SampleX;
            }

            readonly List<Cap> spare = new List<Cap>(); // by position, so that they keep their colour
            public readonly List<Cap> Caps = new List<Cap>();
            readonly Brush edge = new LinearGradientBrush(Color.FromArgb(0x60, 255, 255, 255), Color.FromArgb(0x30, 255, 255, 255), 90);
            List<Int32Rect> pieces = new List<Int32Rect>();

            public RimWindow() : base("Dynamic Island Dock", true) { }

            public void Set(Int32Rect bar, List<Int32Rect> p, List<Int32Rect> bodies, bool rightEnd)
            {
                pieces = p.ToList();
                Caps.Clear();
                for (int i = 0; i < p.Count; i++)
                {
                    int end = p[i].X + p[i].Width, bodyEnd = bodies[i].X + bodies[i].Width;
                    AddCap(2 * i, p[i], p[i].X, bodies[i].X, bodies[i].X + 1);
                    if (i > 0 || rightEnd) AddCap(2 * i + 1, p[i], bodyEnd, end, bodyEnd - 4);
                }
                PlacePixels(bar.X, bar.Y, bar.Width, bar.Height);
            }

            void AddCap(int index, Int32Rect piece, int from, int to, int sampleX)
            {
                while (spare.Count <= index) spare.Add(new Cap());
                var cap = spare[index];
                cap.Piece = piece;
                cap.Area = new Rect(from, 0, Math.Max(0, to - from), piece.Y * 2 + piece.Height);
                cap.SampleX = sampleX;
                Caps.Add(cap);
            }

            public void Advance(double dt, ref double rest)
            {
                bool changed = false;
                foreach (var cap in Caps) changed |= cap.Surface.Advance(dt, ref rest);
                if (changed) InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                dc.PushTransform(new ScaleTransform(1 / Scale, 1 / Scale));
                foreach (var cap in Caps)
                {
                    dc.PushClip(new RectangleGeometry(cap.Area));
                    dc.DrawRoundedRectangle(cap.Surface.Brush, null, new Rect(cap.Piece.X + 1, cap.Piece.Y + 1, cap.Piece.Width - 2, cap.Piece.Height - 2), Corner - 0.5, Corner - 0.5);
                    dc.Pop();
                }
                var pen = new Pen(edge, 1);
                foreach (var p in pieces) dc.DrawRoundedRectangle(null, pen, new Rect(p.X + 0.5, p.Y + 0.5, p.Width - 1, p.Height - 1), Corner, Corner);
                dc.Pop();
            }
        }

        /// <summary>Below the taskbar: soft shadows, and a black surface when there is no glass.</summary>
        class GroundWindow : LayerWindow
        {
            const int Spread = 22;
            static readonly Brush Black = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)); // stands in for the glass
            List<Int32Rect> pieces = new List<Int32Rect>();
            Int32Rect bar;
            bool black;
            public GroundWindow() : base("Dynamic Island Dock Shadow", true) { }

            public void Set(Int32Rect b, List<Int32Rect> p, bool fill)
            {
                black = fill;
                bar = b;
                pieces = p.ToList();
                PlacePixels(b.X, b.Y - Spread, b.Width, b.Height + Spread);
            }

            protected override void OnRender(DrawingContext dc)
            {
                dc.PushTransform(new ScaleTransform(1 / Scale, 1 / Scale));
                foreach (var p in pieces)
                {
                    // Many faint, growing outlines add up to a blur. Only outside the dock: it must not darken what shows through.
                    var piece = new Rect(p.X, p.Y + Spread, p.Width, p.Height);
                    dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                        new RectangleGeometry(new Rect(0, 0, bar.Width, bar.Height + Spread)), new RectangleGeometry(piece, Corner, Corner)));
                    for (int i = 1; i <= Spread; i += 2)
                    {
                        var r = piece;
                        r.Inflate(i, i);
                        r.Offset(0, 2);
                        double fade = 1 - (double)i / Spread;
                        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(26 * fade), 0, 0, 0)), null, r, Corner + i, Corner + i);
                    }
                    dc.Pop();
                    if (black) dc.DrawRoundedRectangle(Black, null, Rect.Inflate(piece, -0.5, -0.5), Corner, Corner);
                }
                dc.Pop();
            }
        }

        /// <summary>The assistant's button, on the free end of the app dock.</summary>
        class ChatButton : LayerWindow
        {
            public event Action Clicked;

            public ChatButton() : base("Claude", false)
            {
                ToolTip = "Trợ lý Claude";
                MouseLeftButtonUp += (s, e) => { if (Clicked != null) Clicked(); };
            }

            double hover;
            public bool Settled { get { return hover == (IsMouseOver ? 1 : 0); } }

            public void Advance(double dt, ref double rest)
            {
                double next = HoverEffect.Follow(hover, IsMouseOver ? 1 : 0, 14, dt, ref rest);
                bool changed = next != hover;
                hover = next;
                changed |= Surface.Advance(dt, ref rest);
                if (!changed) return;
                InvalidateVisual();
            }

            /// <summary>It fills the end of the dock, where the taskbar has been cut away.</summary>
            public readonly Surface Surface = new Surface();

            public void Set(Rect r) { PlacePixels(r.X, r.Y, r.Width, r.Height); }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                double corner = Corner / Scale;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
                dc.DrawRoundedRectangle(Surface.Brush, null, new Rect(-2 * corner, 1, w + 2 * corner - 1, h - 2), corner, corner);
                dc.Pop();
                // Separator, then a speech bubble with a spark: distinct from the icon of the Claude app itself.
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), null, new Rect(0, h / 2 - 9, 1, 18));
                var c = new Point(w * 0.41, h / 2 - 1);
                // The same quiet tile Windows puts behind its own taskbar buttons.
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(0x14 * hover), 255, 255, 255)), null, new Rect(c.X - 20, 2, 40, h - 4), 5, 5);
                var bubble = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
                dc.DrawRoundedRectangle(bubble, null, new Rect(c.X - 12, c.Y - 11, 24, 21), 7, 7);
                var tail = new StreamGeometry();
                using (var g = tail.Open())
                {
                    g.BeginFigure(new Point(c.X - 7, c.Y + 8), true, true);
                    g.LineTo(new Point(c.X - 7, c.Y + 14), true, false);
                    g.LineTo(new Point(c.X, c.Y + 9), true, false);
                }
                dc.DrawGeometry(bubble, null, tail);
                var pen = new Pen(Brushes.White, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                for (int i = 0; i < 4; i++)
                {
                    double a = i * Math.PI / 4;
                    var d = new Vector(Math.Cos(a), Math.Sin(a)) * 5.5;
                    var m = new Point(c.X, c.Y - 0.5);
                    dc.DrawLine(pen, m - d, m + d);
                }
            }
        }
    }
}
