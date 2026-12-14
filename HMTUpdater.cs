using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HMT.Updates {
    // Semantic version (SemVer 2.0 precedence) with an optional 4th numeric part so "6.3.7.0" equals "6.3.7".
    public sealed class SemVersion : IComparable<SemVersion> {
        private static readonly Regex Pattern = new Regex(
            @"^[vV]?(?<nums>\d+(\.\d+){0,3})(-(?<pre>[0-9A-Za-z\-]+(\.[0-9A-Za-z\-]+)*))?(\+[0-9A-Za-z\-\.]*)?$",
            RegexOptions.CultureInvariant);

        public int[] Numbers { get; private set; }   // always 4 entries
        public string[] Prerelease { get; private set; } // empty for a normal release
        public bool IsPrerelease { get { return Prerelease.Length > 0; } }

        private SemVersion() { }

        public static bool TryParse(string text, out SemVersion version) {
            version = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = Pattern.Match(text.Trim());
            if (!m.Success) return false;
            var nums = new int[4];
            var parts = m.Groups["nums"].Value.Split('.');
            for (int i = 0; i < parts.Length; i++) {
                if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out nums[i])) return false;
            }
            version = new SemVersion {
                Numbers = nums,
                Prerelease = m.Groups["pre"].Success ? m.Groups["pre"].Value.Split('.') : new string[0]
            };
            return true;
        }

        public int CompareTo(SemVersion other) {
            if (other == null) return 1;
            for (int i = 0; i < 4; i++) {
                int c = Numbers[i].CompareTo(other.Numbers[i]);
                if (c != 0) return c;
            }
            // A normal release ranks above any prerelease of the same numbers.
            if (!IsPrerelease && !other.IsPrerelease) return 0;
            if (!IsPrerelease) return 1;
            if (!other.IsPrerelease) return -1;
            int n = Math.Min(Prerelease.Length, other.Prerelease.Length);
            for (int i = 0; i < n; i++) {
                string a = Prerelease[i], b = other.Prerelease[i];
                long na, nb;
                bool aNum = IsNumeric(a, out na), bNum = IsNumeric(b, out nb);
                int c;
                if (aNum && bNum) c = na.CompareTo(nb);
                else if (aNum) c = -1;        // numeric identifiers rank below alphanumeric ones
                else if (bNum) c = 1;
                else c = string.CompareOrdinal(a, b);
                if (c != 0) return Math.Sign(c);
            }
            return Prerelease.Length.CompareTo(other.Prerelease.Length);
        }

        private static bool IsNumeric(string s, out long value) {
            value = 0;
            return s.Length > 0 && s.All(char.IsDigit) && long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        public override string ToString() {
            string core = Numbers[3] != 0
                ? string.Join(".", Numbers.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                : string.Join(".", Numbers.Take(3).Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return IsPrerelease ? core + "-" + string.Join(".", Prerelease) : core;
        }
    }

    [DataContract]
    public sealed class GitHubAsset {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string DownloadUrl { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
    }

    [DataContract]
    public sealed class GitHubRelease {
        [DataMember(Name = "tag_name")] public string TagName { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "body")] public string Body { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
        [DataMember(Name = "html_url")] public string HtmlUrl { get; set; }
        [DataMember(Name = "published_at")] public string PublishedAt { get; set; }
        [DataMember(Name = "assets")] public List<GitHubAsset> Assets { get; set; }
    }

    public enum UpdateCheckStatus { UpToDate, UpdateAvailable, Failed }

    public sealed class UpdateCheckResult {
        public UpdateCheckStatus Status { get; set; }
        public SemVersion LatestVersion { get; set; }
        public string AssetName { get; set; }
        public string DownloadUrl { get; set; }
        public long AssetSize { get; set; }
        public string ReleaseNotes { get; set; }
        public string ReleasePageUrl { get; set; }
        public string PublishedAt { get; set; }
        public string ErrorMessage { get; set; }
        public bool FromFallback { get; set; }
    }

    // Checks GitHub Releases for a newer version and downloads it. All network calls are async with timeouts.
    public static class UpdateService {
        public const string RepoOwner = "TylerHats";
        public const string RepoName = "Hats-Multitool";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/" + RepoOwner + "/" + RepoName + "/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases/latest";
        // Used only when the GitHub API cannot be reached or is rate limited (60 requests/hour per IP when unauthenticated).
        public const string FallbackVersionUrl = "https://hatsthings.com/MultitoolFiles/HatsMultitoolVersion.txt";

        private static readonly Regex ExeAssetPattern = new Regex(@"^Hats-Multitool-v?\d[0-9A-Za-z.\-]*\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static GitHubRelease ParseRelease(string json) {
            var serializer = new DataContractJsonSerializer(typeof(GitHubRelease));
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json))) {
                return (GitHubRelease)serializer.ReadObject(ms);
            }
        }

        public static GitHubAsset SelectExeAsset(IEnumerable<GitHubAsset> assets) {
            if (assets == null) return null;
            var list = assets.Where(a => a != null && !string.IsNullOrEmpty(a.Name) && !string.IsNullOrEmpty(a.DownloadUrl)).ToList();
            return list.FirstOrDefault(a => ExeAssetPattern.IsMatch(a.Name))
                ?? list.FirstOrDefault(a => a.Name.StartsWith("Hats-Multitool", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        // Plain-text summary of the Markdown release notes for display in a text box.
        public static string SummarizeNotes(string markdown, int maxLength = 4000) {
            if (string.IsNullOrWhiteSpace(markdown)) return "No release notes were provided for this release.";
            string text = markdown.Replace("\r\n", "\n");
            text = Regex.Replace(text, @"<!--.*?-->", "", RegexOptions.Singleline);
            text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)", "");                  // images
            text = Regex.Replace(text, @"\[([^\]]+)\]\(([^)]+)\)", "$1");              // links -> link text
            text = Regex.Replace(text, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline); // headings
            text = Regex.Replace(text, @"^\s*[-*+]\s+", "• ", RegexOptions.Multiline);    // bullets
            text = Regex.Replace(text, @"(\*\*|__)(.+?)\1", "$2");
            text = Regex.Replace(text, @"`([^`]+)`", "$1");
            text = Regex.Replace(text, @"<[^>]+>", "");
            text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
            if (text.Length > maxLength) text = text.Substring(0, maxLength).TrimEnd() + "…";
            return text.Replace("\n", Environment.NewLine);
        }

        // Decides the outcome of a check from an already-fetched release. Separate from the network call so it can be tested.
        public static UpdateCheckResult Evaluate(GitHubRelease release, string currentVersion) {
            if (release == null) return Fail("GitHub returned an empty release.");
            if (release.Draft || release.Prerelease) return Fail("The latest GitHub release is a draft or prerelease, so it was ignored.");
            SemVersion latest, current;
            if (!SemVersion.TryParse(release.TagName, out latest)) return Fail("Could not read the version of the latest release (" + release.TagName + ").");
            if (latest.IsPrerelease) return Fail("The latest GitHub release is a prerelease, so it was ignored.");
            if (!SemVersion.TryParse(currentVersion, out current)) return Fail("Could not read the running version (" + currentVersion + ").");
            if (latest.CompareTo(current) <= 0) {
                return new UpdateCheckResult { Status = UpdateCheckStatus.UpToDate, LatestVersion = latest, ReleasePageUrl = release.HtmlUrl };
            }
            var asset = SelectExeAsset(release.Assets);
            if (asset == null) return Fail("Version " + latest + " is out, but its release has no Hat's Multitool .exe attached yet.");
            return new UpdateCheckResult {
                Status = UpdateCheckStatus.UpdateAvailable,
                LatestVersion = latest,
                AssetName = asset.Name,
                DownloadUrl = asset.DownloadUrl,
                AssetSize = asset.Size,
                ReleaseNotes = SummarizeNotes(release.Body),
                ReleasePageUrl = string.IsNullOrEmpty(release.HtmlUrl) ? ReleasesPageUrl : release.HtmlUrl,
                PublishedAt = release.PublishedAt
            };
        }

        private static UpdateCheckResult Fail(string message) {
            return new UpdateCheckResult { Status = UpdateCheckStatus.Failed, ErrorMessage = message, ReleasePageUrl = ReleasesPageUrl };
        }

        private static HttpClient CreateClient(TimeSpan timeout) {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HatsMultitool-Updater/" + Program.GetDisplayVersion().Replace(' ', '_'));
            return client;
        }

        public static async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken token) {
            string apiError;
            try {
                using (var client = CreateClient(TimeSpan.FromSeconds(15)))
                using (var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl)) {
                    req.Headers.Accept.ParseAdd("application/vnd.github+json");
                    req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                    using (var resp = await client.SendAsync(req, token).ConfigureAwait(false)) {
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode) {
                            return Evaluate(ParseRelease(body), currentVersion);
                        }
                        if (resp.StatusCode == HttpStatusCode.NotFound) {
                            return Fail("No published release was found on GitHub.");
                        }
                        IEnumerable<string> remaining;
                        bool rateLimited = (int)resp.StatusCode == 429 ||
                            ((int)resp.StatusCode == 403 && resp.Headers.TryGetValues("X-RateLimit-Remaining", out remaining) && remaining.FirstOrDefault() == "0");
                        apiError = rateLimited
                            ? "GitHub's update check limit for your network has been reached (60 checks per hour)."
                            : "GitHub returned HTTP " + (int)resp.StatusCode + ".";
                    }
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch (Exception ex) {
                apiError = DescribeNetworkError(ex);
            }

            // Secondary fallback: GitHub /releases/latest HTTP redirect header avoids GitHub API 60/hr limit
            try {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) }) {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("HatsMultitool-Updater/" + Program.GetDisplayVersion().Replace(' ', '_'));
                    using (var req = new HttpRequestMessage(HttpMethod.Get, ReleasesPageUrl))
                    using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)) {
                        int code = (int)resp.StatusCode;
                        if (code >= 300 && code < 400 && resp.Headers.Location != null) {
                            string loc = resp.Headers.Location.IsAbsoluteUri
                                ? resp.Headers.Location.ToString()
                                : new Uri(new Uri(ReleasesPageUrl), resp.Headers.Location).ToString();
                            var mTag = Regex.Match(loc, @"/releases/tag/([vV]?\d[^/?#]+)$", RegexOptions.CultureInvariant);
                            SemVersion latest, current;
                            if (mTag.Success && SemVersion.TryParse(mTag.Groups[1].Value, out latest) && !latest.IsPrerelease &&
                                SemVersion.TryParse(currentVersion, out current)) {
                                if (latest.CompareTo(current) <= 0) {
                                    return new UpdateCheckResult { Status = UpdateCheckStatus.UpToDate, LatestVersion = latest, FromFallback = true, ReleasePageUrl = loc };
                                }
                                string tag = "v" + latest;
                                string asset = "Hats-Multitool-" + tag + ".exe";
                                return new UpdateCheckResult {
                                    Status = UpdateCheckStatus.UpdateAvailable,
                                    LatestVersion = latest,
                                    AssetName = asset,
                                    DownloadUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases/download/" + tag + "/" + asset,
                                    ReleaseNotes = "Release notes could not be loaded (" + apiError.TrimEnd('.') + "). See the release page for details.",
                                    ReleasePageUrl = loc,
                                    FromFallback = true
                                };
                            }
                        }
                    }
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch { }

            // Tertiary fallback: the version file on hatsthings.com plus the standard GitHub download URL. Signature checks still apply.
            try {
                using (var client = CreateClient(TimeSpan.FromSeconds(10))) {
                    string text = (await client.GetStringAsync(FallbackVersionUrl).ConfigureAwait(false)).Trim();
                    SemVersion latest, current;
                    if (!SemVersion.TryParse(text, out latest) || latest.IsPrerelease) return Fail(apiError + " The backup version check also failed.");
                    if (!SemVersion.TryParse(currentVersion, out current)) return Fail("Could not read the running version (" + currentVersion + ").");
                    if (latest.CompareTo(current) <= 0) {
                        return new UpdateCheckResult { Status = UpdateCheckStatus.UpToDate, LatestVersion = latest, FromFallback = true, ReleasePageUrl = ReleasesPageUrl };
                    }
                    string tag = "v" + latest;
                    string asset = "Hats-Multitool-" + tag + ".exe";
                    return new UpdateCheckResult {
                        Status = UpdateCheckStatus.UpdateAvailable,
                        LatestVersion = latest,
                        AssetName = asset,
                        DownloadUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases/download/" + tag + "/" + asset,
                        ReleaseNotes = "Release notes could not be loaded (" + apiError.TrimEnd('.') + "). See the release page for details.",
                        ReleasePageUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases/tag/" + tag,
                        FromFallback = true
                    };
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch (Exception ex) {
                return Fail(apiError + " The backup version check also failed: " + DescribeNetworkError(ex));
            }
        }

        public static string DescribeNetworkError(Exception ex) {
            if (ex is TaskCanceledException || ex is OperationCanceledException) return "The connection timed out.";
            var web = ex as WebException ?? ex.InnerException as WebException ?? (ex.InnerException != null ? ex.InnerException.InnerException as WebException : null);
            if (web != null && web.Status == WebExceptionStatus.NameResolutionFailure) return "Could not reach the internet (DNS lookup failed).";
            if (web != null && web.Status == WebExceptionStatus.ConnectFailure) return "Could not connect to the update server.";
            var inner = ex;
            while (inner.InnerException != null) inner = inner.InnerException;
            return "Network error: " + inner.Message;
        }

        public static async Task DownloadAsync(string url, string destination, IProgress<int> progress, CancellationToken token) {
            using (var client = CreateClient(TimeSpan.FromMinutes(10)))
            using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)) {
                if (!resp.IsSuccessStatusCode) throw new IOException("The download failed with HTTP " + (int)resp.StatusCode + ".");
                long? total = resp.Content.Headers.ContentLength;
                using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var dst = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    var buffer = new byte[81920];
                    long done = 0;
                    int read, lastPct = -1;
                    while ((read = await src.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0) {
                        await dst.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                        done += read;
                        if (done > 256L * 1024 * 1024) throw new IOException("The download is larger than expected and was stopped.");
                        if (progress != null && total.HasValue && total.Value > 0) {
                            int pct = (int)(done * 100 / total.Value);
                            if (pct != lastPct) { lastPct = pct; progress.Report(pct); }
                        }
                    }
                }
            }
        }
    }

    public sealed class SignatureCheckResult {
        public bool IsTrusted { get; set; }
        public string Message { get; set; }
        public string SignerSubject { get; set; }
    }

    // Authenticode verification: WinVerifyTrust decides whether the signature is valid and chains to a trusted root
    // (with revocation checking), then the signer certificate must match the publisher pin below.
    public static class AuthenticodeVerifier {
        // Publisher pin. Matched against the signer certificate's subject CN and O exactly (not the thumbprint), so renewing
        // the EV certificate keeps working as long as it is issued to the same organisation. Keep in sync with OneLineRun.ps1.
        public const string ExpectedPublisherCN = "Hat's Things LLC";
        public const string ExpectedPublisherO = "Hat's Things LLC";

        // Parses X500DistinguishedName.Decode(UseNewLines | DoNotUseQuotes | DoNotUsePlusSign) output into attribute pairs.
        public static Dictionary<string, List<string>> ParseRdnLines(string decoded) {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(decoded)) return result;
            foreach (var raw in decoded.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string key = raw.Substring(0, eq).Trim();
                string value = raw.Substring(eq + 1).Trim();
                List<string> list;
                if (!result.TryGetValue(key, out list)) { list = new List<string>(); result[key] = list; }
                list.Add(value);
            }
            return result;
        }

        public static bool MatchesPublisherPin(Dictionary<string, List<string>> subject) {
            List<string> cn, o;
            return subject.TryGetValue("CN", out cn) && cn.Count == 1 && string.Equals(cn[0], ExpectedPublisherCN, StringComparison.Ordinal)
                && subject.TryGetValue("O", out o) && o.Count == 1 && string.Equals(o[0], ExpectedPublisherO, StringComparison.Ordinal);
        }

        public static SignatureCheckResult Verify(string path) {
            uint trust = WinTrust.VerifyFile(path);
            if (trust != 0) {
                return new SignatureCheckResult { IsTrusted = false, Message = DescribeTrustError(trust) };
            }
            X509Certificate2 signer;
            try {
                signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
            } catch (Exception ex) {
                return new SignatureCheckResult { IsTrusted = false, Message = "The signer certificate could not be read: " + ex.Message };
            }
            using (signer as IDisposable) {
                string decoded = signer.SubjectName.Decode(X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUseQuotes | X500DistinguishedNameFlags.DoNotUsePlusSign);
                var subject = ParseRdnLines(decoded);
                if (!MatchesPublisherPin(subject)) {
                    return new SignatureCheckResult {
                        IsTrusted = false,
                        SignerSubject = signer.Subject,
                        Message = "The file is signed, but not by the expected publisher (" + ExpectedPublisherCN + "). Signed by: " + signer.Subject
                    };
                }
                string prodName = string.Empty;
                try { prodName = FileVersionInfo.GetVersionInfo(path).ProductName ?? string.Empty; } catch { }
                if (prodName.IndexOf("Hat's Multitool", StringComparison.OrdinalIgnoreCase) < 0) {
                    return new SignatureCheckResult {
                        IsTrusted = false,
                        SignerSubject = signer.Subject,
                        Message = "The signed file's ProductName is not Hat's Multitool (found: " + prodName + ")."
                    };
                }
                return new SignatureCheckResult { IsTrusted = true, SignerSubject = signer.Subject, Message = "Valid signature from " + ExpectedPublisherCN + "." };
            }
        }

        public static string DescribeTrustError(uint code) {
            switch (code) {
                case 0x800B0100: return "The file is not digitally signed.";
                case 0x80096010: return "The file's signature does not match its contents (it was modified or corrupted).";
                case 0x800B010C: return "The signing certificate has been revoked.";
                case 0x800B0111: return "The signing certificate is explicitly distrusted on this PC.";
                case 0x800B0109: return "The signature does not chain to a trusted root certificate.";
                case 0x800B0101: return "The signing certificate has expired and the signature has no valid timestamp.";
                case 0x80092013:
                case 0x800B010E: return "Windows could not check whether the signing certificate was revoked (certificate revocation servers unreachable).";
                case 0x800B0004: return "The file's publisher is not trusted on this PC.";
                default: return string.Format("Windows rejected the file's signature (error 0x{0:X8}).", code);
            }
        }

        private static class WinTrust {
            private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            private const uint WTD_UI_NONE = 2;
            private const uint WTD_REVOKE_WHOLECHAIN = 1;
            private const uint WTD_CHOICE_FILE = 1;
            private const uint WTD_STATEACTION_VERIFY = 1;
            private const uint WTD_STATEACTION_CLOSE = 2;
            private const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct WINTRUST_FILE_INFO {
                public uint cbStruct;
                [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
                public IntPtr hFile;
                public IntPtr pgKnownSubject;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct WINTRUST_DATA {
                public uint cbStruct;
                public IntPtr pPolicyCallbackData;
                public IntPtr pSIPClientData;
                public uint dwUIChoice;
                public uint fdwRevocationChecks;
                public uint dwUnionChoice;
                public IntPtr pFile;
                public uint dwStateAction;
                public IntPtr hWVTStateData;
                public IntPtr pwszURLReference;
                public uint dwProvFlags;
                public uint dwUIContext;
                public IntPtr pSignatureSettings;
            }

            [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
            private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

            public static uint VerifyFile(string path) {
                var fileInfo = new WINTRUST_FILE_INFO {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                    pcwszFilePath = path
                };
                IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                IntPtr pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_DATA)));
                try {
                    Marshal.StructureToPtr(fileInfo, pFile, false);
                    var data = new WINTRUST_DATA {
                        cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                        dwUIChoice = WTD_UI_NONE,
                        fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                        dwUnionChoice = WTD_CHOICE_FILE,
                        pFile = pFile,
                        dwStateAction = WTD_STATEACTION_VERIFY,
                        dwProvFlags = WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
                    };
                    Marshal.StructureToPtr(data, pData, false);
                    // INVALID_HANDLE_VALUE: no UI may be shown.
                    uint result = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, pData);
                    data = (WINTRUST_DATA)Marshal.PtrToStructure(pData, typeof(WINTRUST_DATA));
                    data.dwStateAction = WTD_STATEACTION_CLOSE;
                    Marshal.StructureToPtr(data, pData, true);
                    WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, pData);
                    return result;
                } finally {
                    Marshal.FreeHGlobal(pData);
                    Marshal.DestroyStructure(pFile, typeof(WINTRUST_FILE_INFO));
                    Marshal.FreeHGlobal(pFile);
                }
            }
        }
    }

    // Swaps the running executable for a verified download and relaunches it.
    // Windows allows renaming (not deleting) a running .exe, so the swap happens before this process exits:
    //   1. current.exe -> current.exe.bak, verified download -> current.exe (rolled back if either step fails)
    //   2. start the new exe (inherits this process's elevation) with --finish-update <pid> <path to remove>
    //   3. this process exits; the new one waits for it and deletes the .bak.
    // If the folder name is the one-liner's versioned name (Hats-Multitool-vX.Y.Z.exe), the new file keeps its own
    // versioned name instead, and the old file is the one removed afterwards.
    public static class UpdateInstaller {
        public const string FinishUpdateArg = "--finish-update";
        private static readonly Regex VersionedName = new Regex(@"^Hats-Multitool-v\d[0-9A-Za-z.\-]*\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string CurrentExePath {
            get { return Process.GetCurrentProcess().MainModule.FileName; }
        }

        // Returns null if the folder is writable, otherwise a user-facing reason.
        public static string CheckFolderWritable(string folder) {
            string probe = Path.Combine(folder, ".hmt-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return null;
            } catch (UnauthorizedAccessException) {
                return "Hat's Multitool can't write to the folder it's running from (" + folder + ").";
            } catch (IOException ex) {
                return "Hat's Multitool can't write to the folder it's running from (" + folder + "): " + ex.Message;
            }
        }

        public static string NewDownloadPath(string folder) {
            return Path.Combine(folder, ".Hats-Multitool-update-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".download");
        }

        // Plans where the new exe goes and what gets removed afterwards. Pure, for testing.
        public static void PlanSwap(string currentPath, string assetName, Func<string, bool> fileExists,
                                    out string targetPath, out string backupPath, out string removeAfterPath) {
            string folder = Path.GetDirectoryName(currentPath);
            string currentName = Path.GetFileName(currentPath);
            string safeAsset = Path.GetFileName(assetName ?? "");
            if (VersionedName.IsMatch(currentName) && VersionedName.IsMatch(safeAsset) &&
                !string.Equals(currentName, safeAsset, StringComparison.OrdinalIgnoreCase) &&
                !fileExists(Path.Combine(folder, safeAsset))) {
                targetPath = Path.Combine(folder, safeAsset);
                backupPath = null;
                removeAfterPath = currentPath;
            } else {
                targetPath = currentPath;
                backupPath = currentPath + ".bak";
                removeAfterPath = backupPath;
            }
        }

        private static void TryDeleteWithRetry(string path, int attempts = 5, int delayMs = 150) {
            if (string.IsNullOrEmpty(path)) return;
            for (int i = 0; i < attempts; i++) {
                try {
                    if (!File.Exists(path)) return;
                    File.Delete(path);
                    return;
                } catch (IOException) {
                    if (i + 1 < attempts) Thread.Sleep(delayMs);
                } catch (UnauthorizedAccessException) {
                    if (i + 1 < attempts) Thread.Sleep(delayMs);
                } catch {
                    return;
                }
            }
        }

        private static void MoveOrCopyWithFallback(string source, string destination) {
            try {
                if (File.Exists(destination)) File.Delete(destination);
                File.Move(source, destination);
            } catch (IOException) {
                try {
                    File.Copy(source, destination, true);
                } catch {
                    TryDeleteWithRetry(destination);
                    throw;
                }
                TryDeleteWithRetry(source);
            }
        }

        // Throws on failure, after restoring the original exe. On success the caller must exit immediately.
        public static void SwapAndLaunch(string verifiedDownload, string assetName, bool cleanupOnExit) {
            string current = CurrentExePath;
            string target, backup, removeAfter;
            PlanSwap(current, assetName, File.Exists, out target, out backup, out removeAfter);

            SignatureCheckResult stagedSig = AuthenticodeVerifier.Verify(verifiedDownload);
            if (!stagedSig.IsTrusted) {
                throw new InvalidOperationException("Staged update failed Authenticode verification before swap: " + stagedSig.Message);
            }

            if (backup != null) {
                if (File.Exists(backup)) File.Delete(backup);
                File.Move(current, backup);
                try {
                    MoveOrCopyWithFallback(verifiedDownload, target);
                } catch {
                    TryDeleteWithRetry(target);
                    File.Move(backup, current);
                    throw;
                }
            } else {
                try {
                    MoveOrCopyWithFallback(verifiedDownload, target);
                } catch {
                    TryDeleteWithRetry(target);
                    throw;
                }
            }

            var psi = new ProcessStartInfo {
                FileName = target,
                WorkingDirectory = Path.GetDirectoryName(target),
                UseShellExecute = false,
                Arguments = (cleanupOnExit ? "--cleanup-on-exit " : "") + FinishUpdateArg + " " +
                            Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + " \"" + removeAfter + "\""
            };
            try {
                SignatureCheckResult targetSig = AuthenticodeVerifier.Verify(target);
                if (!targetSig.IsTrusted) {
                    throw new InvalidOperationException("Target executable failed final Authenticode verification right before launch: " + targetSig.Message);
                }
                Process started = null;
                try {
                    started = Process.Start(psi);
                } catch (Win32Exception ex) when (ex.NativeErrorCode == 740) {
                    // ERROR_ELEVATION_REQUIRED: only possible if this process somehow isn't elevated; ask via UAC.
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    started = Process.Start(psi);
                }
                if (started == null) {
                    throw new InvalidOperationException("Windows did not start the updated executable.");
                }
                started.Dispose();
            } catch {
                // Put everything back so the original exe is still where the user left it.
                if (backup != null) {
                    try {
                        if (File.Exists(target)) MoveOrCopyWithFallback(target, verifiedDownload);
                    } catch {
                        TryDeleteWithRetry(target);
                    }
                    try {
                        if (File.Exists(backup) && !File.Exists(current)) File.Move(backup, current);
                    } catch { }
                } else {
                    TryDeleteWithRetry(target);
                }
                throw;
            }
        }

        // Called at startup by the new version: waits for the old process, then removes the leftover file.
        public static void FinishUpdateFromArgs(string[] args) {
            if (args == null) return;
            int idx = Array.FindIndex(args, a => string.Equals(a, FinishUpdateArg, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 || idx + 2 >= args.Length) return;
            int pid;
            if (!int.TryParse(args[idx + 1], out pid)) return;
            string leftover = args[idx + 2];
            var thread = new Thread(() => {
                try {
                    string self = CurrentExePath;
                    if (!IsSafeLeftover(self, leftover)) return;
                    try {
                        using (var old = Process.GetProcessById(pid)) { old.WaitForExit(30000); }
                    } catch (ArgumentException) { /* already gone */ }
                    for (int i = 0; i < 10 && File.Exists(leftover); i++) {
                        try { File.Delete(leftover); } catch { Thread.Sleep(500); }
                    }
                } catch { }
            }) { IsBackground = true };
            thread.Start();
        }

        // Only ever delete a Hat's Multitool exe or its .bak sitting next to the running exe, never the running exe itself.
        public static bool IsSafeLeftover(string selfPath, string leftover) {
            if (string.IsNullOrWhiteSpace(leftover) || string.IsNullOrWhiteSpace(selfPath)) return false;
            string full, self;
            try { full = Path.GetFullPath(leftover); self = Path.GetFullPath(selfPath); } catch { return false; }
            if (string.Equals(full, self, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetDirectoryName(self), StringComparison.OrdinalIgnoreCase)) return false;
            string name = Path.GetFileName(full);
            return string.Equals(name, Path.GetFileName(self) + ".bak", StringComparison.OrdinalIgnoreCase)
                || VersionedName.IsMatch(name);
        }
    }
}
