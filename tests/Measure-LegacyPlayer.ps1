#Requires -Version 5.1
# Read-only check in a disposable guest. Directory sizes are logical bytes, not reclaimable space.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$arch = [string]$env:PROCESSOR_ARCHITECTURE
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$user = ($id.Name -split '\\')[-1]
$isAdmin = ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or [Environment]::OSVersion.Version.Build -lt 22000) { throw 'Windows 11 required.' }
if (-not [Environment]::Is64BitProcess -or $arch -notin @('ARM64', 'AMD64')) { throw "Native ARM64/AMD64 required (got '$arch')." }
if ($user -ne 'tester') { throw "User 'tester' required (got '$user')." }
if (-not $isAdmin) { throw 'Elevated session required.' }
if (@(Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue).Count -eq 0) { throw 'qemu-ga process required.' }
$pf64 = $env:ProgramFiles; $pf86 = ${env:ProgramFiles(x86)}
if ([string]::IsNullOrWhiteSpace($pf64) -or [string]::IsNullOrWhiteSpace($pf86)) { throw 'Program Files paths unavailable.' }

if (-not ('LegacyPlayerProbeNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class LegacyPlayerProbeNative {
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint SetThreadExecutionState(uint esFlags);
    [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFStartup(uint version, uint dwFlags);
    [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFShutdown();
}
'@
}

function Measure-PlayerDirectory([string]$Path) {
    if (-not [IO.Directory]::Exists($Path)) { return [pscustomobject][ordered]@{ Exists = $false; IsReparsePoint = $false; Files = 0; Directories = 0; LogicalBytes = [int64]0; SkippedReparse = 0 } }
    $root = [IO.DirectoryInfo]::new($Path)
    if (($root.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return [pscustomobject][ordered]@{ Exists = $true; IsReparsePoint = $true; Files = 0; Directories = 0; LogicalBytes = [int64]0; SkippedReparse = 1 } }
    $files = 0; $dirs = 0; $bytes = [int64]0; $skipped = 0
    $stack = [System.Collections.Generic.Stack[System.IO.DirectoryInfo]]::new()
    $stack.Push($root)
    while ($stack.Count -gt 0) {
        $cur = $stack.Pop()
        foreach ($e in $cur.EnumerateFileSystemInfos()) {
            if (($e.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $skipped++; continue }
            if ($e -is [IO.DirectoryInfo]) { $dirs++; $stack.Push($e) }
            elseif ($e -is [IO.FileInfo]) { $files++; $bytes += [int64]$e.Length }
        }
    }
    [pscustomobject][ordered]@{ Exists = $true; IsReparsePoint = $false; Files = $files; Directories = $dirs; LogicalBytes = $bytes; SkippedReparse = $skipped }
}

function Get-PlayerLibrary([string]$Dir, [string]$Name) {
    $p = Join-Path $Dir $Name
    if (-not [IO.File]::Exists($p)) { return [pscustomobject][ordered]@{ Exists = $false; FileVersion = $null; ProductVersion = $null } }
    $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($p)
    [pscustomobject][ordered]@{ Exists = $true; FileVersion = ('{0}.{1}.{2}.{3}' -f $v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart, $v.FilePrivatePart); ProductVersion = if ($v.ProductVersion) { $v.ProductVersion.Trim() } else { $null } }
}

$keepAwake = $false
try {
    $previousState = [LegacyPlayerProbeNative]::SetThreadExecutionState([uint32]2147483649)
    $keepAwake = $previousState -ne 0
    $caps = @(Get-WindowsCapability -Online | Where-Object { $_.Name -like 'Media.WindowsMediaPlayer*' } | Sort-Object Name | ForEach-Object { [pscustomobject][ordered]@{ Name = [string]$_.Name; State = [string]$_.State } })
    $available = @(Get-WindowsOptionalFeature -Online)
    $features = @('WindowsMediaPlayer', 'MediaPlayback' | ForEach-Object { $name = $_; $f = $available | Where-Object FeatureName -eq $name; [pscustomobject][ordered]@{ FeatureName = $_; State = if ($null -ne $f) { [string]$f.State } else { 'NotFound' } } })
    $winPkgs = @(Get-WindowsPackage -Online | Where-Object { [string]$_.PackageState -eq 'Installed' -and $_.PackageName -like '*MediaPlayer*' } | Sort-Object PackageName | ForEach-Object { [string]$_.PackageName })
    $appx = @(Get-AppxPackage -AllUsers)
    $appxMp = @($appx | Where-Object { $_.Name -like '*MediaPlayer*' } | ForEach-Object { [string]$_.Name } | Sort-Object -Unique)
    $codecs = @($appx | Where-Object { $_.Name -match '(Video|Image|Media|Audio)Extensions?$|Codec' } | ForEach-Object { [string]$_.Name } | Sort-Object -Unique)
    $zune = @($appx | Where-Object { $_.Name -eq 'Microsoft.ZuneMusic' } | Sort-Object Version, Architecture)
    $wmp64 = Join-Path $pf64 'Windows Media Player'; $wmp86 = Join-Path $pf86 'Windows Media Player'
    $d64 = Measure-PlayerDirectory $wmp64; $d86 = Measure-PlayerDirectory $wmp86
    $sys32 = [Environment]::SystemDirectory; $wow64 = [Environment]::GetFolderPath('SystemX86')
    $dlls = @('mfplat.dll', 'mf.dll', 'wmvcore.dll', 'wmp.dll' | ForEach-Object { [pscustomobject][ordered]@{ Name = $_; System32 = Get-PlayerLibrary $sys32 $_; SysWow64 = Get-PlayerLibrary $wow64 $_ } })
    $mf = [ordered]@{ Version = '0x00020070'; Flags = 0; StartupHResult = $null; StartupHResultHex = $null; Succeeded = $false; ShutdownCalled = $false; ShutdownHResult = $null; ShutdownHResultHex = $null; Error = $null }
    try {
        $hr = [LegacyPlayerProbeNative]::MFStartup([uint32]0x20070, [uint32]0)
        $mf.StartupHResult = $hr; $mf.StartupHResultHex = '0x{0:X8}' -f $hr
        if ($hr -ge 0) { $sh = [LegacyPlayerProbeNative]::MFShutdown(); $mf.ShutdownCalled = $true; $mf.ShutdownHResult = $sh; $mf.ShutdownHResultHex = '0x{0:X8}' -f $sh; $mf.Succeeded = ($sh -ge 0) }
    } catch {
        $ex = if ($_.Exception.InnerException) { $_.Exception.InnerException } else { $_.Exception }
        $mf.Error = $ex.GetType().Name
    }
    [pscustomobject][ordered]@{
        Architecture = $arch
        OsBuild = [Environment]::OSVersion.Version.Build
        Capabilities = $caps
        OptionalFeatures = $features
        InstalledMediaPlayerPackages = [pscustomobject][ordered]@{ WindowsPackages = $winPkgs; AppxPackages = $appxMp }
        WmplayerExe = [pscustomobject][ordered]@{ ProgramFiles = [IO.File]::Exists((Join-Path $wmp64 'wmplayer.exe')); ProgramFilesX86 = [IO.File]::Exists((Join-Path $wmp86 'wmplayer.exe')) }
        WmpDirectories = [pscustomobject][ordered]@{ ProgramFiles = $d64; ProgramFilesX86 = $d86; TotalFiles = ($d64.Files + $d86.Files); TotalDirectories = ($d64.Directories + $d86.Directories); TotalLogicalBytes = ($d64.LogicalBytes + $d86.LogicalBytes) }
        CoreMediaDlls = $dlls
        CodecAppxNames = $codecs
        ZuneMusic = [pscustomobject][ordered]@{ Installed = ($zune.Count -gt 0); Versions = @($zune | ForEach-Object { [string]$_.Version } | Sort-Object -Unique); PackageFullNames = @($zune | ForEach-Object { [string]$_.PackageFullName } | Sort-Object -Unique) }
        MediaFoundation = [pscustomobject]$mf
    }
} finally {
    if ($keepAwake) { [void][LegacyPlayerProbeNative]::SetThreadExecutionState($previousState) }
}
