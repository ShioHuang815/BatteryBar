using System;
using System.Collections.Generic;
using System.Threading;

namespace BatteryBar
{
    public sealed class BatterySnapshot
    {
        public List<DeviceReading> Devices;
        public DateTime? UpdatedAt;
        public bool Scanning;
    }

    /// <summary>
    /// Owns the polling worker and combines all providers into exactly two slots:
    /// one for the keyboard and one for the mouse. A missing or unreadable device
    /// stays in its slot with an explicit "unknown" state instead of showing fake data.
    /// </summary>
    public sealed class BatteryService : IDisposable
    {
        private readonly AppConfig _config;
        private readonly LogitechProvider _logitech = new LogitechProvider();
        private readonly CherryProvider _cherry = new CherryProvider();
        private readonly object _gate = new object();
        private readonly object _refreshGate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly Dictionary<string, bool> _lowNotified = new Dictionary<string, bool>();
        private readonly List<DeviceReading> _devices = new List<DeviceReading>();
        private Thread _thread;
        private DateTime? _updatedAt;
        private bool _scanning;
        private bool _disposed;
        private bool _started;

        /// <summary>Raised on the worker thread after a refresh finishes.</summary>
        public event Action Updated;

        /// <summary>Raised once when a device drops to 20% or below while discharging.</summary>
        public event Action<string, int> LowBattery;

