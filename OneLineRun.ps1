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

function Get-HMTGitHubRedirectRelease {
	# Redirect fallback: avoids GitHub REST API 60/hr limit by following /releases/latest Location header.
	try {
		$req = [System.Net.HttpWebRequest]::Create("https://github.com/TylerHats/Hats-Multitool/releases/latest")
		$req.Method = "GET"
		$req.AllowAutoRedirect = $false
		$req.Timeout = 15000
		$req.UserAgent = "HatsMultitool-OneLineRun"
		$loc = $null
		try {
			$resp = $req.GetResponse()
			try {
				$loc = $resp.Headers["Location"]
			} finally {
				$resp.Close()
			}
		} catch [System.Net.WebException] {
			if ($_.Exception.Response) {
				$loc = $_.Exception.Response.Headers["Location"]
				try { $_.Exception.Response.Close() } catch { }
			}
		}
		if ($loc -and $loc -match '/releases/tag/[vV]?(\d+(?:\.\d+){1,3})(?:[/?#]|$)') {
			$verStr = $Matches[1]
			return @{
				Version = $verStr
				Url = "https://github.com/TylerHats/Hats-Multitool/releases/download/v$verStr/Hats-Multitool-v$verStr.exe"
				Name = "Hats-Multitool-v$verStr.exe"
			}
		}
	} catch { }
	return $null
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
	try {
		$prodName = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path).ProductName
		if ([string]::IsNullOrWhiteSpace($prodName) -or $prodName.IndexOf("Hat's Multitool", [StringComparison]::OrdinalIgnoreCase) -lt 0) {
			return "The signed file is not Hat's Multitool (ProductName: $prodName)."
		}
	} catch {
		return "Could not verify file ProductName metadata."
	}
	return $null
}

function Get-HMTDownloadsFolder {
	try {
		$shell = New-Object -ComObject Shell.Application
		$ns = $shell.Namespace('shell:Downloads')
		if ($ns -and $ns.Self -and -not [string]::IsNullOrWhiteSpace($ns.Self.Path) -and (Test-Path -LiteralPath $ns.Self.Path)) {
			return $ns.Self.Path
		}
	} catch { }
	if ($env:USERPROFILE) {
		$userDownloads = Join-Path $env:USERPROFILE "Downloads"
		try {
			if (-not (Test-Path -LiteralPath $userDownloads)) {
				New-Item -ItemType Directory -Path $userDownloads -Force | Out-Null
			}
			if (Test-Path -LiteralPath $userDownloads) { return $userDownloads }
		} catch { }
	}
	return $env:TEMP
}

function Save-HMTFile {
	param(
		[string]$Url,
		[string]$Destination
	)
	$headers = @{ "User-Agent" = "HatsMultitool-OneLineRun" }

	# Try 1: .NET WebClient (streams directly to disk and follows GitHub's 302 redirect cleanly)
	try {
		if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue }
		$wc = New-Object System.Net.WebClient
		try {
			$wc.Headers.Add("User-Agent", "HatsMultitool-OneLineRun")
			$wc.DownloadFile($Url, $Destination)
		} finally {
			$wc.Dispose()
		}
		if ((Test-Path -LiteralPath $Destination) -and (Get-Item -LiteralPath $Destination).Length -gt 0) {
			return $true
		}
	} catch {
		Write-Host "Primary download (WebClient) failed: $($_.Exception.Message)" -ForegroundColor Yellow
		Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
	}

	# Try 2: Invoke-WebRequest fallback
	try {
		if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue }
		$oldProgress = $ProgressPreference
		$ProgressPreference = 'SilentlyContinue'
		try {
			Invoke-WebRequest -Uri $Url -OutFile $Destination -UseBasicParsing -Headers $headers -MaximumRedirection 10 -ErrorAction Stop
		} finally {
			$ProgressPreference = $oldProgress
		}
		if ((Test-Path -LiteralPath $Destination) -and (Get-Item -LiteralPath $Destination).Length -gt 0) {
			return $true
		}
	} catch {
		Write-Host "Fallback 1 download (Invoke-WebRequest) failed: $($_.Exception.Message)" -ForegroundColor Yellow
		Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
	}

	# Try 3: Built-in curl.exe fallback (uses native OS Schannel TLS stack independent of .NET)
	$curlCmd = Get-Command curl.exe -ErrorAction SilentlyContinue
	if ($curlCmd) {
		try {
			if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue }
			& $curlCmd.Source -fsSL --retry 2 -A "HatsMultitool-OneLineRun" -o $Destination $Url
			if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $Destination) -and (Get-Item -LiteralPath $Destination).Length -gt 0) {
				return $true
			}
			Write-Host "Fallback 2 download (curl.exe) failed with exit code $LASTEXITCODE." -ForegroundColor Yellow
		} catch {
			Write-Host "Fallback 2 download (curl.exe) failed: $($_.Exception.Message)" -ForegroundColor Yellow
		}
		Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
	}

	return $false
}

