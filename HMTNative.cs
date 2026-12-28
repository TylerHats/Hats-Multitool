using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace HMT {
    public static class NativeMethods {
        private sealed class DeferredCleanupEntry {
            public int Pid { get; set; }
            public string ImageName { get; set; }
            public string DirectoryPath { get; set; }
        }

        private static readonly object _deferredLock = new object();
        private static readonly List<DeferredCleanupEntry> _deferredCleanups = new List<DeferredCleanupEntry>();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void RegisterDeferredCleanup(int pid, string imageName, string directoryPath) {
            if (pid <= 0 || string.IsNullOrWhiteSpace(directoryPath)) return;

            string normalizedDir = NormalizeDir(directoryPath);
            if (string.IsNullOrEmpty(normalizedDir)) return;

            string normalizedImage = Path.GetFileName((imageName ?? string.Empty).Trim());
            if (!string.IsNullOrEmpty(normalizedImage) &&
                !normalizedImage.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                normalizedImage += ".exe";
            }

            lock (_deferredLock) {
                _deferredCleanups.RemoveAll(e => string.Equals(e.DirectoryPath, normalizedDir, StringComparison.OrdinalIgnoreCase));
                _deferredCleanups.Add(new DeferredCleanupEntry {
                    Pid = pid,
                    ImageName = normalizedImage,
                    DirectoryPath = normalizedDir
                });
            }
        }

        private static string NormalizeDir(string path) {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            } catch {
                return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        private static bool IsSameOrSubPath(string candidate, string basePath) {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(basePath)) return false;
            if (string.Equals(candidate, basePath, StringComparison.OrdinalIgnoreCase)) return true;
            return candidate.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAncestorOfDeferred(string path, List<DeferredCleanupEntry> activeDeferred) {
            string normPath = NormalizeDir(path);
            if (string.IsNullOrEmpty(normPath) || activeDeferred == null) return false;
            foreach (var entry in activeDeferred) {
                string deferredDir = NormalizeDir(entry.DirectoryPath);
                if (!string.Equals(normPath, deferredDir, StringComparison.OrdinalIgnoreCase) &&
                    IsSameOrSubPath(deferredDir, normPath)) {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPathProtectedByDeferred(string path, List<DeferredCleanupEntry> activeDeferred) {
            string normPath = NormalizeDir(path);
            if (string.IsNullOrEmpty(normPath) || activeDeferred == null) return false;
            foreach (var entry in activeDeferred) {
                string deferredDir = NormalizeDir(entry.DirectoryPath);
                if (IsSameOrSubPath(normPath, deferredDir) || IsSameOrSubPath(deferredDir, normPath)) {
                    return true;
                }
            }
            return false;
        }

        private static bool IsDeferredProcessRunning(DeferredCleanupEntry entry) {
            if (entry == null || entry.Pid <= 0) return false;
            try {
                using (var proc = Process.GetProcessById(entry.Pid)) {
                    if (proc.HasExited) return false;
                    string procName = proc.ProcessName;
                    if (!string.IsNullOrEmpty(entry.ImageName)) {
                        string expectedName = Path.GetFileNameWithoutExtension(entry.ImageName);
                        return string.Equals(procName, expectedName, StringComparison.OrdinalIgnoreCase);
                    }
                    entry.ImageName = procName + ".exe";
                    return true;
                }
            } catch {
                return false;
            }
        }

        private static void DeleteDirectoryContentsExceptProtected(string rootDir, List<DeferredCleanupEntry> activeDeferred) {
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return;

            if (!IsPathProtectedByDeferred(rootDir, activeDeferred)) {
                try { Directory.Delete(rootDir, true); } catch { }
                return;
            }

            if (!IsAncestorOfDeferred(rootDir, activeDeferred)) {
                return;
            }

            try {
                foreach (string file in Directory.GetFiles(rootDir)) {
                    try { File.Delete(file); } catch { }
                }
            } catch { }

            try {
                foreach (string subDir in Directory.GetDirectories(rootDir)) {
                    if (!IsPathProtectedByDeferred(subDir, activeDeferred)) {
                        try { Directory.Delete(subDir, true); } catch { }
                    } else if (IsAncestorOfDeferred(subDir, activeDeferred)) {
                        DeleteDirectoryContentsExceptProtected(subDir, activeDeferred);
                    }
                }
            } catch { }
        }

        private static string GetCurrentExecutablePath(string irmTarget) {
            if (!string.IsNullOrEmpty(irmTarget)) return irmTarget;
            try {
                string mainModule = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(mainModule)) return mainModule;
            } catch { }
            try {
                string appPath = System.Windows.Forms.Application.ExecutablePath;
                if (!string.IsNullOrEmpty(appPath)) return appPath;
            } catch { }
            return null;
        }

        internal static string BuildCleanupScript(int deferredCount, bool hasDedicatedCleanupDir) {
            var sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("setlocal DisableDelayedExpansion\r\n");

            // Phase 1: Immediate HMT executable cleanup (up to ~60s retry loop for exit/AV locks)
            sb.Append("if not defined HMT_EXE_PATH goto after_exe\r\n");
            sb.Append("set /a EXE_TRIES=0\r\n");
            sb.Append(":exe_loop\r\n");
            sb.Append("if not exist \"%HMT_EXE_PATH%\" goto after_exe\r\n");
            sb.Append("del /f /q \"%HMT_EXE_PATH%\" >nul 2>&1\r\n");
            sb.Append("if not exist \"%HMT_EXE_PATH%\" goto after_exe\r\n");
            sb.Append("set /a EXE_TRIES+=1\r\n");
            sb.Append("if %EXE_TRIES% GEQ 60 goto after_exe\r\n");
            sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 2 127.0.0.1 >nul\r\n");
            sb.Append("goto exe_loop\r\n");
            sb.Append(":after_exe\r\n");

            // Phase 2: Immediate cleanup for non-deferred ExtPrograms directories
            for (int n = 1; n <= 2; n++) {
                string varName = "HMT_IMMEDIATE_EXT_" + n.ToString(CultureInfo.InvariantCulture);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not defined {0} goto after_imm_{1}\r\n", varName, n);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a IMM{0}_TRIES=0\r\n", n);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":imm{0}_loop\r\n", n);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not exist \"%{0}%\" goto after_imm_{1}\r\n", varName, n);
                sb.AppendFormat(CultureInfo.InvariantCulture, "rd /s /q \"%{0}%\" >nul 2>&1\r\n", varName);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not exist \"%{0}%\" goto after_imm_{1}\r\n", varName, n);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a IMM{0}_TRIES+=1\r\n", n);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if %IMM{0}_TRIES% GEQ 3 goto after_imm_{0}\r\n", n);
                sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 2 127.0.0.1 >nul\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "goto imm{0}_loop\r\n", n);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":after_imm_{0}\r\n", n);
            }

            // Phase 3: Deferred installer payload cleanup (wait for PID+image, grace period, atomic rename guard, then remove)
            for (int i = 0; i < deferredCount; i++) {
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not defined HMT_WAIT_DIR_{0} goto after_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not defined HMT_WAIT_PID_{0} goto grace_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not defined HMT_WAIT_IMG_{0} goto grace_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a W{0}=0\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":wait_{0}\r\n", i);
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "\"%SystemRoot%\\System32\\tasklist.exe\" /FI \"PID eq %HMT_WAIT_PID_{0}%\" /FI \"IMAGENAME eq %HMT_WAIT_IMG_{0}%\" /FO CSV /NH 2>nul | \"%SystemRoot%\\System32\\findstr.exe\" /L /I /C:\"%HMT_WAIT_IMG_{0}%\" >nul\r\n",
                    i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if errorlevel 1 goto grace_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a W{0}+=1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if %W{0}% GEQ 1440 goto after_{0}\r\n", i);
                sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 6 127.0.0.1 >nul\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "goto wait_{0}\r\n", i);

                sb.AppendFormat(CultureInfo.InvariantCulture, ":grace_{0}\r\n", i);
                sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 11 127.0.0.1 >nul\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a D{0}=0\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":del_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not exist \"%HMT_WAIT_DIR_{0}%\" goto after_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if exist \"%HMT_WAIT_DEL_{0}%\" rd /s /q \"%HMT_WAIT_DEL_{0}%\" >nul 2>&1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "ren \"%HMT_WAIT_DIR_{0}%\" \"%HMT_WAIT_DEL_NAME_{0}%\" >nul 2>&1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not errorlevel 1 goto rm_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a D{0}+=1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if %D{0}% GEQ 120 goto after_{0}\r\n", i);
                sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 6 127.0.0.1 >nul\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "goto del_{0}\r\n", i);

                sb.AppendFormat(CultureInfo.InvariantCulture, ":rm_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a R{0}=0\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":rmloop_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not exist \"%HMT_WAIT_DEL_{0}%\" goto after_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "rd /s /q \"%HMT_WAIT_DEL_{0}%\" >nul 2>&1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if not exist \"%HMT_WAIT_DEL_{0}%\" goto after_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "set /a R{0}+=1\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "if %R{0}% GEQ 20 goto after_{0}\r\n", i);
                sb.Append("\"%SystemRoot%\\System32\\ping.exe\" -n 3 127.0.0.1 >nul\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "goto rmloop_{0}\r\n", i);
                sb.AppendFormat(CultureInfo.InvariantCulture, ":after_{0}\r\n", i);
            }

            // Phase 4: Remove empty parent directories and self-delete this script
            sb.Append("if defined HMT_EXT_DIR_1 rd \"%HMT_EXT_DIR_1%\" >nul 2>&1\r\n");
            sb.Append("if defined HMT_EXT_DIR_2 rd \"%HMT_EXT_DIR_2%\" >nul 2>&1\r\n");
            sb.Append("set \"SELF=%~f0\"\r\n");
            sb.Append("(goto) 2>nul & del /f /q \"%SELF%\" >nul 2>&1");
            if (hasDedicatedCleanupDir) {
                sb.Append(" & rd \"%HMT_CLEANUP_DIR%\" >nul 2>&1");
            }
            sb.Append(" & rd \"%HMT_PROGDATA_BASE%\" >nul 2>&1 & rd \"%HMT_LOCAL_BASE%\" >nul 2>&1\r\n");
            return sb.ToString();
        }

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
                    List<DeferredCleanupEntry> activeDeferred = new List<DeferredCleanupEntry>();
                    lock (_deferredLock) {
                        foreach (var entry in _deferredCleanups) {
                            if (IsDeferredProcessRunning(entry) && Directory.Exists(entry.DirectoryPath)) {
                                activeDeferred.Add(entry);
                            }
                        }
                    }

                    string hmtLocalDir = string.IsNullOrEmpty(appDir)
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HMT")
                        : appDir;
                    string localExtDir = Path.Combine(hmtLocalDir, "ExtPrograms");

                    string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    if (string.IsNullOrWhiteSpace(progData)) progData = @"C:\ProgramData";
                    string progDataBase = Path.Combine(progData, "HatsMultitool");
                    string progDataExtDir = Path.Combine(progDataBase, "ExtPrograms");

                    string exePath = GetCurrentExecutablePath(irmTarget);

                    DeleteDirectoryContentsExceptProtected(localExtDir, activeDeferred);
                    DeleteDirectoryContentsExceptProtected(progDataExtDir, activeDeferred);

                    bool hasDedicatedCleanupDir = false;
                    string cleanupDir;
                    try {
                        cleanupDir = HMT.Engines.HmtSecurityPaths.GetAdminStagingDir("Cleanup");
                        hasDedicatedCleanupDir = true;
                    } catch {
                        cleanupDir = Path.GetTempPath();
                    }

                    string scriptPath = Path.Combine(cleanupDir, "hmt-cleanup-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".cmd");
                    string scriptContent = BuildCleanupScript(activeDeferred.Count, hasDedicatedCleanupDir);
                    File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(false));

                    string cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                    if (!File.Exists(cmdPath)) cmdPath = "cmd.exe";

                    var psi = new ProcessStartInfo {
                        FileName = cmdPath,
                        Arguments = "/d /c \"" + scriptPath + "\"",
                        WorkingDirectory = Environment.SystemDirectory,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        UseShellExecute = false
                    };

                    // Clear any inherited HMT_* cleanup variables to prevent leakage
                    var keysToRemove = new List<string>();
                    foreach (string key in psi.EnvironmentVariables.Keys) {
                        if (key != null && (
                            string.Equals(key, "HMT_EXE_PATH", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_EXT_DIR_1", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_EXT_DIR_2", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_PROGDATA_BASE", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_LOCAL_BASE", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_CLEANUP_DIR", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_IMMEDIATE_EXT_1", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "HMT_IMMEDIATE_EXT_2", StringComparison.OrdinalIgnoreCase) ||
                            key.StartsWith("HMT_WAIT_", StringComparison.OrdinalIgnoreCase))) {
                            keysToRemove.Add(key);
                        }
                    }
                    foreach (string key in keysToRemove) {
                        psi.EnvironmentVariables.Remove(key);
                    }

                    if (!string.IsNullOrEmpty(exePath)) {
                        psi.EnvironmentVariables["HMT_EXE_PATH"] = exePath;
                    }
                    psi.EnvironmentVariables["HMT_EXT_DIR_1"] = progDataExtDir;
                    psi.EnvironmentVariables["HMT_EXT_DIR_2"] = localExtDir;
                    psi.EnvironmentVariables["HMT_PROGDATA_BASE"] = progDataBase;
                    psi.EnvironmentVariables["HMT_LOCAL_BASE"] = hmtLocalDir;
                    if (hasDedicatedCleanupDir) {
                        psi.EnvironmentVariables["HMT_CLEANUP_DIR"] = cleanupDir;
                    }
                    if (!IsPathProtectedByDeferred(progDataExtDir, activeDeferred)) {
                        psi.EnvironmentVariables["HMT_IMMEDIATE_EXT_1"] = progDataExtDir;
                    }
                    if (!IsPathProtectedByDeferred(localExtDir, activeDeferred)) {
                        psi.EnvironmentVariables["HMT_IMMEDIATE_EXT_2"] = localExtDir;
                    }

                    for (int i = 0; i < activeDeferred.Count; i++) {
                        var entry = activeDeferred[i];
                        string dirName = Path.GetFileName(entry.DirectoryPath);
                        string parentDir = Path.GetDirectoryName(entry.DirectoryPath);
                        string delName = dirName + ".cleanup-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        string delPath = string.IsNullOrEmpty(parentDir) ? delName : Path.Combine(parentDir, delName);

                        psi.EnvironmentVariables["HMT_WAIT_PID_" + i.ToString(CultureInfo.InvariantCulture)] = entry.Pid.ToString(CultureInfo.InvariantCulture);
                        psi.EnvironmentVariables["HMT_WAIT_IMG_" + i.ToString(CultureInfo.InvariantCulture)] = entry.ImageName ?? string.Empty;
                        psi.EnvironmentVariables["HMT_WAIT_DIR_" + i.ToString(CultureInfo.InvariantCulture)] = entry.DirectoryPath;
                        psi.EnvironmentVariables["HMT_WAIT_DEL_NAME_" + i.ToString(CultureInfo.InvariantCulture)] = delName;
                        psi.EnvironmentVariables["HMT_WAIT_DEL_" + i.ToString(CultureInfo.InvariantCulture)] = delPath;
                    }

                    var proc = Process.Start(psi);
                    if (proc != null) {
                        try { proc.Dispose(); } catch { }
                    }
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
