#Requires -Version 5.1
# Disposable Jettison QEMU guest VM test script (tester on clean Windows 11).
# Guarded measurement and optional cleanup of ONLY:
#   C:\Users\tester\AppData\Local\Microsoft\Edge\User Data
# Read-only by default. -Apply permanently deletes this guest's entire browser profile,
# including any saved credentials, history and bookmarks. Use only on a clean test overlay.

[CmdletBinding()]
param(
    [switch]$Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Fixed literal paths (no path parameters allowed).
$ExpectedUserName          = 'tester'
$ExpectedProfilePath       = 'C:\Users\tester'
$ExpectedLocalAppDataPath  = 'C:\Users\tester\AppData\Local'
$ExpectedEdgeDirPath       = 'C:\Users\tester\AppData\Local\Microsoft\Edge'
$ExpectedTargetPath        = 'C:\Users\tester\AppData\Local\Microsoft\Edge\User Data'
$ExpectedCanonicalLocal    = '\\?\C:\Users\tester\AppData\Local'
$ExpectedCanonicalEdgeDir  = '\\?\C:\Users\tester\AppData\Local\Microsoft\Edge'
$ExpectedCanonicalTarget   = '\\?\C:\Users\tester\AppData\Local\Microsoft\Edge\User Data'

$AncestorChain = @(
    'C:\',
    'C:\Users',
    'C:\Users\tester',
    'C:\Users\tester\AppData',
    'C:\Users\tester\AppData\Local',
    'C:\Users\tester\AppData\Local\Microsoft',
    'C:\Users\tester\AppData\Local\Microsoft\Edge'
)

$EdgeBrowserExePaths = @(
    'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    'C:\Program Files\Microsoft\Edge\Application\msedge.exe',
    'C:\Users\tester\AppData\Local\Microsoft\Edge\Application\msedge.exe'
)

$WebView2AppRoots = @(
    'C:\Program Files (x86)\Microsoft\EdgeWebView\Application',
    'C:\Program Files\Microsoft\EdgeWebView\Application',
    'C:\Users\tester\AppData\Local\Microsoft\EdgeWebView\Application'
)

$BlockedProcessNames = @('msedge', 'setup', 'pwahelper')

$NativeHelperSource = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class JettisonVmPathNative
{
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint VOLUME_NAME_DOS = 0x0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    public static string GetFinalPath(string path)
    {
        using (SafeFileHandle handle = CreateFileW(
            path,
            0,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero))
        {
            if (handle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateFileW failed for: " + path);
            }

            StringBuilder buffer = new StringBuilder(512);
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, VOLUME_NAME_DOS);
            if (length == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetFinalPathNameByHandleW failed for: " + path);
            }

            if (length >= (uint)buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, VOLUME_NAME_DOS);
                if (length == 0 || length >= (uint)buffer.Capacity)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetFinalPathNameByHandleW retry failed for: " + path);
                }
            }

            return buffer.ToString(0, (int)length);
        }
    }
}
'@

if (-not ('JettisonVmPathNative' -as [type])) {
    Add-Type -TypeDefinition $NativeHelperSource -Language CSharp -ErrorAction Stop
}

