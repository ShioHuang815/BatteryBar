$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class HidProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailDataBuffer, int detailDataSize, out int requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);
    [DllImport("hid.dll")] static extern bool HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetAttributes(SafeFileHandle handle, out HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
    [DllImport("hid.dll", SetLastError = true)] static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS caps);
    [StructLayout(LayoutKind.Sequential)]
    struct OVERLAPPED { public IntPtr Internal, InternalHigh; public uint Offset, OffsetHigh; public IntPtr hEvent; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, int bytesToWrite, out int bytesWritten, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, int bytesToRead, out int bytesRead, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle handle, ref OVERLAPPED overlapped, out int bytesTransferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle handle, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", " "); }

    static bool Send(SafeFileHandle h, byte device, byte featureIndex, byte funcSw, byte[] p, out byte[] response)
    {
        byte[] req = new byte[20];
        req[0] = 0x11; req[1] = device; req[2] = featureIndex; req[3] = funcSw;
        if (p != null) Array.Copy(p, 0, req, 4, Math.Min(p.Length, 16));
        response = new byte[20];
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero) return false;
        try
        {
            OVERLAPPED wo = new OVERLAPPED(); wo.hEvent = ev;
            int written;
            if (!WriteFile(h, req, 20, out written, ref wo))
            {
                if (Marshal.GetLastWin32Error() != 997) return false;
                if (WaitForSingleObject(ev, 800) != 0) return false;
                if (!GetOverlappedResult(h, ref wo, out written, false)) return false;
            }
            OVERLAPPED ro = new OVERLAPPED(); ro.hEvent = ev;
            int read;
            if (!ReadFile(h, response, 20, out read, ref ro))
            {
                if (Marshal.GetLastWin32Error() != 997) return false;
                if (WaitForSingleObject(ev, 800) != 0)
                {
                    CancelIoEx(h, ref ro);
                    return false;
                }
                if (!GetOverlappedResult(h, ref ro, out read, false)) return false;
            }
            return read == 20;
        }
        finally { CloseHandle(ev); }
    }

    static string Feature(byte[] r)
    {
        if (r[2] == 0xFF) return "error 0x" + r[5].ToString("X2");
        return "idx=0x" + r[4].ToString("X2") + " type=0x" + r[5].ToString("X2") + " ver=" + r[6].ToString("X2");
    }

    public static string Run(int filterVid)
    {
        StringBuilder log = new StringBuilder();
        Guid hidGuid; HidD_GetHidGuid(out hidGuid);
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return "SetupDiGetClassDevs failed: " + Marshal.GetLastWin32Error();
        try
        {
            SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
            did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (int idx = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, idx, ref did); idx++)
            {
                int needed = 0;
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out needed, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(needed);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, needed, out needed, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                    SafeFileHandle h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (h.IsInvalid) { continue; }
                    try
                    {
                        HIDD_ATTRIBUTES a; HidD_GetAttributes(h, out a);
                        if (filterVid >= 0 && a.VendorID != filterVid) continue;
                        IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) continue;
                        HIDP_CAPS caps; HidP_GetCaps(pp, out caps); HidD_FreePreparsedData(pp);
                        log.AppendLine("DEVICE vid=" + a.VendorID.ToString("X4") + " pid=" + a.ProductID.ToString("X4") + " usage=" + caps.UsagePage.ToString("X4") + ":" + caps.Usage.ToString("X4") + " in=" + caps.InputReportByteLength + " out=" + caps.OutputReportByteLength + " feat=" + caps.FeatureReportByteLength);
                        log.AppendLine("  " + path);
                        if (caps.UsagePage != 0xFF00 || caps.Usage != 0x0002) { h.Dispose(); continue; }
                        for (int dev = 0; dev <= 6; dev++)
                        {
                            byte[] res;
                            if (!Send(h, (byte)dev, 0, 0x00, null, out res))
                            { log.AppendLine("  d" + dev + " ping FAIL " + Marshal.GetLastWin32Error()); continue; }
                            log.AppendLine("  d" + dev + " ping: " + Hex(res));
                            if (res[2] == 0xFF) continue;
                            // Software ID 1 is added to function id; function 0 => 0x01, function 1 => 0x11.
                            log.AppendLine("    root: " + Hex(res));
                            int[] features = new int[] { 0x1004, 0x1000, 0x1001, 0x0005 };
                            foreach (int fid in features)
                            {
                                byte[] r;
                                byte[] p = new byte[] { (byte)(fid >> 8), (byte)fid };
                                if (!Send(h, (byte)dev, 0x00, 0x01, p, out r)) { log.AppendLine("    f" + fid.ToString("X4") + " FAIL " + Marshal.GetLastWin32Error()); continue; }
                                log.AppendLine("    f" + fid.ToString("X4") + ": " + Feature(r) + " raw=" + Hex(r));
                                if (r[2] == 0xFF) continue;
                                byte fi = r[4];
                                byte[] r2;
                                if (fid == 0x1004)
                                {
                                    Send(h, (byte)dev, fi, 0x01, null, out r2); log.AppendLine("      getCapabilities: " + Hex(r2));
                                    Send(h, (byte)dev, fi, 0x11, null, out r2); log.AppendLine("      getStatus: " + Hex(r2));
                                }
                                else if (fid == 0x1000)
                                {
                                    Send(h, (byte)dev, fi, 0x01, null, out r2); log.AppendLine("      getLevelStatus: " + Hex(r2));
                                    Send(h, (byte)dev, fi, 0x11, null, out r2); log.AppendLine("      getCapability: " + Hex(r2));
                                }
                                else if (fid == 0x1001)
                                {
                                    Send(h, (byte)dev, fi, 0x01, null, out r2); log.AppendLine("      getVoltage: " + Hex(r2));
                                }
                                else if (fid == 0x0005)
                                {
                                    Send(h, (byte)dev, fi, 0x01, null, out r2); log.AppendLine("      nameCount: " + Hex(r2));
                                    int len = r2[4];
                                    Send(h, (byte)dev, fi, 0x11, new byte[] { 0 }, out r2); log.AppendLine("      name: " + Encoding.ASCII.GetString(r2, 4, Math.Min(Math.Min(len, 16), 16)).TrimEnd('\0') + " raw=" + Hex(r2));
                                    Send(h, (byte)dev, fi, 0x21, null, out r2); log.AppendLine("      deviceType: " + Hex(r2));
                                }
                            }
                        }
                    }
                    finally { h.Dispose(); }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return log.ToString();
    }
}
'@
[HidProbe]::Run(0x046D)
