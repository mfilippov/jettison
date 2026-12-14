<#
.SYNOPSIS
    Offline PowerShell 7 summary of cross-process COM-Perf activity from a guest ETL file.
.DESCRIPTION
    Reads an existing .etl file offline (no trace collection, no registry/system changes,
    no network or privilege setup) and writes two anonymized CSV files for independent
    validation of the guest COM audit:
    - <etl-name>-com-summary.csv with one row per (ServerPid, ServerGeneration, ServerImage).
    - <etl-name>-com-interfaces.csv with one row per
      (ServerPid, ServerGeneration, ServerImage, Iid, CallerPid, CallerGeneration, CallerImage).
    Output contains only PIDs, PID generations, image basenames, IIDs, counts, and
    missing-mapping indicators (no registry accesses, usernames, local/full paths, or
    command lines).
.PARAMETER Path
    Path to an existing guest .etl trace file.
.PARAMETER OutDir
    Directory where <etl-name>-com-summary.csv and <etl-name>-com-interfaces.csv will be
    written (created if absent).
.EXAMPLE
    pwsh -File tests/Measure-GuestCom.ps1 -Path .\guest-com.etl -OutDir .\out
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Path,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$OutDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# Trace bounds and event schema notes (tested Windows 11 build):
# - Read order is strictly chronological (-Oldest) with no trace collection.
# - Process mapping uses only Microsoft-Windows-Kernel-Process Event 1
#   (ProcessStart: Properties.Value[0] = PID, [10] = ImageName basename).
# - Processes started before trace capture began have no Event 1 in the ETL
#   and map to 'unknown' (generation 0) at event time; mappings are never
#   backfilled so PID reuse later in the trace cannot misattribute earlier
#   events. Each Event 1 increments that PID's generation counter, keeping
#   reused PIDs distinct for both servers and callers even with the same
#   image basename.
# - Because ProcessStop/DCStart events are outside the XPath filter, a PID
#   keeps its latest Event 1 mapping and generation until another Event 1
#   reuses that PID.
# - Microsoft-Windows-COM-Perf Event 39/41 are client-side events (header
#   ProcessId = caller PID, v[1] = target PID) and 43/45 are server-receive
#   events (header ProcessId = target PID, v[1] = caller PID); both carry
#   v[3] = CausalityId, v[4] = Method, v[5] = IID.
# - Calls crossing trace start/end boundaries or affected by ETW buffer loss
#   may appear on only one side, while complete calls can emit both client and
#   server events; ClientEventCount and ServerReceiveCount are therefore kept
#   separate in both CSV outputs and must not be summed as a call count.
# - Same-PID (in-process) events and nonpositive PIDs (<= 0) are ignored.
# ---------------------------------------------------------------------------

function ConvertTo-PositiveInt32 {
    param([object]$Value)
    if ($null -eq $Value) { return 0 }
    try {
        $n = [Convert]::ToInt64($Value, [Globalization.CultureInfo]::InvariantCulture)
        if ($n -gt 0 -and $n -le [int]::MaxValue) { return [int]$n }
    } catch { }
    return 0
}

function Format-GuidText {
    param(
        [object]$Value,
        [string]$Fallback
    )
    if ($null -eq $Value) { return $Fallback }
    if ($Value -is [guid]) { return $Value.ToString('D').ToLowerInvariant() }
    $text = ([string]$Value).Trim([char]0, ' ', '{', '}')
    if ([string]::IsNullOrWhiteSpace($text)) { return $Fallback }
    return $text.ToLowerInvariant()
}

$resolvedPath = [System.IO.Path]::GetFullPath($Path)
if (-not [System.IO.File]::Exists($resolvedPath)) {
    throw "ETL file not found."
}
if ([System.IO.Path]::GetExtension($resolvedPath) -ine '.etl') {
    throw "Input file must have a .etl extension."
}

