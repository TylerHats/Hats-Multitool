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

function Get-HMTLatestRelease {
	# Returns @{ Version; Url; Name } from the GitHub API, or $null if the API can't be used (offline, rate limited, no exe).
	try {
		$release = Invoke-RestMethod -Uri $ReleaseApiUrl -UseBasicParsing -ErrorAction Stop -TimeoutSec 20 -Headers @{
			"User-Agent" = "HatsMultitool-OneLineRun"
			"Accept" = "application/vnd.github+json"
		}
	} catch {
		Write-Host "Could not read the latest release from GitHub API ($($_.Exception.Message)). Trying redirect lookup..."
		return $null
	}
	if ($release.draft -or $release.prerelease) { return $null }
	$asset = $release.assets | Where-Object { $_.name -match '^Hats-Multitool-v?\d[0-9A-Za-z.\-]*\.exe$' } | Select-Object -First 1
	if (-not $asset) {
		Write-Host "The latest GitHub release ($($release.tag_name)) has no Hat's Multitool .exe attached. Trying redirect lookup..."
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

	# Find the latest release: GitHub API first, then GitHub /releases/latest redirect
	$release = Get-HMTLatestRelease
	if (-not $release) { $release = Get-HMTGitHubRedirectRelease }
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

# SIG # Begin signature block
# MIIo1QYJKoZIhvcNAQcCoIIoxjCCKMICAQExDzANBglghkgBZQMEAgEFADB5Bgor
# BgEEAYI3AgEEoGswaTA0BgorBgEEAYI3AgEeMCYCAwEAAAQQH8w7YFlLCE63JNLG
# KX7zUQIBAAIBAAIBAAIBAAIBADAxMA0GCWCGSAFlAwQCAQUABCBWzMyaVS6/jhv7
# 4OZExeV9SzzJdZyGS9hh4dcsE+ubTaCCDfMwggawMIIEmKADAgECAhAIrUCyYNKc
# TJ9ezam9k67ZMA0GCSqGSIb3DQEBDAUAMGIxCzAJBgNVBAYTAlVTMRUwEwYDVQQK
# EwxEaWdpQ2VydCBJbmMxGTAXBgNVBAsTEHd3dy5kaWdpY2VydC5jb20xITAfBgNV
# BAMTGERpZ2lDZXJ0IFRydXN0ZWQgUm9vdCBHNDAeFw0yMTA0MjkwMDAwMDBaFw0z
# NjA0MjgyMzU5NTlaMGkxCzAJBgNVBAYTAlVTMRcwFQYDVQQKEw5EaWdpQ2VydCwg
# SW5jLjFBMD8GA1UEAxM4RGlnaUNlcnQgVHJ1c3RlZCBHNCBDb2RlIFNpZ25pbmcg
# UlNBNDA5NiBTSEEzODQgMjAyMSBDQTEwggIiMA0GCSqGSIb3DQEBAQUAA4ICDwAw
# ggIKAoICAQDVtC9C0CiteLdd1TlZG7GIQvUzjOs9gZdwxbvEhSYwn6SOaNhc9es0
# JAfhS0/TeEP0F9ce2vnS1WcaUk8OoVf8iJnBkcyBAz5NcCRks43iCH00fUyAVxJr
# Q5qZ8sU7H/Lvy0daE6ZMswEgJfMQ04uy+wjwiuCdCcBlp/qYgEk1hz1RGeiQIXhF
# LqGfLOEYwhrMxe6TSXBCMo/7xuoc82VokaJNTIIRSFJo3hC9FFdd6BgTZcV/sk+F
# LEikVoQ11vkunKoAFdE3/hoGlMJ8yOobMubKwvSnowMOdKWvObarYBLj6Na59zHh
# 3K3kGKDYwSNHR7OhD26jq22YBoMbt2pnLdK9RBqSEIGPsDsJ18ebMlrC/2pgVItJ
# wZPt4bRc4G/rJvmM1bL5OBDm6s6R9b7T+2+TYTRcvJNFKIM2KmYoX7BzzosmJQay
# g9Rc9hUZTO1i4F4z8ujo7AqnsAMrkbI2eb73rQgedaZlzLvjSFDzd5Ea/ttQokbI
# YViY9XwCFjyDKK05huzUtw1T0PhH5nUwjewwk3YUpltLXXRhTT8SkXbev1jLchAp
# QfDVxW0mdmgRQRNYmtwmKwH0iU1Z23jPgUo+QEdfyYFQc4UQIyFZYIpkVMHMIRro
# OBl8ZhzNeDhFMJlP/2NPTLuqDQhTQXxYPUez+rbsjDIJAsxsPAxWEQIDAQABo4IB
# WTCCAVUwEgYDVR0TAQH/BAgwBgEB/wIBADAdBgNVHQ4EFgQUaDfg67Y7+F8Rhvv+
# YXsIiGX0TkIwHwYDVR0jBBgwFoAU7NfjgtJxXWRM3y5nP+e6mK4cD08wDgYDVR0P
# AQH/BAQDAgGGMBMGA1UdJQQMMAoGCCsGAQUFBwMDMHcGCCsGAQUFBwEBBGswaTAk
# BggrBgEFBQcwAYYYaHR0cDovL29jc3AuZGlnaWNlcnQuY29tMEEGCCsGAQUFBzAC
# hjVodHRwOi8vY2FjZXJ0cy5kaWdpY2VydC5jb20vRGlnaUNlcnRUcnVzdGVkUm9v
# dEc0LmNydDBDBgNVHR8EPDA6MDigNqA0hjJodHRwOi8vY3JsMy5kaWdpY2VydC5j
# b20vRGlnaUNlcnRUcnVzdGVkUm9vdEc0LmNybDAcBgNVHSAEFTATMAcGBWeBDAED
# MAgGBmeBDAEEATANBgkqhkiG9w0BAQwFAAOCAgEAOiNEPY0Idu6PvDqZ01bgAhql
# +Eg08yy25nRm95RysQDKr2wwJxMSnpBEn0v9nqN8JtU3vDpdSG2V1T9J9Ce7FoFF
# UP2cvbaF4HZ+N3HLIvdaqpDP9ZNq4+sg0dVQeYiaiorBtr2hSBh+3NiAGhEZGM1h
# mYFW9snjdufE5BtfQ/g+lP92OT2e1JnPSt0o618moZVYSNUa/tcnP/2Q0XaG3Ryw
# YFzzDaju4ImhvTnhOE7abrs2nfvlIVNaw8rpavGiPttDuDPITzgUkpn13c5Ubdld
# AhQfQDN8A+KVssIhdXNSy0bYxDQcoqVLjc1vdjcshT8azibpGL6QB7BDf5WIIIJw
# 8MzK7/0pNVwfiThV9zeKiwmhywvpMRr/LhlcOXHhvpynCgbWJme3kuZOX956rEnP
# LqR0kq3bPKSchh/jwVYbKyP/j7XqiHtwa+aguv06P0WmxOgWkVKLQcBIhEuWTatE
# QOON8BUozu3xGFYHKi8QxAwIZDwzj64ojDzLj4gLDb879M4ee47vtevLt/B3E+bn
# KD+sEq6lLyJsQfmCXBVmzGwOysWGw/YmMwwHS6DTBwJqakAwSEs0qFEgu60bhQji
# WQ1tygVQK+pKHJ6l/aCnHwZ05/LWUpD9r4VIIflXO7ScA+2GRfS0YW6/aOImYIbq
# yK+p/pQd52MbOoZWeE4wggc7MIIFI6ADAgECAhABhWIUL1x4k3ElXiC0ZHxIMA0G
# CSqGSIb3DQEBCwUAMGkxCzAJBgNVBAYTAlVTMRcwFQYDVQQKEw5EaWdpQ2VydCwg
# SW5jLjFBMD8GA1UEAxM4RGlnaUNlcnQgVHJ1c3RlZCBHNCBDb2RlIFNpZ25pbmcg
# UlNBNDA5NiBTSEEzODQgMjAyMSBDQTEwHhcNMjYwOTE4MDAwMDAwWhcNMjcwOTIw
# MjM1OTU5WjCBwzETMBEGCysGAQQBgjc8AgEDEwJVUzEVMBMGCysGAQQBgjc8AgEC
# EwRPaGlvMR0wGwYDVQQPDBRQcml2YXRlIE9yZ2FuaXphdGlvbjEQMA4GA1UEBRMH
# NTM5OTMwNzELMAkGA1UEBhMCVVMxDTALBgNVBAgTBE9oaW8xEjAQBgNVBAcTCUNs
# ZXZlbGFuZDEZMBcGA1UEChMQSGF0J3MgVGhpbmdzIExMQzEZMBcGA1UEAxMQSGF0
# J3MgVGhpbmdzIExMQzCCAaIwDQYJKoZIhvcNAQEBBQADggGPADCCAYoCggGBAPOK
# xpCG4eMK1LBURcfNe6akftb71cvOPPv9lElHtjeBrupPFU/Zla0wyeaPLgXpg4nL
# X7Tix7o5dFVTFrCtxZ7BYyx906+qubXiBYphFsdYdqCNHchD2rvBXzamZdiFqenl
# kYViV8zGptaaF3zvzVL/nHffkqb5jB2cecihk7v7mo6ec8G3oRue3Dxq871ji+oZ
# 7Rzf7Cor9kFvYGwGuKVfWB6VeC+6RYJjDNBBLrnW7gHdXoNYJdQx/+ulyMoRF2ss
# xag0uE/W4kOnw0qA7RD2HVkJ3psSY7CbFNtyMNDwAoRj/ZYbQ0I/4kRpQnxwyU8W
# 7Hf+BLEz9ZdJDe7qP+9y3ZOJr4lMGYJfM3nbfIz8s5cmlv5Zneay4aU3MOreps1z
# sZbjZ+qyVM+5EdoLR2dnhsQy/IzFjgrvoh0qnw61wXY/MZp0mlnSn2AajJSsr4Ig
# RFxzl3SKZH+KcKmCu/0Ncb4N+zA08aaIWwWMvmCSBhJThnAQF33Txa5C98VoiwID
# AQABo4ICAjCCAf4wHwYDVR0jBBgwFoAUaDfg67Y7+F8Rhvv+YXsIiGX0TkIwHQYD
# VR0OBBYEFKZl78N1QEe8qVkhT4fxy+OwreifMD0GA1UdIAQ2MDQwMgYFZ4EMAQMw
# KTAnBggrBgEFBQcCARYbaHR0cDovL3d3dy5kaWdpY2VydC5jb20vQ1BTMA4GA1Ud
# DwEB/wQEAwIHgDATBgNVHSUEDDAKBggrBgEFBQcDAzCBtQYDVR0fBIGtMIGqMFOg
# UaBPhk1odHRwOi8vY3JsMy5kaWdpY2VydC5jb20vRGlnaUNlcnRUcnVzdGVkRzRD
# b2RlU2lnbmluZ1JTQTQwOTZTSEEzODQyMDIxQ0ExLmNybDBToFGgT4ZNaHR0cDov
# L2NybDQuZGlnaWNlcnQuY29tL0RpZ2lDZXJ0VHJ1c3RlZEc0Q29kZVNpZ25pbmdS
# U0E0MDk2U0hBMzg0MjAyMUNBMS5jcmwwgZQGCCsGAQUFBwEBBIGHMIGEMCQGCCsG
# AQUFBzABhhhodHRwOi8vb2NzcC5kaWdpY2VydC5jb20wXAYIKwYBBQUHMAKGUGh0
# dHA6Ly9jYWNlcnRzLmRpZ2ljZXJ0LmNvbS9EaWdpQ2VydFRydXN0ZWRHNENvZGVT
# aWduaW5nUlNBNDA5NlNIQTM4NDIwMjFDQTEuY3J0MAkGA1UdEwQCMAAwDQYJKoZI
# hvcNAQELBQADggIBAKWi0LFjznVxoz1qgaxsbU4Jn9q7dyTretRqAtGopmSbVq2P
# Gi0PLuOunuvsZKy+Q0Ts55TkJhVagwMRSeSP9GVL0pMD21VEIwmEWIdXrKXfurch
# vnwAMEGj1D5p2qsOSOA4S3P6VVhqvg5t8lslaG1F47sKmMSrqyfuUD5pCTNtUCPZ
# 8G80y+GLtgGPYAyWLpZffwNPQkOw4ElkrYvlVDY27Ib5Jhpzf5I2UqGKvMVYk0Sm
# hSoN9zKrhEczmkJ7JC2DNslsk8r8ciORceaxqlSUJ5XmPVl9XfQ3ujdIbsxIjHmM
# KnDofjrpMgjIMEP2Y762vN9Xxm1GSYBTTc8Oc50YO+ovMnxEuML7k2AErYltqJQd
# yxLcCRrpjdo3xy1pKEgLpvEDbZ/e465hYEtUEvtQJVwYk+X0F5/TUTbBFvT/qYdM
# UXFOkaMTCp31FUwphTn6UgtjfsH6v9fbyoB6juYDx+XcEb/MWNu1B8U6XG3Mxpro
# Tjyw/0Nctbqd14FY4KeERMC1eSq4LsiPmHQFYXtxn0HqfQkQrNHGhZ4h/ey7WPdm
# Yakjr6p4rzYgZ/umgAqfk7TBswvylO8qAyMAgYQpNLJYwxikjju1XgcvmQP52StT
# /mZhrJEU+OcjA7DihMni2j7ULQki1wsfA2kM4dpuhYZEve9IRXToWkGw5HPnMYIa
# ODCCGjQCAQEwfTBpMQswCQYDVQQGEwJVUzEXMBUGA1UEChMORGlnaUNlcnQsIElu
# Yy4xQTA/BgNVBAMTOERpZ2lDZXJ0IFRydXN0ZWQgRzQgQ29kZSBTaWduaW5nIFJT
# QTQwOTYgU0hBMzg0IDIwMjEgQ0ExAhABhWIUL1x4k3ElXiC0ZHxIMA0GCWCGSAFl
# AwQCAQUAoIGIMBkGCSqGSIb3DQEJAzEMBgorBgEEAYI3AgEEMBwGCSqGSIb3DQEJ
# BTEPFw0yNjEyMTQwMTE0NTdaMBwGCisGAQQBgjcCAQsxDjAMBgorBgEEAYI3AgEV
# MC8GCSqGSIb3DQEJBDEiBCAQ01t2vTEEX7Nao+7wT0ZpugLaBBi+l7/BEWQ6YFDI
# 4TANBgkqhkiG9w0BAQEFAASCAYCSo62ADGqOlqxeqaO4Thha8PbaIccQkvAx5wk2
# 1ZKXHnev+SeGRcGkgdbDyF2ApVC35799r7wqV//DWjXPbYQdyaeFuC1+SD164iXp
# taGm15tBRnmKiilcUj3MwX3edhOTQcjZXY3Oq7pFS0qrUbrRScvqwwJlVAoeUAC2
# u9vezg2RLn5qvF675/ZY9WDiYuu2zGnN2nUcOwPR+Uj1iDYQj1r0iHyz12a9t0lY
# wCyCVEHWAbe7Szy3h4B/aSPfY+KjVnxRwo1HAgKRT6WasCGJav8FZZw1w9ri1crr
# oVs8qLccAV09O/BMpnRBn2tgUnsC/DUx4gIqpa8Hnkc7Hoar5rK2CSej7SsSk7D4
# Hm1M6Xj87Ip76CqJxewrYn7K9PC0ijLG/jYUGvdDH5U4bMGXdM5Yr2xLQ5kL3D0c
# 61CDnxIE7h0PwUwr/2yhNEvFGYxp3LRDAueeYwAbgfGo/ruUG/ZcyPdD61EyvN8i
# GkqojXwjWur51Xvvv288pm9YW5ehgheBMIIXfQYKKwYBBAGCNwMDATGCF20wghdp
# BgkqhkiG9w0BBwKgghdaMIIXVgIBAzEPMA0GCWCGSAFlAwQCAQUAMIGBBgsqhkiG
# 9w0BCRABBKByBHAwbgIBAQYJYIZIAYb9bAcBMDEwDQYJYIZIAWUDBAIBBQAEIHFk
# aGgc+C4WGHK+CnpX1BSajVw0K5CsAsxqpk2bEOdQAhA62WFuwN8pJhzSD8bi7g/q
# GA8yMDI2MTIxNDAxMTQ1OFoCCBc8v4LogJU3oIITOjCCBu0wggTVoAMCAQICEAhP
# 3DNPfkVO28MPj/mSGDUwDQYJKoZIhvcNAQELBQAwaTELMAkGA1UEBhMCVVMxFzAV
# BgNVBAoTDkRpZ2lDZXJ0LCBJbmMuMUEwPwYDVQQDEzhEaWdpQ2VydCBUcnVzdGVk
# IEc0IFRpbWVTdGFtcGluZyBSU0E0MDk2IFNIQTI1NiAyMDI1IENBMTAeFw0yNjA4
# MDUwMDAwMDBaFw0zNzExMDQyMzU5NTlaMGMxCzAJBgNVBAYTAlVTMRcwFQYDVQQK
# Ew5EaWdpQ2VydCwgSW5jLjE7MDkGA1UEAxMyRGlnaUNlcnQgU0hBMjU2IFJTQTQw
# OTYgVGltZXN0YW1wIFJlc3BvbmRlciAyMDI2IDEwggIiMA0GCSqGSIb3DQEBAQUA
# A4ICDwAwggIKAoICAQC2e6byyf7NSvjUm0xls/04xjD4fAkOkbnGQi7+Wpx81iYx
# fzViaxSIctuH3KSl5YEYpMuFgGsA31N2D9ATMbfZdw5uaAhuWevQKhDdZIB4Nnqc
# fpfpWQXJiQnDdAElETC+bhSEvNLGbA8DtwUpFMQ4yyYQSPqomT92osQAv6hBi47A
# TZS6JfVWe6XxhF4jJZ3iSAuf2Cros1czRSmWRHqMv9AfGZvp8ygYElhudpQjtcPp
# woOl6QrZJUyV3iINvN4cO05prGV0fkjG426xDr2d3z9lcSIHkdvGPdGUrXdxfVbg
# OUVcp2/8ISEzwKPW++Wa+E2ujI91EZtukGWDJ/xZ27k3oHKEXBRGfRTqjOU+jE3b
# a/5++JSE/7oNHnjs5mekExYN96LV/mxUbCKJb8pBNY4r3uD7hEmk/M81XhVgwDA7
# aMzYC3LZBg9WY5BMmbSay5ecmtJuXaB/0nKWmQmVZeqTVDgsmzHP5MQuhAJkiWNu
# C9MmCg9TZHXbJ2/yLVSov9p16UDTLtT0+aa1vN71fHeu1qMLlLNB3WOB/ADCxr3S
# /1hxI92Z6jKgEED/btwIvbfuXkNNhg8MtDg43c4tMZae9FvqMOt/9PvmAxF9TNIs
# IFB8G6yb36ZJZGUL8N/pL971DyLXcK6HM5PYnH5X+eVtczhCgHCVQCF6XDAlPQID
# AQABo4IBlTCCAZEwDAYDVR0TAQH/BAIwADAdBgNVHQ4EFgQUFMljijAu1Er7bpTz
# 5uNAfvXszeIwHwYDVR0jBBgwFoAU729TSunkBnx6yuKQVvYv1Ensy04wDgYDVR0P
# AQH/BAQDAgeAMBYGA1UdJQEB/wQMMAoGCCsGAQUFBwMIMIGVBggrBgEFBQcBAQSB
# iDCBhTAkBggrBgEFBQcwAYYYaHR0cDovL29jc3AuZGlnaWNlcnQuY29tMF0GCCsG
# AQUFBzAChlFodHRwOi8vY2FjZXJ0cy5kaWdpY2VydC5jb20vRGlnaUNlcnRUcnVz
# dGVkRzRUaW1lU3RhbXBpbmdSU0E0MDk2U0hBMjU2MjAyNUNBMS5jcnQwXwYDVR0f
# BFgwVjBUoFKgUIZOaHR0cDovL2NybDMuZGlnaWNlcnQuY29tL0RpZ2lDZXJ0VHJ1
# c3RlZEc0VGltZVN0YW1waW5nUlNBNDA5NlNIQTI1NjIwMjVDQTEuY3JsMCAGA1Ud
# IAQZMBcwCAYGZ4EMAQQCMAsGCWCGSAGG/WwHATANBgkqhkiG9w0BAQsFAAOCAgEA
# jcU6YR6dUgrfmawJgH59KECxa9Ji8sEi2g10CBDaMiqsaxWyW5cwlT/6ZF5sFzna
# zqVsoC85U9dqLOYqQwst+UQQoNlDHgKRLa3xoc+OReFreFhnTXSG0Vrd2E2CZqUf
# m+5a+He1MJ/h+tNLuA+0Zzhn/Fo+FDYAHWZHx4R79ZsfRFYe9UiXpXBDf6DkUo18
# 3Y38NYmR/XfDYf7YZ+oR9t3flbDwK+hgGMs0gNNp1w9Z2CyOyI5or/sSwomAuNQ0
# hWC9xoU4stD8aWsD7RkcmgVRs6vlIk3zPKQ+ylcheWkMlj+CoVRlFE55pv0ZWCaF
# t04lwP/rdGHE9qEVQZtyRE42ox7oNgC/r+Y4bSlZ3dw9K2x1xLtu6PkPKeLBFjzK
# igwfqm3Hm+k/+lnME8F5kPZTgiy2HLEHklpryqs6QHnPXrRNeIzkAMyylnRN8P0w
# mirS0WkU+ywpEWFZ4QNg+9xS43tTuW9x0eXh7NDc1P/sV+zWxHXKH8tFt1ncHdVz
# qrZaYPyYMLSn2TOXajveJW1L3joiQSPsWRGxkbDDW15jERFE4LvjnGu2O9zD1nLJ
# SMdlYZEikl4w2w+q4IN/R+TIe0H4ngCI1moJCTbevGH4punIxM1Uoi0nmX3ZK+Xb
# RT01uowE5ViXWHng0RgsmrX/EdYUo80r3TfMlkD0/YMwgga0MIIEnKADAgECAhAN
# x6xXBf8hmS5AQyIMOkmGMA0GCSqGSIb3DQEBCwUAMGIxCzAJBgNVBAYTAlVTMRUw
# EwYDVQQKEwxEaWdpQ2VydCBJbmMxGTAXBgNVBAsTEHd3dy5kaWdpY2VydC5jb20x
# ITAfBgNVBAMTGERpZ2lDZXJ0IFRydXN0ZWQgUm9vdCBHNDAeFw0yNTA1MDcwMDAw
# MDBaFw0zODAxMTQyMzU5NTlaMGkxCzAJBgNVBAYTAlVTMRcwFQYDVQQKEw5EaWdp
# Q2VydCwgSW5jLjFBMD8GA1UEAxM4RGlnaUNlcnQgVHJ1c3RlZCBHNCBUaW1lU3Rh
# bXBpbmcgUlNBNDA5NiBTSEEyNTYgMjAyNSBDQTEwggIiMA0GCSqGSIb3DQEBAQUA
# A4ICDwAwggIKAoICAQC0eDHTCphBcr48RsAcrHXbo0ZodLRRF51NrY0NlLWZloMs
# VO1DahGPNRcybEKq+RuwOnPhof6pvF4uGjwjqNjfEvUi6wuim5bap+0lgloM2zX4
# kftn5B1IpYzTqpyFQ/4Bt0mAxAHeHYNnQxqXmRinvuNgxVBdJkf77S2uPoCj7GH8
# BLuxBG5AvftBdsOECS1UkxBvMgEdgkFiDNYiOTx4OtiFcMSkqTtF2hfQz3zQSku2
# Ws3IfDReb6e3mmdglTcaarps0wjUjsZvkgFkriK9tUKJm/s80FiocSk1VYLZlDwF
# t+cVFBURJg6zMUjZa/zbCclF83bRVFLeGkuAhHiGPMvSGmhgaTzVyhYn4p0+8y9o
# HRaQT/aofEnS5xLrfxnGpTXiUOeSLsJygoLPp66bkDX1ZlAeSpQl92QOMeRxykvq
# 6gbylsXQskBBBnGy3tW/AMOMCZIVNSaz7BX8VtYGqLt9MmeOreGPRdtBx3yGOP+r
# x3rKWDEJlIqLXvJWnY0v5ydPpOjL6s36czwzsucuoKs7Yk/ehb//Wx+5kMqIMRvU
# BDx6z1ev+7psNOdgJMoiwOrUG2ZdSoQbU2rMkpLiQ6bGRinZbI4OLu9BMIFm1UUl
# 9VnePs6BaaeEWvjJSjNm2qA+sdFUeEY0qVjPKOWug/G6X5uAiynM7Bu2ayBjUwID
# AQABo4IBXTCCAVkwEgYDVR0TAQH/BAgwBgEB/wIBADAdBgNVHQ4EFgQU729TSunk
# Bnx6yuKQVvYv1Ensy04wHwYDVR0jBBgwFoAU7NfjgtJxXWRM3y5nP+e6mK4cD08w
# DgYDVR0PAQH/BAQDAgGGMBMGA1UdJQQMMAoGCCsGAQUFBwMIMHcGCCsGAQUFBwEB
# BGswaTAkBggrBgEFBQcwAYYYaHR0cDovL29jc3AuZGlnaWNlcnQuY29tMEEGCCsG
# AQUFBzAChjVodHRwOi8vY2FjZXJ0cy5kaWdpY2VydC5jb20vRGlnaUNlcnRUcnVz
# dGVkUm9vdEc0LmNydDBDBgNVHR8EPDA6MDigNqA0hjJodHRwOi8vY3JsMy5kaWdp
# Y2VydC5jb20vRGlnaUNlcnRUcnVzdGVkUm9vdEc0LmNybDAgBgNVHSAEGTAXMAgG
# BmeBDAEEAjALBglghkgBhv1sBwEwDQYJKoZIhvcNAQELBQADggIBABfO+xaAHP4H
# PRF2cTC9vgvItTSmf83Qh8WIGjB/T8ObXAZz8OjuhUxjaaFdleMM0lBryPTQM2qE
# JPe36zwbSI/mS83afsl3YTj+IQhQE7jU/kXjjytJgnn0hvrV6hqWGd3rLAUt6vJy
# 9lMDPjTLxLgXf9r5nWMQwr8Myb9rEVKChHyfpzee5kH0F8HABBgr0UdqirZ7bowe
# 9Vj2AIMD8liyrukZ2iA/wdG2th9y1IsA0QF8dTXqvcnTmpfeQh35k5zOCPmSNq1U
# H410ANVko43+Cdmu4y81hjajV/gxdEkMx1NKU4uHQcKfZxAvBAKqMVuqte69M9J6
# A47OvgRaPs+2ykgcGV00TYr2Lr3ty9qIijanrUR3anzEwlvzZiiyfTPjLbnFRsjs
# Yg39OlV8cipDoq7+qNNjqFzeGxcytL5TTLL4ZaoBdqbhOhZ3ZRDUphPvSRmMThi0
# vw9vODRzW6AxnJll38F0cuJG7uEBYTptMSbhdhGQDpOXgpIUsWTjd6xpR6oaQf/D
# Jbg3s6KCLPAlZ66RzIg9sC+NJpud/v4+7RWsWCiKi9EOLLHfMR2ZyJ/+xhCx9yHb
# xtl5TPau1j/1MIDpMPx0LckTetiSuEtQvLsNz3Qbp7wGWqbIiOWCnb5WqxL3/BAP
# vIXKUjPSxyZsq8WhbaM2tszWkPZPubdcMIIFjTCCBHWgAwIBAgIQDpsYjvnQLefv
# 21DiCEAYWjANBgkqhkiG9w0BAQwFADBlMQswCQYDVQQGEwJVUzEVMBMGA1UEChMM
# RGlnaUNlcnQgSW5jMRkwFwYDVQQLExB3d3cuZGlnaWNlcnQuY29tMSQwIgYDVQQD
# ExtEaWdpQ2VydCBBc3N1cmVkIElEIFJvb3QgQ0EwHhcNMjIwODAxMDAwMDAwWhcN
# MzExMTA5MjM1OTU5WjBiMQswCQYDVQQGEwJVUzEVMBMGA1UEChMMRGlnaUNlcnQg
# SW5jMRkwFwYDVQQLExB3d3cuZGlnaWNlcnQuY29tMSEwHwYDVQQDExhEaWdpQ2Vy
# dCBUcnVzdGVkIFJvb3QgRzQwggIiMA0GCSqGSIb3DQEBAQUAA4ICDwAwggIKAoIC
# AQC/5pBzaN675F1KPDAiMGkz7MKnJS7JIT3yithZwuEppz1Yq3aaza57G4QNxDAf
# 8xukOBbrVsaXbR2rsnnyyhHS5F/WBTxSD1Ifxp4VpX6+n6lXFllVcq9ok3DCsrp1
# mWpzMpTREEQQLt+C8weE5nQ7bXHiLQwb7iDVySAdYyktzuxeTsiT+CFhmzTrBcZe
# 7FsavOvJz82sNEBfsXpm7nfISKhmV1efVFiODCu3T6cw2Vbuyntd463JT17lNecx
# y9qTXtyOj4DatpGYQJB5w3jHtrHEtWoYOAMQjdjUN6QuBX2I9YI+EJFwq1WCQTLX
# 2wRzKm6RAXwhTNS8rhsDdV14Ztk6MUSaM0C/CNdaSaTC5qmgZ92kJ7yhTzm1EVgX
# 9yRcRo9k98FpiHaYdj1ZXUJ2h4mXaXpI8OCiEhtmmnTK3kse5w5jrubU75KSOp49
# 3ADkRSWJtppEGSt+wJS00mFt6zPZxd9LBADMfRyVw4/3IbKyEbe7f/LVjHAsQWCq
# sWMYRJUadmJ+9oCw++hkpjPRiQfhvbfmQ6QYuKZ3AeEPlAwhHbJUKSWJbOUOUlFH
# dL4mrLZBdd56rF+NP8m800ERElvlEFDrMcXKchYiCd98THU/Y+whX8QgUWtvsauG
# i0/C1kVfnSD8oR7FwI+isX4KJpn15GkvmB0t9dmpsh3lGwIDAQABo4IBOjCCATYw
# DwYDVR0TAQH/BAUwAwEB/zAdBgNVHQ4EFgQU7NfjgtJxXWRM3y5nP+e6mK4cD08w
# HwYDVR0jBBgwFoAUReuir/SSy4IxLVGLp6chnfNtyA8wDgYDVR0PAQH/BAQDAgGG
# MHkGCCsGAQUFBwEBBG0wazAkBggrBgEFBQcwAYYYaHR0cDovL29jc3AuZGlnaWNl
# cnQuY29tMEMGCCsGAQUFBzAChjdodHRwOi8vY2FjZXJ0cy5kaWdpY2VydC5jb20v
# RGlnaUNlcnRBc3N1cmVkSURSb290Q0EuY3J0MEUGA1UdHwQ+MDwwOqA4oDaGNGh0
# dHA6Ly9jcmwzLmRpZ2ljZXJ0LmNvbS9EaWdpQ2VydEFzc3VyZWRJRFJvb3RDQS5j
# cmwwEQYDVR0gBAowCDAGBgRVHSAAMA0GCSqGSIb3DQEBDAUAA4IBAQBwoL9DXFXn
# OF+go3QbPbYW1/e/Vwe9mqyhhyzshV6pGrsi+IcaaVQi7aSId229GhT0E0p6Ly23
# OO/0/4C5+KH38nLeJLxSA8hO0Cre+i1Wz/n096wwepqLsl7Uz9FDRJtDIeuWcqFI
# tJnLnU+nBgMTdydE1Od/6Fmo8L8vC6bp8jQ87PcDx4eo0kxAGTVGamlUsLihVo7s
# pNU96LHc/RzY9HdaXFSMb++hUD38dglohJ9vytsgjTVgHAIDyyCwrFigDkBjxZgi
# wbJZ9VVrzyerbHbObyMt9H5xaiNrIv8SuFQtJ37YOtnwtoeW/VvRXKwYw02fc7cB
# qZ9Xql4o4rmUMYIDfDCCA3gCAQEwfTBpMQswCQYDVQQGEwJVUzEXMBUGA1UEChMO
# RGlnaUNlcnQsIEluYy4xQTA/BgNVBAMTOERpZ2lDZXJ0IFRydXN0ZWQgRzQgVGlt
# ZVN0YW1waW5nIFJTQTQwOTYgU0hBMjU2IDIwMjUgQ0ExAhAIT9wzT35FTtvDD4/5
# khg1MA0GCWCGSAFlAwQCAQUAoIHRMBoGCSqGSIb3DQEJAzENBgsqhkiG9w0BCRAB
# BDAcBgkqhkiG9w0BCQUxDxcNMjYxMjE0MDExNDU4WjArBgsqhkiG9w0BCRACDDEc
# MBowGDAWBBRR2avaA0lz2E9CZqykgkjms2nEOTAvBgkqhkiG9w0BCQQxIgQgAtXh
# QVTw9SccbCL5C225uVbGMPUDyP2jXuEQt9vg8pAwNwYLKoZIhvcNAQkQAi8xKDAm
# MCQwIgQgLaCdp/QTH5/nLbbF5unJZWdVrwQ/HqdCzA0hIOFB6/wwDQYJKoZIhvcN
# AQEBBQAEggIAi3e/DAiIHxIWx333t2cVYUQlolyOfKn6iN56Wac1v/MHPoKvZ2s4
# Wu7tn+ZEse3HccXRm55bhISkqNYOjTqqY48zHiWh+LP0PaLDPSWTetQQ5FK83wZV
# dRMRtGCU+37IA5RWwcskBxcjxXSA9C11ojILIhJ/U0EmNpbDdPAbLgZx0NoLs36d
# E8WAokrKWPn5BGwbAuAnCOtmcDBWluhM9iFXcfOuSoqBmCst3FdttI50TwAuNilV
# z7oxxY6HkEMK0GYaK5QvyR/QY+NMN3FhMZpolMR01Y+tOMD6xGBKxuGBLKfwDlnl
# KhmvX+G9r9jnXCUgSX9UQH2cZimoHSqStg4m86v1l9cYvihIX2irn/DTqF7r2ttn
# ziXh+wpOBURzc+99WvXvz+ZnjEoSSAVR/jc1h/IvUyRbIrE8OrfyGShlxrUWDBWP
# r8M0Mdv5ufIOuNGo7ln0dXInNDR1g+dn+rMHnZAgd2DTmBWgGsPtaLEk9l8t+Y4S
# el/0vm3wESofLRSlFN3S9pnm3OMvB1KGR5Wy3WK/GFOjFzKjr4a+geE9d4wiGwna
# E9z7nykCVC3pup9HvvijMSOnjso9qEIDAArzBhelgta2tZh9vukMtXECuGPUtbeO
# A7c/BsPd290b77YnTECfwXaJM8Jy5CYE80jZsMpVIW+OeLb+JN554X8=
# SIG # End signature block