        public BatteryService(AppConfig config)
        {
            _config = config;
            _devices.Add(BatteryLevels.Absent("keyboard"));
            _devices.Add(BatteryLevels.Absent("mouse"));
            _lowNotified["keyboard"] = false;
            _lowNotified["mouse"] = false;
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_started || _disposed)
                {
                    return;
                }
                _started = true;
                _scanning = true;
            }
            _thread = new Thread(PollLoop);
            _thread.IsBackground = true;
            _thread.Name = "BatteryBar.Poll";
            _thread.Start();
        }

        /// <summary>Ask the worker to run another refresh now (also reschedules its next poll).</summary>
        public void RequestRefresh()
        {
            if (!_disposed)
            {
                _wake.Set();
            }
        }

        /// <summary>Run one refresh synchronously. Used by the console probe and tests.</summary>
        public BatterySnapshot RefreshOnce()
        {
            RefreshInternal();
            return GetSnapshot();
        }

        public BatterySnapshot GetSnapshot()
        {
            BatterySnapshot snapshot = new BatterySnapshot();
            lock (_gate)
            {
                snapshot.Devices = new List<DeviceReading>();
                foreach (DeviceReading device in _devices)
                {
                    snapshot.Devices.Add(device.Clone());
                }
                snapshot.UpdatedAt = _updatedAt;
                snapshot.Scanning = _scanning;
            }
            return snapshot;
        }

        private void PollLoop()
        {
            while (!_disposed)
            {
                try
                {
                    RefreshInternal();
                }
                catch (Exception ex)
                {
                    Log.Info("PollLoop error: " + ex);
                }

                if (_disposed)
                {
                    break;
                }

                int seconds = _config != null ? _config.PollInterval : 30;
                if (seconds < 5)
                {
                    seconds = 5;
                }
                int index = WaitHandle.WaitAny(new WaitHandle[] { _wake, _stop }, seconds * 1000);
                if (index == 1)
                {
                    break;
                }
            }
        }

        private void RefreshInternal()
        {
            lock (_refreshGate)
            {
                if (_disposed)
                {
                    return;
                }

                lock (_gate)
                {
                    _scanning = true;
                }

                List<DeviceReading> candidates = new List<DeviceReading>();
                bool providerError = false;

                try
                {
                    candidates.AddRange(_logitech.Poll());
                }
                catch (Exception ex)
                {
                    providerError = true;
                    Log.Info("Logitech provider error: " + ex);
                }

                try
                {
                    candidates.AddRange(_cherry.Poll());
                }
                catch (Exception ex)
                {
                    providerError = true;
                    Log.Info("Cherry provider error: " + ex);
                }

                List<DeviceReading> previous;
                lock (_gate)
                {
                    previous = new List<DeviceReading>();
                    foreach (DeviceReading device in _devices)
                    {
                        previous.Add(device.Clone());
                    }
                }

                List<DeviceReading> next = new List<DeviceReading>();
                List<KeyValuePair<string, int>> lowAlerts = new List<KeyValuePair<string, int>>();

                string[] roles = new string[] { "keyboard", "mouse" };
                foreach (string role in roles)
                {
                    DeviceReading best = ChooseBest(candidates, role);
                    DeviceReading old = FindRole(previous, role);

                    if (best == null)
                    {
                        if (providerError && old != null && old.Present)
                        {
                            DeviceReading held = old.Clone();
                            held.Stale = held.Percent.HasValue;
                            held.Note = "读取暂时失败，保留上次读数";
                            next.Add(held);
                        }
                        else
                        {
                            next.Add(BatteryLevels.Absent(role));
                        }
                        if (_lowNotified.ContainsKey(role))
                        {
                            _lowNotified[role] = false;
                        }
                        continue;
                    }

                    // If a device is between reports, keep its last known percentage
                    // visible as "稍旧" rather than replacing it with an empty gauge.
                    if (best.Present && !best.Percent.HasValue && old != null && old.Present &&
                        old.Percent.HasValue &&
                        string.Equals(old.Source ?? "", best.Source ?? "", StringComparison.OrdinalIgnoreCase))
                    {
                        best.Percent = old.Percent;
                        best.State = old.State;
                        best.Stale = true;
                        if (string.IsNullOrEmpty(best.Note))
                        {
                            best.Note = "等待下次读数";
                        }
                    }

                    next.Add(best);

                    bool isLow = best.Present && best.Percent.HasValue && best.Percent.Value <= 20 &&
                                 best.State != BatteryLevels.Charging && !best.Charging;
                    bool alreadyNotified = _lowNotified.ContainsKey(role) && _lowNotified[role];
                    if (isLow && !alreadyNotified && !best.Stale)
                    {
                        _lowNotified[role] = true;
                        lowAlerts.Add(new KeyValuePair<string, int>(role, best.Percent.Value));
                    }
                    else if (!isLow)
                    {
                        _lowNotified[role] = false;
                    }
                }

                lock (_gate)
                {
                    _devices.Clear();
                    _devices.AddRange(next);
                    _updatedAt = DateTime.Now;
                    _scanning = false;
                }

                Action updated = Updated;
                if (updated != null)
                {
                    try
                    {
                        updated();
                    }
                    catch (Exception ex)
                    {
                        Log.Info("Updated event error: " + ex.Message);
                    }
                }

                Action<string, int> low = LowBattery;
                if (low != null && lowAlerts.Count > 0)
                {
                    foreach (KeyValuePair<string, int> alert in lowAlerts)
                    {
                        try
                        {
                            low(alert.Key, alert.Value);
                        }
                        catch (Exception ex)
                        {
                            Log.Info("LowBattery event error: " + ex.Message);
                        }
                    }
                }
            }
        }

        private static DeviceReading FindRole(List<DeviceReading> devices, string role)
        {
            foreach (DeviceReading device in devices)
            {
                if (string.Equals(device.Role, role, StringComparison.OrdinalIgnoreCase))
                {
                    return device;
                }
            }
            return null;
        }

        private static DeviceReading ChooseBest(List<DeviceReading> candidates, string role)
        {
            DeviceReading best = null;
            int bestScore = -1;
            foreach (DeviceReading device in candidates)
            {
                if (device == null || !string.Equals(device.Role, role, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                int score = 0;
                if (device.Present) score += 1000;
                if (device.Percent.HasValue) score += 200;
                if (!device.Stale) score += 100;
                if (device.Charging) score += 15;
                if (string.Equals(device.Source, "Cherry HID", StringComparison.OrdinalIgnoreCase)) score += 4;
                if (string.Equals(device.Source, "Logitech HID++", StringComparison.OrdinalIgnoreCase)) score += 4;
                if (score > bestScore)
                {
                    best = device;
                    bestScore = score;
                }
            }
            return best;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }
            _stop.Set();
            _wake.Set();
            if (_thread != null && _thread.IsAlive)
            {
                try
                {
                    _thread.Join(1800);
                }
                catch
                {
                }
            }
            _wake.Close();
            _stop.Close();
        }
    }
}
