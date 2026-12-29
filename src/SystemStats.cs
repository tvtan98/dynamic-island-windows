using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;

namespace DynamicIsland
{
    class SystemStats
    {
        public int Cpu, Ram, Disk;
        public double RamUsedGb, RamTotalGb, DiskFreeGb;
        /// <summary>Bytes per second.</summary>
        public double Down, Up;

        readonly Stopwatch sinceNet = new Stopwatch(), sinceDisk = new Stopwatch(), sincePick = new Stopwatch();
        NetworkInterface net;
        long lastDown, lastUp;

        /// <summary>CPU and memory. CPU is the average since the previous call.</summary>
        public void Sample()
        {
            Cpu = Native.CpuPercent();
            ulong total, free;
            Ram = Native.Memory(out total, out free);
            RamTotalGb = total / 1073741824.0;
            RamUsedGb = (total - free) / 1073741824.0;
        }

        /// <summary>The slower readings, only needed while the panel is open.</summary>
        public void SampleDetails()
        {
            if (!sinceDisk.IsRunning || sinceDisk.Elapsed.TotalSeconds > 30)
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                Disk = (int)Math.Round(100 - 100.0 * d.TotalFreeSpace / d.TotalSize);
                DiskFreeGb = d.TotalFreeSpace / 1073741824.0;
                sinceDisk.Restart();
            }
            SampleNetwork();
        }

        void SampleNetwork()
        {
            if (!sincePick.IsRunning || sincePick.Elapsed.TotalSeconds > 20)
            {
                // Only the adapter that leads to the internet; virtual ones would count the same traffic twice.
                var pick = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.ToString() != "0.0.0.0"));
                if (pick == null || net == null || pick.Id != net.Id) sinceNet.Reset();
                net = pick;
                sincePick.Restart();
            }
            if (net == null) { Down = Up = 0; return; }

            var s = net.GetIPStatistics();
            double dt = sinceNet.Elapsed.TotalSeconds;
            bool usable = sinceNet.IsRunning && dt > 0.2 && dt < 10; // a long gap would only give a stale average
            Down = usable ? Math.Max(0, s.BytesReceived - lastDown) / dt : 0;
            Up = usable ? Math.Max(0, s.BytesSent - lastUp) / dt : 0;
            lastDown = s.BytesReceived;
            lastUp = s.BytesSent;
            sinceNet.Restart();
        }

        public static string Speed(double bytes)
        {
            return bytes >= 1048576 ? (bytes / 1048576).ToString("0.0") + " MB/s" : (bytes / 1024).ToString("0") + " KB/s";
        }
    }
}
