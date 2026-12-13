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
$existingImports = @(Get-ChildItem (Join-Path $bin 'config.json.import-*') -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)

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

    $history = Invoke-RestMethod -Uri "$base/api/metrics/history" -TimeoutSec 10
    Assert-Check 'metrics history' ($history.ok -eq $true)

    $storage = Invoke-RestMethod -Uri "$base/api/storage" -TimeoutSec 20
    Assert-Check 'storage usage' ($storage.ok -eq $true)

    $export = Invoke-RestMethod -Uri "$base/api/config/export" -TimeoutSec 15
    Assert-Check 'config export' ($export.ok -eq $true -and $export.json.Length -gt 10)

    $importBody = @{ json = $export.json } | ConvertTo-Json -Compress
    $import = Invoke-RestMethod -Method Post -Uri "$base/api/config/import" -ContentType 'application/json' `
        -Body $importBody -TimeoutSec 40
    Assert-Check 'config import' ($import.ok -eq $true) $import.message

    $sakura = Invoke-RestMethod -Uri "$base/api/frp/sakura/panel" -TimeoutSec 10
    Assert-Check 'sakura guard' ($sakura.ok -eq $false)

    $save = Invoke-RestMethod -Method Post -Uri "$base/api/world/action" -ContentType 'application/json' `
        -Body '{"action":"save"}' -TimeoutSec 90
    Assert-Check 'world save' ($save.ok -eq $true)

    $pause = Invoke-RestMethod -Method Post -Uri "$base/api/world/action" -ContentType 'application/json' `
        -Body '{"action":"pause"}' -TimeoutSec 20
    Assert-Check 'world pause' ($pause.ok -eq $true -and $pause.timePaused -eq $true)

    $resume = Invoke-RestMethod -Method Post -Uri "$base/api/world/action" -ContentType 'application/json' `
        -Body '{"action":"resume"}' -TimeoutSec 20
    Assert-Check 'world resume' ($resume.ok -eq $true -and $resume.timePaused -eq $false)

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

            $renamedFolder = "$restoredFolder-r"
            $renameBody = @{ action = 'rename'; name = $restoredFolder; newName = $renamedFolder } | ConvertTo-Json -Compress
            $rename = Invoke-RestMethod -Method Post -Uri "$base/api/saves" -ContentType 'application/json' `
                -Body $renameBody -TimeoutSec 60
            Assert-Check 'world rename' ($rename.ok -eq $true) $rename.error

            $copyBody = @{ action = 'copy'; name = $renamedFolder } | ConvertTo-Json -Compress
            $copy = Invoke-RestMethod -Method Post -Uri "$base/api/saves" -ContentType 'application/json' `
                -Body $copyBody -TimeoutSec 60
            Assert-Check 'world copy' ($copy.ok -eq $true) $copy.error
        }
    }

    $commands = Invoke-RestMethod -Uri "$base/api/commands" -TimeoutSec 15
    Assert-Check 'command catalog' ($commands.ok -eq $true -and
        ($commands.commands | Where-Object { $_.name -eq 'plugins' }) -ne $null)

    $repo = Invoke-RestMethod -Uri "$base/api/plugins/repo?q=" -TimeoutSec 30
    Assert-Check 'plugin market api' ($repo.ok -eq $true -and $null -ne $repo.plugins)

    $plugins = Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 15
    $sample = $plugins.plugins | Where-Object { $_.dataPath } | Select-Object -First 1
    if ($null -ne $sample) {
        $encodedName = [uri]::EscapeDataString($sample.name)
        $pluginConfig = Invoke-RestMethod -Uri "$base/api/plugins/config?name=$encodedName" -TimeoutSec 15
        Assert-Check 'plugin config get' ($pluginConfig.ok -eq $true)

        $pluginLogs = Invoke-RestMethod -Uri "$base/api/plugins/logs?name=$encodedName" -TimeoutSec 15
        Assert-Check 'plugin logs' ($pluginLogs.ok -eq $true)
    }

    $pluginPanels = Invoke-RestMethod -Uri "$base/api/plugins/web/panels" -TimeoutSec 20
    Assert-Check 'plugin web panels' ($pluginPanels.ok -eq $true)

    $depPanel = $pluginPanels.panels | Where-Object { $_.id -eq 'dependencies' } | Select-Object -First 1
    Assert-Check 'plugin dependency panel' ($null -ne $depPanel -and $depPanel.plugin -eq '@host' -and
        $depPanel.html -match 'ServiceProviderPlugin' -and $depPanel.html -match '<svg')

    $depAction = Invoke-RestMethod -Method Post -Uri "$base/api/plugins/web/action" -ContentType 'application/json' `
        -Body '{"plugin":"@host","action":"dependencies-refresh","payload":""}' -TimeoutSec 30
    Assert-Check 'plugin dependency action' ($depAction.ok -eq $true -and $depAction.result -match 'ServiceProviderPlugin')

    $loadedPlugin = $plugins.plugins | Where-Object { $_.status -eq 'Loaded' -and $_.dataPath } | Select-Object -First 1
    if ($null -ne $loadedPlugin) {
        $encodedLoaded = [uri]::EscapeDataString($loadedPlugin.name)
        $pluginPerms = Invoke-RestMethod -Uri "$base/api/plugins/permissions?name=$encodedLoaded" -TimeoutSec 15
        Assert-Check 'plugin permissions get' ($pluginPerms.ok -eq $true)
    }

    $webSample = $plugins.plugins | Where-Object { $_.name -eq 'WebPanelSample' } | Select-Object -First 1
    if ($null -ne $webSample) {
        $webAction = Invoke-RestMethod -Method Post -Uri "$base/api/plugins/web/action" -ContentType 'application/json' `
            -Body '{"plugin":"WebPanelSample","action":"v5-probe","payload":""}' -TimeoutSec 30
        Assert-Check 'plugin web action' ($webAction.ok -eq $true -and $webAction.result -match 'PASS')
    }

    $dataPatchSample = $plugins.plugins | Where-Object { $_.name -eq 'DataPatchSample' } | Select-Object -First 1
    if ($null -ne $dataPatchSample) {
        $probe = Invoke-RestMethod -Method Post -Uri "$base/api/command" -ContentType 'application/json' `
            -Body '{"command":"v5probe"}' -TimeoutSec 30
        $probeText = $probe.output -join "`n"
        Assert-Check 'plugin v5 probe' ($probe.ok -eq $true -and
            $probeText -match 'ModData=PASS' -and
            $probeText -match 'WorldState:.*write=PASS' -and
            $probeText -match 'NpcDialogue:.*read=PASS' -and
            $probeText -match 'Entities: total=' -and
            $probeText -match 'Containers: place=PASS rw=PASS' -and
            $probeText -match 'Hooks:.*publishOnce=PASS' -and
            $probeText -match 'Compat: api=6')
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

    Get-ChildItem (Join-Path $bin 'config.json.import-*') -ErrorAction SilentlyContinue |
        Where-Object { $existingImports -notcontains $_.Name } |
        Remove-Item -Force -ErrorAction SilentlyContinue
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