$resolvedOutDir = [System.IO.Path]::GetFullPath($OutDir)
if ([System.IO.File]::Exists($resolvedOutDir)) {
    throw "OutDir points to an existing file rather than a directory."
}
[void][System.IO.Directory]::CreateDirectory($resolvedOutDir)

$pidImage = [System.Collections.Generic.Dictionary[int, string]]::new()
$pidGen = [System.Collections.Generic.Dictionary[int, int]]::new()
$servers = [System.Collections.Generic.Dictionary[string, hashtable]]::new([StringComparer]::Ordinal)
$interfaces = [System.Collections.Generic.Dictionary[string, hashtable]]::new([StringComparer]::Ordinal)

$kernelStartCount = 0
$comKeptCount = 0
$comSkippedPidCount = 0
$comMalformedCount = 0
$zeroGuid = '00000000-0000-0000-0000-000000000000'
$xpath = '*[System[EventID=1 or EventID=39 or EventID=41 or EventID=43 or EventID=45]]'

try {
    Get-WinEvent -Path $resolvedPath -Oldest -FilterXPath $xpath -ErrorAction Stop | ForEach-Object {
        $ev = $_
        $provider = $ev.ProviderName
        $id = $ev.Id

        if ($id -eq 1 -and $provider -eq 'Microsoft-Windows-Kernel-Process') {
            if ($null -eq $ev.Properties -or $ev.Properties.Count -le 10) { return }
            $v = @($ev.Properties.Value)
            $startedPid = ConvertTo-PositiveInt32 $v[0]
            if ($startedPid -le 0) { return }

            $rawImage = ([string]$v[10]).Trim([char]0, ' ')
            $imageName = if ([string]::IsNullOrWhiteSpace($rawImage)) { 'unknown' } else { [IO.Path]::GetFileName($rawImage) }
            if ([string]::IsNullOrWhiteSpace($imageName)) { $imageName = 'unknown' }

            $curGen = 0
            [void]$pidGen.TryGetValue($startedPid, [ref]$curGen)
            $pidGen[$startedPid] = $curGen + 1
            $pidImage[$startedPid] = $imageName
            $kernelStartCount++
            return
        }

        if ($provider -ne 'Microsoft-Windows-COM-Perf' -or ($id -ne 39 -and $id -ne 41 -and $id -ne 43 -and $id -ne 45)) {
            return
        }

        if ($null -eq $ev.Properties -or $ev.Properties.Count -le 5) {
            $comMalformedCount++
            return
        }

        $v = @($ev.Properties.Value)
        $isClientEvent = ($id -eq 39 -or $id -eq 41)
        $headerPid = ConvertTo-PositiveInt32 $ev.ProcessId
        $peerPid = ConvertTo-PositiveInt32 $v[1]

        if ($isClientEvent) {
            $callerPid = $headerPid
            $targetPid = $peerPid
        } else {
            $targetPid = $headerPid
            $callerPid = $peerPid
        }

        if ($callerPid -le 0 -or $targetPid -le 0 -or $callerPid -eq $targetPid) {
            $comSkippedPidCount++
            return
        }

        $targetImage = 'unknown'
        if (-not $pidImage.TryGetValue($targetPid, [ref]$targetImage)) {
            $targetImage = 'unknown'
        }
        $targetGen = 0
        [void]$pidGen.TryGetValue($targetPid, [ref]$targetGen)

        $callerImage = 'unknown'
        if (-not $pidImage.TryGetValue($callerPid, [ref]$callerImage)) {
            $callerImage = 'unknown'
        }
        $callerGen = 0
        [void]$pidGen.TryGetValue($callerPid, [ref]$callerGen)

        $causalityId = Format-GuidText -Value $v[3] -Fallback ''
        $methodText = if ($null -eq $v[4]) { '' } else { [Convert]::ToString($v[4], [Globalization.CultureInfo]::InvariantCulture) }
        $iid = Format-GuidText -Value $v[5] -Fallback 'unknown'

        $serverKey = "$targetPid|$targetGen|$targetImage"
        $entry = $null
        if (-not $servers.TryGetValue($serverKey, [ref]$entry)) {
            $entry = @{
                ServerPid            = $targetPid
                ServerGeneration     = $targetGen
                ServerImage          = $targetImage
                Clients              = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                IidCounts            = [System.Collections.Generic.Dictionary[string, int]]::new([StringComparer]::Ordinal)
                Causalities          = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                Methods              = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                ClientEventCount     = 0
                ServerReceiveCount   = 0
                UnmappedClientPids   = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                UnmappedClientEvents = 0
            }
            $servers[$serverKey] = $entry
        }

        $ifaceKey = "$serverKey|$iid|$callerPid|$callerGen|$callerImage"
        $ifaceEntry = $null
        if (-not $interfaces.TryGetValue($ifaceKey, [ref]$ifaceEntry)) {
            $ifaceEntry = @{
                ServerPid          = $targetPid
                ServerGeneration   = $targetGen
                ServerImage        = $targetImage
                Iid                = $iid
                CallerPid          = $callerPid
                CallerGeneration   = $callerGen
                CallerImage        = $callerImage
                ClientEventCount   = 0
                ServerReceiveCount = 0
            }
            $interfaces[$ifaceKey] = $ifaceEntry
        }

        [void]$entry.Clients.Add("$callerPid|$callerGen|$callerImage")
        if ($callerImage -eq 'unknown') {
            [void]$entry.UnmappedClientPids.Add("$callerPid|$callerGen")
            $entry.UnmappedClientEvents++
        }

        $iidCount = 0
        [void]$entry.IidCounts.TryGetValue($iid, [ref]$iidCount)
        $entry.IidCounts[$iid] = $iidCount + 1

        if (-not [string]::IsNullOrEmpty($causalityId) -and $causalityId -ne $zeroGuid) {
            [void]$entry.Causalities.Add($causalityId)
        }
        if (-not [string]::IsNullOrEmpty($methodText)) {
            [void]$entry.Methods.Add("$iid|$methodText")
        }

        if ($isClientEvent) {
            $entry.ClientEventCount++
            $ifaceEntry.ClientEventCount++
        } else {
            $entry.ServerReceiveCount++
            $ifaceEntry.ServerReceiveCount++
        }
        $comKeptCount++
    }
} catch {
    if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') {
        throw
    }
}

