using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace HMT {
    public static class NativeMethods {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void CleanupAndExit(string appDir = null, string irmTarget = null, bool cleanupExe = false) {
            PerformBackgroundCleanupAndExit(appDir, irmTarget, cleanupExe);
        }

        public static void PerformBackgroundCleanupAndExit(string appDir = null, string irmTarget = null, bool cleanupExe = false) {
            try {
                foreach (System.Windows.Forms.Form form in System.Windows.Forms.Application.OpenForms) {
                    try { form.Hide(); } catch { }
                }
                System.Windows.Forms.Application.DoEvents();
            } catch { }

            if (cleanupExe || !string.IsNullOrEmpty(irmTarget)) {
                try {
                    string hmtLocalDir = string.IsNullOrEmpty(appDir)
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HMT")
                        : appDir;
                    string exePath = !string.IsNullOrEmpty(irmTarget)
                        ? irmTarget
                        : Process.GetCurrentProcess().MainModule.FileName;

                    if (Directory.Exists(hmtLocalDir)) {
                        try {
                            string extPrograms = Path.Combine(hmtLocalDir, "ExtPrograms");
                            if (Directory.Exists(extPrograms)) {
                                Directory.Delete(extPrograms, true);
                            }
                        } catch { }
                    }

                    try {
                        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                        if (string.IsNullOrWhiteSpace(progData)) progData = @"C:\ProgramData";
                        string progDataExt = Path.Combine(progData, "HatsMultitool", "ExtPrograms");
                        if (Directory.Exists(progDataExt)) {
                            Directory.Delete(progDataExt, true);
                        }
                    } catch { }

                    int currentPid = Process.GetCurrentProcess().Id;
                    string escapedExe = (exePath ?? "").Replace("'", "''");
                    string psCleanup = string.Format(
                        "Wait-Process -Id {0} -Timeout 5 -ErrorAction SilentlyContinue; Remove-Item -LiteralPath '{1}' -Force -ErrorAction SilentlyContinue",
                        currentPid, escapedExe);
                    string encodedCleanup = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCleanup));

                    var psi = new ProcessStartInfo {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encodedCleanup,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                } catch { }
            }

            try {
                System.Windows.Forms.Application.Exit();
            } catch { }
        }
    }

    public static class DriveInterop {
        public enum STORAGE_BUS_TYPE {
            BusTypeUnknown = 0x00,
            BusTypeScsi = 0x01,
            BusTypeAta = 0x03,
            BusTypeUsb = 0x07,
            BusTypeRAID = 0x08,
            BusTypeSata = 0x0B,
            BusTypeVirtual = 0x0E,
            BusTypeNvme = 0x11
        }

        public class DriveInfoResult {
            public int DriveIndex { get; set; }
            public string DevicePath { get; set; }
            public string VendorId { get; set; }
            public string ProductId { get; set; }
            public string ProductRevision { get; set; }
            public string SerialNumber { get; set; }
            public STORAGE_BUS_TYPE BusType { get; set; }
            public string BusTypeName { get; set; }
            public bool IsRemovable { get; set; }
            public bool IsSSD { get; set; }
            public string CapacityText { get; set; }
            public bool Success { get; set; }
            public string ErrorMessage { get; set; }
        }

        public class NvmeHealthLogResult {
            public bool Success { get; set; }
            public byte CriticalWarning { get; set; }
            public int? TemperatureCelsius { get; set; }
            public int? AvailableSparePercent { get; set; }
            public int? PercentageUsed { get; set; }
            public double? TotalBytesWritten { get; set; }
        }

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        private static SafeFileHandle OpenPhysicalDriveHandle(int driveIndex) {
            string path = @"\\.\PhysicalDrive" + driveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            uint[] accessModes = new uint[] { GENERIC_READ | GENERIC_WRITE, GENERIC_READ, 0 };
            foreach (uint access in accessModes) {
                SafeFileHandle handle = CreateFile(
                    path,
                    access,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);
                if (handle != null && !handle.IsInvalid) {
                    return handle;
                }
                if (handle != null) {
                    handle.Dispose();
                }
            }
            return null;
        }

        public static NvmeHealthLogResult QueryNvmeHealthLog(int driveIndex) {
            var result = new NvmeHealthLogResult { Success = false };
            if (driveIndex < 0) return result;

            try {
                using (SafeFileHandle handle = OpenPhysicalDriveHandle(driveIndex)) {
                    if (handle == null || handle.IsInvalid) return result;

                    const int queryHeaderSize = 8;
                    const int protoDataSize = 40;
                    const int payloadSize = 512;
                    const int totalBufferSize = queryHeaderSize + protoDataSize + payloadSize;
                    byte[] zeroBuf = new byte[totalBufferSize];

                    IntPtr buffer = Marshal.AllocHGlobal(totalBufferSize);
                    try {
                        // Try StorageDeviceProtocolSpecificProperty (50), then StorageAdapterProtocolSpecificProperty (49)
                        int[] propertyIds = new int[] { 50, 49 };
                        foreach (int propertyId in propertyIds) {
                            Marshal.Copy(zeroBuf, 0, buffer, totalBufferSize);

                            // STORAGE_PROPERTY_QUERY
                            Marshal.WriteInt32(buffer, 0, propertyId);
                            Marshal.WriteInt32(buffer, 4, 0); // PropertyStandardQuery

                            // STORAGE_PROTOCOL_SPECIFIC_DATA starting at offset 8
                            Marshal.WriteInt32(buffer, 8, 3);    // ProtocolTypeNvme
                            Marshal.WriteInt32(buffer, 12, 2);   // NVMeDataTypeLogPage
                            Marshal.WriteInt32(buffer, 16, 2);   // NVME_LOG_PAGE_HEALTH_INFO (0x02)
                            Marshal.WriteInt32(buffer, 20, 0);   // ProtocolDataRequestSubValue
                            Marshal.WriteInt32(buffer, 24, protoDataSize); // ProtocolDataOffset
                            Marshal.WriteInt32(buffer, 28, payloadSize);   // ProtocolDataLength

                            uint bytesReturned;
                            if (!DeviceIoControl(
                                handle,
                                IOCTL_STORAGE_QUERY_PROPERTY,
                                buffer,
                                (uint)totalBufferSize,
                                buffer,
                                (uint)totalBufferSize,
                                out bytesReturned,
                                IntPtr.Zero)) {
                                continue;
                            }

                            // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version(0), Size(4), ProtocolSpecificData(8..47)
                            uint outOffset = (uint)Marshal.ReadInt32(buffer, 24);
                            uint outLength = (uint)Marshal.ReadInt32(buffer, 28);
                            if (outOffset > totalBufferSize || outLength < 64 || outLength > totalBufferSize) {
                                continue;
                            }

                            int payloadStart = 8 + (int)outOffset;
                            if (payloadStart < 48 || payloadStart + 64 > totalBufferSize || bytesReturned < (uint)(payloadStart + 64)) {
                                continue;
                            }

                            int copyLen = Math.Min((int)outLength, totalBufferSize - payloadStart);
                            if (copyLen < 64) continue;

                            byte[] payload = new byte[copyLen];
                            Marshal.Copy(IntPtr.Add(buffer, payloadStart), payload, 0, copyLen);

                            result.CriticalWarning = payload[0];
                            ushort kelvin = (ushort)(payload[1] | (payload[2] << 8));
                            if (kelvin > 200 && kelvin < 450) {
                                result.TemperatureCelsius = kelvin - 273;
                            }
                            result.AvailableSparePercent = payload[3];
                            result.PercentageUsed = payload[5];

                            ulong unitsLow = BitConverter.ToUInt64(payload, 48);
                            ulong unitsHigh = BitConverter.ToUInt64(payload, 56);
                            result.TotalBytesWritten = ((double)unitsLow + (double)unitsHigh * 18446744073709551616.0) * 512000.0;
                            result.Success = true;
                            return result;
                        }
                    } finally {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
            } catch { }

            return result;
        }

        public static DriveInfoResult QueryPhysicalDriveInfo(int driveIndex) {
            var result = new DriveInfoResult {
                DriveIndex = driveIndex,
                DevicePath = "Disk " + driveIndex,
                VendorId = string.Empty,
                ProductId = string.Empty,
                ProductRevision = string.Empty,
                SerialNumber = string.Empty,
                BusType = STORAGE_BUS_TYPE.BusTypeUnknown,
                BusTypeName = "Unknown",
                IsSSD = false,
                CapacityText = "Unavailable",
                Success = false
            };

            try {
                using (var enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\disk\Enum", false)) {
                    if (enumKey != null) {
                        string pnpId = enumKey.GetValue(driveIndex.ToString()) as string;
                        if (!string.IsNullOrEmpty(pnpId)) {
                            var mVen = Regex.Match(pnpId, @"Ven_([^&\\]+)", RegexOptions.IgnoreCase);
                            var mProd = Regex.Match(pnpId, @"Prod_([^&\\]+)", RegexOptions.IgnoreCase);
                            if (mVen.Success) result.VendorId = mVen.Groups[1].Value.Replace('_', ' ').Trim();
                            if (mProd.Success) result.ProductId = mProd.Groups[1].Value.Replace('_', ' ').Trim();

                            if (pnpId.IndexOf("NVME", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                result.ProductId.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0) {
                                result.BusType = STORAGE_BUS_TYPE.BusTypeNvme;
                                result.BusTypeName = "NVMe";
                                result.IsSSD = true;
                            } else if (pnpId.IndexOf("USBSTOR", StringComparison.OrdinalIgnoreCase) >= 0) {
                                result.BusType = STORAGE_BUS_TYPE.BusTypeUsb;
                                result.BusTypeName = "USB";
                                result.IsRemovable = true;
                            } else {
                                result.BusType = STORAGE_BUS_TYPE.BusTypeSata;
                                result.BusTypeName = "SATA/AHCI";
                                result.IsSSD = result.ProductId.IndexOf("SSD", StringComparison.OrdinalIgnoreCase) >= 0;
                            }

                            if (string.IsNullOrEmpty(result.ProductId)) {
                                result.ProductId = "Physical Drive " + driveIndex;
                            }
                            result.Success = true;
                        }
                    }
                }
            } catch (Exception ex) {
                result.ErrorMessage = ex.Message;
            }

            return result;
        }
    }
}
