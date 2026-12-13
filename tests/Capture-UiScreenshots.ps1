# Captures pixel-accurate WPF screenshots of Jettison.exe in Dark and Light Fluent themes (EN & RU)
# using Jettison's built-in --ui-screenshot renderer (works even headless / locked desktop).
param(
    [string]$ExePath = "$PSScriptRoot\..\dist\win-arm64\Jettison.exe",
    [string]$OutDir  = "$PSScriptRoot\out\ui-shots"
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path $ExePath)) { throw "Binary not found: $ExePath" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Capture-Shot([string]$name, [string]$theme, [string]$section, [string]$lang = 'en') {
    $outFile = Join-Path $OutDir "$name.png"
    Remove-Item $outFile -Force -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $ExePath -ArgumentList "--ui-theme $theme --ui-lang $lang --ui-section $section --ui-screenshot `"$outFile`"" -PassThru -Wait
    if ($p.ExitCode -ne 0 -or -not (Test-Path $outFile)) {
        throw "Failed to capture $name (exit=$($p.ExitCode))"
    }
    Write-Output "Captured $outFile ($((Get-Item $outFile).Length) bytes)"
}

Capture-Shot 'dark-catalog'     'dark'  'catalog' 'en'
Capture-Shot 'light-catalog'    'light' 'catalog' 'en'
Capture-Shot 'dark-startup'     'dark'  'startup' 'en'
Capture-Shot 'dark-about'       'dark'  'about'   'en'
Capture-Shot 'dark-catalog-ru'  'dark'  'catalog' 'ru'
Capture-Shot 'light-catalog-ru' 'light' 'catalog' 'ru'