function Invoke-HMTOneLiner {
	# Script setup
	$host.UI.RawUI.BackgroundColor = "Black"
	Clear-Host
	$Host.UI.RawUI.WindowTitle = "Hat's Multitool Downloader"
	# Enable TLS 1.2 first, then isolate TLS 1.3 (12288) so Windows 7 / 8.1 do not throw before TLS 1.2 is set
	try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }
	try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor ([Net.SecurityProtocolType]12288) } catch { }
	$downloadsFolder = Get-HMTDownloadsFolder

	# Find the latest release: GitHub API first, then GitHub /releases/latest redirect, then hatsthings.com version file
	$release = Get-HMTLatestRelease
	if (-not $release) { $release = Get-HMTGitHubRedirectRelease }
	if (-not $release) { $release = Get-HMTFallbackRelease }
	if (-not $release) {
		Write-Host "Unable to determine remote version, please download manually."
		Write-Host "https://github.com/TylerHats/Hats-Multitool/releases/latest"
		pause
		exit
	}

	Write-Host "Downloading and launching Hat's Multitool v$($release.Version)..."
	$sourceURL = $release.Url
	$fileName = [System.IO.Path]::GetFileName($release.Name)
	$outputPath = Join-Path $downloadsFolder $fileName
	$stagedPath = Join-Path $downloadsFolder ("." + [System.IO.Path]::GetFileNameWithoutExtension($fileName) + "-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".exe")

	if (-not (Save-HMTFile -Url $sourceURL -Destination $stagedPath)) {
		Write-Host "Download completely failed. Please download manually:" -ForegroundColor Red
		Write-Host "https://github.com/TylerHats/Hats-Multitool/releases/latest"
		Pause
		exit
	}

	# Refuse to run anything that isn't validly signed by the publisher
	$signatureProblem = Test-HMTSignature -Path $stagedPath
	if ($signatureProblem) {
		Remove-Item -LiteralPath $stagedPath -Force -ErrorAction SilentlyContinue
		Write-Host ""
		Write-Host "Hat's Multitool was NOT started, because the download failed its signature check." -ForegroundColor Red
		Write-Host $signatureProblem -ForegroundColor Red
		Write-Host "The downloaded file has been deleted. Please try again later or download manually:"
		Write-Host "https://github.com/TylerHats/Hats-Multitool/releases/latest"
		Pause
		exit
	}

	$launchPath = $stagedPath
	try {
		if (Test-Path -LiteralPath $outputPath) {
			Remove-Item -LiteralPath $outputPath -Force -ErrorAction Stop
		}
		Move-Item -LiteralPath $stagedPath -Destination $outputPath -Force -ErrorAction Stop
		$launchPath = $outputPath
	} catch {
		# $outputPath may be locked by an already-running copy; run the verified staged file directly
		$launchPath = $stagedPath
	}

	# Launch executable with cleanup-on-exit flag
	try { Unblock-File -LiteralPath $launchPath } catch { Write-Verbose "Unblock-File failed: $_" }
	Start-Process -FilePath $launchPath -ArgumentList "--cleanup-on-exit" -WorkingDirectory $downloadsFolder
	exit
}

Invoke-HMTOneLiner
