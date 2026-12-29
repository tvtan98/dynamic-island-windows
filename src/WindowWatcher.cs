using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DynamicIsland
{
    /// <summary>
    /// Windows tells us when app windows open, hide, minimise, maximise or change places, so nothing has to wait for the
    /// next poll. Bursts are merged. Create it on the UI thread.
    /// </summary>
    class WindowWatcher
    {
        delegate void WinEventProc(IntPtr hook, uint e, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);

        const uint Foreground = 0x3, MoveSizeEnd = 0xB, MinimizeStart = 0x16, MinimizeEnd = 0x17,
            Show = 0x8002, Hide = 0x8003, LocationChange = 0x800B, NameChange = 0x800C;

        readonly WinEventProc proc; // keeps the callback alive
        readonly DispatcherTimer merge = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        readonly DispatcherTimer settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        IntPtr locationHook, front;
        bool frontZoomed;

        /// <summary>Raised soon after a change, and once more when Windows' own animations are over.</summary>
        public event Action Changed;
        /// <summary>The window in front has a new title: another tab, for one.</summary>
        public event Action TitleChanged;

        public WindowWatcher()
        {
            proc = OnEvent;
            merge.Tick += (s, e) => { merge.Stop(); if (Changed != null) Changed(); };
            settle.Tick += (s, e) => { settle.Stop(); if (Changed != null) Changed(); };
            foreach (var range in new[] { new[] { Foreground, Foreground }, new[] { MoveSizeEnd, MoveSizeEnd },
                                          new[] { MinimizeStart, MinimizeEnd }, new[] { Show, Hide } })
                SetWinEventHook(range[0], range[1], IntPtr.Zero, proc, 0, 0, 0x2); // out of context, skip own process
            FollowFront();
        }

        /// <summary>Maximising has no event of its own. Location events are frequent, so only for the window in front.</summary>
        void FollowFront()
        {
            IntPtr now = GetForegroundWindow();
            if (now == front) return;
            front = now;
            frontZoomed = IsZoomed(now);
            if (locationHook != IntPtr.Zero) UnhookWinEvent(locationHook);
            uint pid, thread = GetWindowThreadProcessId(now, out pid);
            locationHook = thread == 0 ? IntPtr.Zero : SetWinEventHook(LocationChange, NameChange, IntPtr.Zero, proc, pid, thread, 0x2);
        }

        void OnEvent(IntPtr hook, uint e, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // the pointer, carets, controls
            if (e == NameChange)
            {
                if (hwnd == front && TitleChanged != null) TitleChanged();
                return;
            }
            if (e == LocationChange)
            {
                if (hwnd != front || IsZoomed(hwnd) == frontZoomed) return;
                frontZoomed = !frontZoomed;
            }
            // Tooltips, menus and the like come and go all the time; only real app windows matter.
            else if (e >= Show && ((GetWindowLong(hwnd, -16) & 0x40C00000) != 0x00C00000 // child, or without a title bar
                || (GetWindowLong(hwnd, -20) & 0x08000080) != 0)) return; // tool window, never active
            FollowFront();
            if (!merge.IsEnabled) merge.Start();
            settle.Stop();
            settle.Start();
        }
    }
}
