#Requires -Version 5.1
<#
.SYNOPSIS
  ValleyRain smoke regression: build, start the server, run a few commands and assert output.

.DESCRIPTION
  Lightweight regression for local use and CI:
    - Builds Release (skip with -SkipBuild)
    - Feeds version/help/status/frp/config/whitelist/backup/save/stop over stdin
    - Asserts key output, no ERROR/FATAL, and exit code 0
  Restores config.json and removes save folders created during the run.

.PARAMETER Configuration
  Build configuration. Defaults to Release.

.PARAMETER SkipBuild
  Skip the build step and reuse existing binaries.

.EXAMPLE
  pwsh ./tools/smoke-test.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$sln = Join-Path $root 'ValleyRain.slnx'
$bin = Join-Path $root ("src/ValleyRain/bin/{0}/net8.0" -f $Configuration)

if (-not $SkipBuild) {
    Write-Host "[smoke] Building $sln ($Configuration)..."
    & dotnet build $sln -c $Configuration -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed (exit code $LASTEXITCODE)"
    }
}

$exe = @(
    (Join-Path $bin 'ValleyRain.exe'),
    (Join-Path $bin 'ValleyRain')
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $exe) {
    throw "Executable not found under $bin"
}

$content = Join-Path $bin 'Content'
if (-not (Test-Path $content)) {
    throw "Missing game Content at $content (CI must download it first)"
}

$configPath = Join-Path $bin 'config.json'
$configBackup = if (Test-Path $configPath) { Get-Content $configPath -Raw } else { $null }
$configBakExisted = Test-Path (Join-Path $bin 'config.json.bak')

# Run against an isolated saves directory so a developer's real world is never saved/overwritten.
$savesDir = Join-Path $bin 'smoke-saves'
if ($null -ne $configBackup) {
    $smokeConfig = $configBackup | ConvertFrom-Json
    $smokeConfig.Paths.SavesDirectory = $savesDir
    $smokeConfig.Paths.WorldSave = 'new'
    $smokeConfig.Paths.NextWorldSave = ''
    $smokeConfig | ConvertTo-Json -Depth 20 | Set-Content -Path $configPath -Encoding UTF8
}

$logPath = Join-Path ([System.IO.Path]::GetTempPath()) ("vr-smoke-{0}.log" -f ([Guid]::NewGuid().ToString('N')))

$commands = @(
    'version',
    'help',
    'status',
    'frp status',
    'frp doctor',
    'frp config',
    'whitelist list',
    'mute list',
    'backup list',
    'config get Access.WhitelistEnabled',
    'config set Simulation.AsyncSave true',
    'save',
    'web status',
    'web on 24644',
    'web off',
    'plugins profile',
    'stop'
)

$required = @(
    'ValleyRain v',
    'frpc',
    'Access.WhitelistEnabled',
    'WebUI',
    '插件性能剖析',
    'Goodbye',
    'Saved world'
)

$failures = New-Object System.Collections.Generic.List[string]

try {
    Write-Host "[smoke] Starting server and running $($commands.Count) commands..."
    $inputText = ($commands -join "`n") + "`n"

    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $inputText | & $exe --no-tui --log-level info *> $logPath
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = $previousPreference

    $log = Get-Content $logPath -Raw

    if ($exitCode -ne 0) {
        $failures.Add("Server exit code was $exitCode (expected 0)")
    }

    foreach ($needle in $required) {
        if ($log -notmatch [regex]::Escape($needle)) {
            $failures.Add("Missing expected output: $needle")
        }
    }

    if ($log -match '\[(ERROR|FATAL)\]') {
        $failures.Add('Log contains ERROR/FATAL')
    }
}
finally {
    if ($null -ne $configBackup) {
        Set-Content -Path $configPath -Value $configBackup -Encoding UTF8
    }
    elseif (Test-Path $configPath) {
        Remove-Item $configPath -Force -ErrorAction SilentlyContinue
    }

    if (Test-Path $savesDir) {
        Remove-Item -LiteralPath $savesDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    $bakPath = Join-Path $bin 'config.json.bak'
    if (-not $configBakExisted -and (Test-Path $bakPath)) {
        Remove-Item -LiteralPath $bakPath -Force -ErrorAction SilentlyContinue
    }
}

if ($failures.Count -gt 0) {
    Write-Host '[smoke] FAIL'
    foreach ($failure in $failures) {
        Write-Host "  - $failure"
    }
    Write-Host "  Log: $logPath"
    exit 1
}

Write-Host "[smoke] PASS (log: $logPath)"
exit 0
