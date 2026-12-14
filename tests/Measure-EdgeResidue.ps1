#Requires -Version 5.1
#Requires -RunAsAdministrator
# Read-only guest probe. Folder totals are logical sizes. EdgeCore and EdgeWebView
# can share NTFS hard links, so these totals cannot be added to estimate free space.
$ErrorActionPreference = 'Stop'
$gaProc = Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue
$gaSvc = Get-Service -Name 'QEMU-GA' -ErrorAction SilentlyContinue
if (-not $gaProc -and (-not $gaSvc -or $gaSvc.Status -ne 'Running')) {
    throw 'qemu-ga is not active'
}

$rp = [System.IO.FileAttributes]::ReparsePoint

function Measure-Dir {
    param([string]$Path, [bool]$IncludeLevel1 = $false)
    if ([string]::IsNullOrEmpty($Path) -or -not [System.IO.Directory]::Exists($Path)) {
        $miss = [ordered]@{ Exists = $false; Reparse = $false; Files = 0; Dirs = 0; Bytes = [int64]0; Errors = 0 }
        if ($IncludeLevel1) { $miss['Children'] = [pscustomobject][ordered]@{} }
        return [pscustomobject]$miss
    }
    $root = [System.IO.DirectoryInfo]::new($Path)
    if (($root.Attributes -band $rp) -ne 0) {
        $rep = [ordered]@{ Exists = $true; Reparse = $true; Files = 0; Dirs = 0; Bytes = [int64]0; Errors = 0 }
        if ($IncludeLevel1) { $rep['Children'] = [pscustomobject][ordered]@{} }
        return [pscustomobject]$rep
    }
    $walk = {
        param([System.IO.DirectoryInfo]$Start)
        $files = 0; $dirs = 0; [int64]$bytes = 0; $errs = 0
        $stack = [System.Collections.Generic.Stack[System.IO.DirectoryInfo]]::new()
        $stack.Push($Start)
        while ($stack.Count -gt 0) {
            $cur = $stack.Pop()
            try {
                foreach ($f in $cur.EnumerateFiles()) {
                    if (($f.Attributes -band $rp) -eq 0) { $files++; $bytes += $f.Length }
                }
            } catch { $errs++ }
            try {
                foreach ($d in $cur.EnumerateDirectories()) {
                    if (($d.Attributes -band $rp) -eq 0) { $dirs++; $stack.Push($d) }
                }
            } catch { $errs++ }
        }
        [pscustomobject][ordered]@{ Files = $files; Dirs = $dirs; Bytes = $bytes; Errors = $errs }
    }
    $tot = & $walk $root
    $out = [ordered]@{ Exists = $true; Reparse = $false; Files = $tot.Files; Dirs = $tot.Dirs; Bytes = $tot.Bytes; Errors = $tot.Errors }
    if ($IncludeLevel1) {
        $children = [ordered]@{}
        try {
            foreach ($cd in ($root.EnumerateDirectories() | Sort-Object Name)) {
                if (($cd.Attributes -band $rp) -ne 0) {
                    $children[$cd.Name] = [pscustomobject][ordered]@{ Reparse = $true; Files = 0; Dirs = 0; Bytes = [int64]0; Errors = 0 }
                } else {
                    $m = & $walk $cd
                    $children[$cd.Name] = [pscustomobject][ordered]@{ Reparse = $false; Files = $m.Files; Dirs = $m.Dirs; Bytes = $m.Bytes; Errors = $m.Errors }
                }
            }
        } catch { $out.Errors++ }
        $out['Children'] = [pscustomobject]$children
    }
    [pscustomobject]$out
}

