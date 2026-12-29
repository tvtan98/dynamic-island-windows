using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.ApplicationModel;
using Windows.Storage.Streams;

namespace DynamicIsland
{
    static class ImageLoader
    {
        /// <summary>Returns null for an empty stream.</summary>
        public static async Task<BitmapSource> LoadAsync(IRandomAccessStreamReference source, int pixelHeight)
        {
            if (source == null) return null;
            byte[] data;
            using (var ras = await source.OpenReadAsync())
            using (var reader = new DataReader(ras.GetInputStreamAt(0)))
            {
                data = new byte[await reader.LoadAsync((uint)ras.Size)];
                reader.ReadBytes(data);
            }
            if (data.Length == 0) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelHeight = pixelHeight;
            bmp.StreamSource = new MemoryStream(data);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
    }

    static class Apps
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr pidl, uint inAttr, out uint outAttr);

        /// <summary>Opens an installed app by its AppUserModelID. Returns false if Windows does not list it.</summary>
        public static bool Open(string appId)
        {
            if (string.IsNullOrEmpty(appId) || appId.IndexOf('"') >= 0) return false;
            string path = @"shell:AppsFolder\" + appId;
            IntPtr pidl; uint attr;
            if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attr) != 0) return false;
            Marshal.FreeCoTaskMem(pidl);
            Process.Start("explorer.exe", "\"" + path + "\"");
            return true;
        }

        public static string Name(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return "";
            if (appId.StartsWith("308046B0AF4A39CB")) return "Firefox";
            try
            {
                var info = AppInfo.GetFromAppUserModelId(appId);
                if (info != null && !string.IsNullOrEmpty(info.DisplayInfo.DisplayName)) return info.DisplayInfo.DisplayName;
            }
            catch (Exception) { } // not a registered app: fall back to the raw id
            string s = appId.Split('!')[0];
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
        }
    }
}
