using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    /// <summary>Chat panel that rises out of the dock. Unlike the island it takes focus, so that one can type.</summary>
    class ChatWindow : Window
    {
        const double PanelWidth = 400, PanelHeight = 520, Corner = 22, Gap = 10;

        static readonly DependencyProperty RevealProperty = DependencyProperty.Register("Reveal", typeof(double), typeof(ChatWindow),
            new PropertyMetadata(0.0, (d, e) => ((ChatWindow)d).ApplyReveal()));

        readonly FrameworkElement root;
        readonly ClaudeClient claude = new ClaudeClient();
        GlassBackdrop glass;
        bool glassOn;
        double scale = 1;
        CancellationTokenSource running;
        bool open;

        public ChatWindow()
        {
            Title = "Trợ lý Claude";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PanelWidth;
            Height = PanelHeight;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Chat.xaml"))
                root = (FrameworkElement)XamlReader.Load(s);
            Content = root;

            Click("BtnClose", Dismiss);
            Click("BtnNew", NewChat);
            Click("BtnKey", () => ShowSetup(!SetupVisible));
            Click("BtnSaveKey", SaveKey);
            Click("BtnDeleteKey", () => { ApiKey.Delete(); ShowSetup(true); });
            Click("BtnGetKey", () => Process.Start("https://platform.claude.com/settings/keys"));
            Click("BtnApp", OpenApp);
            Click("BtnSend", SendOrStop);
            Find<PasswordBox>("KeyBox").KeyDown += (s, e) => { if (e.Key == Key.Enter) SaveKey(); };

            var input = Find<TextBox>("Input");
            input.TextChanged += (s, e) => Find<TextBlock>("Placeholder").Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            input.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) input.SelectedText = Environment.NewLine;
                else if (running == null) SendOrStop();
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) input.CaretIndex = input.SelectionStart + input.SelectionLength;
            };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); } };
            RefreshHint();
        }

        T Find<T>(string name) where T : class { return (T)root.FindName(name); }
        void Click(string name, Action a) { Find<Button>(name).Click += (s, e) => a(); }
        bool SetupVisible { get { return Find<StackPanel>("Setup").Visibility == Visibility.Visible; } }

        // ---------- Window ----------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            scale = HwndSource.FromHwnd(handle).CompositionTarget.TransformToDevice.M11;
            ApplyGlass();
        }

        /// <summary>Re-checked at every opening, because the user can switch glass off here or in Windows.</summary>
        void ApplyGlass()
        {
            bool on = Settings.Glass && GlassBackdrop.SystemAllows;
            if (on && glass == null)
            {
                try
                {
                    glass = new GlassBackdrop(0x96, 0x14, 0x14, 0x18); // darker than the island: this is for reading
                    new WindowInteropHelper(this).Owner = glass.Handle;
                }
                catch (Exception ex) { glass = null; Log.Write("chat glass", ex); }
            }
            glassOn = on && glass != null;
            // The nearly invisible fill keeps the panel clickable over the glass.
            Find<Border>("Frame").Background = new SolidColorBrush(glassOn ? Color.FromArgb(2, 0, 0, 0)
                : Color.FromArgb((byte)(Settings.Glass ? 0xD2 : 0xFF), 0x1C, 0x1C, 0x22));
        }

        /// <param name="centerX">Device pixels: the panel is centred on this and sits above bottomY.</param>
        public void Toggle(double centerX, double bottomY)
        {
            if (open) { Dismiss(); return; }
            open = true;
            new WindowInteropHelper(this).EnsureHandle();
            ApplyGlass();
            double sw = SystemParameters.PrimaryScreenWidth;
            Left = Math.Max(8, Math.Min(sw - PanelWidth - 8, centerX / scale - PanelWidth / 2));
            Top = Math.Max(8, bottomY / scale - PanelHeight - Gap);
            if (glassOn)
            {
                glass.Place(new Rect(Left * scale, Top * scale, PanelWidth * scale, PanelHeight * scale));
                ApplyReveal();
                glass.Visible = true;
            }
            Show();
            Activate();
            Find<TextBox>("Input").Focus();
            AnimateReveal(1, 300, null);
        }

        void Dismiss()
        {
            if (!open) return;
            open = false;
            AnimateReveal(0, 180, () =>
            {
                if (open) return;
                Hide();
                if (glass != null) glass.Visible = false;
            });
        }

        void AnimateReveal(double to, int ms, Action done)
        {
            if (!SystemParameters.ClientAreaAnimation) ms = 1;
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            if (done != null) a.Completed += (s, e) => done();
            BeginAnimation(RevealProperty, a);
        }

        /// <summary>Grows from the bottom edge, glass and contents together.</summary>
        void ApplyReveal()
        {
            double v = Math.Max(0, Math.Min(1, (double)GetValue(RevealProperty)));
            double h = Math.Max(2 * Corner, PanelHeight * v);
            var shape = new Rect(0, PanelHeight - h, PanelWidth, h);
            root.Opacity = v;
            root.Clip = v >= 1 ? null : new RectangleGeometry(shape, Corner, Corner);
            if (glass == null) return;
            shape.Inflate(-0.5, -0.5);
            shape.Scale(scale, scale);
            glass.SetShape(v <= 0 ? new Rect(0, 0, 0, 0) : shape, Corner * scale);
        }

        // ---------- Key ----------

        void RefreshHint()
        {
            Find<TextBlock>("EmptyHint").Text = ApiKey.Load() != null
                ? "Enter để gửi, Shift+Enter để xuống dòng."
                : "Chưa có khóa API, nên câu hỏi sẽ mở trong claude.ai. Bấm biểu tượng chìa khóa để trả lời ngay tại đây.";
        }

        void ShowSetup(bool on)
        {
            Find<StackPanel>("Setup").Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Find<ScrollViewer>("Scroll").Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("BtnDeleteKey").Visibility = ApiKey.Load() != null ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("KeyError").Text = "";
            RefreshHint();
            RefreshEmpty();
            if (on) Find<PasswordBox>("KeyBox").Focus(); else Find<TextBox>("Input").Focus();
        }

        void SaveKey()
        {
            var box = Find<PasswordBox>("KeyBox");
            string key = box.Password.Trim();
            if (!key.StartsWith("sk-ant-"))
            {
                Find<TextBlock>("KeyError").Text = "Khóa phải bắt đầu bằng sk-ant-. Hãy sao chép lại toàn bộ khóa.";
                return;
            }
            ApiKey.Save(key);
            box.Clear();
            ShowSetup(false);
        }

        void OpenApp()
        {
            if (!Apps.Open("Claude_pzs8sxrjxfjjc!Claude")) Process.Start("https://claude.ai/");
            Dismiss();
        }

        // ---------- Conversation ----------

        void RefreshEmpty()
        {
            Find<StackPanel>("Empty").Visibility = Find<StackPanel>("Messages").Children.Count == 0 && !SetupVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        void NewChat()
        {
            if (running != null) running.Cancel();
            claude.Clear();
            Find<StackPanel>("Messages").Children.Clear();
            ShowSetup(false);
        }

        internal TextBox AddMessage(string text, bool mine)
        {
            var box = new TextBox // a read-only TextBox, so that answers can be selected and copied
            {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, Foreground = Brushes.White, SelectionBrush = Find<TextBox>("Input").SelectionBrush
            };
            Find<StackPanel>("Messages").Children.Add(new Border
            {
                Child = box, CornerRadius = new CornerRadius(14), Padding = mine ? new Thickness(10, 7, 10, 8) : new Thickness(0),
                Background = mine ? new SolidColorBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = mine ? new Thickness(50, 6, 0, 6) : new Thickness(0, 6, 10, 10)
            });
            RefreshEmpty();
            Find<ScrollViewer>("Scroll").ScrollToEnd();
            return box;
        }

        async void SendOrStop()
        {
            if (running != null) { running.Cancel(); return; }
            var input = Find<TextBox>("Input");
            string text = input.Text.Trim();
            if (text.Length == 0) return;

            string key = ApiKey.Load();
            if (key == null)
            {
                Process.Start("https://claude.ai/new?q=" + Uri.EscapeDataString(text));
                input.Clear();
                Dismiss();
                return;
            }

            if (SetupVisible) ShowSetup(false);
            input.Clear();
            AddMessage(text, true);
            var answer = AddMessage("Đang nghĩ…", false);
            answer.Opacity = 0.7;
            var scroll = Find<ScrollViewer>("Scroll");
            var send = Find<Button>("BtnSend");
            var cancel = running = new CancellationTokenSource();
            send.Content = "\uE71A";
            send.ToolTip = "Dừng";
            bool started = false;
            try
            {
                await claude.AskAsync(key, text, piece =>
                {
                    if (!started) { started = true; answer.Text = ""; answer.Opacity = 1; }
                    bool atEnd = scroll.VerticalOffset >= scroll.ScrollableHeight - 24; // do not pull a reader back down
                    answer.AppendText(piece);
                    if (atEnd) scroll.ScrollToEnd();
                }, cancel.Token);
                if (!started) { answer.Text = cancel.IsCancellationRequested ? "Đã dừng." : "Claude không trả lời gì. Hãy thử lại."; }
            }
            catch (Exception ex)
            {
                if (!(ex is ClaudeException)) Log.Write("chat", ex);
                answer.Text = (started ? answer.Text + "\n\n" : "") + (ex is ClaudeException ? ex.Message : "Có lỗi ngoài dự kiến: " + ex.Message);
                answer.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0xAB));
                answer.Opacity = 1;
                if (input.Text.Length == 0) { input.Text = text; input.CaretIndex = text.Length; } // ready to try again
            }
            finally
            {
                running = null;
                send.Content = "\uE74A";
                send.ToolTip = "Gửi (Enter)";
                scroll.ScrollToEnd();
            }
        }
    }
}
