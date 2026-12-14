#Requires -Version 5.1
# Offline VM only. Stage one VideoLAN VLC build under C:\Tools\player and FFmpeg
# under C:\Tools\media. Keep the same generated clips across both measurements.
# Scene output can repeat frames. Compare distinct hashes per codec.
$ErrorActionPreference = 'Stop'
$id = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $id.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Elevation required' }
if (-not (Get-Service -Name 'qemu-ga' -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Running' })) { throw 'VM guard failed: qemu-ga not running' }
$vlcs = @(Get-ChildItem 'C:\Tools\player' -Filter 'vlc.exe' -File -Recurse)
if ($vlcs.Count -ne 1) { throw "Expected 1 vlc.exe under C:\Tools\player, found $($vlcs.Count)" }
$vlc = $vlcs[0].FullName
$ffmpeg = (Get-ChildItem 'C:\Tools\media' -Filter 'ffmpeg*.exe' -File -Recurse | Select-Object -First 1).FullName
if (-not $ffmpeg) { throw 'ffmpeg*.exe not found under C:\Tools\media' }
$clipsDir = 'C:\Tools\clips'
$null = New-Item -ItemType Directory -Path $clipsDir -Force
$runDir = Join-Path $env:TEMP ("vlc-scene-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $runDir -Force
function Invoke-Proc([string]$Exe, [string[]]$ArgList, [int]$TimeoutSec) {
    $out = [IO.Path]::GetTempFileName(); $err = [IO.Path]::GetTempFileName()
    try {
        $p = Start-Process -FilePath $Exe -ArgumentList $ArgList -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
        $null = $p.Handle
        $done = $p.WaitForExit($TimeoutSec * 1000)
        if (-not $done) { try { $p.Kill() } catch {}; $null = $p.WaitForExit(3000) }
        $e = Get-Content -Path $err -Raw -ErrorAction SilentlyContinue
        [pscustomobject]@{ ExitCode = if ($done) { $p.ExitCode } else { $null }; TimedOut = (-not $done); StdErr = if ($e) { $e.Trim() } else { '' } }
    } finally { Remove-Item -LiteralPath $out, $err -Force -ErrorAction SilentlyContinue }
}
$codecs = @(
    @{ Name = 'libx264'; Extra = @() }
    @{ Name = 'libx265'; Extra = @() }
    @{ Name = 'libvpx-vp9'; Extra = @() }
    @{ Name = 'libaom-av1'; Extra = @('-cpu-used', '8') }
    @{ Name = 'mpeg2video'; Extra = @('-strict', '-1') }
)
foreach ($c in $codecs) {
    $clip = Join-Path $clipsDir "$($c.Name).mkv"
    $sceneDir = Join-Path $runDir $c.Name
    $null = New-Item -ItemType Directory -Path $sceneDir -Force
    $pngs = @(); $exitCode = $null; $timedOut = $false; $pngCount = 0; $firstPng = $null; $hash = $null; $errMsg = $null
    try {
        if (-not (Test-Path $clip) -or (Get-Item $clip).Length -eq 0) {
            $ffArgs = @('-hide_banner','-loglevel','error','-y','-f','lavfi','-i','testsrc2=size=128x96:rate=5:duration=1','-an','-threads','1','-pix_fmt','yuv420p','-c:v',$c.Name) + $c.Extra + @('-f','matroska',"`"$clip`"")
            $fr = Invoke-Proc $ffmpeg $ffArgs 90
            if ($fr.TimedOut -or $fr.ExitCode -ne 0 -or -not (Test-Path $clip) -or (Get-Item $clip).Length -eq 0) {

                $m = if ($fr.TimedOut) { 'ffmpeg timeout' } else { "ffmpeg exit $($fr.ExitCode): $($fr.StdErr)" }
                throw $m
            }
        }
        $vlcArgs = @('--ignore-config','--no-one-instance','--no-drop-late-frames','--no-skip-frames','--no-video-title-show','--no-audio','--intf','dummy','--no-qt-privacy-ask','--avcodec-hw=none','--video-filter=scene','--scene-format=png','--scene-ratio=1','--scene-prefix=frame',"`"--scene-path=$sceneDir`"","--vout=dummy",'--play-and-exit',"`"$clip`"")
        $vr = Invoke-Proc $vlc $vlcArgs 90
        $exitCode = $vr.ExitCode; $timedOut = $vr.TimedOut
        $pngs = @(Get-ChildItem -Path $sceneDir -Filter '*.png' -File -ErrorAction SilentlyContinue | Sort-Object Name)
        $pngCount = $pngs.Count
        if ($pngCount -gt 0) {
            $firstPng = $pngs[0].FullName
            $hash = (Get-FileHash -Path $firstPng -Algorithm SHA256).Hash
        }
        if ($vr.TimedOut) { $errMsg = 'vlc timeout' }
        elseif ($vr.ExitCode -ne 0) { $errMsg = "vlc exit $($vr.ExitCode): $($vr.StdErr)" }
        elseif ($pngCount -eq 0) { $errMsg = if ($vr.StdErr) { "no png: $($vr.StdErr)" } else { 'no png produced' } }
    } catch { $errMsg = $_.Exception.Message }
    [pscustomobject]@{ Codec = $c.Name; Ok = (-not $errMsg -and $pngCount -gt 0); ExitCode = $exitCode; TimedOut = $timedOut; PngCount = $pngCount; FirstPngSha256 = $hash; FrameHashes = @($pngs | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName).Hash }); Error = $errMsg }
}
