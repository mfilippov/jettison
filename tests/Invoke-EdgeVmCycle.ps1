#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('OpenUninstallSettings', 'RestoreBrowser')][string]$Action,
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$MsiPath,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$Sha256
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Administrator required.' }
if (-not (Get-Service -Name 'QEMU-GA' -ErrorAction SilentlyContinue) -and -not (Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue)) { throw 'Guest guard failed: qemu-ga not present.' }
if ([Environment]::UserName -ne 'tester') { throw "Guest guard failed: user must be 'tester'." }
$arch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
if ($arch -notin @('ARM64', 'AMD64')) { throw "Unsupported architecture: $arch" }

function Assert-NoReparse([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if ($full -notmatch '^[A-Za-z]:\\') { throw "Refusing non-local path: $Path" }
    $cur = $full.Substring(0, 2)
    foreach ($seg in ($full.Substring(3).TrimEnd('\') -split '\\' | Where-Object { $_ })) {
        $cur = "$cur\$seg"
        $item = Get-Item -LiteralPath $cur -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Reparse point refused: $cur" }
    }
}

function Assert-Signed([string]$Path, [string[]]$AllowedCN = @('Microsoft Corporation')) {
    Assert-NoReparse $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing file: $Path" }
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate) { throw "Invalid signature ($($sig.Status)): $Path" }
    $cn = $sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if (-not $cn -or ($AllowedCN -cnotcontains $cn) -or ($sig.SignerCertificate.Subject -cnotmatch "(?:^|,\s*)CN=(?:`"$([regex]::Escape($cn))`"|$([regex]::Escape($cn)))(?:,|$)")) {
        throw "Unexpected signer CN '$cn' ($($sig.SignerCertificate.Subject)): $Path"
    }
}

function Get-WebView2Exe {
    $root = Join-Path ${env:ProgramFiles(x86)} 'Microsoft\EdgeWebView\Application'
    Assert-NoReparse $root
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "WebView2 folder missing: $root" }
    $hits = @(Get-ChildItem -LiteralPath $root -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'msedgewebview2.exe' } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
    if ($hits.Count -eq 0) { throw "No versioned msedgewebview2.exe under $root" }
    Assert-Signed $hits[0]
    return $hits[0]
}

$msiFull = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($MsiPath)
Assert-Signed $msiFull
$actualHash = (Get-FileHash -LiteralPath $msiFull -Algorithm SHA256).Hash
if ($actualHash -ine $Sha256) { throw "MSI SHA-256 mismatch: expected $Sha256, got $actualHash" }

$wvBefore = Get-WebView2Exe
$edgeApp = Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application'
$msedge = Join-Path $edgeApp 'msedge.exe'
$exitCode = $null; $ver = $null; $status = $null
Assert-NoReparse $msedge

if ($Action -eq 'OpenUninstallSettings') {
    if (-not (Test-Path -LiteralPath $msedge)) { $status = 'AlreadyAbsent' } else {
        Assert-Signed $msedge
        $ver = ([string](Get-Item -LiteralPath $msedge).VersionInfo.ProductVersion).Trim()
        # On build 26300 even the EEA guest rejects a direct setup.exe invocation (532).
        # Settings owns eligibility and confirmation. Verify removal separately after reboot.
        Start-Process 'ms-settings:appsfeatures'
        $status = 'SettingsOpened'
    }
} elseif (Test-Path -LiteralPath $msedge) {
    Assert-Signed $msedge
    $ver = ([string](Get-Item -LiteralPath $msedge).VersionInfo.ProductVersion).Trim()
    $status = 'AlreadyPresent'
} else {
    $msiexec = Join-Path $env:SystemRoot 'System32\msiexec.exe'
    Assert-Signed $msiexec @('Microsoft Windows', 'Microsoft Corporation')
    $exitCode = (Start-Process -FilePath $msiexec -ArgumentList @('/i', "`"$msiFull`"", '/qn', '/norestart') -Wait -PassThru -NoNewWindow).ExitCode
    if ($exitCode -notin @(0, 3010)) { throw "msiexec failed with exit code $exitCode." }
    Assert-Signed $msedge
    $ver = ([string](Get-Item -LiteralPath $msedge).VersionInfo.ProductVersion).Trim()
    $status = 'Restored'
}

$wvAfter = Get-WebView2Exe
[pscustomobject]@{ Action = $Action; Status = $status; Architecture = $arch; ExitCode = $exitCode; EdgePresent = [bool](Test-Path -LiteralPath $msedge -PathType Leaf); EdgeVersion = $ver; MsiSha256 = $actualHash; WebView2Before = $wvBefore; WebView2After = $wvAfter }