function Get-EdgeShortcuts {
    param([string]$Path, [bool]$Recurse = $false)
    $names = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrEmpty($Path) -and [System.IO.Directory]::Exists($Path)) {
        $root = [System.IO.DirectoryInfo]::new($Path)
        if (($root.Attributes -band $rp) -eq 0) {
            $stack = [System.Collections.Generic.Stack[System.IO.DirectoryInfo]]::new()
            $stack.Push($root)
            while ($stack.Count -gt 0) {
                $cur = $stack.Pop()
                try {
                    foreach ($f in $cur.EnumerateFiles('*.lnk')) {
                        if (($f.Attributes -band $rp) -eq 0 -and $f.Name -like '*Edge*') { $names.Add($f.Name) }
                    }
                } catch {}
                if ($Recurse) {
                    try {
                        foreach ($d in $cur.EnumerateDirectories()) {
                            if (($d.Attributes -band $rp) -eq 0) { $stack.Push($d) }
                        }
                    } catch {}
                }
            }
        }
    }
    $sorted = @($names | Sort-Object)
    [pscustomobject][ordered]@{ Present = ($sorted.Count -gt 0); Names = $sorted }
}

function Get-EdgeRegValues {
    param([string]$RegPath)
    $hits = [System.Collections.Generic.List[string]]::new()
    $key = Get-Item -LiteralPath $RegPath -ErrorAction SilentlyContinue
    if ($null -ne $key) {
        try {
            foreach ($n in $key.GetValueNames()) {
                $v = $key.GetValue($n, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                if ($n -match 'edge' -or ($v -is [string] -and $v -match 'msedge')) { $hits.Add($n) }
            }
        } finally { $key.Close() }
    }
    @($hits | Sort-Object)
}

$pf64 = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$roots = [ordered]@{
    PF64         = $pf64
    PF86         = ${env:ProgramFiles(x86)}
    LocalAppData = $env:LOCALAPPDATA
    ProgramData  = $env:ProgramData
    DefaultLocal = Join-Path "$env:SystemDrive\" 'Users\Default\AppData\Local'
}
$knownNames = @('Edge', 'EdgeCore', 'EdgeWebView', 'EdgeUpdate', 'EdgeTemp', 'EdgeUpdateStore', 'EdgeUpdateDownload', 'Edge SxS', 'OneDrive')

$folders = [ordered]@{}
foreach ($re in $roots.GetEnumerator()) {
    $rk = $re.Key; $rpRoot = $re.Value
    $msDir = if ($rpRoot) { Join-Path $rpRoot 'Microsoft' } else { $null }
    foreach ($kn in $knownNames) {
        $target = if ($msDir) { Join-Path $msDir $kn } else { $null }
        $folders["$rk\$kn"] = Measure-Dir -Path $target -IncludeLevel1 ($kn -eq 'Edge')
    }
    if ($rk -in @('PF64', 'PF86', 'ProgramData')) {
        $odTarget = if ($rpRoot) { Join-Path $rpRoot 'Microsoft OneDrive' } else { $null }
        $folders["$rk\Microsoft OneDrive"] = Measure-Dir -Path $odTarget -IncludeLevel1 $false
    }
}

$taskbarPath = if ($env:APPDATA) { Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar' } else { $null }
$shortcuts = [pscustomobject][ordered]@{
    UserDesktop   = Get-EdgeShortcuts -Path ([Environment]::GetFolderPath('DesktopDirectory')) -Recurse $false
    PublicDesktop = Get-EdgeShortcuts -Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) -Recurse $false
    UserStart     = Get-EdgeShortcuts -Path ([Environment]::GetFolderPath('StartMenu')) -Recurse $true
    MachineStart  = Get-EdgeShortcuts -Path ([Environment]::GetFolderPath('CommonStartMenu')) -Recurse $true
    TaskbarPins   = Get-EdgeShortcuts -Path $taskbarPath -Recurse $false
}

$startup = [pscustomobject][ordered]@{
    HKLM_Run               = Get-EdgeRegValues 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
    HKLM_WOW64_Run         = Get-EdgeRegValues 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run'
    HKCU_Run               = Get-EdgeRegValues 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
    HKLM_StartupApproved   = Get-EdgeRegValues 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
    HKLM_StartupApproved32 = Get-EdgeRegValues 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32'
    HKCU_StartupApproved   = Get-EdgeRegValues 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
}

$appxEdge = try { @(Get-AppxPackage -AllUsers -Name '*Edge*' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name -Unique | Sort-Object) } catch { @() }
$appxEdgeProv = try { @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*Edge*' } | Select-Object -ExpandProperty DisplayName -Unique | Sort-Object) } catch { @() }

$edgeSvcs = @(Get-CimInstance -ClassName Win32_Service -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like '*edge*' -or $_.DisplayName -like '*edge*' } |
    Sort-Object Name |
    ForEach-Object { [pscustomobject][ordered]@{ Name = $_.Name; StartMode = $_.StartMode; State = $_.State } })

$edgeTasks = @(Get-ScheduledTask -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -like '*Edge*' -or $_.TaskPath -like '*Edge*' } |
    Sort-Object TaskPath, TaskName |
    ForEach-Object { [pscustomobject][ordered]@{ Name = $_.TaskName; Path = $_.TaskPath; State = $_.State.ToString() } })

