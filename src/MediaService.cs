using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Control;

namespace DynamicIsland
{
    /// <summary>What Windows' own media flyout shows: Spotify, browsers, media players...</summary>
    class MediaService
    {
        readonly Dispatcher ui;
        GlobalSystemMediaTransportControlsSessionManager manager;
        GlobalSystemMediaTransportControlsSession session;
        int version;
        string chosen; // source picked by the user, until Windows moves on to another one

        public string Title = "", Artist = "";
        public BitmapSource Art;
        public Color Accent = Colors.White;
        public bool HasMedia, IsPlaying, CanSeek, CanShuffle, CanRepeat, Shuffle;
        public MediaPlaybackAutoRepeatMode Repeat;
        public string Source = "", SourceId = "";
        public int SourceCount;
        public TimeSpan Position, Duration;

        /// <summary>Raised on the UI thread.</summary>
        public event Action Changed;

        public MediaService(Dispatcher ui) { this.ui = ui; }

        public async Task StartAsync()
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (s, e) => Post(() => { chosen = null; Attach(); });
            manager.SessionsChanged += (s, e) => Post(Attach);
            Attach();
        }

        void Post(Action a) { ui.BeginInvoke(a); }

        void Attach()
        {
            if (session != null)
            {
                try
                {
                    session.MediaPropertiesChanged -= OnProperties;
                    session.PlaybackInfoChanged -= OnPlayback;
                }
                catch (Exception ex) { Log.Write("detach", ex); } // the player may already be gone
            }
            var all = manager.GetSessions();
            SourceCount = all.Count;
            session = (chosen == null ? null : all.FirstOrDefault(s => s.SourceAppUserModelId == chosen)) ?? manager.GetCurrentSession();
            SourceId = session == null ? "" : session.SourceAppUserModelId;
            Source = Apps.Name(SourceId);
            if (session != null)
            {
                session.MediaPropertiesChanged += OnProperties;
                session.PlaybackInfoChanged += OnPlayback;
            }
            LoadProperties();
            UpdatePlayback();
        }

        void OnProperties(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { Post(LoadProperties); }
        void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { Post(UpdatePlayback); }

        async void LoadProperties()
        {
            int v = ++version;
            var s = session;
            if (s == null)
            {
                HasMedia = false; IsPlaying = false; Title = Artist = ""; Art = null; Accent = Colors.White;
                Raise();
                return;
            }
            try
            {
                var p = await s.TryGetMediaPropertiesAsync();
                if (v != version || p == null) return;
                bool sameTrack = p.Title == Title && p.Artist == Artist;
                Title = p.Title ?? ""; Artist = p.Artist ?? "";
                HasMedia = Title.Length > 0;
                if (!sameTrack) { Art = null; Accent = Colors.White; }
                Raise();

                if (p.Thumbnail == null) return;
                var bmp = await ImageLoader.LoadAsync(p.Thumbnail, 160);
                if (v != version || bmp == null) return;
                Art = bmp;
                Accent = PickAccent(bmp);
                Raise();
            }
            catch (Exception ex) { Log.Write("media properties", ex); }
        }

        void UpdatePlayback()
        {
            try
            {
                IsPlaying = CanSeek = CanShuffle = CanRepeat = Shuffle = false;
                Repeat = MediaPlaybackAutoRepeatMode.None;
                var info = session == null ? null : session.GetPlaybackInfo();
                if (info != null && info.Controls != null) // both are null while a player is closing
                {
                    IsPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    CanSeek = info.Controls.IsPlaybackPositionEnabled;
                    CanShuffle = info.Controls.IsShuffleEnabled;
                    CanRepeat = info.Controls.IsRepeatEnabled;
                    Shuffle = info.IsShuffleActive ?? false;
                    Repeat = info.AutoRepeatMode ?? MediaPlaybackAutoRepeatMode.None;
                }
            }
            catch (Exception ex) { Log.Write("playback info", ex); }
            UpdateTimeline();
            Raise();
        }

        /// <summary>Players report position only now and then, so extrapolate from the last report.</summary>
        public void UpdateTimeline()
        {
            if (session == null) { Position = Duration = TimeSpan.Zero; return; }
            try
            {
                var t = session.GetTimelineProperties();
                Duration = t.EndTime - t.StartTime;
                var pos = t.Position - t.StartTime;
                if (IsPlaying && t.LastUpdatedTime.Year > 2000) pos += DateTimeOffset.Now - t.LastUpdatedTime;
                Position = pos < TimeSpan.Zero ? TimeSpan.Zero : pos > Duration ? Duration : pos;
            }
            catch (Exception ex) { Log.Write("timeline", ex); }
        }

        public void TogglePlay() { Send(s => s.TryTogglePlayPauseAsync()); }
        public void Next() { Send(s => s.TrySkipNextAsync()); }
        public void Previous() { Send(s => s.TrySkipPreviousAsync()); }

        public void ToggleShuffle() { bool on = !Shuffle; Send(s => s.TryChangeShuffleActiveAsync(on)); }

        /// <summary>Off, whole list, one track.</summary>
        public void CycleRepeat()
        {
            var next = Repeat == MediaPlaybackAutoRepeatMode.None ? MediaPlaybackAutoRepeatMode.List
                : Repeat == MediaPlaybackAutoRepeatMode.List ? MediaPlaybackAutoRepeatMode.Track
                : MediaPlaybackAutoRepeatMode.None;
            Send(s => s.TryChangeAutoRepeatModeAsync(next));
        }

        /// <summary>Moves on to the next app that is offering media.</summary>
        public void NextSource()
        {
            if (manager == null) return;
            var ids = manager.GetSessions().Select(s => s.SourceAppUserModelId).Distinct().ToList();
            if (ids.Count < 2) return;
            chosen = ids[(ids.IndexOf(SourceId) + 1) % ids.Count];
            Attach();
        }

        public void Seek(double fraction)
        {
            if (session == null || !CanSeek || Duration <= TimeSpan.Zero) return;
            Send(s => s.TryChangePlaybackPositionAsync(
                s.GetTimelineProperties().StartTime.Ticks + (long)(Duration.Ticks * fraction)));
        }

        async void Send(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> command)
        {
            if (session == null) return;
            try { await command(session); }
            catch (Exception ex) { Log.Write("media command", ex); }
        }

        void Raise() { if (Changed != null) Changed(); }

        /// <summary>Average of the cover weighted by saturation, brightened so it reads on black.</summary>
        internal static Color PickAccent(BitmapSource src)
        {
            var small = new FormatConvertedBitmap(
                new TransformedBitmap(src, new ScaleTransform(16.0 / src.PixelWidth, 16.0 / src.PixelHeight)),
                PixelFormats.Bgra32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight;
            var px = new byte[w * h * 4];
            small.CopyPixels(px, w * 4, 0);
            double r = 0, g = 0, b = 0, sum = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                int max = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2]));
                int min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                double weight = 1 + (max - min);
                b += px[i] * weight; g += px[i + 1] * weight; r += px[i + 2] * weight; sum += weight;
            }
            r /= sum; g /= sum; b /= sum;
            double top = Math.Max(r, Math.Max(g, b));
            if (top < 1) return Colors.White;
            double k = 235 / top;
            return Color.FromRgb((byte)(r * k), (byte)(g * k), (byte)(b * k));
        }
    }
}
