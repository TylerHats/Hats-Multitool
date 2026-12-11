# One Line Runner Script - Tyler Hatfield
#
# Finds the latest Hat's Multitool release on GitHub, downloads the .exe to the Downloads folder, checks its
# Authenticode signature, and launches it in temporary mode (--cleanup-on-exit).
#
# Signature check: the file must have a Valid Authenticode signature (trusted chain, unmodified file) AND the signer
# certificate's subject CN and O must both equal $ExpectedPublisher below. Matching the name instead of a certificate
# thumbprint means renewing the EV certificate needs no change here, as long as it is issued to the same organisation.
# If the organisation name on the certificate ever changes, update $ExpectedPublisher here and
# AuthenticodeVerifier.ExpectedPublisherCN / ExpectedPublisherO in HMTUpdater.cs.
# Releases must have the signed .exe attached BEFORE they are published, or this script refuses to run them.

$ExpectedPublisher = "Hat's Things LLC"
$ReleaseApiUrl = "https://api.github.com/repos/TylerHats/Hats-Multitool/releases/latest"
$FallbackVersionUrl = "https://hatsthings.com/MultitoolFiles/HatsMultitoolVersion.txt"

function Get-HMTLatestRelease {
	# Returns @{ Version; Url; Name } from the GitHub API, or $null if the API can't be used (offline, rate limited, no exe).
	try {
		$release = Invoke-RestMethod -Uri $ReleaseApiUrl -UseBasicParsing -ErrorAction Stop -TimeoutSec 20 -Headers @{
			"User-Agent" = "HatsMultitool-OneLineRun"
			"Accept" = "application/vnd.github+json"
		}
	} catch {
		Write-Host "Could not read the latest release from GitHub ($($_.Exception.Message)). Trying the backup version check..."
		return $null
	}
	if ($release.draft -or $release.prerelease) { return $null }
	$asset = $release.assets | Where-Object { $_.name -match '^Hats-Multitool-v?\d[0-9A-Za-z.\-]*\.exe$' } | Select-Object -First 1
	if (-not $asset) {
		Write-Host "The latest GitHub release ($($release.tag_name)) has no Hat's Multitool .exe attached. Trying the backup version check..."
		return $null
	}
	return @{ Version = ($release.tag_name -replace '^[vV]', ''); Url = $asset.browser_download_url; Name = $asset.name }
}

function Get-HMTFallbackRelease {
	# Backup source: the version file on hatsthings.com and the standard GitHub download URL for that version.
	try {
		$remoteRequest = Invoke-WebRequest -Uri $FallbackVersionUrl -UseBasicParsing -ErrorAction Stop -TimeoutSec 20
	} catch {
		return $null
	}
	$remoteVersionString = "$($remoteRequest.Content)".Trim()
	try {
		[version]$remoteVersion = $remoteVersionString
	} catch {
		Write-Host "Failed to parse remote version string: $remoteVersionString"
		return $null
	}
	return @{
		Version = "$remoteVersion"
		Url = "https://github.com/TylerHats/Hats-Multitool/releases/download/v$remoteVersion/Hats-Multitool-v$remoteVersion.exe"
		Name = "Hats-Multitool-v$remoteVersion.exe"
	}
}

function Get-HMTSubjectAttributes {
	param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
	$flags = [System.Security.Cryptography.X509Certificates.X500DistinguishedNameFlags]'UseNewLines, DoNotUseQuotes, DoNotUsePlusSign'
	$attributes = @{}
	foreach ($line in ($Certificate.SubjectName.Decode($flags) -split "`r?`n")) {
		$eq = $line.IndexOf('=')
		if ($eq -le 0) { continue }
		$key = $line.Substring(0, $eq).Trim().ToUpperInvariant()
		if (-not $attributes.ContainsKey($key)) { $attributes[$key] = @() }
		$attributes[$key] += $line.Substring($eq + 1).Trim()
	}
	return $attributes
}

function Test-HMTSignature {
	# Returns $null if the file is validly signed by the expected publisher, otherwise the reason it was rejected.
	param([string]$Path)
	try {
		$sig = Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
	} catch {
		return "The signature could not be checked: $($_.Exception.Message)"
	}
	if ($sig.Status -ne 'Valid') {
		return "The file's signature is not valid (status: $($sig.Status)). $($sig.StatusMessage)"
	}
	if (-not $sig.SignerCertificate) {
		return "The file has no signer certificate."
	}
	$subject = Get-HMTSubjectAttributes -Certificate $sig.SignerCertificate
	$cn = @($subject['CN'])
	$o = @($subject['O'])
	if ($cn.Count -ne 1 -or $o.Count -ne 1 -or -not [string]::Equals($cn[0], $ExpectedPublisher, [StringComparison]::Ordinal) -or -not [string]::Equals($o[0], $ExpectedPublisher, [StringComparison]::Ordinal)) {
		return "The file is signed, but not by $ExpectedPublisher. Signed by: $($sig.SignerCertificate.Subject)"
	}
	return $null
}

function Invoke-HMTOneLiner {
	# Script setup
	$host.UI.RawUI.BackgroundColor = "Black"
	Clear-Host
	$Host.UI.RawUI.WindowTitle = "Hat's Multitool Downloader"
	try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
	$shell = New-Object -ComObject Shell.Application
	$downloadsFolder = $shell.Namespace('shell:Downloads').Self.Path

	# Find the latest release: GitHub first, then the hatsthings.com version file
	$release = Get-HMTLatestRelease
	if (-not $release) { $release = Get-HMTFallbackRelease }
	if (-not $release) {
		Write-Host "Unable to determine remote version, please download manually."
		Write-Host "https://github.com/TylerHats/Hats-Multitool/releases/latest"
		pause
		exit
	}

	Write-Host "Downloading and launching Hat's Multitool v$($release.Version)..."
	$sourceURL = $release.Url
	$outputPath = Join-Path $downloadsFolder ([System.IO.Path]::GetFileName($release.Name))

	Try {
		Import-Module BitsTransfer
		Start-BitsTransfer -Source $sourceURL -Destination $outputPath -ErrorAction Stop
	} catch {
		Write-Host "Failed to download Hat's Multitool via BITS, falling back..."
		Try {
			Invoke-WebRequest -Uri $sourceURL -OutFile $outputPath -UseBasicParsing -ErrorAction Stop
		} catch {
			Write-Host "Download completely failed. Please download manually."
			Pause
			exit
		}
	}

	# Refuse to run anything that isn't validly signed by the publisher
	$signatureProblem = Test-HMTSignature -Path $outputPath
	if ($signatureProblem) {
		Remove-Item -LiteralPath $outputPath -Force -ErrorAction SilentlyContinue
		Write-Host ""
		Write-Host "Hat's Multitool was NOT started, because the download failed its signature check." -ForegroundColor Red
		Write-Host $signatureProblem -ForegroundColor Red
		Write-Host "The downloaded file has been deleted. Please try again later or download manually:"
		Write-Host "https://github.com/TylerHats/Hats-Multitool/releases/latest"
		Pause
		exit
	}

	# Launch executable with cleanup-on-exit flag
	try { Unblock-File -Path $outputPath } catch { Write-Verbose "Unblock-File failed: $_" }
	Start-Process -FilePath $outputPath -ArgumentList "--cleanup-on-exit" -WorkingDirectory $downloadsFolder
	exit
}

Invoke-HMTOneLiner
