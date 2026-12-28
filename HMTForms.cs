using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using HMT.Engines;
using HMT.Tools;
using HMT.Updates;
using Microsoft.Win32;

namespace HMT.Forms {
    // --- Global Dark Theme & High-DPI Scaling Engine ---
    public static class DarkTheme {
        public static readonly Color Background = Color.FromArgb(47, 49, 54);
        public static readonly Color Surface = Color.FromArgb(32, 34, 37);
        public static readonly Color SurfaceHighlight = Color.FromArgb(54, 57, 63);
        public static readonly Color Border = Color.FromArgb(64, 68, 75);
        public static readonly Color TextMain = Color.FromArgb(217, 217, 217);
        public static readonly Color TextMuted = Color.FromArgb(160, 160, 160);
        public static readonly Color AccentPrimary = Color.FromArgb(88, 101, 242);
        public static readonly Color AccentPurple = Color.FromArgb(111, 31, 222);
        public static readonly Color AccentSuccess = Color.FromArgb(43, 138, 78);
        public static readonly Color AccentDanger = Color.FromArgb(175, 52, 52);
        public static readonly Color AccentWarning = Color.FromArgb(217, 160, 30);

        public static float ScaleFactor { get; private set; }
        public static Icon AppIcon { get; private set; }
        public static Image AppLogoImage { get; private set; }

        static DarkTheme() {
            try {
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) {
                    ScaleFactor = g.DpiX / 96.0f;
                }
            } catch {
                ScaleFactor = 1.0f;
            }
            if (ScaleFactor < 0.75f) ScaleFactor = 1.0f;

            // Load high-resolution embedded icon
            try {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("HMTIcon.ico")) {
                    if (stream != null) {
                        AppIcon = new Icon(stream);
                    }
                }
            } catch { }

            if (AppIcon == null) {
                try {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    AppIcon = Icon.ExtractAssociatedIcon(exePath);
                } catch { }
            }

