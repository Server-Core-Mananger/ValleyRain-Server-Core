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

$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $Name) {
    $Name = $manifest.Name
    if (-not $Name) { $Name = Split-Path $PluginDirectory -Leaf }
}

if (-not $manifest.Version) {
    Write-Warning "plugin.json has no Version; the loader will use 1.0.0."
}
if (-not $manifest.EntryType -and -not $manifest.Plugins) {
    Write-Warning "plugin.json has neither EntryType nor Plugins; the loader will pick the first IValleyPlugin implementation."
}
if (-not $manifest.Permissions -or $manifest.Permissions.Count -eq 0) {
    Write-Warning "plugin.json declares no permissions; the server will grant every capability in compatibility mode (unless Plugins.RequireExplicitPermissions is on)."
} else {
    $known = @("chat", "players", "world", "commands", "commands.admin", "web", "content", "*")
    foreach ($permission in $manifest.Permissions) {
        if ($known -notcontains $permission) {
            Write-Warning "Unknown permission '$permission' (known: $($known -join ', '))."
        }
    }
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

$sha256 = (Get-FileHash -Path $fullOutput -Algorithm SHA256).Hash
Write-Host ("Packed: {0} ({1:N1} KB)" -f $fullOutput, ((Get-Item $fullOutput).Length / 1KB))
Write-Host ("SHA-256: {0}" -f $sha256)
Write-Host "Add this hash as `"sha256`" in a repository index entry to verify downloads."