$rows = [System.Collections.Generic.List[pscustomobject]]::new()
$missingServerRows = 0

foreach ($entry in $servers.Values) {
    $bestIid = 'unknown'
    $bestCount = -1
    $uniqueInterfaces = 0

    foreach ($kv in $entry.IidCounts.GetEnumerator()) {
        if ($kv.Key -ne 'unknown') { $uniqueInterfaces++ }
        if ($kv.Value -gt $bestCount -or ($kv.Value -eq $bestCount -and [StringComparer]::Ordinal.Compare($kv.Key, $bestIid) -lt 0)) {
            $bestIid = $kv.Key
            $bestCount = $kv.Value
        }
    }

    $serverMissing = ($entry.ServerImage -eq 'unknown')
    if ($serverMissing) { $missingServerRows++ }
    $unmappedClients = $entry.UnmappedClientPids.Count

    $missingFlags = if ($serverMissing -and $unmappedClients -gt 0) {
        'server;clients'
    } elseif ($serverMissing) {
        'server'
    } elseif ($unmappedClients -gt 0) {
        'clients'
    } else {
        'none'
    }

    $rows.Add([pscustomobject]@{
        ServerPid            = $entry.ServerPid
        ServerGeneration     = $entry.ServerGeneration
        ServerImage          = $entry.ServerImage
        DistinctClients      = $entry.Clients.Count
        UniqueInterfaces     = $uniqueInterfaces
        MostFrequentIid      = $bestIid
        ClientEventCount     = $entry.ClientEventCount
        ServerReceiveCount   = $entry.ServerReceiveCount
        DistinctCausalities  = $entry.Causalities.Count
        UniqueMethods        = $entry.Methods.Count
        ServerMappingMissing = $serverMissing
        UnmappedClientPids   = $unmappedClients
        UnmappedClientEvents = $entry.UnmappedClientEvents
        MissingMappings      = $missingFlags
    })
}

