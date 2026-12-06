#Requires -Version 5.1
<#
.SYNOPSIS
  HTTP API smoke regression: start the server with the dashboard enabled and exercise key endpoints.

.DESCRIPTION
  Complements tools/smoke-test.ps1 (CLI) with HTTP coverage:
    /api/ping, /api/logs, /api/logs/files, /api/logs/download, /api/saves,
    /api/update, /api/frp/sakura/panel, /api/world/action, /api/backups/create,
    /api/backups/download, /api/config, /health and /metrics.

  The script temporarily enables Remote on 127.0.0.1:24645, restores config.json
  afterwards, and removes save folders / backups created during the run.

.PARAMETER Configuration
  Build configuration. Defaults to Release.

.PARAMETER SkipBuild
  Skip the build step and reuse existing binaries.

.EXAMPLE
  pwsh ./tools/api-smoke.ps1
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
    Write-Host "[api-smoke] Building $sln ($Configuration)..."
    & dotnet build $sln -c $Configuration -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed (exit code $LASTEXITCODE)"
    }
}

$exe = @(
    (Join-Path $bin 'ValleyRain.exe'),
    (Join-Path $bin 'ValleyRain')
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $exe) { throw "Executable not found under $bin" }
if (-not (Test-Path (Join-Path $bin 'Content'))) { throw "Missing game Content next to the executable" }

$configPath = Join-Path $bin 'config.json'
$configBackup = if (Test-Path $configPath) { Get-Content $configPath -Raw } else { $null }
$configBakExisted = Test-Path (Join-Path $bin 'config.json.bak')

# Isolated saves directory: the test never touches the developer's real worlds.
$savesDir = Join-Path $bin 'api-smoke-saves'

$port = 24645
$base = "http://127.0.0.1:$port"
$logPath = Join-Path ([System.IO.Path]::GetTempPath()) ("vr-api-smoke-{0}.log" -f ([Guid]::NewGuid().ToString('N')))
$errPath = $logPath + '.err'

$failures = New-Object System.Collections.Generic.List[string]
$proc = $null

function Assert-Check([string]$Name, [bool]$Condition, [string]$Detail = '') {
    if ($Condition) {
        Write-Host "  PASS  $Name"
    }
    else {
        Write-Host "  FAIL  $Name $Detail"
        $failures.Add($Name)
    }
}

