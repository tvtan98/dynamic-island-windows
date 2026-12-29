using System;
using System.Runtime.InteropServices;

namespace DynamicIsland
{
    /// <summary>Master volume and peak level of the default output device (Core Audio).</summary>
    class AudioService
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr cb);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr cb);
            [PreserveSig] int GetChannelCount(out uint n);
            [PreserveSig] int SetMasterVolumeLevel(float db, IntPtr ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float v, IntPtr ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float v);
            [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, IntPtr ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float v, IntPtr ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float v);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, IntPtr ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        IMMDeviceEnumerator enumerator;
        IAudioEndpointVolume volume;
        IAudioMeterInformation meter;
        string deviceId;

        public int Volume { get; private set; }
        public bool Muted { get; private set; }

        /// <summary>Follows the default device. Call every few seconds; cheap when nothing changed.</summary>
        public void RefreshDevice()
        {
            if (enumerator == null) enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice dev;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null)
            {
                volume = null; meter = null; deviceId = null;
                return;
            }
            string id;
            dev.GetId(out id);
            if (id != deviceId || volume == null)
            {
                object o;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                volume = dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0 ? (IAudioEndpointVolume)o : null;
                iid = typeof(IAudioMeterInformation).GUID;
                meter = dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0 ? (IAudioMeterInformation)o : null;
                deviceId = id;
                Poll(); // take the new device's level as baseline, so switching is not a "volume change"
            }
            Marshal.ReleaseComObject(dev);
        }

        /// <summary>Returns true if the volume or mute state changed since the last call.</summary>
        public bool Poll()
        {
            float v; bool m;
            if (volume == null || volume.GetMasterVolumeLevelScalar(out v) != 0 || volume.GetMute(out m) != 0) return false;
            int pct = (int)Math.Round(v * 100);
            bool changed = pct != Volume || m != Muted;
            Volume = pct; Muted = m;
            return changed;
        }

        public void Nudge(int delta)
        {
            if (volume == null) return;
            Poll();
            volume.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, Volume + delta)) / 100f, IntPtr.Zero);
            if (delta > 0 && Muted) volume.SetMute(false, IntPtr.Zero);
        }

        public void SetVolume(double fraction)
        {
            if (volume == null) return;
            volume.SetMasterVolumeLevelScalar((float)Math.Max(0, Math.Min(1, fraction)), IntPtr.Zero);
            if (Muted) volume.SetMute(false, IntPtr.Zero);
        }

        public void ToggleMute()
        {
            if (volume != null) volume.SetMute(!Muted, IntPtr.Zero);
        }

        public float Peak()
        {
            float p;
            return meter != null && meter.GetPeakValue(out p) == 0 ? p : 0;
        }
    }
}
