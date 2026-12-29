<div align="center">
  <img src="HMTLogo.png" alt="Hat's Multitool Logo" width="150" />
  <h1>Hat's Multitool</h1>
  <p><b>A high-performance, native C# .NET utility for Windows PC setup, optimization, and troubleshooting.</b></p>

  <p>
    <a href="https://github.com/TylerHats/Hats-Multitool/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/TylerHats/Hats-Multitool/build.yml?branch=main&style=flat-square&logo=github&logoColor=white&label=Build&labelColor=202225" alt="Build Status" /></a>
    <a href="https://github.com/TylerHats/Hats-Multitool/releases/latest"><img src="https://img.shields.io/github/v/release/TylerHats/Hats-Multitool?style=flat-square&label=Release&labelColor=202225&color=6f1fde" alt="Latest Release" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/github/license/TylerHats/Hats-Multitool?style=flat-square&label=License&labelColor=202225&color=238636" alt="License" /></a>
    <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square&logo=dotnet&logoColor=white&labelColor=202225" alt=".NET Framework 4.8" />
    <img src="https://img.shields.io/badge/Platform-Win%207%20%7C%208.1%20%7C%2010%20%7C%2011-0078D4?style=flat-square&labelColor=202225" alt="Platform Win 7 | 8.1 | 10 | 11" />
  </p>
</div>

---

**Hat's Multitool** is an open-source, compiled native C# application designed to make setting up new PCs, optimizing current systems, and diagnosing issues as fast and painless as possible. Built directly on .NET WinForms and Win32 APIs, it provides instant startup, smooth dark-themed UI, native Windows system integration (with optional on-demand utility runners staged in ACL-hardened directories), and comprehensive sysadmin tools.

