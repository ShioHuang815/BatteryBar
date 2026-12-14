using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BatteryBar
{
    /// <summary>A single reading rendered by the sidebar.</summary>
    public sealed class DeviceReading
    {
        public string Role;
        public bool Present;
        public string Brand;
        public string Name;
        public int? Percent;
        public string State;
        public string Source;
        public string Note;
        public bool Stale;
        public bool Charging;

        public DeviceReading Clone()
        {
            DeviceReading copy = new DeviceReading();
            copy.Role = Role;
            copy.Present = Present;
            copy.Brand = Brand;
            copy.Name = Name;
            copy.Percent = Percent;
            copy.State = State;
            copy.Source = Source;
            copy.Note = Note;
            copy.Stale = Stale;
            copy.Charging = Charging;
            return copy;
        }
    }

    public static class BatteryLevels
    {
        public const string High = "high";
        public const string Medium = "medium";
        public const string Low = "low";
        public const string Critical = "critical";
        public const string Charging = "charging";
        public const string Full = "full";
        public const string Unknown = "unknown";

        // The exact thresholds shown in the shape legend in the UI.
        public static string Classify(int percent, bool charging, bool full)
        {
            if (charging)
            {
                return Charging;
            }
            if (full)
            {
                return Full;
            }
            if (percent <= 10)
            {
                return Critical;
            }
            if (percent <= 25)
            {
                return Low;
            }
            if (percent <= 60)
            {
                return Medium;
            }
            return High;
        }

        public static string Label(string state)
        {
            switch (state)
            {
                case High: return "电量充足";
                case Medium: return "电量尚可";
                case Low: return "电量偏低";
                case Critical: return "即将耗尽";
                case Charging: return "正在充电";
                case Full: return "电量已满";
                default: return "未读取";
            }
        }

        public static DeviceReading Absent(string role)
        {
            DeviceReading device = new DeviceReading();
            device.Role = role;
            device.Present = false;
            device.Brand = "";
            device.Name = "";
            device.Percent = null;
            device.State = Unknown;
            device.Source = "";
            device.Note = "";
            device.Stale = false;
            device.Charging = false;
            return device;
        }
    }

    /// <summary>
    /// Reads battery information from Logitech HID++ 2.0 receivers (LIGHTSPEED,
    /// Unifying, Bolt) and from directly connected HID++ devices. Only the
    /// vendor-defined HID++ collection is opened; normal input reports are never read
    /// for content and no setting is written to the device.
    /// </summary>
    public sealed class LogitechProvider
    {
        private const ushort FeatureDeviceName = 0x0005;
        private const ushort FeatureBatteryUnified = 0x1004;
        private const ushort FeatureBatteryLevel = 0x1000;
        private const ushort FeatureBatteryVoltage = 0x1001;

        private sealed class LogitechDevice
        {
            public string InterfacePath;
            public byte DeviceIndex;
            public string Name;
            public string Role;
            public ushort BatteryFeature;
            public byte BatteryFeatureIndex;
            public int? LastPercent;
            public string LastState;
            public bool LastCharging;
            public int Failures;
            public int ScanMisses;
        }

        private readonly List<LogitechDevice> _devices = new List<LogitechDevice>();
        private DateTime _lastScanUtc = DateTime.MinValue;
        private bool _needsRescan = true;

        // A voltage curve used by older HID++ devices that expose feature 0x1001.
        private static readonly int[] VoltageCurve = new int[]
        {
            4186, 4156, 4143, 4133, 4122, 4113, 4103, 4094, 4086, 4075,
            4067, 4059, 4051, 4043, 4035, 4027, 4019, 4011, 4003, 3997,
            3989, 3983, 3976, 3969, 3961, 3955, 3949, 3942, 3935, 3929,
            3922, 3916, 3909, 3902, 3896, 3890, 3883, 3877, 3870, 3865,
            3859, 3853, 3848, 3842, 3837, 3833, 3828, 3824, 3819, 3815,
            3811, 3808, 3804, 3800, 3797, 3793, 3790, 3787, 3784, 3781,
            3778, 3775, 3772, 3770, 3767, 3764, 3762, 3759, 3757, 3754,
            3751, 3748, 3744, 3741, 3737, 3734, 3730, 3726, 3724, 3720,
            3717, 3714, 3710, 3706, 3702, 3697, 3693, 3688, 3683, 3677,
            3671, 3666, 3662, 3658, 3654, 3646, 3633, 3612, 3579, 3537
        };

        public List<DeviceReading> Poll()
        {
            List<DeviceReading> results = new List<DeviceReading>();
            DateTime now = DateTime.UtcNow;

            double secondsSinceScan = (now - _lastScanUtc).TotalSeconds;
            bool rescanDue = _devices.Count == 0 || secondsSinceScan > 55 ||
                             (_needsRescan && secondsSinceScan > 45);
            if (rescanDue)
            {
                Discover();
            }

            if (_devices.Count == 0)
            {
                return results;
            }

            IEnumerable<IGrouping<string, LogitechDevice>> groups = _devices.GroupBy(d => d.InterfacePath);
            foreach (IGrouping<string, LogitechDevice> group in groups)
            {
                using (HidNative.HidChannel channel = HidNative.HidChannel.Open(group.Key))
                {
                    if (channel == null)
                    {
                        foreach (LogitechDevice d in group)
                        {
                            results.Add(FailedReading(d, "接收器暂时不可用，稍后重试"));
                            _needsRescan = true;
                        }
                        continue;
                    }

                    // Discard connection notifications left in the queue.
                    channel.Drain(20, 10);
                    foreach (LogitechDevice d in group)
                    {
                        results.Add(ReadDevice(channel, d));
                    }
                }
            }

            return results;
        }

        private void Discover()
        {
            List<LogitechDevice> previous = new List<LogitechDevice>(_devices);
            List<LogitechDevice> found = new List<LogitechDevice>();
            List<HidInterface> interfaces = HidNative.EnumerateInterfaces();
            HashSet<string> presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HidInterface candidate in interfaces)
            {
                presentPaths.Add(candidate.Path);
            }

            foreach (HidInterface info in interfaces)
            {
                if (info.VendorId != 0x046D || info.UsagePage != 0xFF00 || info.Usage != 0x0002)
                {
                    continue;
                }
                if (info.InputReportLength < 20 || info.OutputReportLength < 20)
                {
                    continue;
                }

                using (HidNative.HidChannel channel = HidNative.HidChannel.Open(info.Path))
                {
                    if (channel == null)
                    {
                        continue;
                    }

                    channel.Drain(20, 12);
                    HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    byte[] indices = new byte[] { 1, 2, 3, 4, 5, 6, 0xFF };

                    foreach (byte deviceIndex in indices)
                    {
                        byte type = 0;
                        byte throwaway = 0;
                        int nameFeature = RootGetFeature(channel, deviceIndex, FeatureDeviceName, 230, out type, out throwaway);
                        if (nameFeature <= 0)
                        {
                            continue;
                        }

                        string name = ReadName(channel, deviceIndex, (byte)nameFeature, 240);
                        if (string.IsNullOrEmpty(name))
                        {
                            name = "Logitech 设备";
                        }
                        name = StripBrand(name);

                        byte deviceType = 0xFF;
                        byte[] typeResponse;
                        if (Exchange(channel, deviceIndex, (byte)nameFeature, 0x21, null, 230, out typeResponse) && typeResponse[2] != 0xFF)
                        {
                            deviceType = typeResponse[4];
                        }

                        string role = RoleForType(deviceType, name);
                        if (role == null)
                        {
                            continue;
                        }

                        // 0xFF is the "current device" alias on some receivers and can
                        // return the same physical device as one of the numbered slots.
                        string seenKey = role + "|" + name;
                        if (seen.Contains(seenKey))
                        {
                            continue;
                        }
                        seen.Add(seenKey);

                        ushort batteryFeature = 0;
                        int batteryIndex = 0;
                        ushort[] candidates = new ushort[] { FeatureBatteryUnified, FeatureBatteryLevel, FeatureBatteryVoltage };
                        foreach (ushort featureId in candidates)
                        {
                            byte featureType = 0;
                            byte featureVersion = 0;
                            int index = RootGetFeature(channel, deviceIndex, featureId, 230, out featureType, out featureVersion);
                            if (index > 0)
                            {
                                batteryFeature = featureId;
                                batteryIndex = index;
                                break;
                            }
                        }

                        LogitechDevice device = new LogitechDevice();
                        device.InterfacePath = info.Path;
                        device.DeviceIndex = deviceIndex;
                        device.Name = name;
                        device.Role = role;
                        device.BatteryFeature = batteryFeature;
                        device.BatteryFeatureIndex = (byte)Math.Max(0, batteryIndex);
                        device.LastPercent = null;
                        device.LastState = BatteryLevels.Unknown;
                        device.LastCharging = false;
                        device.Failures = 0;
                        device.ScanMisses = 0;

                        foreach (LogitechDevice old in previous)
                        {
                            if (string.Equals(old.Role, role, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(old.Name, name, StringComparison.OrdinalIgnoreCase) &&
                                old.LastPercent.HasValue)
                            {
                                device.LastPercent = old.LastPercent;
                                device.LastState = old.LastState;
                                device.LastCharging = old.LastCharging;
                                break;
                            }
                        }

                        found.Add(device);
                    }
                }
            }

            // A wireless mouse can briefly miss a poll (sleep or a busy radio).
            // Keep previously known devices through a few scans instead of
            // flashing "not detected"; only drop them after repeated misses.
            List<LogitechDevice> merged = new List<LogitechDevice>(found);
            foreach (LogitechDevice old in previous)
            {
                bool stillFound = false;
                foreach (LogitechDevice fresh in found)
                {
                    if (string.Equals(fresh.Role, old.Role, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(fresh.Name, old.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        stillFound = true;
                        break;
                    }
                }
                if (!stillFound)
                {
                    old.ScanMisses++;
                    bool interfaceStillPresent = presentPaths.Contains(old.InterfacePath);
                    if (interfaceStillPresent)
                    {
                        merged.Add(old);
                        Log.Info("Logitech: scan missed '" + old.Name + "' (miss " + old.ScanMisses + "); keeping last reading");
                    }
                }
            }

            _devices.Clear();
            _devices.AddRange(merged);
            _lastScanUtc = DateTime.UtcNow;
            _needsRescan = false;

            if (found.Count == 0)
            {
                if (previous.Count == 0)
                {
                    Log.Info("Logitech: no HID++ keyboard/mouse found");
                }
            }
            else
            {
                foreach (LogitechDevice d in merged)
                {
                    if (d.ScanMisses == 0)
                    {
                        Log.Info("Logitech: " + d.Role + " '" + d.Name + "' on device index " + d.DeviceIndex +
                                 ", battery feature 0x" + d.BatteryFeature.ToString("X4"));
                    }
                }
            }
        }

        private DeviceReading ReadDevice(HidNative.HidChannel channel, LogitechDevice d)
        {
            if (d.BatteryFeature == 0)
            {
                d.Failures = 0;
                return new DeviceReading
                {
                    Role = d.Role,
                    Present = true,
                    Brand = "Logitech",
                    Name = d.Name,
                    Percent = null,
                    State = BatteryLevels.Unknown,
                    Source = "Logitech HID++",
                    Note = "该设备未提供标准电量读数",
                    Stale = false,
                    Charging = false
                };
            }

            int percent;
            string state;
            bool charging;
            string note;
            string error;
            bool ok = ReadBattery(channel, d, out percent, out state, out charging, out note, out error);

            if (!ok)
            {
                if (d.Failures < 2)
                {
                    Log.Info("Logitech: read failed for '" + d.Name + "': " + (error ?? "timeout"));
                }
                return FailedReading(d, string.IsNullOrEmpty(error) ? "设备未响应，稍后重试" : error);
            }

            d.Failures = 0;
            d.LastPercent = percent;
            d.LastState = state;
            d.LastCharging = charging;

            return new DeviceReading
            {
                Role = d.Role,
                Present = true,
                Brand = "Logitech",
                Name = d.Name,
                Percent = percent,
                State = state,
                Source = "Logitech HID++",
                Note = note ?? "",
                Stale = false,
                Charging = charging
            };
        }

        private DeviceReading FailedReading(LogitechDevice d, string note)
        {
            d.Failures++;
            if (d.Failures >= 2)
            {
                _needsRescan = true;
            }
            string state = d.LastPercent.HasValue ? d.LastState : BatteryLevels.Unknown;
            return new DeviceReading
            {
                Role = d.Role,
                Present = true,
                Brand = "Logitech",
                Name = d.Name,
                Percent = d.LastPercent,
                State = state,
                Source = "Logitech HID++",
                Note = d.Failures >= 2
                    ? (d.Role == "mouse" ? "鼠标休眠或未响应，移动后重试" : "设备未响应，按键唤醒后重试")
                    : (d.Role == "mouse" && note == "电量查询失败，稍后重试" ? "鼠标休眠或未响应，移动后重试" : note),
                Stale = d.LastPercent.HasValue,
                Charging = d.LastPercent.HasValue && d.LastState == BatteryLevels.Charging
            };
        }

        private bool ReadBattery(HidNative.HidChannel channel, LogitechDevice d, out int percent, out string state, out bool charging, out string note, out string error)
        {
            percent = 0;
            state = BatteryLevels.Unknown;
            charging = false;
            note = "";
            error = "";

            byte[] response;
            if (d.BatteryFeature == FeatureBatteryUnified)
            {
                if (!Exchange(channel, d.DeviceIndex, d.BatteryFeatureIndex, 0x11, null, 520, out response) || response[2] == 0xFF)
                {
                    error = "电量查询失败，稍后重试";
                    return false;
                }

                percent = response[4];
                if (percent < 0 || percent > 100)
                {
                    error = "设备返回了无效电量";
                    return false;
                }

                byte chargingStatus = response[6];
                bool full = chargingStatus == 3;
                charging = chargingStatus == 1 || chargingStatus == 2;
                if (full && percent == 0)
                {
                    percent = 100;
                }
                state = BatteryLevels.Classify(percent, charging, full);
                if (chargingStatus == 4)
                {
                    note = "充电异常，请检查线缆";
                }
                else if (chargingStatus > 4)
                {
                    note = "设备上报了未知充电状态";
                }
                return true;
            }

            if (d.BatteryFeature == FeatureBatteryLevel)
            {
                if (!Exchange(channel, d.DeviceIndex, d.BatteryFeatureIndex, 0x01, null, 520, out response) || response[2] == 0xFF)
                {
                    error = "电量查询失败，稍后重试";
                    return false;
                }

                percent = response[4];
                if (percent < 0 || percent > 100)
                {
                    error = "设备返回了无效电量";
                    return false;
                }

                byte batteryStatus = response[6];
                bool full = batteryStatus == 3;
                charging = batteryStatus == 1 || batteryStatus == 2 || batteryStatus == 4;
                if (full && percent == 0)
                {
                    percent = 100;
                }
                state = BatteryLevels.Classify(percent, charging, full);
                if (batteryStatus == 5)
                {
                    note = "电池类型无效";
                }
                else if (batteryStatus == 6)
                {
                    note = "电池温度异常";
                }
                else if (batteryStatus == 7)
                {
                    note = "充电异常，请检查线缆";
                }
                return true;
            }

            if (d.BatteryFeature == FeatureBatteryVoltage)
            {
                if (!Exchange(channel, d.DeviceIndex, d.BatteryFeatureIndex, 0x01, null, 520, out response) || response[2] == 0xFF)
                {
                    error = "电量查询失败，稍后重试";
                    return false;
                }

                int millivolts = (response[4] << 8) | response[5];
                byte flags = response[6];
                percent = PercentFromVoltage(millivolts);
                bool chargingFlag = (flags & 0x80) != 0;
                int mode = flags & 0x07;
                charging = chargingFlag && mode == 0;
                bool full = chargingFlag && mode == 1;
                if ((flags & 0x20) != 0)
                {
                    percent = Math.Min(percent, 10);
                }
                if (percent < 0 || percent > 100)
                {
                    error = "设备返回了无效电压";
                    return false;
                }
                state = BatteryLevels.Classify(percent, charging, full);
                return true;
            }

            error = "没有可用的电量特征";
            return false;
        }

        private static int PercentFromVoltage(int millivolts)
        {
            for (int i = 0; i < VoltageCurve.Length; i++)
            {
                if (millivolts >= VoltageCurve[i])
                {
                    return 100 - i;
                }
            }
            return 0;
        }

        private static int RootGetFeature(HidNative.HidChannel channel, byte deviceIndex, ushort featureId, int timeoutMs, out byte featureType, out byte featureVersion)
        {
            featureType = 0;
            featureVersion = 0;
            byte[] response;
            byte[] parameters = new byte[] { (byte)(featureId >> 8), (byte)(featureId & 0xFF) };
            if (!Exchange(channel, deviceIndex, 0x00, 0x01, parameters, timeoutMs, out response))
            {
                return -1;
            }
            if (response[2] == 0xFF)
            {
                return -1;
            }
            if (response[4] == 0)
            {
                return -1;
            }
            featureType = response[5];
            featureVersion = response[6];
            return response[4];
        }

        private static string ReadName(HidNative.HidChannel channel, byte deviceIndex, byte nameFeature, int timeoutMs)
        {
            byte[] response;
            if (!Exchange(channel, deviceIndex, nameFeature, 0x01, null, timeoutMs, out response) || response[2] == 0xFF)
            {
                return "";
            }
            int length = Math.Min((int)response[4], 128);
            if (length <= 0)
            {
                return "";
            }

            StringBuilder text = new StringBuilder();
            for (int offset = 0; offset < length; offset += 16)
            {
                byte[] parameters = new byte[] { (byte)offset };
                if (!Exchange(channel, deviceIndex, nameFeature, 0x11, parameters, timeoutMs, out response) || response[2] == 0xFF)
                {
                    break;
                }
                for (int i = 4; i < response.Length && text.Length < length; i++)
                {
                    byte b = response[i];
                    if (b == 0)
                    {
                        break;
                    }
                    if (b >= 0x20 && b <= 0x7E)
                    {
                        text.Append((char)b);
                    }
                }
            }
            return text.ToString().Trim();
        }

        private static bool Exchange(HidNative.HidChannel channel, byte deviceIndex, byte featureIndex, byte functionAndSoftwareId, byte[] parameters, int timeoutMs, out byte[] response)
        {
            response = null;
            byte[] request = new byte[20];
            request[0] = 0x11; // long HID++ report
            request[1] = deviceIndex;
            request[2] = featureIndex;
            request[3] = functionAndSoftwareId;
            if (parameters != null)
            {
                Array.Copy(parameters, 0, request, 4, Math.Min(parameters.Length, 16));
            }

            if (!channel.Write(request, timeoutMs))
            {
                return false;
            }

            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                int remaining = timeoutMs - (int)watch.ElapsedMilliseconds;
                if (remaining < 15)
                {
                    remaining = 15;
                }
                byte[] incoming;
                if (!channel.Read(20, remaining, out incoming))
                {
                    return false;
                }
                if (incoming.Length < 20 || incoming[0] != 0x11 || incoming[1] != deviceIndex)
                {
                    continue;
                }
                // Normal response: [11, dev, feature, funcSw, params...].
                if (incoming[2] == featureIndex && incoming[3] == functionAndSoftwareId)
                {
                    response = incoming;
                    return true;
                }
                // Error response: [11, dev, FF, requestedFeature, errorCode, requestedFuncSw].
                if (incoming[2] == 0xFF && incoming[3] == featureIndex && incoming[5] == functionAndSoftwareId)
                {
                    response = incoming;
                    return true;
                }
            }
            return false;
        }

        private static string StripBrand(string name)
        {
            string result = (name ?? "").Trim();
            if (result.StartsWith("Logitech ", StringComparison.OrdinalIgnoreCase))
            {
                result = result.Substring("Logitech ".Length).Trim();
            }
            return string.IsNullOrEmpty(result) ? "Logitech 设备" : result;
        }

        private static string RoleForType(byte deviceType, string name)
        {
            // Logitech HID++ device kinds: 0 keyboard, 2 numpad, 3 mouse, 4 touchpad, 5 trackball.
            if (deviceType == 0 || deviceType == 2)
            {
                return "keyboard";
            }
            if (deviceType == 3 || deviceType == 4 || deviceType == 5)
            {
                return "mouse";
            }

            string lower = (name ?? "").ToLowerInvariant();
            if (lower.Contains("keyboard") || lower.Contains("keys") || lower.Contains("kbd") || lower.Contains("numpad"))
            {
                return "keyboard";
            }
            if (lower.Contains("mouse") || lower.Contains("trackball") || lower.Contains("touchpad"))
            {
                return "mouse";
            }
            return null;
        }
    }

    /// <summary>
    /// Reads CHERRY 2.4 GHz keyboard dongles (including the MX 3.0S Pokemon
    /// dongle on this machine) using the read-only vendor query on FF1C:0092.
    /// Reply format: report 0x20, byte 8 = percentage, byte 9 = charging flag.
    /// </summary>
    public sealed class CherryProvider
    {
        private sealed class CherryDeviceState
        {
            public int? LastPercent;
            public string LastState;
            public bool LastCharging;
            public int LastLoggedPercent;
            public bool LastLoggedCharging;
        }

        private readonly Dictionary<string, CherryDeviceState> _known = new Dictionary<string, CherryDeviceState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, string> _nameCache = new Dictionary<int, string>();

        public List<DeviceReading> Poll()
        {
            List<DeviceReading> results = new List<DeviceReading>();
            List<HidInterface> interfaces = HidNative.EnumerateInterfaces();
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (HidInterface info in interfaces)
            {
                if (info.VendorId != 0x046A || info.UsagePage != 0xFF1C)
                {
                    continue;
                }
                if (info.InputReportLength < 64 || info.OutputReportLength < 64)
                {
                    continue;
                }
                if (!seenPaths.Add(info.Path))
                {
                    continue;
                }

                string name = CherryName(info.ProductId);
                string key = info.Path;
                CherryDeviceState state;
                if (!_known.TryGetValue(key, out state))
                {
                    state = new CherryDeviceState();
                    state.LastPercent = null;
                    state.LastState = BatteryLevels.Unknown;
                    state.LastCharging = false;
                    state.LastLoggedPercent = -1;
                    state.LastLoggedCharging = false;
                    _known[key] = state;
                }

                DeviceReading reading = new DeviceReading();
                reading.Role = "keyboard";
                reading.Present = true;
                reading.Brand = "CHERRY";
                reading.Name = name;
                reading.Source = "Cherry HID";
                reading.Stale = false;
                reading.Charging = false;
                reading.Percent = state.LastPercent;
                reading.State = state.LastPercent.HasValue ? state.LastState : BatteryLevels.Unknown;
                reading.Note = "";

                bool gotValidReply = false;
                string failureNote = "键盘休眠，按任意键唤醒";

                using (HidNative.HidChannel channel = HidNative.HidChannel.Open(info.Path))
                {
                    if (channel == null)
                    {
                        failureNote = "接收器暂时不可用，稍后重试";
                    }
                    else
                    {
                        channel.Drain(64, 10);
                        byte[] query = new byte[64];
                        query[0] = 0x04;
                        query[1] = 0x20;
                        query[2] = 0x00;
                        query[3] = 0x1A;
                        query[4] = 0x06;

                        if (channel.Write(query, 420))
                        {
                            Stopwatch watch = Stopwatch.StartNew();
                            while (watch.ElapsedMilliseconds < 950)
                            {
                                int remaining = 950 - (int)watch.ElapsedMilliseconds;
                                if (remaining < 20)
                                {
                                    remaining = 20;
                                }
                                byte[] reply;
                                if (!channel.Read(64, remaining, out reply))
                                {
                                    break;
                                }
                                if (reply.Length < 10 || reply[1] != 0x20)
                                {
                                    continue;
                                }

                                if (reply[8] >= 1 && reply[8] <= 100)
                                {
                                    int percent = reply[8];
                                    bool charging = reply[9] != 0;
                                    string levelState = BatteryLevels.Classify(percent, charging, false);
                                    state.LastPercent = percent;
                                    state.LastState = levelState;
                                    state.LastCharging = charging;
                                    reading.Percent = percent;
                                    reading.State = levelState;
                                    reading.Charging = charging;
                                    gotValidReply = true;
                                }
                                else
                                {
                                    failureNote = "键盘休眠，按任意键唤醒";
                                }
                                break;
                            }
                        }
                    }
                }

                if (gotValidReply)
                {
                    if (state.LastLoggedPercent != state.LastPercent || state.LastLoggedCharging != state.LastCharging)
                    {
                        Log.Info("Cherry: keyboard '" + name + "' at " + state.LastPercent + "%" + (state.LastCharging ? " (charging)" : ""));
                        state.LastLoggedPercent = state.LastPercent ?? -1;
                        state.LastLoggedCharging = state.LastCharging;
                    }
                }
                else
                {
                    reading.Stale = state.LastPercent.HasValue;
                    reading.Note = failureNote;
                    reading.Charging = state.LastPercent.HasValue && state.LastState == BatteryLevels.Charging;
                }

                results.Add(reading);
            }

            // Drop cached entries for dongles that disappeared for a while.
            List<string> staleKeys = _known.Keys.Where(k => !seenPaths.Contains(k)).ToList();
            foreach (string staleKey in staleKeys)
            {
                _known.Remove(staleKey);
            }

            return results;
        }

        private string CherryName(int productId)
        {
            string cached;
            if (_nameCache.TryGetValue(productId, out cached))
            {
                return cached;
            }

            string raw = HidNative.GetUsbProductName(0x046A, productId);
            string name = (raw ?? "").Trim();
            name = Regex.Replace(name, @"\s*(Dongle|Receiver|USB Receiver|Wireless Receiver|接收器)\s*$", "", RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"^CHERRY\s+", "", RegexOptions.IgnoreCase).Trim();
            if (string.IsNullOrEmpty(name))
            {
                name = "无线键盘";
            }
            _nameCache[productId] = name;
            return name;
        }
    }

    /// <summary>Minimal append-only diagnostics used by the tray app and probe.</summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string _path;

        public static void Configure(string path)
        {
            lock (Gate)
            {
                _path = path;
                try
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        string dir = System.IO.Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            System.IO.Directory.CreateDirectory(dir);
                        }
                    }
                }
                catch
                {
                }
            }
        }

        public static void Info(string message)
        {
            lock (Gate)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_path))
                    {
                        System.IO.File.AppendAllText(_path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine, Encoding.UTF8);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
