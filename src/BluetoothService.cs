using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace DynamicIsland
{
    /// <summary>Reports classic Bluetooth devices (headphones, speakers...) connecting and disconnecting.</summary>
    class BluetoothService
    {
        readonly Dictionary<string, string> names = new Dictionary<string, string>(); // UI thread only
        DeviceWatcher watcher;
        bool ready;

        /// <summary>(device name, connected) on the UI thread.</summary>
        public event Action<string, bool> Changed;

        public void Start(Dispatcher ui)
        {
            watcher = DeviceInformation.CreateWatcher(
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
            watcher.Added += (s, d) =>
            {
                string id = d.Id, name = d.Name;
                ui.BeginInvoke((Action)(() => { names[id] = name; Raise(name, true); }));
            };
            watcher.Removed += (s, d) =>
            {
                string id = d.Id;
                ui.BeginInvoke((Action)(() =>
                {
                    string name;
                    if (names.TryGetValue(id, out name)) { names.Remove(id); Raise(name, false); }
                }));
            };
            // The watcher only reports removals if Updated is subscribed as well.
            watcher.Updated += (s, d) => { };
            // Devices already connected at start-up are not news.
            watcher.EnumerationCompleted += (s, o) => ui.BeginInvoke((Action)(() => ready = true));
            watcher.Start();
        }

        void Raise(string name, bool connected)
        {
            if (ready && Changed != null && !string.IsNullOrEmpty(name)) Changed(name, connected);
        }
    }
}
