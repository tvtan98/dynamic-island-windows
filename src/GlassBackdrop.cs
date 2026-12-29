using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace DynamicIsland
{
    /// <summary>
    /// Frosted glass: the desktop behind the window, blurred by DWM on the GPU and clipped to the island's shape.
    /// It lives in its own click-through window, because composition visuals cover the content of a layered WPF window.
    /// That window owns the island's window, which makes Windows keep the glass directly below the island.
    /// </summary>
    class GlassBackdrop
    {
        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost,
                [MarshalAs(UnmanagedType.IInspectable)] out object target);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }

        [DllImport("CoreMessaging.dll")]
        static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int ex, string cls, string name, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);

        const uint WS_POPUP = 0x80000000;
        const int ExStyle = 0x8 | 0x20 | 0x80 | 0x80000 | 0x200000 | 0x08000000; // TOPMOST, TRANSPARENT, TOOLWINDOW, LAYERED, NOREDIRECTIONBITMAP, NOACTIVATE
        const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
        const int DWMWA_USE_HOSTBACKDROPBRUSH = 17; // Windows 11

        static IntPtr queue; // the compositor needs one for the lifetime of the thread

        readonly IntPtr hwnd;
        readonly DesktopWindowTarget target;
        readonly SpriteVisual visual;
        readonly CompositionRoundedRectangleGeometry shape;

        public static bool IsWindows11 { get { return Environment.OSVersion.Version.Build >= 22000; } }

        /// <summary>With Windows' "Transparency effects" switched off this kind of brush is plain black.</summary>
        public static bool SystemAllows
        {
            get
            {
                return IsWindows11 && Convert.ToInt32(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) ?? 1) != 0;
            }
        }

        public IntPtr Handle { get { return hwnd; } }

        /// <summary>The tint lies over the blur.</summary>
        public GlassBackdrop(byte a, byte r, byte g, byte b)
        {
            if (queue == IntPtr.Zero)
            {
                var o = new DispatcherQueueOptions { Size = 12, ThreadType = 2 /* current */, ApartmentType = 0 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(o, out queue));
            }
            hwnd = CreateWindowEx(ExStyle, "Static", "", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            int on = 1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref on, 4));

            var compositor = new Compositor();
            object t;
            ((ICompositorDesktopInterop)(object)compositor).CreateDesktopWindowTarget(hwnd, false, out t);
            target = (DesktopWindowTarget)t;

            shape = compositor.CreateRoundedRectangleGeometry();
            visual = compositor.CreateSpriteVisual();
            visual.RelativeSizeAdjustment = Vector2.One;
            visual.Brush = compositor.CreateHostBackdropBrush();
            visual.Clip = compositor.CreateGeometricClip(shape);
            // The dark tint is drawn here rather than in WPF, so blur and tint can never drift apart while animating.
            var tint = compositor.CreateSpriteVisual();
            tint.RelativeSizeAdjustment = Vector2.One;
            tint.Brush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
            visual.Children.InsertAtTop(tint);
            target.Root = visual;
        }

        public bool Visible { set { ShowWindow(hwnd, value ? SW_SHOWNOACTIVATE : SW_HIDE); } }

        /// <summary>Directly below another window in the z-order.</summary>
        public void PutBelow(IntPtr window)
        {
            SetWindowPos(hwnd, window, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200); // NOSIZE, NOMOVE, NOACTIVATE, NOOWNERZORDER
        }

        /// <summary>Covers the island's window. Device pixels on the screen.</summary>
        public void Place(Rect r)
        {
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Ceiling(r.Width),
                (int)Math.Ceiling(r.Height), 0x4 | 0x10 | 0x200); // NOZORDER, NOACTIVATE, NOOWNERZORDER
        }

        /// <summary>Bounds in device pixels, relative to the window.</summary>
        public void SetShape(Rect r, double radius)
        {
            shape.Offset = new Vector2((float)r.X, (float)r.Y);
            shape.Size = new Vector2((float)r.Width, (float)r.Height);
            shape.CornerRadius = new Vector2((float)radius, (float)radius);
        }
    }
}