*The latest release of this repo is always available at:* [**HatsThings.com/go/Hats-Multitool**](https://hatsthings.com/go/Hats-Multitool)

---

## ✨ Key Features

The multitool is divided into primary categories, each packed with a robust set of functions.

### 🛠️ PC Setup & Configuration
Automate the tedious parts of Windows setup with built-in modules:
- **Time Zone:** Automatically set or correct the system's time zone and configure reliable NTP servers with auto-sync.
- **Local Accounts:** Easily create or modify local user accounts with live account existence detection, set passwords with a peek toggle, and dynamically grant or remove Local Administrators group membership.
- **Bloat Cleanup:** Remove common OEM and consumer bloatware (e.g., TikTok, Spotify, McAfee, promotional AppX packages), disable telemetry/diagnostic tracking services, and apply search privacy policies.
- **Programs:** Automate the installation of essential software via a dynamically loaded remote manifest (`SoftwareCatalog.json`), automatic WinGet source preparation, and high-speed Microsoft Office 365 Click-to-Run deployment.
- **System Properties & Setup Options:** Rename computers with NetBIOS validation, join domains/EntraID, configure classic Windows 11 context menus, enable hibernation, and optimize power savings.

### 🧰 Built-in Tools & Diagnostics
Access a curated library of essential sysadmin and maintenance utilities directly from the GUI:
- **Storage & Hardware:** SMART Info & Benchmarking (real WMI and NVMe health, wearout, temperature, and total-writes telemetry where exposed by the drive and controller, honest `Unavailable` reporting otherwise, plus sequential & 4K random speed benchmarking), Windows Disk Cleanup, BitLocker Management, and SHA-256-verified on-demand tool runners (WizTree, CrystalDiskInfo, DDU, HDDScan, and more).
- **Network & Diagnostics:** Internet Speed Test (Cloudflare Anycast), Latency & Packet Loss Monitor, TCP Port Checker, and network stack resets.
- **System Repair:** SFC System File Checker, DISM Image Repair, Check Disk, and Windows Update Component Reset (all running in standalone elevated console windows that pause before closing).
- **Viewers & Utilities:** Startup & Autoruns Manager, Reliability Monitor, Battery Report Generator, OEM ACPI MSDM Product Key reader, and an optional on-demand NinjaOne Agent Removal script runner (`NinjaOneAgentRemoval.ps1`).

---

## 🚀 Running the Program

Hat's Multitool is a **single, portable, self-contained standalone executable** with **no installation** required.

### Option 1: PowerShell Quick Launch (Recommended)
Open PowerShell as Administrator and run:
```powershell
irm mt.htsth.app | iex
```
> [!NOTE]
> PowerShell is used **only as a launcher**: `OneLineRun.ps1` downloads the release EXE. Hat's Multitool itself is a compiled C# application on .NET Framework 4.8 (WinForms), not a PowerShell script.

> [!NOTE]
> The PowerShell one-liner automatically runs the program in **temporary mode** (`--cleanup-on-exit`). It looks up the latest release through the GitHub Releases API, downloads its `.exe` directly into your Downloads folder, and launches it. Once you close the application, the executable and any temporary payload files are automatically deleted, leaving zero footprint on the machine.

> [!IMPORTANT]
> Before launching, the one-liner checks the download's Authenticode signature and file metadata: it must be **Valid**, issued to **Hat's Things LLC**, and have `ProductName` matching **Hat's Multitool**. If the file is unsigned, modified, mismatched, or signed by anyone else, it is deleted and nothing runs. If the GitHub API can't be reached or hits its 60 requests/hour unauthenticated rate limit, the one-liner falls back to the GitHub `/releases/latest` HTTP redirect header to resolve the newest release and still applies the same signature and metadata checks.

> [!TIP]
> As with any `irm | iex` one-liner, you are running remote code. If you prefer to verify first, use Option 2 and check the file's **Digital Signatures** tab (right-click → Properties) shows a valid Authenticode signature from the publisher before running it.

### Option 2: Standalone Executable
Download the latest pre-packaged **[Release](https://github.com/TylerHats/Hats-Multitool/releases)**. The executable is portable and Authenticode code-signed.

### Updating
Open **About → Check for updates**. The app asks the GitHub Releases API for the latest release (drafts and prereleases are ignored), falling back to the GitHub `/releases/latest` HTTP redirect header if the API is unreachable or rate-limited. If a newer version is available, it shows the release notes with a **Download & switch** option. The new `.exe` is staged in an ACL-hardened directory (`%ProgramData%\HatsMultitool\Updates` when elevated) and installed only if Windows confirms a valid, trusted Authenticode signature from **Hat's Things LLC**, matching `ProductName`, and a newer version than the running build. The app re-verifies the signature right before launch, swaps the files (keeping a `.bak` rollback copy or cleaning up any failed versioned `.exe` if launch fails), restarts with the same administrator rights, and removes the previous copy. Nothing is checked or downloaded in the background; updates only happen when you click the button. The PowerShell one-liner in Option 1 always runs the newest release.

### Command-Line Flags
| Flag | Description |
| :--- | :--- |
| `--cleanup-on-exit` / `--temp-run` | Automatically deletes the executable and purges staged external tools (`%ProgramData%\HatsMultitool\ExtPrograms` and `%LOCALAPPDATA%\HMT\ExtPrograms`) when the program is closed. Ideal for technicians servicing customer machines. |
| `--finish-update <pid> <path>` | Internal, used by the in-app updater: waits for the previous version to exit, then deletes its leftover file (only a `.bak` of this exe or a `Hats-Multitool-v*.exe` in the same folder). |

---

## 📂 Project Structure

- **`Program.cs`**: Main application entry point, Per-Monitor DPI initialization, and module orchestration.
- **`HMTForms.cs`**: Native dark-themed WinForms UI implementations (`MainMenuForm`, `SetupSelectorForm`, `ToolsForm`, `ProgramsForm`, `BloatCleanupForm`, `SpeedTestForm`, `StartupManagerForm`, etc.).
- **`HMTEngines.cs`**: Core background execution engines (`NetworkConnectivityHelper`, `TimeZoneEngine`, `AccountEngine`, `BloatCleanupEngine`, `ProgramInstallerEngine`, `SetupOptionsEngine`, and dynamic catalog resolvers).
- **`HMTNative.cs`**: Low-level Win32 P/Invoke interop library for DPI awareness, window theming, NVMe SMART/health log queries (`IOCTL_STORAGE_QUERY_PROPERTY`), and in-memory cleanup.
- **`HMTUpdater.cs`**: In-app updater: GitHub Releases API check with `/releases/latest` redirect fallback, semantic version comparison, Authenticode verification (WinVerifyTrust, publisher pin, and `ProductName` check), and safe exe swap with rollback.
- **`HMTTools.cs`**: Custom GDI+ WinForms controls (`DarkButton`, `DarkTextBox`, `DarkTabControl`, `SmoothProgressBar`, `SmoothGraphControl`) and `FastSpeedTestEngine`.
- **`SoftwareCatalog.json`**: Dynamic remote software installation catalog fetched and parsed on-demand when opening the Programs module.
- **`ExternalTools.json`**: Dynamic remote tools catalog fetched on-demand at runtime, with pinned SHA-256 checksums for fixed-version and hosted tools.
- **`OneLineRun.ps1`**: Web downloader and bootstrap runner script for seamless one-liner execution (`irm mt.htsth.app | iex`). Authenticode-signed directly in the repository (byte-preserved via `.gitattributes`) so `mt.htsth.app` can redirect straight to `raw.githubusercontent.com/TylerHats/Hats-Multitool/main/OneLineRun.ps1`; re-sign before pushing whenever this file is edited.
- **`app.manifest`**: Application manifest template requesting elevation (`requireAdministrator`) and Per-Monitor V2 DPI awareness.
- **`HatsMultitool.csproj`**: Modern SDK-style project file targeting .NET Framework 4.8 via `Microsoft.NETFramework.ReferenceAssemblies`.

---

## 📦 Building

To compile the standalone Windows executable from source using the .NET SDK:

```bash
dotnet build HatsMultitool.csproj -c Release -p:Version=6.5.0
```

The resulting standalone executable will be located at:
`bin/Release/net48/Hats-Multitool.exe`

The `-p:Version=` value is also written into the embedded application manifest (`app.manifest` is used as a template and the generated copy in `obj/` is what gets embedded), so the manifest version always matches the file version.

The version shown inside the app (window title and About dialog) is read from the executable's own version metadata, which is stamped from the same `$(Version)`. A plain `dotnet build` shows the default version from `HatsMultitool.csproj`, and `-p:Version=X.Y.Z` shows `X.Y.Z`, so there is no separate version file to bump for a release.

### Publishing a release
Both the one-liner and the in-app updater install whatever `.exe` is attached to the **latest published** GitHub release, and both refuse files that aren't validly signed by Hat's Things LLC. So:

1. Create the release as a **draft** and attach the build named `Hats-Multitool-vX.Y.Z.exe`.
2. Sign the exe with the EV certificate and replace the draft's asset with the signed copy.
3. Publish the release. Until then, users stay on the previous version.

The publisher pin is the signer certificate's subject **CN** and **O** (`Hat's Things LLC`), not its thumbprint, so renewing the certificate needs no code change. If the organisation name on the certificate ever changes, update `$ExpectedPublisher` in `OneLineRun.ps1` and `ExpectedPublisherCN` / `ExpectedPublisherO` in `HMTUpdater.cs`.

---

## 📄 License

This codebase is entirely open-source under the **[GNU General Public License v3.0 or later (`GPL-3.0-or-later`)](LICENSE)** (`Copyright (C) 2026 Tyler Hatfield`). Feel free to use, modify, and distribute the code as long as it adheres to the license terms.

---

### How this project is built:
_I'm not a classically trained developer. I'm more of a project architect and manager. I work with several AI agents to build out code bases, fix bugs and maintain my projects. I take great care in their design, testing and hardening, though my lack of a traditional software background may show from time to time, so I appreciate all feedback! Everything I post in issues, PRs, emails or chat messages is written directly by me, never an agent._
