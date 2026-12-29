using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace DynamicIsland
{
    static class Settings
    {
        const string Key = @"HKEY_CURRENT_USER\Software\DynamicIsland";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool ExpandOnHover { get { return Get("ExpandOnHover", true); } set { Set("ExpandOnHover", value); } }
        /// <summary>Off by default: it changes the look of Windows itself.</summary>
        public static bool TaskbarDock { get { return Get("TaskbarDock", false); } set { Set("TaskbarDock", value); } }
        /// <summary>Whether the widgets and tray docks stay visible; otherwise they appear under the pointer.</summary>
        public static bool DockSides { get { return Get("DockSides", false); } set { Set("DockSides", value); } }
        /// <summary>Whether maximised windows continue behind the dock.</summary>
        public static bool ExtendWindows { get { return Get("ExtendWindows", true); } set { Set("ExtendWindows", value); } }
        /// <summary>Of the taskbar, 0 to 255. Windows can only fade it as a whole, icons included.</summary>
        public static int DockOpacity
        {
            get { return Math.Max(60, Math.Min(255, Convert.ToInt32(Registry.GetValue(Key, "DockOpacity", 205) ?? 205))); }
            set { Registry.SetValue(Key, "DockOpacity", value); }
        }
        public static bool AutoTuck { get { return Get("AutoTuck", true); } set { Set("AutoTuck", value); } }
        public static bool ShrinkWhenIdle { get { return Get("ShrinkWhenIdle", false); } set { Set("ShrinkWhenIdle", value); } }

        public static bool AppNotifications { get { return Get("AppNotifications", true); } set { Set("AppNotifications", value); } }
        public static bool HideNoteContent { get { return Get("HideNoteContent", false); } set { Set("HideNoteContent", value); } }
        public static bool AnnounceTrack { get { return Get("AnnounceTrack", true); } set { Set("AnnounceTrack", value); } }
        public static bool IdleStats { get { return Get("IdleStats", true); } set { Set("IdleStats", value); } }
        public static bool Glass { get { return Get("Glass", true); } set { Set("Glass", value); } }

        public static bool RunAtLogin
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("DynamicIsland") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("DynamicIsland", "\"" + Assembly.GetExecutingAssembly().Location + "\"");
                    else k.DeleteValue("DynamicIsland", false);
            }
        }

        static bool Get(string name, bool def) { return Convert.ToInt32(Registry.GetValue(Key, name, def ? 1 : 0) ?? (def ? 1 : 0)) != 0; }
        static void Set(string name, bool v) { Registry.SetValue(Key, name, v ? 1 : 0); }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"DynamicIsland\log.txt");

        public static void Write(string where, Exception ex)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > 256 * 1024) f.Delete();
                    File.AppendAllText(FilePath, DateTime.Now.ToString("s") + " [" + where + "] " + ex + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
