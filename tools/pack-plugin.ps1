param(
    [Parameter(Mandatory = $true)][string]$PluginDirectory,
    [string]$OutputPath,
    [string]$Name
)

# ValleyRain plugin packer: builds a .vsp package (ValleyRain plugin format v1).
# Usage:
#   .\pack-plugin.ps1 -PluginDirectory .\MyPlugin
#   .\pack-plugin.ps1 -PluginDirectory .\MyPlugin -OutputPath ..\plugins\MyPlugin.vsp
$ErrorActionPreference = "Stop"

$manifestPath = Join-Path $PluginDirectory "plugin.json"
if (-not (Test-Path $manifestPath)) {
    throw "plugin.json not found: $manifestPath"
}

$dlls = @(Get-ChildItem -Path $PluginDirectory -Filter *.dll -File)
if ($dlls.Count -eq 0) {
    throw "no DLL found in: $PluginDirectory"
}

if (-not $Name) {
    $Name = (Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json).Name
    if (-not $Name) { $Name = Split-Path $PluginDirectory -Leaf }
}

if (-not $OutputPath) {
    $OutputPath = Join-Path (Get-Location) "$Name.vsp"
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$fullOutput = [System.IO.Path]::GetFullPath($OutputPath)
$outputDir = Split-Path $fullOutput -Parent
if ($outputDir -and -not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Force $outputDir | Out-Null
}
if (Test-Path $fullOutput) {
    Remove-Item $fullOutput -Force
}

$zip = [System.IO.Compression.ZipFile]::Open($fullOutput, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($dll in $dlls) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $dll.FullName, $dll.Name) | Out-Null
    }
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Resolve-Path $manifestPath), "plugin.json") | Out-Null
}
finally {
    $zip.Dispose()
}

Write-Host ("Packed: {0} ({1:N1} KB)" -f $fullOutput, ((Get-Item $fullOutput).Length / 1KB))
