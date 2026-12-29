using System;
using System.Collections.Generic;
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
        /// <summary>Whether maximised windows continue behind the dock, except those of AboveDock.</summary>
        public static bool ExtendWindows { get { return Get("ExtendWindows", false); } set { Set("ExtendWindows", value); } }
        /// <summary>Apps, by process name, with something to read or click along their lower edge.</summary>
        const string AboveDockDefault = "Zalo;Telegram;Messenger;WhatsApp;WhatsApp.Root;Discord;Slack;ms-teams;Viber;Claude;ChatGPT;"
            + "WINWORD;EXCEL;POWERPNT;OUTLOOK;Code;Cursor;Antigravity;Antigravity IDE;WindowsTerminal";
        /// <summary>The same for pages in a browser, by a word in the title of the tab. Kept in the list as "web:word".</summary>
        static readonly string[] Sites = { "Zalo", "Messenger", "Telegram", "WhatsApp", "Discord", "Slack", "Microsoft Teams",
            "ChatGPT", "Claude", "Gemini", "Google Sheets", "Google Trang tính" };
        static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "coccoc", "browser" };
        static HashSet<string> aboveDock;

        static HashSet<string> AboveDock
        {
            get
            {
                if (aboveDock != null) return aboveDock;
                string saved = Registry.GetValue(Key, "AboveDock", null) as string;
                return aboveDock = new HashSet<string>((saved ?? AboveDockDefault + ";web:" + string.Join(";web:", Sites))
                    .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>What a window goes by in the list: its app, or in a browser the site when it is a known one.</summary>
        public static string DockKey(string process, string title)
        {
            if (Array.IndexOf(Browsers, process.ToLowerInvariant()) >= 0)
                foreach (string site in Sites)
                    if (title.IndexOf(site, StringComparison.Ordinal) >= 0) return "web:" + site;
            return process;
        }

        public static bool IsAboveDock(string key) { return AboveDock.Contains(key); }

        public static void SetAboveDock(string key, bool above)
        {
            if (above) AboveDock.Add(key); else AboveDock.Remove(key);
            Registry.SetValue(Key, "AboveDock", string.Join(";", AboveDock));
        }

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
