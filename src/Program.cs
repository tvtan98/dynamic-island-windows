using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Dynamic Island")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace DynamicIsland
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--render") { Render(args[1]); return; }

            if (args.Length == 1 && args[0] == "--restore-taskbar") { TaskbarDock.Restore(); return; }

            bool first;
            using (new Mutex(true, "DynamicIsland.SingleInstance", out first))
            {
                if (!first) return;
                // These windows are small. Drawing them without the GPU is as smooth and saves the graphics driver's 40 MB.
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { Log.Write("unhandled", e.Exception); e.Handled = true; };
                var window = new IslandWindow();
                using (var tray = CreateTray(app, window))
                {
                    window.Show();
                    window.Start();
                    try { app.Run(); }
                    finally { if (Settings.TaskbarDock) TaskbarDock.Restore(); }
                    tray.Visible = false;
                }
                // Everything is put back by now. UI Automation would keep the process around for another 12 seconds.
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }
        }

        static Forms.NotifyIcon CreateTray(Application app, IslandWindow window)
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Trợ lý Claude", null, (s, e) => window.ToggleChat());
            menu.Items.Add(new Forms.ToolStripSeparator());
            AddToggle(menu, "Khởi động cùng Windows", () => Settings.RunAtLogin, v => Settings.RunAtLogin = v);
            AddToggle(menu, "Báo tin mới của ứng dụng", () => Settings.AppNotifications, v => Settings.AppNotifications = v);
            AddToggle(menu, "Ẩn nội dung khi báo tin", () => Settings.HideNoteContent, v => Settings.HideNoteContent = v);
            AddToggle(menu, "Báo khi đổi bài hát", () => Settings.AnnounceTrack, v => Settings.AnnounceTrack = v);
            menu.Items.Add(new Forms.ToolStripSeparator());
            AddToggle(menu, "Mở rộng khi rê chuột", () => Settings.ExpandOnHover, v => Settings.ExpandOnHover = v);
            AddToggle(menu, "Hiện ngày và thông số máy cạnh giờ", () => Settings.IdleStats, v => { Settings.IdleStats = v; window.Refresh(); });
            AddToggle(menu, "Luôn thu nhỏ", () => Settings.ShrinkWhenIdle, v => { Settings.ShrinkWhenIdle = v; window.CheckTuck(); });
            AddToggle(menu, "Tự thu nhỏ khi có cửa sổ bên dưới", () => Settings.AutoTuck, v => { Settings.AutoTuck = v; window.CheckTuck(); });
            AddToggle(menu, "Taskbar kiểu dock (bo góc, kính mờ)", () => Settings.TaskbarDock, v => { Settings.TaskbarDock = v; window.ApplyDock(); });
            AddToggle(menu, "Cửa sổ phóng to kéo dài ra sau taskbar", () => Settings.ExtendWindows, v => { Settings.ExtendWindows = v; window.RefreshDock(); });
            // For the app one is looking at while opening the menu.
            var above = new Forms.ToolStripMenuItem();
            string front = "";
            above.Click += (s, e) => { Settings.SetAboveDock(front, !Settings.IsAboveDock(front)); window.RefreshDock(); };
            menu.Items.Add(above);
            menu.Opening += (s, e) =>
            {
                var screen = Forms.Screen.PrimaryScreen.Bounds;
                IntPtr h = Native.AppWindowAt(screen.Width / 2, screen.Height / 2);
                front = h == IntPtr.Zero ? "" : Native.DockKeyOf(h);
                above.Visible = front != "" && Settings.TaskbarDock && Settings.ExtendWindows;
                above.Text = "Không để dock che ứng dụng này (" + front.Replace("web:", "") + ")";
                above.Checked = Settings.IsAboveDock(front);
            };
            AddToggle(menu, "Luôn hiện thời tiết và khay hệ thống", () => Settings.DockSides, v => { Settings.DockSides = v; window.RefreshDock(); });
            AddToggle(menu, "Nền trong suốt cho đảo và khung chat", () => Settings.Glass, v => { Settings.Glass = v; window.ApplyGlass(); });
            var clear = new Forms.ToolStripMenuItem("Độ trong của taskbar");
            foreach (var level in new[] { Tuple.Create("Ít (biểu tượng rõ nhất)", 228), Tuple.Create("Vừa", 205), Tuple.Create("Nhiều (biểu tượng nhạt đi)", 165) })
            {
                int opacity = level.Item2;
                clear.DropDownItems.Add(level.Item1, null, (s, e) => { Settings.DockOpacity = opacity; window.RepaintDock(); }).Tag = opacity;
            }
            clear.DropDownOpening += (s, e) =>
            {
                foreach (Forms.ToolStripMenuItem item in clear.DropDownItems) item.Checked = (int)item.Tag == Settings.DockOpacity;
            };
            menu.Items.Add(clear);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Thoát", null, (s, e) => app.Shutdown());
            window.Menu = menu;
            return new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Dynamic Island", ContextMenuStrip = menu, Visible = true };
        }

        static void AddToggle(Forms.ContextMenuStrip menu, string text, Func<bool> get, Action<bool> set)
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = get() };
            item.Click += (s, e) => { set(!get()); item.Checked = get(); };
            menu.Items.Add(item);
        }

        static System.Drawing.Icon MakeIcon()
        {
            using (var bmp = new System.Drawing.Bitmap(32, 32))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var edge = new System.Drawing.Pen(System.Drawing.Color.White, 14))
                using (var pill = new System.Drawing.Pen(System.Drawing.Color.Black, 10))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    foreach (var p in new[] { edge, pill })
                    {
                        p.StartCap = p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawLine(p, 8, 16, 24, 16);
                    }
                }
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        /// <summary>Writes a PNG of every state using sample data, to check the layout without touching the desktop.</summary>
        static void Render(string dir)
        {
            Directory.CreateDirectory(dir);
            var w = new IslandWindow { Left = -5000, WindowStartupLocation = WindowStartupLocation.Manual };
            w.Show();
            w.Left = -5000;
            Save(w, dir, "1-idle", IslandState.Idle, false);
            w.ShowVolume(64, false);
            Save(w, dir, "2-volume", IslandState.Alert, false);
            w.ShowAlert("\uE702", "Tai nghe Bluetooth", "Đã kết nối", Color.FromRgb(0x0A, 0x84, 0xFF), -1, 3000);
            Save(w, dir, "3-bluetooth", IslandState.Alert, false);
            Save(w, dir, "4-tools", IslandState.Expanded, true);
            Save(w, dir, "5-no-media", IslandState.Expanded, false);
            w.StartTimer(5);
            Save(w, dir, "6-timer-compact", IslandState.Compact, false);
            Save(w, dir, "7-timer-tools", IslandState.Expanded, true);
            w.Close();
        }

        static void Save(IslandWindow w, string dir, string name, IslandState state, bool tools)
        {
            w.ShowForRender(state, tools ? IslandPage.Tools : IslandPage.Media);
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, (Action)(() => { }));
            const double scale = 2;
            var rtb = new RenderTargetBitmap((int)(w.Width * scale), (int)(w.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, w.Width, w.Height));
            rtb.Render(bg);
            rtb.Render((Visual)w.Content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            using (var f = File.Create(Path.Combine(dir, name + ".png"))) png.Save(f);
        }
    }
}
