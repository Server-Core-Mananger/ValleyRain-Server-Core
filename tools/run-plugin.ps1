param(
    [Parameter(Mandatory = $true)][string]$Project,
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [string[]]$ServerArgs = @('--no-tui')
)

# Builds one sample/plugin project and runs the server with a development package.
# The server config is restored after exit.
# Usage:
#   .\tools\run-plugin.ps1 -Project samples\MyPlugin
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$Project = [System.IO.Path]::GetFullPath($Project)
if (-not (Test-Path $Project)) { throw "Project folder not found: $Project" }

$csproj = Get-ChildItem -Path $Project -Filter *.csproj -File | Select-Object -First 1
if ($null -eq $csproj) { throw "No .csproj found in $Project" }

if (-not $NoBuild) {
    Write-Host "[run-plugin] Building $($csproj.FullName) ($Configuration)..."
    & dotnet build $csproj.FullName -c $Configuration -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
}

$assembly = [System.IO.Path]::GetFileNameWithoutExtension($csproj.Name)
$outputDir = Join-Path $Project ("bin\$Configuration\net8.0")
$dll = Join-Path $outputDir ($assembly + '.dll')
$manifest = Join-Path $Project 'plugin.json'
if (-not (Test-Path $dll)) { throw "Built DLL not found: $dll" }
if (-not (Test-Path $manifest)) { throw "plugin.json not found: $manifest" }

$bin = Join-Path $root ("src\ValleyRain\bin\$Configuration\net8.0")
$exe = Join-Path $bin 'ValleyRain.exe'
if (-not (Test-Path $exe)) { throw "Server executable not found: $exe" }

$pluginRoot = Join-Path $bin 'plugins'
$devDir = Join-Path $pluginRoot $assembly
New-Item -ItemType Directory -Force $devDir | Out-Null
Copy-Item $dll $devDir -Force
Copy-Item $manifest $devDir -Force

$configPath = Join-Path $bin 'config.json'
$configBackup = if (Test-Path $configPath) { Get-Content $configPath -Raw } else { $null }
if ($null -ne $configBackup) {
    $cfg = $configBackup | ConvertFrom-Json
    $cfg.Plugins.DevelopmentMode = $true
    $cfg | ConvertTo-Json -Depth 20 | Set-Content -Path $configPath -Encoding UTF8
}

Write-Host "[run-plugin] Development package: $devDir"
Write-Host "[run-plugin] Starting server (Ctrl+C to stop)..."

try {
    Push-Location $bin
    & $exe @ServerArgs
}
finally {
    Pop-Location
    if ($null -ne $configBackup) {
        Set-Content -Path $configPath -Value $configBackup -Encoding UTF8
    }
    Write-Host '[run-plugin] Config restored.'
}