function Test-PathEqual {
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$Left,

        [Parameter(Mandatory = $true)]
        [string]$Right
    )

    return [System.String]::Equals($Left, $Right, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-PathAttributesOrNull {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    try {
        return [System.IO.File]::GetAttributes($Path)
    }
    catch [System.IO.FileNotFoundException] {
        return $null
    }
    catch [System.IO.DirectoryNotFoundException] {
        return $null
    }
}

function Assert-RealDirectory {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $attrs = Get-PathAttributesOrNull -Path $Path
    if ($null -eq $attrs) {
        throw "Required directory does not exist: $Path"
    }
    if (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Reparse point rejected: $Path"
    }
    if (($attrs -band [System.IO.FileAttributes]::Directory) -eq 0) {
        throw "Expected directory but found non-directory: $Path"
    }
}

function Assert-QemuGuestAgentActive {
    $service = Get-Service -Name 'QEMU-GA' -ErrorAction SilentlyContinue
    if ($null -eq $service -or ([string]$service.Status -ne 'Running')) {
        throw 'QEMU-GA service is not running. Refusing to execute outside active QEMU guest.'
    }

    $processes = @(Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue)
    if ($processes.Count -lt 1) {
        throw 'qemu-ga process is not active. Refusing to execute outside active QEMU guest.'
    }
}

function Assert-TesterIdentity {
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    if ($null -eq $identity) {
        throw 'Unable to resolve current WindowsIdentity.'
    }
    if ($identity.IsSystem) {
        throw 'SYSTEM identity is forbidden; must run as local tester.'
    }

    $expectedFullName = "$($env:COMPUTERNAME)\$ExpectedUserName"
    if (-not (Test-PathEqual -Left $identity.Name -Right $expectedFullName)) {
        throw "Unexpected WindowsIdentity '$($identity.Name)'; expected '$expectedFullName'."
    }
    if (-not (Test-PathEqual -Left ([string]$env:USERNAME) -Right $ExpectedUserName)) {
        throw "Unexpected USERNAME '$($env:USERNAME)'; expected '$ExpectedUserName'."
    }
    if (-not (Test-PathEqual -Left ([System.Environment]::UserName) -Right $ExpectedUserName)) {
        throw "Unexpected Environment.UserName '$([System.Environment]::UserName)'; expected '$ExpectedUserName'."
    }
}

function Assert-ProfileAndCanonicalPaths {
    $drive = New-Object System.IO.DriveInfo('C')
    if ($drive.DriveType -ne [System.IO.DriveType]::Fixed) {
        throw "Drive C: is not a Fixed drive (actual: $($drive.DriveType))."
    }

    $envProfile = [string]$env:USERPROFILE
    $apiProfile = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::UserProfile)
    if (-not (Test-PathEqual -Left $envProfile -Right $ExpectedProfilePath) -or
        -not (Test-PathEqual -Left $apiProfile -Right $ExpectedProfilePath)) {
        throw "User profile path mismatch (env='$envProfile', api='$apiProfile', expected='$ExpectedProfilePath')."
    }

    $envLocal = [string]$env:LOCALAPPDATA
    $apiLocal = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData)
    if (-not (Test-PathEqual -Left $envLocal -Right $ExpectedLocalAppDataPath) -or
        -not (Test-PathEqual -Left $apiLocal -Right $ExpectedLocalAppDataPath)) {
        throw "LOCALAPPDATA path mismatch (env='$envLocal', api='$apiLocal', expected='$ExpectedLocalAppDataPath')."
    }

    foreach ($ancestor in $AncestorChain) {
        Assert-RealDirectory -Path $ancestor
    }

    $resolvedLocal = [JettisonVmPathNative]::GetFinalPath($ExpectedLocalAppDataPath)
    if (-not (Test-PathEqual -Left $resolvedLocal -Right $ExpectedCanonicalLocal)) {
        throw "Canonical LOCALAPPDATA mismatch (resolved='$resolvedLocal', expected='$ExpectedCanonicalLocal')."
    }

    $resolvedEdgeDir = [JettisonVmPathNative]::GetFinalPath($ExpectedEdgeDirPath)
    if (-not (Test-PathEqual -Left $resolvedEdgeDir -Right $ExpectedCanonicalEdgeDir)) {
        throw "Canonical Edge directory mismatch (resolved='$resolvedEdgeDir', expected='$ExpectedCanonicalEdgeDir')."
    }

    $fullTarget = [System.IO.Path]::GetFullPath($ExpectedTargetPath)
    $parentOfTarget = [System.IO.Path]::GetDirectoryName($fullTarget)
    $leafOfTarget = [System.IO.Path]::GetFileName($fullTarget)
    if (-not (Test-PathEqual -Left $fullTarget -Right $ExpectedTargetPath) -or
        -not (Test-PathEqual -Left $parentOfTarget -Right $ExpectedEdgeDirPath) -or
        -not (Test-PathEqual -Left $leafOfTarget -Right 'User Data')) {
        throw "Target path decomposition validation failed for '$ExpectedTargetPath'."
    }
}

function Assert-EdgeBrowserAbsent {
    foreach ($exePath in $EdgeBrowserExePaths) {
        $attrs = Get-PathAttributesOrNull -Path $exePath
        if ($null -ne $attrs) {
            throw "Edge stable browser executable still present: $exePath"
        }
    }
}

