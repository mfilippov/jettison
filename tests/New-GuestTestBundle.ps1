# Assemble a private, offline VSTest runner for a disposable ARM64 guest.
# The runtime and SDK components stay in tests/out and are never released.
param([Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$dotnet = Split-Path (Get-Command dotnet.exe).Source
$sdk = Join-Path $dotnet "sdk\$(dotnet --version)"
$tests = "$PSScriptRoot\..\src\Jettison.Tests\bin\Release\net10.0-windows"
if (-not (Test-Path "$tests\Jettison.Tests.dll")) { throw 'Build the Release tests first.' }
$bundle = Join-Path $OutDir ("runner-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path "$bundle\runner","$bundle\suite" -Force
Copy-Item -LiteralPath "$dotnet\dotnet.exe" -Destination $bundle
Copy-Item -LiteralPath "$dotnet\host" -Destination $bundle -Recurse
$runnerVersion = (Get-Content "$sdk\vstest.console.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.framework.version
foreach ($major in @(10, ([version]$runnerVersion).Major) | Sort-Object -Unique) {
    $runtime = Get-ChildItem "$dotnet\shared\Microsoft.NETCore.App" -Directory |
        Where-Object { $_.Name -match "^$major\.\d+\.\d+$" } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $runtime) { throw "Missing runtime $major" }
    $null = New-Item -ItemType Directory -Path "$bundle\shared\Microsoft.NETCore.App" -Force
    Copy-Item -LiteralPath $runtime.FullName -Destination "$bundle\shared\Microsoft.NETCore.App" -Recurse
}
foreach ($pattern in 'vstest.console.*','Microsoft.TestPlatform.*.dll','Microsoft.VisualStudio.TestPlatform.*.dll',
         'Microsoft.Extensions.FileSystemGlobbing.dll','Newtonsoft.Json.dll','testhost*','Extensions') {
    Copy-Item "$sdk\$pattern" -Destination "$bundle\runner" -Recurse
}
Copy-Item "$tests\*" -Destination "$bundle\suite" -Recurse
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($bundle, "$bundle.zip")
Write-Output "$bundle.zip"