try {
    $config = Get-Content $configPath -Raw | ConvertFrom-Json
    if (-not $config.Remote) {
        $config | Add-Member -NotePropertyName Remote -NotePropertyValue (New-Object psobject)
    }
    $config.Remote.Enabled = $true
    $config.Remote.BindAddress = '127.0.0.1'
    $config.Remote.Port = $port
    $config.Remote.Token = ''
    $config.Paths.SavesDirectory = $savesDir
    $config.Paths.WorldSave = 'new'
    $config.Paths.NextWorldSave = ''
    $config | ConvertTo-Json -Depth 20 | Set-Content -Path $configPath -Encoding UTF8

    Write-Host "[api-smoke] Starting server on $base ..."
    $proc = Start-Process -FilePath $exe -ArgumentList '--no-tui', '--log-level', 'info' `
        -WorkingDirectory $bin -RedirectStandardOutput $logPath -RedirectStandardError $errPath `
        -PassThru -WindowStyle Hidden

    $deadline = (Get-Date).AddSeconds(150)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        try {
            $ping = Invoke-RestMethod -Uri "$base/api/ping" -TimeoutSec 3
            if ($ping.ok) { $ready = $true; break }
        }
        catch {
            Start-Sleep -Seconds 2
        }
    }
    if (-not $ready) { throw "Server did not answer /api/ping within 150 seconds" }

    Assert-Check 'ping' ($ping.ok -eq $true)

    $health = Invoke-RestMethod -Uri "$base/health" -TimeoutSec 10
    Assert-Check 'health' ($health.status -eq 'ok')

    $metrics = Invoke-WebRequest -UseBasicParsing -Uri "$base/metrics" -TimeoutSec 10
    Assert-Check 'metrics' ($metrics.StatusCode -eq 200 -and $metrics.Content -match 'players_online')

    $logs = Invoke-RestMethod -Uri "$base/api/logs?limit=5" -TimeoutSec 10
    Assert-Check 'logs buffer' ($logs.ok -eq $true -and $logs.items.Count -ge 1)

    $logFiles = Invoke-RestMethod -Uri "$base/api/logs/files" -TimeoutSec 10
    Assert-Check 'logs files' ($logFiles.ok -eq $true -and $logFiles.files.Count -ge 1)

    if ($logFiles.files.Count -ge 1) {
        $logName = [uri]::EscapeDataString($logFiles.files[0].name)
        $logDownload = Invoke-WebRequest -UseBasicParsing -Uri "$base/api/logs/download?name=$logName" -TimeoutSec 15
        Assert-Check 'logs download' ($logDownload.StatusCode -eq 200 -and $logDownload.RawContentLength -gt 0)
    }

    $saves = Invoke-RestMethod -Uri "$base/api/saves" -TimeoutSec 15
    Assert-Check 'saves list' ($saves.ok -eq $true)

    $update = Invoke-RestMethod -Uri "$base/api/update" -TimeoutSec 10
    Assert-Check 'update status' ($update.ok -eq $true)

    $sakura = Invoke-RestMethod -Uri "$base/api/frp/sakura/panel" -TimeoutSec 10
    Assert-Check 'sakura guard' ($sakura.ok -eq $false)

    $save = Invoke-RestMethod -Method Post -Uri "$base/api/world/action" -ContentType 'application/json' `
        -Body '{"action":"save"}' -TimeoutSec 90
    Assert-Check 'world save' ($save.ok -eq $true)

    $backup = Invoke-RestMethod -Method Post -Uri "$base/api/backups/create" -ContentType 'application/json' `
        -Body '{}' -TimeoutSec 150
    Assert-Check 'backup create' ($backup.ok -eq $true)

    $backups = Invoke-RestMethod -Uri "$base/api/backups" -TimeoutSec 15
    if ($backups.items.Count -ge 1) {
        $backupName = [uri]::EscapeDataString($backups.items[0].fileName)
        $backupDownload = Invoke-WebRequest -UseBasicParsing -Uri "$base/api/backups/download?name=$backupName" -TimeoutSec 60
        Assert-Check 'backup download' ($backupDownload.StatusCode -eq 200 -and $backupDownload.RawContentLength -gt 0)

        $restoreBody = @{ name = $backups.items[0].fileName } | ConvertTo-Json -Compress
        $restore = Invoke-RestMethod -Method Post -Uri "$base/api/backups/restore" `
            -ContentType 'application/json' -Body $restoreBody -TimeoutSec 150
        Assert-Check 'backup restore' ($restore.ok -eq $true) $restore.message

        if ($restore.ok) {
            $restoredFolder = Split-Path -Path $restore.folder -Leaf
            $restoredFile = Join-Path $restore.folder $restoredFolder
            Assert-Check 'restored save file' (Test-Path $restoredFile) $restoredFile

            $savesAfter = Invoke-RestMethod -Uri "$base/api/saves" -TimeoutSec 15
            Assert-Check 'restored queued' ($savesAfter.next -eq $restoredFolder)
        }
    }

    $configSet = Invoke-RestMethod -Method Post -Uri "$base/api/config" -ContentType 'application/json' `
        -Body '{"key":"Logging.KeepDays","value":"7"}' -TimeoutSec 15
    Assert-Check 'config set' ($configSet.ok -eq $true)

    Invoke-RestMethod -Method Post -Uri "$base/api/command" -ContentType 'application/json' `
        -Body '{"command":"stop"}' -TimeoutSec 30 | Out-Null

    if (-not $proc.WaitForExit(60000)) {
        $failures.Add('server did not exit after stop')
    }
}
catch {
    $failures.Add("exception: $($_.Exception.Message)")
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited) {
        try { $proc.Kill() } catch { }
    }

    if ($null -ne $configBackup) {
        Set-Content -Path $configPath -Value $configBackup -Encoding UTF8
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
    Write-Host '[api-smoke] FAIL'
    foreach ($failure in $failures) { Write-Host "  - $failure" }
    Write-Host "  Server log: $logPath"
    Write-Host "  Server stderr: $errPath"
    exit 1
}

Write-Host "[api-smoke] PASS (log: $logPath)"
exit 0
