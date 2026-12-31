<#
.SYNOPSIS
    Manage the pgserve embedded PostgreSQL instance used as the project's local test database.

.DESCRIPTION
    Starts/stops a pgserve (embedded PostgreSQL 18) postmaster on localhost:5435 used as the
    project's local test database. By default the cluster data directory is placed on a RAM disk
    (R:\pgserve-data when drive R: exists) via --data, giving RAM-disk speed while staying
    throwaway test data; when no RAM disk exists it falls back to pgserve's default ephemeral
    %TEMP% mode (no --data). The system PostgreSQL service on 5432 is never touched.

    Why pgserve: zero-config embedded PostgreSQL, auto-provisioned databases, no Windows service.
    The script also works around two known pgserve-on-Windows packaging issues:
      1. the npm wrapper looks for node_modules/bun/bun.exe (we hardlink it to bun/bin/bun.exe);
      2. the first-run binary download/extract can miss the native/ folder, so the bundled
         @embedded-postgres/windows-x64/native binaries are copied into ~/.autopg/bin/windows-x64.

    Usage:
      powershell -File scripts\pgserve-testdb.ps1 init        # first time: ensure CLI + binaries + start
      powershell -File scripts\pgserve-testdb.ps1 start       # start (data on RAM disk R:\pgserve-data when available)
      powershell -File scripts\pgserve-testdb.ps1 status
      powershell -File scripts\pgserve-testdb.ps1 stop
      powershell -File scripts\pgserve-testdb.ps1 connection  # print PG_TEST_CONNECTION_STRING

    Then run tests:
      $env:PG_TEST_CONNECTION_STRING = 'Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres'
      dotnet test tests\Operation.IntegrationTests --no-build

    CI keeps using the postgres service container on 5432; pgserve is for local development.

.PARAMETER Action
    init | start | stop | restart | status | connection

.PARAMETER Port
    TCP port for the pgserve instance. Default 5435.

.PARAMETER PgBin
    PostgreSQL client tools directory used for optional psql/pg_ctl calls (default system PG 18).
#>
[CmdletBinding()]
param(
    [ValidateSet('init', 'start', 'stop', 'restart', 'status', 'connection')]
    [string]$Action = 'status',
    [int]$Port = 5435,
    [string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin',
    [string]$DataDir = ''
)

$ErrorActionPreference = 'Stop'

$psql = Join-Path $PgBin 'psql.exe'
$pgCtl = Join-Path $PgBin 'pg_ctl.exe'
$hasPsql = Test-Path $psql
$connectionString = "Host=localhost;Port=$Port;Database=postgres;Username=postgres;Password=postgres"
$logFile = Join-Path $env:TEMP 'pgserve-testdb.log'

function Get-PgServeRoot {
    $root = (& npm root -g 2>$null | Select-Object -First 1).Trim()
    if (-not $root) { throw 'npm root -g failed; Node.js/npm is required.' }
    $pgRoot = Join-Path $root 'pgserve'
    if (-not (Test-Path (Join-Path $pgRoot 'bin\postgres-server.js'))) {
        throw 'pgserve is not installed globally. Run: npm install -g pgserve --registry=https://registry.npmmirror.com'
    }
    return $pgRoot
}

function Resolve-Bun([string]$pgRoot) {
    $direct = Join-Path $pgRoot 'node_modules\bun\bun.exe'
    $nested = Join-Path $pgRoot 'node_modules\bun\bin\bun.exe'
    if (-not (Test-Path $direct) -and (Test-Path $nested)) {
        New-Item -ItemType HardLink -Path $direct -Target $nested | Out-Null
        Write-Host "Hardlinked bun.exe for pgserve wrapper: $direct" -ForegroundColor DarkGray
    }
    if (-not (Test-Path $direct)) { throw "bun.exe not found under $pgRoot\node_modules\bun" }
    return $direct
}

function Initialize-BinaryCache([string]$pgRoot) {
    $cacheDir = Join-Path $env:USERPROFILE '.autopg\bin\windows-x64'
    $cachedPostgres = Join-Path $cacheDir 'bin\postgres.exe'
    $versionFile = Join-Path $cacheDir '.version'
    $source = Join-Path $pgRoot 'node_modules\@embedded-postgres\windows-x64\native'
    if ((Test-Path $cachedPostgres) -and (Test-Path $versionFile)) {
        return
    }
    if (-not (Test-Path $source)) {
        throw "Bundled embedded-postgres binaries not found: $source. Reinstall: npm install -g pgserve --registry=https://registry.npmmirror.com"
    }
    $serverJs = Get-Content (Join-Path $pgRoot 'src\postgres.js') -Raw
    $match = [regex]::Match($serverJs, "PINNED_PG_VERSION\s*=\s*'([^']+)'")
    if (-not $match.Success) { throw 'Could not read PINNED_PG_VERSION from pgserve/src/postgres.js' }
    $pinned = $match.Groups[1].Value
    Write-Host "Populating pgserve binary cache $cacheDir from bundled native/ (version $pinned)..." -ForegroundColor DarkGray
    New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $cacheDir -Recurse -Force
    Set-Content -Path $versionFile -Value $pinned -NoNewline
    Write-Host "Binary cache ready: $cacheDir" -ForegroundColor Green
}

function Test-PortReady {
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $async = $client.BeginConnect('127.0.0.1', $Port, $null, $null)
        if (-not $async.AsyncWaitHandle.WaitOne(400)) { $client.Close(); return $false }
        $client.EndConnect($async)
        $client.Close()
        return $true
    }
    catch {
        return $false
    }
}

