using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BatteryBar
{
    /// <summary>
    /// One HID interface exposed by Windows. Vendor-specific interfaces are used
    /// for battery queries so normal keyboard and mouse input is never touched.
    /// </summary>
    public sealed class HidInterface
    {
        public string Path;
        public int VendorId;
        public int ProductId;
        public int UsagePage;
        public int Usage;
        public int InputReportLength;
        public int OutputReportLength;
        public int FeatureReportLength;
    }

    /// <summary>
    /// Small, dependency-free hid.dll / setupapi.dll layer. HID++ and Cherry
    /// dongles both speak through output reports and input reports on their
    /// vendor-defined collection; feature reports are not used by either.
    /// </summary>
    public static class HidNative
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const int ERROR_IO_PENDING = 997;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailDataBuffer, int detailDataSize, out int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

        [DllImport("hid.dll")]
        private static extern bool HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetAttributes(SafeFileHandle handle, out HIDD_ATTRIBUTES attributes);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS caps);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, int bytesToWrite, out int bytesWritten, ref NativeOverlappedEx overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, int bytesToRead, out int bytesRead, ref NativeOverlappedEx overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle handle, ref NativeOverlappedEx overlapped, out int bytesTransferred, bool wait);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle handle, ref NativeOverlappedEx overlapped);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateEventW(IntPtr attributes, bool manualReset, bool initialState, string name);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType, IntPtr propertyBuffer, ref uint propertyBufferSize, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeOverlappedEx
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public uint Offset;
            public uint OffsetHigh;
            public IntPtr hEvent;
        }

        /// <summary>
        /// Enumerate all currently present HID interfaces. Interfaces that cannot
        /// be opened (some exclusive system collections) are simply skipped.
        /// </summary>
        public static List<HidInterface> EnumerateInterfaces()
        {
            List<HidInterface> result = new List<HidInterface>();
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1) || set == IntPtr.Zero)
            {
                return result;
            }

            try
            {
                SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
                did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                uint index = 0;
                while (SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref did))
                {
                    index++;
                    int required = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required <= 0)
                    {
                        continue;
                    }

                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, required, out required, IntPtr.Zero))
                        {
                            continue;
                        }

                        string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }

                        HidInterface info = ReadInterfaceInfo(path);
                        if (info != null)
                        {
                            result.Add(info);
                        }
                    }
                    catch
                    {
                        // A disappearing USB device must never break enumeration.
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return result;
        }

        private static HidInterface ReadInterfaceInfo(string path)
        {
            SafeFileHandle handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                if (Environment.GetEnvironmentVariable("BATTERYBAR_HID_DEBUG") == "1")
                {
                    Log.Info("HID: open failed (" + Marshal.GetLastWin32Error() + "): " + path);
                }
                handle.Dispose();
                return null;
            }

            try
            {
                HIDD_ATTRIBUTES attributes;
                if (!HidD_GetAttributes(handle, out attributes))
                {
                    return null;
                }

                IntPtr preparsed;
                if (!HidD_GetPreparsedData(handle, out preparsed))
                {
                    return null;
                }

                HIDP_CAPS caps;
                try
                {
                    int status = HidP_GetCaps(preparsed, out caps);
                    // HIDP_STATUS_SUCCESS is 0x00110000, not zero.
                    if (status != 0x00110000)
                    {
                        return null;
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }

                HidInterface info = new HidInterface();
                info.Path = path;
                info.VendorId = attributes.VendorID;
                info.ProductId = attributes.ProductID;
                info.UsagePage = caps.UsagePage;
                info.Usage = caps.Usage;
                info.InputReportLength = caps.InputReportByteLength;
                info.OutputReportLength = caps.OutputReportByteLength;
                info.FeatureReportLength = caps.FeatureReportByteLength;
                if (Environment.GetEnvironmentVariable("BATTERYBAR_HID_DEBUG") == "1")
                {
                    Log.Info("HID: " + info.VendorId.ToString("X4") + ":" + info.ProductId.ToString("X4") +
                             " usage=" + info.UsagePage.ToString("X4") + ":" + info.Usage.ToString("X4") +
                             " in=" + info.InputReportLength + " out=" + info.OutputReportLength);
                }
                return info;
            }
            finally
            {
                handle.Dispose();
            }
        }

        /// <summary>
        /// Reads the USB bus-reported product string from the registry, if one
        /// exists. It is used for Cherry dongle names ("MX 3.0S Pokemon Dongle").
        /// </summary>
        public static string GetUsbProductName(int vendorId, int productId)
        {
            try
            {
                string basePath = @"SYSTEM\CurrentControlSet\Enum\USB\VID_" + vendorId.ToString("X4") + "&PID_" + productId.ToString("X4");
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(basePath, false))
                {
                    if (root == null)
                    {
                        return "";
                    }
                    foreach (string instance in root.GetSubKeyNames())
                    {
                        string busName = ReadDevNodeStringProperty(
                            @"USB\VID_" + vendorId.ToString("X4") + "&PID_" + productId.ToString("X4") + "\\" + instance,
                            "540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
                        if (!string.IsNullOrEmpty(busName))
                        {
                            return busName;
                        }

                        using (RegistryKey child = root.OpenSubKey(instance, false))
                        {
                            if (child == null)
                            {
                                continue;
                            }
                            object value = child.GetValue("BusReportedDeviceDesc");
                            if (value != null)
                            {
                                return Convert.ToString(value).Trim();
                            }
                            value = child.GetValue("DeviceDesc");
                            if (value != null)
                            {
                                string text = Convert.ToString(value);
                                int semicolon = text.LastIndexOf(';');
                                if (semicolon >= 0 && semicolon + 1 < text.Length)
                                {
                                    text = text.Substring(semicolon + 1);
                                }
                                if (!string.IsNullOrEmpty(text.Trim()))
                                {
                                    return text.Trim();
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Registry fallbacks are optional.
            }
            return "";
        }

        private static string ReadDevNodeStringProperty(string instanceId, string formatId, uint propertyId)
        {
            try
            {
                uint devInst;
                int status = CM_Locate_DevNodeW(out devInst, instanceId, 0);
                if (status != 0)
                {
                    return "";
                }

                DEVPROPKEY key = new DEVPROPKEY();
                key.fmtid = new Guid(formatId);
                key.pid = propertyId;
                IntPtr buffer = Marshal.AllocHGlobal(1024);
                try
                {
                    uint propertyType;
                    uint size = 1024;
                    status = CM_Get_DevNode_PropertyW(devInst, ref key, out propertyType, buffer, ref size, 0);
                    if (status != 0 || propertyType != 0x0012)
                    {
                        return "";
                    }
                    return (Marshal.PtrToStringUni(buffer) ?? "").Trim();
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                return "";
            }
        }

        public sealed class HidChannel : IDisposable
        {
            private SafeFileHandle _handle;
            private bool _disposed;

            private HidChannel(SafeFileHandle handle)
            {
                _handle = handle;
            }

            public static HidChannel Open(string path)
            {
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }
                SafeFileHandle handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    handle.Dispose();
                    return null;
                }
                return new HidChannel(handle);
            }

            public bool Write(byte[] data, int timeoutMs)
            {
                if (_disposed || _handle.IsInvalid)
                {
                    return false;
                }
                IntPtr ev = CreateEventW(IntPtr.Zero, true, false, null);
                if (ev == IntPtr.Zero)
                {
                    return false;
                }
                GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    NativeOverlappedEx ov = new NativeOverlappedEx();
                    ov.hEvent = ev;
                    int written;
                    bool ok = WriteFile(_handle, data, data.Length, out written, ref ov);
                    if (!ok)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_IO_PENDING)
                        {
                            return false;
                        }
                        if (WaitForSingleObject(ev, (uint)Math.Max(1, timeoutMs)) != 0)
                        {
                            CancelIoEx(_handle, ref ov);
                            WaitForSingleObject(ev, 250);
                            return false;
                        }
                        if (!GetOverlappedResult(_handle, ref ov, out written, false))
                        {
                            return false;
                        }
                    }
                    return written == data.Length;
                }
                finally
                {
                    pin.Free();
                    CloseHandle(ev);
                }
            }

            public bool Read(int reportLength, int timeoutMs, out byte[] data)
            {
                data = null;
                if (_disposed || _handle.IsInvalid || reportLength <= 0)
                {
                    return false;
                }
                IntPtr ev = CreateEventW(IntPtr.Zero, true, false, null);
                if (ev == IntPtr.Zero)
                {
                    return false;
                }
                byte[] buffer = new byte[reportLength];
                GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                try
                {
                    NativeOverlappedEx ov = new NativeOverlappedEx();
                    ov.hEvent = ev;
                    int read;
                    bool ok = ReadFile(_handle, buffer, buffer.Length, out read, ref ov);
                    if (!ok)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_IO_PENDING)
                        {
                            return false;
                        }
                        if (WaitForSingleObject(ev, (uint)Math.Max(1, timeoutMs)) != 0)
                        {
                            CancelIoEx(_handle, ref ov);
                            WaitForSingleObject(ev, 250);
                            return false;
                        }
                        if (!GetOverlappedResult(_handle, ref ov, out read, false))
                        {
                            return false;
                        }
                    }
                    if (read <= 0)
                    {
                        return false;
                    }
                    data = buffer;
                    return true;
                }
                finally
                {
                    pin.Free();
                    CloseHandle(ev);
                }
            }

            /// <summary>Discard leftover replies or notifications before a query.</summary>
            public void Drain(int reportLength, int quietMs)
            {
                for (int i = 0; i < 16; i++)
                {
                    byte[] ignored;
                    if (!Read(reportLength, quietMs, out ignored))
                    {
                        break;
                    }
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _handle.Dispose();
            }
        }
    }
}
