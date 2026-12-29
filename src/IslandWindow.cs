using System;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DynamicIsland
{
    enum IslandState { Idle, Compact, Alert, Notify, Expanded, Micro } // same order as the layers
    enum IslandPage { Media, Notes, Tools }

    /// <summary>
    /// A fixed-size transparent window; only the black "Island" border inside it animates.
    /// Fully transparent pixels of a layered window let clicks through to the apps below.
    /// </summary>
    class IslandWindow : Window
    {
        const double WindowWidth = 480, WindowHeight = 246; // leaves room for the spring to overshoot
        static readonly CultureInfo Vi = new CultureInfo("vi-VN");
        static readonly Color Green = Color.FromRgb(0x30, 0xD1, 0x58), Red = Color.FromRgb(0xFF, 0x45, 0x3A),
                              Blue = Color.FromRgb(0x0A, 0x84, 0xFF), Orange = Color.FromRgb(0xFF, 0x9F, 0x0A);

        readonly FrameworkElement root;
        readonly Border island;
        readonly Grid content;
        readonly Grid[] layers;
        readonly HoverEffect hover;
        GlassBackdrop glass;
        bool glassOn;
        readonly ScaleTransform[] bars = new ScaleTransform[5];
        readonly Random random = new Random();

        internal readonly MediaService Media;
        readonly AudioService audio = new AudioService();
        internal readonly NotificationService Notes = new NotificationService();
        readonly TaskbarDock dock = new TaskbarDock();
        readonly SystemStats stats = new SystemStats();
        readonly BluetoothService bluetooth = new BluetoothService();

        readonly DispatcherTimer fastTimer, slowTimer, barsTimer, alertTimer, hoverTimer, leaveTimer;
        int slowTicks;
        WindowWatcher watcher;

        IslandState state = IslandState.Idle;
        bool expanded, alerting, hidden, hovered, unseen, tucked;
        IslandPage page;
        IslandState alertKind;
        bool noteShown, trackShown;
        string lastTrack;
        DateTime pausedAt = DateTime.MinValue;
        bool wasPlaying;
        DateTime? timerEnd;
        double peakMax = 0.05;
        bool? onAc, online;
        bool lowWarned;
        IntPtr handle;

        public Forms.ContextMenuStrip Menu;

        public IslandWindow()
        {
            Title = "Dynamic Island";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = WindowWidth;
            Height = WindowHeight;

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
                root = (FrameworkElement)XamlReader.Load(s);
            base.Content = root;
            island = Find<Border>("Island");
            content = Find<Grid>("Content");
            layers = new[] { Find<Grid>("IdleLayer"), Find<Grid>("CompactLayer"), Find<Grid>("AlertLayer"), Find<Grid>("NotifyLayer"), Find<Grid>("ExpandedLayer"), Find<Grid>("MicroLayer") };

            foreach (var layer in layers)
            {
                layer.RenderTransformOrigin = new Point(0.5, 0);
                layer.RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform() } };
            }
            hover = new HoverEffect(island, Find<Rectangle>("Surface"));
            hover.Moved += UpdateGlassShape;

            Media = new MediaService(Dispatcher);
            Media.Changed += RefreshMedia;
            Notes.Changed += RebuildNotes;
            Notes.Arrived += OnNote;
            bluetooth.Changed += (name, on) =>
                ShowAlert("\uE702", name, on ? "Đã kết nối" : "Đã ngắt", on ? Blue : Colors.Gray, -1, 3000);

            BuildBars();
            BuildTimerButtons();
            WireInput();

            fastTimer = NewTimer(120, OnFastTick);
            slowTimer = NewTimer(500, OnSlowTick);
            barsTimer = NewTimer(40, AnimateBars);
            alertTimer = NewTimer(1600, () => { alertTimer.Stop(); alerting = false; UpdateState(); });
            hoverTimer = NewTimer(300, () => { hoverTimer.Stop(); if (Settings.ExpandOnHover) SetExpanded(true); });
            leaveTimer = NewTimer(400, () =>
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed) return; // still dragging a slider
                leaveTimer.Stop(); SetExpanded(false);
            });

            RefreshClock();
            RefreshMedia();
            RebuildNotes();
            ApplyLayers(false);
        }

        T Find<T>(string name) where T : class { return (T)root.FindName(name); }
        TextBlock Text(string name) { return Find<TextBlock>(name); }

        DispatcherTimer NewTimer(int ms, Action tick)
        {
            var t = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => tick();
            return t;
        }

        // ---------- Window ----------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            handle = new WindowInteropHelper(this).Handle;
            // Never take focus, never appear in Alt+Tab.
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE,
                Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(handle).AddHook(WndProc);
            Place();
            ApplyGlass();
        }

        static readonly Brush SolidFill = Brushes.Black;
        static readonly Brush ClearFill = new SolidColorBrush(Color.FromArgb(0xDC, 0x10, 0x10, 0x14));
        // Practically invisible, but keeps the island clickable: fully transparent pixels let the mouse through.
        static readonly Brush GlassFill = new SolidColorBrush(Color.FromArgb(2, 0, 0, 0));

        /// <summary>Blurred glass when Windows allows it, otherwise plainly see-through; solid black when the user prefers that.</summary>
        public void ApplyGlass()
        {
            bool on = Settings.Glass && GlassBackdrop.SystemAllows;
            if (on && glass == null)
            {
                try
                {
                    glass = new GlassBackdrop(0x70, 0x10, 0x10, 0x14);
                    new WindowInteropHelper(this).Owner = glass.Handle;
                }
                catch (Exception ex) { Log.Write("glass", ex); }
            }
            on &= glass != null;
            glassOn = on;
            if (glass != null) glass.Visible = on && !hidden;
            island.Background = on ? GlassFill : Settings.Glass ? ClearFill : SolidFill;
            hover.Glass = Settings.Glass;
            // Clear glass over a bright window needs a soft shadow behind the white text.
            // Kept as a picture, so that fading and scaling need not draw text and shadow again for every frame.
            foreach (var layer in layers)
                layer.CacheMode = new BitmapCache(DeviceScale) { SnapsToDevicePixels = true };
            foreach (var layer in layers)
                layer.Effect = Settings.Glass ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 7, ShadowDepth = 0, Opacity = 0.6 } : null;
            UpdateGlassShape();
        }

        const int GlassFrames = 3;
        readonly System.Collections.Generic.Queue<Rect> glassHistory = new System.Collections.Generic.Queue<Rect>();
        Rect glassPlace;
        bool glassMoving;

        void UpdateGlassShape()
        {
            if (glass == null || glassMoving) return;
            glassMoving = true;
            CompositionTarget.Rendering += OnGlassFrame;
        }

        /// <summary>
        /// Glass reaches the screen slightly before WPF's own drawing. Using the smallest of the last few shapes
        /// keeps it aligned with the rim while the island grows.
        /// </summary>
        void OnGlassFrame(object sender, EventArgs e)
        {
            var source = PresentationSource.FromVisual(this);
            if (source == null || island.ActualWidth < 2) return;
            double scale = source.CompositionTarget.TransformToDevice.M11;

            var window = new Rect(Left, Top, WindowWidth, WindowHeight);
            window.Scale(scale, scale);
            if (window != glassPlace) { glassPlace = window; glass.Place(window); }

            // Half a pixel inside the rim; flush with the screen edge at the top.
            Rect now = island.TransformToAncestor(root).TransformBounds(
                new Rect(0.5, 0, island.ActualWidth - 1, island.ActualHeight - 0.5));
            glassHistory.Enqueue(now);
            while (glassHistory.Count > GlassFrames) glassHistory.Dequeue();
            Rect r = now;
            bool settled = glassHistory.Count == GlassFrames;
            foreach (Rect old in glassHistory)
            {
                settled &= old == now;
                r.Intersect(old);
            }
            double radius = Radius(r.Height);
            r = new Rect(r.X, r.Y - radius, r.Width, r.Height + radius);
            r.Scale(scale, scale);
            glass.SetShape(r, radius * scale);

            if (settled)
            {
                glassMoving = false;
                glassHistory.Clear();
                CompositionTarget.Rendering -= OnGlassFrame;
            }
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != Native.WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }

        void Place()
        {
            Left = (SystemParameters.PrimaryScreenWidth - WindowWidth) / 2;
            Top = 0;
            UpdateGlassShape();
        }

        /// <summary>Runs inside the dispatcher, whose synchronization context brings every await back to the UI thread.</summary>
        public void Start() { Dispatcher.BeginInvoke((Action)StartCore); }

        async void StartCore()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke((Action)Place);
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) Dispatcher.BeginInvoke((Action)(() => { ApplyGlass(); RefreshDock(); }));
            };
            NetworkChange.NetworkAvailabilityChanged += (s, e) => Dispatcher.BeginInvoke((Action)CheckNetwork);
            online = NetworkInterface.GetIsNetworkAvailable();
            stats.Sample();
            RefreshStats();
            RefreshAudioDevice();
            CheckPower();
            dock.ChatRequested += ToggleChat;
            ApplyDock();
            fastTimer.Start();
            slowTimer.Start();
            watcher = new WindowWatcher();
            watcher.Changed += () => Guard("windows changed", OnWindowsChanged);
            watcher.TitleChanged += () => Guard("title changed", dock.FitWindows);
            try { bluetooth.Start(Dispatcher); } catch (Exception ex) { Log.Write("bluetooth", ex); }
            try { await Notes.StartAsync(); } catch (Exception ex) { Log.Write("notifications start", ex); }
            RebuildNotes();
            try { await Media.StartAsync(); } catch (Exception ex) { Log.Write("media start", ex); }
        }

        // ---------- State and animation ----------

        public void Refresh() { UpdateState(true); }

        void SetExpanded(bool on)
        {
            if (on == expanded) return;
            expanded = on;
            if (on)
            {
                page = alerting && noteShown ? IslandPage.Notes
                    : Media.IsPlaying || (alerting && trackShown) ? IslandPage.Media
                    : unseen ? IslandPage.Notes
                    : timerEnd != null || !Media.HasMedia ? IslandPage.Tools
                    : IslandPage.Media;
                if (page == IslandPage.Notes) RebuildNotes(); // refresh "x minutes ago"
                RefreshVolume();
                OpenTools();
                RefreshExpanded();
            }
            UpdateState();
        }

        void UpdateState(bool force = false)
        {
            bool mediaActive = Media.HasMedia && (Media.IsPlaying || DateTime.Now - pausedAt < TimeSpan.FromSeconds(20));
            IslandState next = expanded ? IslandState.Expanded
                : alerting ? alertKind
                : mediaActive || timerEnd != null ? IslandState.Compact
                : IslandState.Idle;
            // Touching the tucked notch drops the full bar at once; resting on it then opens the panel.
            if (tucked && !hovered && (next == IslandState.Idle || next == IslandState.Compact)) next = IslandState.Micro;

            bool animateBars = next == IslandState.Compact && Media.IsPlaying && timerEnd == null && !hidden;
            if (animateBars != barsTimer.IsEnabled) { if (animateBars) barsTimer.Start(); else barsTimer.Stop(); }

            if (next == state && !force) return;
            state = next;
            ApplyLayers(true);
        }

        void ApplyLayers(bool animate)
        {
            bool wide = Settings.IdleStats;
            Find<StackPanel>("IdleStats").Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            double w = wide ? 290 : 128, h = 30;
            switch (state)
            {
                case IslandState.Micro: w = 230; h = 20; break;
                case IslandState.Compact: w = 262; h = 35; break;
                case IslandState.Alert: w = 312; h = 46; break;
                case IslandState.Notify: w = 362; h = 66; break;
                case IslandState.Expanded: w = 402; h = 216; break;
            }

            // Under the pointer the pill swells a little at once, before it opens.
            bool swell = hovered && state != IslandState.Expanded;
            if (swell) { w += 16; h += 6; }
            hover.Magnetic = state != IslandState.Expanded;

            for (int i = 0; i < layers.Length; i++)
            {
                bool on = i == (int)state;
                layers[i].IsHitTestVisible = on;
                Animate(layers[i], OpacityProperty, on ? 1 : 0, on ? 260 : 120, on ? 90 : 0, null, animate);
                // Contents scale up into place together with the shape.
                var parts = ((TransformGroup)layers[i].RenderTransform).Children;
                var settle = new QuinticEase { EasingMode = EasingMode.EaseOut };
                Animate(parts[0], ScaleTransform.ScaleXProperty, on ? 1 : 0.9, 450, 0, settle, animate);
                Animate(parts[0], ScaleTransform.ScaleYProperty, on ? 1 : 0.9, 450, 0, settle, animate);
                Animate(parts[1], TranslateTransform.YProperty, on && swell ? 3 : 0, 300, 0, settle, animate);
            }

            // Overshoot when growing (springy), settle smoothly when shrinking.
            bool growing = w > island.ActualWidth;
            int ms = growing ? 700 : 480;
            IEasingFunction ease = growing
                ? (IEasingFunction)new SpringEase()
                : new SpringEase(0.82);
            Animate(island, WidthProperty, w, ms, 0, ease, animate);
            Animate(island, HeightProperty, h, ms, 0, ease, animate);
        }

        static void Animate(DependencyObject e, DependencyProperty p, double to, int ms, int delay, IEasingFunction ease, bool animate)
        {
            var target = (IAnimatable)e;
            if (!animate || !SystemParameters.ClientAreaAnimation) { target.BeginAnimation(p, null); e.SetValue(p, to); return; }
            // While a delayed animation waits, the property shows its base value: make that the current one.
            e.SetValue(p, e.GetValue(p));
            target.BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delay),
                EasingFunction = ease
            });
        }

        static double Radius(double height) { return Math.Min(height / 2, 30); }

        void OnIslandResized()
        {
            // Like a notch: flat where it meets the screen edge, round below. The clip's upper corners lie off-screen.
            double r = Radius(island.ActualHeight);
            island.CornerRadius = new CornerRadius(0, 0, r, r);
            content.Clip = new RectangleGeometry(new Rect(0, -r, content.ActualWidth, content.ActualHeight + r), r, r);
            UpdateGlassShape();
        }

        internal void ShowAlert(string icon, string text, string detail, Color color, int bar, int ms)
        {
            var brush = new SolidColorBrush(color);
            Text("AlertIcon").Text = icon;
            Text("AlertIcon").Foreground = brush;
            Text("AlertText").Text = text;
            Text("AlertDetail").Text = detail;
            Text("AlertDetail").Foreground = bar >= 0 ? Brushes.White : brush;
            Find<Border>("AlertTrack").Visibility = bar >= 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<Border>("AlertFill").Background = brush;
            Find<Border>("AlertFill").Width = 190 * Math.Max(0, bar) / 100.0;
            StartAlert(IslandState.Alert, ms);
        }

        void StartAlert(IslandState kind, int ms)
        {
            alertKind = kind;
            noteShown = trackShown = false;
            alerting = true;
            alertTimer.Stop();
            alertTimer.Interval = TimeSpan.FromMilliseconds(ms);
            alertTimer.Start();
            UpdateState();
        }

        // ---------- Input ----------

        void WireInput()
        {
            island.SizeChanged += (s, e) => OnIslandResized();
            island.MouseEnter += (s, e) => { leaveTimer.Stop(); SetHovered(true); if (!expanded) hoverTimer.Start(); };
            island.MouseMove += (s, e) =>
            {
                // Tucked, it sits right above browser tabs: open only when the pointer rests, not while it passes by.
                if (!tucked || !hoverTimer.IsEnabled) return;
                hoverTimer.Stop();
                hoverTimer.Start();
            };
            island.MouseLeave += (s, e) => { hoverTimer.Stop(); SetHovered(false); if (expanded) leaveTimer.Start(); };
            island.MouseLeftButtonUp += (s, e) => { hoverTimer.Stop(); SetExpanded(true); };
            island.MouseWheel += (s, e) => Guard("volume", () => audio.Nudge(e.Delta > 0 ? 2 : -2));
            island.MouseRightButtonUp += (s, e) =>
            {
                if (Menu == null) return;
                Menu.Show(Forms.Cursor.Position);
                Native.SetForegroundWindow(Menu.Handle); // so that a click elsewhere closes the menu
            };

            Click("BtnPlay", Media.TogglePlay);
            Click("BtnNext", Media.Next);
            Click("BtnPrev", Media.Previous);
            Click("TabMedia", () => { page = IslandPage.Media; RefreshClock(); RefreshExpanded(); });
            Click("TabTools", () => { page = IslandPage.Tools; OpenTools(); RefreshExpanded(); });
            Click("TabNotes", () => { page = IslandPage.Notes; RefreshClock(); RebuildNotes(); RefreshExpanded(); });
            Click("BtnShuffle", Media.ToggleShuffle);
            Click("BtnRepeat", Media.CycleRepeat);
            Click("BtnSource", () => Guard("media source", Media.NextSource));
            Click("BtnMute", () => Guard("mute", audio.ToggleMute));
            Click("BtnClearNotes", Notes.Clear);
            Find<Border>("Art").MouseLeftButtonUp += (s, e) => Guard("open player", () => Apps.Open(Media.SourceId));

            var vol = Find<Grid>("VolArea");
            Action<MouseEventArgs> setVolume = e => Guard("volume", () =>
            {
                audio.SetVolume(e.GetPosition(vol).X / vol.ActualWidth);
                audio.Poll();
                RefreshVolume();
            });
            vol.MouseLeftButtonDown += (s, e) => { vol.CaptureMouse(); setVolume(e); };
            vol.MouseMove += (s, e) => { if (vol.IsMouseCaptured) setVolume(e); };
            vol.MouseLeftButtonUp += (s, e) => vol.ReleaseMouseCapture();
            vol.MouseEnter += (s, e) => Thicken("Vol", true);
            vol.MouseLeave += (s, e) => Thicken("Vol", false);
            Click("TimerCancel", () => { timerEnd = null; RefreshExpanded(); });

            var seek = Find<Grid>("SeekArea");
            seek.MouseEnter += (s, e) => Thicken("Seek", true);
            seek.MouseLeave += (s, e) => Thicken("Seek", false);
            seek.MouseLeftButtonDown += (s, e) => Media.Seek(Math.Max(0, Math.Min(1, e.GetPosition(seek).X / seek.ActualWidth)));
        }

        void SetHovered(bool on)
        {
            hovered = on;
            if (!expanded) UpdateState(true);
        }

        void Thicken(string bar, bool on)
        {
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            foreach (var n in new[] { "Track", "Fill" }) Animate(Find<Border>(bar + n), HeightProperty, on ? 9 : 5, 220, 0, ease, true);
        }

        void Click(string name, Action a) { Find<Button>(name).Click += (s, e) => a(); }

        void BuildTimerButtons()
        {
            var panel = Find<System.Windows.Controls.Primitives.UniformGrid>("TimerButtons");
            foreach (int m in new[] { 1, 5, 10, 25, 45 })
            {
                int minutes = m;
                var b = new Button { Content = minutes + " phút", Style = (Style)root.FindResource("ChipButton") };
                b.Click += (s, e) => StartTimer(minutes);
                panel.Children.Add(b);
            }
        }

        internal void StartTimer(double minutes)
        {
            timerEnd = DateTime.Now.AddMinutes(minutes);
            RefreshCompact();
            RefreshExpanded();
            UpdateState();
        }

        void BuildBars()
        {
            var panel = Find<StackPanel>("Bars");
            for (int i = 0; i < bars.Length; i++)
            {
                bars[i] = new ScaleTransform(1, 0.2);
                panel.Children.Add(new Rectangle
                {
                    Width = 3, Height = 18, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = bars[i]
                });
            }
        }

        /// <summary>Bars follow the real output level; random spread makes them look like a spectrum.</summary>
        void AnimateBars()
        {
            double peak = 0;
            Guard("meter", () => peak = audio.Peak());
            peakMax = Math.Max(0.05, Math.Max(peak, peakMax * 0.995));
            for (int i = 0; i < bars.Length; i++)
            {
                double shape = 1 - Math.Abs(i - 2) * 0.18;
                double target = 0.18 + 0.82 * peak / peakMax * shape * (0.45 + 0.55 * random.NextDouble());
                bars[i].ScaleY += (target - bars[i].ScaleY) * 0.45;
            }
        }

        // ---------- Periodic checks ----------

        static void Guard(string where, Action a)
        {
            try { a(); } catch (Exception ex) { Log.Write(where, ex); }
        }

        void RefreshAudioDevice() { Guard("audio device", audio.RefreshDevice); }

        void OnFastTick()
        {
            bool changed = false;
            Guard("volume", () => changed = audio.Poll());
            if (!changed) return;
            if (expanded) RefreshVolume();
            else ShowVolume(audio.Volume, audio.Muted);
        }

        void RefreshVolume()
        {
            Find<Button>("BtnMute").Content = audio.Muted ? "\uE74F" : "\uE767";
            Text("VolText").Text = audio.Volume + "%";
            Find<Border>("VolFill").Width = 286 * audio.Volume / 100.0; // 360 - 34 - 40
            Find<Border>("VolFill").Opacity = audio.Muted ? 0.4 : 1;
        }

        internal void ShowVolume(int volume, bool muted)
        {
            ShowAlert(muted ? "\uE74F" : "\uE767", "", muted ? "Tắt" : volume + "%", muted ? Colors.Gray : Colors.White, volume, 1500);
        }

        ChatWindow chat;

        public void ToggleChat() { ToggleChat(SystemParameters.PrimaryScreenWidth / 2 * DeviceScale, dock.Top ?? SystemParameters.WorkArea.Bottom * DeviceScale); }

        double DeviceScale { get { return HwndSource.FromHwnd(handle).CompositionTarget.TransformToDevice.M11; } }

        void ToggleChat(double centerX, double bottomY)
        {
            if (chat == null) chat = new ChatWindow();
            chat.Toggle(centerX, bottomY);
        }

        public void RepaintDock() { dock.Repaint(); }
        public void RefreshDock() { dock.Update(hidden); }
        public void ApplyDock() { if (Settings.TaskbarDock) dock.Start(); else dock.Stop(); }

        public void CheckTuck()
        {
            bool now = Settings.ShrinkWhenIdle;
            if (!now && Settings.AutoTuck)
            {
                var s = Forms.Screen.PrimaryScreen.Bounds;
                now = Native.IsAppWindowAt(s.Left + s.Width / 2, s.Top + 10);
            }
            if (now == tucked) return;
            tucked = now;
            UpdateState();
        }

        void OnWindowsChanged()
        {
            CheckWindows();
            dock.FitWindows();
            dock.UpdateSoon(hidden);
        }

        void CheckWindows()
        {
            CheckTuck();
            bool hide = Native.IsFullscreenAppActive();
            if (hide != hidden)
            {
                hidden = hide;
                Visibility = hide ? Visibility.Hidden : Visibility.Visible;
                if (glass != null) glass.Visible = glassOn && !hide;
            }
        }

        void OnSlowTick()
        {
            slowTicks++;
            // WindowWatcher reports changes at once; this only catches what it may have missed.
            if (slowTicks % 2 == 0) { CheckWindows(); dock.FitWindows(); }
            if (slowTicks % 6 == 0) dock.Update(hidden);
            if (slowTicks % 4 == 0)
            {
                RefreshAudioDevice();
                CheckPower();
                if (!hidden && (Menu == null || !Menu.Visible)) Native.BringToTop(handle);
            }

            if (Notes.TakeDirty() || slowTicks % 20 == 0) PollNotes();

            if (timerEnd != null && DateTime.Now >= timerEnd)
            {
                timerEnd = null;
                expanded = false;
                System.Media.SystemSounds.Exclamation.Play();
                ShowAlert("\uE916", "Hết giờ!", "", Orange, -1, 6000);
            }

            if (slowTicks % (expanded ? 2 : 6) == 0 && !hidden)
            {
                stats.Sample();
                if (expanded && page == IslandPage.Tools) Guard("system details", stats.SampleDetails);
                RefreshStats();
            }

            RefreshClock();
            RefreshCompact();
            if (expanded) RefreshExpanded();
            UpdateState();
        }

        // ---------- App notifications ----------

        async void PollNotes()
        {
            try { await Notes.PollAsync(); } catch (Exception ex) { Log.Write("notifications", ex); }
        }

        internal void OnNote(AppNote n)
        {
            if (!Settings.AppNotifications) return;
            unseen = !(expanded && page == IslandPage.Notes);
            RefreshDots();
            if (expanded || hidden || NotificationService.DoNotDisturb) return;
            bool hide = Settings.HideNoteContent;
            ShowNotify(n.App, hide ? "Thông báo mới" : n.Title, hide ? "" : n.Body, n.Icon, "\uEA8F", 5000);
            noteShown = true;
        }

        void ShowNotify(string app, string title, string body, ImageSource icon, string glyph, int ms)
        {
            Text("NotifyApp").Text = app;
            Text("NotifyTitle").Text = title;
            Text("NotifyBody").Text = body;
            Text("NotifyBody").Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;
            SetNotifyIcon(icon, glyph);
            StartAlert(IslandState.Notify, ms);
        }

        void SetNotifyIcon(ImageSource icon, string glyph)
        {
            Find<Border>("NotifyArt").Background = IconBrush(icon);
            Text("NotifyIcon").Text = icon == null ? glyph : "";
        }

        Brush IconBrush(ImageSource icon)
        {
            return icon == null ? (Brush)root.FindResource("Track") : new ImageBrush(icon) { Stretch = Stretch.UniformToFill };
        }

        void RefreshDots()
        {
            if (Notes.Items.Count == 0) unseen = false;
            Find<Ellipse>("IdleDot").Visibility = Find<Ellipse>("MicroDot").Visibility = Find<Ellipse>("NotesDot").Visibility = unseen ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void RebuildNotes()
        {
            var list = Find<StackPanel>("NotesList");
            list.Children.Clear();
            foreach (var n in Notes.Items) list.Children.Add(NoteRow(n));
            bool any = Notes.Items.Count > 0;
            Text("NotesEmpty").Text = any ? "" : Notes.Allowed ? "Không có thông báo"
                : "Chưa có quyền đọc thông báo.\nBật tại Settings → Privacy & security → Notifications.";
            Find<Button>("BtnClearNotes").Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            RefreshDots();
        }

        FrameworkElement NoteRow(AppNote n)
        {
            var dim = (Brush)root.FindResource("Dim");
            var icon = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = IconBrush(n.Icon), Margin = new Thickness(0, 0, 10, 0) };
            if (n.Icon == null) icon.Child = new TextBlock { Text = "\uEA8F", Style = (Style)root.FindResource("IconText") };

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = n.App + "  ·  " + Ago(n.Time), FontSize = 10.5, Foreground = dim, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = n.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (n.Body.Length > 0) text.Children.Add(new TextBlock { Text = n.Body, FontSize = 11.5, Foreground = dim, TextTrimming = TextTrimming.CharacterEllipsis });

            var close = new Button { Content = "\uE711", Style = (Style)root.FindResource("IconButton"), Width = 24, Height = 24, FontSize = 9, Opacity = 0, ToolTip = "Xóa" };
            close.Click += (s, e) => Notes.Remove(n);

            var row = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(icon);
            row.Children.Add(close);
            row.Children.Add(text);

            var hoverBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            var box = new Border { Child = row, Padding = new Thickness(8, 5, 6, 5), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            box.MouseEnter += (s, e) => { box.Background = hoverBrush; close.Opacity = 1; };
            box.MouseLeave += (s, e) => { box.Background = Brushes.Transparent; close.Opacity = 0; };
            box.MouseLeftButtonUp += (s, e) => Guard("open app", () => { if (Apps.Open(n.AppId)) Notes.Remove(n); });
            return box;
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            return d.TotalMinutes < 1 ? "vừa xong" : d.TotalHours < 1 ? (int)d.TotalMinutes + " phút"
                : d.TotalDays < 1 ? (int)d.TotalHours + " giờ" : t.ToString("d/M");
        }

        void AnnounceTrack()
        {
            string track = Media.HasMedia ? Media.Title : null;
            if (track != null && Media.IsPlaying && track != lastTrack)
            {
                lastTrack = track;
                if (Settings.AnnounceTrack && !expanded && !hidden && !(alerting && !trackShown))
                {
                    ShowNotify(Media.Source, Media.Title, Media.Artist, Media.Art, "\uEC4F", 3500);
                    trackShown = true;
                }
            }
            else if (alerting && trackShown) // artist and cover arrive a moment after the title
            {
                Text("NotifyBody").Text = Media.Artist;
                Text("NotifyBody").Visibility = Media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                SetNotifyIcon(Media.Art, "\uEC4F");
            }
        }

        void CheckPower()
        {
            var p = Forms.SystemInformation.PowerStatus;
            if ((p.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) != 0 || p.BatteryLifePercent > 1)
            {
                Text("HeaderBattery").Text = "";
                ((FrameworkElement)Find<Ring>("BatRing").Parent).Visibility = Text("BatLabel").Visibility = Visibility.Collapsed;
                return;
            }
            int pct = (int)Math.Round(p.BatteryLifePercent * 100);
            bool ac = p.PowerLineStatus == Forms.PowerLineStatus.Online;
            Find<Ring>("BatRing").Show(pct, true);
            Text("BatText").Text = pct.ToString();
            Text("BatLabel").Text = ac ? "Sạc" : "Pin";
            Text("HeaderBattery").Text = (ac ? "Đang sạc " : "Pin ") + pct + "%";
            if (onAc != null && ac != onAc)
                ShowAlert(ac ? "\uE945" : "\uE83F", ac ? "Đã cắm sạc" : "Đang dùng pin", pct + "%", ac ? Green : Colors.White, -1, 3000);
            else if (!ac && pct <= 20 && !lowWarned)
            {
                lowWarned = true;
                ShowAlert("\uE851", "Pin yếu", pct + "%", Red, -1, 4000);
            }
            if (ac || pct > 25) lowWarned = false;
            onAc = ac;
        }

        void CheckNetwork()
        {
            bool now = NetworkInterface.GetIsNetworkAvailable();
            if (online == now) return;
            online = now;
            ShowAlert("\uE774", now ? "Đã có mạng" : "Mất kết nối mạng", "", now ? Green : Red, -1, 3000);
        }

        // ---------- Content ----------

        static string Format(TimeSpan t)
        {
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }

        string TimerText()
        {
            var left = timerEnd.Value - DateTime.Now;
            return Format(TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(left.TotalSeconds))));
        }

        void RefreshClock()
        {
            Text("IdleClock").Text = DateTime.Now.ToString("HH:mm");
            Text("MicroClock").Text = timerEnd != null ? TimerText() : DateTime.Now.ToString("HH:mm");
            Text("MicroClock").Foreground = timerEnd != null ? new SolidColorBrush(Orange) : Brushes.White;
            string d = DateTime.Now.ToString("dddd, d 'tháng' M", Vi);
            d = char.ToUpper(d[0], Vi) + d.Substring(1);
            // "T2 28/12", "CN 3/1"
            Text("IdleDate").Text = (DateTime.Now.DayOfWeek == DayOfWeek.Sunday ? "CN" : "T" + ((int)DateTime.Now.DayOfWeek + 1)) + DateTime.Now.ToString(" d'/'M");
            var up = Native.Uptime;
            // The tools page has its own big clock, so its header tells something else.
            Text("HeaderText").Text = expanded && page == IslandPage.Tools
                ? "Máy đã bật " + (up.TotalDays >= 1 ? (int)up.TotalDays + " ngày " : "") + up.Hours + " giờ " + up.Minutes + " phút"
                : DateTime.Now.ToString("HH:mm") + "  ·  " + d;
        }

        void RefreshTools()
        {
            bool timer = timerEnd != null;
            Text("BigTime").Text = timer ? TimerText() : DateTime.Now.ToString("HH:mm");
            Text("BigTime").Foreground = timer ? new SolidColorBrush(Orange) : Brushes.White;
            Text("BigSec").Text = timer ? "" : DateTime.Now.ToString("ss");
            string d = DateTime.Now.ToString("dddd, d'/'M", Vi);
            Text("BigDate").Text = timer ? "Xong lúc " + timerEnd.Value.ToString("HH:mm") : char.ToUpper(d[0], Vi) + d.Substring(1);
            Find<FrameworkElement>("TimerButtons").Visibility = timer ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("TimerCancel").Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void RefreshStats()
        {
            // No animation here: it is on screen all day, and every frame costs CPU.
            Find<Ring>("IdleCpuRing").Show(stats.Cpu, false, false);
            Find<Ring>("IdleRamRing").Show(stats.Ram, false, false);
            SetMicroBar("MicroCpu", stats.Cpu);
            SetMicroBar("MicroRam", stats.Ram);
            Text("IdleCpu").Text = stats.Cpu + "%";
            Text("IdleRam").Text = stats.Ram + "%";
            if (!expanded) return;
            Find<Ring>("CpuRing").Show(stats.Cpu);
            Find<Ring>("RamRing").Show(stats.Ram);
            Find<Ring>("DiskRing").Show(stats.Disk);
            Text("CpuText").Text = stats.Cpu.ToString();
            Text("RamText").Text = stats.Ram.ToString();
            Text("DiskText").Text = stats.Disk.ToString();
            Text("RamDetail").Text = string.Format(Vi, "RAM {0:0.0}/{1:0} GB   ·   Ổ C trống {2:0} GB", stats.RamUsedGb, stats.RamTotalGb, stats.DiskFreeGb);
            Text("NetDetail").Text = "↓ " + SystemStats.Speed(stats.Down) + "   ↑ " + SystemStats.Speed(stats.Up);
        }

        void SetMicroBar(string name, int percent)
        {
            Find<Border>(name).Width = 46 * percent / 100.0;
            Find<Border>(name).Background = Ring.LoadBrush(percent);
        }

        void OpenTools()
        {
            Guard("system details", stats.SampleDetails);
            RefreshStats();
            RefreshClock();
        }

        void RefreshMedia()
        {
            if (wasPlaying && !Media.IsPlaying) pausedAt = DateTime.Now;
            wasPlaying = Media.IsPlaying;

            Brush art = Media.Art == null ? (Brush)root.FindResource("Track")
                : new ImageBrush(Media.Art) { Stretch = Stretch.UniformToFill };
            Find<Border>("Art").Background = art;
            Text("ArtIcon").Visibility = Media.Art == null ? Visibility.Visible : Visibility.Collapsed;
            var accent = new SolidColorBrush(Media.Accent);
            foreach (Rectangle r in Find<StackPanel>("Bars").Children) r.Fill = accent;
            Find<Border>("SeekFill").Background = accent;
            hover.Tint = Media.Accent;

            Text("MediaTitle").Text = Media.HasMedia ? Media.Title : "Chưa phát nội dung nào";
            Text("MediaArtist").Text = Media.HasMedia ? Media.Artist : "Mở Spotify, YouTube, ... để điều khiển tại đây";
            Find<Button>("BtnPlay").Content = Media.IsPlaying ? "\uE769" : "\uE768";
            foreach (var n in new[] { "BtnPlay", "BtnNext", "BtnPrev" }) Find<Button>(n).IsEnabled = Media.HasMedia;

            var on = new SolidColorBrush(Green);
            var shuffle = Find<Button>("BtnShuffle");
            shuffle.IsEnabled = Media.CanShuffle;
            shuffle.Foreground = Media.Shuffle ? on : Brushes.White;
            var repeat = Find<Button>("BtnRepeat");
            repeat.IsEnabled = Media.CanRepeat;
            repeat.Foreground = Media.Repeat != Windows.Media.MediaPlaybackAutoRepeatMode.None ? on : Brushes.White;
            repeat.Content = Media.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "\uE8ED" : "\uE8EE";
            Text("SourceText").Text = Media.Source + (Media.SourceCount > 1 ? "  ⇄" : "");
            Find<Button>("BtnSource").Visibility = Media.HasMedia && Media.Source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AnnounceTrack();

            RefreshCompact();
            RefreshExpanded();
            UpdateState();
        }

        void RefreshCompact()
        {
            bool timer = timerEnd != null, art = Media.HasMedia && Media.Art != null;
            Find<Border>("CompactArt").Background = art ? Find<Border>("Art").Background : Brushes.Transparent;
            Text("CompactIcon").Text = art ? "" : Media.HasMedia ? "\uEC4F" : "\uE916";
            Text("CompactText").Text = Media.HasMedia ? Media.Title : "Hẹn giờ";
            Text("CompactTimer").Text = timer ? TimerText() : "";
            Text("CompactTimer").Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("Bars").Visibility = timer ? Visibility.Collapsed : Visibility.Visible;
            if (!Media.IsPlaying) foreach (var b in bars) b.ScaleY = 0.2;
        }

        void RefreshExpanded()
        {
            foreach (IslandPage p in Enum.GetValues(typeof(IslandPage)))
            {
                Find<Grid>(p + "Page").Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
                Find<Button>("Tab" + p).Opacity = p == page ? 1 : 0.45;
            }
            // The tools page shows the battery as a gauge.
            Text("HeaderBattery").Visibility = page == IslandPage.Tools ? Visibility.Collapsed : Visibility.Visible;
            if (page == IslandPage.Notes)
            {
                if (expanded && unseen) { unseen = false; RefreshDots(); }
                return;
            }
            if (page == IslandPage.Tools)
            {
                RefreshTools();
                return;
            }

            Media.UpdateTimeline();
            bool hasTime = Media.Duration > TimeSpan.Zero;
            Find<Grid>("SeekRow").Visibility = hasTime ? Visibility.Visible : Visibility.Hidden;
            if (!hasTime) return;
            Text("PosText").Text = Format(Media.Position);
            Text("DurText").Text = Format(Media.Duration);
            // 264 = layer 400 - margins 2x20 - two 48px time columns
            Find<Border>("SeekFill").Width = 264 * Media.Position.TotalSeconds / Media.Duration.TotalSeconds;
        }

        // ---------- Developer aid: DynamicIsland.exe --render <folder> ----------

        internal void ShowForRender(IslandState s, IslandPage p)
        {
            expanded = s == IslandState.Expanded;
            page = p;
            RefreshExpanded();
            state = s;
            ApplyLayers(false);
        }
    }
}
