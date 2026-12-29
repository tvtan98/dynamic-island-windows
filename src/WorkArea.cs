using System;
using System.Runtime.InteropServices;

namespace DynamicIsland
{
    /// <summary>
    /// Lets maximised windows reach the bottom of the primary screen, behind the dock, instead of ending above the taskbar.
    /// The work area is changed without announcing it, because Explorer answers the announcement by taking it back. Nothing
    /// is saved: Windows itself returns to normal at the next sign-in at the latest.
    /// </summary>
    static class WorkArea
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int Size; public IntPtr Hwnd; public uint Callback, Edge; public RECT Rect; public IntPtr Param; }

        delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint flags);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

        const uint SPI_SETWORKAREA = 0x2F, SPI_GETWORKAREA = 0x30;

        static bool active; // false while the taskbar hides itself

        /// <param name="barTop">Top edge of a taskbar at the bottom of the primary screen, in pixels.</param>
        /// <returns>True when windows are being moved, which takes them a moment.</returns>
        public static bool Set(int barTop, bool extended)
        {
            var data = new APPBARDATA { Size = Marshal.SizeOf(typeof(APPBARDATA)) };
            if (((int)SHAppBarMessage(4 /* GETSTATE */, ref data) & 1) != 0) return active = false; // auto-hide: windows reach the bottom anyway

            active = true;
            int screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Bottom;
            int from = extended ? barTop : screen, to = extended ? screen : barTop;
            var area = new RECT();
            bool changed = SystemParametersInfo(SPI_GETWORKAREA, 0, ref area, 0) && area.Bottom == from;
            if (changed)
            {
                area.Bottom = to;
                changed = SystemParametersInfo(SPI_SETWORKAREA, 0, ref area, 0);
            }
            Fit(barTop, extended);
            return changed;
        }

        /// <summary>
        /// Windows maximised from now on follow the work area by themselves; those that already are need a push. So do the
        /// apps that are to stay above the dock (see Settings.AboveDock). Quick, and does nothing when all is in place.
        /// </summary>
        public static void Fit(int barTop, bool extended)
        {
            if (!active) return;
            var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            EnumWindows((h, l) =>
            {
                RECT r;
                if (!IsWindowVisible(h) || !IsZoomed(h) || !GetWindowRect(h, out r) || r.Left >= screen.Right || r.Right <= screen.Left) return true;
                if ((Native.GetWindowLong(h, -16) & 0x00C40000) == 0) return true; // neither title bar nor sizing border: full screen
                bool low = r.Bottom >= screen.Bottom && r.Bottom <= screen.Bottom + 20;
                if (!low && !(r.Bottom >= barTop && r.Bottom <= barTop + 20)) return true;
                bool wantLow = extended && !Settings.IsAboveDock(Native.DockKeyOf(h));
                if (low == wantLow) return true;
                int by = low ? barTop - screen.Bottom : screen.Bottom - barTop;
                SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top + by,
                    0x4 | 0x10 | 0x200 | 0x4000); // NOZORDER, NOACTIVATE, NOOWNERZORDER, ASYNCWINDOWPOS
                return true;
            }, IntPtr.Zero);
        }
    }
}
