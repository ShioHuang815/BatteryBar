$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class CherryProbe
{
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }
    [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }
    [StructLayout(LayoutKind.Sequential)] struct OVERLAPPED { public IntPtr Internal, InternalHigh; public uint Offset, OffsetHigh; public IntPtr hEvent; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailDataBuffer, int detailDataSize, out int requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);
    [DllImport("hid.dll")] static extern bool HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetAttributes(SafeFileHandle handle, out HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
    [DllImport("hid.dll", SetLastError = true)] static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS caps);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, int bytesToWrite, out int bytesWritten, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, int bytesToRead, out int bytesRead, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle handle, ref OVERLAPPED overlapped, out int bytesTransferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle handle, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
    static string Hex(byte[] b, int count) { return BitConverter.ToString(b, 0, count).Replace("-", " "); }

    static bool Io(SafeFileHandle h, byte[] request, byte[] response, int timeout, out int read)
    {
        read = 0;
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        try
        {
            OVERLAPPED wo = new OVERLAPPED(); wo.hEvent = ev;
            int written;
            if (!WriteFile(h, request, request.Length, out written, ref wo))
            {
                if (Marshal.GetLastWin32Error() != 997) return false;
                if (WaitForSingleObject(ev, (uint)timeout) != 0) return false;
                if (!GetOverlappedResult(h, ref wo, out written, false)) return false;
            }
            OVERLAPPED ro = new OVERLAPPED(); ro.hEvent = ev;
            if (!ReadFile(h, response, response.Length, out read, ref ro))
            {
                if (Marshal.GetLastWin32Error() != 997) return false;
                if (WaitForSingleObject(ev, (uint)timeout) != 0) { CancelIoEx(h, ref ro); return false; }
                if (!GetOverlappedResult(h, ref ro, out read, false)) return false;
            }
            return true;
        }
        finally { CloseHandle(ev); }
    }

    public static string Run()
    {
        StringBuilder log = new StringBuilder();
        Guid hidGuid; HidD_GetHidGuid(out hidGuid);
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
        try
        {
            SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA(); did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (int idx = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, idx, ref did); idx++)
            {
                int needed = 0; SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out needed, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(needed);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, needed, out needed, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                    SafeFileHandle h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    try
                    {
                        HIDD_ATTRIBUTES a; HidD_GetAttributes(h, out a);
                        if (a.VendorID != 0x046A) continue;
                        IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) continue;
                        HIDP_CAPS caps; HidP_GetCaps(pp, out caps); HidD_FreePreparsedData(pp);
                        if (caps.UsagePage != 0xFF1C || caps.OutputReportByteLength < 64) continue;
                        log.AppendLine("CHERRY " + a.VendorID.ToString("X4") + ":" + a.ProductID.ToString("X4") + " usage=" + caps.UsagePage.ToString("X4") + ":" + caps.Usage.ToString("X4") + " in=" + caps.InputReportByteLength + " out=" + caps.OutputReportByteLength);
                        byte[] req = new byte[64]; req[0] = 0x04; req[1] = 0x20; req[2] = 0x00; req[3] = 0x1A; req[4] = 0x06;
                        byte[] res = new byte[caps.InputReportByteLength];
                        int read;
                        bool ok = Io(h, req, res, 3000, out read);
                        log.AppendLine("  reply ok=" + ok + " read=" + read + " raw=" + Hex(res, Math.Min(res.Length, 32)));
                        for (int tries = 0; tries < 3 && ok; tries++)
                        {
                            for (int k = 0; k < res.Length; k++) res[k] = 0;
                            ok = Io(h, req, res, 1500, out read);
                            log.AppendLine("  retry " + tries + " ok=" + ok + " read=" + read + " raw=" + Hex(res, Math.Min(res.Length, 32)));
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
[CherryProbe]::Run()