function Assert-EdgeUninstallEntriesAbsent {
    $uninstallSubPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
    $scopes = @(
        @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Registry64; Label = 'HKLM64' },
        @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Registry32; Label = 'HKLM32' },
        @{ Hive = [Microsoft.Win32.RegistryHive]::CurrentUser;  View = [Microsoft.Win32.RegistryView]::Registry64; Label = 'HKCU64' },
        @{ Hive = [Microsoft.Win32.RegistryHive]::CurrentUser;  View = [Microsoft.Win32.RegistryView]::Registry32; Label = 'HKCU32' }
    )

    foreach ($scope in $scopes) {
        $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey($scope.Hive, $scope.View)
        try {
            $uninstallKey = $baseKey.OpenSubKey($uninstallSubPath, $false)
            if ($null -eq $uninstallKey) {
                continue
            }
            try {
                foreach ($subKeyName in $uninstallKey.GetSubKeyNames()) {
                    if (Test-PathEqual -Left $subKeyName.Trim() -Right 'Microsoft Edge') {
                        throw "Uninstall entry still present: $($scope.Label)\$uninstallSubPath\$subKeyName"
                    }

                    $entryKey = $uninstallKey.OpenSubKey($subKeyName, $false)
                    if ($null -eq $entryKey) {
                        continue
                    }
                    try {
                        $displayName = $entryKey.GetValue('DisplayName')
                        if ($displayName -is [string] -and (Test-PathEqual -Left $displayName.Trim() -Right 'Microsoft Edge')) {
                            throw "Uninstall DisplayName 'Microsoft Edge' still present: $($scope.Label)\$uninstallSubPath\$subKeyName"
                        }
                    }
                    finally {
                        $entryKey.Dispose()
                    }
                }
            }
            finally {
                $uninstallKey.Dispose()
            }
        }
        finally {
            $baseKey.Dispose()
        }
    }
}

