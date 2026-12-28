using System;
using System.Net;
using System.Reflection;
using System.Windows.Forms;
using HMT.Forms;

namespace HMT {
    public static class Program {
        // True when started with --cleanup-on-exit / --temp-run (the PowerShell one-liner's temporary mode).
        internal static bool CleanupOnExit { get; private set; }

        // Prefers the informational version (keeps any prerelease suffix such as 6.4.0-beta.1), then the assembly version.
        internal static string GetDisplayVersion() {
            try {
                var asm = Assembly.GetExecutingAssembly();
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion)) {
                    string v = info.InformationalVersion.Trim();
                    int plus = v.IndexOf('+');
                    if (plus > 0) v = v.Substring(0, plus);
                    if (v.Length > 0) return v;
                }
                var ver = asm.GetName().Version;
                if (ver != null) {
                    return ver.Revision > 0
                        ? string.Format("{0}.{1}.{2}.{3}", ver.Major, ver.Minor, ver.Build, ver.Revision)
                        : string.Format("{0}.{1}.{2}", ver.Major, ver.Minor, ver.Build);
                }
            } catch { }
            return "unknown";
        }

        [STAThread]
        public static int Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Configure Standard Reliable TLS 1.2 / TLS 1.3 / High Performance Networking
            try {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            } catch { }
            try {
                // Isolate TLS 1.3 (12288) so Windows 7 / 8.1 does not throw before TLS 1.2 is enabled
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288;
            } catch { }
            try {
                ServicePointManager.DefaultConnectionLimit = 128;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.UseNagleAlgorithm = false;
            } catch { }

            // Check for cleanup-on-exit flag
            bool cleanupOnExit = false;
            if (args != null && args.Length > 0) {
                foreach (var arg in args) {
                    if (string.Equals(arg, "--cleanup-on-exit", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "--temp-run", StringComparison.OrdinalIgnoreCase)) {
                        cleanupOnExit = true;
                        break;
                    }
                }
            }

            CleanupOnExit = cleanupOnExit;

            // Started by the in-app updater: remove the previous version's file once that process has exited.
            HMT.Updates.UpdateInstaller.FinishUpdateFromArgs(args);

            // The displayed version comes from the assembly itself, which the build stamps from $(Version)
            // (default in HatsMultitool.csproj, overridable with -p:Version=X.Y.Z), so it never needs a separate manual bump.
            string version = GetDisplayVersion();

            // Main Application Loop
            while (true) {
                try {
                    using (var mainMenu = new MainMenuForm(version)) {
                        var result = mainMenu.ShowDialog();
                        if (result != DialogResult.OK) {
                            break;
                        }

                        if (mainMenu.NextAction == "Setup") {
                            if (RunSetupWorkflow()) {
                                break;
                            }
                        } else if (mainMenu.NextAction == "Tools") {
                            using (var toolsMenu = new ToolsForm()) {
                                toolsMenu.ShowDialog();
                            }
                        } else {
                            break;
                        }
                    }
                } catch (Exception ex) {
                    MessageBox.Show("An unexpected error occurred in Hat's Multitool:\n\n" + ex.Message + "\n\n" + ex.StackTrace, "Hat's Multitool Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    break;
                }
            }

            NativeMethods.PerformBackgroundCleanupAndExit(cleanupExe: cleanupOnExit);
            return 0;
        }

        private static bool RunSetupWorkflow() {
            using (var selector = new SetupSelectorForm()) {
                if (selector.ShowDialog() != DialogResult.OK || selector.SelectedModules.Count == 0) {
                    return false;
                }

                var steps = selector.SelectedModules;
                int totalSteps = steps.Count;

                for (int i = 0; i < steps.Count; i++) {
                    string stepName = steps[i];
                    string stepTitle = totalSteps > 1 ? string.Format("{0} ({1}/{2})", stepName, i + 1, totalSteps) : stepName;

                    try {
                        switch (stepName) {
                            case "Time Zone":
                                using (var tz = new TimeZoneForm(stepTitle)) {
                                    tz.ShowDialog();
                                }
                                break;
                            case "Local Accounts":
                                using (var acc = new LocalAccountsForm(stepTitle)) {
                                    acc.ShowDialog();
                                }
                                break;
                            case "System Properties":
                                using (var sp = new SystemPropertiesForm(stepTitle)) {
                                    sp.ShowDialog();
                                }
                                break;
                            case "Setup Options":
                                using (var so = new SetupOptionsForm(stepTitle)) {
                                    so.ShowDialog();
                                }
                                break;
                            case "Bloat Cleanup":
                                using (var bc = new BloatCleanupForm(stepTitle)) {
                                    bc.ShowDialog();
                                }
                                break;
                            case "Programs":
                                using (var prog = new ProgramsForm(stepTitle)) {
                                    prog.ShowDialog();
                                    if (prog.RequestApplicationExit) {
                                        return true;
                                    }
                                }
                                break;
                        }
                    } catch (Exception ex) {
                        MessageBox.Show(string.Format("Error running module '{0}':\n\n{1}", stepName, ex.Message), "Module Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
            return false;
        }
    }
}
