using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DynamicIsland
{
    static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        public const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        static readonly uint OwnPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>Start, Search, Alt+Tab, previews and menus: they come and go over the app one is working in.</summary>
        static readonly string[] Passing = { "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "ForegroundStaging",
            "TopLevelWindowForOverflowXamlIsland", "Xaml_WindowedPopupClass", "TaskListThumbnailWnd", "#32768", "Shell_TrayWnd" };

        /// <summary>True when the windows already lie in this order, front to back. Others in between do not matter.</summary>
        public static bool AreStacked(System.Collections.Generic.IList<IntPtr> order)
        {
            int next = 0;
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && next < order.Count; h = GetWindow(h, 2))
                if (h == order[next]) next++;
            return next == order.Count;
        }

        /// <summary>Quick: looks only at the next few windows.</summary>
        public static bool IsJustBelow(IntPtr h, IntPtr above)
        {
            IntPtr next = above;
            for (int i = 0; i < 12 && next != IntPtr.Zero; i++)
                if ((next = GetWindow(next, 2)) == h) return true;
            return false;
        }

        public static bool IsAppWindowAt(int x, int y) { return AppWindowAt(x, y) != IntPtr.Zero; }

        /// <summary>The app window one sees at this screen point, below our own windows. Zero for the desktop.</summary>
        public static IntPtr AppWindowAt(int x, int y)
        {
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2)) // GW_HWNDNEXT: front to back
            {
                RECT r;
                if (!IsWindowVisible(h) || !GetWindowRect(h, out r)) continue;
                if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom || IsIconic(h)) continue;
                // Click-through overlays and tool windows are not something the user reads or clicks.
                if ((GetWindowLong(h, GWL_EXSTYLE) & (0x20 | WS_EX_TOOLWINDOW)) != 0) continue;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == OwnPid) continue;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) continue; // other virtual desktop, suspended app
                var sb = new StringBuilder(128);
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();
                if (Array.IndexOf(Passing, cls) >= 0) continue;
                return cls != "Progman" && cls != "WorkerW" ? h : IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);

        /// <summary>See Settings.DockKey.</summary>
        public static string DockKeyOf(IntPtr h)
        {
            var title = new StringBuilder(256);
            GetWindowText(h, title, title.Capacity);
            return Settings.DockKey(ProcessNameOf(h), title.ToString());
        }

        static readonly System.Collections.Generic.Dictionary<uint, string> names = new System.Collections.Generic.Dictionary<uint, string>();

        /// <summary>Without ".exe"; empty when it cannot be told. Remembered, as it is asked for often.</summary>
        public static string ProcessNameOf(IntPtr h)
        {
            uint pid;
            string name;
            GetWindowThreadProcessId(h, out pid);
            if (names.TryGetValue(pid, out name)) return name;
            try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) name = p.ProcessName; }
            catch (ArgumentException) { return ""; } // just ended
            catch (InvalidOperationException) { return ""; }
            if (names.Count > 60) names.Clear();
            return names[pid] = name;
        }

        public static void PutBelow(IntPtr h, IntPtr above)
        {
            SetWindowPos(h, above, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200); // NOSIZE|NOMOVE|NOACTIVATE|NOOWNERZORDER
        }

        public static void BringToTop(IntPtr h)
        {
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // NOSIZE|NOMOVE|NOACTIVATE; the glass window (owner) comes along
        }

        /// <summary>True when the foreground window covers exactly the whole primary screen (game, video, F11).</summary>
        public static bool IsFullscreenAppActive()
        {
            IntPtr h = GetForegroundWindow();
            RECT r;
            if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return false;
            if (IsZoomed(h) && (GetWindowLong(h, -16) & 0x40000 /* sizing border */) != 0) return false; // merely maximised, see WorkArea
            var s = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            if (r.Left != s.Left || r.Top != s.Top || r.Right != s.Right || r.Bottom != s.Bottom) return false;
            var sb = new StringBuilder(128);
            GetClassName(h, sb, sb.Capacity);
            switch (sb.ToString())
            {
                // Desktop, Start/Search, Alt+Tab / Task View also cover the whole screen.
                case "Progman":
                case "WorkerW":
                case "Windows.UI.Core.CoreWindow":
                case "XamlExplorerHostIslandWindow":
                case "ForegroundStaging":
                    return false;
            }
            return true;
        }

        /// <summary>Returns the percentage in use; sizes in bytes.</summary>
        public static int Memory(out ulong total, out ulong free)
        {
            var m = new MEMORYSTATUSEX();
            m.Length = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            GlobalMemoryStatusEx(ref m);
            total = m.TotalPhys;
            free = m.AvailPhys;
            return (int)m.MemoryLoad;
        }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

        static long lastIdle, lastTotal;

        /// <summary>CPU usage since the previous call.</summary>
        public static int CpuPercent()
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            long total = kernel + user; // kernel already includes idle
            long dIdle = idle - lastIdle, dTotal = total - lastTotal;
            lastIdle = idle; lastTotal = total;
            return dTotal <= 0 ? 0 : (int)Math.Max(0, Math.Min(100, 100 - 100 * dIdle / dTotal));
        }
    }
}