function Assert-WebView2Present {
    $foundExe = $null

    foreach ($appRoot in $WebView2AppRoots) {
        $rootAttrs = Get-PathAttributesOrNull -Path $appRoot
        if ($null -eq $rootAttrs) {
            continue
        }
        if (($rootAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            continue
        }
        if (($rootAttrs -band [System.IO.FileAttributes]::Directory) -eq 0) {
            continue
        }

        $rootInfo = New-Object System.IO.DirectoryInfo($appRoot)
        foreach ($subDir in $rootInfo.EnumerateDirectories()) {
            if (($subDir.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                continue
            }

            $candidateExe = [System.IO.Path]::Combine($subDir.FullName, 'msedgewebview2.exe')
            $exeAttrs = Get-PathAttributesOrNull -Path $candidateExe
            if ($null -ne $exeAttrs -and
                (($exeAttrs -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) -and
                (($exeAttrs -band [System.IO.FileAttributes]::Directory) -eq 0)) {
                $foundExe = $candidateExe
                break
            }
        }

        if ($null -ne $foundExe) {
            break
        }
    }

    if ($null -eq $foundExe) {
        throw 'WebView2 Runtime executable (msedgewebview2.exe) was not found.'
    }
}

function Assert-NoBlockedProcesses {
    $active = @(Get-Process -ErrorAction Stop | Where-Object { $BlockedProcessNames -contains $_.ProcessName })
    if ($active.Count -gt 0) {
        $details = ($active | ForEach-Object { "$($_.ProcessName)(PID=$($_.Id))" }) -join ', '
        throw "Blocked process(es) currently running: $details"
    }
}

function Test-DirectoryIsEmpty {
    param(
        [Parameter(Mandatory = $true)]
        [System.IO.DirectoryInfo]$Directory
    )

    $enumerator = $Directory.EnumerateFileSystemInfos().GetEnumerator()
    try {
        return (-not $enumerator.MoveNext())
    }
    finally {
        $enumerator.Dispose()
    }
}

function Assert-ValidatedTargetDirectory {
    Assert-RealDirectory -Path $ExpectedTargetPath

    $resolvedTarget = [JettisonVmPathNative]::GetFinalPath($ExpectedTargetPath)
    if (-not (Test-PathEqual -Left $resolvedTarget -Right $ExpectedCanonicalTarget)) {
        throw "Canonical target mismatch (resolved='$resolvedTarget', expected='$ExpectedCanonicalTarget')."
    }

    $normalizedResolved = $resolvedTarget.Substring(4)
    $resolvedParent = [System.IO.Path]::GetDirectoryName($normalizedResolved)
    $resolvedLeaf = [System.IO.Path]::GetFileName($normalizedResolved)
    if (-not (Test-PathEqual -Left $resolvedParent -Right $ExpectedEdgeDirPath) -or
        -not (Test-PathEqual -Left $resolvedLeaf -Right 'User Data')) {
        throw "Resolved target is not strictly under '$ExpectedEdgeDirPath': '$resolvedTarget'."
    }

    return $ExpectedTargetPath
}

function Measure-EdgeUserDataTree {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RootPath
    )

    $requiredPrefix = $RootPath + '\'
    $stack = New-Object 'System.Collections.Generic.Stack[string]'
    $stack.Push($RootPath)

    [long]$fileCount = 0
    [long]$logicalBytes = 0

    while ($stack.Count -gt 0) {
        $currentDirPath = $stack.Pop()
        Assert-RealDirectory -Path $currentDirPath

        $dirInfo = New-Object System.IO.DirectoryInfo($currentDirPath)
        foreach ($entry in $dirInfo.EnumerateFileSystemInfos()) {
            $entryAttrs = $entry.Attributes
            if (($entryAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse point rejected inside target: $($entry.FullName)"
            }

            if (-not $entry.FullName.StartsWith($requiredPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Entry escaped validated target boundary: $($entry.FullName)"
            }

            if (($entryAttrs -band [System.IO.FileAttributes]::Directory) -ne 0) {
                if (Test-PathEqual -Left $entry.Name -Right 'Web Applications') {
                    if (-not (Test-DirectoryIsEmpty -Directory ([System.IO.DirectoryInfo]$entry))) {
                        throw "Non-empty Web Applications folder rejected: $($entry.FullName)"
                    }
                }
                $stack.Push($entry.FullName)
            }
            else {
                $fileInfo = [System.IO.FileInfo]$entry
                $fileCount++
                $logicalBytes += $fileInfo.Length
            }
        }
    }

    return [pscustomobject]@{
        Files = $fileCount
        Bytes = $logicalBytes
    }
}

# Execute all mandatory safety guards before any inspection or cleanup.
Assert-QemuGuestAgentActive
Assert-TesterIdentity
Assert-ProfileAndCanonicalPaths
Assert-EdgeBrowserAbsent
Assert-EdgeUninstallEntriesAbsent
Assert-WebView2Present
Assert-NoBlockedProcesses

$targetAttrs = Get-PathAttributesOrNull -Path $ExpectedTargetPath
$beforeExists = $false
[long]$beforeFiles = 0
[long]$beforeBytes = 0
$validatedTarget = $null

if ($null -ne $targetAttrs) {
    $validatedTarget = Assert-ValidatedTargetDirectory
    $beforeExists = $true

    $metrics = Measure-EdgeUserDataTree -RootPath $validatedTarget
    $beforeFiles = $metrics.Files
    $beforeBytes = $metrics.Bytes
}

if ($Apply.IsPresent -and $beforeExists) {
    Assert-NoBlockedProcesses
    $validatedTarget = Assert-ValidatedTargetDirectory

    if (-not (Test-PathEqual -Left $validatedTarget -Right $ExpectedTargetPath)) {
        throw "Final target validation mismatch: '$validatedTarget'."
    }

    Remove-Item -LiteralPath $validatedTarget -Recurse -Force -ErrorAction Stop
}

$afterExists = ($null -ne (Get-PathAttributesOrNull -Path $ExpectedTargetPath))

[pscustomobject]@{
    Mode         = if ($Apply.IsPresent) { 'Apply' } else { 'ReadOnly' }
    Target       = $ExpectedTargetPath
    BeforeExists = $beforeExists
    BeforeFiles  = $beforeFiles
    BeforeBytes  = $beforeBytes
    AfterExists  = $afterExists
}
