using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicIsland
{
    class AppNote
    {
        public uint Id;
        public string App, AppId, Title, Body;
        public DateTime Time;
        public BitmapSource Icon;
    }

    /// <summary>
    /// Mirrors the Windows notification centre. Everything stays in memory: nothing is written to disk or sent anywhere.
    /// NotificationChanged is only available to packaged apps, so we read the list when Windows touches its notification
    /// database (we look at its timestamp only, never its contents), plus a slow poll in case a change goes unnoticed.
    /// </summary>
    class NotificationService
    {
        const int MaxItems = 30;
        readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>();
        HashSet<uint> known;
        UserNotificationListener listener;
        bool busy;
        DateTime lastWrite;
        static readonly string Database = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");

        /// <summary>
        /// Whether Windows wrote to its notification database since the last call. FileSystemWatcher does not work here:
        /// Windows keeps the file open, and directory change events only come once it is closed.
        /// </summary>
        public bool TakeDirty()
        {
            DateTime a = File.GetLastWriteTimeUtc(Database), b = File.GetLastWriteTimeUtc(Database + "-wal");
            DateTime now = a > b ? a : b;
            bool dirty = now != lastWrite;
            lastWrite = now;
            return dirty;
        }

        /// <summary>Newest first.</summary>
        public List<AppNote> Items = new List<AppNote>();
        public bool Allowed { get; private set; }

        public event Action Changed;
        public event Action<AppNote> Arrived;

        public async Task StartAsync()
        {
            listener = UserNotificationListener.Current;
            Allowed = await listener.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed;
            if (Allowed) await PollAsync();
        }

        public async Task PollAsync()
        {
            if (!Allowed || busy) return;
            busy = true;
            try
            {
                var all = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                var ids = new HashSet<uint>();
                var fresh = new List<UserNotification>();
                foreach (var n in all)
                {
                    uint id = n.Id;
                    ids.Add(id);
                    if (known == null || !known.Contains(id)) fresh.Add(n);
                }
                bool first = known == null; // whatever is already there at start-up is not news
                int removed = Items.RemoveAll(i => !ids.Contains(i.Id));
                known = ids;

                var arrived = new List<AppNote>();
                foreach (var n in fresh.OrderByDescending(n => n.CreationTime).Take(MaxItems))
                {
                    try
                    {
                        var note = await ReadAsync(n);
                        if (note != null) arrived.Add(note);
                    }
                    catch (Exception ex) { Log.Write("read notification", ex); }
                }
                if (arrived.Count == 0 && removed == 0) return;
                Items = arrived.Concat(Items).OrderByDescending(i => i.Time).Take(MaxItems).ToList();
                if (Changed != null) Changed();
                if (!first && arrived.Count > 0 && Arrived != null) Arrived(arrived[0]);
            }
            finally { busy = false; }
        }

        async Task<AppNote> ReadAsync(UserNotification n)
        {
            var binding = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            if (binding == null) return null;
            var lines = binding.GetTextElements().Select(t => Clean(t.Text)).Where(t => t.Length > 0).ToList();
            var note = new AppNote { Id = n.Id, Time = n.CreationTime.LocalDateTime, App = "", AppId = "" };
            var app = n.AppInfo;
            if (app != null)
            {
                note.App = app.DisplayInfo.DisplayName;
                note.AppId = app.AppUserModelId;
                BitmapSource icon;
                if (!icons.TryGetValue(note.AppId, out icon))
                {
                    try { icon = await ImageLoader.LoadAsync(app.DisplayInfo.GetLogo(new Windows.Foundation.Size(48, 48)), 64); }
                    catch (Exception ex) { Log.Write("notification icon", ex); }
                    icons[note.AppId] = icon;
                }
                note.Icon = icon;
            }
            note.Title = lines.Count > 0 ? lines[0] : note.App;
            note.Body = string.Join(" · ", lines.Skip(1));
            return note;
        }

        static string Clean(string s)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > 200 ? s.Substring(0, 200) + "…" : s;
        }

        /// <summary>Also removes it from the Windows notification centre.</summary>
        public void Remove(AppNote note)
        {
            try { listener.RemoveNotification(note.Id); }
            catch (Exception ex) { Log.Write("remove notification", ex); }
            Items.Remove(note);
            if (Changed != null) Changed();
        }

        public void Clear()
        {
            foreach (var n in Items.ToList())
            {
                try { listener.RemoveNotification(n.Id); }
                catch (Exception ex) { Log.Write("remove notification", ex); }
            }
            Items.Clear();
            if (Changed != null) Changed();
        }

        // ---------- Do not disturb ----------

        [DllImport("ntdll.dll")]
        static extern int NtQueryWnfStateData(ref ulong name, IntPtr type, IntPtr scope, out uint stamp, out int data, ref int size);

        /// <summary>Windows has no public API for this; if the internal one ever fails we assume it is off.</summary>
        public static bool DoNotDisturb
        {
            get
            {
                ulong name = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED: 0 = off
                uint stamp; int data, size = 4;
                return NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out stamp, out data, ref size) == 0 && size == 4 && data != 0;
            }
        }
    }
}
