# Captures pixel-accurate WPF screenshots of Jettison.exe in Dark and Light Fluent themes
# using Jettison's built-in --ui-screenshot renderer (works even headless / locked desktop).
param(
    [string]$ExePath = "$PSScriptRoot\..\dist\win-arm64\Jettison.exe",
    [string]$OutDir  = "$PSScriptRoot\out\ui-shots"
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path $ExePath)) { throw "Binary not found: $ExePath" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Capture-Shot([string]$name, [string]$theme, [string]$section) {
    $outFile = Join-Path $OutDir "$name.png"
    Remove-Item $outFile -Force -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $ExePath -ArgumentList "--ui-theme $theme --ui-section $section --ui-screenshot `"$outFile`"" -PassThru -Wait
    if ($p.ExitCode -ne 0 -or -not (Test-Path $outFile)) {
        throw "Failed to capture $name (exit=$($p.ExitCode))"
    }
    Write-Output "Captured $outFile ($((Get-Item $outFile).Length) bytes)"
}

Capture-Shot 'dark-catalog'  'dark'  'catalog'
Capture-Shot 'light-catalog' 'light' 'catalog'
Capture-Shot 'dark-startup'  'dark'  'startup'
Capture-Shot 'dark-about'    'dark'  'about'