            // Load high-resolution embedded PNG logo
            try {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("HMTIcon.png")) {
                    if (stream != null) {
                        AppLogoImage = Image.FromStream(stream);
                    }
                }
            } catch { }

            if (AppLogoImage == null && AppIcon != null) {
                try {
                    AppLogoImage = AppIcon.ToBitmap();
                } catch { }
            }
        }

        public static int Scale(int value) {
            return (int)Math.Round(value * ScaleFactor);
        }

        public static Size Scale(Size size) {
            return new Size(Scale(size.Width), Scale(size.Height));
        }

        public static Point Scale(Point point) {
            return new Point(Scale(point.X), Scale(point.Y));
        }

        public static Padding Scale(Padding pad) {
            return new Padding(Scale(pad.Left), Scale(pad.Top), Scale(pad.Right), Scale(pad.Bottom));
        }

        public static Font GetScaledFont(float sizeInPixels, FontStyle style = FontStyle.Regular, string family = "Segoe UI") {
            float scaled = (float)Math.Max(8.0, Math.Round(sizeInPixels * ScaleFactor));
            return new Font(family, scaled, style, GraphicsUnit.Pixel);
        }

        private static void DisableMnemonicsRecursive(Control parent) {
            if (parent == null) return;
            foreach (Control child in parent.Controls) {
                if (child is Label lbl) {
                    lbl.UseMnemonic = false;
                } else if (child is ButtonBase btn) {
                    btn.UseMnemonic = false;
                }
                if (child.HasChildren) {
                    DisableMnemonicsRecursive(child);
                }
            }
        }

        public static void ApplyDarkTitleBar(Form form) {
            if (form == null || form.IsDisposed) return;
            DisableMnemonicsRecursive(form);
            try {
                int useImmersiveDarkMode = 20;
                int trueValue = 1;
                NativeMethods.DwmSetWindowAttribute(form.Handle, useImmersiveDarkMode, ref trueValue, sizeof(int));
            } catch {
                try {
                    int useImmersiveDarkMode = 19;
                    int trueValue = 1;
                    NativeMethods.DwmSetWindowAttribute(form.Handle, useImmersiveDarkMode, ref trueValue, sizeof(int));
                } catch { }
            }
        }

        public static void StyleButton(Button btn, Color baseColor) {
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = baseColor;
            btn.ForeColor = Color.White;
            btn.Cursor = Cursors.Hand;
            btn.UseMnemonic = false;
            btn.Font = GetScaledFont(11f, FontStyle.Bold);

            btn.MouseEnter += (s, e) => {
                btn.BackColor = ControlPaint.Light(baseColor, 0.15f);
            };
            btn.MouseLeave += (s, e) => {
                btn.BackColor = baseColor;
            };
        }

        public static void LaunchModelessForm(Func<Form> formFactory) {
            var thread = new Thread(() => {
                try {
                    var form = formFactory();
                    Application.Run(form);
                } catch { }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public static string ShowPromptDialog(string prompt, string title, string defaultText = "") {
            using (var form = new Form()) {
                form.Text = title;
                form.BackColor = Background;
                form.AutoScaleDimensions = new SizeF(96F, 96F);
                form.AutoScaleMode = AutoScaleMode.None;
                form.ClientSize = Scale(new Size(420, 150));
                form.StartPosition = FormStartPosition.CenterParent;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.Icon = AppIcon;
                form.Font = GetScaledFont(12f);

                var lbl = new Label {
                    Text = prompt,
                    ForeColor = TextMain,
                    Location = Scale(new Point(18, 16)),
                    Size = Scale(new Size(384, 20)),
                    Font = GetScaledFont(11f, FontStyle.Bold)
                };
                form.Controls.Add(lbl);

                var txt = new DarkTextBox {
                    Location = Scale(new Point(18, 42)),
                    Size = Scale(new Size(384, 26)),
                    Text = defaultText
                };
                form.Controls.Add(txt);

                var btnOk = new Button {
                    Text = "OK",
                    Location = Scale(new Point(190, 92)),
                    Size = Scale(new Size(100, 36)),
                    DialogResult = DialogResult.OK
                };
                StyleButton(btnOk, AccentSuccess);
                form.Controls.Add(btnOk);
                form.AcceptButton = btnOk;

                var btnCancel = new Button {
                    Text = "Cancel",
                    Location = Scale(new Point(302, 92)),
                    Size = Scale(new Size(100, 36)),
                    DialogResult = DialogResult.Cancel
                };
                StyleButton(btnCancel, SurfaceHighlight);
                form.Controls.Add(btnCancel);
                form.CancelButton = btnCancel;

                ApplyDarkTitleBar(form);

                if (form.ShowDialog() == DialogResult.OK) {
                    return txt.Text.Trim();
                }
                return string.Empty;
            }
        }

        public static void ShowStyledMessageBox(string title, string message, bool isSuccess = true) {
            using (var form = new Form()) {
                form.Text = title;
                form.BackColor = Background;
                form.AutoScaleDimensions = new SizeF(96F, 96F);
                form.AutoScaleMode = AutoScaleMode.None;
                form.ClientSize = Scale(new Size(460, 185));
                form.StartPosition = FormStartPosition.CenterScreen;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.Icon = AppIcon;
                form.Font = GetScaledFont(11f);

                var pic = new PictureBox {
                    Size = Scale(new Size(38, 38)),
                    Location = Scale(new Point(18, 18)),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Image = AppLogoImage
                };
                form.Controls.Add(pic);

                var lblTitle = new Label {
                    Text = title,
                    Font = GetScaledFont(12f, FontStyle.Bold),
                    ForeColor = isSuccess ? AccentSuccess : AccentDanger,
                    Location = Scale(new Point(68, 16)),
                    Size = Scale(new Size(372, 24)),
                    UseMnemonic = false
                };
                form.Controls.Add(lblTitle);

                var lblMsg = new Label {
                    Text = message,
                    Font = GetScaledFont(10f),
                    ForeColor = TextMain,
                    Location = Scale(new Point(68, 44)),
                    Size = Scale(new Size(372, 75)),
                    UseMnemonic = false
                };
                form.Controls.Add(lblMsg);

                var btnOk = new Button {
                    Text = "OK",
                    Location = Scale(new Point(330, 130)),
                    Size = Scale(new Size(110, 36)),
                    DialogResult = DialogResult.OK,
                    UseMnemonic = false
                };
                StyleButton(btnOk, isSuccess ? AccentSuccess : AccentPrimary);
                form.Controls.Add(btnOk);
                form.AcceptButton = btnOk;

                ApplyDarkTitleBar(form);
                form.ShowDialog();
            }
        }
    }

    public class DarkMenuColorTable : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground { get { return DarkTheme.Surface; } }
        public override Color ImageMarginGradientBegin { get { return DarkTheme.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return DarkTheme.Surface; } }
        public override Color ImageMarginGradientEnd { get { return DarkTheme.Surface; } }
        public override Color MenuBorder { get { return DarkTheme.Border; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return DarkTheme.SurfaceHighlight; } }
        public override Color MenuStripGradientBegin { get { return DarkTheme.Surface; } }
        public override Color MenuStripGradientEnd { get { return DarkTheme.Surface; } }
        public override Color MenuItemSelectedGradientBegin { get { return DarkTheme.SurfaceHighlight; } }
        public override Color MenuItemSelectedGradientEnd { get { return DarkTheme.SurfaceHighlight; } }
        public override Color MenuItemPressedGradientBegin { get { return DarkTheme.SurfaceHighlight; } }
        public override Color MenuItemPressedGradientEnd { get { return DarkTheme.SurfaceHighlight; } }
        public override Color SeparatorDark { get { return DarkTheme.Border; } }
        public override Color SeparatorLight { get { return DarkTheme.Border; } }
    }

    // --- Main Menu Form ---
    public class MainMenuForm : Form {
        public string NextAction { get; private set; }
        private readonly string appVersion;

        public MainMenuForm(string version) {
            this.appVersion = version;
            this.Text = "Hat's Multitool";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(320, 290));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            // Header Container
            var pnlHeader = new Panel {
                Location = new Point(0, 0),
                Size = DarkTheme.Scale(new Size(320, 80)),
                BackColor = Color.Transparent
            };
            this.Controls.Add(pnlHeader);

            var picLogo = new PictureBox {
                Size = DarkTheme.Scale(new Size(48, 48)),
                Location = DarkTheme.Scale(new Point(35, 16)),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = DarkTheme.AppLogoImage
            };
            pnlHeader.Controls.Add(picLogo);

            var lblTitle = new Label {
                Text = "Hat's Multitool",
                Font = DarkTheme.GetScaledFont(16f, FontStyle.Bold),
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(90, 16)),
                Size = DarkTheme.Scale(new Size(195, 26))
            };
            pnlHeader.Controls.Add(lblTitle);

            var lblSubtitle = new Label {
                Text = "v" + appVersion + " • Setup & Diagnostic Suite",
                Font = DarkTheme.GetScaledFont(10f),
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(90, 42)),
                Size = DarkTheme.Scale(new Size(195, 20)),
                UseMnemonic = false
            };
            pnlHeader.Controls.Add(lblSubtitle);

            int y = 92;
            var btnSetup = new Button {
                Text = "PC Setup & Config",
                Location = DarkTheme.Scale(new Point(40, y)),
                Size = DarkTheme.Scale(new Size(240, 48)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnSetup, DarkTheme.AccentPurple);
            btnSetup.Click += (s, e) => {
                this.NextAction = "Setup";
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnSetup);

            y += 58;
            var btnTools = new Button {
                Text = "Tools & Troubleshooting",
                Location = DarkTheme.Scale(new Point(40, y)),
                Size = DarkTheme.Scale(new Size(240, 48)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnTools, DarkTheme.AccentPrimary);
            btnTools.Click += (s, e) => {
                this.NextAction = "Tools";
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnTools);

            y += 58;
            var btnAbout = new Button {
                Text = "About",
                Location = DarkTheme.Scale(new Point(40, y)),
                Size = DarkTheme.Scale(new Size(115, 42))
            };
            DarkTheme.StyleButton(btnAbout, DarkTheme.SurfaceHighlight);
            btnAbout.Click += (s, e) => DarkTheme.LaunchModelessForm(() => new AboutForm(appVersion));
            this.Controls.Add(btnAbout);

            var btnExit = new Button {
                Text = "Exit",
                Location = DarkTheme.Scale(new Point(165, y)),
                Size = DarkTheme.Scale(new Size(115, 42))
            };
            DarkTheme.StyleButton(btnExit, DarkTheme.SurfaceHighlight);
            btnExit.Click += (s, e) => {
                this.NextAction = "Exit";
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };
            this.Controls.Add(btnExit);

            this.ClientSize = DarkTheme.Scale(new Size(320, y + 55));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- About Form ---
    public class AboutForm : Form {
        public AboutForm(string version) {
            this.Text = "About Hat's Multitool";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(320, 390));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var picLogo = new PictureBox {
                Size = DarkTheme.Scale(new Size(100, 100)),
                Location = DarkTheme.Scale(new Point(110, 20)),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = DarkTheme.AppLogoImage
            };
            this.Controls.Add(picLogo);

            int y = 135;
            var lblTitle = new Label {
                Text = "Hat's Multitool",
                Font = DarkTheme.GetScaledFont(22f, FontStyle.Bold),
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(0, y)),
                Size = DarkTheme.Scale(new Size(320, 32)),
                TextAlign = ContentAlignment.MiddleCenter
            };
            this.Controls.Add(lblTitle);
            
            y += 38;
            var lblVersion = new Label {
                Text = "v" + version,
                Font = DarkTheme.GetScaledFont(12f, FontStyle.Bold),
                ForeColor = DarkTheme.AccentPrimary,
                Location = DarkTheme.Scale(new Point(0, y)),
                Size = DarkTheme.Scale(new Size(320, 22)),
                TextAlign = ContentAlignment.MiddleCenter
            };
            this.Controls.Add(lblVersion);

            y += 28;
            var lblAuthor = new Label {
                Text = "Created by Tyler Hatfield\nReleased under the GNU General Public\nLicense v3.0 (GPLv3)",
                Font = DarkTheme.GetScaledFont(10f),
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(10, y)),
                Size = DarkTheme.Scale(new Size(300, 52)),
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false
            };
            this.Controls.Add(lblAuthor);

            y += 56;
            var linkGithub = new LinkLabel {
                Text = "GitHub Repository & Updates",
                Font = DarkTheme.GetScaledFont(10f),
                LinkColor = DarkTheme.AccentPrimary,
                ActiveLinkColor = DarkTheme.AccentPurple,
                VisitedLinkColor = DarkTheme.AccentPrimary,
                Location = DarkTheme.Scale(new Point(0, y)),
                Size = DarkTheme.Scale(new Size(320, 22)),
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false
            };
            linkGithub.LinkClicked += (s, e) => {
                try { Process.Start("https://github.com/TylerHats/Hats-Multitool"); } catch { }
            };
            this.Controls.Add(linkGithub);

            y += 34;
            var lblUpdateStatus = new Label {
                Text = "",
                Font = DarkTheme.GetScaledFont(10f),
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(10, y)),
                Size = DarkTheme.Scale(new Size(300, 36)),
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false
            };
            this.Controls.Add(lblUpdateStatus);

            y += 40;
            var btnUpdate = new Button {
                Text = "Check for updates",
                Location = DarkTheme.Scale(new Point(30, y)),
                Size = DarkTheme.Scale(new Size(170, 40))
            };
            DarkTheme.StyleButton(btnUpdate, DarkTheme.AccentPrimary);
            btnUpdate.Click += async (s, e) => {
                btnUpdate.Enabled = false;
                lblUpdateStatus.ForeColor = DarkTheme.TextMuted;
                lblUpdateStatus.Text = "Checking GitHub for updates...";
                try {
                    UpdateCheckResult result;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                        result = await UpdateService.CheckAsync(version, cts.Token);
                    }
                    if (this.IsDisposed) return;
                    if (result.Status == UpdateCheckStatus.UpToDate) {
                        lblUpdateStatus.ForeColor = DarkTheme.AccentSuccess;
                        lblUpdateStatus.Text = "You're on the latest version (v" + version + ").";
                    } else if (result.Status == UpdateCheckStatus.UpdateAvailable) {
                        lblUpdateStatus.ForeColor = DarkTheme.AccentWarning;
                        lblUpdateStatus.Text = "Version " + result.LatestVersion + " is available.";
                        using (var dlg = new UpdateAvailableForm(version, result)) {
                            dlg.ShowDialog(this);
                        }
                    } else {
                        lblUpdateStatus.ForeColor = DarkTheme.AccentDanger;
                        lblUpdateStatus.Text = "Update check failed. See details.";
                        MessageBox.Show(this, result.ErrorMessage + "\n\nYou can also download the latest release from GitHub:\n" + UpdateService.ReleasesPageUrl,
                            "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                } catch (Exception ex) {
                    if (this.IsDisposed) return;
                    lblUpdateStatus.ForeColor = DarkTheme.AccentDanger;
                    lblUpdateStatus.Text = "Update check failed: " + UpdateService.DescribeNetworkError(ex);
                } finally {
                    if (!btnUpdate.IsDisposed) btnUpdate.Enabled = true;
                }
            };
            this.Controls.Add(btnUpdate);

            var btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(210, y)),
                Size = DarkTheme.Scale(new Size(80, 40)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            this.ClientSize = DarkTheme.Scale(new Size(320, y + 55));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Update Available Form (opened from About > Check for updates) ---
    public class UpdateAvailableForm : Form {
        private readonly string currentVersion;
        private readonly UpdateCheckResult update;
        private readonly Button btnInstall;
        private readonly Button btnRelease;
        private readonly Button btnLater;
        private readonly Label lblStatus;
        private readonly SmoothProgressBar progress;
        private CancellationTokenSource downloadCts;
        private bool busy;

        public UpdateAvailableForm(string currentVersion, UpdateCheckResult update) {
            this.currentVersion = currentVersion;
            this.update = update;
            this.Text = "Update Available";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblHeader = new Label {
                Text = "Hat's Multitool v" + update.LatestVersion + " is available",
                Font = DarkTheme.GetScaledFont(15f, FontStyle.Bold),
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(18, 14)),
                Size = DarkTheme.Scale(new Size(444, 26)),
                UseMnemonic = false
            };
            this.Controls.Add(lblHeader);

            string published = "";
            DateTime when;
            if (!string.IsNullOrEmpty(update.PublishedAt) && DateTime.TryParse(update.PublishedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out when)) {
                published = " • released " + when.ToLocalTime().ToString("d");
            }
            var lblSub = new Label {
                Text = "You have v" + currentVersion + published,
                Font = DarkTheme.GetScaledFont(10.5f),
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(18, 42)),
                Size = DarkTheme.Scale(new Size(444, 20)),
                UseMnemonic = false
            };
            this.Controls.Add(lblSub);

            var txtNotes = new TextBox {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = DarkTheme.Surface,
                ForeColor = DarkTheme.TextMain,
                Font = DarkTheme.GetScaledFont(10.5f),
                Location = DarkTheme.Scale(new Point(18, 70)),
                Size = DarkTheme.Scale(new Size(444, 200)),
                Text = update.ReleaseNotes ?? "",
                TabStop = false
            };
            this.Controls.Add(txtNotes);

            lblStatus = new Label {
                Text = "The download is checked for a valid " + AuthenticodeVerifier.ExpectedPublisherCN + " signature before it replaces this copy.",
                Font = DarkTheme.GetScaledFont(10f),
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(18, 278)),
                Size = DarkTheme.Scale(new Size(444, 36)),
                UseMnemonic = false
            };
            this.Controls.Add(lblStatus);

            progress = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(18, 318)),
                Size = DarkTheme.Scale(new Size(444, 14)),
                Visible = false
            };
            this.Controls.Add(progress);

            btnInstall = new Button {
                Text = "Download & switch",
                Location = DarkTheme.Scale(new Point(18, 342)),
                Size = DarkTheme.Scale(new Size(180, 40))
            };
            DarkTheme.StyleButton(btnInstall, DarkTheme.AccentSuccess);
            btnInstall.Click += async (s, e) => await InstallAsync();
            this.Controls.Add(btnInstall);

            btnRelease = new Button {
                Text = "View release",
                Location = DarkTheme.Scale(new Point(208, 342)),
                Size = DarkTheme.Scale(new Size(134, 40))
            };
            DarkTheme.StyleButton(btnRelease, DarkTheme.SurfaceHighlight);
            btnRelease.Click += (s, e) => { try { Process.Start(update.ReleasePageUrl ?? UpdateService.ReleasesPageUrl); } catch { } };
            this.Controls.Add(btnRelease);

            btnLater = new Button {
                Text = "Not now",
                Location = DarkTheme.Scale(new Point(352, 342)),
                Size = DarkTheme.Scale(new Size(110, 40))
            };
            DarkTheme.StyleButton(btnLater, DarkTheme.SurfaceHighlight);
            btnLater.Click += (s, e) => {
                if (busy && downloadCts != null) { downloadCts.Cancel(); return; }
                this.Close();
            };
            this.Controls.Add(btnLater);

            this.FormClosing += (s, e) => {
                if (busy) {
                    if (downloadCts != null) downloadCts.Cancel();
                    e.Cancel = true;
                }
            };
            this.ClientSize = DarkTheme.Scale(new Size(480, 398));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private void SetStatus(string text, Color color) {
            lblStatus.ForeColor = color;
            lblStatus.Text = text;
        }

        private async Task InstallAsync() {
            string folder, download = null;
            try {
                folder = Path.GetDirectoryName(UpdateInstaller.CurrentExePath);
            } catch (Exception ex) {
                SetStatus("Could not locate the running program: " + ex.Message, DarkTheme.AccentDanger);
                return;
            }
            string notWritable = UpdateInstaller.CheckFolderWritable(folder);
            if (notWritable != null) {
                SetStatus(notWritable, DarkTheme.AccentDanger);
                MessageBox.Show(this, notWritable + "\n\nMove Hat's Multitool to a folder you can write to (for example Downloads), or download v" +
                    update.LatestVersion + " manually with \"View release\". Nothing was changed.",
                    "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            busy = true;
            btnInstall.Enabled = false;
            btnRelease.Enabled = false;
            btnLater.Text = "Cancel";
            progress.Visible = true;
            progress.Value = 0;
            downloadCts = new CancellationTokenSource();
            bool switched = false;
            bool swapping = false;
            try {
                download = UpdateInstaller.NewDownloadPath(HMT.Engines.HmtSecurityPaths.GetAdminStagingDir("Updates"));
                SetStatus("Downloading " + update.AssetName + "...", DarkTheme.TextMuted);
                var reporter = new Progress<int>(pct => { if (!progress.IsDisposed) progress.Value = Math.Max(0, Math.Min(100, pct)); });
                await UpdateService.DownloadAsync(update.DownloadUrl, download, reporter, downloadCts.Token);

                SetStatus("Checking the digital signature...", DarkTheme.TextMuted);
                string dl = download;
                SignatureCheckResult sig;
                string versionProblem;
                // Hold the file open (no writers) while it is checked, so it cannot be altered between check and swap.
                using (var guard = new FileStream(dl, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
                    sig = await Task.Run(() => AuthenticodeVerifier.Verify(dl));
                    versionProblem = sig.IsTrusted ? CheckDownloadedVersion(dl) : null;
                }
                if (!sig.IsTrusted) {
                    throw new UpdateRefusedException("The download was NOT installed. " + sig.Message +
                        "\n\nThe release may not have its signed file attached yet. Try again later, or contact the publisher.");
                }
                if (versionProblem != null) throw new UpdateRefusedException("The download was NOT installed. " + versionProblem);

                var confirm = MessageBox.Show(this,
                    "v" + update.LatestVersion + " was downloaded and its signature from " + AuthenticodeVerifier.ExpectedPublisherCN + " is valid.\n\n" +
                    "Hat's Multitool will now close and reopen as the new version. Close any open tool windows you are using first.\n\nSwitch now?",
                    "Ready to update", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (confirm != DialogResult.OK) {
                    SetStatus("Update cancelled. Nothing was changed.", DarkTheme.TextMuted);
                    return;
                }

                SetStatus("Switching to the new version...", DarkTheme.TextMuted);
                swapping = true;
                UpdateInstaller.SwapAndLaunch(download, update.AssetName, Program.CleanupOnExit);
                switched = true;
                Environment.Exit(0);
            } catch (OperationCanceledException) when (downloadCts != null && downloadCts.IsCancellationRequested) {
                SetStatus("Download cancelled. Nothing was changed.", DarkTheme.TextMuted);
            } catch (UpdateRefusedException ex) {
                SetStatus("Update refused: the download failed the signature check.", DarkTheme.AccentDanger);
                MessageBox.Show(this, ex.Message, "Update refused", MessageBoxButtons.OK, MessageBoxIcon.Error);
            } catch (Exception ex) {
                string msg = swapping || ex is UnauthorizedAccessException || ex is IOException || ex is Win32Exception || ex is InvalidOperationException
                    ? "Could not replace or start the program file: " + ex.Message
                    : UpdateService.DescribeNetworkError(ex);
                SetStatus("Update failed. Your current version is unchanged.", DarkTheme.AccentDanger);
                MessageBox.Show(this, msg + "\n\nYour current version was left in place.", "Update failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            } finally {
                if (!switched) {
                    if (download != null) { try { if (File.Exists(download)) File.Delete(download); } catch { } }
                    busy = false;
                    if (!this.IsDisposed) {
                        progress.Visible = false;
                        btnInstall.Enabled = true;
                        btnRelease.Enabled = true;
                        btnLater.Text = "Not now";
                    }
                    if (downloadCts != null) { downloadCts.Dispose(); downloadCts = null; }
                }
            }
        }

        // The signed file must itself be newer than what is running, which also blocks being served an older signed build.
        private string CheckDownloadedVersion(string path) {
            try {
                var info = FileVersionInfo.GetVersionInfo(path);
                SemVersion downloaded, running;
                if (!SemVersion.TryParse(info.ProductVersion, out downloaded) && !SemVersion.TryParse(info.FileVersion, out downloaded)) {
                    return "Its version information could not be read.";
                }
                if (SemVersion.TryParse(currentVersion, out running) && downloaded.CompareTo(running) <= 0) {
                    return "It reports version " + downloaded + ", which is not newer than the running v" + currentVersion + ".";
                }
                return null;
            } catch (Exception ex) {
                return "Its version information could not be read: " + ex.Message;
            }
        }

        private sealed class UpdateRefusedException : Exception {
            public UpdateRefusedException(string message) : base(message) { }
        }
    }

    // --- Setup Selector Form ---
    public class SetupSelectorForm : Form {
        public List<string> SelectedModules { get; private set; }
        private readonly List<CheckBox> checkBoxes = new List<CheckBox>();

        public SetupSelectorForm() {
            this.SelectedModules = new List<string>();
            this.Text = "PC Setup - Module Selector";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(320, 390));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblInstruct = new Label {
                Text = "Select modules to execute in sequence:",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 16)),
                Size = DarkTheme.Scale(new Size(280, 20)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            this.Controls.Add(lblInstruct);

            string[] modules = new string[] {
                "Time Zone",
                "Local Accounts",
                "System Properties",
                "Setup Options",
                "Bloat Cleanup",
                "Programs"
            };

            int y = 44;
            foreach (var m in modules) {
                var cb = new CheckBox {
                    Text = m,
                    Checked = true,
                    ForeColor = DarkTheme.TextMain,
                    Location = DarkTheme.Scale(new Point(24, y)),
                    Size = DarkTheme.Scale(new Size(270, 26)),
                    Font = DarkTheme.GetScaledFont(11f)
                };
                checkBoxes.Add(cb);
                this.Controls.Add(cb);
                y += 32;
            }

            y += 8;
            var btnSelectAll = new Button {
                Text = "Select All",
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(135, 34))
            };
            DarkTheme.StyleButton(btnSelectAll, DarkTheme.SurfaceHighlight);
            btnSelectAll.Click += (s, e) => checkBoxes.ForEach(c => c.Checked = true);
            this.Controls.Add(btnSelectAll);

            var btnDeselectAll = new Button {
                Text = "Deselect All",
                Location = DarkTheme.Scale(new Point(165, y)),
                Size = DarkTheme.Scale(new Size(135, 34))
            };
            DarkTheme.StyleButton(btnDeselectAll, DarkTheme.SurfaceHighlight);
            btnDeselectAll.Click += (s, e) => checkBoxes.ForEach(c => c.Checked = false);
            this.Controls.Add(btnDeselectAll);

            y += 44;
            var btnRun = new Button {
                Text = "Run Selected Modules",
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(280, 44)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnRun, DarkTheme.AccentSuccess);
            btnRun.Click += (s, e) => {
                SelectedModules.Clear();
                foreach (var cb in checkBoxes) {
                    if (cb.Checked) SelectedModules.Add(cb.Text);
                }
                this.Close();
            };
            this.Controls.Add(btnRun);

            this.ClientSize = DarkTheme.Scale(new Size(320, y + 56));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Time Zone Form ---
    public class TimeZoneForm : Form {
        private DarkComboBox cbTimeZones;
        private CheckBox chkNtp;

        public TimeZoneForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(420, 240));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblHeader = new Label {
                Text = "Select System Time Zone:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 18)),
                Size = DarkTheme.Scale(new Size(380, 22)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblHeader);

            cbTimeZones = new DarkComboBox {
                Location = DarkTheme.Scale(new Point(20, 48)),
                Size = DarkTheme.Scale(new Size(380, 28)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            var zones = TimeZoneEngine.GetAvailableTimeZones();
            cbTimeZones.Items.AddRange(zones.ToArray());
            int estIdx = cbTimeZones.Items.IndexOf("Eastern Standard Time");
            int currentIdx = cbTimeZones.Items.IndexOf(TimeZoneEngine.GetCurrentTimeZoneId());
            if (estIdx >= 0) {
                cbTimeZones.SelectedIndex = estIdx;
            } else if (currentIdx >= 0) {
                cbTimeZones.SelectedIndex = currentIdx;
            } else if (cbTimeZones.Items.Count > 0) {
                cbTimeZones.SelectedIndex = 0;
            }
            this.Controls.Add(cbTimeZones);

            bool userInteracted = false;
            cbTimeZones.SelectionChangeCommitted += (s, e) => userInteracted = true;
            cbTimeZones.DropDown += (s, e) => userInteracted = true;

            this.Shown += async (s, e) => {
                try {
                    string detected = await TimeZoneEngine.DetectTimeZoneFromIpAsync();
                    if (!string.IsNullOrEmpty(detected) && !userInteracted && !this.IsDisposed) {
                        int detectedIdx = cbTimeZones.Items.IndexOf(detected);
                        if (detectedIdx >= 0) {
                            cbTimeZones.SelectedIndex = detectedIdx;
                            lblHeader.Text = "Select System Time Zone (Detected: " + detected + "):";
                        }
                    }
                } catch { }
            };

            chkNtp = new CheckBox {
                Text = "Configure NTP servers (pool.ntp.org) & resync clock",
                Checked = true,
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 92)),
                Size = DarkTheme.Scale(new Size(380, 26)),
                Font = DarkTheme.GetScaledFont(10.5f),
                UseMnemonic = false
            };
            this.Controls.Add(chkNtp);

            var btnApply = new Button {
                Text = "Apply & Continue",
                Location = DarkTheme.Scale(new Point(20, 140)),
                Size = DarkTheme.Scale(new Size(185, 42)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnApply, DarkTheme.AccentPurple);
            btnApply.Click += (s, e) => {
                if (cbTimeZones.SelectedItem != null) {
                    TimeZoneEngine.SetTimeZone(cbTimeZones.SelectedItem.ToString());
                }
                if (chkNtp.Checked) {
                    TimeZoneEngine.ConfigureNtpAndSync();
                }
                this.Close();
            };
            this.Controls.Add(btnApply);

            var btnSkip = new Button {
                Text = "Skip",
                Location = DarkTheme.Scale(new Point(215, 140)),
                Size = DarkTheme.Scale(new Size(185, 42)),
                DialogResult = DialogResult.Cancel
            };
            DarkTheme.StyleButton(btnSkip, DarkTheme.SurfaceHighlight);
            btnSkip.Click += (s, e) => this.Close();
            this.Controls.Add(btnSkip);

            this.ClientSize = DarkTheme.Scale(new Size(420, 205));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Local Accounts Form ---
    public class LocalAccountsForm : Form {
        private DarkTextBox txtUsername;
        private DarkTextBox txtPassword;
        private DarkTextBox txtConfirm;
        private Button btnPeek;
        private Button btnCreate;
        private CheckBox chkAutoLogon;
        private CheckBox chkAdmin;
        private CheckBox chkNeverExpire;
        private Label lblPolicy;
        private Label lblStatus;
        private bool isPeeking = false;
        private PasswordPolicy currentPolicy = new PasswordPolicy();
        private HashSet<string> existingUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> adminUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool currentEnteredUserExists = false;
        private bool currentEnteredUserIsAdmin = false;
        private int lookupVersion = 0;

        public LocalAccountsForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(440, 410));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            int y = 16;
            var lblTitle = new Label {
                Text = "Create / Configure Local User Account:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(400, 22)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblTitle);

            y += 24;
            lblPolicy = new Label {
                Text = "Enforced Password Policy: Detecting...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(400, 20)),
                Font = DarkTheme.GetScaledFont(9.5f)
            };
            this.Controls.Add(lblPolicy);

            y += 26;
            var lblUser = new Label { Text = "Username:", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(20, y)), Size = DarkTheme.Scale(new Size(120, 20)), Font = DarkTheme.GetScaledFont(10.5f) };
            this.Controls.Add(lblUser);
            txtUsername = new DarkTextBox { Location = DarkTheme.Scale(new Point(140, y - 2)), Size = DarkTheme.Scale(new Size(270, 26)), TabIndex = 0 };
            SetupPlaceholder(txtUsername, "Username", false);
            this.Controls.Add(txtUsername);

            y += 36;
            var lblPass = new Label { Text = "Password:", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(20, y)), Size = DarkTheme.Scale(new Size(120, 20)), Font = DarkTheme.GetScaledFont(10.5f) };
            this.Controls.Add(lblPass);
            txtPassword = new DarkTextBox { Location = DarkTheme.Scale(new Point(140, y - 2)), Size = DarkTheme.Scale(new Size(230, 26)), TabIndex = 1 };
            SetupPlaceholder(txtPassword, "Password", true);
            this.Controls.Add(txtPassword);

            btnPeek = new Button {
                Text = "👁",
                Location = DarkTheme.Scale(new Point(374, y - 2)),
                Size = DarkTheme.Scale(new Size(36, 26)),
                Font = DarkTheme.GetScaledFont(10f),
                Cursor = Cursors.Hand,
                UseMnemonic = false,
                TabStop = false
            };
            DarkTheme.StyleButton(btnPeek, DarkTheme.SurfaceHighlight);
            btnPeek.Click += (s, e) => {
                isPeeking = !isPeeking;
                btnPeek.ForeColor = isPeeking ? DarkTheme.AccentPrimary : DarkTheme.TextMain;
                if (txtPassword.Text != "Password") {
                    txtPassword.PasswordChar = isPeeking ? '\0' : '•';
                }
                if (txtConfirm.Text != "Confirm Password") {
                    txtConfirm.PasswordChar = isPeeking ? '\0' : '•';
                }
            };
            this.Controls.Add(btnPeek);

            y += 36;
            var lblConf = new Label { Text = "Confirm:", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(20, y)), Size = DarkTheme.Scale(new Size(120, 20)), Font = DarkTheme.GetScaledFont(10.5f) };
            this.Controls.Add(lblConf);
            txtConfirm = new DarkTextBox { Location = DarkTheme.Scale(new Point(140, y - 2)), Size = DarkTheme.Scale(new Size(270, 26)), TabIndex = 2 };
            SetupPlaceholder(txtConfirm, "Confirm Password", true);
            this.Controls.Add(txtConfirm);

            y += 38;
            chkAutoLogon = new CheckBox { Text = "Configure Automatic Logon", Checked = false, ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(24, y)), Size = DarkTheme.Scale(new Size(390, 24)), Font = DarkTheme.GetScaledFont(10.5f), TabIndex = 3 };
            this.Controls.Add(chkAutoLogon);

            y += 28;
            chkAdmin = new CheckBox { Text = "Add to Local Administrators Group", Checked = false, ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(24, y)), Size = DarkTheme.Scale(new Size(390, 24)), Font = DarkTheme.GetScaledFont(10.5f), TabIndex = 4 };
            this.Controls.Add(chkAdmin);

            y += 28;
            chkNeverExpire = new CheckBox { Text = "Set Password to Never Expire", Checked = false, ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(24, y)), Size = DarkTheme.Scale(new Size(390, 24)), Font = DarkTheme.GetScaledFont(10.5f), TabIndex = 5 };
            this.Controls.Add(chkNeverExpire);

            y += 30;
            lblStatus = new Label {
                Text = "",
                ForeColor = DarkTheme.AccentSuccess,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(400, 22)),
                Font = DarkTheme.GetScaledFont(9.5f),
                AutoEllipsis = true
            };
            this.Controls.Add(lblStatus);

            y += 28;
            btnCreate = new Button {
                Text = "Create Account",
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(220, 42)),
                DialogResult = DialogResult.None,
                TabIndex = 6
            };
            DarkTheme.StyleButton(btnCreate, DarkTheme.AccentPurple);

            txtUsername.TextChanged += (s, e) => OnUsernameChanged();
            txtUsername.GotFocus += (s, e) => OnUsernameChanged();
            txtUsername.LostFocus += (s, e) => OnUsernameChanged();

            btnCreate.Click += (s, e) => {
                string user = (txtUsername.Text == "Username" && txtUsername.ForeColor == DarkTheme.TextMuted) ? "" : txtUsername.Text.Trim();
                string pass = (txtPassword.Text == "Password" && txtPassword.ForeColor == DarkTheme.TextMuted) ? "" : txtPassword.Text;
                string conf = (txtConfirm.Text == "Confirm Password" && txtConfirm.ForeColor == DarkTheme.TextMuted) ? "" : txtConfirm.Text;

                if (string.IsNullOrEmpty(user)) {
                    lblStatus.ForeColor = DarkTheme.AccentDanger;
                    lblStatus.Text = "Username cannot be empty.";
                    txtUsername.Focus();
                    return;
                }
                if (pass != conf) {
                    lblStatus.ForeColor = DarkTheme.AccentDanger;
                    lblStatus.Text = "Passwords do not match.";
                    txtConfirm.Focus();
                    return;
                }

                // Verify live account status before executing
                bool existsNow = existingUsers.Contains(user);
                bool isAdminNow = adminUsers.Contains(user);
                bool probedExists, probedAdmin;
                AccountEngine.QuerySingleUserAccountStatus(user, out probedExists, out probedAdmin);
                if (probedExists) {
                    existsNow = true;
                    isAdminNow = probedAdmin;
                }

                bool hasPasswordInput = !string.IsNullOrEmpty(pass) || !string.IsNullOrEmpty(conf);
                bool hasOtherModification = chkAdmin.Checked || chkNeverExpire.Checked || chkAutoLogon.Checked;
                bool shouldUpdatePassword = !existsNow || hasPasswordInput || !hasOtherModification;

                if (shouldUpdatePassword && currentPolicy != null && currentPolicy.MinLength > 0 && pass.Length < currentPolicy.MinLength) {
                    lblStatus.ForeColor = DarkTheme.AccentDanger;
                    lblStatus.Text = string.Format("Password must be at least {0} characters to meet policy.", currentPolicy.MinLength);
                    txtPassword.Focus();
                    return;
                }

                string errorMsg;
                bool ok;
                if (existsNow) {
                    bool addToAdmin = !isAdminNow && chkAdmin.Checked;
                    bool removeFromAdmin = isAdminNow && chkAdmin.Checked;
                    ok = AccountEngine.ModifyUser(user, pass, shouldUpdatePassword, chkAutoLogon.Checked, addToAdmin, removeFromAdmin, chkNeverExpire.Checked, out errorMsg);
                } else {
                    ok = AccountEngine.CreateUser(user, pass, chkAutoLogon.Checked, chkAdmin.Checked, chkNeverExpire.Checked, out errorMsg);
                }

                if (!ok) {
                    lblStatus.ForeColor = DarkTheme.AccentDanger;
                    lblStatus.Text = !string.IsNullOrEmpty(errorMsg) ? errorMsg : (existsNow ? "Failed to modify account." : "Failed to create account.");
                    return;
                }

                RefreshUserAndAdminCacheAsync();
                ClearAccountFields();
                lblStatus.ForeColor = DarkTheme.AccentSuccess;
                lblStatus.Text = string.Format("✓ Account '{0}' {1}. Add another or click Close.", user, existsNow ? "modified" : "created");
                txtUsername.Focus();
            };
            this.Controls.Add(btnCreate);

            var btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(250, y)),
                Size = DarkTheme.Scale(new Size(160, 42)),
                DialogResult = DialogResult.OK,
                TabIndex = 7
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            this.ClientSize = DarkTheme.Scale(new Size(440, y + 58));
            this.Load += (s, e) => {
                DarkTheme.ApplyDarkTitleBar(this);
                RefreshUserAndAdminCacheAsync();
                Task.Run(() => {
                    var pol = AccountEngine.GetPasswordPolicy();
                    if (!this.IsDisposed && this.IsHandleCreated) {
                        this.BeginInvoke((Action)(() => {
                            currentPolicy = pol;
                            lblPolicy.Text = pol.GetDescription();
                            lblPolicy.ForeColor = pol.HasPolicy ? DarkTheme.AccentWarning : DarkTheme.TextMuted;
                        }));
                    }
                });
            };
        }

        private void RefreshUserAndAdminCacheAsync() {
            Task.Run(() => {
                HashSet<string> users, admins;
                AccountEngine.GetLocalUsersAndAdmins(out users, out admins);
                if (!this.IsDisposed && this.IsHandleCreated) {
                    this.BeginInvoke((Action)(() => {
                        existingUsers = users;
                        adminUsers = admins;
                        OnUsernameChanged();
                    }));
                }
            });
        }

        private void OnUsernameChanged() {
            if (btnCreate == null || chkAdmin == null || txtUsername == null) return;

            string rawUser = (txtUsername.Text == "Username" && txtUsername.ForeColor == DarkTheme.TextMuted) ? "" : txtUsername.Text.Trim();
            if (string.IsNullOrEmpty(rawUser)) {
                ApplyUserAccountUiState(false, false);
                return;
            }

            bool existsFast = existingUsers.Contains(rawUser);
            bool isAdminFast = existsFast && adminUsers.Contains(rawUser);
            ApplyUserAccountUiState(existsFast, isAdminFast);

            int myVersion = Interlocked.Increment(ref lookupVersion);
            Task.Run(async () => {
                await Task.Delay(180);
                if (myVersion != lookupVersion || this.IsDisposed) return;

                bool existsExact, isAdminExact;
                AccountEngine.QuerySingleUserAccountStatus(rawUser, out existsExact, out isAdminExact);
                if (myVersion != lookupVersion || this.IsDisposed || !this.IsHandleCreated) return;

                this.BeginInvoke((Action)(() => {
                    if (myVersion != lookupVersion || this.IsDisposed) return;
                    if (existsExact) {
                        existingUsers.Add(rawUser);
                        if (isAdminExact) adminUsers.Add(rawUser); else adminUsers.Remove(rawUser);
                    }
                    ApplyUserAccountUiState(existsExact, isAdminExact);
                }));
            });
        }

        private void ApplyUserAccountUiState(bool userExists, bool userIsAdmin) {
            bool stateChanged = (currentEnteredUserExists != userExists) || (currentEnteredUserIsAdmin != userIsAdmin);
            currentEnteredUserExists = userExists;
            currentEnteredUserIsAdmin = userExists && userIsAdmin;

            string desiredButtonText = userExists ? "Modify Account" : "Create Account";
            if (btnCreate.Text != desiredButtonText) {
                btnCreate.Text = desiredButtonText;
            }

            string desiredAdminCheckboxText = (userExists && userIsAdmin)
                ? "Remove from Local Administrators Group"
                : "Add to Local Administrators Group";

            if (chkAdmin.Text != desiredAdminCheckboxText || stateChanged) {
                chkAdmin.Text = desiredAdminCheckboxText;
                chkAdmin.Checked = false;
            }
        }

        private void ClearAccountFields() {
            txtUsername.Text = "Username";
            txtUsername.ForeColor = DarkTheme.TextMuted;

            txtPassword.Text = "Password";
            txtPassword.ForeColor = DarkTheme.TextMuted;
            txtPassword.PasswordChar = '\0';

            txtConfirm.Text = "Confirm Password";
            txtConfirm.ForeColor = DarkTheme.TextMuted;
            txtConfirm.PasswordChar = '\0';

            isPeeking = false;
            btnPeek.ForeColor = DarkTheme.TextMain;

            chkAutoLogon.Checked = false;
            chkAdmin.Checked = false;
            chkNeverExpire.Checked = false;

            ApplyUserAccountUiState(false, false);
        }

        private void SetupPlaceholder(DarkTextBox txt, string placeholder, bool isPassword) {
            txt.Text = placeholder;
            txt.ForeColor = DarkTheme.TextMuted;
            if (isPassword) txt.PasswordChar = '\0';

            txt.GotFocus += (s, e) => {
                if (txt.Text == placeholder && txt.ForeColor == DarkTheme.TextMuted) {
                    txt.Text = "";
                    txt.ForeColor = DarkTheme.TextMain;
                    if (isPassword && !isPeeking) txt.PasswordChar = '•';
                }
            };

            txt.LostFocus += (s, e) => {
                if (string.IsNullOrWhiteSpace(txt.Text)) {
                    txt.Text = placeholder;
                    txt.ForeColor = DarkTheme.TextMuted;
                    if (isPassword) txt.PasswordChar = '\0';
                }
            };
        }
    }

    // --- System Properties Form (Classic pre-v6.1 Design) ---
    public class SystemPropertiesForm : Form {
        private DarkTextBox txtPCName;
        private CheckBox chkDomain;
        private CheckBox chkEntra;
        private DarkTextBox txtDomain;
        private CheckBox chkEdition;
        private DarkTextBox txtProductKey;
        private Button btnOK;
        private Button btnSkip;
        private readonly bool isPro;
        private readonly bool isAlreadyJoined;
        private readonly string currentDomain;
        private readonly string serialNumber;

        public SystemPropertiesForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(320, 390));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            string edition = SystemPropertiesEngine.GetWindowsEdition();
            isPro = edition.IndexOf("Pro", StringComparison.OrdinalIgnoreCase) >= 0 || edition.IndexOf("Enterprise", StringComparison.OrdinalIgnoreCase) >= 0;
            isAlreadyJoined = SystemPropertiesEngine.IsDomainJoined(out currentDomain);
            serialNumber = SystemPropertiesEngine.GetSerialNumber();

            int y = 10;
            var lblTitle = new Label {
                Text = "Enter new device name:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 20)),
                Font = DarkTheme.GetScaledFont(10.5f),
                UseMnemonic = false
            };
            this.Controls.Add(lblTitle);

            y += 20;
            var lblCurrent = new Label {
                Text = "(Currently: " + Environment.MachineName + ")",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 20)),
                Font = DarkTheme.GetScaledFont(10f),
                UseMnemonic = false
            };
            this.Controls.Add(lblCurrent);

            y += 20;
            var lblSerial = new Label {
                Text = "Serial Number: " + (string.IsNullOrEmpty(serialNumber) ? "N/A" : serialNumber),
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 20)),
                Font = DarkTheme.GetScaledFont(10f),
                Cursor = Cursors.Hand,
                UseMnemonic = false
            };
            var tip = new ToolTip();
            lblSerial.Click += (s, e) => {
                try {
                    Clipboard.SetText(string.IsNullOrEmpty(serialNumber) ? "N/A" : serialNumber);
                    tip.Show("Copied!", lblSerial, 0, -20, 1200);
                } catch { }
            };
            this.Controls.Add(lblSerial);

            y += 28;
            txtPCName = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 26)),
                MaxLength = 15
            };
            SetupPlaceholder(txtPCName, "Computer Name");
            txtPCName.KeyPress += (s, e) => {
                if (char.IsControl(e.KeyChar)) return;
                if (!char.IsLetterOrDigit(e.KeyChar) && e.KeyChar != '-') e.Handled = true;
            };
            txtPCName.TextChanged += (s, e) => UpdateOKButtonState();
            this.Controls.Add(txtPCName);

            y += 30;
            chkDomain = new CheckBox {
                Text = "Join to Domain",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            if (isAlreadyJoined) {
                chkDomain.Checked = true;
                chkDomain.Enabled = false;
            } else if (isPro) {
                chkDomain.Enabled = true;
            } else {
                chkDomain.Enabled = false;
            }
            this.Controls.Add(chkDomain);

            y += 25;
            chkEntra = new CheckBox {
                Text = "Join to EntraID",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            if (isAlreadyJoined) {
                chkEntra.Enabled = false;
            } else if (isPro) {
                chkEntra.Enabled = true;
            } else {
                chkEntra.Enabled = false;
            }
            this.Controls.Add(chkEntra);

            y += 30;
            txtDomain = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 26))
            };
            if (isAlreadyJoined) {
                txtDomain.Text = currentDomain;
                txtDomain.Enabled = false;
            } else if (!isPro) {
                txtDomain.Text = "Edition: Home";
                txtDomain.Enabled = false;
            } else {
                SetupPlaceholder(txtDomain, "Domain Name");
                txtDomain.Enabled = false;
            }
            txtDomain.TextChanged += (s, e) => UpdateOKButtonState();
            this.Controls.Add(txtDomain);

            chkDomain.CheckedChanged += (s, e) => {
                if (!isAlreadyJoined) {
                    if (chkDomain.Checked) {
                        if (txtDomain.Text == "Edition: Home") txtDomain.Text = "";
                        txtDomain.Enabled = true;
                        if (txtDomain.Text == "") SetupPlaceholder(txtDomain, "Domain Name");
                        chkEntra.Enabled = false;
                        chkEntra.Checked = false;
                    } else {
                        txtDomain.Enabled = false;
                        if (!isPro) txtDomain.Text = "Edition: Home";
                        chkEntra.Enabled = isPro;
                    }
                    UpdateOKButtonState();
                }
            };

            chkEntra.CheckedChanged += (s, e) => {
                if (!isAlreadyJoined) {
                    if (chkEntra.Checked) {
                        if (txtDomain.Text != "Edition: Home") txtDomain.Text = "";
                        txtDomain.Enabled = false;
                        chkDomain.Enabled = false;
                        chkDomain.Checked = false;
                    } else {
                        chkDomain.Enabled = isPro;
                        if (!isPro) txtDomain.Text = "Edition: Home";
                    }
                    UpdateOKButtonState();
                }
            };

            y += 35;
            chkEdition = new CheckBox {
                Text = "Set Edition to Pro",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f),
                Enabled = !isPro
            };
            this.Controls.Add(chkEdition);

            y += 25;
            txtProductKey = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(17, y)),
                Size = DarkTheme.Scale(new Size(280, 26)),
                Enabled = false
            };
            SetupPlaceholder(txtProductKey, "VK7JG-NPHTM-C97JM-9MPGT-3V66T");
            txtProductKey.TextChanged += (s, e) => UpdateOKButtonState();
            this.Controls.Add(txtProductKey);

            chkEdition.CheckedChanged += (s, e) => {
                if (chkEdition.Checked) {
                    txtProductKey.Enabled = true;
                } else {
                    txtProductKey.Enabled = false;
                    SetupPlaceholder(txtProductKey, "VK7JG-NPHTM-C97JM-9MPGT-3V66T");
                }
                UpdateOKButtonState();
            };

            y += 38;
            btnSkip = new Button {
                Text = "Skip",
                Location = DarkTheme.Scale(new Point(45, y)),
                Size = DarkTheme.Scale(new Size(105, 38)),
                DialogResult = DialogResult.Cancel,
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnSkip, DarkTheme.SurfaceHighlight);
            btnSkip.Click += (s, e) => this.Close();
            this.Controls.Add(btnSkip);
            this.CancelButton = btnSkip;

            btnOK = new Button {
                Text = "OK",
                Location = DarkTheme.Scale(new Point(165, y)),
                Size = DarkTheme.Scale(new Size(105, 38)),
                Enabled = false,
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnOK, DarkTheme.AccentPurple);
            btnOK.Click += async (s, e) => {
                btnOK.Enabled = false;
                btnOK.Text = "Processing...";

                string pcName = (txtPCName.Text == "Computer Name") ? "" : txtPCName.Text.Trim();
                string domainName = (txtDomain.Text == "Domain Name" || txtDomain.Text == "Edition: Home") ? "" : txtDomain.Text.Trim();
                string productKey = (txtProductKey.Text == "VK7JG-NPHTM-C97JM-9MPGT-3V66T" || string.IsNullOrWhiteSpace(txtProductKey.Text)) ? "VK7JG-NPHTM-C97JM-9MPGT-3V66T" : txtProductKey.Text.Trim();
                bool isDomain = chkDomain.Checked;
                bool isEntra = chkEntra.Checked;
                bool isEdition = chkEdition.Checked;

                if (!string.IsNullOrEmpty(pcName) && !SystemPropertiesEngine.IsValidComputerName(pcName)) {
                    btnOK.Text = "OK";
                    btnOK.Enabled = true;
                    DarkTheme.ShowStyledMessageBox("Validation Error", "Invalid Computer Name. Must be 1-15 characters, alphanumeric/hyphens only.", false);
                    return;
                }

                string domainErr = null;
                bool domainJoinAttempted = false;
                bool domainJoinSuccess = false;

                await Task.Run(() => {
                    if (isEdition) {
                        SystemPropertiesEngine.UpgradeToProEdition(productKey);
                    }
                    if (!string.IsNullOrEmpty(pcName) && !pcName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) {
                        SystemPropertiesEngine.RenameComputer(pcName);
                    }
                    if (isDomain && !string.IsNullOrEmpty(domainName)) {
                        domainJoinAttempted = true;
                        domainJoinSuccess = SystemPropertiesEngine.JoinDomain(domainName, out domainErr);
                    }
                    if (isEntra) {
                        SystemPropertiesEngine.OpenWorkplaceSettings();
                    }
                });

                if (domainJoinAttempted) {
                    if (domainJoinSuccess) {
                        DarkTheme.ShowStyledMessageBox("Domain Joined", "Successfully joined the domain '" + domainName + "'. A restart will be required to complete the process.", false);
                    } else {
                        DarkTheme.ShowStyledMessageBox("Domain Join Failed", "Failed to join domain '" + domainName + "'.\n\n" + (string.IsNullOrEmpty(domainErr) ? "Please verify network connectivity, domain controller availability, and administrator credentials." : domainErr), false);
                        btnOK.Text = "OK";
                        btnOK.Enabled = true;
                        return;
                    }
                }

                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnOK);
            this.AcceptButton = btnOK;

            this.ClientSize = DarkTheme.Scale(new Size(320, y + 55));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private void SetupPlaceholder(DarkTextBox txt, string placeholder) {
            txt.Text = placeholder;
            txt.ForeColor = DarkTheme.TextMuted;
            txt.GotFocus += (s, e) => {
                if (txt.Text == placeholder) {
                    txt.Text = "";
                    txt.ForeColor = DarkTheme.TextMain;
                }
            };
            txt.LostFocus += (s, e) => {
                if (string.IsNullOrWhiteSpace(txt.Text)) {
                    txt.Text = placeholder;
                    txt.ForeColor = DarkTheme.TextMuted;
                }
            };
        }

        private void UpdateOKButtonState() {
            string rawName = txtPCName.Text.Trim();
            bool hasValidName = !string.IsNullOrWhiteSpace(rawName) && rawName != "Computer Name" && SystemPropertiesEngine.IsValidComputerName(rawName);
            string rawDomain = txtDomain.Text.Trim();
            bool hasValidDomain = chkDomain.Checked && !string.IsNullOrWhiteSpace(rawDomain) && rawDomain != "Domain Name" && rawDomain != "Edition: Home";
            bool isEntra = chkEntra.Checked;
            bool isEdition = chkEdition.Checked;

            if (isAlreadyJoined) {
                btnOK.Enabled = hasValidName || isEdition;
            } else {
                btnOK.Enabled = hasValidName || hasValidDomain || isEntra || isEdition;
            }
        }
    }

    // --- Setup Options Form ---
    public class SetupOptionsForm : Form {
        private readonly List<CheckBox> optionCheckBoxes = new List<CheckBox>();

        public SetupOptionsForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(460, 360));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblHeader = new Label {
                Text = "Select Windows Setup Tweaks to Apply:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 16)),
                Size = DarkTheme.Scale(new Size(420, 22)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblHeader);

            var tweaks = new Tuple<string, string, bool>[] {
                Tuple.Create("Enable NumLock on Startup", "numlock", false),
                Tuple.Create("Restore Classic Windows 11 Context Menu", "classic_context", false),
                Tuple.Create("Disable Windows Hello PIN Setup Reminder", "disable_pin", false),
                Tuple.Create("Disable PCIe ASPM Power Saving (Prevents DPCs)", "disable_aspm", false),
                Tuple.Create("Disable Sticky Keys Keyboard Shortcut Prompt", "disable_sticky", false),
                Tuple.Create("Enable Windows Hibernation & Power Menu Option", "enable_hibernation", false)
            };

            int y = 46;
            foreach (var tweak in tweaks) {
                var cb = new CheckBox {
                    Text = tweak.Item1,
                    Tag = tweak.Item2,
                    Checked = tweak.Item3,
                    ForeColor = DarkTheme.TextMain,
                    Location = DarkTheme.Scale(new Point(24, y)),
                    Size = DarkTheme.Scale(new Size(410, 24)),
                    Font = DarkTheme.GetScaledFont(10.5f),
                    UseMnemonic = false
                };
                optionCheckBoxes.Add(cb);
                this.Controls.Add(cb);
                y += 30;
            }

            y += 18;
            var btnApply = new Button {
                Text = "Apply Selected Tweaks",
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(230, 42)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnApply, DarkTheme.AccentPurple);
            btnApply.Click += (s, e) => {
                foreach (var cb in optionCheckBoxes) {
                    if (cb.Checked && cb.Tag is string tag) {
                        SetupOptionsEngine.ApplyOption(tag);
                    }
                }
                this.Close();
            };
            this.Controls.Add(btnApply);

            var btnSkip = new Button {
                Text = "Skip",
                Location = DarkTheme.Scale(new Point(260, y)),
                Size = DarkTheme.Scale(new Size(170, 42)),
                DialogResult = DialogResult.Cancel
            };
            DarkTheme.StyleButton(btnSkip, DarkTheme.SurfaceHighlight);
            btnSkip.Click += (s, e) => this.Close();
            this.Controls.Add(btnSkip);

            this.ClientSize = DarkTheme.Scale(new Size(460, y + 60));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Bloat Cleanup Form ---
    public class BloatCleanupForm : Form {
        private Label lblStatus;
        private Label lblDetail;
        private SmoothProgressBar progressBar;

        public BloatCleanupForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(520, 200));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            lblStatus = new Label {
                Text = "Initializing Bloatware Removal Engine...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 20)),
                Size = DarkTheme.Scale(new Size(480, 24)),
                Font = DarkTheme.GetScaledFont(11.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblStatus);

            lblDetail = new Label {
                Text = "Preparing system scans...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 50)),
                Size = DarkTheme.Scale(new Size(480, 22)),
                Font = DarkTheme.GetScaledFont(10.5f),
                UseMnemonic = false
            };
            this.Controls.Add(lblDetail);

            progressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, 85)),
                Size = DarkTheme.Scale(new Size(480, 20)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPurple,
                ProgressColorEnd = DarkTheme.AccentPrimary,
                ShowShimmer = true
            };
            this.Controls.Add(progressBar);

            this.Shown += async (s, e) => {
                var progress = new Progress<BloatProgressInfo>(info => {
                    lblStatus.Text = info.Status;
                    lblDetail.Text = info.Detail;
                    progressBar.Value = info.ProgressPercentage;
                });

                await BloatCleanupEngine.ExecuteBloatCleanupAsync(progress);
                await Task.Delay(400);
                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Programs Form ---
    public class ProgramsForm : Form {
        public bool RequestApplicationExit { get; private set; }
        private DarkTabControl tabControl;
        private Dictionary<string, CheckBox> checkBoxes = new Dictionary<string, CheckBox>();
        private CheckBox chkAutoExit;
        private Label lblStatus;
        private Label lblDetail;
        private SmoothProgressBar progressBar;
        private Label lblMsStatus;
        private Label lblMsDetail;
        private SmoothProgressBar msProgressBar;
        private Button btnInstall;
        private Button btnSkip;
        private bool isInstalling = false;
        private bool isLoadingCatalog = false;
        private bool catalogLoaded = false;
        private CancellationTokenSource currentProgCts;
        private CancellationTokenSource officeCts;
        private int skipPendingCount = 0;
        private int activeWingetIndex = 0;
        private int totalWingetCount = 0;
        private TaskCompletionSource<bool> officeSkipTcs;

        public ProgramsForm(string stepTitle) {
            this.Text = stepTitle;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(580, 480));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            // 1. Tab Control for Categories (tabs load dynamically from the parsed manifest)
            tabControl = new DarkTabControl {
                Location = DarkTheme.Scale(new Point(15, 12)),
                Size = DarkTheme.Scale(new Size(550, 270)),
                Font = DarkTheme.GetScaledFont(11f)
            };
            this.Controls.Add(tabControl);

            int y = 290;
            chkAutoExit = new CheckBox {
                Text = "Automatically exit multitool when complete",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            this.Controls.Add(chkAutoExit);

            y += 26;
            lblStatus = new Label {
                Text = "Status: Prepping WinGet & Loading Software Catalog...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 20)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblStatus);

            y += 20;
            lblDetail = new Label {
                Text = "Checking internet connectivity...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 20)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10f),
                UseMnemonic = false
            };
            this.Controls.Add(lblDetail);

            y += 24;
            progressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 18)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPurple,
                ProgressColorEnd = DarkTheme.AccentPrimary,
                ShowShimmer = true
            };
            this.Controls.Add(progressBar);

            // Office 365 Secondary Progress UI
            y += 24;
            lblMsStatus = new Label {
                Text = "Microsoft Office: Starting...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 20)),
                AutoSize = true,
                Visible = false,
                Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblMsStatus);

            y += 20;
            lblMsDetail = new Label {
                Text = "",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 20)),
                AutoSize = true,
                Visible = false,
                Font = DarkTheme.GetScaledFont(10f),
                UseMnemonic = false
            };
            this.Controls.Add(lblMsDetail);

            y += 24;
            msProgressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(540, 18)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPurple,
                ProgressColorEnd = DarkTheme.AccentPrimary,
                ShowShimmer = true,
                Visible = false
            };
            this.Controls.Add(msProgressBar);

            y += 28;
            btnInstall = new Button {
                Text = "Install Selected",
                Location = DarkTheme.Scale(new Point(170, y)),
                Size = DarkTheme.Scale(new Size(120, 38)),
                Enabled = false
            };
            DarkTheme.StyleButton(btnInstall, DarkTheme.AccentSuccess);
            btnInstall.Click += async (s, e) => {
                if (!catalogLoaded) {
                    await InitializeProgramsModuleAsync(true);
                } else {
                    await StartInstallation();
                }
            };
            this.Controls.Add(btnInstall);

            btnSkip = new Button {
                Text = "Skip Current",
                Location = DarkTheme.Scale(new Point(300, y)),
                Size = DarkTheme.Scale(new Size(120, 38)),
                Enabled = false
            };
            DarkTheme.StyleButton(btnSkip, DarkTheme.SurfaceHighlight);
            bool isSkipping = false;
            btnSkip.Click += async (s, e) => {
                if (isSkipping) return;
                isSkipping = true;
                btnSkip.Enabled = false;
                try {
                    if (activeWingetIndex < totalWingetCount) {
                        // Winget installs are currently queued or running
                        skipPendingCount++;
                        if (currentProgCts != null && !currentProgCts.IsCancellationRequested) {
                            try { currentProgCts.Cancel(); } catch { }
                        }
                        lblStatus.Text = "Skipping current installer...";
                        lblDetail.Text = "Cancelling and advancing...";

                        // If user spammed skip more times than remaining Winget items, and Office is running, cancel Office too
                        int remainingWinget = totalWingetCount - activeWingetIndex;
                        if (skipPendingCount >= remainingWinget && officeCts != null && !officeCts.IsCancellationRequested) {
                            try { officeCts.Cancel(); } catch { }
                            officeSkipTcs?.TrySetResult(true);
                            lblMsStatus.Text = "Microsoft Office: Skipped by user";
                            lblMsDetail.Text = "Installation cancelled.";
                            msProgressBar.Value = 100;
                        }
                    } else if (officeCts != null && !officeCts.IsCancellationRequested) {
                        // Only office is remaining
                        try { officeCts.Cancel(); } catch { }
                        officeSkipTcs?.TrySetResult(true);
                        lblMsStatus.Text = "Microsoft Office: Skipped by user";
                        lblMsDetail.Text = "Installation cancelled.";
                        msProgressBar.Value = 100;
                    }
                    await Task.Delay(350);
                } finally {
                    isSkipping = false;
                    if (!this.IsDisposed && isInstalling && (activeWingetIndex < totalWingetCount || (officeCts != null && !officeCts.IsCancellationRequested))) {
                        btnSkip.Enabled = true;
                    }
                }
            };
            this.Controls.Add(btnSkip);

            this.ClientSize = DarkTheme.Scale(new Size(580, y + 54));

            this.Shown += async (s, e) => {
                await InitializeProgramsModuleAsync(false);
            };

            this.FormClosing += (s, e) => {
                if (isInstalling) {
                    try { currentProgCts?.Cancel(); } catch { }
                    try { officeCts?.Cancel(); } catch { }
                    officeSkipTcs?.TrySetResult(true);
                }
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private async Task InitializeProgramsModuleAsync(bool forceRefresh) {
            if (isLoadingCatalog || isInstalling) return;
            isLoadingCatalog = true;
            btnInstall.Enabled = false;
            lblStatus.ForeColor = DarkTheme.TextMain;
            lblStatus.Text = "Status: Prepping WinGet & Loading Software Catalog...";
            lblDetail.ForeColor = DarkTheme.TextMuted;
            lblDetail.Text = "Checking internet connectivity...";
            progressBar.Value = 15;

            bool loadingPhaseActive = true;
            try {
                // 1. Proactive internet connectivity check
                var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
                if (!netCheck.Item1) {
                    lblStatus.ForeColor = DarkTheme.AccentDanger;
                    lblStatus.Text = "Error: No Internet Connection";
                    lblDetail.Text = netCheck.Item2;
                    progressBar.Value = 0;
                    btnInstall.Text = "Retry Load";
                    btnInstall.Enabled = true;
                    DarkTheme.ShowStyledMessageBox("No Internet Connection", "Internet access is required to prep WinGet and load the software installation manifest.\n\n" + netCheck.Item2, false);
                    return;
                }

                var statusProgress = new Progress<string>(msg => {
                    if (!this.IsDisposed && loadingPhaseActive) {
                        lblDetail.Text = msg;
                    }
                });

                // 2. Prep WinGet and obtain/parse repo manifest concurrently
                progressBar.Value = 40;
                var wingetPrepTask = ProgramInstallerEngine.PrepareWinGetAsync(statusProgress);
                var catalogTask = ProgramInstallerEngine.FetchSoftwareCatalogAsync(statusProgress, forceRefresh);

                var catalog = await catalogTask;
                progressBar.Value = 80;
                await wingetPrepTask;
                loadingPhaseActive = false;

                // 3. Dynamically populate tabs from parsed manifest
                BuildDynamicTabsFromCatalog(catalog);
                catalogLoaded = true;

                // 4. Shade already-installed programs
                lblDetail.Text = "Scanning installed software...";
                var installed = await Task.Run(() => ProgramInstallerEngine.GetInstalledDisplayNames());
                int installedMatchCount = 0;
                foreach (var kvp in checkBoxes) {
                    var cb = kvp.Value;
                    if (cb.Tag is SoftwareItem sItem && ProgramInstallerEngine.IsProgramInstalled(sItem, installed)) {
                        cb.ForeColor = Color.FromArgb(130, 210, 150); // subtle greenish tint
                        installedMatchCount++;
                    }
                }

                lblStatus.ForeColor = DarkTheme.TextMain;
                lblStatus.Text = "Status: Idle";
                lblDetail.ForeColor = DarkTheme.TextMuted;
                lblDetail.Text = string.Format("Ready — {0} packages loaded across {1} categories ({2} detected as installed).", checkBoxes.Count, catalog.Count, installedMatchCount);
                progressBar.Value = 0;
                btnInstall.Text = "Install Selected";
                btnInstall.Enabled = true;
            } catch (Exception ex) {
                catalogLoaded = false;
                lblStatus.ForeColor = DarkTheme.AccentDanger;
                lblStatus.Text = "Error: Software Manifest Load Failed";
                lblDetail.Text = ex.Message.Replace("\r", " ").Replace("\n", " ");
                progressBar.Value = 0;
                btnInstall.Text = "Retry Load";
                btnInstall.Enabled = true;
                DarkTheme.ShowStyledMessageBox("Software Catalog Load Failed", ex.Message, false);
            } finally {
                loadingPhaseActive = false;
                isLoadingCatalog = false;
            }
        }

        private void BuildDynamicTabsFromCatalog(Dictionary<string, List<SoftwareItem>> catalog) {
            tabControl.SuspendLayout();
            tabControl.TabPages.Clear();
            checkBoxes.Clear();

            if (catalog != null) {
                foreach (var kvp in catalog) {
                    string tabName = kvp.Key;
                    var items = kvp.Value;
                    if (items == null || items.Count == 0) continue;

                    var tab = new TabPage(tabName) {
                        BackColor = DarkTheme.Background
                    };
                    tabControl.TabPages.Add(tab);

                    var container = new Panel {
                        Dock = DockStyle.Fill,
                        BackColor = Color.Transparent,
                        Padding = DarkTheme.Scale(new Padding(10)),
                        AutoScroll = true
                    };
                    tab.Controls.Add(container);

                    var col1 = new FlowLayoutPanel {
                        Location = DarkTheme.Scale(new Point(10, 8)),
                        Size = DarkTheme.Scale(new Size(255, 215)),
                        FlowDirection = FlowDirection.TopDown,
                        WrapContents = false,
                        AutoSize = true,
                        BackColor = Color.Transparent
                    };
                    container.Controls.Add(col1);

                    var col2 = new FlowLayoutPanel {
                        Location = DarkTheme.Scale(new Point(275, 8)),
                        Size = DarkTheme.Scale(new Size(255, 215)),
                        FlowDirection = FlowDirection.TopDown,
                        WrapContents = false,
                        AutoSize = true,
                        BackColor = Color.Transparent
                    };
                    container.Controls.Add(col2);

                    int half = (int)Math.Ceiling(items.Count / 2.0);
                    for (int i = 0; i < items.Count; i++) {
                        var prog = items[i];
                        var cb = new CheckBox {
                            Text = prog.Name,
                            ForeColor = DarkTheme.TextMain,
                            AutoSize = true,
                            Font = DarkTheme.GetScaledFont(10.5f),
                            Margin = DarkTheme.Scale(new Padding(0, 0, 0, 4)),
                            UseMnemonic = false,
                            Tag = prog
                        };
                        if (i < half) {
                            col1.Controls.Add(cb);
                        } else {
                            col2.Controls.Add(cb);
                        }
                        checkBoxes[prog.Name] = cb;
                    }
                }
            }

            // Mutual exclusivity for Office 64-Bit vs Outlook Classic
            if (checkBoxes.ContainsKey("Outlook Classic") && checkBoxes.ContainsKey("Microsoft Office (64-Bit)")) {
                var outlookCb = checkBoxes["Outlook Classic"];
                var officeCb = checkBoxes["Microsoft Office (64-Bit)"];

                outlookCb.CheckedChanged += (s, e) => {
                    if (isInstalling) return;
                    if (outlookCb.Checked) {
                        officeCb.Enabled = false;
                        officeCb.Checked = false;
                    } else {
                        officeCb.Enabled = true;
                    }
                };

                officeCb.CheckedChanged += (s, e) => {
                    if (isInstalling) return;
                    if (officeCb.Checked) {
                        outlookCb.Enabled = false;
                        outlookCb.Checked = false;
                    } else {
                        outlookCb.Enabled = true;
                    }
                };
            }

            tabControl.ResumeLayout();
        }

        private async Task StartInstallation() {
            var selectedItems = new List<SoftwareItem>();
            foreach (var cb in checkBoxes.Values) {
                if (cb.Checked && cb.Tag is SoftwareItem item) {
                    selectedItems.Add(item);
                }
            }

            if (selectedItems.Count == 0) {
                this.DialogResult = DialogResult.OK;
                this.Close();
                return;
            }

            // Verify internet access before starting installation batch
            var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
            if (!netCheck.Item1) {
                DarkTheme.ShowStyledMessageBox("No Internet Connection", "Cannot start software installation without internet access.\n\n" + netCheck.Item2, false);
                return;
            }

            isInstalling = true;
            btnInstall.Enabled = false;
            btnSkip.Enabled = true;

            try {
                foreach (var cb in checkBoxes.Values) {
                    cb.Enabled = false;
                }

                // Check if Office/Outlook is selected to run in parallel
                SoftwareItem officeItem = null;
                for (int i = 0; i < selectedItems.Count; i++) {
                    if (selectedItems[i].Type == "MSOffice" || selectedItems[i].Type == "MSOutlook") {
                        officeItem = selectedItems[i];
                        break;
                    }
                }

                officeCts = new CancellationTokenSource();
                officeSkipTcs = new TaskCompletionSource<bool>();
                Task officeTask = null;
                if (officeItem != null) {
                    lblMsStatus.Visible = true;
                    lblMsDetail.Visible = true;
                    msProgressBar.Visible = true;

                    bool isAll = officeItem.Type == "MSOffice";
                    bool msProgressActive = true;
                    var msProgress = new Progress<BloatProgressInfo>(info => {
                        if (!this.IsDisposed && msProgressActive) {
                            lblMsStatus.Text = info.Status;
                            lblMsDetail.Text = info.Detail;
                            msProgressBar.Value = info.ProgressPercentage;
                        }
                    });

                    officeTask = Task.Run(async () => {
                        try {
                            await ProgramInstallerEngine.DeployOfficeAsync(isAll, msProgress, officeCts.Token);
                        } catch (OperationCanceledException) {
                            if (!this.IsDisposed) {
                                try {
                                    this.BeginInvoke((Action)(() => {
                                        lblMsStatus.Text = "Microsoft Office: Cancelled";
                                        lblMsDetail.Text = "Skipped by user.";
                                    }));
                                } catch { }
                            }
                        } catch (Exception ex) {
                            if (!this.IsDisposed) {
                                try {
                                    this.BeginInvoke((Action)(() => {
                                        lblMsStatus.Text = "Microsoft Office: Error";
                                        lblMsDetail.Text = ex.Message;
                                    }));
                                } catch { }
                            }
                        } finally {
                            msProgressActive = false;
                        }
                    });
                }

                // Install standard programs sequentially with individual CancellationTokenSource
                var wingetItems = new List<SoftwareItem>();
                foreach (var item in selectedItems) {
                    if (item.Type == "Winget") wingetItems.Add(item);
                }

                totalWingetCount = wingetItems.Count;
                skipPendingCount = 0;
                activeWingetIndex = 0;

                for (int i = 0; i < totalWingetCount; i++) {
                    activeWingetIndex = i;
                    var item = wingetItems[i];

                    if (skipPendingCount > 0) {
                        skipPendingCount--;
                        lblStatus.Text = "Skipped: " + item.Name;
                        lblDetail.Text = "Skipped by user request.";
                        int subPct = (int)(((i + 1.0) / Math.Max(1, totalWingetCount)) * 100);
                        progressBar.Value = Math.Max(0, Math.Min(100, subPct));
                        continue;
                    }

                    currentProgCts = new CancellationTokenSource();
                    btnSkip.Enabled = true;

                    bool progProgressActive = true;
                    var progProgress = new Progress<ProgramProgressInfo>(info => {
                        if (!this.IsDisposed && progProgressActive) {
                            lblStatus.Text = info.StatusText;
                            lblDetail.Text = info.DetailText;
                            int subPct = (int)(((i + (info.ProgressPercentage / 100.0)) / Math.Max(1, totalWingetCount)) * 100);
                            progressBar.Value = Math.Max(0, Math.Min(100, subPct));
                        }
                    });

                    try {
                        await ProgramInstallerEngine.InstallProgramDirectAsync(item, i, totalWingetCount, progProgress, currentProgCts.Token);
                        if (currentProgCts.IsCancellationRequested) {
                            lblStatus.Text = "Skipped: " + item.Name;
                            lblDetail.Text = "Moving to next program...";
                        }
                    } catch (OperationCanceledException) {
                        lblStatus.Text = "Skipped: " + item.Name;
                        lblDetail.Text = "Moving to next program...";
                    } catch (Exception ex) {
                        lblStatus.Text = "Failed: " + item.Name;
                        lblDetail.Text = ex.Message;
                    } finally {
                        progProgressActive = false;
                        if (currentProgCts != null) {
                            try { currentProgCts.Dispose(); } catch { }
                            currentProgCts = null;
                        }
                    }
                }

                activeWingetIndex = totalWingetCount;
                currentProgCts = null;

                if (officeTask != null && !officeTask.IsCompleted) {
                    if (officeCts.IsCancellationRequested) {
                        lblStatus.Text = "Microsoft Office skipped.";
                    } else {
                        lblStatus.Text = "Waiting for Microsoft Office deployment to finish...";
                        lblDetail.Text = "Click 'Skip Current' to abort Office payload and proceed.";
                        progressBar.Value = 100;
                        btnSkip.Enabled = true;
                        try {
                            await Task.WhenAny(officeTask, officeSkipTcs.Task);
                        } catch { }
                    }
                }

                lblStatus.Text = "All selected installations completed!";
                lblDetail.Text = "";
                progressBar.Value = 100;
                btnSkip.Enabled = false;
            } finally {
                isInstalling = false;
            }

            await Task.Delay(800);

            if (chkAutoExit.Checked) {
                this.RequestApplicationExit = true;
            }
            this.DialogResult = DialogResult.OK;
            this.Close();
        }
    }

    // --- Tools Form (5 Tabs with All 45+ Tools) ---
    public class ToolsForm : Form {
        private DarkTabControl tabControl;

        public ToolsForm() {
            this.Text = "Tools & Troubleshooting Suite";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(780, 520));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            tabControl = new DarkTabControl {
                Location = DarkTheme.Scale(new Point(18, 14)),
                Size = DarkTheme.Scale(new Size(744, 435)),
                Font = DarkTheme.GetScaledFont(11f)
            };
            this.Controls.Add(tabControl);

            AddCategoryTab("System Repair", ExternalToolsEngine.GetSystemRepairTools());
            AddCategoryTab("Disk & Storage", ExternalToolsEngine.GetDiskTools());
            AddCategoryTab("Network & Connectivity", ExternalToolsEngine.GetNetworkTools());
            AddCategoryTab("Viewers & Utilities", ExternalToolsEngine.GetViewerTools());

            var btnFetchOnline = new Button {
                Text = "🌐 Load Online Tools",
                Location = DarkTheme.Scale(new Point(18, 460)),
                Size = DarkTheme.Scale(new Size(175, 38))
            };
            DarkTheme.StyleButton(btnFetchOnline, DarkTheme.SurfaceHighlight);

            var lblFetchStatus = new Label {
                Location = DarkTheme.Scale(new Point(202, 468)),
                Size = DarkTheme.Scale(new Size(270, 24)),
                ForeColor = DarkTheme.TextMuted,
                Font = DarkTheme.GetScaledFont(9.5f),
                Text = "",
                UseMnemonic = false
            };

            btnFetchOnline.Click += async (s, e) => {
                await LoadOnlineToolsAsync(btnFetchOnline, lblFetchStatus);
            };
            this.Controls.Add(btnFetchOnline);
            this.Controls.Add(lblFetchStatus);

            var btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(652, 460)),
                Size = DarkTheme.Scale(new Size(110, 38)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            var btnLaunch = new Button {
                Text = "Launch Selected Tool",
                Location = DarkTheme.Scale(new Point(480, 460)),
                Size = DarkTheme.Scale(new Size(160, 38))
            };
            DarkTheme.StyleButton(btnLaunch, DarkTheme.AccentPurple);
            btnLaunch.Click += (s, e) => {
                if (tabControl.SelectedTab?.Controls[0] is DarkListView lv && lv.SelectedItems.Count > 0) {
                    if (lv.SelectedItems[0].Tag is ExternalToolItem tool) {
                        ExecuteTool(tool);
                    }
                }
            };
            this.Controls.Add(btnLaunch);

            this.Shown += async (s, e) => {
                lblFetchStatus.ForeColor = DarkTheme.TextMuted;
                lblFetchStatus.Text = "Checking internet access...";
                var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
                if (this.IsDisposed) return;

                if (!netCheck.Item1) {
                    lblFetchStatus.ForeColor = DarkTheme.AccentDanger;
                    lblFetchStatus.Text = "Offline — no internet access detected.";
                    DarkTheme.ShowStyledMessageBox(
                        "No Internet Connection",
                        "Internet access is currently unavailable.\n\n" + netCheck.Item2 + "\n\nBuilt-in offline system utilities can still be used, but loading online tools or downloading external utilities requires an active internet connection.",
                        false
                    );
                } else {
                    lblFetchStatus.ForeColor = DarkTheme.TextMuted;
                    lblFetchStatus.Text = "Click 'Load Online Tools' to fetch remote tools.";
                }
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private TabPage AddCategoryTab(string title, List<ExternalToolItem> tools) {
            var tab = new TabPage(title) {
                BackColor = DarkTheme.Background
            };

            var lv = new DarkListView {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            lv.Columns.Add("Tool Name", DarkTheme.Scale(240));
            lv.Columns.Add("Description", DarkTheme.Scale(475));

            if (tools != null) {
                foreach (var t in tools) {
                    var lvi = new ListViewItem(t.Name);
                    lvi.SubItems.Add(t.Description);
                    lvi.Tag = t;
                    lv.Items.Add(lvi);
                }
            }

            lv.DoubleClick += (s, e) => {
                if (lv.SelectedItems.Count > 0 && lv.SelectedItems[0].Tag is ExternalToolItem tool) {
                    ExecuteTool(tool);
                }
            };

            tab.Controls.Add(lv);
            tabControl.TabPages.Add(tab);
            return tab;
        }

        private TabPage GetOrCreateCategoryTab(string title) {
            foreach (TabPage tab in tabControl.TabPages) {
                if (tab.Text.Equals(title, StringComparison.OrdinalIgnoreCase)) {
                    return tab;
                }
            }
            return AddCategoryTab(title, new List<ExternalToolItem>());
        }

        private async Task LoadOnlineToolsAsync(Button btn, Label statusLabel) {
            btn.Enabled = false;
            statusLabel.ForeColor = DarkTheme.AccentPurple;
            statusLabel.Text = "Checking internet connectivity...";
            try {
                var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
                if (!netCheck.Item1) {
                    statusLabel.ForeColor = DarkTheme.AccentDanger;
                    statusLabel.Text = "Error: No internet connection.";
                    btn.Text = "🌐 Retry Online Tools";
                    btn.Enabled = true;
                    DarkTheme.ShowStyledMessageBox("No Internet Connection", "Cannot load the online tools catalog without internet access.\n\n" + netCheck.Item2, false);
                    return;
                }

                bool fetchActive = true;
                var progress = new Progress<string>(msg => {
                    if (!this.IsDisposed && fetchActive) {
                        statusLabel.Text = msg;
                    }
                });

                List<ExternalToolItem> tools;
                try {
                    tools = await ToolVersionResolver.FetchRemoteToolsCatalogAsync(progress, true);
                } finally {
                    fetchActive = false;
                }
                if (tools == null || tools.Count == 0) {
                    statusLabel.ForeColor = DarkTheme.AccentDanger;
                    statusLabel.Text = "No online tools found in manifest.";
                    btn.Text = "🌐 Retry Online Tools";
                    btn.Enabled = true;
                    DarkTheme.ShowStyledMessageBox("Online Tools Empty", "The remote tools manifest returned no tools.", false);
                    return;
                }

                int addedCount = 0;
                foreach (var t in tools) {
                    if (t == null || string.IsNullOrEmpty(t.Category)) continue;

                    var tab = GetOrCreateCategoryTab(t.Category);
                    if (tab.Controls.Count > 0 && tab.Controls[0] is DarkListView lv) {
                        bool exists = false;
                        foreach (ListViewItem existing in lv.Items) {
                            if (existing.Text.Equals(t.Name, StringComparison.OrdinalIgnoreCase)) {
                                exists = true;
                                break;
                            }
                        }
                        if (!exists) {
                            var lvi = new ListViewItem(t.Name);
                            lvi.SubItems.Add(t.Description);
                            lvi.Tag = t;
                            lv.Items.Add(lvi);
                            addedCount++;
                        }
                    }
                }

                statusLabel.ForeColor = DarkTheme.AccentSuccess;
                statusLabel.Text = string.Format("Loaded {0} online tools.", addedCount);
                btn.Text = "✓ Tools Loaded";
            } catch (Exception ex) {
                statusLabel.ForeColor = DarkTheme.AccentDanger;
                statusLabel.Text = "Failed to load online tools (click Retry).";
                btn.Text = "🌐 Retry Online Tools";
                btn.Enabled = true;
                DarkTheme.ShowStyledMessageBox("Online Tools Load Error", ex.Message, false);
            }
        }

        private void LaunchStandaloneConsoleTool(string toolName, string target, string arguments) {
            try {
                string cmdArgs = string.Format("/c \"title Hat's Multitool - {0} & {1} {2} & echo. & pause\"", toolName, target, arguments ?? "");
                var psi = new ProcessStartInfo {
                    FileName = "cmd.exe",
                    Arguments = cmdArgs,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
            } catch (Exception ex) {
                DarkTheme.ShowStyledMessageBox("Launch Failed", "Failed to launch " + toolName + ":\n" + ex.Message, false);
            }
        }

        private void ExecuteTool(ExternalToolItem tool) {
            try {
                if (tool.ActionType == "Gui" || tool.ActionType == "Executable") {
                    try {
                        Process.Start(new ProcessStartInfo {
                            FileName = tool.Target,
                            Arguments = tool.Arguments ?? "",
                            UseShellExecute = true
                        });
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Launch Failed", "Failed to launch " + tool.Name + ":\n" + ex.Message, false);
                    }
                } else if (tool.ActionType == "Command") {
                    if (tool.Target.Equals("perfmon.exe", StringComparison.OrdinalIgnoreCase) ||
                        tool.Target.Equals("cleanmgr.exe", StringComparison.OrdinalIgnoreCase)) {
                        try {
                            Process.Start(new ProcessStartInfo {
                                FileName = tool.Target,
                                Arguments = tool.Arguments ?? "",
                                UseShellExecute = true
                            });
                        } catch (Exception ex) {
                            DarkTheme.ShowStyledMessageBox("Launch Failed", "Failed to launch " + tool.Name + ":\n" + ex.Message, false);
                        }
                    } else {
                        LaunchStandaloneConsoleTool(tool.Name, tool.Target, tool.Arguments);
                    }
                } else if (tool.ActionType == "Download") {
                    DarkTheme.LaunchModelessForm(() => new DownloadDialogForm(tool.Name, tool.Description, tool.DownloadUrl, tool.ExeInsideArchive, tool.Sha256));
                } else if (tool.ActionType == "InternalDialog") {
                    switch (tool.Target) {
                        case "storage_health":
                            DarkTheme.LaunchModelessForm(() => new StorageHealthForm());
                            break;
                        case "speed_test":
                            DarkTheme.LaunchModelessForm(() => new SpeedTestForm());
                            break;
                        case "packet_loss":
                            DarkTheme.LaunchModelessForm(() => new PacketLossForm());
                            break;
                        case "tcp_checker":
                            DarkTheme.LaunchModelessForm(() => new TcpCheckerForm());
                            break;
                        case "bitlocker_manager":
                            DarkTheme.LaunchModelessForm(() => new BitLockerManagerForm());
                            break;
                        case "startup_manager":
                            DarkTheme.LaunchModelessForm(() => new StartupManagerForm());
                            break;
                        case "winupdate_reset":
                            DarkTheme.LaunchModelessForm(() => new WindowsUpdateResetForm());
                            break;
                        case "oem_key":
                            DarkTheme.LaunchModelessForm(() => new OEMKeyReaderForm());
                            break;
                    }
                } else if (tool.ActionType == "Special") {
                    ExecuteSpecialTool(tool.Target);
                }
            } catch (Exception ex) {
                DarkTheme.ShowStyledMessageBox("Launch Failed", "Failed to launch tool:\n" + ex.Message, false);
            }
        }

        private void ExecuteSpecialTool(string target) {
            switch (target) {
                case "hosts_reset":
                    try {
                        string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
                        string defaultHosts = "# Copyright (c) 1993-2009 Microsoft Corp.\n# Clean default hosts file generated by Hat's Multitool\n127.0.0.1       localhost\n::1             localhost\n";
                        if (File.Exists(hostsPath)) {
                            File.Copy(hostsPath, hostsPath + ".bak", true);
                        }
                        File.WriteAllText(hostsPath, defaultHosts);
                        DarkTheme.ShowStyledMessageBox("HOSTS File Reset", "HOSTS file has been reset to clean Microsoft default.\n(Backup saved to hosts.bak)", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Failed to reset HOSTS file: " + ex.Message, false);
                    }
                    break;
                case "settings_visibility":
                    try {
                        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", true)) {
                            if (key != null) key.DeleteValue("SettingsPageVisibility", false);
                        }
                        DarkTheme.ShowStyledMessageBox("Settings Policy Cleared", "Settings page visibility restrictions have been cleared. All Windows Settings pages are now visible.", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Failed to clear policy: " + ex.Message, false);
                    }
                    break;
                case "flush_dns":
                    DarkTheme.LaunchModelessForm(() => new NetworkResetForm());
                    break;
                case "battery_report":
                    try {
                        string outHtml = Path.Combine(Path.GetTempPath(), "battery_report.html");
                        var proc = Process.Start(new ProcessStartInfo("powercfg.exe", string.Format("/batteryreport /output \"{0}\"", outHtml)) { CreateNoWindow = true, UseShellExecute = false });
                        proc?.WaitForExit();
                        if (File.Exists(outHtml)) Process.Start(outHtml);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Failed to generate battery report: " + ex.Message, false);
                    }
                    break;
                case "safeboot_min":
                    try {
                        Process.Start(new ProcessStartInfo("bcdedit.exe", "/set {current} safeboot minimal") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        DarkTheme.ShowStyledMessageBox("Safe Boot Configured", "Safe Boot (Minimal Mode) has been enabled for the next system restart.", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Error configuring Safe Boot: " + ex.Message, false);
                    }
                    break;
                case "safeboot_net":
                    try {
                        Process.Start(new ProcessStartInfo("bcdedit.exe", "/set {current} safeboot network") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        DarkTheme.ShowStyledMessageBox("Safe Boot Configured", "Safe Boot with Networking has been enabled for the next system restart.", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Error configuring Safe Boot: " + ex.Message, false);
                    }
                    break;
                case "safeboot_disable":
                    try {
                        Process.Start(new ProcessStartInfo("bcdedit.exe", "/deletevalue {current} safeboot") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        DarkTheme.ShowStyledMessageBox("Safe Boot Disabled", "Safe Boot has been disabled. Normal Windows startup restored.", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Error disabling Safe Boot: " + ex.Message, false);
                    }
                    break;
                case "restart_explorer":
                    try {
                        foreach (var p in Process.GetProcessesByName("explorer")) {
                            try { p.Kill(); } catch { }
                        }
                        Process.Start("explorer.exe");
                        DarkTheme.ShowStyledMessageBox("Explorer Restarted", "Windows Explorer has been restarted successfully.", true);
                    } catch (Exception ex) {
                        DarkTheme.ShowStyledMessageBox("Error", "Failed to restart Explorer: " + ex.Message, false);
                    }
                    break;
                case "ninja_removal":
                    _ = Task.Run(async () => {
                        try {
                            var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
                            if (!netCheck.Item1) {
                                this.BeginInvoke((Action)(() => {
                                    DarkTheme.ShowStyledMessageBox("No Internet Connection", "Cannot download the NinjaOne removal script without internet access.\n\n" + netCheck.Item2, false);
                                }));
                                return;
                            }
                            string tempScript = Path.Combine(HMT.Engines.HmtSecurityPaths.GetAdminStagingDir("Scripts"), "NinjaOneAgentRemoval.ps1");
                            using (var client = new HttpClient()) {
                                client.Timeout = TimeSpan.FromSeconds(15);
                                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) HatsMultitool");
                                using (var resp = await client.GetAsync("https://hatsthings.com/MultitoolFiles/NinjaOneAgentRemoval.ps1")) {
                                    resp.EnsureSuccessStatusCode();
                                    if (resp.RequestMessage?.RequestUri == null ||
                                        !string.Equals(resp.RequestMessage.RequestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) {
                                        throw new InvalidOperationException("Refused non-HTTPS response while downloading NinjaOneAgentRemoval.ps1.");
                                    }
                                    string scriptText = await resp.Content.ReadAsStringAsync();
                                    if (string.IsNullOrWhiteSpace(scriptText) || scriptText.TrimStart().StartsWith("<", StringComparison.Ordinal)) {
                                        throw new InvalidOperationException("Downloaded NinjaOneAgentRemoval.ps1 content was empty or unexpected HTML.");
                                    }
                                    File.WriteAllText(tempScript, scriptText, Encoding.UTF8);
                                }
                            }
                            var psi = new ProcessStartInfo {
                                FileName = "powershell.exe",
                                Arguments = string.Format("-NoProfile -File \"{0}\"", tempScript),
                                UseShellExecute = true,
                                Verb = "runas"
                            };
                            Process.Start(psi);
                        } catch (Exception ex) {
                            string formatted = NetworkConnectivityHelper.FormatNetworkException(ex, "NinjaOneAgentRemoval.ps1");
                            this.BeginInvoke((Action)(() => {
                                DarkTheme.ShowStyledMessageBox("Error", "Failed to run Ninja removal:\n" + formatted, false);
                            }));
                        }
                    });
                    break;
            }
        }
    }

    // --- Download Dialog Form ---
    public class DownloadDialogForm : Form {
        private Label lblTitle;
        private Label lblStatus;
        private SmoothProgressBar progressBar;
        private Button btnCancel;
        private CancellationTokenSource cts = new CancellationTokenSource();

        public DownloadDialogForm(string toolName, string description, string downloadUrl, string exeInsideArchive, string expectedSha256 = "") {
            this.Text = "Downloading " + toolName;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(480, 180));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            lblTitle = new Label {
                Text = "Downloading " + toolName + "...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 18)),
                Size = DarkTheme.Scale(new Size(440, 24)),
                Font = DarkTheme.GetScaledFont(12f, FontStyle.Bold)
            };
            this.Controls.Add(lblTitle);

            lblStatus = new Label {
                Text = "Connecting to download server...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 48)),
                Size = DarkTheme.Scale(new Size(440, 20)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            this.Controls.Add(lblStatus);

            progressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, 78)),
                Size = DarkTheme.Scale(new Size(440, 20)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPurple,
                ProgressColorEnd = DarkTheme.AccentPrimary,
                ShowShimmer = true
            };
            this.Controls.Add(progressBar);

            btnCancel = new Button {
                Text = "Cancel",
                Location = DarkTheme.Scale(new Point(350, 120)),
                Size = DarkTheme.Scale(new Size(110, 36)),
                DialogResult = DialogResult.Cancel
            };
            DarkTheme.StyleButton(btnCancel, DarkTheme.SurfaceHighlight);
            btnCancel.Click += (s, e) => {
                cts.Cancel();
                this.Close();
            };
            this.Controls.Add(btnCancel);

            this.Shown += async (s, e) => {
                try {
                    string extDir = ExternalToolsEngine.GetExtProgramDir();
                    string targetFolder = Path.Combine(extDir, Regex.Replace(toolName, @"[^\w\.-]", ""));
                    if (!Directory.Exists(targetFolder)) Directory.CreateDirectory(targetFolder);

                    string effectiveUrl = downloadUrl;
                    string effectiveExe = exeInsideArchive;
                    string effectiveSha256 = (expectedSha256 ?? string.Empty).Trim().ToLowerInvariant();

                    Func<string> findTargetExe = () => {
                        if (string.IsNullOrEmpty(effectiveExe)) return null;
                        string direct = Path.Combine(targetFolder, effectiveExe);
                        if (File.Exists(direct)) return direct;
                        if (Directory.Exists(targetFolder)) {
                            try {
                                var files = Directory.GetFiles(targetFolder, "*.exe", SearchOption.AllDirectories);
                                foreach (var f in files) {
                                    if (string.Equals(Path.GetFileName(f), effectiveExe, StringComparison.OrdinalIgnoreCase)) {
                                        return f;
                                    }
                                }
                                string targetBase = Path.GetFileNameWithoutExtension(effectiveExe);
                                foreach (var f in files) {
                                    string fn = Path.GetFileNameWithoutExtension(f);
                                    if (fn.IndexOf(targetBase, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        targetBase.IndexOf(fn, StringComparison.OrdinalIgnoreCase) >= 0) {
                                        return f;
                                    }
                                }
                                if (files.Length == 1) return files[0];
                            } catch { }
                        }
                        return null;
                    };

                    Func<string, string> computeFileSha256 = (filePath) => {
                        using (var sha = SHA256.Create())
                        using (var stream = File.OpenRead(filePath)) {
                            byte[] digest = sha.ComputeHash(stream);
                            return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
                        }
                    };

                    string targetExe = findTargetExe();
                    if (targetExe != null && !string.IsNullOrEmpty(effectiveSha256) &&
                        !string.IsNullOrEmpty(effectiveUrl) && !effectiveUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
                        try {
                            string cachedHash = computeFileSha256(targetExe);
                            if (!string.Equals(cachedHash, effectiveSha256, StringComparison.OrdinalIgnoreCase)) {
                                File.Delete(targetExe);
                                targetExe = null;
                            }
                        } catch {
                            targetExe = null;
                        }
                    }

                    if (targetExe == null) {
                        lblStatus.Text = "Checking internet connectivity...";
                        var netCheck = await NetworkConnectivityHelper.CheckInternetAccessAsync();
                        if (!netCheck.Item1) {
                            throw new InvalidOperationException(netCheck.Item2);
                        }

                        try {
                            lblStatus.Text = "Checking latest version for " + toolName + "...";
                            var resolved = await ToolVersionResolver.ResolveToolAsync(toolName, downloadUrl, exeInsideArchive, expectedSha256);
                            if (resolved != null && !string.IsNullOrEmpty(resolved.DownloadUrl)) {
                                effectiveUrl = resolved.DownloadUrl;
                                if (!string.IsNullOrEmpty(resolved.ExeInsideArchive)) {
                                    effectiveExe = resolved.ExeInsideArchive;
                                }
                                if (!string.IsNullOrEmpty(resolved.Sha256)) {
                                    effectiveSha256 = resolved.Sha256.Trim().ToLowerInvariant();
                                }
                            }
                        } catch { }

                        Uri parsedDownloadUri;
                        if (!Uri.TryCreate(effectiveUrl, UriKind.Absolute, out parsedDownloadUri) ||
                            !string.Equals(parsedDownloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) {
                            throw new InvalidOperationException("Refused non-HTTPS download URL for " + toolName + ".");
                        }

                        lblStatus.Text = "Connecting to download server...";
                        using (var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
                        using (var client = new HttpClient(handler)) {
                            client.Timeout = TimeSpan.FromMinutes(10);
                            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/120.0.0.0");
                            using (var resp = await client.GetAsync(effectiveUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token)) {
                                resp.EnsureSuccessStatusCode();
                                if (resp.RequestMessage?.RequestUri == null ||
                                    !string.Equals(resp.RequestMessage.RequestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) {
                                    throw new InvalidOperationException("Download redirected to a non-HTTPS URL for " + toolName + ".");
                                }
                                long total = resp.Content.Headers.ContentLength ?? -1L;

                                string fileName = null;
                                if (resp.RequestMessage?.RequestUri != null) {
                                    string cand = Path.GetFileName(resp.RequestMessage.RequestUri.AbsolutePath);
                                    if (!string.IsNullOrEmpty(cand) && Path.HasExtension(cand)) {
                                        fileName = cand;
                                    }
                                }
                                if (string.IsNullOrEmpty(fileName)) {
                                    string cand = Path.GetFileName(new Uri(effectiveUrl).AbsolutePath);
                                    if (!string.IsNullOrEmpty(cand) && Path.HasExtension(cand)) {
                                        fileName = cand;
                                    }
                                }
                                if (string.IsNullOrEmpty(fileName)) {
                                    fileName = !string.IsNullOrEmpty(effectiveExe) ? effectiveExe : "download.tmp";
                                }

                                string downloadFile = Path.Combine(targetFolder, fileName);
                                string tempPart = Path.Combine(targetFolder, ".download-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
                                try {
                                    using (var stream = await resp.Content.ReadAsStreamAsync())
                                    using (var fs = new FileStream(tempPart, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true)) {
                                        byte[] buf = new byte[262144];
                                        long totalRead = 0;
                                        long lastBytes = 0;
                                        int read;
                                        var swUi = Stopwatch.StartNew();
                                        var swWindow = Stopwatch.StartNew();
                                        double speedMbps = 0.0;
                                        while ((read = await stream.ReadAsync(buf, 0, buf.Length, cts.Token)) > 0) {
                                            await fs.WriteAsync(buf, 0, read, cts.Token);
                                            totalRead += read;

                                            if (swUi.ElapsedMilliseconds >= 150) {
                                                swUi.Restart();
                                                double winSec = Math.Max(0.05, swWindow.Elapsed.TotalSeconds);
                                                long delta = totalRead - lastBytes;
                                                lastBytes = totalRead;
                                                swWindow.Restart();
                                                speedMbps = ((delta * 8.0) / 1048576.0) / winSec;

                                                if (total > 0) {
                                                    int pct = (int)((totalRead * 100) / total);
                                                    progressBar.Value = pct;
                                                    lblStatus.Text = string.Format("Downloading... {0}% ({1:F1} MB / {2:F1} MB @ {3:F1} Mbps)", pct, totalRead / 1048576.0, total / 1048576.0, speedMbps);
                                                } else {
                                                    lblStatus.Text = string.Format("Downloading... {0:F1} MB @ {1:F1} Mbps", totalRead / 1048576.0, speedMbps);
                                                }
                                            }
                                        }
                                    }

                                    if (!string.IsNullOrEmpty(effectiveSha256)) {
                                        lblStatus.Text = "Verifying download integrity...";
                                        string actualHash = await Task.Run(() => computeFileSha256(tempPart), cts.Token);
                                        if (!string.Equals(actualHash, effectiveSha256, StringComparison.OrdinalIgnoreCase)) {
                                            throw new InvalidOperationException("Integrity verification failed: SHA-256 checksum mismatch for " + toolName + ".");
                                        }
                                    }

                                    bool isZip = downloadFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                                    bool isExe = downloadFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                                    byte[] magic = new byte[2];
                                    int magicRead = 0;
                                    using (var hdrStream = File.OpenRead(tempPart)) {
                                        magicRead = hdrStream.Read(magic, 0, 2);
                                    }
                                    if (magicRead < 2 ||
                                        (isZip && (magic[0] != 0x50 || magic[1] != 0x4B)) ||
                                        (isExe && (magic[0] != 0x4D || magic[1] != 0x5A))) {
                                        throw new InvalidOperationException("Downloaded file for " + toolName + " failed format validation (unexpected file header).");
                                    }

                                    if (isZip) {
                                        lblStatus.Text = "Extracting files...";
                                        await Task.Run(() => {
                                            // Zip-slip protection: every entry must resolve to a path inside the target folder.
                                            string extractRoot = Path.GetFullPath(targetFolder);
                                            if (!extractRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) {
                                                extractRoot += Path.DirectorySeparatorChar;
                                            }
                                            using (var zipStream = File.OpenRead(tempPart))
                                            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read)) {
                                                // Validate the whole archive first so a malicious entry aborts before anything is written.
                                                foreach (var entry in archive.Entries) {
                                                    string checkPath = Path.GetFullPath(Path.Combine(extractRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                                                    if (!checkPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase)) {
                                                        throw new InvalidOperationException("The downloaded archive was rejected because the entry '" + entry.FullName + "' would be extracted outside the destination folder.");
                                                    }
                                                }
                                                foreach (var entry in archive.Entries) {
                                                    string normalizedPath = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                                                    string destPath = Path.GetFullPath(Path.Combine(extractRoot, normalizedPath));
                                                    if (!destPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase)) {
                                                        continue;
                                                    }
                                                    if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) {
                                                        if (!Directory.Exists(destPath)) Directory.CreateDirectory(destPath);
                                                        continue;
                                                    }
                                                    string parent = Path.GetDirectoryName(destPath);
                                                    if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) {
                                                        Directory.CreateDirectory(parent);
                                                    }
                                                    using (var entryStream = entry.Open())
                                                    using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
                                                        entryStream.CopyTo(outStream);
                                                    }
                                                }
                                            }
                                        }, cts.Token);
                                    } else {
                                        if (File.Exists(downloadFile)) File.Delete(downloadFile);
                                        File.Move(tempPart, downloadFile);
                                    }
                                } finally {
                                    try { if (File.Exists(tempPart)) File.Delete(tempPart); } catch { }
                                }

                                targetExe = findTargetExe();
                                if (targetExe == null && File.Exists(downloadFile) && downloadFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                                    targetExe = downloadFile;
                                }
                            }
                        }
                    }

                    lblStatus.Text = "Launching " + toolName + "...";
                    progressBar.Value = 100;
                    if (!string.IsNullOrEmpty(targetExe) && File.Exists(targetExe)) {
                        var psi = new ProcessStartInfo {
                            FileName = targetExe,
                            WorkingDirectory = Path.GetDirectoryName(targetExe),
                            UseShellExecute = true
                        };
                        var proc = Process.Start(psi);
                        if (proc != null) {
                            _ = Task.Run(async () => {
                                for (int i = 0; i < 30; i++) {
                                    await Task.Delay(300);
                                    try {
                                        proc.Refresh();
                                        if (proc.HasExited) break;
                                        IntPtr hWnd = proc.MainWindowHandle;
                                        if (hWnd != IntPtr.Zero) {
                                            NativeMethods.ShowWindow(hWnd, 9); // SW_RESTORE
                                            NativeMethods.SetForegroundWindow(hWnd);
                                            break;
                                        }
                                    } catch { }
                                }
                            });
                        }
                    } else {
                        throw new FileNotFoundException("Could not locate executable: " + effectiveExe);
                    }
                    await Task.Delay(400);
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                } catch (Exception ex) {
                    if (!cts.IsCancellationRequested) {
                        string detailedMsg = NetworkConnectivityHelper.FormatNetworkException(ex, toolName);
                        DarkTheme.ShowStyledMessageBox("Download Failed", "Failed to download or launch " + toolName + ":\n\n" + detailedMsg, false);
                        this.Close();
                    }
                }
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Speed Test Form ---
    public class SpeedTestForm : Form {
        private Label lblServer;
        private Label lblPing;
        private Label lblJitter;
        private Label lblDownload;
        private Label lblUpload;
        private Label lblPhase;
        private SmoothGraphControl chart;
        private DarkComboBox cbStreams;
        private Button btnStart;
        private Button btnClose;
        private FastSpeedTestEngine speedEngine = new FastSpeedTestEngine();
        private bool isTesting = false;

        public SpeedTestForm() {
            this.Text = "Internet Speed Test";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(680, 442));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            lblServer = new Label {
                Text = "Server: Cloudflare Anycast Edge Network (Global CDN)",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 15)),
                Size = DarkTheme.Scale(new Size(640, 20)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            this.Controls.Add(lblServer);

            // 4 Metric Cards Panel
            var pnlCards = new Panel {
                Location = DarkTheme.Scale(new Point(20, 42)),
                Size = DarkTheme.Scale(new Size(640, 80)),
                BackColor = Color.Transparent
            };
            this.Controls.Add(pnlCards);

            lblPing = CreateCard(pnlCards, "PING", "-- ms", 0, 152, DarkTheme.TextMain);
            lblJitter = CreateCard(pnlCards, "JITTER", "-- ms", 162, 152, DarkTheme.TextMain);
            lblDownload = CreateCard(pnlCards, "DOWNLOAD", "-- Mbps", 324, 152, Color.FromArgb(0, 168, 252));
            lblUpload = CreateCard(pnlCards, "UPLOAD", "-- Mbps", 486, 152, Color.FromArgb(189, 0, 255));

            lblPhase = new Label {
                Text = "Ready to test",
                ForeColor = DarkTheme.TextMain,
                Font = DarkTheme.GetScaledFont(12f, FontStyle.Bold),
                Location = DarkTheme.Scale(new Point(20, 130)),
                Size = DarkTheme.Scale(new Size(640, 20)),
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false
            };
            this.Controls.Add(lblPhase);

            chart = new SmoothGraphControl {
                Location = DarkTheme.Scale(new Point(20, 155)),
                Size = DarkTheme.Scale(new Size(640, 220)),
                UnitLabel = "Mbps",
                LineColor = Color.FromArgb(0, 168, 252),
                MaxPoints = 250,
                EnableSmoothing = true,
                SmoothWeight = 0.15
            };
            this.Controls.Add(chart);

            // Bottom Settings
            int yBot = 390;
            var lblStr = new Label { Text = "Streams:", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(20, yBot + 6)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f) };
            this.Controls.Add(lblStr);

            cbStreams = new DarkComboBox {
                Location = DarkTheme.Scale(new Point(85, yBot)),
                Size = DarkTheme.Scale(new Size(200, 28)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            cbStreams.Items.AddRange(new object[] { "2 Streams", "4 Streams (Recommended)", "8 Streams", "16 Streams (Gigabit+)" });
            cbStreams.SelectedIndex = 1;
            this.Controls.Add(cbStreams);

            btnStart = new Button {
                Text = "Start Test",
                Location = DarkTheme.Scale(new Point(415, yBot - 2)),
                Size = DarkTheme.Scale(new Size(120, 36))
            };
            DarkTheme.StyleButton(btnStart, DarkTheme.AccentSuccess);
            btnStart.Click += async (s, e) => await RunSpeedTestAsync();
            this.Controls.Add(btnStart);

            btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(545, yBot - 2)),
                Size = DarkTheme.Scale(new Size(115, 36)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            this.Shown += async (s, e) => {
                try {
                    using (var client = new HttpClient()) {
                        client.Timeout = TimeSpan.FromSeconds(3);
                        string meta = await client.GetStringAsync("https://speed.cloudflare.com/meta");
                        var matchCity = Regex.Match(meta, @"""city""\s*:\s*""([^""]+)""");
                        var matchCountry = Regex.Match(meta, @"""country""\s*:\s*""([^""]+)""");
                        var matchColo = Regex.Match(meta, @"""colo""\s*:\s*""([^""]+)""");
                        if (matchCity.Success && matchCountry.Success) {
                            lblServer.Text = string.Format("Server: Cloudflare Edge - {0}, {1} (Colo: {2})", matchCity.Groups[1].Value, matchCountry.Groups[1].Value, matchColo.Groups[1].Value);
                        }
                    }
                } catch { }
            };

            this.FormClosing += (s, e) => speedEngine?.Cancel();
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private Label CreateCard(Panel parent, string title, string initialVal, int left, int width, Color valColor) {
            var p = new Panel {
                Location = DarkTheme.Scale(new Point(left, 0)),
                Size = DarkTheme.Scale(new Size(width, 80)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            parent.Controls.Add(p);

            var lTitle = new Label {
                Text = title,
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(0, 8)),
                Size = DarkTheme.Scale(new Size(width, 18)),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = DarkTheme.GetScaledFont(10f)
            };
            p.Controls.Add(lTitle);

            var lVal = new Label {
                Text = initialVal,
                ForeColor = valColor,
                Font = DarkTheme.GetScaledFont(16f, FontStyle.Bold),
                Location = DarkTheme.Scale(new Point(0, 30)),
                Size = DarkTheme.Scale(new Size(width, 30)),
                TextAlign = ContentAlignment.MiddleCenter
            };
            p.Controls.Add(lVal);
            return lVal;
        }

        private async Task RunSpeedTestAsync() {
            if (isTesting) {
                speedEngine.Cancel();
                isTesting = false;
                btnStart.Text = "Start Test";
                DarkTheme.StyleButton(btnStart, DarkTheme.AccentSuccess);
                lblPhase.Text = "Test cancelled.";
                cbStreams.Enabled = true;
                btnClose.Enabled = true;
                return;
            }

            isTesting = true;
            btnStart.Text = "Cancel Test";
            DarkTheme.StyleButton(btnStart, DarkTheme.AccentDanger);
            cbStreams.Enabled = false;
            btnClose.Enabled = false;
            chart.Clear();

            int streams = 4;
            if (cbStreams.SelectedIndex == 0) streams = 2;
            if (cbStreams.SelectedIndex == 2) streams = 8;
            if (cbStreams.SelectedIndex == 3) streams = 16;

            // Phase 1: Ping & Jitter
            lblPhase.Text = "Testing Latency & Jitter (Cloudflare Anycast)...";
            lblPhase.ForeColor = DarkTheme.AccentPrimary;
            lblPing.Text = "-- ms";
            lblJitter.Text = "-- ms";
            lblDownload.Text = "-- Mbps";
            lblUpload.Text = "-- Mbps";

            await Task.Run(() => {
                var pings = new List<double>();
                using (var ping = new Ping()) {
                    for (int i = 0; i < 10 && isTesting; i++) {
                        try {
                            var reply = ping.Send("1.1.1.1", 1000);
                            if (reply.Status == IPStatus.Success) {
                                pings.Add(reply.RoundtripTime);
                            }
                        } catch { }
                        Thread.Sleep(50);
                    }
                }

                if (pings.Count > 0) {
                    double avg = 0;
                    foreach (var p in pings) avg += p;
                    avg /= pings.Count;

                    double jitterSum = 0;
                    for (int j = 1; j < pings.Count; j++) {
                        jitterSum += Math.Abs(pings[j] - pings[j - 1]);
                    }
                    double jitter = jitterSum / Math.Max(1, pings.Count - 1);

                    this.BeginInvoke((Action)(() => {
                        lblPing.Text = string.Format("{0:F1} ms", avg);
                        lblJitter.Text = string.Format("{0:F1} ms", jitter);
                    }));
                }
            });

            if (!isTesting) return;

            // Phase 2: Download Test
            Color colorBlue = Color.FromArgb(0, 168, 252);
            lblPhase.Text = string.Format("Testing Download Speed ({0} streams)...", streams);
            lblPhase.ForeColor = colorBlue;
            chart.LineColor = colorBlue;

            speedEngine.StartDownloadTest("https://speed.cloudflare.com/__down", streams, 6, 14);

            while (!speedEngine.IsFinished && isTesting) {
                var sample = speedEngine.CurrentSample;
                if (sample != null) {
                    this.BeginInvoke((Action)(() => {
                        lblDownload.Text = string.Format("{0:F1} Mbps", sample.AverageMbps);
                        chart.AddPoint((float)sample.CurrentMbps);
                    }));
                }
                await Task.Delay(80);
            }

            if (speedEngine.Result != null) {
                lblDownload.Text = string.Format("{0:F1} Mbps", speedEngine.Result.AverageMbps);
            }

            if (!isTesting) return;

            // Phase 3: Upload Test
            Color colorPurple = Color.FromArgb(189, 0, 255);
            lblPhase.Text = string.Format("Testing Upload Speed ({0} streams)...", streams);
            lblPhase.ForeColor = colorPurple;
            chart.LineColor = colorPurple;

            speedEngine.StartUploadTest("https://speed.cloudflare.com/__up", streams, 6, 14);

            while (!speedEngine.IsFinished && isTesting) {
                var sample = speedEngine.CurrentSample;
                if (sample != null) {
                    this.BeginInvoke((Action)(() => {
                        lblUpload.Text = string.Format("{0:F1} Mbps", sample.AverageMbps);
                        chart.AddPoint((float)sample.CurrentMbps);
                    }));
                }
                await Task.Delay(80);
            }

            if (speedEngine.Result != null) {
                lblUpload.Text = string.Format("{0:F1} Mbps", speedEngine.Result.AverageMbps);
            }

            isTesting = false;
            btnStart.Text = "Start Test";
            DarkTheme.StyleButton(btnStart, DarkTheme.AccentSuccess);
            lblPhase.Text = "Speed test completed.";
            lblPhase.ForeColor = DarkTheme.AccentSuccess;
            cbStreams.Enabled = true;
            btnClose.Enabled = true;
        }
    }

    // --- Packet Loss Form ---
    public class PacketLossForm : Form {
        private DarkTextBox txtHost;
        private DarkTextBox txtPps;
        private DarkTextBox txtSize;
        private DarkTextBox txtDuration;
        private Button btnToggle;
        private SmoothGraphControl graphControl;
        private Label lblStats;
        private HighPrecisionPingEngine pingEngine;
        private System.Windows.Forms.Timer uiRenderTimer;
        private readonly List<GraphPoint> pendingSamples = new List<GraphPoint>();
        private readonly object sampleQueueLock = new object();
        private bool isRunning = false;

        public PacketLossForm() {
            this.Text = "Packet Loss & Latency Precision Tester";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(780, 455));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            int y = 12;
            var lblHost = new Label { Text = "Target Host / IP:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(20, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f), UseMnemonic = false };
            this.Controls.Add(lblHost);

            txtHost = new DarkTextBox { Location = DarkTheme.Scale(new Point(125, y - 3)), Size = DarkTheme.Scale(new Size(140, 25)), Text = "1.1.1.1" };
            this.Controls.Add(txtHost);

            var lblPps = new Label { Text = "Pings/Sec:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(275, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f), UseMnemonic = false };
            this.Controls.Add(lblPps);

            txtPps = new DarkTextBox { Location = DarkTheme.Scale(new Point(345, y - 3)), Size = DarkTheme.Scale(new Size(45, 25)), Text = "5" };
            this.Controls.Add(txtPps);

            var lblSize = new Label { Text = "Bytes:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(400, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f), UseMnemonic = false };
            this.Controls.Add(lblSize);

            txtSize = new DarkTextBox { Location = DarkTheme.Scale(new Point(445, y - 3)), Size = DarkTheme.Scale(new Size(45, 25)), Text = "32" };
            this.Controls.Add(txtSize);

            var lblDur = new Label { Text = "Duration (s):", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(500, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f), UseMnemonic = false };
            this.Controls.Add(lblDur);

            txtDuration = new DarkTextBox { Location = DarkTheme.Scale(new Point(580, y - 3)), Size = DarkTheme.Scale(new Size(45, 25)), Text = "0" };
            this.Controls.Add(txtDuration);

            btnToggle = new Button {
                Text = "Start Test",
                Location = DarkTheme.Scale(new Point(645, y - 5)),
                Size = DarkTheme.Scale(new Size(115, 32)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnToggle, DarkTheme.AccentSuccess);
            btnToggle.Click += (s, e) => TogglePing();
            this.Controls.Add(btnToggle);

            // Preset Target Buttons Row
            y += 38;
            var btnP1 = new Button { Text = "Cloudflare (1.1.1.1)", Location = DarkTheme.Scale(new Point(20, y)), Size = DarkTheme.Scale(new Size(175, 26)), UseMnemonic = false };
            DarkTheme.StyleButton(btnP1, DarkTheme.SurfaceHighlight);
            btnP1.Click += (s, e) => txtHost.Text = "1.1.1.1";
            this.Controls.Add(btnP1);

            var btnP2 = new Button { Text = "Google (8.8.8.8)", Location = DarkTheme.Scale(new Point(205, y)), Size = DarkTheme.Scale(new Size(175, 26)), UseMnemonic = false };
            DarkTheme.StyleButton(btnP2, DarkTheme.SurfaceHighlight);
            btnP2.Click += (s, e) => txtHost.Text = "8.8.8.8";
            this.Controls.Add(btnP2);

            var btnP3 = new Button { Text = "Default Gateway", Location = DarkTheme.Scale(new Point(390, y)), Size = DarkTheme.Scale(new Size(175, 26)), UseMnemonic = false };
            DarkTheme.StyleButton(btnP3, DarkTheme.SurfaceHighlight);
            btnP3.Click += (s, e) => {
                try {
                    foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
                        if (nic.OperationalStatus == OperationalStatus.Up) {
                            var gws = nic.GetIPProperties().GatewayAddresses;
                            if (gws.Count > 0) {
                                txtHost.Text = gws[0].Address.ToString();
                                break;
                            }
                        }
                    }
                } catch { }
            };
            this.Controls.Add(btnP3);

            graphControl = new SmoothGraphControl {
                Location = DarkTheme.Scale(new Point(20, 85)),
                Size = DarkTheme.Scale(new Size(740, 275)),
                UnitLabel = "ms",
                LineColor = DarkTheme.AccentSuccess,
                UseDynamicLatencyColors = true,
                MaxPoints = 1800
            };
            this.Controls.Add(graphControl);

            lblStats = new Label {
                Text = "Sent: 0 | Recv: 0 | Loss: 0.0% | Min: -- ms | Avg: -- ms | Max: -- ms | Jitter: -- ms",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 375)),
                Size = DarkTheme.Scale(new Size(740, 25)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblStats);

            uiRenderTimer = new System.Windows.Forms.Timer { Interval = 33 };
            uiRenderTimer.Tick += (s, e) => FlushPendingSamplesAndRefreshStats();

            this.FormClosing += (s, e) => {
                uiRenderTimer?.Stop();
                pingEngine?.Stop();
            };
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private void FlushPendingSamplesAndRefreshStats() {
            List<GraphPoint> batch = null;
            lock (sampleQueueLock) {
                if (pendingSamples.Count > 0) {
                    batch = new List<GraphPoint>(pendingSamples);
                    pendingSamples.Clear();
                }
            }
            if (batch != null && batch.Count > 0) {
                graphControl.AddPointsBatch(batch);
            }
            if (pingEngine != null && isRunning) {
                var summary = pingEngine.GetSummary();
                lblStats.Text = string.Format("Sent: {0} | Recv: {1} | Loss: {2:F1}% | Min: {3:F1}ms | Avg: {4:F1}ms | Max: {5:F1}ms | Jitter: {6:F1}ms",
                    summary.TotalSent, summary.TotalReceived, summary.LossPercent, summary.MinRttMs, summary.AvgRttMs, summary.MaxRttMs, summary.CurrentJitterMs);
            }
        }

        private void TogglePing() {
            if (isRunning) {
                btnToggle.Text = "Stopping (Draining in-flight packets)...";
                btnToggle.Enabled = false;
                Task.Run(() => {
                    pingEngine?.Stop();
                    this.BeginInvoke((Action)(() => {
                        uiRenderTimer.Stop();
                        FlushPendingSamplesAndRefreshStats();
                        isRunning = false;
                        btnToggle.Text = "Start Test";
                        btnToggle.Enabled = true;
                        DarkTheme.StyleButton(btnToggle, DarkTheme.AccentSuccess);
                    }));
                });
            } else {
                graphControl.Clear();
                int pps = 5;
                int.TryParse(txtPps.Text, out pps);
                if (pps < 1) pps = 1;
                int size = 32;
                int.TryParse(txtSize.Text, out size);
                int duration = 0;
                int.TryParse(txtDuration.Text, out duration);

                // Minimum 3 full minutes of historical points visible across the timeline
                graphControl.MaxPoints = Math.Max(1800, pps * 180);

                lock (sampleQueueLock) {
                    pendingSamples.Clear();
                }

                pingEngine = new HighPrecisionPingEngine();
                pingEngine.OnPingSample += (sample) => {
                    var pt = sample.Success
                        ? new GraphPoint(sample.RttMs, SmoothGraphControl.GetLatencyColor(sample.RttMs), false)
                        : new GraphPoint(0, Color.FromArgb(237, 66, 69), true);
                    lock (sampleQueueLock) {
                        pendingSamples.Add(pt);
                    }
                };
                pingEngine.OnCompleted += (summary) => {
                    this.BeginInvoke((Action)(() => {
                        uiRenderTimer.Stop();
                        FlushPendingSamplesAndRefreshStats();
                        lblStats.Text = string.Format("Sent: {0} | Recv: {1} | Loss: {2:F1}% | Min: {3:F1}ms | Avg: {4:F1}ms | Max: {5:F1}ms | Jitter: {6:F1}ms",
                            summary.TotalSent, summary.TotalReceived, summary.LossPercent, summary.MinRttMs, summary.AvgRttMs, summary.MaxRttMs, summary.CurrentJitterMs);
                        isRunning = false;
                        btnToggle.Text = "Start Test";
                        btnToggle.Enabled = true;
                        DarkTheme.StyleButton(btnToggle, DarkTheme.AccentSuccess);
                    }));
                };

                uiRenderTimer.Start();
                pingEngine.Start(txtHost.Text.Trim(), pps, size, duration);
                isRunning = true;
                btnToggle.Text = "Stop Test";
                DarkTheme.StyleButton(btnToggle, DarkTheme.AccentDanger);
            }
        }
    }

    // --- Storage Health & Benchmark Dashboard Form ---
    public class StorageHealthForm : Form {
        private DarkComboBox cmbDrives;
        private Button btnRefresh;
        private DarkTabControl shTabs;
        private Label lblCardModel;
        private Label lblCardBus;
        private Label lblCardHealth;
        private Label lblCardWrites;
        private Label lblCardWear;
        private DarkListView shLV;
        private List<StorageDriveHealthInfo> queriedDrives = new List<StorageDriveHealthInfo>();
        private bool isLoadingDrives;
        private bool suppressSelectionSync;
        private DarkComboBox cmbBenchTarget;
        private DarkComboBox cmbBenchSize;
        private Button btnSeqBench;
        private Button btnRandBench;
        private Label lblBenchStatus;
        private Label valSeqRead;
        private Label valSeqWrite;
        private Label valRandRead;
        private Label valRandWrite;
        private SmoothGraphControl benchGraph;
        private SmoothProgressBar benchProgress;
        private DiskBenchmarkEngine benchEngine = new DiskBenchmarkEngine();

        public StorageHealthForm() {
            this.Text = "Storage SMART Health & Benchmark Dashboard";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(840, 560));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblSelDrive = new Label {
                Text = "Target Storage Drive:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 15)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblSelDrive);

            cmbDrives = new DarkComboBox {
                Location = DarkTheme.Scale(new Point(160, 11)),
                Size = DarkTheme.Scale(new Size(530, 28)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            cmbDrives.SelectedIndexChanged += (s, e) => {
                if (suppressSelectionSync) return;
                int idx = cmbDrives.SelectedIndex;
                UpdateSelectedDriveCard(idx);
                if (idx >= 0 && idx < shLV.Items.Count) {
                    suppressSelectionSync = true;
                    try {
                        shLV.SelectedIndices.Clear();
                        shLV.Items[idx].Selected = true;
                    } finally {
                        suppressSelectionSync = false;
                    }
                }
            };
            this.Controls.Add(cmbDrives);

            btnRefresh = new Button {
                Text = "Refresh",
                Location = DarkTheme.Scale(new Point(705, 9)),
                Size = DarkTheme.Scale(new Size(115, 30))
            };
            DarkTheme.StyleButton(btnRefresh, DarkTheme.SurfaceHighlight);
            btnRefresh.Click += (s, e) => LoadDrives();
            this.Controls.Add(btnRefresh);

            shTabs = new DarkTabControl {
                Location = DarkTheme.Scale(new Point(20, 48)),
                Size = DarkTheme.Scale(new Size(800, 480)),
                Font = DarkTheme.GetScaledFont(11f)
            };
            this.Controls.Add(shTabs);

            // Tab 1: Health & SMART Telemetry
            var tabHealth = new TabPage("Health & SMART Telemetry") { BackColor = DarkTheme.Background };
            shTabs.TabPages.Add(tabHealth);

            var cardPanel = new Panel {
                Location = DarkTheme.Scale(new Point(12, 12)),
                Size = DarkTheme.Scale(new Size(776, 75)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            tabHealth.Controls.Add(cardPanel);

            lblCardModel = new Label { Text = "Drive: Scanning storage devices...", Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold), ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(15, 10)), Size = DarkTheme.Scale(new Size(460, 22)), UseMnemonic = false };
            cardPanel.Controls.Add(lblCardModel);

            lblCardBus = new Label { Text = "Interface: --", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(15, 38)), Size = DarkTheme.Scale(new Size(220, 20)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            cardPanel.Controls.Add(lblCardBus);

            lblCardHealth = new Label { Text = "Health: --", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(245, 38)), Size = DarkTheme.Scale(new Size(220, 20)), Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold), UseMnemonic = false };
            cardPanel.Controls.Add(lblCardHealth);

            lblCardWrites = new Label { Text = "Total Writes: --", ForeColor = DarkTheme.TextMuted, Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold), Location = DarkTheme.Scale(new Point(490, 10)), Size = DarkTheme.Scale(new Size(260, 22)), UseMnemonic = false };
            cardPanel.Controls.Add(lblCardWrites);

            lblCardWear = new Label { Text = "Wearout: --", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(490, 38)), Size = DarkTheme.Scale(new Size(260, 20)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            cardPanel.Controls.Add(lblCardWear);

            shLV = new DarkListView {
                Location = DarkTheme.Scale(new Point(12, 95)),
                Size = DarkTheme.Scale(new Size(776, 335)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            shLV.Columns.Add("Disk #", DarkTheme.Scale(50));
            shLV.Columns.Add("Model", DarkTheme.Scale(175));
            shLV.Columns.Add("Bus / Type", DarkTheme.Scale(80));
            shLV.Columns.Add("Media", DarkTheme.Scale(60));
            shLV.Columns.Add("Size", DarkTheme.Scale(70));
            shLV.Columns.Add("Wearout", DarkTheme.Scale(85));
            shLV.Columns.Add("Total Writes", DarkTheme.Scale(90));
            shLV.Columns.Add("Temp", DarkTheme.Scale(65));
            shLV.Columns.Add("Health", DarkTheme.Scale(85));
            shLV.SelectedIndexChanged += (s, e) => {
                if (suppressSelectionSync || shLV.SelectedIndices.Count == 0) return;
                int idx = shLV.SelectedIndices[0];
                UpdateSelectedDriveCard(idx);
                if (idx >= 0 && idx < cmbDrives.Items.Count) {
                    suppressSelectionSync = true;
                    try {
                        cmbDrives.SelectedIndex = idx;
                    } finally {
                        suppressSelectionSync = false;
                    }
                }
            };
            tabHealth.Controls.Add(shLV);

            // Tab 2: Drive Speed Benchmark
            var tabBench = new TabPage("Drive Speed Benchmark") { BackColor = DarkTheme.Background };
            shTabs.TabPages.Add(tabBench);

            var lblBenchTarget = new Label { Text = "Target Partition:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(12, 15)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold) };
            tabBench.Controls.Add(lblBenchTarget);

            cmbBenchTarget = new DarkComboBox { Location = DarkTheme.Scale(new Point(125, 11)), Size = DarkTheme.Scale(new Size(150, 28)), Font = DarkTheme.GetScaledFont(10.5f) };
            try {
                foreach (var d in DriveInfo.GetDrives()) {
                    try {
                        if (d.IsReady && d.DriveType == DriveType.Fixed) cmbBenchTarget.Items.Add(d.Name);
                    } catch { }
                }
            } catch { }
            if (cmbBenchTarget.Items.Count > 0) cmbBenchTarget.SelectedIndex = 0;
            tabBench.Controls.Add(cmbBenchTarget);

            var lblBenchSize = new Label { Text = "Test Size:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(290, 15)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold) };
            tabBench.Controls.Add(lblBenchSize);

            cmbBenchSize = new DarkComboBox { Location = DarkTheme.Scale(new Point(360, 11)), Size = DarkTheme.Scale(new Size(160, 28)), Font = DarkTheme.GetScaledFont(10.5f) };
            cmbBenchSize.Items.AddRange(new object[] { "100 MB (Quick)", "250 MB (Standard)", "500 MB (Thorough)", "1 GB (Extended)", "5 GB (Deep)", "10 GB (Longest)" });
            cmbBenchSize.SelectedIndex = 1;
            tabBench.Controls.Add(cmbBenchSize);

            btnSeqBench = new Button { Text = "Start Benchmark", Location = DarkTheme.Scale(new Point(535, 9)), Size = DarkTheme.Scale(new Size(135, 30)) };
            DarkTheme.StyleButton(btnSeqBench, DarkTheme.AccentSuccess);
            btnSeqBench.Click += async (s, e) => await StartCompleteBenchmark();
            tabBench.Controls.Add(btnSeqBench);

            btnRandBench = new Button { Text = "Cancel", Location = DarkTheme.Scale(new Point(680, 9)), Size = DarkTheme.Scale(new Size(108, 30)), Enabled = false };
            DarkTheme.StyleButton(btnRandBench, DarkTheme.SurfaceHighlight);
            btnRandBench.Click += (s, e) => { benchEngine.Cancel(); btnRandBench.Enabled = false; };
            tabBench.Controls.Add(btnRandBench);

            // 4 Benchmark Scorecards
            var scorePanel = new Panel {
                Location = DarkTheme.Scale(new Point(12, 48)),
                Size = DarkTheme.Scale(new Size(776, 70)),
                BackColor = Color.Transparent
            };
            tabBench.Controls.Add(scorePanel);

            valSeqRead = CreateBenchCard(scorePanel, "SEQ READ (128K)", "-- MB/s", 0, 188);
            valSeqWrite = CreateBenchCard(scorePanel, "SEQ WRITE (128K)", "-- MB/s", 196, 188);
            valRandRead = CreateBenchCard(scorePanel, "RANDOM 4K READ", "-- IOPS", 392, 188);
            valRandWrite = CreateBenchCard(scorePanel, "RANDOM 4K WRITE", "-- IOPS", 588, 188);

            lblBenchStatus = new Label { Text = "Ready to benchmark selected drive.", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(12, 124)), Size = DarkTheme.Scale(new Size(776, 18)), Font = DarkTheme.GetScaledFont(10.5f) };
            tabBench.Controls.Add(lblBenchStatus);

            benchProgress = new SmoothProgressBar { Location = DarkTheme.Scale(new Point(12, 144)), Size = DarkTheme.Scale(new Size(776, 8)), BorderRadius = DarkTheme.Scale(4), ProgressColor = DarkTheme.AccentPurple, ProgressColorEnd = DarkTheme.AccentPrimary, ShowShimmer = true };
            tabBench.Controls.Add(benchProgress);

            benchGraph = new SmoothGraphControl {
                Location = DarkTheme.Scale(new Point(12, 158)),
                Size = DarkTheme.Scale(new Size(776, 248)),
                UnitLabel = "MB/s",
                LineColor = DarkTheme.AccentPrimary,
                MaxPoints = 200
            };
            tabBench.Controls.Add(benchGraph);

            this.Shown += (s, e) => LoadDrives();
            this.FormClosing += (s, e) => benchEngine.Cancel();
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private Label CreateBenchCard(Panel parent, string title, string initialVal, int left, int width) {
            var p = new Panel {
                Location = DarkTheme.Scale(new Point(left, 0)),
                Size = DarkTheme.Scale(new Size(width, 70)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            parent.Controls.Add(p);

            var lTitle = new Label {
                Text = title,
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(0, 6)),
                Size = DarkTheme.Scale(new Size(width, 16)),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = DarkTheme.GetScaledFont(9.5f)
            };
            p.Controls.Add(lTitle);

            var lVal = new Label {
                Text = initialVal,
                ForeColor = DarkTheme.TextMain,
                Font = DarkTheme.GetScaledFont(14f, FontStyle.Bold),
                Location = DarkTheme.Scale(new Point(0, 26)),
                Size = DarkTheme.Scale(new Size(width, 32)),
                TextAlign = ContentAlignment.MiddleCenter
            };
            p.Controls.Add(lVal);
            return lVal;
        }

        private void UpdateSelectedDriveCard(int index) {
            if (index < 0 || index >= queriedDrives.Count) {
                lblCardModel.Text = "Drive: No physical drives reported by WMI";
                lblCardBus.Text = "Interface: Unavailable";
                lblCardHealth.Text = "Health: Unavailable";
                lblCardHealth.ForeColor = DarkTheme.TextMuted;
                lblCardWrites.Text = "Total Writes: Unavailable";
                lblCardWrites.ForeColor = DarkTheme.TextMuted;
                lblCardWear.Text = "Wearout: Unavailable";
                lblCardWear.ForeColor = DarkTheme.TextMuted;
                return;
            }

            var info = queriedDrives[index];
            lblCardModel.Text = "Drive: " + info.DisplayName;
            string busSummary = info.BusType;
            if (!string.IsNullOrWhiteSpace(info.MediaType) && !string.Equals(info.MediaType, "Unknown", StringComparison.OrdinalIgnoreCase)) {
                busSummary += " • " + info.MediaType;
            }
            if (info.TemperatureCelsius.HasValue) {
                busSummary += " • " + info.TemperatureText;
            }
            lblCardBus.Text = "Interface: " + busSummary;

            lblCardHealth.Text = "Health: " + info.HealthStatus;
            switch (info.HealthSeverity) {
                case 1:
                    lblCardHealth.ForeColor = DarkTheme.AccentSuccess;
                    break;
                case 2:
                    lblCardHealth.ForeColor = DarkTheme.AccentWarning;
                    break;
                case 3:
                    lblCardHealth.ForeColor = DarkTheme.AccentDanger;
                    break;
                default:
                    lblCardHealth.ForeColor = DarkTheme.TextMuted;
                    break;
            }

            string writesText = info.TotalWritesText;
            lblCardWrites.Text = "Total Writes: " + writesText;
            lblCardWrites.ForeColor = info.TotalBytesWritten.HasValue ? DarkTheme.AccentPrimary : DarkTheme.TextMuted;

            lblCardWear.Text = "Wearout: " + info.CardWearoutText;
            lblCardWear.ForeColor = info.HealthRemainingPercent.HasValue ? DarkTheme.TextMain : DarkTheme.TextMuted;
        }

        private async void LoadDrives() {
            if (isLoadingDrives) return;
            isLoadingDrives = true;
            if (btnRefresh != null) btnRefresh.Enabled = false;
            lblCardModel.Text = "Drive: Scanning storage devices...";
            lblCardBus.Text = "Interface: --";
            lblCardHealth.Text = "Health: --";
            lblCardHealth.ForeColor = DarkTheme.TextMuted;
            lblCardWrites.Text = "Total Writes: --";
            lblCardWrites.ForeColor = DarkTheme.TextMuted;
            lblCardWear.Text = "Wearout: --";
            lblCardWear.ForeColor = DarkTheme.TextMuted;

            try {
                var drives = await Task.Run(() => StorageHealthEngine.QueryPhysicalDrives());
                if (this.IsDisposed) return;

                suppressSelectionSync = true;
                try {
                    queriedDrives = drives ?? new List<StorageDriveHealthInfo>();
                    cmbDrives.Items.Clear();
                    shLV.Items.Clear();

                    foreach (var info in queriedDrives) {
                        cmbDrives.Items.Add(info.DisplayName);

                        var lvi = new ListViewItem(info.DiskIndex.ToString());
                        lvi.SubItems.Add(info.Model);
                        lvi.SubItems.Add(info.BusType);
                        lvi.SubItems.Add(info.MediaType);
                        lvi.SubItems.Add(info.CapacityText);
                        lvi.SubItems.Add(info.WearoutText);
                        lvi.SubItems.Add(info.TotalWritesText);
                        lvi.SubItems.Add(info.TemperatureText);
                        lvi.SubItems.Add(info.HealthStatus);
                        shLV.Items.Add(lvi);
                    }

                    if (queriedDrives.Count > 0) {
                        cmbDrives.SelectedIndex = 0;
                        shLV.Items[0].Selected = true;
                        UpdateSelectedDriveCard(0);
                    } else {
                        UpdateSelectedDriveCard(-1);
                    }
                } finally {
                    suppressSelectionSync = false;
                }
            } catch {
                if (!this.IsDisposed) {
                    queriedDrives.Clear();
                    cmbDrives.Items.Clear();
                    shLV.Items.Clear();
                    UpdateSelectedDriveCard(-1);
                }
            } finally {
                isLoadingDrives = false;
                if (!this.IsDisposed && btnRefresh != null) {
                    btnRefresh.Enabled = true;
                }
            }
        }

        private async Task StartCompleteBenchmark() {
            string targetDir = cmbBenchTarget.SelectedItem?.ToString() ?? "C:\\";
            long sizeMb = 250;
            switch (cmbBenchSize.SelectedIndex) {
                case 0: sizeMb = 100; break;
                case 1: sizeMb = 250; break;
                case 2: sizeMb = 500; break;
                case 3: sizeMb = 1024; break;
                case 4: sizeMb = 5120; break;
                case 5: sizeMb = 10240; break;
                default: sizeMb = 250; break;
            }

            btnSeqBench.Enabled = false;
            btnRandBench.Enabled = true;
            cmbBenchTarget.Enabled = false;
            cmbBenchSize.Enabled = false;
            benchProgress.Value = 0;
            benchGraph.Clear();
            valSeqRead.Text = "-- MB/s";
            valSeqWrite.Text = "-- MB/s";
            valRandRead.Text = "-- IOPS";
            valRandWrite.Text = "-- IOPS";
            lblBenchStatus.Text = "Initializing benchmark tests...";

            await Task.Run(() => {
                benchEngine.StartBenchmark(targetDir, sizeMb);

                while (!benchEngine.IsFinished) {
                    var p = benchEngine.CurrentProgress;
                    if (p != null) {
                        this.BeginInvoke((Action)(() => {
                            benchProgress.Value = Math.Max(0, Math.Min(100, (int)p.ProgressPercent));
                            lblBenchStatus.Text = string.Format("{0}... {1:F1} MB/s", p.CurrentTest, p.CurrentSpeedMBs);
                            if (p.CurrentSpeedMBs > 0) benchGraph.AddPoint(p.CurrentSpeedMBs);
                        }));
                    }
                    Thread.Sleep(50);
                }
            });

            var res = benchEngine.Result;
            if (res != null && res.Success) {
                valSeqRead.Text = string.Format("{0:F1} MB/s", res.SeqReadMBs);
                valSeqWrite.Text = string.Format("{0:F1} MB/s", res.SeqWriteMBs);
                valRandRead.Text = string.Format("{0:F0} IOPS", res.Rand4KReadIops);
                valRandWrite.Text = string.Format("{0:F0} IOPS", res.Rand4KWriteIops);
                lblBenchStatus.Text = "Benchmark completed successfully!";
                lblBenchStatus.ForeColor = DarkTheme.AccentSuccess;
                benchProgress.Value = 100;
            } else {
                lblBenchStatus.Text = (res != null && !string.IsNullOrEmpty(res.ErrorMessage)) ? "Benchmark failed: " + res.ErrorMessage : "Benchmark cancelled.";
                lblBenchStatus.ForeColor = DarkTheme.AccentDanger;
            }

            btnSeqBench.Enabled = true;
            btnRandBench.Enabled = false;
            cmbBenchTarget.Enabled = true;
            cmbBenchSize.Enabled = true;
        }
    }

    // --- BitLocker Encryption Options Modal Dialog ---
    public class BitLockerEncryptOptionsForm : Form {
        public bool UsedSpaceOnly { get; private set; }
        public bool SkipHardwareTest { get; private set; }
        public bool AddRecoveryPassword { get; private set; }

        public BitLockerEncryptOptionsForm(string driveLetter) {
            this.Text = "Configure BitLocker Encryption - " + driveLetter;
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(540, 320));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(11f);

            var lblHeader = new Label {
                Text = "Choose Encryption Settings for " + driveLetter,
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 16)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(12f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblHeader);

            // Encryption Mode Panel
            var pnlMode = new Panel {
                Location = DarkTheme.Scale(new Point(20, 48)),
                Size = DarkTheme.Scale(new Size(500, 95)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(pnlMode);

            var lblMode = new Label {
                Text = "How much of your drive to encrypt:",
                ForeColor = DarkTheme.AccentPrimary,
                Location = DarkTheme.Scale(new Point(12, 10)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            pnlMode.Controls.Add(lblMode);

            var rbUsed = new RadioButton {
                Text = "Encrypt used disk space only (Faster, recommended for newer drives)",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(14, 34)),
                Size = DarkTheme.Scale(new Size(470, 24)),
                Checked = true,
                Font = DarkTheme.GetScaledFont(9.5f),
                UseMnemonic = false
            };
            pnlMode.Controls.Add(rbUsed);

            var rbFull = new RadioButton {
                Text = "Encrypt entire drive (Slower, encrypts all existing free space)",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(14, 60)),
                Size = DarkTheme.Scale(new Size(470, 24)),
                Font = DarkTheme.GetScaledFont(9.5f),
                UseMnemonic = false
            };
            pnlMode.Controls.Add(rbFull);

            // Options Panel
            var pnlOptions = new Panel {
                Location = DarkTheme.Scale(new Point(20, 150)),
                Size = DarkTheme.Scale(new Size(500, 95)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(pnlOptions);

            var chkSkipTest = new CheckBox {
                Text = "Bypass BitLocker hardware test (Starts encryption immediately without reboot)",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(14, 14)),
                Size = DarkTheme.Scale(new Size(470, 28)),
                Checked = true,
                Font = DarkTheme.GetScaledFont(9.5f),
                UseMnemonic = false
            };
            pnlOptions.Controls.Add(chkSkipTest);

            var chkPassword = new CheckBox {
                Text = "Automatically generate & attach a 48-digit numerical recovery password",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(14, 48)),
                Size = DarkTheme.Scale(new Size(470, 28)),
                Checked = true,
                Font = DarkTheme.GetScaledFont(9.5f),
                UseMnemonic = false
            };
            pnlOptions.Controls.Add(chkPassword);

            // Buttons
            var btnStart = new Button {
                Text = "Start Encryption",
                Location = DarkTheme.Scale(new Point(210, 260)),
                Size = DarkTheme.Scale(new Size(165, 38)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnStart, DarkTheme.AccentSuccess);
            btnStart.Click += (s, e) => {
                UsedSpaceOnly = rbUsed.Checked;
                SkipHardwareTest = chkSkipTest.Checked;
                AddRecoveryPassword = chkPassword.Checked;
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnStart);

            var btnCancel = new Button {
                Text = "Cancel",
                Location = DarkTheme.Scale(new Point(390, 260)),
                Size = DarkTheme.Scale(new Size(130, 38)),
                DialogResult = DialogResult.Cancel,
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnCancel, DarkTheme.SurfaceHighlight);
            btnCancel.Click += (s, e) => {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };
            this.Controls.Add(btnCancel);

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- BitLocker Manager Form (Full Fidelity Advanced Edition) ---
    public class BitLockerManagerForm : Form {
        private DarkComboBox cmbDrives;
        private Label lblVolStatus;
        private Label lblVolType;
        private Label lblLockStatus;
        private Label lblVolPct;
        private Label lblVolPctSub;
        private DarkTextBox txtRecoveryKey;
        private Button btnCopyKey;
        private Button btnAddProtector;
        private Button btnDeleteProtector;
        private DarkListView lvProtectors;
        private DarkComboBox cmbUnlockMethod;
        private DarkTextBox txtUnlockSecret;
        private Button btnUnlock;
        private Label lblProgStatus;
        private SmoothProgressBar pBar;
        private Button btnEnable;
        private Button btnDisable;
        private Button btnPause;
        private System.Windows.Forms.Timer pollTimer;

        public BitLockerManagerForm() {
            this.Text = "BitLocker Drive Encryption & Recovery Manager";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(760, 520));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            // Target Drive / Volume
            var lblSelectDrive = new Label {
                Text = "Target Drive / Volume:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 15)),
                AutoSize = true,
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblSelectDrive);

            cmbDrives = new DarkComboBox {
                Location = DarkTheme.Scale(new Point(170, 11)),
                Size = DarkTheme.Scale(new Size(460, 28)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            cmbDrives.SelectedIndexChanged += (s, e) => RefreshBitLockerStatus();
            this.Controls.Add(cmbDrives);

            var btnRefresh = new Button {
                Text = "Refresh",
                Location = DarkTheme.Scale(new Point(640, 9)),
                Size = DarkTheme.Scale(new Size(100, 30)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnRefresh, DarkTheme.SurfaceHighlight);
            btnRefresh.Click += (s, e) => LoadVolumes();
            this.Controls.Add(btnRefresh);

            // Summary Panel
            var summaryPanel = new Panel {
                Location = DarkTheme.Scale(new Point(20, 48)),
                Size = DarkTheme.Scale(new Size(720, 75)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(summaryPanel);

            lblVolStatus = new Label { Text = "Status: Detecting...", ForeColor = DarkTheme.AccentPrimary, Location = DarkTheme.Scale(new Point(15, 10)), Size = DarkTheme.Scale(new Size(450, 20)), Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold), UseMnemonic = false };
            summaryPanel.Controls.Add(lblVolStatus);

            lblVolType = new Label { Text = "Volume Type: Fixed Disk | Encryption: Detecting...", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(15, 32)), Size = DarkTheme.Scale(new Size(450, 18)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            summaryPanel.Controls.Add(lblVolType);

            lblLockStatus = new Label { Text = "Lock Status: Unlocked | Protection: Off", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(15, 52)), Size = DarkTheme.Scale(new Size(450, 18)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            summaryPanel.Controls.Add(lblLockStatus);

            lblVolPct = new Label { Text = "0%", ForeColor = DarkTheme.TextMuted, Font = DarkTheme.GetScaledFont(18f, FontStyle.Bold), Location = DarkTheme.Scale(new Point(480, 10)), Size = DarkTheme.Scale(new Size(225, 30)), TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
            summaryPanel.Controls.Add(lblVolPct);

            lblVolPctSub = new Label { Text = "Encrypted", ForeColor = DarkTheme.TextMuted, Location = DarkTheme.Scale(new Point(480, 42)), Size = DarkTheme.Scale(new Size(225, 20)), TextAlign = ContentAlignment.MiddleRight, Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            summaryPanel.Controls.Add(lblVolPctSub);

            // Section 1: Protectors & Recovery Password Inspector
            var lblProtTitle = new Label {
                Text = "Key Protectors & Recovery Password:",
                ForeColor = DarkTheme.TextMain,
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold),
                Location = DarkTheme.Scale(new Point(20, 134)),
                AutoSize = true,
                UseMnemonic = false
            };
            this.Controls.Add(lblProtTitle);

            txtRecoveryKey = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(20, 156)),
                Size = DarkTheme.Scale(new Size(390, 26)),
                ReadOnly = true,
                ForeColor = DarkTheme.AccentSuccess,
                Font = new Font("Consolas", (float)Math.Max(9.0, Math.Round(11.5 * DarkTheme.ScaleFactor)), FontStyle.Bold, GraphicsUnit.Pixel),
                Text = "Click 'Refresh' or query volume to extract recovery password..."
            };
            this.Controls.Add(txtRecoveryKey);

            btnCopyKey = new Button {
                Text = "Copy Key",
                Location = DarkTheme.Scale(new Point(420, 154)),
                Size = DarkTheme.Scale(new Size(75, 30)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnCopyKey, DarkTheme.AccentPrimary);
            btnCopyKey.Click += (s, e) => {
                if (!string.IsNullOrEmpty(txtRecoveryKey.Text) && !txtRecoveryKey.Text.StartsWith("No 48-digit")) {
                    Clipboard.SetText(txtRecoveryKey.Text);
                    DarkTheme.ShowStyledMessageBox("Copied", "Recovery Key copied to clipboard!", true);
                }
            };
            this.Controls.Add(btnCopyKey);

            btnAddProtector = new Button {
                Text = "+ Add Password",
                Location = DarkTheme.Scale(new Point(500, 154)),
                Size = DarkTheme.Scale(new Size(115, 30)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnAddProtector, DarkTheme.AccentSuccess);
            btnAddProtector.Click += (s, e) => AddRecoveryPassword();
            this.Controls.Add(btnAddProtector);

            btnDeleteProtector = new Button {
                Text = "Delete Key",
                Location = DarkTheme.Scale(new Point(620, 154)),
                Size = DarkTheme.Scale(new Size(120, 30)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnDeleteProtector, DarkTheme.AccentDanger);
            btnDeleteProtector.Click += (s, e) => DeleteSelectedProtector();
            this.Controls.Add(btnDeleteProtector);

            lvProtectors = new DarkListView {
                Location = DarkTheme.Scale(new Point(20, 190)),
                Size = DarkTheme.Scale(new Size(720, 85)),
                Font = DarkTheme.GetScaledFont(10.5f)
            };
            lvProtectors.Columns.Add("Protector Type", DarkTheme.Scale(180));
            lvProtectors.Columns.Add("Key / Details", DarkTheme.Scale(410));
            lvProtectors.Columns.Add("ID", DarkTheme.Scale(110));
            this.Controls.Add(lvProtectors);

            // Section 2: Unlock Mechanism
            var unlockPanel = new Panel {
                Location = DarkTheme.Scale(new Point(20, 285)),
                Size = DarkTheme.Scale(new Size(720, 65)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(unlockPanel);

            var lblUnlockMethod = new Label { Text = "Unlock Method:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(10, 8)), Size = DarkTheme.Scale(new Size(120, 18)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            unlockPanel.Controls.Add(lblUnlockMethod);

            cmbUnlockMethod = new DarkComboBox { Location = DarkTheme.Scale(new Point(10, 28)), Size = DarkTheme.Scale(new Size(210, 26)), Font = DarkTheme.GetScaledFont(10f) };
            cmbUnlockMethod.Items.AddRange(new object[] { "Recovery Password (48-digit)", "Password / Passphrase" });
            cmbUnlockMethod.SelectedIndex = 0;
            unlockPanel.Controls.Add(cmbUnlockMethod);

            var lblUnlockInput = new Label { Text = "Password / Recovery Key:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(235, 8)), Size = DarkTheme.Scale(new Size(200, 18)), Font = DarkTheme.GetScaledFont(10f), UseMnemonic = false };
            unlockPanel.Controls.Add(lblUnlockInput);

            txtUnlockSecret = new DarkTextBox { Location = DarkTheme.Scale(new Point(235, 28)), Size = DarkTheme.Scale(new Size(350, 26)) };
            unlockPanel.Controls.Add(txtUnlockSecret);

            btnUnlock = new Button { Text = "Unlock Drive", Location = DarkTheme.Scale(new Point(595, 24)), Size = DarkTheme.Scale(new Size(110, 32)), UseMnemonic = false };
            DarkTheme.StyleButton(btnUnlock, DarkTheme.AccentSuccess);
            btnUnlock.Click += (s, e) => UnlockCurrentDrive();
            unlockPanel.Controls.Add(btnUnlock);

            // Section 3: Live Progress Tracker
            var progPanel = new Panel {
                Location = DarkTheme.Scale(new Point(20, 360)),
                Size = DarkTheme.Scale(new Size(720, 85)),
                BackColor = DarkTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(progPanel);

            lblProgStatus = new Label { Text = "Operation Status: Idle", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(15, 8)), Size = DarkTheme.Scale(new Size(685, 20)), Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold), UseMnemonic = false };
            progPanel.Controls.Add(lblProgStatus);

            pBar = new SmoothProgressBar { Location = DarkTheme.Scale(new Point(15, 32)), Size = DarkTheme.Scale(new Size(685, 18)), BorderRadius = DarkTheme.Scale(5), ProgressColor = DarkTheme.AccentPurple, ProgressColorEnd = DarkTheme.AccentPrimary, ShowShimmer = false, Value = 0 };
            progPanel.Controls.Add(pBar);

            // Section 4: Action Buttons (Enable, Disable, Pause/Resume, Close)
            int yActions = 458;
            btnEnable = new Button {
                Text = "Enable BitLocker",
                Location = DarkTheme.Scale(new Point(20, yActions)),
                Size = DarkTheme.Scale(new Size(170, 36)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnEnable, DarkTheme.AccentSuccess);
            btnEnable.Click += (s, e) => ManageBitLockerAction("-on");
            this.Controls.Add(btnEnable);

            btnDisable = new Button {
                Text = "Disable BitLocker",
                Location = DarkTheme.Scale(new Point(198, yActions)),
                Size = DarkTheme.Scale(new Size(170, 36)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnDisable, DarkTheme.AccentDanger);
            btnDisable.Click += (s, e) => ManageBitLockerAction("-off");
            this.Controls.Add(btnDisable);

            btnPause = new Button {
                Text = "Pause / Resume",
                Location = DarkTheme.Scale(new Point(376, yActions)),
                Size = DarkTheme.Scale(new Size(170, 36)),
                UseMnemonic = false,
                Enabled = false
            };
            DarkTheme.StyleButton(btnPause, DarkTheme.SurfaceHighlight);
            btnPause.Click += (s, e) => ToggleBitLockerPause();
            this.Controls.Add(btnPause);

            var btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(554, yActions)),
                Size = DarkTheme.Scale(new Size(186, 36)),
                DialogResult = DialogResult.OK,
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            pollTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            pollTimer.Tick += (s, e) => RefreshBitLockerStatus();

            this.Shown += (s, e) => {
                LoadVolumes();
                pollTimer.Start();
            };
            this.FormClosing += (s, e) => pollTimer?.Stop();
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private void LoadVolumes() {
            cmbDrives.Items.Clear();
            var driveLetters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try {
                foreach (var d in DriveInfo.GetDrives()) {
                    try {
                        if (d.DriveType != DriveType.Fixed) continue;

                        string letter = d.Name.Substring(0, 2);
                        driveLetters.Add(letter);
                        string label = "Local Disk";
                        string sizeInfo = "";
                        try {
                            if (d.IsReady) {
                                if (!string.IsNullOrEmpty(d.VolumeLabel)) label = d.VolumeLabel;
                                sizeInfo = string.Format(" [{0:F1} GB free of {1:F1} GB]", d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0);
                            }
                        } catch { }
                        cmbDrives.Items.Add(string.Format("{0} ({1}){2}", letter, label, sizeInfo));
                    } catch { }
                }
            } catch { }

            try {
                var psi = new ProcessStartInfo {
                    FileName = "manage-bde.exe",
                    Arguments = "-status",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psi)) {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    var matches = Regex.Matches(output, @"Volume ([A-Za-z]:)");
                    foreach (Match m in matches) {
                        string v = m.Groups[1].Value.ToUpper();
                        if (!driveLetters.Contains(v)) {
                            driveLetters.Add(v);
                            cmbDrives.Items.Add(string.Format("{0} (BitLocker Volume)", v));
                        }
                    }
                }
            } catch { }

            if (cmbDrives.Items.Count > 0) {
                cmbDrives.SelectedIndex = 0;
            } else {
                cmbDrives.Items.Add("C: (System Drive)");
                cmbDrives.SelectedIndex = 0;
            }
        }

        private void RefreshBitLockerStatus() {
            if (cmbDrives.SelectedItem == null) return;
            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);

            try {
                // 1. Query general drive BitLocker conversion status & encryption metrics
                string statusOutput = "";
                try {
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = "-status " + drive,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true
                    };
                    using (var proc = Process.Start(psi)) {
                        statusOutput = proc.StandardOutput.ReadToEnd();
                        proc.WaitForExit();
                    }
                } catch { }

                // 2. Query protectors specifically (manage-bde -protectors -get) to extract actual 48-digit passwords and GUIDs
                string protectorsOutput = "";
                try {
                    var psiProt = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = "-protectors -get " + drive,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true
                    };
                    using (var procProt = Process.Start(psiProt)) {
                        protectorsOutput = procProt.StandardOutput.ReadToEnd();
                        procProt.WaitForExit();
                    }
                } catch { }

                string combinedOutput = statusOutput + "\n" + protectorsOutput;

                // Parse protectors per block so TPM / External Key IDs never misalign with 48-digit recovery passwords
                var protectorBlockSplit = new Regex(
                    @"(?=(?:^|\r?\n)[ \t]*(?:Numerical Password|TPM(?:\s+And\s+[^:\r\n]+)?|External Key|Startup Key|Password|Data Recovery Agent|Certificate Based Data Recovery Agent)\s*:)",
                    RegexOptions.IgnoreCase);
                string[] blocks = protectorBlockSplit.Split(protectorsOutput ?? "");
                var parsedNumericalKeys = new List<Tuple<string, string>>();
                string parsedTpmId = null;
                bool foundTpmProtector = false;
                int keyIndex = 0;

                foreach (string rawBlock in blocks) {
                    string block = rawBlock.Trim();
                    if (string.IsNullOrEmpty(block)) continue;
                    var blockIdMatch = Regex.Match(block, @"ID:\s*(\{[A-Fa-f0-9\-]+\})");
                    var blockKeyMatch = Regex.Match(block, @"\b(\d{6}-\d{6}-\d{6}-\d{6}-\d{6}-\d{6}-\d{6}-\d{6})\b");
                    if (Regex.IsMatch(block, @"^Numerical Password\s*:", RegexOptions.IgnoreCase) || blockKeyMatch.Success) {
                        if (blockKeyMatch.Success) {
                            keyIndex++;
                            string kVal = blockKeyMatch.Groups[1].Value;
                            string kId = blockIdMatch.Success ? blockIdMatch.Groups[1].Value : string.Format("Key-{0}", keyIndex);
                            parsedNumericalKeys.Add(Tuple.Create(kVal, kId));
                        }
                    } else if (Regex.IsMatch(block, @"^TPM(?:\s+And\s+[^:\r\n]+)?\s*:", RegexOptions.IgnoreCase)) {
                        foundTpmProtector = true;
                        if (parsedTpmId == null) {
                            parsedTpmId = blockIdMatch.Success ? blockIdMatch.Groups[1].Value : "TPM-AutoUnlock";
                        }
                    }
                }

                // Capture currently selected protector ID to preserve selection across timer refreshes
                string selectedId = (lvProtectors.SelectedItems.Count > 0 && lvProtectors.SelectedItems[0].SubItems.Count > 2)
                    ? lvProtectors.SelectedItems[0].SubItems[2].Text
                    : null;

                lvProtectors.BeginUpdate();
                lvProtectors.Items.Clear();
                foreach (var entry in parsedNumericalKeys) {
                    string keyVal = entry.Item1;
                    string keyId = entry.Item2;
                    var lvi = new ListViewItem("Numerical Password");
                    lvi.SubItems.Add(keyVal);
                    lvi.SubItems.Add(keyId);
                    if (selectedId != null && keyId.Equals(selectedId, StringComparison.OrdinalIgnoreCase)) {
                        lvi.Selected = true;
                        lvi.Focused = true;
                    }
                    lvProtectors.Items.Add(lvi);
                }

                if (lvProtectors.Items.Count > 0) {
                    txtRecoveryKey.Text = lvProtectors.Items[0].SubItems[1].Text;
                } else {
                    txtRecoveryKey.Text = "No 48-digit numerical password found.";
                }

                if (foundTpmProtector || combinedOutput.IndexOf("TPM", StringComparison.OrdinalIgnoreCase) >= 0) {
                    var lvi = new ListViewItem("TPM");
                    lvi.SubItems.Add("Hardware Trusted Platform Module Security Chip");
                    string tpmId = parsedTpmId ?? "TPM-AutoUnlock";
                    lvi.SubItems.Add(tpmId);
                    if (selectedId != null && tpmId.Equals(selectedId, StringComparison.OrdinalIgnoreCase)) {
                        lvi.Selected = true;
                        lvi.Focused = true;
                    }
                    lvProtectors.Items.Add(lvi);
                }
                lvProtectors.EndUpdate();

                // Extract percentage encrypted
                double pctVal = 0;
                var matchPct = Regex.Match(statusOutput, @"Percentage Encrypted:\s*([\d\.]+)%");
                if (matchPct.Success) {
                    double.TryParse(matchPct.Groups[1].Value, out pctVal);
                }

                // Extract conversion status, method, protection and lock
                var matchConv = Regex.Match(statusOutput, @"Conversion Status:\s*(.+)");
                string convStatus = matchConv.Success ? matchConv.Groups[1].Value.Trim() : "";

                var matchMethod = Regex.Match(statusOutput, @"Encryption Method:\s*(.+)");
                string encMethod = matchMethod.Success ? matchMethod.Groups[1].Value.Trim() : "None";
                lblVolType.Text = string.Format("Volume Type: Fixed Disk | Encryption: {0}", encMethod);

                var matchProt = Regex.Match(statusOutput, @"Protection Status:\s*(.+)");
                string protStatus = matchProt.Success ? matchProt.Groups[1].Value.Trim() : "Off";

                var matchLock = Regex.Match(statusOutput, @"Lock Status:\s*(.+)");
                string lockStatus = matchLock.Success ? matchLock.Groups[1].Value.Trim() : "Unlocked";
                lblLockStatus.Text = string.Format("Lock Status: {0} | Protection: {1}", lockStatus, protStatus);

                bool isEncrypting = statusOutput.IndexOf("Encryption in Progress", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    convStatus.IndexOf("Encryption in Progress", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isDecrypting = statusOutput.IndexOf("Decryption in Progress", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    convStatus.IndexOf("Decryption in Progress", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isPaused = statusOutput.IndexOf("Paused", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                convStatus.IndexOf("Paused", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isEncrypted = (!isEncrypting && !isDecrypting) && (
                                   statusOutput.IndexOf("Fully Encrypted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   statusOutput.IndexOf("Used Space Only Encrypted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   (pctVal >= 99.9 && statusOutput.IndexOf("Protection On", StringComparison.OrdinalIgnoreCase) >= 0));

                lblVolPct.Text = string.Format("{0:F0}%", pctVal);
                pBar.Value = (int)Math.Max(0, Math.Min(100, Math.Round(pctVal)));

                btnAddProtector.Enabled = (isEncrypted || isEncrypting || isPaused);

                // Configure Pause / Resume Button
                if (isPaused) {
                    btnPause.Text = "Resume Operation";
                    btnPause.Enabled = true;
                    DarkTheme.StyleButton(btnPause, DarkTheme.AccentSuccess);
                    lblVolStatus.Text = string.Format("Status: Operation Paused ({0:F1}%)", pctVal);
                    lblVolStatus.ForeColor = DarkTheme.AccentWarning;
                    lblProgStatus.Text = string.Format("Operation Status: Paused ({0:F1}%)", pctVal);
                    lblProgStatus.ForeColor = DarkTheme.AccentWarning;
                    pBar.ShowShimmer = false;
                    btnEnable.Enabled = false;
                    btnDisable.Enabled = false;
                } else if (isEncrypting) {
                    btnPause.Text = "Pause Operation";
                    btnPause.Enabled = true;
                    DarkTheme.StyleButton(btnPause, DarkTheme.SurfaceHighlight);
                    lblVolStatus.Text = string.Format("Status: Encryption in Progress ({0:F1}%)", pctVal);
                    lblVolStatus.ForeColor = DarkTheme.AccentPrimary;
                    lblProgStatus.Text = string.Format("Operation Status: Encryption in Progress... ({0:F1}%)", pctVal);
                    lblProgStatus.ForeColor = DarkTheme.AccentPrimary;
                    lblVolPct.ForeColor = DarkTheme.AccentPrimary;
                    pBar.ShowShimmer = true;
                    btnEnable.Enabled = false;
                    btnDisable.Enabled = true;
                } else if (isDecrypting) {
                    btnPause.Text = "Pause Operation";
                    btnPause.Enabled = true;
                    DarkTheme.StyleButton(btnPause, DarkTheme.SurfaceHighlight);
                    lblVolStatus.Text = string.Format("Status: Decryption in Progress ({0:F1}%)", pctVal);
                    lblVolStatus.ForeColor = DarkTheme.AccentPrimary;
                    lblProgStatus.Text = string.Format("Operation Status: Decryption in Progress... ({0:F1}%)", pctVal);
                    lblProgStatus.ForeColor = DarkTheme.AccentPrimary;
                    lblVolPct.ForeColor = DarkTheme.AccentPrimary;
                    pBar.ShowShimmer = true;
                    btnEnable.Enabled = true;
                    btnDisable.Enabled = false;
                } else if (isEncrypted) {
                    btnPause.Text = "Pause / Resume";
                    btnPause.Enabled = false;
                    DarkTheme.StyleButton(btnPause, DarkTheme.SurfaceHighlight);
                    lblVolStatus.Text = "Status: Fully Encrypted (Protection Active)";
                    lblVolStatus.ForeColor = DarkTheme.AccentSuccess;
                    lblProgStatus.Text = "Operation Status: Fully Encrypted (Protection Active)";
                    lblProgStatus.ForeColor = DarkTheme.AccentSuccess;
                    lblVolPct.Text = "100%";
                    lblVolPct.ForeColor = DarkTheme.AccentSuccess;
                    pBar.Value = 100;
                    pBar.ShowShimmer = false;
                    btnEnable.Enabled = false;
                    btnDisable.Enabled = true;
                } else {
                    btnPause.Text = "Pause / Resume";
                    btnPause.Enabled = false;
                    DarkTheme.StyleButton(btnPause, DarkTheme.SurfaceHighlight);
                    lblVolStatus.Text = "Status: Fully Decrypted (BitLocker Off)";
                    lblVolStatus.ForeColor = DarkTheme.TextMuted;
                    lblProgStatus.Text = "Operation Status: Idle (BitLocker Off)";
                    lblProgStatus.ForeColor = DarkTheme.TextMuted;
                    lblVolPct.Text = "0%";
                    lblVolPct.ForeColor = DarkTheme.TextMuted;
                    pBar.Value = 0;
                    pBar.ShowShimmer = false;
                    btnEnable.Enabled = true;
                    btnDisable.Enabled = false;
                }

                if (lockStatus.IndexOf("Locked", StringComparison.OrdinalIgnoreCase) >= 0 && lockStatus.IndexOf("Unlocked", StringComparison.OrdinalIgnoreCase) < 0) {
                    lblLockStatus.Text = "Lock Status: LOCKED | Protection: On";
                    btnEnable.Enabled = false;
                    btnDisable.Enabled = false;
                    btnPause.Enabled = false;
                }
            } catch (Exception ex) {
                lblVolStatus.Text = "Query error: " + ex.Message;
            }
        }

        private void ToggleBitLockerPause() {
            if (cmbDrives.SelectedItem == null) return;
            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);
            bool isResume = btnPause.Text.IndexOf("Resume", StringComparison.OrdinalIgnoreCase) >= 0;
            btnPause.Enabled = false;

            Task.Run(() => {
                try {
                    string args = isResume ? string.Format("-resume {0}", drive) : string.Format("-pause {0}", drive);
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = args,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var p = Process.Start(psi)) {
                        p.WaitForExit();
                    }
                } catch { }

                this.BeginInvoke((Action)(() => {
                    RefreshBitLockerStatus();
                }));
            });
        }

        private void AddRecoveryPassword() {
            if (cmbDrives.SelectedItem == null) return;
            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);
            btnAddProtector.Enabled = false;
            Task.Run(() => {
                try {
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = string.Format("-protectors -add {0} -RecoveryPassword", drive),
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var p = Process.Start(psi)) {
                        p.WaitForExit();
                    }
                } catch { }

                this.BeginInvoke((Action)(() => {
                    RefreshBitLockerStatus();
                }));
            });
        }

        private void DeleteSelectedProtector() {
            if (cmbDrives.SelectedItem == null || lvProtectors.SelectedItems.Count == 0) {
                DarkTheme.ShowStyledMessageBox("Selection Required", "Please select a key protector from the list to delete.", false);
                return;
            }

            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);
            string id = (lvProtectors.SelectedItems[0].SubItems.Count > 2) ? lvProtectors.SelectedItems[0].SubItems[2].Text : "";

            if (string.IsNullOrEmpty(id) || !id.StartsWith("{")) {
                DarkTheme.ShowStyledMessageBox("Invalid Protector", "Selected item cannot be deleted directly (only numerical passwords with GUID IDs are supported).", false);
                return;
            }

            btnDeleteProtector.Enabled = false;
            Task.Run(() => {
                try {
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = string.Format("-protectors -delete {0} -id {1}", drive, id),
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var p = Process.Start(psi)) {
                        p.WaitForExit();
                    }
                } catch { }

                this.BeginInvoke((Action)(() => {
                    btnDeleteProtector.Enabled = true;
                    RefreshBitLockerStatus();
                }));
            });
        }

        private void UnlockCurrentDrive() {
            if (cmbDrives.SelectedItem == null) return;
            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);
            string secret = txtUnlockSecret.Text.Trim();

            if (string.IsNullOrEmpty(secret)) {
                DarkTheme.ShowStyledMessageBox("Input Required", "Please enter a 48-digit recovery password or passphrase to unlock.", false);
                return;
            }

            btnUnlock.Enabled = false;
            Task.Run(() => {
                try {
                    string flag = cmbUnlockMethod.SelectedIndex == 0 ? "-RecoveryPassword" : "-Password";
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = string.Format("-unlock {0} {1} {2}", drive, flag, secret),
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var proc = Process.Start(psi)) {
                        proc.WaitForExit();
                    }
                } catch { }

                this.BeginInvoke((Action)(() => {
                    btnUnlock.Enabled = true;
                    txtUnlockSecret.Text = "";
                    RefreshBitLockerStatus();
                }));
            });
        }

        private void ManageBitLockerAction(string action) {
            if (cmbDrives.SelectedItem == null) return;
            string drive = cmbDrives.SelectedItem.ToString().Substring(0, 2);

            string args = "";
            if (action == "-on") {
                using (var optForm = new BitLockerEncryptOptionsForm(drive)) {
                    if (optForm.ShowDialog(this) != DialogResult.OK) {
                        return;
                    }
                    args = string.Format("-on {0}{1}{2}{3}",
                        drive,
                        optForm.UsedSpaceOnly ? " -UsedSpaceOnly" : "",
                        optForm.SkipHardwareTest ? " -SkipHardwareTest" : "",
                        optForm.AddRecoveryPassword ? " -RecoveryPassword" : "");
                }
            } else {
                args = string.Format("-off {0}", drive);
            }

            lblProgStatus.Text = (action == "-on") ? "Starting BitLocker Encryption..." : "Starting BitLocker Decryption...";
            lblProgStatus.ForeColor = DarkTheme.AccentPrimary;
            pBar.ShowShimmer = true;
            btnEnable.Enabled = false;
            btnDisable.Enabled = false;
            btnPause.Enabled = false;

            Task.Run(() => {
                try {
                    var psi = new ProcessStartInfo {
                        FileName = "manage-bde.exe",
                        Arguments = args,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true
                    };
                    using (var proc = Process.Start(psi)) {
                        proc.WaitForExit();
                    }
                } catch { }

                this.BeginInvoke((Action)(() => {
                    pollTimer.Start();
                    RefreshBitLockerStatus();
                }));
            });
        }
    }

    // --- Windows Update Reset Form ---
    public class WindowsUpdateResetForm : Form {
        private Label lblStatus;
        private Label lblDetail;
        private SmoothProgressBar progressBar;

        public WindowsUpdateResetForm() {
            this.Text = "Windows Update Component Reset";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(520, 200));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            lblStatus = new Label {
                Text = "Starting Windows Update Reset...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 20)),
                Size = DarkTheme.Scale(new Size(480, 24)),
                Font = DarkTheme.GetScaledFont(11.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblStatus);

            lblDetail = new Label {
                Text = "Stopping background update services...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 50)),
                Size = DarkTheme.Scale(new Size(480, 22)),
                Font = DarkTheme.GetScaledFont(10.5f),
                UseMnemonic = false
            };
            this.Controls.Add(lblDetail);

            progressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, 85)),
                Size = DarkTheme.Scale(new Size(480, 20)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPurple,
                ProgressColorEnd = DarkTheme.AccentPrimary,
                ShowShimmer = true
            };
            this.Controls.Add(progressBar);

            this.Shown += async (s, e) => {
                await Task.Run(() => {
                    try {
                        string[] svcs = new string[] { "wuauserv", "cryptSvc", "bits", "msiserver" };
                        foreach (var sName in svcs) {
                            try {
                                using (var sc = new ServiceController(sName)) {
                                    if (sc.Status == ServiceControllerStatus.Running) sc.Stop();
                                }
                            } catch { }
                        }

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Purging Update Download Caches...";
                            lblDetail.Text = "Clearing SoftwareDistribution and Catroot2 folders...";
                            progressBar.Value = 40;
                        }));

                        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        string sd = Path.Combine(windir, "SoftwareDistribution");
                        string cr = Path.Combine(windir, @"System32\catroot2");

                        try { if (Directory.Exists(sd)) Directory.Delete(sd, true); } catch { }
                        try { if (Directory.Exists(cr)) Directory.Delete(cr, true); } catch { }

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Resetting Network & Winsock...";
                            lblDetail.Text = "Resetting Winsock and IP stack configurations...";
                            progressBar.Value = 70;
                        }));

                        Process.Start(new ProcessStartInfo("netsh.exe", "winsock reset") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Process.Start(new ProcessStartInfo("netsh.exe", "int ip reset") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Restarting Windows Update Services...";
                            lblDetail.Text = "Starting wuauserv, cryptSvc, bits...";
                            progressBar.Value = 90;
                        }));

                        foreach (var sName in svcs) {
                            try {
                                using (var sc = new ServiceController(sName)) {
                                    if (sc.Status != ServiceControllerStatus.Running) sc.Start();
                                }
                            } catch { }
                        }

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Windows Update Reset Completed!";
                            lblDetail.Text = "All components and caches have been cleaned and refreshed.";
                            progressBar.Value = 100;
                        }));
                        Thread.Sleep(800);
                    } catch { }
                });

                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Network & DNS Reset Form ---
    public class NetworkResetForm : Form {
        private Label lblStatus;
        private Label lblDetail;
        private SmoothProgressBar progressBar;

        public NetworkResetForm() {
            this.Text = "Network & DNS Reset";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(520, 200));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            lblStatus = new Label {
                Text = "Starting Network Reset...",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 20)),
                Size = DarkTheme.Scale(new Size(480, 24)),
                Font = DarkTheme.GetScaledFont(11.5f, FontStyle.Bold),
                UseMnemonic = false
            };
            this.Controls.Add(lblStatus);

            lblDetail = new Label {
                Text = "Flushing DNS resolver cache...",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, 50)),
                Size = DarkTheme.Scale(new Size(480, 22)),
                Font = DarkTheme.GetScaledFont(10.5f),
                UseMnemonic = false
            };
            this.Controls.Add(lblDetail);

            progressBar = new SmoothProgressBar {
                Location = DarkTheme.Scale(new Point(20, 85)),
                Size = DarkTheme.Scale(new Size(480, 20)),
                BorderRadius = DarkTheme.Scale(5),
                ProgressColor = DarkTheme.AccentPrimary,
                ProgressColorEnd = DarkTheme.AccentSuccess,
                ShowShimmer = true
            };
            this.Controls.Add(progressBar);

            this.Shown += async (s, e) => {
                await Task.Run(() => {
                    try {
                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Flushing DNS Resolver Cache...";
                            lblDetail.Text = "ipconfig /flushdns";
                            progressBar.Value = 20;
                        }));
                        Process.Start(new ProcessStartInfo("ipconfig.exe", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Thread.Sleep(200);

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Clearing ARP Cache & Releasing IP...";
                            lblDetail.Text = "arp -d * & ipconfig /release";
                            progressBar.Value = 40;
                        }));
                        Process.Start(new ProcessStartInfo("arp.exe", "-d *") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Process.Start(new ProcessStartInfo("ipconfig.exe", "/release") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Thread.Sleep(200);

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Renewing IP Configuration...";
                            lblDetail.Text = "ipconfig /renew";
                            progressBar.Value = 60;
                        }));
                        Process.Start(new ProcessStartInfo("ipconfig.exe", "/renew") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Thread.Sleep(200);

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Resetting Winsock Catalog...";
                            lblDetail.Text = "netsh winsock reset";
                            progressBar.Value = 80;
                        }));
                        Process.Start(new ProcessStartInfo("netsh.exe", "winsock reset") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Thread.Sleep(200);

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Resetting TCP/IP Stack...";
                            lblDetail.Text = "netsh int ip reset";
                            progressBar.Value = 95;
                        }));
                        Process.Start(new ProcessStartInfo("netsh.exe", "int ip reset") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit();
                        Thread.Sleep(200);

                        this.BeginInvoke((Action)(() => {
                            lblStatus.Text = "Network Reset Completed Successfully!";
                            lblDetail.Text = "DNS cache flushed, IP lease renewed, and TCP/IP stack refreshed.";
                            progressBar.Value = 100;
                            progressBar.ShowShimmer = false;
                        }));
                        Thread.Sleep(800);
                    } catch { }
                });

                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- Startup Manager Form ---
    public class StartupManagerForm : Form {
        private DarkListView lvStartup;
        private DarkComboBox cbFilter;
        private DarkTextBox txtSearch;
        private Button btnToggle;
        private Button btnDelete;
        private List<StartupItem> allItems = new List<StartupItem>();

        public StartupManagerForm() {
            this.Text = "Startup & Autoruns Manager";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(800, 510));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            int y = 14;
            var lblFilter = new Label { Text = "Category:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(20, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold), UseMnemonic = false };
            this.Controls.Add(lblFilter);

            cbFilter = new DarkComboBox {
                Location = DarkTheme.Scale(new Point(95, y - 3)),
                Size = DarkTheme.Scale(new Size(205, 26)),
                Font = DarkTheme.GetScaledFont(10f)
            };
            cbFilter.Items.AddRange(new object[] { "All Categories", "Registry Run (HKCU & HKLM)", "Startup Folders", "Startup Services", "Shell / Winlogon", "Enabled Only", "Disabled Only" });
            cbFilter.SelectedIndex = 0;
            cbFilter.SelectedIndexChanged += (s, e) => ApplyFilter();
            this.Controls.Add(cbFilter);

            var lblSearch = new Label { Text = "Search:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(320, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold), UseMnemonic = false };
            this.Controls.Add(lblSearch);

            txtSearch = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(375, y - 3)),
                Size = DarkTheme.Scale(new Size(255, 25))
            };
            txtSearch.TextChanged += (s, e) => ApplyFilter();
            this.Controls.Add(txtSearch);

            var btnRefresh = new Button {
                Text = "Refresh",
                Location = DarkTheme.Scale(new Point(650, y - 5)),
                Size = DarkTheme.Scale(new Size(130, 30)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnRefresh, DarkTheme.SurfaceHighlight);
            btnRefresh.Click += (s, e) => RefreshEntries();
            this.Controls.Add(btnRefresh);

            lvStartup = new DarkListView {
                Location = DarkTheme.Scale(new Point(20, 52)),
                Size = DarkTheme.Scale(new Size(760, 390)),
                Font = DarkTheme.GetScaledFont(10.5f),
                MultiSelect = true
            };
            lvStartup.Columns.Add("Program / Service Name", DarkTheme.Scale(200));
            lvStartup.Columns.Add("Status", DarkTheme.Scale(80));
            lvStartup.Columns.Add("Category & Location", DarkTheme.Scale(170));
            lvStartup.Columns.Add("Command / Binary Path", DarkTheme.Scale(300));
            lvStartup.SelectedIndexChanged += (s, e) => {
                int count = lvStartup.SelectedItems.Count;
                if (count > 1) {
                    btnToggle.Text = string.Format("Enable / Disable ({0})", count);
                    btnDelete.Text = string.Format("Delete ({0})", count);
                } else {
                    btnToggle.Text = "Enable / Disable";
                    btnDelete.Text = "Delete Item";
                }
            };
            this.Controls.Add(lvStartup);

            var ctxMenu = new ContextMenuStrip();
            ctxMenu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable());
            ctxMenu.ShowImageMargin = false;
            ctxMenu.BackColor = DarkTheme.Surface;
            ctxMenu.ForeColor = DarkTheme.TextMain;

            var miToggle = new ToolStripMenuItem("Enable / Disable");
            miToggle.Click += (s, e) => ToggleSelectedItems();

            var miDelete = new ToolStripMenuItem("Delete Item");
            miDelete.Click += (s, e) => DeleteSelectedItems();

            ctxMenu.Items.Add(miToggle);
            ctxMenu.Items.Add(new ToolStripSeparator());
            ctxMenu.Items.Add(miDelete);

            ctxMenu.Opening += (s, e) => {
                bool hasSelection = lvStartup.SelectedItems.Count > 0;
                miToggle.Enabled = hasSelection;
                miDelete.Enabled = hasSelection;
                if (hasSelection) {
                    miToggle.Text = lvStartup.SelectedItems.Count == 1
                        ? "Enable / Disable"
                        : string.Format("Enable / Disable ({0} selected)", lvStartup.SelectedItems.Count);
                    miDelete.Text = lvStartup.SelectedItems.Count == 1
                        ? "Delete Item"
                        : string.Format("Delete ({0} selected)", lvStartup.SelectedItems.Count);
                } else {
                    miToggle.Text = "Enable / Disable";
                    miDelete.Text = "Delete Item";
                }
            };

            lvStartup.ContextMenuStrip = ctxMenu;
            lvStartup.DoubleClick += (s, e) => ToggleSelectedItems();

            btnToggle = new Button {
                Text = "Enable / Disable",
                Location = DarkTheme.Scale(new Point(500, 456)),
                Size = DarkTheme.Scale(new Size(145, 38)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnToggle, DarkTheme.AccentPrimary);
            btnToggle.Click += (s, e) => ToggleSelectedItems();
            this.Controls.Add(btnToggle);

            btnDelete = new Button {
                Text = "Delete Item",
                Location = DarkTheme.Scale(new Point(655, 456)),
                Size = DarkTheme.Scale(new Size(125, 38)),
                UseMnemonic = false
            };
            DarkTheme.StyleButton(btnDelete, DarkTheme.AccentDanger);
            btnDelete.Click += (s, e) => DeleteSelectedItems();
            this.Controls.Add(btnDelete);

            this.Shown += (s, e) => RefreshEntries();
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }

        private void ToggleSelectedItems() {
            if (lvStartup.SelectedItems.Count == 0) return;
            var selectedList = new List<StartupItem>();
            foreach (ListViewItem lvi in lvStartup.SelectedItems) {
                if (lvi.Tag is StartupItem item) {
                    selectedList.Add(item);
                }
            }
            if (selectedList.Count == 0) return;

            int successCount = 0;
            var failed = new List<string>();

            foreach (var item in selectedList) {
                if (StartupScanner.ToggleItem(item)) {
                    successCount++;
                } else {
                    failed.Add(item.Name ?? "Unknown");
                }
            }

            if (successCount > 0) {
                RefreshEntries();
            }

            if (failed.Count > 0) {
                string msg = failed.Count == 1
                    ? string.Format("Unable to modify startup state for '{0}'. Administrator privileges may be required.", failed[0])
                    : string.Format("Unable to modify startup state for {0} items:\n{1}\n\nAdministrator privileges may be required.", failed.Count, string.Join(", ", failed.ToArray()));
                DarkTheme.ShowStyledMessageBox("Toggle Failed", msg, false);
            }
        }

        private void DeleteSelectedItems() {
            if (lvStartup.SelectedItems.Count == 0) return;
            var selectedList = new List<StartupItem>();
            foreach (ListViewItem lvi in lvStartup.SelectedItems) {
                if (lvi.Tag is StartupItem item) {
                    selectedList.Add(item);
                }
            }
            if (selectedList.Count == 0) return;

            string confirmMsg = selectedList.Count == 1
                ? string.Format("Are you sure you want to permanently delete startup entry '{0}'?", selectedList[0].Name)
                : string.Format("Are you sure you want to permanently delete {0} selected startup entries?", selectedList.Count);

            if (MessageBox.Show(confirmMsg, "Confirm Deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) {
                return;
            }

            int successCount = 0;
            var failed = new List<string>();
            foreach (var item in selectedList) {
                if (StartupScanner.DeleteItem(item)) {
                    successCount++;
                } else {
                    failed.Add(item.Name ?? "Unknown");
                }
            }

            if (successCount > 0) {
                RefreshEntries();
            }

            if (failed.Count > 0) {
                string msg = failed.Count == 1
                    ? string.Format("Unable to delete startup item '{0}'. Access might be restricted.", failed[0])
                    : string.Format("Unable to delete {0} startup items:\n{1}\n\nAccess might be restricted.", failed.Count, string.Join(", ", failed.ToArray()));
                DarkTheme.ShowStyledMessageBox("Delete Failed", msg, false);
            }
        }

        private void RefreshEntries() {
            allItems = StartupScanner.ScanAll();
            ApplyFilter();
        }

        private void ApplyFilter() {
            lvStartup.Items.Clear();
            string search = txtSearch.Text.Trim();
            string filter = cbFilter.SelectedItem?.ToString() ?? "All Categories";

            foreach (var item in allItems) {
                if (filter == "Enabled Only" && !item.Status.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == "Disabled Only" && !item.Status.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == "Registry Run (HKCU & HKLM)" && !item.Category.StartsWith("Registry", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == "Startup Folders" && !item.Category.StartsWith("Startup Folder", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == "Startup Services" && !item.Category.StartsWith("Startup Service", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == "Shell / Winlogon" && !item.Category.StartsWith("Shell", StringComparison.OrdinalIgnoreCase)) continue;

                if (!string.IsNullOrEmpty(search)) {
                    if ((item.Name ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0 &&
                        (item.Command ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0 &&
                        (item.Location ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) {
                        continue;
                    }
                }

                var lvi = new ListViewItem(item.Name ?? "Unknown");
                lvi.SubItems.Add(item.Status ?? "Enabled");
                lvi.SubItems.Add((item.Category ?? "") + " (" + (item.Location ?? "") + ")");
                lvi.SubItems.Add(item.Command ?? "");
                lvi.Tag = item;
                lvStartup.Items.Add(lvi);
            }
        }
    }

    // --- TCP Port & Connection Checker Form ---
    public class TcpCheckerForm : Form {
        private DarkTextBox txtHost;
        private DarkTextBox txtPort;
        private Button btnTest;
        private Label lblResult;

        public TcpCheckerForm() {
            this.Text = "TCP Port & Connection Checker";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(480, 230));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            int y = 18;
            var lblH = new Label { Text = "Host / IP Address:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(20, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold) };
            this.Controls.Add(lblH);

            txtHost = new DarkTextBox { Location = DarkTheme.Scale(new Point(160, y - 2)), Size = DarkTheme.Scale(new Size(295, 26)), Text = "1.1.1.1" };
            this.Controls.Add(txtHost);

            y += 38;
            var lblP = new Label { Text = "Port Number:", ForeColor = DarkTheme.TextMain, Location = DarkTheme.Scale(new Point(20, y)), AutoSize = true, Font = DarkTheme.GetScaledFont(10.5f, FontStyle.Bold) };
            this.Controls.Add(lblP);

            txtPort = new DarkTextBox { Location = DarkTheme.Scale(new Point(160, y - 2)), Size = DarkTheme.Scale(new Size(100, 26)), Text = "443" };
            this.Controls.Add(txtPort);

            btnTest = new Button { Text = "Test Connection", Location = DarkTheme.Scale(new Point(280, y - 4)), Size = DarkTheme.Scale(new Size(175, 32)) };
            DarkTheme.StyleButton(btnTest, DarkTheme.AccentSuccess);
            btnTest.Click += async (s, e) => {
                string host = txtHost.Text.Trim();
                int port;
                if (!int.TryParse(txtPort.Text.Trim(), out port) || port < 1 || port > 65535) {
                    DarkTheme.ShowStyledMessageBox("Validation Error", "Please enter a valid port between 1 and 65535.", false);
                    return;
                }

                btnTest.Enabled = false;
                lblResult.Text = string.Format("Testing connection to {0}:{1}...", host, port);
                lblResult.ForeColor = DarkTheme.AccentPrimary;

                await Task.Run(() => {
                    var sw = Stopwatch.StartNew();
                    try {
                        using (var client = new TcpClient()) {
                            var result = client.BeginConnect(host, port, null, null);
                            bool success = result.AsyncWaitHandle.WaitOne(3000, true);
                            sw.Stop();

                            if (success && client.Connected) {
                                client.EndConnect(result);
                                this.BeginInvoke((Action)(() => {
                                    lblResult.Text = string.Format("SUCCESS: Connected to {0}:{1} in {2} ms!", host, port, sw.ElapsedMilliseconds);
                                    lblResult.ForeColor = DarkTheme.AccentSuccess;
                                    btnTest.Enabled = true;
                                }));
                            } else {
                                this.BeginInvoke((Action)(() => {
                                    lblResult.Text = string.Format("FAILED: Connection to {0}:{1} timed out (Port Closed or Filtered).", host, port);
                                    lblResult.ForeColor = DarkTheme.AccentDanger;
                                    btnTest.Enabled = true;
                                }));
                            }
                        }
                    } catch (Exception ex) {
                        this.BeginInvoke((Action)(() => {
                            lblResult.Text = string.Format("ERROR: {0}", ex.Message);
                            lblResult.ForeColor = DarkTheme.AccentDanger;
                            btnTest.Enabled = true;
                        }));
                    }
                });
            };
            this.Controls.Add(btnTest);

            y += 48;
            lblResult = new Label {
                Text = "Enter host and port to test reachability.",
                ForeColor = DarkTheme.TextMuted,
                Location = DarkTheme.Scale(new Point(20, y)),
                Size = DarkTheme.Scale(new Size(435, 45)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblResult);

            y += 55;
            var btnClose = new Button { Text = "Close", Location = DarkTheme.Scale(new Point(345, y)), Size = DarkTheme.Scale(new Size(110, 36)), DialogResult = DialogResult.OK };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            this.ClientSize = DarkTheme.Scale(new Size(480, y + 54));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }

    // --- OEM Key Reader Form ---
    public class OEMKeyReaderForm : Form {
        public OEMKeyReaderForm() {
            this.Text = "OEM Product Key Reader";
            this.BackColor = DarkTheme.Background;
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = DarkTheme.Scale(new Size(440, 200));
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Icon = DarkTheme.AppIcon;
            this.Font = DarkTheme.GetScaledFont(12f);

            var lblHeader = new Label {
                Text = "Embedded BIOS / ACPI MSDM Product Key:",
                ForeColor = DarkTheme.TextMain,
                Location = DarkTheme.Scale(new Point(20, 18)),
                Size = DarkTheme.Scale(new Size(400, 22)),
                Font = DarkTheme.GetScaledFont(11f, FontStyle.Bold)
            };
            this.Controls.Add(lblHeader);

            string key = ExternalToolsEngine.ReadOemProductKey();

            var txtKey = new DarkTextBox {
                Location = DarkTheme.Scale(new Point(20, 50)),
                Size = DarkTheme.Scale(new Size(400, 28)),
                ReadOnly = true,
                Text = key,
                ForeColor = DarkTheme.AccentSuccess,
                Font = new Font("Consolas", (float)Math.Max(9.0, Math.Round(12.0 * DarkTheme.ScaleFactor)), FontStyle.Bold, GraphicsUnit.Pixel)
            };
            this.Controls.Add(txtKey);

            var btnCopy = new Button {
                Text = "Copy Key to Clipboard",
                Location = DarkTheme.Scale(new Point(20, 100)),
                Size = DarkTheme.Scale(new Size(220, 38))
            };
            DarkTheme.StyleButton(btnCopy, DarkTheme.AccentPrimary);
            btnCopy.Click += (s, e) => {
                if (!string.IsNullOrEmpty(txtKey.Text)) {
                    Clipboard.SetText(txtKey.Text);
                    DarkTheme.ShowStyledMessageBox("Copied", "Key copied to clipboard!", true);
                }
            };
            this.Controls.Add(btnCopy);

            var btnClose = new Button {
                Text = "Close",
                Location = DarkTheme.Scale(new Point(255, 100)),
                Size = DarkTheme.Scale(new Size(165, 38)),
                DialogResult = DialogResult.OK
            };
            DarkTheme.StyleButton(btnClose, DarkTheme.SurfaceHighlight);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);

            this.ClientSize = DarkTheme.Scale(new Size(440, 160));
            this.Load += (s, e) => DarkTheme.ApplyDarkTitleBar(this);
        }
    }
}
