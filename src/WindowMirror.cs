using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace DynamicIsland
{
    /// <summary>
    /// Continues the windows that end at the taskbar down behind the dock, as if they reached the bottom of the screen:
    /// their lowest row of pixels, live, stretched by DWM on the GPU. Without it one would see a bare strip of wallpaper there.
    /// </summary>
    class WindowMirror
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct ThumbnailProperties
        {
            public int Flags;
            public RECT Destination, Source;
            public byte Opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool Visible;
            [MarshalAs(UnmanagedType.Bool)] public bool ClientAreaOnly;
        }

        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr target, IntPtr source, out IntPtr id);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr id);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr id, ref ThumbnailProperties p);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out RECT r, int size);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(int ex, string cls, string name, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);

        readonly IntPtr hwnd;
        readonly Dictionary<IntPtr, IntPtr> thumbnails = new Dictionary<IntPtr, IntPtr>(); // window -> thumbnail

        public IntPtr Handle { get { return hwnd; } }

        public WindowMirror()
        {
            // TOPMOST, TRANSPARENT, TOOLWINDOW, LAYERED, NOACTIVATE; WS_POPUP
            hwnd = CreateWindowEx(0x8 | 0x20 | 0x80 | 0x80000 | 0x08000000, "Static", "", 0x80000000, 0, 0, 1, 1,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            SetLayeredWindowAttributes(hwnd, 0, 255, 2);
        }

        public double Opacity { set { SetLayeredWindowAttributes(hwnd, 0, (byte)(255 * value), 2); } }
        public bool Visible { set { ShowWindow(hwnd, value ? 4 : 0); } }

        /// <summary>Device pixels. False when a window cannot be mirrored.</summary>
        public bool Set(Int32Rect strip, IEnumerable<IntPtr> windows)
        {
            SetWindowPos(hwnd, IntPtr.Zero, strip.X, strip.Y, strip.Width, strip.Height, 0x4 | 0x10 | 0x200); // NOZORDER, NOACTIVATE, NOOWNERZORDER
            var wanted = windows.Distinct().ToList();
            foreach (IntPtr gone in thumbnails.Keys.Except(wanted).ToList())
            {
                DwmUnregisterThumbnail(thumbnails[gone]);
                thumbnails.Remove(gone);
            }
            foreach (IntPtr w in wanted)
            {
                IntPtr id;
                if (!thumbnails.TryGetValue(w, out id))
                {
                    if (DwmRegisterThumbnail(hwnd, w, out id) != 0) return false;
                    thumbnails[w] = id;
                }
                RECT full, frame;
                if (!GetWindowRect(w, out full)) return false;
                if (DwmGetWindowAttribute(w, 9 /* EXTENDED_FRAME_BOUNDS: without the invisible borders */, out frame, 16) != 0) frame = full;
                int left = Math.Max(frame.Left, strip.X), right = Math.Min(frame.Right, strip.X + strip.Width);
                int bottom = Math.Min(frame.Bottom, strip.Y) - full.Top;
                var p = new ThumbnailProperties
                {
                    Flags = 0x1 | 0x2 | 0x4 | 0x8, // destination, source, opacity, visible
                    Destination = new RECT { Left = left - strip.X, Top = 0, Right = right - strip.X, Bottom = strip.Height },
                    Source = new RECT { Left = left - full.Left, Top = bottom - 1, Right = right - full.Left, Bottom = bottom },
                    Opacity = 255,
                    Visible = true
                };
                if (DwmUpdateThumbnailProperties(id, ref p) != 0) return false;
            }
            return wanted.Count > 0;
        }
    }
}