function Invoke-Sql([string]$sql) {
    if (-not $hasPsql) { return $null }
    $env:PGPASSWORD = 'postgres'
    $output = & $psql -h localhost -p $Port -U postgres -d postgres -tAc $sql 2>$null
    return ($output | Out-String).Trim()
}

function Set-TestTuning {
    if (-not $hasPsql) {
        Write-Host 'psql not found; skipping fsync tuning (tests still work).' -ForegroundColor Yellow
        return
    }
    foreach ($setting in @('fsync=off', 'synchronous_commit=off', 'full_page_writes=off')) {
        Invoke-Sql "ALTER SYSTEM SET $setting" | Out-Null
    }
    Invoke-Sql 'SELECT pg_reload_conf()' | Out-Null
}

function Invoke-Start {
    $pgRoot = Get-PgServeRoot
    $bun = Resolve-Bun $pgRoot
    Initialize-BinaryCache $pgRoot

    if (Test-PortReady) {
        Write-Host "pgserve already running on localhost:$Port" -ForegroundColor Yellow
        Set-TestTuning
        return
    }

    $serverJs = Join-Path $pgRoot 'bin\postgres-server.js'
    # Project default: pgserve on a RAM disk (R:\pgserve-data) when R: exists; otherwise fall
    # back to pgserve's default ephemeral %TEMP% mode (omit --data). Pass -DataDir '' to force
    # ephemeral mode even when R: exists.
    $effectiveDataDir = $DataDir
    if ([string]::IsNullOrWhiteSpace($effectiveDataDir) -and (Test-Path 'R:\')) {
        $effectiveDataDir = 'R:\pgserve-data'
    }
    $serverArgs = @($serverJs, 'postmaster', '--port', "$Port", '--log', 'info')
    if (-not [string]::IsNullOrWhiteSpace($effectiveDataDir)) {
        $effectiveDataDir = $effectiveDataDir.TrimEnd('\', '/')
        $parentDir = Split-Path -Parent $effectiveDataDir
        if ($parentDir -and -not (Test-Path $parentDir)) { New-Item -ItemType Directory -Path $parentDir -Force | Out-Null }
        $serverArgs += @('--data', $effectiveDataDir)
        Write-Host "pgserve data directory: $effectiveDataDir (RAM disk)" -ForegroundColor DarkGray
    }
    else {
        Write-Host 'pgserve data directory: default ephemeral mode (%TEMP%)' -ForegroundColor DarkGray
    }
    Start-Process -FilePath $bun `
        -ArgumentList $serverArgs `
        -WindowStyle Hidden `
        -RedirectStandardOutput $logFile `
        -RedirectStandardError "$logFile.err" | Out-Null

    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-PortReady) {
            Set-TestTuning
            Write-Host "pgserve started on localhost:$Port (log: $logFile)" -ForegroundColor Green
            Write-Host "PG_TEST_CONNECTION_STRING=$connectionString"
            return
        }
    }
    throw "pgserve did not become ready. Check log: $logFile / $logFile.err"
}

function Invoke-Stop {
    if (-not (Test-PortReady)) {
        Write-Host "pgserve is not running on port $Port" -ForegroundColor Yellow
        return
    }
    $dataDir = Invoke-Sql 'SHOW data_directory'
    if (-not $dataDir -or -not (Test-Path $pgCtl)) {
        throw 'Cannot resolve pgserve data_directory or pg_ctl.exe is missing; stop pgserve manually.'
    }
    & $pgCtl -D $dataDir stop -m fast | Out-Null
    Write-Host "pgserve stopped on port $Port" -ForegroundColor Green
}

switch ($Action) {
    'init' {
        $pgRoot = Get-PgServeRoot
        Resolve-Bun $pgRoot | Out-Null
        Initialize-BinaryCache $pgRoot
        Invoke-Start
    }
    'start'      { Invoke-Start }
    'stop'       { Invoke-Stop }
    'restart'    { Invoke-Stop; Invoke-Start }
    'connection' { Write-Host "PG_TEST_CONNECTION_STRING=$connectionString" }
    'status' {
        if (Test-PortReady) {
            Write-Host "pgserve running on localhost:$Port" -ForegroundColor Green
            $info = Invoke-Sql "SELECT current_setting('data_directory')||' | fsync='||current_setting('fsync')||' | sync='||current_setting('synchronous_commit')||' | '||current_setting('server_version')"
            if ($info) { Write-Host $info }
            Write-Host "PG_TEST_CONNECTION_STRING=$connectionString"
        }
        else {
            Write-Host "pgserve is not running on port $Port" -ForegroundColor Yellow
            exit 1
        }
    }
}