$wvExes = [System.Collections.Generic.List[object]]::new()
foreach ($rk in @('PF86', 'PF64', 'LocalAppData')) {
    $rpRoot = $roots[$rk]
    if ([string]::IsNullOrEmpty($rpRoot)) { continue }
    foreach ($sub in @('EdgeWebView\Application', 'EdgeCore')) {
        $base = Join-Path (Join-Path $rpRoot 'Microsoft') $sub
        if (-not [System.IO.Directory]::Exists($base)) { continue }
        $bi = [System.IO.DirectoryInfo]::new($base)
        if (($bi.Attributes -band $rp) -ne 0) { continue }
        try {
            foreach ($vd in ($bi.EnumerateDirectories() | Sort-Object Name)) {
                if (($vd.Attributes -band $rp) -ne 0) { continue }
                $exe = Join-Path $vd.FullName 'msedgewebview2.exe'
                if ([System.IO.File]::Exists($exe)) {
                    $fi = [System.IO.FileInfo]::new($exe)
                    if (($fi.Attributes -band $rp) -eq 0) {
                        $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
                        $wvExes.Add([pscustomobject][ordered]@{
                            Root = $rk; Folder = $sub; Dir = $vd.Name
                            FileVersion = $vi.FileVersion; ProductVersion = $vi.ProductVersion
                        })
                    }
                }
            }
        } catch {}
    }
}
$wvGuid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
$wvReg = [ordered]@{}
foreach ($re in ([ordered]@{
    HKLM64 = "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$wvGuid"
    HKLM32 = "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$wvGuid"
    HKCU   = "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$wvGuid"
}).GetEnumerator()) {
    $wvReg[$re.Key] = (Get-ItemProperty -LiteralPath $re.Value -Name 'pv' -ErrorAction SilentlyContinue).pv
}

$storePkg = try { Get-AppxPackage -AllUsers -Name 'Microsoft.WindowsStore' -ErrorAction SilentlyContinue | Select-Object -First 1 } catch { $null }
$storeProv = try { [bool](Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq 'Microsoft.WindowsStore' }) } catch { $false }
$storeSvc = Get-CimInstance -ClassName Win32_Service -Filter "Name='InstallService'" -ErrorAction SilentlyContinue

[pscustomobject][ordered]@{
    TimestampUtc = [DateTime]::UtcNow.ToString('o')
    QemuGaActive = $true
    Folders      = [pscustomobject]$folders
    Shortcuts    = $shortcuts
    StartupReg   = $startup
    AppxEdge     = [pscustomobject][ordered]@{ Installed = $appxEdge; Provisioned = $appxEdgeProv }
    Services     = $edgeSvcs
    Tasks        = $edgeTasks
    WebView2     = [pscustomobject][ordered]@{ Present = ($wvExes.Count -gt 0); Exes = @($wvExes); RegVersions = [pscustomobject]$wvReg }
    Store        = [pscustomobject][ordered]@{
        Installed      = ($null -ne $storePkg)
        Version        = if ($storePkg) { $storePkg.Version.ToString() } else { $null }
        PackageStatus  = if ($storePkg) { $storePkg.Status.ToString() } else { $null }
        Provisioned    = $storeProv
        InstallService = [pscustomobject][ordered]@{
            Present   = ($null -ne $storeSvc)
            StartMode = if ($storeSvc) { $storeSvc.StartMode } else { $null }
            State     = if ($storeSvc) { $storeSvc.State } else { $null }
        }
    }
}