$sortedRows = @(
    $rows | Sort-Object -Property `
        @{ Expression = 'ServerReceiveCount'; Descending = $true }, `
        @{ Expression = 'ClientEventCount'; Descending = $true }, `
        @{ Expression = 'ServerPid'; Descending = $false }, `
        @{ Expression = 'ServerGeneration'; Descending = $false }, `
        @{ Expression = 'ServerImage'; Descending = $false }
)

$sortedIfaceRows = @(
    $interfaces.Values | ForEach-Object {
        [pscustomobject]@{
            ServerPid          = $_.ServerPid
            ServerGeneration   = $_.ServerGeneration
            ServerImage        = $_.ServerImage
            Iid                = $_.Iid
            CallerPid          = $_.CallerPid
            CallerGeneration   = $_.CallerGeneration
            CallerImage        = $_.CallerImage
            ClientEventCount   = $_.ClientEventCount
            ServerReceiveCount = $_.ServerReceiveCount
        }
    } | Sort-Object -Property `
        @{ Expression = 'ServerReceiveCount'; Descending = $true }, `
        @{ Expression = 'ClientEventCount'; Descending = $true }, `
        @{ Expression = 'ServerPid'; Descending = $false }, `
        @{ Expression = 'ServerGeneration'; Descending = $false }, `
        @{ Expression = 'ServerImage'; Descending = $false }, `
        @{ Expression = 'Iid'; Descending = $false }, `
        @{ Expression = 'CallerPid'; Descending = $false }, `
        @{ Expression = 'CallerGeneration'; Descending = $false }, `
        @{ Expression = 'CallerImage'; Descending = $false }
)

$etlBaseName = [System.IO.Path]::GetFileNameWithoutExtension($resolvedPath)
$outFileName = "$etlBaseName-com-summary.csv"
$outCsv = [System.IO.Path]::Combine($resolvedOutDir, $outFileName)
$ifaceFileName = "$etlBaseName-com-interfaces.csv"
$ifaceCsv = [System.IO.Path]::Combine($resolvedOutDir, $ifaceFileName)
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

if ($sortedRows.Count -gt 0) {
    $sortedRows | Export-Csv -LiteralPath $outCsv -Encoding utf8NoBOM
} else {
    $header = 'ServerPid,ServerGeneration,ServerImage,DistinctClients,UniqueInterfaces,MostFrequentIid,ClientEventCount,ServerReceiveCount,DistinctCausalities,UniqueMethods,ServerMappingMissing,UnmappedClientPids,UnmappedClientEvents,MissingMappings'
    [System.IO.File]::WriteAllText($outCsv, $header + [Environment]::NewLine, $utf8NoBom)
}

if ($sortedIfaceRows.Count -gt 0) {
    $sortedIfaceRows | Export-Csv -LiteralPath $ifaceCsv -Encoding utf8NoBOM
} else {
    $ifaceHeader = 'ServerPid,ServerGeneration,ServerImage,Iid,CallerPid,CallerGeneration,CallerImage,ClientEventCount,ServerReceiveCount'
    [System.IO.File]::WriteAllText($ifaceCsv, $ifaceHeader + [Environment]::NewLine, $utf8NoBom)
}

Write-Output ("Summary: file={0} interfaces_file={1} servers={2} interface_rows={3} com_events={4} process_starts={5} skipped_pid={6} malformed={7} server_missing_map={8}" -f $outFileName, $ifaceFileName, $sortedRows.Count, $sortedIfaceRows.Count, $comKeptCount, $kernelStartCount, $comSkippedPidCount, $comMalformedCount, $missingServerRows)
