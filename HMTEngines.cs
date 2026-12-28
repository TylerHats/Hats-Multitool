using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace HMT.Engines {
    // --- Security Staging Paths & Helpers ---
    public static class HmtSecurityPaths {
        public static bool IsProcessElevated() {
            try {
                using (var id = WindowsIdentity.GetCurrent()) {
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            } catch {
                return false;
            }
        }

        private static bool IsReparsePoint(string path) {
            try {
                return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            } catch {
                return false;
            }
        }

        private static void HardenAdminDirectory(string path) {
            if (IsReparsePoint(path)) {
                throw new UnauthorizedAccessException("Refusing to stage files inside a reparse point directory: " + path);
            }
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            ds.AddAccessRule(new FileSystemAccessRule(
                adminSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            Directory.SetAccessControl(path, ds);
        }

        public static string GetAdminStagingDir(string subfolder) {
            string cleanSub = Regex.Replace(subfolder ?? "Temp", @"[^A-Za-z0-9_\-]", "");
            if (string.IsNullOrEmpty(cleanSub)) cleanSub = "Temp";

            if (IsProcessElevated()) {
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrWhiteSpace(progData)) progData = @"C:\ProgramData";
                string baseDir = Path.Combine(progData, "HatsMultitool");
                string targetDir = Path.Combine(baseDir, cleanSub);
                try {
                    if (!Directory.Exists(baseDir)) Directory.CreateDirectory(baseDir);
                    HardenAdminDirectory(baseDir);
                    if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                    HardenAdminDirectory(targetDir);
                    return targetDir;
                } catch (Exception ex) {
                    Logger.Log("Warning hardening ProgramData staging folder: " + ex.Message, "Warning");
                }
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) localAppData = Path.GetTempPath();
            string fallbackDir = Path.Combine(localAppData, "HMT", cleanSub);
            if (!Directory.Exists(fallbackDir)) Directory.CreateDirectory(fallbackDir);
            return fallbackDir;
        }
    }

    // --- Logging & Notification ---
    public static class Logger {
        public static event Action<string, string> OnLogMessage;

        public static void Log(string message, string level = "Info") {
            try {
                OnLogMessage?.Invoke(message, level);
            } catch { }
            Debug.WriteLine(string.Format("[{0}] [{1}] {2}", DateTime.Now.ToString("HH:mm:ss"), level, message));
        }
    }

    // --- Network Connectivity & Diagnostics Helper ---
    public static class NetworkConnectivityHelper {
        // Reachability probes only (any HTTP status below 500 counts as online); they are not used to compare versions.
        // Tried in order, each with its own timeout, then an ICMP ping fallback.
        private static readonly string[] ConnectivityProbeUrls = new string[] {
            "http://www.msftconnecttest.com/connecttest.txt",
            "https://raw.githubusercontent.com/TylerHats/Hats-Multitool/main/SoftwareCatalog.json",
            "https://github.com/TylerHats/Hats-Multitool/releases/latest"
        };

        public static bool HasActiveNetworkAdapter(out string adapterError) {
            adapterError = null;
            try {
                if (!NetworkInterface.GetIsNetworkAvailable()) {
                    adapterError = "No active network connection detected. Please connect an Ethernet cable or join a Wi-Fi network and try again.";
                    return false;
                }

                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                bool foundUp = false;
                foreach (var ni in interfaces) {
                    if (ni.OperationalStatus == OperationalStatus.Up &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel) {
                        foundUp = true;
                        break;
                    }
                }

                if (!foundUp) {
                    adapterError = "All network adapters are currently disconnected. Please verify your Ethernet or Wi-Fi connection.";
                    return false;
                }
                return true;
            } catch {
                return true;
            }
        }

        public static async Task<Tuple<bool, string>> CheckInternetAccessAsync(int timeoutMs = 4000) {
            string adapterErr;
            if (!HasActiveNetworkAdapter(out adapterErr)) {
                return Tuple.Create(false, adapterErr);
            }

            Exception lastException = null;
            foreach (var probeUrl in ConnectivityProbeUrls) {
                try {
                    using (var cts = new CancellationTokenSource(timeoutMs))
                    using (var client = new HttpClient()) {
                        client.Timeout = TimeSpan.FromMilliseconds(timeoutMs);
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                        using (var req = new HttpRequestMessage(HttpMethod.Get, probeUrl))
                        using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)) {
                            if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 500) {
                                return Tuple.Create(true, string.Empty);
                            }
                        }
                    }
                } catch (Exception ex) {
                    lastException = ex;
                }
            }

            // Fallback ICMP ping test to 1.1.1.1 / 8.8.8.8 to distinguish DNS failure vs total offline
            try {
                using (var ping = new Ping()) {
                    var reply = await ping.SendPingAsync("1.1.1.1", 2000);
                    if (reply != null && reply.Status == IPStatus.Success) {
                        if (lastException != null) {
                            return Tuple.Create(false, "Network is connected to the internet, but DNS resolution or HTTPS traffic is failing: " + FormatNetworkException(lastException));
                        }
                        return Tuple.Create(true, string.Empty);
                    }
                }
            } catch { }

            string detail = lastException != null
                ? FormatNetworkException(lastException)
                : "Unable to reach external internet servers. Please check your gateway, firewall, or proxy settings.";
            return Tuple.Create(false, "No internet access detected. " + detail);
        }

        public static string FormatNetworkException(Exception ex, string contextTarget = null) {
            if (ex == null) return "Unknown network error.";

            string adapterErr;
            if (!HasActiveNetworkAdapter(out adapterErr)) {
                return adapterErr;
            }

            string targetPrefix = string.IsNullOrEmpty(contextTarget) ? "" : ("[" + contextTarget + "] ");

            // Unwrap AggregateException
            while (ex is AggregateException && ex.InnerException != null) {
                ex = ex.InnerException;
            }

            if (ex is TaskCanceledException || ex is OperationCanceledException || ex is System.TimeoutException) {
                return targetPrefix + "The connection timed out while waiting for the remote server to respond.";
            }

            // Walk inner exceptions for SocketException / WebException
            Exception cur = ex;
            SocketException sockEx = null;
            WebException webEx = null;
            while (cur != null) {
                if (sockEx == null && cur is SocketException) sockEx = (SocketException)cur;
                if (webEx == null && cur is WebException) webEx = (WebException)cur;
                cur = cur.InnerException;
            }

            if (sockEx != null) {
                switch (sockEx.SocketErrorCode) {
                    case SocketError.HostNotFound:
                    case SocketError.NoData:
                    case SocketError.TryAgain:
                        return targetPrefix + "DNS resolution failed (could not resolve hostname). Please check your DNS server settings.";
                    case SocketError.TimedOut:
                        return targetPrefix + "Network connection timed out while contacting the remote host.";
                    case SocketError.ConnectionRefused:
                        return targetPrefix + "The remote server actively refused the connection.";
                    case SocketError.ConnectionReset:
                    case SocketError.ConnectionAborted:
                        return targetPrefix + "The network connection was unexpectedly reset or aborted by the remote host or firewall.";
                    case SocketError.NetworkUnreachable:
                    case SocketError.HostUnreachable:
                    case SocketError.NetworkDown:
                        return targetPrefix + "The network or remote host is unreachable. Verify your default gateway and internet routing.";
                }
            }

            if (webEx != null) {
                switch (webEx.Status) {
                    case WebExceptionStatus.NameResolutionFailure:
                        return targetPrefix + "DNS lookup failed: the remote hostname could not be resolved.";
                    case WebExceptionStatus.Timeout:
                        return targetPrefix + "The network request timed out.";
                    case WebExceptionStatus.ConnectFailure:
                        return targetPrefix + "Unable to establish a TCP connection to the remote server.";
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure:
                        return targetPrefix + "SSL/TLS security handshake failed. Verify that the system clock is accurate and HTTPS inspection is not blocking traffic.";
                    case WebExceptionStatus.ProtocolError:
                        var httpResp = webEx.Response as HttpWebResponse;
                        if (httpResp != null) {
                            return string.Format("{0}Remote server returned HTTP {1} ({2}).", targetPrefix, (int)httpResp.StatusCode, httpResp.StatusDescription);
                        }
                        break;
                }
            }

            // Inspect combined exception messages
            var sb = new StringBuilder();
            cur = ex;
            while (cur != null) {
                if (!string.IsNullOrWhiteSpace(cur.Message)) {
                    if (sb.Length > 0) sb.Append(" -> ");
                    sb.Append(cur.Message.Trim());
                }
                cur = cur.InnerException;
            }
            string combined = sb.ToString();

            if (combined.IndexOf("remote name could not be resolved", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("No such host is known", StringComparison.OrdinalIgnoreCase) >= 0) {
                return targetPrefix + "DNS lookup failed: unable to resolve remote server hostname.";
            }
            if (combined.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("secure channel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("certificate", StringComparison.OrdinalIgnoreCase) >= 0) {
                return targetPrefix + "SSL/TLS secure connection failed. Check system date/time or network firewall settings.";
            }
            var mStatus = Regex.Match(combined, @"\b([45]\d\d)\b");
            if (mStatus.Success) {
                string code = mStatus.Groups[1].Value;
                if (code == "404") return targetPrefix + "Remote file or manifest was not found on the server (HTTP 404).";
                if (code == "403") return targetPrefix + "Access to the remote resource was denied (HTTP 403 Forbidden).";
                if (code == "429") return targetPrefix + "Too many requests to the remote server (HTTP 429 Rate Limited).";
                if (code.StartsWith("5")) return targetPrefix + "Remote server encountered an internal error (HTTP " + code + ").";
            }

            return targetPrefix + (string.IsNullOrEmpty(combined) ? ex.Message : combined);
        }
    }

    // --- Time Zone Engine ---
    public static class TimeZoneEngine {
        public static List<string> GetAvailableTimeZones() {
            var list = new List<string>();
            try {
                foreach (var tz in TimeZoneInfo.GetSystemTimeZones()) {
                    list.Add(tz.Id);
                }
            } catch { }
            return list;
        }

        private static readonly Dictionary<string, string> IanaToWindowsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "America/New_York", "Eastern Standard Time" },
            { "America/Detroit", "Eastern Standard Time" },
            { "America/Kentucky/Louisville", "Eastern Standard Time" },
            { "America/Kentucky/Monticello", "Eastern Standard Time" },
            { "America/Indiana/Indianapolis", "Eastern Standard Time" },
            { "America/Indiana/Vincennes", "Eastern Standard Time" },
            { "America/Indiana/Winamac", "Eastern Standard Time" },
            { "America/Indiana/Marengo", "Eastern Standard Time" },
            { "America/Indiana/Petersburg", "Eastern Standard Time" },
            { "America/Indiana/Vevay", "Eastern Standard Time" },
            { "America/Toronto", "Eastern Standard Time" },
            { "America/Montreal", "Eastern Standard Time" },
            { "America/Chicago", "Central Standard Time" },
            { "America/Indiana/Knox", "Central Standard Time" },
            { "America/Indiana/Tell_City", "Central Standard Time" },
            { "America/Menominee", "Central Standard Time" },
            { "America/North_Dakota/Center", "Central Standard Time" },
            { "America/North_Dakota/New_Salem", "Central Standard Time" },
            { "America/North_Dakota/Beulah", "Central Standard Time" },
            { "America/Winnipeg", "Central Standard Time" },
            { "America/Denver", "Mountain Standard Time" },
            { "America/Boise", "Mountain Standard Time" },
            { "America/Edmonton", "Mountain Standard Time" },
            { "America/Phoenix", "US Mountain Standard Time" },
            { "America/Los_Angeles", "Pacific Standard Time" },
            { "America/Vancouver", "Pacific Standard Time" },
            { "America/Tijuana", "Pacific Standard Time" },
            { "America/Anchorage", "Alaskan Standard Time" },
            { "America/Juneau", "Alaskan Standard Time" },
            { "America/Sitka", "Alaskan Standard Time" },
            { "America/Metlakatla", "Alaskan Standard Time" },
            { "America/Nome", "Alaskan Standard Time" },
            { "America/Yakutat", "Alaskan Standard Time" },
            { "America/Honolulu", "Hawaiian Standard Time" },
            { "Europe/London", "GMT Standard Time" },
            { "Europe/Dublin", "GMT Standard Time" },
            { "Europe/Paris", "W. Europe Standard Time" },
            { "Europe/Berlin", "W. Europe Standard Time" },
            { "Europe/Rome", "W. Europe Standard Time" },
            { "Europe/Madrid", "W. Europe Standard Time" },
            { "Europe/Amsterdam", "W. Europe Standard Time" },
            { "Europe/Brussels", "W. Europe Standard Time" }
        };

        public static string GetCurrentTimeZoneId() {
            try {
                return TimeZoneInfo.Local.Id;
            } catch {
                return "Eastern Standard Time";
            }
        }

        public static async Task<string> DetectTimeZoneFromIpAsync(CancellationToken ct = default(CancellationToken)) {
            try {
                using (var client = new HttpClient()) {
                    client.Timeout = TimeSpan.FromSeconds(2.5);
                    client.DefaultRequestHeaders.Add("User-Agent", "HMT-Client");
                    string json = await client.GetStringAsync("http://ip-api.com/json/?fields=timezone");
                    var match = Regex.Match(json, @"""timezone""\s*:\s*""([^""]+)""");
                    if (match.Success) {
                        string iana = match.Groups[1].Value.Trim();
                        string winId;
                        if (IanaToWindowsMap.TryGetValue(iana, out winId)) {
                            return winId;
                        }
                        foreach (var tz in TimeZoneInfo.GetSystemTimeZones()) {
                            if (tz.Id.Equals(iana, StringComparison.OrdinalIgnoreCase)) {
                                return tz.Id;
                            }
                        }
                    }
                }
            } catch { }
            return null;
        }

        public static void SetTimeZone(string timeZoneId) {
            try {
                if (string.IsNullOrWhiteSpace(timeZoneId)) {
                    Logger.Log("Rejected empty time zone identifier.", "Warning");
                    return;
                }
                string cleanId = timeZoneId.Trim();
                string matchedId = null;
                foreach (var tz in TimeZoneInfo.GetSystemTimeZones()) {
                    if (string.Equals(tz.Id, cleanId, StringComparison.OrdinalIgnoreCase)) {
                        matchedId = tz.Id;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(matchedId) || matchedId.IndexOf('"') >= 0) {
                    Logger.Log("Rejected unrecognized time zone identifier: " + cleanId, "Warning");
                    return;
                }
                var psi = new ProcessStartInfo {
                    FileName = "tzutil.exe",
                    Arguments = string.Format("/s \"{0}\"", matchedId),
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psi)) {
                    proc.WaitForExit(5000);
                }
                Logger.Log("Set Time Zone to: " + matchedId, "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to set time zone: " + ex.Message, "Error");
            }
        }

        public static void ConfigureNtpAndSync() {
            try {
                using (var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\W32Time\Parameters")) {
                    if (key != null) {
                        key.SetValue("NtpServer", "pool.ntp.org,0x1 time.windows.com,0x1", RegistryValueKind.String);
                        key.SetValue("Type", "NTP", RegistryValueKind.String);
                    }
                }

                try {
                    using (var sc = new ServiceController("W32Time")) {
                        if (sc.Status != ServiceControllerStatus.Running) {
                            sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                        }
                    }
                } catch { }

                var psi = new ProcessStartInfo {
                    FileName = "w32tm.exe",
                    Arguments = "/resync /nowait",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psi)) {
                    proc.WaitForExit(4000);
                }
                Logger.Log("Configured NTP servers and initiated clock sync.", "Success");
            } catch (Exception ex) {
                Logger.Log("NTP sync failed: " + ex.Message, "Warning");
            }
        }
    }

    // --- Local Accounts Engine ---
    public class PasswordPolicy {
        public int MinLength { get; set; }
        public bool ComplexityRequired { get; set; }
        public int PasswordHistory { get; set; }
        public int MaxPasswordAgeDays { get; set; }

        public bool HasPolicy {
            get { return MinLength > 0 || ComplexityRequired || PasswordHistory > 0; }
        }

        public string GetDescription() {
            if (!HasPolicy) {
                return "Enforced Password Policy: None (No restrictions)";
            }
            var parts = new List<string>();
            if (MinLength > 0) parts.Add(string.Format("Min Length: {0} chars", MinLength));
            if (ComplexityRequired) parts.Add("Complexity Required (Upper, Lower, Digits/Symbols)");
            if (PasswordHistory > 0) parts.Add(string.Format("History: {0} remembered", PasswordHistory));
            return "Enforced Policy: " + string.Join(" • ", parts.ToArray());
        }
    }

    public static class AccountEngine {
        public static PasswordPolicy GetPasswordPolicy() {
            var policy = new PasswordPolicy();
            try {
                var psi = new ProcessStartInfo {
                    FileName = "net.exe",
                    Arguments = "accounts",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psi)) {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    var matchLen = Regex.Match(output, @"Minimum password length\s+(\d+)", RegexOptions.IgnoreCase);
                    if (matchLen.Success) {
                        int len;
                        if (int.TryParse(matchLen.Groups[1].Value, out len)) policy.MinLength = len;
                    }
                    var matchHist = Regex.Match(output, @"Length of password history maintained\s+(\d+)", RegexOptions.IgnoreCase);
                    if (matchHist.Success) {
                        int hist;
                        if (int.TryParse(matchHist.Groups[1].Value, out hist)) policy.PasswordHistory = hist;
                    }
                    var matchAge = Regex.Match(output, @"Maximum password age\s*\(days\)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                    if (matchAge.Success) {
                        int age;
                        if (int.TryParse(matchAge.Groups[1].Value, out age)) policy.MaxPasswordAgeDays = age;
                    }
                }
            } catch { }

            // Inspect local security policy for complexity
            try {
                string tmpCfg = Path.Combine(HmtSecurityPaths.GetAdminStagingDir("SecPol"), "hmt_secpol_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".inf");
                var psiSec = new ProcessStartInfo {
                    FileName = "secedit.exe",
                    Arguments = string.Format("/export /cfg \"{0}\" /areas SECURITYPOLICY", tmpCfg),
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psiSec)) {
                    proc.WaitForExit(3000);
                }
                if (File.Exists(tmpCfg)) {
                    string cfgText = File.ReadAllText(tmpCfg);
                    try { File.Delete(tmpCfg); } catch { }

                    var mComp = Regex.Match(cfgText, @"PasswordComplexity\s*=\s*([01])", RegexOptions.IgnoreCase);
                    if (mComp.Success && mComp.Groups[1].Value == "1") {
                        policy.ComplexityRequired = true;
                    }
                    if (policy.MinLength <= 0) {
                        var mLen = Regex.Match(cfgText, @"MinimumPasswordLength\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                        if (mLen.Success) {
                            int l;
                            if (int.TryParse(mLen.Groups[1].Value, out l)) policy.MinLength = l;
                        }
                    }
                }
            } catch { }

            return policy;
        }

        public static int GetMinimumPasswordLength() {
            return GetPasswordPolicy().MinLength;
        }

        public static void GetLocalUsersAndAdmins(out HashSet<string> existingUsers, out HashSet<string> adminUsers) {
            existingUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            adminUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try {
                var psiUsers = new ProcessStartInfo {
                    FileName = "net.exe",
                    Arguments = "user",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psiUsers)) {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(3000);
                    bool inBody = false;
                    var lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var rawLine in lines) {
                        string line = rawLine.Trim();
                        if (line.StartsWith("---")) {
                            inBody = true;
                            continue;
                        }
                        if (!inBody) continue;
                        if (line.StartsWith("The command completed", StringComparison.OrdinalIgnoreCase)) break;

                        // net.exe user prints in 25-character columns
                        var parts = Regex.Split(rawLine, @"\s{2,}");
                        foreach (var p in parts) {
                            string u = p.Trim();
                            if (!string.IsNullOrEmpty(u)) {
                                existingUsers.Add(u);
                            }
                        }
                    }
                }
            } catch { }

            try {
                var psiAdmins = new ProcessStartInfo {
                    FileName = "net.exe",
                    Arguments = "localgroup Administrators",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psiAdmins)) {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(3000);
                    bool inBody = false;
                    var lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var rawLine in lines) {
                        string line = rawLine.Trim();
                        if (line.StartsWith("---")) {
                            inBody = true;
                            continue;
                        }
                        if (!inBody) continue;
                        if (line.StartsWith("The command completed", StringComparison.OrdinalIgnoreCase)) break;

                        adminUsers.Add(line);
                        int slashIdx = line.LastIndexOf('\\');
                        if (slashIdx >= 0 && slashIdx + 1 < line.Length) {
                            string shortName = line.Substring(slashIdx + 1).Trim();
                            if (!string.IsNullOrEmpty(shortName)) {
                                adminUsers.Add(shortName);
                                existingUsers.Add(shortName);
                            }
                        }
                    }
                }
            } catch { }
        }

        private static readonly char[] ForbiddenUsernameChars = new char[] {
            '"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>'
        };

        public static bool IsValidLocalUsername(string username, out string validationError) {
            validationError = string.Empty;
            if (string.IsNullOrWhiteSpace(username)) {
                validationError = "Username cannot be empty.";
                return false;
            }
            string trimmed = username.Trim();
            if (trimmed.Length > 20) {
                validationError = "Windows local usernames cannot exceed 20 characters.";
                return false;
            }
            foreach (char c in trimmed) {
                if (c < 0x20 || c == 0x7F) {
                    validationError = "Username contains invalid control characters.";
                    return false;
                }
                if (Array.IndexOf(ForbiddenUsernameChars, c) >= 0) {
                    validationError = string.Format("Username cannot contain '{0}'.", c);
                    return false;
                }
            }
            if (trimmed.Trim('.', ' ').Length == 0) {
                validationError = "Username cannot consist solely of periods and spaces.";
                return false;
            }
            return true;
        }

        private static bool IsValidPasswordInput(string password, out string validationError) {
            validationError = string.Empty;
            if (password == null) return true;
            foreach (char c in password) {
                if (c == '\0' || c == '\r' || c == '\n') {
                    validationError = "Password cannot contain null or line-break characters.";
                    return false;
                }
            }
            return true;
        }

        private static string ResolveAdministratorsGroupName() {
            try {
                var sid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                string ntName = sid.Translate(typeof(NTAccount)).Value;
                int slash = ntName.LastIndexOf('\\');
                return slash >= 0 && slash + 1 < ntName.Length ? ntName.Substring(slash + 1) : ntName;
            } catch {
                return "Administrators";
            }
        }

        private static string FormatNetApiError(int code) {
            switch (code) {
                case 5: return "Access is denied. Run Hat's Multitool as Administrator.";
                case 2202: return "The specified user name or group name is invalid.";
                case 2221: return "The user account could not be found.";
                case 2224: return "The user account already exists.";
                case 2245: return "The password does not meet system length, complexity, or history requirements.";
                default:
                    try {
                        string msg = new Win32Exception(code).Message;
                        if (!string.IsNullOrWhiteSpace(msg)) return msg;
                    } catch { }
                    return string.Format("Windows account operation failed (error {0}).", code);
            }
        }

        private static class NetApi32 {
            public const int NERR_Success = 0;
            public const int ERROR_MEMBER_NOT_IN_ALIAS = 1377;
            public const int ERROR_MEMBER_IN_ALIAS = 1378;
            public const uint USER_PRIV_USER = 1;
            public const uint UF_SCRIPT = 0x0001;
            public const uint UF_NORMAL_ACCOUNT = 0x0200;
            public const uint UF_DONT_EXPIRE_PASSWD = 0x10000;
            public const uint LG_INCLUDE_INDIRECT = 0x0001;
            public const uint MAX_PREFERRED_LENGTH = 0xFFFFFFFF;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct USER_INFO_1 {
                public string usri1_name;
                public string usri1_password;
                public uint usri1_password_age;
                public uint usri1_priv;
                public string usri1_home_dir;
                public string usri1_comment;
                public uint usri1_flags;
                public string usri1_script_path;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct USER_INFO_1003 {
                public string usri1003_password;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct USER_INFO_1008 {
                public uint usri1008_flags;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct LOCALGROUP_USERS_INFO_0 {
                public string lgrui0_name;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct LOCALGROUP_MEMBERS_INFO_3 {
                public string lgrmi3_domainandname;
            }

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetUserAdd(string servername, uint level, ref USER_INFO_1 buf, out uint parm_err);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetUserGetInfo(string servername, string username, uint level, out IntPtr bufptr);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetUserSetInfo(string servername, string username, uint level, ref USER_INFO_1003 buf, out uint parm_err);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetUserSetInfo(string servername, string username, uint level, ref USER_INFO_1008 buf, out uint parm_err);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetUserGetLocalGroups(string servername, string username, uint level, uint flags, out IntPtr bufptr, uint prefmaxlen, out uint entriesread, out uint totalentries);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetLocalGroupAddMembers(string servername, string groupname, uint level, ref LOCALGROUP_MEMBERS_INFO_3 buf, uint totalentries);

            [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
            public static extern int NetLocalGroupDelMembers(string servername, string groupname, uint level, ref LOCALGROUP_MEMBERS_INFO_3 buf, uint totalentries);

            [DllImport("netapi32.dll")]
            public static extern int NetApiBufferFree(IntPtr Buffer);
        }

        public static void QuerySingleUserAccountStatus(string username, out bool exists, out bool isAdmin) {
            exists = false;
            isAdmin = false;
            string err;
            if (!IsValidLocalUsername(username, out err)) return;
            string cleanUser = username.Trim();

            IntPtr userBuf = IntPtr.Zero;
            try {
                int rc = NetApi32.NetUserGetInfo(null, cleanUser, 1, out userBuf);
                if (rc != NetApi32.NERR_Success || userBuf == IntPtr.Zero) return;
                exists = true;
            } catch {
                return;
            } finally {
                if (userBuf != IntPtr.Zero) NetApi32.NetApiBufferFree(userBuf);
            }

            IntPtr grpBuf = IntPtr.Zero;
            try {
                uint read, total;
                int rcGrp = NetApi32.NetUserGetLocalGroups(null, cleanUser, 0, NetApi32.LG_INCLUDE_INDIRECT, out grpBuf, NetApi32.MAX_PREFERRED_LENGTH, out read, out total);
                if (rcGrp == NetApi32.NERR_Success && grpBuf != IntPtr.Zero && read > 0) {
                    string adminGroup = ResolveAdministratorsGroupName();
                    int elemSize = Marshal.SizeOf(typeof(NetApi32.LOCALGROUP_USERS_INFO_0));
                    for (uint i = 0; i < read; i++) {
                        IntPtr elemPtr = IntPtr.Add(grpBuf, (int)(i * (uint)elemSize));
                        var grp = (NetApi32.LOCALGROUP_USERS_INFO_0)Marshal.PtrToStructure(elemPtr, typeof(NetApi32.LOCALGROUP_USERS_INFO_0));
                        if (!string.IsNullOrEmpty(grp.lgrui0_name) &&
                            (string.Equals(grp.lgrui0_name, adminGroup, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(grp.lgrui0_name, "Administrators", StringComparison.OrdinalIgnoreCase))) {
                            isAdmin = true;
                            break;
                        }
                    }
                }
            } catch {
            } finally {
                if (grpBuf != IntPtr.Zero) NetApi32.NetApiBufferFree(grpBuf);
            }
        }

        public static bool CreateUser(string username, string password, bool isAutoLogin, bool isAdmin, bool isDontExpire, out string errorMessage) {
            errorMessage = "";
            if (!IsValidLocalUsername(username, out errorMessage)) return false;
            if (!IsValidPasswordInput(password, out errorMessage)) return false;

            string cleanUser = username.Trim();
            string cleanPass = password ?? string.Empty;
            try {
                uint flags = NetApi32.UF_SCRIPT | NetApi32.UF_NORMAL_ACCOUNT;
                if (isDontExpire) flags |= NetApi32.UF_DONT_EXPIRE_PASSWD;

                var userInfo = new NetApi32.USER_INFO_1 {
                    usri1_name = cleanUser,
                    usri1_password = cleanPass,
                    usri1_priv = NetApi32.USER_PRIV_USER,
                    usri1_flags = flags
                };

                uint parmErr;
                int rc = NetApi32.NetUserAdd(null, 1, ref userInfo, out parmErr);
                if (rc != NetApi32.NERR_Success) {
                    errorMessage = FormatNetApiError(rc);
                    return false;
                }

                if (isAdmin) {
                    var member = new NetApi32.LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = cleanUser };
                    int rcGrp = NetApi32.NetLocalGroupAddMembers(null, ResolveAdministratorsGroupName(), 3, ref member, 1);
                    if (rcGrp != NetApi32.NERR_Success && rcGrp != NetApi32.ERROR_MEMBER_IN_ALIAS) {
                        Logger.Log("User created, but adding to Administrators group returned: " + FormatNetApiError(rcGrp), "Warning");
                    }
                }

                if (isAutoLogin) {
                    SetAutoLogon(cleanUser, cleanPass);
                }

                Logger.Log("Successfully created user: " + cleanUser, "Success");
                return true;
            } catch (Exception ex) {
                errorMessage = ex.Message;
                Logger.Log("User creation failed: " + ex.Message, "Error");
                return false;
            }
        }

        public static bool CreateUser(string username, string password, bool isAutoLogin, bool isAdmin, bool isDontExpire) {
            string err;
            return CreateUser(username, password, isAutoLogin, isAdmin, isDontExpire, out err);
        }

        public static bool ModifyUser(string username, string password, bool updatePassword, bool isAutoLogin, bool addToAdmin, bool removeFromAdmin, bool isDontExpire, out string errorMessage) {
            errorMessage = "";
            if (!IsValidLocalUsername(username, out errorMessage)) return false;
            if ((updatePassword || isAutoLogin) && !IsValidPasswordInput(password, out errorMessage)) return false;

            string cleanUser = username.Trim();
            string cleanPass = password ?? string.Empty;
            try {
                if (updatePassword) {
                    var passInfo = new NetApi32.USER_INFO_1003 { usri1003_password = cleanPass };
                    uint parmErr;
                    int rc = NetApi32.NetUserSetInfo(null, cleanUser, 1003, ref passInfo, out parmErr);
                    if (rc != NetApi32.NERR_Success) {
                        errorMessage = FormatNetApiError(rc);
                        return false;
                    }
                }

                if (addToAdmin) {
                    var member = new NetApi32.LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = cleanUser };
                    int rcGrp = NetApi32.NetLocalGroupAddMembers(null, ResolveAdministratorsGroupName(), 3, ref member, 1);
                    if (rcGrp != NetApi32.NERR_Success && rcGrp != NetApi32.ERROR_MEMBER_IN_ALIAS && !updatePassword) {
                        errorMessage = FormatNetApiError(rcGrp);
                        return false;
                    }
                } else if (removeFromAdmin) {
                    var member = new NetApi32.LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = cleanUser };
                    int rcGrp = NetApi32.NetLocalGroupDelMembers(null, ResolveAdministratorsGroupName(), 3, ref member, 1);
                    if (rcGrp != NetApi32.NERR_Success && rcGrp != NetApi32.ERROR_MEMBER_NOT_IN_ALIAS && !updatePassword) {
                        errorMessage = FormatNetApiError(rcGrp);
                        return false;
                    }
                }

                if (isDontExpire) {
                    IntPtr userBuf = IntPtr.Zero;
                    try {
                        int rcGet = NetApi32.NetUserGetInfo(null, cleanUser, 1, out userBuf);
                        if (rcGet == NetApi32.NERR_Success && userBuf != IntPtr.Zero) {
                            var info1 = (NetApi32.USER_INFO_1)Marshal.PtrToStructure(userBuf, typeof(NetApi32.USER_INFO_1));
                            var flagInfo = new NetApi32.USER_INFO_1008 {
                                usri1008_flags = info1.usri1_flags | NetApi32.UF_DONT_EXPIRE_PASSWD
                            };
                            uint parmErr;
                            NetApi32.NetUserSetInfo(null, cleanUser, 1008, ref flagInfo, out parmErr);
                        }
                    } finally {
                        if (userBuf != IntPtr.Zero) NetApi32.NetApiBufferFree(userBuf);
                    }
                }

                if (isAutoLogin) {
                    SetAutoLogon(cleanUser, cleanPass);
                }

                Logger.Log("Successfully modified user: " + cleanUser, "Success");
                return true;
            } catch (Exception ex) {
                errorMessage = ex.Message;
                Logger.Log("Account modification failed: " + ex.Message, "Error");
                return false;
            }
        }

        public static bool UpdateUserPassword(string username, string password, bool isAutoLogin, bool isAdmin, bool isDontExpire, out string errorMessage) {
            return ModifyUser(username, password, true, isAutoLogin, isAdmin, false, isDontExpire, out errorMessage);
        }

        public static bool UpdateUserPassword(string username, string password, bool isAutoLogin, bool isAdmin, bool isDontExpire) {
            string err;
            return UpdateUserPassword(username, password, isAutoLogin, isAdmin, isDontExpire, out err);
        }

        private static void SetAutoLogon(string username, string password) {
            try {
                using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon")) {
                    if (key != null) {
                        key.SetValue("AutoAdminLogon", "1", RegistryValueKind.String);
                        key.SetValue("DefaultUserName", (username ?? "").Trim(), RegistryValueKind.String);
                        key.SetValue("DefaultPassword", password ?? "", RegistryValueKind.String);
                    }
                }
            } catch { }
        }
    }

    // --- System Properties Engine ---
    public static class SystemPropertiesEngine {
        public static string GetCurrentComputerName() {
            return Environment.MachineName;
        }

        public static string GetSerialNumber() {
            try {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", false)) {
                    if (key != null) {
                        string sysSerial = (key.GetValue("SystemSerialNumber") as string)?.Trim();
                        if (!string.IsNullOrEmpty(sysSerial) &&
                            !sysSerial.Equals("System Serial Number", StringComparison.OrdinalIgnoreCase) &&
                            !sysSerial.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) &&
                            !sysSerial.Equals("Default string", StringComparison.OrdinalIgnoreCase)) {
                            return sysSerial;
                        }
                        string boardSerial = (key.GetValue("BaseBoardSerialNumber") as string)?.Trim();
                        if (!string.IsNullOrEmpty(boardSerial) &&
                            !boardSerial.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) &&
                            !boardSerial.Equals("Default string", StringComparison.OrdinalIgnoreCase)) {
                            return boardSerial;
                        }
                    }
                }
            } catch { }

            try {
                using (var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_SystemEnclosure")) {
                    foreach (ManagementObject obj in searcher.Get()) {
                        string serial = obj["SerialNumber"]?.ToString();
                        if (!string.IsNullOrEmpty(serial)) return serial.Trim();
                    }
                }
            } catch { }
            return "Unknown";
        }

        public static string GetWindowsEdition() {
            try {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false)) {
                    if (key != null) {
                        string editionId = key.GetValue("EditionID") as string;
                        string productName = key.GetValue("ProductName") as string;
                        if (!string.IsNullOrEmpty(productName)) {
                            return productName.Trim();
                        }
                        if (!string.IsNullOrEmpty(editionId)) {
                            return "Windows " + editionId.Trim();
                        }
                    }
                }
            } catch { }
            return "Windows";
        }

        public static bool IsDomainJoined(out string domainName) {
            domainName = string.Empty;
            try {
                string ipDomain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
                if (!string.IsNullOrWhiteSpace(ipDomain)) {
                    domainName = ipDomain.Trim();
                    return true;
                }
            } catch { }

            try {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", false)) {
                    if (key != null) {
                        string regDomain = (key.GetValue("Domain") as string)?.Trim();
                        if (!string.IsNullOrEmpty(regDomain)) {
                            domainName = regDomain;
                            return true;
                        }
                    }
                }
            } catch { }
            return false;
        }

        public static bool IsValidComputerName(string name) {
            if (string.IsNullOrWhiteSpace(name)) return false;
            return Regex.IsMatch(name, @"^(?!\d+$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,13}[A-Za-z0-9])?$");
        }

        public static bool RenameComputer(string newName) {
            try {
                using (var obj = new ManagementObject(string.Format("Win32_ComputerSystem.Name='{0}'", Environment.MachineName))) {
                    var inParams = obj.GetMethodParameters("Rename");
                    inParams["Name"] = newName;
                    var outParams = obj.InvokeMethod("Rename", inParams, null);
                    uint ret = (uint)(outParams["ReturnValue"] ?? 1);
                    return ret == 0;
                }
            } catch (Exception ex) {
                Logger.Log("Failed to rename computer: " + ex.Message, "Error");
                return false;
            }
        }

        public static bool JoinDomain(string domainName) {
            string err;
            return JoinDomain(domainName, out err);
        }

        private static readonly Regex ValidDomainRegex = new Regex(
            @"^[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*$",
            RegexOptions.CultureInvariant);

        public static bool IsValidDomainName(string domainName) {
            if (string.IsNullOrWhiteSpace(domainName)) return false;
            string trimmed = domainName.Trim();
            return trimmed.Length <= 253 && ValidDomainRegex.IsMatch(trimmed);
        }

        public static bool JoinDomain(string domainName, out string errorMessage) {
            errorMessage = string.Empty;
            string cleanDomain = (domainName ?? string.Empty).Trim();
            if (!IsValidDomainName(cleanDomain)) {
                errorMessage = "Invalid domain name format.";
                Logger.Log("Rejected invalid domain name input: " + cleanDomain, "Warning");
                return false;
            }
            try {
                string escapedDomain = cleanDomain.Replace("'", "''");
                string psCommand = string.Format(
                    "$ErrorActionPreference = 'Stop'; " +
                    "try {{ " +
                    "    Write-Host 'Attempting to join domain: {0}...' -ForegroundColor Cyan; " +
                    "    Add-Computer -DomainName '{0}' -Credential (Get-Credential) -Restart:$false -Verbose; " +
                    "    Write-Host 'Successfully joined domain {0}!' -ForegroundColor Green; " +
                    "    Start-Sleep -Seconds 2; " +
                    "    exit 0; " +
                    "}} catch {{ " +
                    "    Write-Host ('Domain join failed: ' + $_.Exception.Message) -ForegroundColor Red; " +
                    "    Write-Host 'Press any key to continue...'; " +
                    "    [Console]::ReadKey() | Out-Null; " +
                    "    exit 1; " +
                    "}}", escapedDomain);

                string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommand));
                var psi = new ProcessStartInfo {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -EncodedCommand " + encodedCommand,
                    UseShellExecute = true
                };
                using (var proc = Process.Start(psi)) {
                    if (proc != null) {
                        proc.WaitForExit();
                        bool success = (proc.ExitCode == 0);
                        if (success) {
                            Logger.Log("Joined domain successfully: " + cleanDomain, "Success");
                        } else {
                            errorMessage = "Domain join was cancelled or failed.";
                            Logger.Log("Domain join failed or cancelled for: " + cleanDomain, "Warning");
                        }
                        return success;
                    }
                }
            } catch (Exception ex) {
                errorMessage = ex.Message;
                Logger.Log("Failed to join domain: " + ex.Message, "Error");
                return false;
            }
            return false;
        }

        public static void OpenWorkplaceSettings() {
            try {
                Process.Start(new ProcessStartInfo {
                    FileName = "ms-settings:workplace",
                    UseShellExecute = true
                });
            } catch { }
        }

        public static void UpgradeToProEdition(string productKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T") {
            try {
                string cleanKey = string.IsNullOrWhiteSpace(productKey) ? "VK7JG-NPHTM-C97JM-9MPGT-3V66T" : productKey.Trim().ToUpperInvariant();
                if (!Regex.IsMatch(cleanKey, @"^[A-Z0-9]{5}(-[A-Z0-9]{5}){4}$")) {
                    Logger.Log("Rejected invalid Windows product key format.", "Warning");
                    return;
                }
                var psiDism = new ProcessStartInfo {
                    FileName = "dism.exe",
                    Arguments = string.Format("/Online /Set-Edition:Professional /ProductKey:{0} /NoRestart /AcceptEula", cleanKey),
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psiDism)) {
                    proc.WaitForExit(15000);
                    if (proc.ExitCode != 0) {
                        var psiPk = new ProcessStartInfo {
                            FileName = "changepk.exe",
                            Arguments = "/ProductKey " + cleanKey,
                            UseShellExecute = true
                        };
                        Process.Start(psiPk);
                    }
                }
            } catch (Exception ex) {
                Logger.Log("Failed to start edition upgrade: " + ex.Message, "Error");
            }
        }
    }

    // --- Setup Options Engine ---
    public static class SetupOptionsEngine {
        public static void SetNumLockOn() {
            try {
                // In Windows 10 and 11, InitialKeyboardIndicators must be set to 2147483650 (0x80000002).
                // Setting 2147483650 on .DEFAULT configures NumLock ON for both the logon screen and newly initialized user profiles.
                using (var key = Registry.Users.CreateSubKey(@".DEFAULT\Control Panel\Keyboard")) {
                    if (key != null) key.SetValue("InitialKeyboardIndicators", "2147483650", RegistryValueKind.String);
                }

                using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard")) {
                    if (key != null) key.SetValue("InitialKeyboardIndicators", "2147483650", RegistryValueKind.String);
                }

                Logger.Log("Configured NumLock on boot and default profile indicators (2147483650).", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to set NumLock: " + ex.Message, "Warning");
            }
        }

        public static void SetClassicWin11ContextMenu() {
            try {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32")) {
                    if (key != null) key.SetValue("", "", RegistryValueKind.String);
                }
                Logger.Log("Enabled classic Windows 11 context menu.", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to set classic context menu: " + ex.Message, "Warning");
            }
        }

        public static void DisableHelloPinReminder() {
            try {
                using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System")) {
                    if (key != null) key.SetValue("DisablePostLogonProvisioning", 1, RegistryValueKind.DWord);
                }
                Logger.Log("Disabled Hello PIN setup reminder.", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to disable PIN reminder: " + ex.Message, "Warning");
            }
        }

        public static void DisableAspmPowerSaving() {
            try {
                var psi = new ProcessStartInfo {
                    FileName = "powercfg.exe",
                    Arguments = "/setacvalueindex scheme_current sub_pci express 0",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psi)) {
                    proc.WaitForExit();
                }
                var psiActive = new ProcessStartInfo {
                    FileName = "powercfg.exe",
                    Arguments = "/setactive scheme_current",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psiActive)) {
                    proc.WaitForExit();
                }
                Logger.Log("Disabled PCIe ASPM power saving.", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to disable ASPM: " + ex.Message, "Warning");
            }
        }

        public static void DisableStickyKeysPrompt() {
            try {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Accessibility\StickyKeys")) {
                    if (key != null) key.SetValue("Flags", "506", RegistryValueKind.String);
                }
                Logger.Log("Disabled Sticky Keys keyboard shortcut prompt.", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to disable sticky keys: " + ex.Message, "Warning");
            }
        }

        public static void EnableHibernation() {
            try {
                var psi = new ProcessStartInfo {
                    FileName = "powercfg.exe",
                    Arguments = "/hibernate on",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psi)) {
                    proc.WaitForExit();
                }

                // Explicitly enable the Hibernate option in the Windows Start / Power menu
                try {
                    using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings")) {
                        if (key != null) key.SetValue("ShowHibernateOption", 1, RegistryValueKind.DWord);
                    }
                } catch { }
                try {
                    using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings")) {
                        if (key != null) key.SetValue("ShowHibernateOption", 1, RegistryValueKind.DWord);
                    }
                } catch { }
                try {
                    using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Explorer")) {
                        if (key != null) key.SetValue("ShowHibernateOption", 1, RegistryValueKind.DWord);
                    }
                } catch { }
                try {
                    using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Microsoft\Windows\Explorer")) {
                        if (key != null) key.SetValue("ShowHibernateOption", 1, RegistryValueKind.DWord);
                    }
                } catch { }
                try {
                    using (var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Power")) {
                        if (key != null) key.SetValue("HibernateEnabled", 1, RegistryValueKind.DWord);
                    }
                } catch { }

                Logger.Log("Enabled Windows Hibernation and added Hibernate to Power menu.", "Success");
            } catch (Exception ex) {
                Logger.Log("Failed to enable hibernation: " + ex.Message, "Warning");
            }
        }

        public static void ApplyOption(string tag) {
            switch (tag) {
                case "numlock":
                    SetNumLockOn();
                    break;
                case "classic_context":
                    SetClassicWin11ContextMenu();
                    break;
                case "disable_pin":
                    DisableHelloPinReminder();
                    break;
                case "disable_aspm":
                    DisableAspmPowerSaving();
                    break;
                case "disable_sticky":
                    DisableStickyKeysPrompt();
                    break;
                case "enable_hibernation":
                    EnableHibernation();
                    break;
            }
        }
    }

    // --- Bloat Cleanup Engine ---
    public class BloatProgressInfo {
        public string Status { get; set; }
        public string Detail { get; set; }
        public int ProgressPercentage { get; set; }
    }

    public static class BloatCleanupEngine {
        private static readonly string[] BloatApps = new string[] {
            "Spotify", "TikTok", "Disney", "Clipchamp", "McAfee", "Norton", "Instagram",
            "Facebook", "PrimeVideo", "Netflix", "LinkedIn", "Twitter", "Pandora",
            "CandyCrush", "Dolby", "Dropbox", "Grammarly", "Evernote", "WhatsApp",
            "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.GetHelp", "Microsoft.Getstarted",
            "Microsoft.MicrosoftSolitaireCollection", "Microsoft.People", "Microsoft.PowerAutomateDesktop",
            "Microsoft.Todos", "Microsoft.YourPhone", "Microsoft.ZuneVideo", "Microsoft.ZuneMusic"
        };

        public static async Task ExecuteBloatCleanupAsync(IProgress<BloatProgressInfo> progress) {
            await Task.Run(() => {
                try {
                    progress?.Report(new BloatProgressInfo {
                        Status = "Starting Bloatware Removal...",
                        Detail = "Scanning installed AppX packages across all users...",
                        ProgressPercentage = 5
                    });

                    // 1. Unified Batch AppX Package Removal
                    string appListLiteral = string.Join("','", BloatApps);
                    string psBatchScript = string.Format(@"$ErrorActionPreference = 'SilentlyContinue'; $bloat = @('{0}'); $packages = Get-AppxPackage -AllUsers; $provisioned = Get-AppxProvisionedPackage -Online; $i = 0; foreach ($app in $bloat) {{ $i++; [Console]::WriteLine(""PROGRESS:$i:$app""); $pkgs = $packages | Where-Object {{ $_.Name -like ""*$app*"" }}; if ($pkgs) {{ $pkgs | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue; }} $prov = $provisioned | Where-Object {{ $_.DisplayName -like ""*$app*"" -or $_.PackageName -like ""*$app*"" }}; if ($prov) {{ foreach ($p in $prov) {{ Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction SilentlyContinue | Out-Null; }} }} }}", appListLiteral);

                    var psi = new ProcessStartInfo {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -NonInteractive -Command \"" + psBatchScript + "\"",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true
                    };

                    using (var proc = Process.Start(psi)) {
                        string line;
                        while ((line = proc.StandardOutput.ReadLine()) != null) {
                            if (line.StartsWith("PROGRESS:")) {
                                var parts = line.Split(new char[] { ':' });
                                if (parts.Length >= 3) {
                                    int idx;
                                    int.TryParse(parts[1], out idx);
                                    string name = parts[2];
                                    progress?.Report(new BloatProgressInfo {
                                        Status = "Removing AppX Bloatware...",
                                        Detail = string.Format("Cleaning {0} ({1}/{2})...", name, idx, BloatApps.Length),
                                        ProgressPercentage = 5 + (int)((idx * 65.0) / BloatApps.Length)
                                    });
                                }
                            }
                        }
                        proc.WaitForExit(30000);
                    }

                    // 2. Disable Telemetry Services
                    progress?.Report(new BloatProgressInfo {
                        Status = "Optimizing Services...",
                        Detail = "Disabling telemetry and diagnostic tracking services...",
                        ProgressPercentage = 75
                    });

                    string[] services = new string[] { "DiagTrack", "dmwappushservice" };
                    foreach (var s in services) {
                        try {
                            using (var sc = new ServiceController(s)) {
                                if (sc.Status == ServiceControllerStatus.Running) sc.Stop();
                            }
                        } catch { }
                        try {
                            using (var svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s, true)) {
                                if (svcKey != null) {
                                    svcKey.SetValue("Start", 4, RegistryValueKind.DWord);
                                }
                            }
                        } catch { }
                    }

                    // 3. Apply Registry Policies (Telemetry, Bing Search, Consumer Features, Advertising ID)
                    progress?.Report(new BloatProgressInfo {
                        Status = "Applying Privacy & Search Policies...",
                        Detail = "Disabling telemetry, Bing web search, and consumer suggestions...",
                        ProgressPercentage = 90
                    });

                    try {
                        // System-wide Telemetry
                        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection")) {
                            if (key != null) key.SetValue("AllowTelemetry", 0, RegistryValueKind.DWord);
                        }
                        // Consumer Features
                        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent")) {
                            if (key != null) {
                                key.SetValue("DisableWindowsConsumerFeatures", 1, RegistryValueKind.DWord);
                                key.SetValue("DisableCloudOptimizedContent", 1, RegistryValueKind.DWord);
                            }
                        }
                        // Explorer & Windows Search
                        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Explorer")) {
                            if (key != null) key.SetValue("DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                        }
                        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Windows Search")) {
                            if (key != null) {
                                key.SetValue("DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                                key.SetValue("ConnectedSearchUseWeb", 0, RegistryValueKind.DWord);
                                key.SetValue("AllowCortana", 0, RegistryValueKind.DWord);
                            }
                        }
                        // Current User Search & Advertising
                        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Microsoft\Windows\Explorer")) {
                            if (key != null) key.SetValue("DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                        }
                        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Search")) {
                            if (key != null) key.SetValue("BingSearchEnabled", 0, RegistryValueKind.DWord);
                        }
                        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo")) {
                            if (key != null) key.SetValue("Enabled", 0, RegistryValueKind.DWord);
                        }
                        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Privacy")) {
                            if (key != null) key.SetValue("TailoredExperiencesWithDiagnosticDataEnabled", 0, RegistryValueKind.DWord);
                        }
                        // Content Delivery Manager
                        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager")) {
                            if (key != null) {
                                key.SetValue("ContentDeliveryAllowed", 0, RegistryValueKind.DWord);
                                key.SetValue("OemPreInstalledAppsEnabled", 0, RegistryValueKind.DWord);
                                key.SetValue("PreInstalledAppsEnabled", 0, RegistryValueKind.DWord);
                                key.SetValue("SilentInstalledAppsEnabled", 0, RegistryValueKind.DWord);
                                key.SetValue("SubscribedContent-338388Enabled", 0, RegistryValueKind.DWord);
                                key.SetValue("SubscribedContent-338389Enabled", 0, RegistryValueKind.DWord);
                            }
                        }
                    } catch { }

                    progress?.Report(new BloatProgressInfo {
                        Status = "Bloat Cleanup Complete!",
                        Detail = "All selected bloatware, telemetry, and promotional features have been removed.",
                        ProgressPercentage = 100
                    });

                    Thread.Sleep(400);
                } catch (Exception ex) {
                    Logger.Log("Bloat cleanup error: " + ex.Message, "Error");
                }
            });
        }
    }

    // --- Programs & Software Installer Engine ---
    public class SoftwareItem {
        public string Name { get; set; }
        public string Category { get; set; }
        public string WingetID { get; set; }
        public string Type { get; set; } // "Winget", "MSOffice", "MSOutlook"
        public string DetectKeywords { get; set; }
        public string DirectUrl { get; set; }
        public string SilentArgs { get; set; }

        public SoftwareItem(string name, string category, string wingetId, string type = "Winget", string detectKeywords = "", string directUrl = "", string silentArgs = "") {
            Name = name;
            Category = category;
            WingetID = wingetId;
            Type = string.IsNullOrEmpty(type) ? "Winget" : type;
            DetectKeywords = detectKeywords ?? "";
            DirectUrl = directUrl ?? "";
            SilentArgs = silentArgs ?? "";
        }
    }

    public class InstallerPackageInfo {
        public string InstallerUrl { get; set; }
        public string SilentArgs { get; set; }
        public string InstallerType { get; set; }
        public string InstallerSha256 { get; set; }
    }

    public class ProgramProgressInfo {
        public string StatusText { get; set; }
        public string DetailText { get; set; }
        public int ProgressPercentage { get; set; }
    }

    public static class ProgramInstallerEngine {
        private static Dictionary<string, List<SoftwareItem>> _cachedCatalog = null;
        private static readonly object _catalogLock = new object();
        private const string PrimaryManifestUrl = "https://raw.githubusercontent.com/TylerHats/Hats-Multitool/main/SoftwareCatalog.json";
        private const string FallbackManifestUrl = "https://hatsthings.com/MultitoolFiles/SoftwareCatalog.json";

        public static async Task PrepareWinGetAsync(IProgress<string> statusProgress = null) {
            await Task.Run(() => {
                try {
                    statusProgress?.Report("Prepping WinGet package manager...");
                    var psi = new ProcessStartInfo {
                        FileName = "winget.exe",
                        Arguments = "source update --disable-interactivity",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (var proc = Process.Start(psi)) {
                        if (proc != null) {
                            proc.WaitForExit(10000);
                            if (!proc.HasExited) {
                                try { proc.Kill(); } catch { }
                            }
                        }
                    }
                } catch (Exception ex) {
                    Logger.Log("WinGet prep warning: " + ex.Message, "Warning");
                }
            });
        }

        public static async Task<Dictionary<string, List<SoftwareItem>>> FetchSoftwareCatalogAsync(IProgress<string> statusProgress = null, bool forceRefresh = false) {
            if (!forceRefresh) {
                lock (_catalogLock) {
                    if (_cachedCatalog != null && _cachedCatalog.Count > 0) {
                        return _cachedCatalog;
                    }
                }
            }

            var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
            if (!netCheck.Item1) {
                throw new InvalidOperationException(netCheck.Item2);
            }

            string json = null;
            Exception lastException = null;
            bool gotHttp404Only = false;
            const int maxAttempts = 3;

            for (int attempt = 1; attempt <= maxAttempts; attempt++) {
                if (attempt == 1) {
                    statusProgress?.Report("Obtaining software catalog manifest...");
                } else {
                    statusProgress?.Report(string.Format("Network error obtaining software manifest. Retrying (attempt {0}/{1})...", attempt, maxAttempts));
                    await Task.Delay(1200 * (attempt - 1));
                }

                // 1. Try primary GitHub repository manifest
                try {
                    using (var cts = new CancellationTokenSource(6000))
                    using (var client = new HttpClient()) {
                        client.Timeout = TimeSpan.FromSeconds(6);
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                        using (var resp = await client.GetAsync(PrimaryManifestUrl, cts.Token)) {
                            if (resp.StatusCode == HttpStatusCode.NotFound) {
                                gotHttp404Only = true;
                            }
                            resp.EnsureSuccessStatusCode();
                            json = await resp.Content.ReadAsStringAsync();
                        }
                    }
                } catch (Exception ex) {
                    lastException = ex;
                    Logger.Log(string.Format("SoftwareCatalog primary fetch attempt {0}/{1} failed: {2}", attempt, maxAttempts, ex.Message), "Warning");
                }

                // 2. Try web server fallback manifest
                if (string.IsNullOrEmpty(json)) {
                    try {
                        using (var cts = new CancellationTokenSource(5000))
                        using (var client = new HttpClient()) {
                            client.Timeout = TimeSpan.FromSeconds(5);
                            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                            using (var resp = await client.GetAsync(FallbackManifestUrl, cts.Token)) {
                                if (resp.StatusCode == HttpStatusCode.NotFound) {
                                    gotHttp404Only = true;
                                }
                                resp.EnsureSuccessStatusCode();
                                json = await resp.Content.ReadAsStringAsync();
                            }
                        }
                    } catch (Exception ex) {
                        lastException = ex;
                        Logger.Log(string.Format("SoftwareCatalog fallback fetch attempt {0}/{1} failed: {2}", attempt, maxAttempts, ex.Message), "Warning");
                    }
                }

                if (!string.IsNullOrEmpty(json)) {
                    break;
                }
            }

            // Local repository file fallback if internet is up and remote returned 404 before initial deployment
            if (string.IsNullOrEmpty(json) && gotHttp404Only) {
                try {
                    string localCandidates = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoftwareCatalog.json");
                    if (File.Exists(localCandidates)) {
                        json = File.ReadAllText(localCandidates, Encoding.UTF8);
                    } else if (File.Exists("SoftwareCatalog.json")) {
                        json = File.ReadAllText("SoftwareCatalog.json", Encoding.UTF8);
                    }
                } catch { }
            }

            if (string.IsNullOrEmpty(json)) {
                string reason = lastException != null
                    ? NetworkConnectivityHelper.FormatNetworkException(lastException, "SoftwareCatalog.json")
                    : "The remote software manifest returned an empty response.";
                throw new InvalidOperationException("Failed to download the Software Catalog manifest after " + maxAttempts + " attempts.\n\n" + reason);
            }

            statusProgress?.Report("Parsing software catalog manifest...");
            var parsed = ParseSoftwareCatalogJson(json);
            if (parsed == null || parsed.Count == 0) {
                throw new InvalidOperationException("The downloaded Software Catalog manifest could not be parsed or contained no valid entries.");
            }

            lock (_catalogLock) {
                _cachedCatalog = parsed;
            }
            return parsed;
        }

        public static Dictionary<string, List<SoftwareItem>> ParseSoftwareCatalogJson(string json) {
            var categorized = new Dictionary<string, List<SoftwareItem>>();
            if (string.IsNullOrWhiteSpace(json)) return categorized;

            try {
                var objectMatches = Regex.Matches(json, @"\{([^{}]+)\}");
                foreach (Match om in objectMatches) {
                    string block = om.Groups[1].Value;
                    var mName = Regex.Match(block, @"""name""\s*:\s*""((?:\\.|[^""\\])*)""");
                    if (!mName.Success) continue;

                    string name = UnquoteJsonValue(mName.Groups[1].Value);
                    if (string.IsNullOrEmpty(name)) continue;

                    var mCat = Regex.Match(block, @"""category""\s*:\s*""((?:\\.|[^""\\])*)""");
                    var mWinget = Regex.Match(block, @"""wingetId""\s*:\s*""((?:\\.|[^""\\])*)""");
                    var mType = Regex.Match(block, @"""type""\s*:\s*""((?:\\.|[^""\\])*)""");
                    var mDetect = Regex.Match(block, @"""detect""\s*:\s*""((?:\\.|[^""\\])*)""");
                    var mUrl = Regex.Match(block, @"""url""\s*:\s*""((?:\\.|[^""\\])*)""");
                    var mSilent = Regex.Match(block, @"""silentArgs""\s*:\s*""((?:\\.|[^""\\])*)""");

                    string category = mCat.Success ? UnquoteJsonValue(mCat.Groups[1].Value) : "General";
                    if (string.IsNullOrEmpty(category)) category = "General";
                    string wingetId = mWinget.Success ? UnquoteJsonValue(mWinget.Groups[1].Value) : "";
                    string type = mType.Success ? UnquoteJsonValue(mType.Groups[1].Value) : "Winget";
                    string detect = mDetect.Success ? UnquoteJsonValue(mDetect.Groups[1].Value) : "";
                    string url = mUrl.Success ? UnquoteJsonValue(mUrl.Groups[1].Value) : "";
                    string silentArgs = mSilent.Success ? UnquoteJsonValue(mSilent.Groups[1].Value) : "";

                    List<SoftwareItem> list;
                    if (!categorized.TryGetValue(category, out list)) {
                        list = new List<SoftwareItem>();
                        categorized[category] = list;
                    }
                    list.Add(new SoftwareItem(name, category, wingetId, type, detect, url, silentArgs));
                }
            } catch (Exception ex) {
                Logger.Log("Error parsing SoftwareCatalog.json: " + ex.Message, "Error");
            }

            return categorized;
        }

        private static string UnquoteJsonValue(string raw) {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            return raw.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
        }

        public static HashSet<string> GetInstalledDisplayNames() {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try {
                string[] uninstallKeys = new string[] {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                };
                foreach (var rootKey in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser }) {
                    foreach (var sub in uninstallKeys) {
                        try {
                            using (var key = rootKey.OpenSubKey(sub, false)) {
                                if (key != null) {
                                    foreach (var appSubName in key.GetSubKeyNames()) {
                                        try {
                                            using (var appKey = key.OpenSubKey(appSubName, false)) {
                                                if (appKey != null) {
                                                    var dn = appKey.GetValue("DisplayName") as string;
                                                    if (!string.IsNullOrEmpty(dn)) set.Add(dn.Trim());
                                                }
                                            }
                                        } catch { }
                                    }
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return set;
        }

        public static bool IsProgramInstalled(SoftwareItem item, HashSet<string> installedSet) {
            if (item == null || installedSet == null) return false;

            // Special path check for Google Drive for Desktop if not yet in Uninstall or to confirm presence
            if (string.Equals(item.WingetID, "Google.Drive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, "Google Drive", StringComparison.OrdinalIgnoreCase)) {
                foreach (var dn in installedSet) {
                    if (dn.IndexOf("Google Drive", StringComparison.OrdinalIgnoreCase) >= 0) {
                        return true;
                    }
                }
                try {
                    string gdriveDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Drive File Stream");
                    if (Directory.Exists(gdriveDir) && Directory.GetFiles(gdriveDir, "GoogleDriveFS.exe", SearchOption.AllDirectories).Length > 0) {
                        return true;
                    }
                } catch { }
                return false;
            }

            string keywordsRaw = !string.IsNullOrWhiteSpace(item.DetectKeywords) ? item.DetectKeywords : item.Name;
            if (string.IsNullOrWhiteSpace(keywordsRaw)) return false;

            string[] keywords = keywordsRaw.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawKw in keywords) {
                string kw = rawKw.Trim();
                if (string.IsNullOrEmpty(kw)) continue;

                string pattern = @"(^|[^A-Za-z0-9])" + Regex.Escape(kw) + @"($|[^A-Za-z0-9])";
                foreach (var dn in installedSet) {
                    if (Regex.IsMatch(dn, pattern, RegexOptions.IgnoreCase)) {
                        return true;
                    }
                }
            }

            return false;
        }

        public static InstallerPackageInfo GetWingetInstallerInfo(SoftwareItem item, CancellationToken ct) {
            var info = new InstallerPackageInfo();
            if (item == null) return info;

            // Use manifest-supplied direct URL and/or silent args when present
            if (!string.IsNullOrEmpty(item.SilentArgs)) {
                info.SilentArgs = Environment.ExpandEnvironmentVariables(item.SilentArgs);
            }
            if (!string.IsNullOrEmpty(item.DirectUrl)) {
                info.InstallerUrl = item.DirectUrl;
                if (string.IsNullOrEmpty(info.SilentArgs)) {
                    info.SilentArgs = info.InstallerUrl.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? "/qn /norestart" : "/S";
                }
                return info;
            }

            string wingetId = item.WingetID;
            if (string.IsNullOrEmpty(wingetId)) return info;

            try {
                var psi = new ProcessStartInfo {
                    FileName = "winget.exe",
                    Arguments = string.Format("show --id \"{0}\" --exact --source winget --architecture x64 --scope machine --accept-source-agreements --disable-interactivity", wingetId),
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psi)) {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(10000);
                    if (!string.IsNullOrEmpty(output)) {
                        var lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (var rawLine in lines) {
                            string line = rawLine.Trim();
                            var mUrl = Regex.Match(line, @"^Installer URL:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (mUrl.Success) info.InstallerUrl = mUrl.Groups[1].Value.Trim();

                            var mType = Regex.Match(line, @"^Installer Type:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (mType.Success) info.InstallerType = mType.Groups[1].Value.Trim();

                            var mSha = Regex.Match(line, @"^Installer SHA256:\s*([A-Fa-f0-9]{64})$", RegexOptions.IgnoreCase);
                            if (mSha.Success) info.InstallerSha256 = mSha.Groups[1].Value.Trim().ToLowerInvariant();

                            var mSilent = Regex.Match(line, @"^Silent:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (mSilent.Success && string.IsNullOrEmpty(info.SilentArgs)) info.SilentArgs = mSilent.Groups[1].Value.Trim();

                            var mSilentProg = Regex.Match(line, @"^Silent with Progress:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (mSilentProg.Success && string.IsNullOrEmpty(info.SilentArgs)) info.SilentArgs = mSilentProg.Groups[1].Value.Trim();
                        }
                    }
                }
            } catch { }

            // Default silent argument inferencing if missing
            if (string.IsNullOrEmpty(info.SilentArgs)) {
                if (!string.IsNullOrEmpty(info.InstallerUrl)) {
                    if (info.InstallerUrl.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || (info.InstallerType != null && info.InstallerType.IndexOf("msi", StringComparison.OrdinalIgnoreCase) >= 0)) {
                        info.SilentArgs = "/qn /norestart";
                    } else if (info.InstallerType != null && info.InstallerType.IndexOf("inno", StringComparison.OrdinalIgnoreCase) >= 0) {
                        info.SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";
                    } else if (info.InstallerType != null && info.InstallerType.IndexOf("nullsoft", StringComparison.OrdinalIgnoreCase) >= 0) {
                        info.SilentArgs = "/S";
                    } else {
                        info.SilentArgs = "/S";
                    }
                }
            }

            return info;
        }

        public static async Task<bool> InstallProgramDirectAsync(SoftwareItem item, int index, int total, IProgress<ProgramProgressInfo> progress, CancellationToken ct) {
            string phase = string.Format("Installing {0} of {1}: {2}", index + 1, total, item.Name);
            progress?.Report(new ProgramProgressInfo {
                StatusText = phase,
                DetailText = "Resolving installer package...",
                ProgressPercentage = 5
            });

            try {
                // 1. Resolve package URL and silent args from manifest or WinGet
                var info = await Task.Run(() => GetWingetInstallerInfo(item, ct));
                ct.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(info.InstallerUrl)) {
                    // 2. In-house HTTP download with speed tracking
                    string ext = ".exe";
                    if (info.InstallerUrl.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || (info.InstallerType != null && info.InstallerType.IndexOf("msi", StringComparison.OrdinalIgnoreCase) >= 0)) {
                        ext = ".msi";
                    }
                    string tempFile = Path.Combine(HmtSecurityPaths.GetAdminStagingDir("Installers"), "hmt_installer_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ext);

                    bool downloaded = false;
                    for (int attempt = 1; attempt <= 3; attempt++) {
                        ct.ThrowIfCancellationRequested();
                        if (attempt > 1) {
                            progress?.Report(new ProgramProgressInfo {
                                StatusText = phase,
                                DetailText = string.Format("Connection interrupted. Retrying download (attempt {0}/3)...", attempt),
                                ProgressPercentage = 10
                            });
                            try { File.Delete(tempFile); } catch { }
                            try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { throw; }
                        }

                        try {
                            using (var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
                            using (var client = new HttpClient(handler)) {
                                client.Timeout = TimeSpan.FromMinutes(15);
                                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/128.0.0.0 Safari/537.36");
                                client.DefaultRequestHeaders.Add("Accept", "*/*");

                                using (var response = await client.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct)) {
                                    response.EnsureSuccessStatusCode();
                                    long totalBytes = response.Content.Headers.ContentLength ?? -1L;

                                    using (var stream = await response.Content.ReadAsStreamAsync())
                                    using (var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true)) {
                                        byte[] buffer = new byte[262144];
                                        long totalRead = 0;
                                        long lastBytes = 0;
                                        int read;
                                        var swUi = Stopwatch.StartNew();
                                        var swWindow = Stopwatch.StartNew();
                                        double speedMbps = 0.0;

                                        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0) {
                                            await fileStream.WriteAsync(buffer, 0, read, ct);
                                            totalRead += read;

                                            if (swUi.ElapsedMilliseconds >= 150) {
                                                swUi.Restart();
                                                double winSec = Math.Max(0.05, swWindow.Elapsed.TotalSeconds);
                                                long delta = totalRead - lastBytes;
                                                lastBytes = totalRead;
                                                swWindow.Restart();
                                                speedMbps = ((delta * 8.0) / 1048576.0) / winSec;

                                                double mbRead = Math.Round(totalRead / 1048576.0, 1);
                                                double mbTotal = Math.Round(totalBytes / 1048576.0, 1);
                                                int pct = totalBytes > 0 ? (int)((totalRead * 70.0) / totalBytes) : 40;
                                                string detail = (totalBytes > 0)
                                                    ? string.Format("Downloading... {0}% ({1:F1} MB / {2:F1} MB @ {3:F1} Mbps)", pct, mbRead, mbTotal, speedMbps)
                                                    : string.Format("Downloading... {0:F1} MB @ {1:F1} Mbps", mbRead, speedMbps);

                                                progress?.Report(new ProgramProgressInfo {
                                                    StatusText = phase,
                                                    DetailText = detail,
                                                    ProgressPercentage = pct
                                                });
                                            }
                                        }
                                    }
                                }
                            }
                            downloaded = true;
                            break;
                        } catch (OperationCanceledException) {
                            try { File.Delete(tempFile); } catch { }
                            throw;
                        } catch (Exception ex) {
                            Logger.Log(string.Format("Direct download attempt {0}/3 failed for {1}: {2}", attempt, item.Name, ex.Message), "Warning");
                            try { File.Delete(tempFile); } catch { }
                        }
                    }

                    if (downloaded && File.Exists(tempFile)) {
                        ct.ThrowIfCancellationRequested();

                        if (!string.IsNullOrEmpty(info.InstallerSha256)) {
                            progress?.Report(new ProgramProgressInfo {
                                StatusText = phase,
                                DetailText = "Verifying installer SHA-256 checksum...",
                                ProgressPercentage = 75
                            });
                            string actualHash = string.Empty;
                            using (var sha = SHA256.Create())
                            using (var fs = File.OpenRead(tempFile)) {
                                byte[] digest = sha.ComputeHash(fs);
                                actualHash = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
                            }
                            if (!string.Equals(actualHash, info.InstallerSha256, StringComparison.OrdinalIgnoreCase)) {
                                try { File.Delete(tempFile); } catch { }
                                Logger.Log(string.Format("SHA-256 mismatch for {0}: expected {1}, got {2}", item.Name, info.InstallerSha256, actualHash), "Error");
                                progress?.Report(new ProgramProgressInfo {
                                    StatusText = "Failed: " + item.Name,
                                    DetailText = "Installer checksum verification failed.",
                                    ProgressPercentage = 100
                                });
                                return false;
                            }
                        }

                        // 3. Direct Execution
                        progress?.Report(new ProgramProgressInfo {
                            StatusText = phase,
                            DetailText = "Running installer...",
                            ProgressPercentage = 80
                        });

                        var psi = new ProcessStartInfo();
                        if (tempFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) {
                            psi.FileName = "msiexec.exe";
                            psi.Arguments = string.Format("/i \"{0}\" {1}", tempFile, string.IsNullOrEmpty(info.SilentArgs) ? "/qn /norestart" : info.SilentArgs);
                        } else {
                            psi.FileName = tempFile;
                            psi.Arguments = info.SilentArgs ?? "/S";
                        }
                        psi.CreateNoWindow = true;
                        psi.UseShellExecute = false;

                        using (var proc = Process.Start(psi)) {
                            try {
                                while (!proc.HasExited) {
                                    if (ct.IsCancellationRequested) {
                                        break;
                                    }
                                    try {
                                        await Task.Delay(200, ct);
                                    } catch (OperationCanceledException) {
                                        break;
                                    }
                                }
                            } finally {
                                if (ct.IsCancellationRequested && !proc.HasExited) {
                                    try { proc.Kill(); } catch { }
                                }
                            }
                            if (ct.IsCancellationRequested) {
                                try { File.Delete(tempFile); } catch { }
                                return false;
                            }
                        }

                        try { File.Delete(tempFile); } catch { }

                        progress?.Report(new ProgramProgressInfo {
                            StatusText = "Finished: " + item.Name,
                            DetailText = "",
                            ProgressPercentage = 100
                        });
                        return true;
                    }
                }

                // Fallback to WinGet if direct download/run was not available or failed
                progress?.Report(new ProgramProgressInfo {
                    StatusText = phase,
                    DetailText = "Installing via WinGet package manager...",
                    ProgressPercentage = 50
                });

                var psiWinget = new ProcessStartInfo {
                    FileName = "winget.exe",
                    Arguments = string.Format("install --id \"{0}\" --exact --source winget --architecture x64 --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", item.WingetID),
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var proc = Process.Start(psiWinget)) {
                    while (!proc.HasExited) {
                        if (ct.IsCancellationRequested) {
                            try { proc.Kill(); } catch { }
                            return false;
                        }
                        await Task.Delay(200, ct);
                    }
                    return proc.ExitCode == 0;
                }
            } catch (OperationCanceledException) {
                return false;
            } catch (Exception ex) {
                Logger.Log(string.Format("Failed to install {0}: {1}", item.Name, ex.Message), "Warning");
                return false;
            }
        }

        public static async Task DeployOfficeAsync(bool isAll, IProgress<BloatProgressInfo> progress, CancellationToken ct) {
            string productID = isAll ? "O365BusinessRetail" : "OutlookRetail";
            string displayName = isAll ? "Microsoft Office (x64)" : "Outlook (Classic)";
            string extDir = ExternalToolsEngine.GetExtProgramDir();
            string officeDir = Path.Combine(extDir, "MicrosoftOffice");
            string zipName = "o365_payload.zip";
            string zipPath = Path.Combine(extDir, zipName);
            string cdnUrl = "https://cdn.hatsthings.com/O365/" + zipName;

            if (!Directory.Exists(officeDir)) {
                Directory.CreateDirectory(officeDir);
            }

            // Check if Office\Data and setup.exe are already unpacked and marked ready
            string dataDir = Path.Combine(officeDir, "Office", "Data");
            string readyMarker = Path.Combine(officeDir, ".payload_ready");
            bool existingData = Directory.Exists(dataDir) && Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories).Length > 0;
            bool existingSetup = File.Exists(Path.Combine(officeDir, "setup.exe"));
            bool existingReady = File.Exists(readyMarker);

            if (existingData && existingSetup && existingReady) {
                progress?.Report(new BloatProgressInfo {
                    Status = "Found local " + displayName + " payload...",
                    Detail = "Using existing decompressed payload in ExtPrograms\\MicrosoftOffice...",
                    ProgressPercentage = 85
                });
            } else {
                // Download office payload from CDN with authentication token
                if (!File.Exists(zipPath)) {
                    bool downloadedOffice = false;
                    for (int oAttempt = 1; oAttempt <= 3; oAttempt++) {
                        ct.ThrowIfCancellationRequested();
                        if (oAttempt > 1) {
                            progress?.Report(new BloatProgressInfo {
                                Status = "CDN connection interrupted...",
                                Detail = string.Format("Retrying {0} download (attempt {1}/3)...", displayName, oAttempt),
                                ProgressPercentage = 5
                            });
                            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                            for (int w = 0; w < 16; w++) {
                                try { string p = zipPath + ".part" + w; if (File.Exists(p)) File.Delete(p); } catch { }
                            }
                            try { await Task.Delay(2500, ct); } catch (OperationCanceledException) { throw; }
                        }

                        progress?.Report(new BloatProgressInfo {
                            Status = "Starting " + displayName + " download...",
                            Detail = "Connecting to CDN...",
                            ProgressPercentage = 5
                        });

                        try {
                            try {
                                ServicePointManager.DefaultConnectionLimit = 64;
                                ServicePointManager.UseNagleAlgorithm = false;
                                ServicePointManager.Expect100Continue = false;
                                var sp = ServicePointManager.FindServicePoint(new Uri(cdnUrl));
                                sp.ConnectionLimit = 64;
                                sp.UseNagleAlgorithm = false;
                                sp.Expect100Continue = false;
                            } catch { }

                            using (var handler = new HttpClientHandler {
                                AutomaticDecompression = DecompressionMethods.None,
                                MaxConnectionsPerServer = 64
                            })
                            using (var client = new HttpClient(handler)) {
                                client.Timeout = TimeSpan.FromMinutes(30);
                                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/128.0.0.0 Safari/537.36");

                                // 1. Probe CDN for Content-Length and Range support
                                long totalBytes = -1L;
                                bool supportsRange = false;
                                try {
                                    var headReq = new HttpRequestMessage(HttpMethod.Get, cdnUrl);
                                    headReq.Headers.Add("X-HMT-Token", "HMTDAT1");
                                    headReq.Headers.Range = new RangeHeaderValue(0, 0);
                                    using (var probeResp = await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct)) {
                                        if (probeResp.StatusCode == HttpStatusCode.PartialContent) {
                                            supportsRange = true;
                                            totalBytes = probeResp.Content.Headers.ContentRange?.Length ?? -1L;
                                        } else if (probeResp.IsSuccessStatusCode) {
                                            totalBytes = probeResp.Content.Headers.ContentLength ?? -1L;
                                        }
                                    }
                                } catch { }

                                int workerCount = (supportsRange && totalBytes > 50 * 1024 * 1024) ? 12 : 1;

                                if (workerCount > 1) {
                                    // Multi-Part Parallel Range Downloader with independent part files (zero disk contention)
                                    long chunkSize = (totalBytes + workerCount - 1) / workerCount;
                                    long totalRead = 0;
                                    long lastBytes = 0;
                                    var swWindow = Stopwatch.StartNew();
                                    var swUi = Stopwatch.StartNew();
                                    double speedMbps = 0.0;
                                    object syncObj = new object();

                                    var downloadTasks = new List<Task>();
                                    for (int w = 0; w < workerCount; w++) {
                                        int workerIndex = w;
                                        long start = workerIndex * chunkSize;
                                        long end = Math.Min(totalBytes - 1, start + chunkSize - 1);
                                        if (start > end) break;

                                        string partPath = zipPath + ".part" + workerIndex;

                                        downloadTasks.Add(Task.Run(async () => {
                                            var req = new HttpRequestMessage(HttpMethod.Get, cdnUrl);
                                            req.Headers.Add("X-HMT-Token", "HMTDAT1");
                                            req.Headers.Range = new RangeHeaderValue(start, end);

                                            using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)) {
                                                resp.EnsureSuccessStatusCode();
                                                using (var stream = await resp.Content.ReadAsStreamAsync())
                                                using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 1048576, true)) {
                                                    byte[] buf = new byte[262144];
                                                    int read;
                                                    while ((read = await stream.ReadAsync(buf, 0, buf.Length, ct)) > 0) {
                                                        await fs.WriteAsync(buf, 0, read, ct);
                                                        long cur = Interlocked.Add(ref totalRead, read);

                                                        if (swUi.ElapsedMilliseconds >= 120) {
                                                            lock (syncObj) {
                                                                if (swUi.ElapsedMilliseconds >= 120) {
                                                                    swUi.Restart();
                                                                    double winSec = Math.Max(0.05, swWindow.Elapsed.TotalSeconds);
                                                                    long delta = cur - lastBytes;
                                                                    lastBytes = cur;
                                                                    swWindow.Restart();
                                                                    double instSpeed = ((delta * 8.0) / 1048576.0) / winSec;
                                                                    speedMbps = speedMbps <= 0.0 ? instSpeed : (speedMbps * 0.7 + instSpeed * 0.3);

                                                                    int pct = (int)((cur * 75.0) / totalBytes);
                                                                    double mbRead = Math.Round(cur / 1048576.0, 1);
                                                                    double mbTotal = Math.Round(totalBytes / 1048576.0, 1);
                                                                    string detail = string.Format("{0}% ({1:F1} MB / {2:F1} MB @ {3:F1} Mbps)", pct, mbRead, mbTotal, speedMbps);

                                                                    progress?.Report(new BloatProgressInfo {
                                                                        Status = "Downloading " + displayName + " (Multi-Stream)...",
                                                                        Detail = detail,
                                                                        ProgressPercentage = pct
                                                                    });
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }, ct));
                                    }

                                    await Task.WhenAll(downloadTasks);

                                    // High-speed sequential file assembly
                                    progress?.Report(new BloatProgressInfo {
                                        Status = "Finalizing " + displayName + " download...",
                                        Detail = "Assembling multi-stream package...",
                                        ProgressPercentage = 75
                                    });

                                    using (var outputFs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 2097152, true)) {
                                        byte[] mergeBuf = new byte[2097152];
                                        for (int w = 0; w < workerCount; w++) {
                                            string partPath = zipPath + ".part" + w;
                                            if (File.Exists(partPath)) {
                                                using (var partFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, true)) {
                                                    int r;
                                                    while ((r = await partFs.ReadAsync(mergeBuf, 0, mergeBuf.Length, ct)) > 0) {
                                                        await outputFs.WriteAsync(mergeBuf, 0, r, ct);
                                                    }
                                                }
                                                try { File.Delete(partPath); } catch { }
                                            }
                                        }
                                    }
                                } else {
                                    // High-speed single-stream fallback
                                    var req = new HttpRequestMessage(HttpMethod.Get, cdnUrl);
                                    req.Headers.Add("X-HMT-Token", "HMTDAT1");
                                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)) {
                                        response.EnsureSuccessStatusCode();
                                        if (totalBytes <= 0) totalBytes = response.Content.Headers.ContentLength ?? -1L;

                                        using (var stream = await response.Content.ReadAsStreamAsync())
                                        using (var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true)) {
                                            byte[] buffer = new byte[262144];
                                            long totalRead = 0;
                                            long lastBytes = 0;
                                            int read;
                                            var swUi = Stopwatch.StartNew();
                                            var swWindow = Stopwatch.StartNew();
                                            double speedMbps = 0.0;

                                            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0) {
                                                await fileStream.WriteAsync(buffer, 0, read, ct);
                                                totalRead += read;

                                                if (swUi.ElapsedMilliseconds >= 120) {
                                                    swUi.Restart();
                                                    double winSec = Math.Max(0.05, swWindow.Elapsed.TotalSeconds);
                                                    long delta = totalRead - lastBytes;
                                                    lastBytes = totalRead;
                                                    swWindow.Restart();
                                                    double instSpeed = ((delta * 8.0) / 1048576.0) / winSec;
                                                    speedMbps = speedMbps <= 0.0 ? instSpeed : (speedMbps * 0.7 + instSpeed * 0.3);

                                                    double mbRead = Math.Round(totalRead / 1048576.0, 1);
                                                    double mbTotal = Math.Round(totalBytes / 1048576.0, 1);
                                                    int pct = totalBytes > 0 ? (int)((totalRead * 75.0) / totalBytes) : 40;
                                                    string detail = (totalBytes > 0)
                                                        ? string.Format("{0}% ({1:F1} MB / {2:F1} MB @ {3:F1} Mbps)", pct, mbRead, mbTotal, speedMbps)
                                                        : string.Format("{0:F1} MB downloaded @ {1:F1} Mbps", mbRead, speedMbps);

                                                    progress?.Report(new BloatProgressInfo {
                                                        Status = "Downloading " + displayName + "...",
                                                        Detail = detail,
                                                        ProgressPercentage = pct
                                                    });
                                                }
                                            }
                                        }
                                    }
                                }
                            }

                            if (File.Exists(zipPath) && new FileInfo(zipPath).Length > 1024 * 1024) {
                                downloadedOffice = true;
                                break;
                            }
                        } catch (OperationCanceledException) {
                            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                            for (int w = 0; w < 16; w++) {
                                try { string p = zipPath + ".part" + w; if (File.Exists(p)) File.Delete(p); } catch { }
                            }
                            throw;
                        } catch (Exception ex) {
                            Logger.Log(string.Format("Office download attempt {0}/3 failed: {1}", oAttempt, ex.Message), "Warning");
                            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                            for (int w = 0; w < 16; w++) {
                                try { string p = zipPath + ".part" + w; if (File.Exists(p)) File.Delete(p); } catch { }
                            }
                        }
                    }

                    if (!downloadedOffice) {
                        throw new InvalidOperationException("Failed to download Office package from CDN after 3 attempts. Please check internet connectivity.");
                    }
                }

                ct.ThrowIfCancellationRequested();

                // Smooth entry-by-entry extraction tracking
                progress?.Report(new BloatProgressInfo {
                    Status = "Extracting " + displayName + " payload...",
                    Detail = "Unpacking payload files into ExtPrograms\\MicrosoftOffice...",
                    ProgressPercentage = 80
                });

                try { if (File.Exists(readyMarker)) File.Delete(readyMarker); } catch { }

                try {
                    await Task.Run(() => {
                        // Zip-slip protection: every entry must resolve to a path inside the Office folder.
                        string extractRoot = Path.GetFullPath(officeDir);
                        if (!extractRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) {
                            extractRoot += Path.DirectorySeparatorChar;
                        }
                        using (var fs = File.OpenRead(zipPath))
                        using (var archive = new ZipArchive(fs, ZipArchiveMode.Read)) {
                            // Validate the whole archive first so a malicious entry aborts before anything is written.
                            foreach (var entry in archive.Entries) {
                                string checkPath = Path.GetFullPath(Path.Combine(extractRoot, entry.FullName));
                                if (!checkPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase)) {
                                    throw new InvalidOperationException("The downloaded archive was rejected because the entry '" + entry.FullName + "' would be extracted outside the destination folder.");
                                }
                            }
                            int totalEntries = archive.Entries.Count;
                            int currentEntry = 0;
                            foreach (var entry in archive.Entries) {
                                if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                                currentEntry++;
                                string destinationPath = Path.GetFullPath(Path.Combine(extractRoot, entry.FullName));
                                if (!destinationPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase)) {
                                    continue;
                                }
                                string destDir = Path.GetDirectoryName(destinationPath);
                                if (!Directory.Exists(destDir) && !string.IsNullOrEmpty(destDir)) {
                                    Directory.CreateDirectory(destDir);
                                }
                                if (!string.IsNullOrEmpty(entry.Name)) {
                                    using (var entryStream = entry.Open())
                                    using (var outStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
                                        entryStream.CopyTo(outStream);
                                    }
                                }
                                if (currentEntry % 5 == 0 || currentEntry == totalEntries) {
                                    int extractPct = 80 + (int)((currentEntry * 15.0) / Math.Max(1, totalEntries));
                                    progress?.Report(new BloatProgressInfo {
                                        Status = "Extracting " + displayName + " payload...",
                                        Detail = string.Format("Extracting file {0} of {1}...", currentEntry, totalEntries),
                                        ProgressPercentage = extractPct
                                    });
                                }
                            }
                        }
                    }, ct);
                } catch (InvalidDataException) {
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                    throw;
                }

                File.WriteAllText(readyMarker, "ok", new UTF8Encoding(false));
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            }

            ct.ThrowIfCancellationRequested();

            // Locate setup directory and files
            string setupExe = Path.Combine(officeDir, "setup.exe");
            if (!File.Exists(setupExe)) {
                var found = Directory.GetFiles(officeDir, "setup.exe", SearchOption.AllDirectories);
                if (found.Length > 0) setupExe = found[0];
            }
            if (!File.Exists(setupExe)) {
                throw new FileNotFoundException("Office setup.exe was not found in the extracted payload.", setupExe);
            }
            string setupDir = Path.GetDirectoryName(setupExe);

            // Generate configuration.xml
            string xmlPath = Path.Combine(setupDir, "configuration.xml");
            string xmlContent = string.Format(
                "<Configuration>\n  <Add SourcePath=\"{0}\" OfficeClientEdition=\"64\" Channel=\"Current\">\n    <Product ID=\"{1}\">\n      <Language ID=\"en-us\" />\n    </Product>\n  </Add>\n  <Display Level=\"Full\" AcceptEULA=\"TRUE\" />\n  <Property Name=\"AUTOACTIVATE\" Value=\"0\" />\n</Configuration>",
                System.Security.SecurityElement.Escape(setupDir),
                productID
            );
            File.WriteAllText(xmlPath, xmlContent, new UTF8Encoding(false));

            progress?.Report(new BloatProgressInfo {
                Status = "Launching " + displayName + " setup...",
                Detail = "Starting Office Click-to-Run installer...",
                ProgressPercentage = 95
            });

            var psiSetup = new ProcessStartInfo {
                FileName = setupExe,
                Arguments = "/configure \"" + xmlPath + "\"",
                WorkingDirectory = setupDir,
                CreateNoWindow = true,
                UseShellExecute = false
            };
            var setupProc = Process.Start(psiSetup);
            if (setupProc != null) {
                try {
                    NativeMethods.RegisterDeferredCleanup(setupProc.Id, Path.GetFileName(setupExe), officeDir);
                } finally {
                    try { setupProc.Dispose(); } catch { }
                }
            }

            progress?.Report(new BloatProgressInfo {
                Status = "Launched: " + displayName,
                Detail = "Office Click-to-Run setup is running in the background.",
                ProgressPercentage = 100
            });
        }
    }

    // --- External Tools Catalog & Execution Engine ---
    public class ExternalToolItem {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public string ActionType { get; set; } // "Command", "Download", "InternalDialog", "Special"
        public string Target { get; set; }
        public string Arguments { get; set; }
        public string DownloadUrl { get; set; }
        public string ExeInsideArchive { get; set; }
        public string Sha256 { get; set; }

        public ExternalToolItem(string name, string desc, string category, string actionType, string target = "", string args = "", string downloadUrl = "", string exeInsideArchive = "", string sha256 = "") {
            Name = name;
            Description = desc;
            Category = category;
            ActionType = actionType;
            Target = target;
            Arguments = args;
            DownloadUrl = downloadUrl;
            ExeInsideArchive = exeInsideArchive;
            Sha256 = sha256 ?? "";
        }
    }

    public class ResolvedToolInfo {
        public string ToolName { get; set; }
        public string Version { get; set; }
        public string DownloadUrl { get; set; }
        public string ExeInsideArchive { get; set; }
        public string Sha256 { get; set; }
    }

    public static class ToolVersionResolver {
        private static readonly Dictionary<string, ResolvedToolInfo> _cache = new Dictionary<string, ResolvedToolInfo>(StringComparer.OrdinalIgnoreCase);
        private static List<ExternalToolItem> _cachedCatalog = null;
        private static readonly object _lock = new object();
        private const string PrimaryManifestUrl = "https://raw.githubusercontent.com/TylerHats/Hats-Multitool/main/ExternalTools.json";
        private const string FallbackManifestUrl = "https://hatsthings.com/MultitoolFiles/ExternalTools.json";

        public static async Task<List<ExternalToolItem>> FetchRemoteToolsCatalogAsync(IProgress<string> statusProgress = null, bool forceRefresh = false) {
            if (!forceRefresh) {
                lock (_lock) {
                    if (_cachedCatalog != null && _cachedCatalog.Count > 0) {
                        return _cachedCatalog;
                    }
                }
            }

            var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
            if (!netCheck.Item1) {
                throw new InvalidOperationException(netCheck.Item2);
            }

            string json = null;
            Exception lastException = null;
            const int maxAttempts = 3;

            for (int attempt = 1; attempt <= maxAttempts; attempt++) {
                if (attempt == 1) {
                    statusProgress?.Report("Obtaining online tools manifest...");
                } else {
                    statusProgress?.Report(string.Format("Network error obtaining tools manifest. Retrying (attempt {0}/{1})...", attempt, maxAttempts));
                    await Task.Delay(1200 * (attempt - 1));
                }

                // 1. Try raw GitHub repository
                try {
                    using (var cts = new CancellationTokenSource(5500))
                    using (var client = new HttpClient()) {
                        client.Timeout = TimeSpan.FromSeconds(5.5);
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                        using (var resp = await client.GetAsync(PrimaryManifestUrl, cts.Token)) {
                            resp.EnsureSuccessStatusCode();
                            json = await resp.Content.ReadAsStringAsync();
                        }
                    }
                } catch (Exception ex) {
                    lastException = ex;
                    Logger.Log(string.Format("ExternalTools primary fetch attempt {0}/{1} failed: {2}", attempt, maxAttempts, ex.Message), "Warning");
                }

                // 2. Try web server fallback
                if (string.IsNullOrEmpty(json)) {
                    try {
                        using (var cts = new CancellationTokenSource(4500))
                        using (var client = new HttpClient()) {
                            client.Timeout = TimeSpan.FromSeconds(4.5);
                            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                            using (var resp = await client.GetAsync(FallbackManifestUrl, cts.Token)) {
                                resp.EnsureSuccessStatusCode();
                                json = await resp.Content.ReadAsStringAsync();
                            }
                        }
                    } catch (Exception ex) {
                        lastException = ex;
                        Logger.Log(string.Format("ExternalTools fallback fetch attempt {0}/{1} failed: {2}", attempt, maxAttempts, ex.Message), "Warning");
                    }
                }

                if (!string.IsNullOrEmpty(json)) {
                    break;
                }
            }

            if (string.IsNullOrEmpty(json)) {
                string reason = lastException != null
                    ? NetworkConnectivityHelper.FormatNetworkException(lastException, "ExternalTools.json")
                    : "The remote tools manifest returned an empty response.";
                throw new InvalidOperationException("Failed to download the Online Tools manifest after " + maxAttempts + " attempts.\n\n" + reason);
            }

            statusProgress?.Report("Parsing online tools manifest...");
            var tools = ParseCatalogJson(json);
            if (tools != null && tools.Count > 0) {
                lock (_lock) {
                    _cachedCatalog = tools;
                    foreach (var t in tools) {
                        _cache[t.Name] = new ResolvedToolInfo {
                            ToolName = t.Name,
                            DownloadUrl = t.DownloadUrl,
                            ExeInsideArchive = t.ExeInsideArchive,
                            Sha256 = t.Sha256 ?? "",
                            Version = ""
                        };
                    }
                }
                return tools;
            }

            throw new InvalidOperationException("The downloaded Online Tools manifest could not be parsed or contained no valid tool entries.");
        }

        public static List<ExternalToolItem> ParseCatalogJson(string json) {
            var result = new List<ExternalToolItem>();
            if (string.IsNullOrEmpty(json)) return result;

            try {
                var objectMatches = Regex.Matches(json, @"\{([^{}]+)\}");
                foreach (Match om in objectMatches) {
                    string block = om.Groups[1].Value;
                    var mName = Regex.Match(block, @"""name""\s*:\s*""([^""]+)""");
                    if (!mName.Success) continue;

                    string name = mName.Groups[1].Value;
                    var mDesc = Regex.Match(block, @"""description""\s*:\s*""([^""]+)""");
                    var mCat = Regex.Match(block, @"""category""\s*:\s*""([^""]+)""");
                    var mUrl = Regex.Match(block, @"""url""\s*:\s*""([^""]+)""");
                    var mExe = Regex.Match(block, @"""exe""\s*:\s*""([^""]*)""");
                    var mSha = Regex.Match(block, @"""sha256""\s*:\s*""([A-Fa-f0-9]{64})""");

                    string desc = mDesc.Success ? mDesc.Groups[1].Value : "";
                    string cat = mCat.Success ? mCat.Groups[1].Value : "Viewers & Utilities";
                    string url = mUrl.Success ? mUrl.Groups[1].Value : "";
                    string exe = mExe.Success ? mExe.Groups[1].Value : "";
                    string sha = mSha.Success ? mSha.Groups[1].Value.ToLowerInvariant() : "";

                    result.Add(new ExternalToolItem(name, desc, cat, "Download", "", "", url, exe, sha));
                }
            } catch { }

            return result;
        }

        public static async Task<ResolvedToolInfo> ResolveToolAsync(string toolName, string currentUrl, string currentExe, string currentSha256 = "") {
            if (string.IsNullOrEmpty(toolName)) {
                return new ResolvedToolInfo { ToolName = toolName, DownloadUrl = currentUrl, ExeInsideArchive = currentExe, Sha256 = currentSha256 ?? "" };
            }

            // 1. Check in-memory cache
            lock (_lock) {
                if (_cache.TryGetValue(toolName, out var cached) && cached != null && !string.IsNullOrEmpty(cached.DownloadUrl)) {
                    return cached;
                }
            }

            // 2. Fetch catalog if not loaded
            try {
                await FetchRemoteToolsCatalogAsync();
            } catch { }

            lock (_lock) {
                if (_cache.TryGetValue(toolName, out var manifestInfo) && manifestInfo != null && !string.IsNullOrEmpty(manifestInfo.DownloadUrl)) {
                    return manifestInfo;
                }
            }

            // 3. Fallback
            var fallback = new ResolvedToolInfo {
                ToolName = toolName,
                DownloadUrl = currentUrl,
                ExeInsideArchive = currentExe,
                Sha256 = currentSha256 ?? ""
            };
            lock (_lock) { _cache[toolName] = fallback; }
            return fallback;
        }
    }

    public static class ExternalToolsEngine {
        public static string GetExtProgramDir() {
            return HmtSecurityPaths.GetAdminStagingDir("ExtPrograms");
        }

        public static List<ExternalToolItem> GetSystemRepairTools() {
            return new List<ExternalToolItem> {
                new ExternalToolItem("DISM Repair", "Launches DISM image health restore in a dedicated console window.", "System Repair", "Command", "dism.exe", "/Online /Cleanup-Image /RestoreHealth"),
                new ExternalToolItem("SFC Repair", "Executes System File Checker (sfc /scannow) in a dedicated console window.", "System Repair", "Command", "sfc.exe", "/scannow"),
                new ExternalToolItem("Check Disk (Read Only)", "Runs Check Disk (chkdsk C:) in read-only mode in a dedicated console window.", "System Repair", "Command", "chkdsk.exe", "C:"),
                new ExternalToolItem(".NET 3.5 (Includes v2 and v3)", "Installs .NET Framework 3.5/2.0/3.0 via DISM in a dedicated console window.", "System Repair", "Command", "dism.exe", "/Online /Enable-Feature /FeatureName:NetFx3 /All /NoRestart"),
                new ExternalToolItem("Windows Update Reset", "Stops update services, clears SoftwareDistribution & catroot2 caches, and resets components.", "System Repair", "InternalDialog", "winupdate_reset"),
                new ExternalToolItem("Reset HOSTS File to Default", "Resets Windows HOSTS file back to clean Microsoft default (creates a backup .bak).", "System Repair", "Special", "hosts_reset"),
                new ExternalToolItem("Reset Settings Page Visibility", "Clears SettingsPageVisibility registry policy to unhide blocked Windows Settings pages.", "System Repair", "Special", "settings_visibility")
            };
        }

        public static List<ExternalToolItem> GetDiskTools() {
            return new List<ExternalToolItem> {
                new ExternalToolItem("Windows Disk Cleanup", "Launches the native Windows Disk Cleanup utility.", "Disk & Storage", "Gui", "cleanmgr.exe", ""),
                new ExternalToolItem("SMART Info & Benchmarking", "WMI/NVMe drive health summary, wearout, total writes, temperature (where supported), and built-in sequential & 4K random speed benchmark.", "Disk & Storage", "InternalDialog", "storage_health"),
                new ExternalToolItem("BitLocker Management", "Inspect status, enable/disable encryption, manage recovery keys, and unlock locked drives.", "Disk & Storage", "InternalDialog", "bitlocker_manager")
            };
        }

        public static List<ExternalToolItem> GetNetworkTools() {
            return new List<ExternalToolItem> {
                new ExternalToolItem("Internet Speed Test", "Native, real-time speed test against Cloudflare Anycast measuring Ping, Jitter, Download, and Upload.", "Network & Connectivity", "InternalDialog", "speed_test"),
                new ExternalToolItem("Packet Loss & Latency Test", "High-precision async latency & packet loss tester with real-time jitter, loss metrics, and smooth GDI+ graph.", "Network & Connectivity", "InternalDialog", "packet_loss"),
                new ExternalToolItem("TCP Port & Connection Checker", "Tests IP/hostname reachability and open TCP ports with response time.", "Network & Connectivity", "InternalDialog", "tcp_checker"),
                new ExternalToolItem("Flush DNS & Reset IP", "Releases/renews IP, flushes DNS client cache, and clears ARP entries.", "Network & Connectivity", "Special", "flush_dns")
            };
        }

        public static List<ExternalToolItem> GetViewerTools() {
            return new List<ExternalToolItem> {
                new ExternalToolItem("Generate Battery Report", "Generates and opens a detailed HTML report of laptop battery health and cycle history.", "Viewers & Utilities", "Special", "battery_report"),
                new ExternalToolItem("Startup & Autoruns Manager", "Inspect, enable, disable, or remove startup applications and registry autorun entries.", "Viewers & Utilities", "InternalDialog", "startup_manager"),
                new ExternalToolItem("Reliability Monitor", "Opens Windows Reliability Monitor timeline to view crash and software install history.", "Viewers & Utilities", "Gui", "perfmon.exe", "/rel"),
                new ExternalToolItem("Read OEM OS Key", "Reads OEM Windows product key embedded in BIOS/ACPI MSDM table.", "Viewers & Utilities", "InternalDialog", "oem_key"),
                new ExternalToolItem("Enable Safe Boot (w/Network)", "Configures BCD to boot into Safe Mode with networking enabled.", "Viewers & Utilities", "Special", "safeboot_net"),
                new ExternalToolItem("Disable Safe Boot (Normal Boot)", "Removes Safe Boot configuration from BCD and restores normal Windows startup.", "Viewers & Utilities", "Special", "safeboot_disable"),
                new ExternalToolItem("Restart Windows Explorer", "Forcefully kills and restarts explorer.exe to resolve frozen taskbars or stuck folders.", "Viewers & Utilities", "Special", "restart_explorer"),
                new ExternalToolItem("Ninja Removal Script", "Launches the NinjaOne Agent removal script.", "Viewers & Utilities", "Special", "ninja_removal")
            };
        }

        public static string ReadOemProductKey() {
            try {
                using (var searcher = new ManagementObjectSearcher("SELECT OA3xOriginalProductKey FROM SoftwareLicensingService")) {
                    foreach (ManagementObject obj in searcher.Get()) {
                        object val = obj["OA3xOriginalProductKey"];
                        if (val != null) {
                            string key = val.ToString().Trim();
                            if (Regex.IsMatch(key, @"^[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}$")) {
                                return key;
                            }
                        }
                    }
                }
            } catch (Exception ex) {
                Logger.Log("Failed to query OEM Product Key via WMI: " + ex.Message, "Warning");
            }
            return "No OEM Product Key found in BIOS / ACPI MSDM table.";
        }
    }

    // --- Storage SMART & WMI Health Telemetry Engine ---
    public class StorageDriveHealthInfo {
        public int DiskIndex { get; set; }
        public string Model { get; set; }
        public string BusType { get; set; }
        public string MediaType { get; set; }
        public ulong? SizeBytes { get; set; }
        public int? HealthRemainingPercent { get; set; }
        public int? WearUsedPercent { get; set; }
        public double? TotalBytesWritten { get; set; }
        public int? TemperatureCelsius { get; set; }
        public string HealthStatus { get; set; }
        public int HealthSeverity { get; set; } // 0=Unavailable, 1=Healthy/OK, 2=Warning/Degraded, 3=Unhealthy/Critical

        public StorageDriveHealthInfo() {
            Model = "Unknown Drive";
            BusType = "Unknown";
            MediaType = "Unknown";
            HealthStatus = "Unavailable";
            HealthSeverity = 0;
        }

        public string DisplayName {
            get {
                return string.Format("Drive {0}: {1} ({2})", DiskIndex, Model, BusType);
            }
        }

        public string CapacityText {
            get {
                if (!SizeBytes.HasValue || SizeBytes.Value == 0) return "Unavailable";
                double gb = SizeBytes.Value / 1073741824.0;
                return gb >= 1000.0
                    ? string.Format("{0:F1} TB", gb / 1024.0)
                    : string.Format("{0:F0} GB", gb);
            }
        }

        public string WearoutText {
            get {
                return HealthRemainingPercent.HasValue
                    ? string.Format("{0}%", HealthRemainingPercent.Value)
                    : "Unavailable";
            }
        }

        public string CardWearoutText {
            get {
                return HealthRemainingPercent.HasValue
                    ? string.Format("{0}% Remaining", HealthRemainingPercent.Value)
                    : "Unavailable";
            }
        }

        public string TotalWritesText {
            get {
                if (!TotalBytesWritten.HasValue || TotalBytesWritten.Value < 0) return "Unavailable";
                double b = TotalBytesWritten.Value;
                if (b >= 1099511627776.0) return string.Format("{0:F1} TB", b / 1099511627776.0);
                if (b >= 1073741824.0) return string.Format("{0:F1} GB", b / 1073741824.0);
                return string.Format("{0:F0} MB", b / 1048576.0);
            }
        }

        public string TemperatureText {
            get {
                return TemperatureCelsius.HasValue
                    ? string.Format("{0} °C", TemperatureCelsius.Value)
                    : "Unavailable";
            }
        }
    }

    public static class StorageHealthEngine {
        private static string MapMsftBusType(ushort busType) {
            switch (busType) {
                case 1: return "SCSI";
                case 2: return "ATAPI";
                case 3: return "ATA";
                case 4: return "1394";
                case 5: return "SSA";
                case 6: return "Fibre Channel";
                case 7: return "USB";
                case 8: return "RAID";
                case 9: return "iSCSI";
                case 10: return "SAS";
                case 11: return "SATA";
                case 12: return "SD";
                case 13: return "MMC";
                case 14: return "Virtual";
                case 15: return "File-Backed Virtual";
                case 16: return "Storage Spaces";
                case 17: return "NVMe";
                case 18: return "SCM";
                default: return null;
            }
        }

        private static StorageDriveHealthInfo MatchByPnpId(string instanceName, Dictionary<int, string> pnpByDisk, Dictionary<int, StorageDriveHealthInfo> disksByIndex) {
            if (string.IsNullOrWhiteSpace(instanceName)) return null;
            string stripped = Regex.Replace(instanceName.Trim(), @"_\d+$", "");
            foreach (var kv in pnpByDisk) {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                string pnp = kv.Value.Trim();
                if (instanceName.StartsWith(pnp, StringComparison.OrdinalIgnoreCase) ||
                    pnp.StartsWith(stripped, StringComparison.OrdinalIgnoreCase)) {
                    StorageDriveHealthInfo info;
                    if (disksByIndex.TryGetValue(kv.Key, out info)) {
                        return info;
                    }
                }
            }
            return null;
        }

        public static List<StorageDriveHealthInfo> QueryPhysicalDrives() {
            var disksByIndex = new Dictionary<int, StorageDriveHealthInfo>();
            var pnpByDisk = new Dictionary<int, string>();

            // 1. Baseline drive inventory via ROOT\CIMV2 Win32_DiskDrive (Win 7 / 8.1 / 10 / 11)
            try {
                using (var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT Index, DeviceID, Model, InterfaceType, MediaType, Size, Status, PNPDeviceID FROM Win32_DiskDrive"))
                using (var results = searcher.Get()) {
                    foreach (ManagementObject obj in results) {
                        using (obj) {
                            object idxObj = obj["Index"];
                            if (idxObj == null) continue;
                            int idx;
                            if (!int.TryParse(idxObj.ToString(), out idx) || idx < 0) continue;

                            var info = new StorageDriveHealthInfo { DiskIndex = idx };
                            string model = (obj["Model"] as string ?? "").Trim();
                            if (!string.IsNullOrEmpty(model)) info.Model = model;

                            string iface = (obj["InterfaceType"] as string ?? "").Trim();
                            string pnp = (obj["PNPDeviceID"] as string ?? "").Trim();
                            string winMedia = (obj["MediaType"] as string ?? "").Trim();
                            pnpByDisk[idx] = pnp;

                            if (pnp.IndexOf("NVME", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                info.Model.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0) {
                                info.BusType = "NVMe";
                                info.MediaType = "SSD";
                            } else if (string.Equals(iface, "USB", StringComparison.OrdinalIgnoreCase) ||
                                       pnp.IndexOf("USBSTOR", StringComparison.OrdinalIgnoreCase) >= 0) {
                                info.BusType = "USB";
                            } else if (!string.IsNullOrEmpty(iface)) {
                                info.BusType = iface;
                            }

                            if (info.MediaType == "Unknown" &&
                                (winMedia.IndexOf("External", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 winMedia.IndexOf("Removable", StringComparison.OrdinalIgnoreCase) >= 0)) {
                                info.MediaType = "Removable";
                            }

                            object sizeObj = obj["Size"];
                            ulong sizeBytes;
                            if (sizeObj != null && ulong.TryParse(sizeObj.ToString(), out sizeBytes) && sizeBytes > 0) {
                                info.SizeBytes = sizeBytes;
                            }

                            string status = (obj["Status"] as string ?? "").Trim();
                            if (string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase)) {
                                info.HealthStatus = "OK";
                                info.HealthSeverity = 1;
                            } else if (string.Equals(status, "Pred Fail", StringComparison.OrdinalIgnoreCase)) {
                                info.HealthStatus = "Predictive Failure";
                                info.HealthSeverity = 3;
                            } else if (string.Equals(status, "Degraded", StringComparison.OrdinalIgnoreCase)) {
                                info.HealthStatus = "Degraded";
                                info.HealthSeverity = 2;
                            } else if (string.Equals(status, "Error", StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(status, "NonRecover", StringComparison.OrdinalIgnoreCase)) {
                                info.HealthStatus = "Unhealthy";
                                info.HealthSeverity = 3;
                            }

                            disksByIndex[idx] = info;
                        }
                    }
                }
            } catch (Exception ex) {
                Logger.Log("Win32_DiskDrive query failed: " + ex.Message, "Warning");
            }

            // 2. Modern Windows Storage API via ROOT\Microsoft\Windows\Storage MSFT_PhysicalDisk (Win 8.1 / 10 / 11)
            try {
                using (var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName, Model, BusType, MediaType, SpindleSpeed, Size, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk"))
                using (var results = searcher.Get()) {
                    foreach (ManagementObject obj in results) {
                        using (obj) {
                            string devId = (obj["DeviceId"] as string ?? "").Trim();
                            int idx;
                            if (!int.TryParse(devId, out idx) || idx < 0) continue;

                            StorageDriveHealthInfo info;
                            if (!disksByIndex.TryGetValue(idx, out info)) {
                                info = new StorageDriveHealthInfo { DiskIndex = idx };
                                disksByIndex[idx] = info;
                            }

                            string friendly = (obj["FriendlyName"] as string ?? "").Trim();
                            string msftModel = (obj["Model"] as string ?? "").Trim();
                            if (!string.IsNullOrEmpty(friendly) && !friendly.StartsWith("PhysicalDisk", StringComparison.OrdinalIgnoreCase)) {
                                info.Model = friendly;
                            } else if (!string.IsNullOrEmpty(msftModel) && info.Model == "Unknown Drive") {
                                info.Model = msftModel;
                            }

                            if (obj["BusType"] != null) {
                                ushort bus = Convert.ToUInt16(obj["BusType"]);
                                string mappedBus = MapMsftBusType(bus);
                                if (!string.IsNullOrEmpty(mappedBus)) info.BusType = mappedBus;
                            }

                            ushort media = obj["MediaType"] != null ? Convert.ToUInt16(obj["MediaType"]) : (ushort)0;
                            uint spindle = obj["SpindleSpeed"] != null ? Convert.ToUInt32(obj["SpindleSpeed"]) : 0U;
                            if (media == 3) info.MediaType = "HDD";
                            else if (media == 4) info.MediaType = "SSD";
                            else if (media == 5) info.MediaType = "SCM";
                            else if (spindle > 0) info.MediaType = "HDD";
                            else if (string.Equals(info.BusType, "NVMe", StringComparison.OrdinalIgnoreCase)) info.MediaType = "SSD";

                            if (!info.SizeBytes.HasValue && obj["Size"] != null) {
                                ulong sz = Convert.ToUInt64(obj["Size"]);
                                if (sz > 0) info.SizeBytes = sz;
                            }

                            if (obj["HealthStatus"] != null) {
                                ushort hs = Convert.ToUInt16(obj["HealthStatus"]);
                                if (hs == 0) {
                                    if (info.HealthSeverity <= 1) {
                                        info.HealthStatus = "Healthy";
                                        info.HealthSeverity = 1;
                                    }
                                } else if (hs == 1) {
                                    if (info.HealthSeverity < 2) {
                                        info.HealthStatus = "Warning";
                                        info.HealthSeverity = 2;
                                    }
                                } else if (hs == 2) {
                                    info.HealthStatus = "Unhealthy";
                                    info.HealthSeverity = 3;
                                }
                            }

                            ushort[] opStatuses = obj["OperationalStatus"] as ushort[];
                            if (opStatuses != null) {
                                foreach (ushort op in opStatuses) {
                                    if (op == 5) { // Predictive Failure
                                        info.HealthStatus = "Predictive Failure";
                                        info.HealthSeverity = 3;
                                    } else if (op == 6 || op == 13 || op == 14 || op == 15) { // Error / Lost Communication / Failed Media
                                        if (info.HealthSeverity < 3) {
                                            info.HealthStatus = "Unhealthy";
                                            info.HealthSeverity = 3;
                                        }
                                    } else if (op == 3 || op == 4 || op == 10 || op == 11) { // Degraded / Stressed / Stopped
                                        if (info.HealthSeverity < 2) {
                                            info.HealthStatus = "Degraded";
                                            info.HealthSeverity = 2;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            } catch { }

            // 3. Storage reliability counters (Wear, Temperature, Uncorrected Errors)
            try {
                using (var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, Wear, Temperature, ReadErrorsUncorrected, WriteErrorsUncorrected FROM MSFT_StorageReliabilityCounter"))
                using (var results = searcher.Get()) {
                    foreach (ManagementObject obj in results) {
                        using (obj) {
                            string devId = (obj["DeviceId"] as string ?? "").Trim();
                            int idx;
                            if (!int.TryParse(devId, out idx)) continue;
                            StorageDriveHealthInfo info;
                            if (!disksByIndex.TryGetValue(idx, out info)) continue;

                            if (obj["Wear"] != null) {
                                byte wear = Convert.ToByte(obj["Wear"]);
                                bool supportsWear = string.Equals(info.MediaType, "SSD", StringComparison.OrdinalIgnoreCase) ||
                                                    string.Equals(info.MediaType, "SCM", StringComparison.OrdinalIgnoreCase) ||
                                                    string.Equals(info.BusType, "NVMe", StringComparison.OrdinalIgnoreCase) ||
                                                    wear > 0;
                                if (supportsWear && wear <= 100) {
                                    info.WearUsedPercent = wear;
                                    info.HealthRemainingPercent = Math.Max(0, 100 - wear);
                                }
                            }

                            if (obj["Temperature"] != null) {
                                int temp = Convert.ToInt32(obj["Temperature"]);
                                if (temp > 0 && temp <= 120) {
                                    info.TemperatureCelsius = temp;
                                }
                            }

                            ulong readErr = obj["ReadErrorsUncorrected"] != null ? Convert.ToUInt64(obj["ReadErrorsUncorrected"]) : 0UL;
                            ulong writeErr = obj["WriteErrorsUncorrected"] != null ? Convert.ToUInt64(obj["WriteErrorsUncorrected"]) : 0UL;
                            if ((readErr > 0 || writeErr > 0) && info.HealthSeverity < 2) {
                                info.HealthStatus = "Warning";
                                info.HealthSeverity = 2;
                            }
                        }
                    }
                }
            } catch { }

            // 4. Legacy WMI SMART FailurePredictStatus & ATA SMART Temperature (covers Win 7 & SATA/AHCI)
            try {
                using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
                using (var results = searcher.Get()) {
                    foreach (ManagementObject obj in results) {
                        using (obj) {
                            string inst = obj["InstanceName"] as string;
                            var info = MatchByPnpId(inst, pnpByDisk, disksByIndex);
                            if (info == null) continue;

                            bool predFail = obj["PredictFailure"] != null && Convert.ToBoolean(obj["PredictFailure"]);
                            if (predFail) {
                                info.HealthStatus = "Predictive Failure";
                                info.HealthSeverity = 3;
                            } else if (info.HealthSeverity == 0) {
                                info.HealthStatus = "Healthy";
                                info.HealthSeverity = 1;
                            }
                        }
                    }
                }
            } catch { }

            try {
                using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_ATAPISmartData"))
                using (var results = searcher.Get()) {
                    foreach (ManagementObject obj in results) {
                        using (obj) {
                            string inst = obj["InstanceName"] as string;
                            var info = MatchByPnpId(inst, pnpByDisk, disksByIndex);
                            if (info == null || info.TemperatureCelsius.HasValue) continue;

                            byte[] vendor = obj["VendorSpecific"] as byte[];
                            if (vendor == null || vendor.Length < 14) continue;

                            int? temp194 = null;
                            int? temp190 = null;
                            for (int off = 2; off + 12 <= vendor.Length; off += 12) {
                                byte attrId = vendor[off];
                                if (attrId == 194 || attrId == 190) {
                                    int rawTemp = vendor[off + 5];
                                    if (rawTemp >= 5 && rawTemp <= 110) {
                                        if (attrId == 194) temp194 = rawTemp;
                                        else temp190 = rawTemp;
                                    }
                                }
                            }
                            if (temp194.HasValue) info.TemperatureCelsius = temp194.Value;
                            else if (temp190.HasValue) info.TemperatureCelsius = temp190.Value;
                        }
                    }
                }
            } catch { }

            // 5. NVMe SMART / Health Information Log via IOCTL_STORAGE_QUERY_PROPERTY (for standardized DataUnitsWritten, PercentageUsed, Temp)
            foreach (var info in disksByIndex.Values) {
                if (string.Equals(info.BusType, "USB", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(info.MediaType, "HDD", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                try {
                    var nvme = DriveInterop.QueryNvmeHealthLog(info.DiskIndex);
                    if (nvme.Success) {
                        if (string.Equals(info.BusType, "Unknown", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(info.BusType, "SCSI", StringComparison.OrdinalIgnoreCase)) {
                            info.BusType = "NVMe";
                        }
                        if (string.Equals(info.MediaType, "Unknown", StringComparison.OrdinalIgnoreCase)) {
                            info.MediaType = "SSD";
                        }
                        if (nvme.TotalBytesWritten.HasValue) {
                            info.TotalBytesWritten = nvme.TotalBytesWritten.Value;
                        }
                        if (nvme.PercentageUsed.HasValue && !info.HealthRemainingPercent.HasValue) {
                            int used = nvme.PercentageUsed.Value;
                            info.WearUsedPercent = used;
                            info.HealthRemainingPercent = Math.Max(0, 100 - used);
                        }
                        if (nvme.TemperatureCelsius.HasValue && !info.TemperatureCelsius.HasValue) {
                            info.TemperatureCelsius = nvme.TemperatureCelsius.Value;
                        }
                        if (nvme.CriticalWarning != 0) {
                            info.HealthStatus = "Critical (NVMe)";
                            info.HealthSeverity = 3;
                        } else if (info.HealthSeverity == 0) {
                            info.HealthStatus = "Healthy";
                            info.HealthSeverity = 1;
                        }
                    }
                } catch { }
            }

            var list = new List<StorageDriveHealthInfo>(disksByIndex.Values);
            list.Sort((a, b) => a.DiskIndex.CompareTo(b.DiskIndex));
            return list;
        }
    }
}
